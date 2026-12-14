using System.Globalization;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using System.Windows.Automation.Text;
using Sweetch.App.Native;

namespace Sweetch.App.Speech;

internal enum InlineUpdate { Applied, Deferred, Unavailable, Detached }

/// <summary>Owns only the text inserted by this dictation, never a field's complete value.</summary>
internal sealed class InlineDictationTarget : IDisposable
{
    private readonly IntPtr _window;
    private readonly uint _process;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly MtaWorker _worker = new();
    private readonly Task _capture;
    private AutomationElement? _element;
    private TextPattern? _pattern;
    private TextPatternRange? _initialCaret, _owned;
    private string _text = "";
    private int _interrupted, _written;
    public bool Interrupted => Volatile.Read(ref _interrupted) != 0;
    public bool HasWritten => Volatile.Read(ref _written) != 0;
    internal string Diagnostic { get; private set; } = "capture pending";

    public InlineDictationTarget(IntPtr window, uint process)
    {
        _window = window; _process = process;
        // UI Automation must run away from the WPF dispatcher, on an MTA worker.
        _capture = _worker.Invoke(() => { Capture(); return true; });
    }

    public void Detach() => Interlocked.Exchange(ref _interrupted, 1);

    private bool FocusMatches()
    {
        if (Interrupted || Win32.GetForegroundWindow() != _window) return false;
        GetWindowThreadProcessId(_window, out var process);
        return process == _process && _element is not null && _element.Current.HasKeyboardFocus
            && Automation.Compare(_element, AutomationElement.FocusedElement);
    }

    private void Capture()
    {
        try
        {
            if (Interrupted || _process == Environment.ProcessId || Win32.GetForegroundWindow() != _window) { Diagnostic = "capture: window not foreground"; return; }
            var element = AutomationElement.FocusedElement;
            if (element is null || element.Current.ProcessId != _process || element.Current.IsPassword || !element.Current.IsEnabled) { Diagnostic = "capture: focus not editable target"; return; }
            if (!element.TryGetCurrentPattern(TextPattern.Pattern, out var value) || value is not TextPattern pattern) { Diagnostic = "capture: no TextPattern"; return; }
            var selection = pattern.GetSelection();
            // An existing selection is user content. Leave it untouched during previews.
            if (selection.Length != 1 || !Collapsed(selection[0])
                || selection[0].GetAttributeValue(TextPattern.IsReadOnlyAttribute) is not false) { Diagnostic = "capture: selection or readonly"; return; }
            _element = element; _pattern = pattern; _initialCaret = selection[0].Clone();
            if (!FocusMatches()) { _element = null; _pattern = null; Diagnostic = "capture: focus changed"; }
            else Diagnostic = "capture ready";
        }
        catch (Exception ex) { _element = null; _pattern = null; Diagnostic = "capture: " + ex.GetType().Name; }
    }

    public async Task<InlineUpdate> UpdateAsync(string text, CancellationToken ct)
    {
        await _capture.ConfigureAwait(false);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try { return await _worker.Invoke(() => Update(Normalize(text), ct)).ConfigureAwait(false); }
        finally { _gate.Release(); }
    }

    private InlineUpdate Update(string text, CancellationToken ct)
    {
        try
        {
            ct.ThrowIfCancellationRequested();
            if (Interrupted) return InlineUpdate.Detached;
            if (_pattern is null) return InlineUpdate.Unavailable;
            if (!FocusMatches()) return Lost("update: focus changed");
            if (ModifiersPressed()) return InlineUpdate.Deferred;
            if (!CanReplace()) return Lost("update: range changed");
            if (text == _text) return InlineUpdate.Applied;
            if (_owned is not null) _owned.Select();
            ct.ThrowIfCancellationRequested();
            if (!FocusMatches() || ModifiersPressed()) return Lost("update: focus or modifiers after select");
            var inputs = BuildInput(text, deleteSelection: text.Length == 0);
            var sent = SendChecked(inputs);
            if (sent > 0) Interlocked.Exchange(ref _written, 1);
            if (sent != inputs.Length) return Lost("update: incomplete SendInput");
            // SendInput queues messages. Read back the provider's exact inserted span, not the whole document.
            for (var attempt = 0; attempt < 20; attempt++)
            {
                if (!FocusMatches()) return Lost("readback: focus changed");
                var selection = _pattern.GetSelection();
                if (selection.Length == 1 && Collapsed(selection[0]))
                {
                    foreach (var length in new[] { text.Length, text.EnumerateRunes().Count(), StringInfo.ParseCombiningCharacters(text).Length }.Distinct())
                    {
                        var candidate = selection[0].Clone();
                        candidate.MoveEndpointByUnit(TextPatternRangeEndpoint.Start, TextUnit.Character, -length);
                        if (candidate.GetText(text.Length + 1) != text) continue;
                        _owned = candidate; _text = text;
                        Diagnostic = "updated"; return InlineUpdate.Applied;
                    }
                }
                Thread.Sleep(25);
            }
            return Lost("readback: span not confirmed");
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { return Lost("update: " + ex.GetType().Name); }
    }

    private bool CanReplace()
    {
        var selection = _pattern!.GetSelection();
        if (selection.Length != 1) return false;
        if (_owned is null)
            return Collapsed(selection[0]) && _initialCaret is not null && selection[0].CompareEndpoints(TextPatternRangeEndpoint.Start,
                _initialCaret, TextPatternRangeEndpoint.Start) == 0;
        return _owned.GetText(_text.Length + 1) == _text && (Collapsed(selection[0])
            ? selection[0].CompareEndpoints(TextPatternRangeEndpoint.Start, _owned, TextPatternRangeEndpoint.End) == 0
            : selection[0].CompareEndpoints(TextPatternRangeEndpoint.Start, _owned, TextPatternRangeEndpoint.Start) == 0
                && selection[0].CompareEndpoints(TextPatternRangeEndpoint.End, _owned, TextPatternRangeEndpoint.End) == 0);
    }

    public async Task CancelAsync()
    {
        await _capture.ConfigureAwait(false);
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            await _worker.Invoke(() =>
            {
                try
                {
                    if (_owned is null || _text.Length == 0 || !FocusMatches() || ModifiersPressed() || !CanReplace()) return false;
                    _owned.Select();
                    if (!FocusMatches() || ModifiersPressed()) return false;
                    var inputs = BuildInput("", deleteSelection: true);
                    SendChecked(inputs);
                }
                catch (Exception) { }
                return true;
            }).ConfigureAwait(false);
        }
        finally { Detach(); _gate.Release(); }
    }

    private InlineUpdate Lost(string reason) { Diagnostic = reason; Detach(); return InlineUpdate.Detached; }
    private static bool Collapsed(TextPatternRange range) => range.CompareEndpoints(TextPatternRangeEndpoint.Start, range, TextPatternRangeEndpoint.End) == 0;
    internal static string Normalize(string text) => string.Join(" ", text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    private static bool ModifiersPressed() => new[] { 0x10, 0x11, 0x12, 0x5B, 0x5C }.Any(vk => (GetAsyncKeyState(vk) & 0x8000) != 0);
    public void Dispose() { Detach(); _worker.Dispose(); }

    /// <summary>Keep UIA objects on one live MTA apartment for the entire dictation.</summary>
    private sealed class MtaWorker : IDisposable
    {
        private readonly BlockingCollection<Action> _queue = new();
        private int _disposed;
        public MtaWorker()
        {
            var thread = new Thread(() => { foreach (var action in _queue.GetConsumingEnumerable()) action(); })
                { IsBackground = true, Name = "Sweetch inline text" };
            thread.SetApartmentState(ApartmentState.MTA);
            thread.Start();
        }
        public Task<T> Invoke<T>(Func<T> action)
        {
            var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            try
            {
                _queue.Add(() =>
                {
                    try { completion.SetResult(action()); }
                    catch (OperationCanceledException ex) { completion.SetCanceled(ex.CancellationToken); }
                    catch (Exception ex) { completion.SetException(ex); }
                });
            }
            catch (InvalidOperationException) { completion.SetException(new ObjectDisposedException(nameof(MtaWorker))); }
            return completion.Task;
        }
        public void Dispose() { if (Interlocked.Exchange(ref _disposed, 1) == 0) _queue.CompleteAdding(); }
    }

    private static INPUT[] BuildInput(string text, bool deleteSelection)
    {
        if (deleteSelection)
            return [Key(0x08, 0, 0), Key(0x08, 0, 2)];
        return text.SelectMany(c => new[] { Key(0, c, 4), Key(0, c, 4 | 2) }).ToArray();
    }
    private static INPUT Key(ushort vk, ushort scan, uint flags) => new()
    {
        type = 1, data = new INPUTUNION { keyboard = new KEYBDINPUT { vk = vk, scan = scan, flags = flags } },
    };
    internal static bool SendPasteShortcut(bool terminal)
    {
        INPUT[] inputs = terminal
            ? [Key(0x11, 0, 0), Key(0x10, 0, 0), Key(0x56, 0, 0), Key(0x56, 0, 2), Key(0x10, 0, 2), Key(0x11, 0, 2)]
            : [Key(0x11, 0, 0), Key(0x56, 0, 0), Key(0x56, 0, 2), Key(0x11, 0, 2)];
        var sent = SendChecked(inputs);
        if (sent != inputs.Length)
        {
            // Release chord modifiers even if the OS accepted only a prefix of the input batch.
            SendInput(2, [Key(0x10, 0, 2), Key(0x11, 0, 2)], Marshal.SizeOf<INPUT>());
            return false;
        }
        return true;
    }
    private static uint SendChecked(INPUT[] inputs)
    {
        var sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
        // A short native send must never leave the last virtual key pressed.
        if (sent > 0 && sent < inputs.Length && (inputs[(int)sent - 1].data.keyboard.flags & 2) == 0)
        {
            var release = inputs[(int)sent - 1];
            release.data.keyboard.flags |= 2;
            SendInput(1, [release], Marshal.SizeOf<INPUT>());
        }
        return sent;
    }
    [StructLayout(LayoutKind.Sequential)] private struct INPUT { public uint type; public INPUTUNION data; }
    [StructLayout(LayoutKind.Explicit)] private struct INPUTUNION
    {
        [FieldOffset(0)] public KEYBDINPUT keyboard;
        [FieldOffset(0)] public MOUSEINPUT mouse; // Gives the native union its correct x86/x64 size.
    }
    [StructLayout(LayoutKind.Sequential)] private struct KEYBDINPUT { public ushort vk, scan; public uint flags, time; public UIntPtr extra; }
    [StructLayout(LayoutKind.Sequential)] private struct MOUSEINPUT { public int x, y; public uint data, flags, time; public UIntPtr extra; }
    [DllImport("user32.dll", SetLastError = true)] private static extern uint SendInput(uint count, INPUT[] inputs, int size);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);
}
