using System.IO;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using NAudio.Wave;
using NAudio.CoreAudioApi;
using Sweetch.App.Native;
using Sweetch.App.Input;
using Sweetch.App.Shell;
using Sweetch.App.UI;
using Sweetch.Core;
using Sweetch.Core.Backends;
using static Sweetch.Core.Loc;

namespace Sweetch.App.Speech;

/// <summary>Records only after an explicit hotkey/button press. No audio or transcript history.</summary>
internal sealed class DictationController : IDisposable
{
    private readonly AppSettings _settings;
    private readonly Dispatcher _dispatcher;
    private readonly HotkeyListener _hotkey;
    private readonly GlobalInput _input;
    private InlineDictationTarget? _inline;
    private readonly object _audioLock = new();
    private WasapiCapture? _capture;
    private WaveFileWriter? _writer;
    private LiveDictationBuffer? _liveAudio;
    private CancellationTokenSource? _previewCancellation;
    private Task _previewTask = Task.CompletedTask;
    private DateTime _nextPreviewAt;
    private DictationWindow? _overlay;
    private CancellationTokenSource? _request;
    private DispatcherTimer? _limit;
    private string? _recordingPath;
    private bool _cancelled, _stopping, _disposed;
    private IntPtr _target;
    private uint _targetProcess;
    private DateTime _started;
    private string _lastText = "";
    private readonly DictationDraft _draft = new();
    private bool _paused, _starting, _finishAfterStop, _terminal, _inlineStopLogged;
    private int _segmentId, _targetInterrupted;
    private IntPtr _overlayHandle;
    public bool ShortcutRegistered { get; private set; }

    public DictationController(AppSettings settings, Dispatcher dispatcher, GlobalInput input)
    {
        _settings = settings;
        _dispatcher = dispatcher;
        _input = input;
        _input.PhysicalKeyDown += OnPhysicalKey;
        _input.MouseDown += OnMouseDown;
        _hotkey = new HotkeyListener(Toggle);
        ApplySettings();
    }

    private void OnPhysicalKey(uint vk)
    {
        if (_overlayHandle != IntPtr.Zero && Win32.GetForegroundWindow() == _overlayHandle) return;
        if (vk is 0x10 or 0x11 or 0x12 or 0xA0 or 0xA1 or 0xA2 or 0xA3 or 0xA4 or 0xA5) return;
        var toggle = _settings.DictationHotkey switch
        {
            DictationShortcut.CtrlShiftSpace => vk == 0x20 && Pressed(0x11) && Pressed(0x10),
            DictationShortcut.AltV => vk == 0x56 && Pressed(0x12),
            DictationShortcut.CtrlShiftF9 => vk == 0x78 && Pressed(0x11) && Pressed(0x10),
            _ => false,
        };
        if (!toggle) { Interlocked.Exchange(ref _targetInterrupted, 1); _inline?.Detach(); }
    }

    private void OnMouseDown(Win32.POINT point)
    {
        // Editing our draft and clicking its controls do not count as editing the external target.
        GetWindowThreadProcessId(WindowFromPoint(point), out var process);
        if (process != Environment.ProcessId) { Interlocked.Exchange(ref _targetInterrupted, 1); _inline?.Detach(); }
    }

    private static bool Pressed(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

    public static string ShortcutName(DictationShortcut shortcut) => shortcut switch
    {
        DictationShortcut.CtrlShiftSpace => "Ctrl + Shift + Space",
        DictationShortcut.AltV => "Alt + V",
        DictationShortcut.CtrlShiftF9 => "Ctrl + Shift + F9",
        _ => T("Off", "Выкл."),
    };

    public void ApplySettings()
    {
        if (!_settings.DictationEnabled) Cancel();
        _hotkey.Register(HotkeyPreset.None);
        ShortcutRegistered = false;
        if (!_settings.DictationEnabled || !SpeechBackend.IsInstalled || _settings.DictationHotkey == DictationShortcut.None)
            return;
        bool Register(DictationShortcut shortcut) => shortcut switch
        {
            DictationShortcut.CtrlShiftSpace => _hotkey.Register(Win32.MOD_CONTROL | Win32.MOD_SHIFT, 0x20),
            DictationShortcut.AltV => _hotkey.Register(Win32.MOD_ALT, 0x56),
            DictationShortcut.CtrlShiftF9 => _hotkey.Register(Win32.MOD_CONTROL | Win32.MOD_SHIFT, 0x78),
            _ => false,
        };
        if (Register(_settings.DictationHotkey)) { ShortcutRegistered = true; return; }
        foreach (var alternative in new[] { DictationShortcut.AltV, DictationShortcut.CtrlShiftF9, DictationShortcut.CtrlShiftSpace })
        {
            if (!Register(alternative)) continue;
            _settings.DictationHotkey = alternative;
            _settings.Save();
            ShortcutRegistered = true;
            Notifications.Show(T("Dictation shortcut", "Клавиши диктовки"),
                T("Shortcut was in use. Now using ", "Сочетание было занято. Используется ") + ShortcutName(alternative));
            return;
        }
        Notifications.Show(T("Dictation", "Диктовка"), T("Dictation shortcuts are in use. Start from the tray menu.", "Сочетания диктовки заняты. Запускайте запись из меню значка в трее."), true);
    }

    public void Toggle()
    {
        if (_disposed || _starting || _request is not null) return;
        if (_capture is not null) { Stop(cancel: false, finish: true); return; }
        if (_overlay is not null && _paused) { _ = ResumeAsync(); return; }
        if (!_settings.DictationEnabled || !SpeechBackend.IsInstalled)
        {
            Notifications.Show(T("Dictation", "Диктовка"), T("Enable the speech engine in Settings.", "Включите диктовку в настройках речи."), true);
            return;
        }
        _cancelled = false; _targetInterrupted = 0; _inlineStopLogged = false;
        _target = Win32.GetForegroundWindow();
        GetWindowThreadProcessId(_target, out _targetProcess);
        try
        {
            using var targetProcess = Process.GetProcessById((int)_targetProcess);
            _terminal = DictationTargetPolicy.IsTerminal(targetProcess.ProcessName);
        }
        catch { _terminal = false; }
        var inline = !_terminal && _settings.DictationInlinePreview && _settings.DictationLivePreview && _settings.DictationAutoPaste;
        _inline = inline ? new InlineDictationTarget(_target, _targetProcess) : null;
        _overlay = new DictationWindow(Finish, Cancel, ShortcutName(_settings.DictationHotkey),
            _settings.DictationLivePreview, inline, PauseOrResume, _terminal, _target, RestoreAfterMove);
        _overlay.Show(); _overlayHandle = _overlay.Handle;
        StartSegment();
    }

    private void StartSegment()
    {
        if (_disposed || _cancelled || _overlay is null) return;
        try
        {
            _draft.Begin(_overlay.DraftText, _overlay.SelectionStart, _overlay.SelectionLength);
            _paused = false; _stopping = false; _finishAfterStop = false;
            _recordingPath = Path.Combine(Path.GetTempPath(), "sweetch-dictation-" + Guid.NewGuid().ToString("N") + ".wav");
            _capture = new WasapiCapture();
            _writer = new WaveFileWriter(_recordingPath, _capture.WaveFormat);
            _liveAudio = _settings.DictationLivePreview ? new LiveDictationBuffer(_capture.WaveFormat) : null;
            _previewCancellation = new CancellationTokenSource(); _previewTask = Task.CompletedTask;
            var id = ++_segmentId;
            _capture.DataAvailable += (_, e) =>
            {
                lock (_audioLock)
                {
                    _writer?.Write(e.Buffer, 0, e.BytesRecorded);
                    _liveAudio?.Append(e.Buffer, e.BytesRecorded);
                }
            };
            _capture.RecordingStopped += (_, e) => _dispatcher.BeginInvoke(() => FinishRecording(e.Exception, id));
            _overlay.SetRecording();
            _capture.StartRecording();
            _started = DateTime.UtcNow; _nextPreviewAt = _started.AddSeconds(2);
            _limit = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _limit.Tick += (_, _) =>
            {
                var seconds = (int)(DateTime.UtcNow - _started).TotalSeconds;
                _overlay?.SetElapsed(seconds);
                if (seconds >= 120) Stop(cancel: false, finish: false);
                else if (!_stopping && _liveAudio is not null && _previewTask.IsCompleted && DateTime.UtcNow >= _nextPreviewAt)
                    _previewTask = PreviewAsync(_liveAudio, _previewCancellation!.Token);
            };
            _limit.Start(); _ = WarmQuietlyAsync();
        }
        catch (Exception ex)
        {
            CleanupRecording(); SetPaused();
            Notifications.Show(T("Microphone", "Микрофон"), ex.Message, true);
        }
    }

    private async Task ResumeAsync()
    {
        if (_starting || !_paused || _overlay is null) return;
        _starting = true;
        try
        {
            if (_inline is not null && !_inline.Interrupted && Volatile.Read(ref _targetInterrupted) == 0)
                await RestoreTargetAsync(CancellationToken.None);
            if (!_cancelled && _overlay is not null) StartSegment();
        }
        catch (Exception ex) { if (!_disposed) Notifications.Show(T("Dictation", "Диктовка"), ex.Message, true); }
        finally { _starting = false; }
    }

    private async void RestoreAfterMove()
    {
        if (_disposed || _paused || _stopping || _starting || _request is not null || _capture is null
            || _inline is null || _inline.Interrupted || Volatile.Read(ref _targetInterrupted) != 0 || ModifiersPressed()) return;
        try
        {
            // The header drag is an explicit action in our window. The existing guard only restores
            // the original HWND/PID from this overlay, never from another foreground application.
            await RestoreTargetAsync(CancellationToken.None);
        }
        catch (Exception ex) { if (!_disposed) App.Log(ex); }
    }

    private void PauseOrResume()
    {
        if (_disposed || _request is not null || _starting) return;
        if (_capture is not null) Stop(cancel: false, finish: false);
        else if (_paused) _ = ResumeAsync();
    }

    private async void Finish()
    {
        if (_disposed || _starting || _request is not null || _overlay is null) return;
        if (_capture is not null) { Stop(cancel: false, finish: true); return; }
        using var request = new CancellationTokenSource(); _request = request;
        try { await CommitDraftAsync(request.Token); EndSession(); }
        catch (OperationCanceledException) { await RollbackInlineAsync(); EndSession(); }
        catch (Exception ex) { SetPaused(); Notifications.Show(T("Dictation", "Диктовка"), ex.Message, true); }
        finally { _request = null; }
    }

    private static async Task WarmQuietlyAsync()
    {
        try { await SpeechBackend.WarmupAsync(); }
        catch (Exception ex) { App.Log(ex); }
    }

    private async Task<InlineUpdate> UpdateInlineAsync(string text, CancellationToken ct)
    {
        if (_inline is null) return InlineUpdate.Unavailable;
        if (Win32.GetForegroundWindow() == _overlayHandle) return InlineUpdate.Deferred;
        var result = await _inline.UpdateAsync(text, ct);
        if (result is InlineUpdate.Unavailable or InlineUpdate.Detached)
        {
            _overlay?.ShowFallback(result == InlineUpdate.Detached);
            if (!_inlineStopLogged)
            {
                _inlineStopLogged = true;
                App.Log(new InvalidOperationException("Dictation inline stopped: " + _inline.Diagnostic));
            }
        }
        return result;
    }

    private async Task PreviewAsync(LiveDictationBuffer audio, CancellationToken ct)
    {
        try
        {
            var wave = await Task.Run(audio.Snapshot, ct);
            if (wave is null) return;
            var recognition = (await SpeechBackend.PreviewAsync(wave, _settings.Quality.SpeechLanguage, ct)).Trim();
            if (_disposed || _stopping || ct.IsCancellationRequested || recognition.Length == 0) return;
            var draft = _draft.Render(recognition);
            _overlay?.ApplyDraft(draft.Text, draft.Caret);
            if (_inline is not null) await UpdateInlineAsync(draft.Text, ct);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!_disposed && !_stopping && !ct.IsCancellationRequested) { _overlay?.SetPreviewUnavailable(); App.Log(ex); }
        }
        finally { if (!ct.IsCancellationRequested) _nextPreviewAt = DateTime.UtcNow.AddSeconds(2); }
    }

    private void Stop(bool cancel, bool finish)
    {
        _cancelled |= cancel; _finishAfterStop |= finish;
        if (_stopping || _capture is null) return;
        _stopping = true; _previewCancellation?.Cancel(); _limit?.Stop();
        _overlay?.SetProcessing(); _capture.StopRecording();
    }

    public async void Cancel()
    {
        _cancelled = true;
        if (_capture is not null) { Stop(cancel: true, finish: false); return; }
        if (_request is not null) { _request.Cancel(); return; }
        if (_overlay is null) return;
        using var request = new CancellationTokenSource(); _request = request;
        try { await RollbackInlineAsync(); }
        finally { EndSession(); _request = null; }
    }

    private async void FinishRecording(Exception? recordingError, int id)
    {
        if (id != _segmentId) return;
        _stopping = true;
        var previewCancellation = _previewCancellation; _previewCancellation = null; previewCancellation?.Cancel();
        var path = _recordingPath;
        _capture?.Dispose(); _capture = null;
        lock (_audioLock) { _writer?.Dispose(); _writer = null; }
        _liveAudio?.Dispose(); _liveAudio = null;
        _limit?.Stop(); _limit = null;
        using var request = new CancellationTokenSource(); _request = request;
        try
        {
            await DisposePreviewAsync(_previewTask, previewCancellation);
            if (_disposed || _cancelled) { await RollbackInlineAsync(); EndSession(); return; }
            if (recordingError is not null) throw recordingError;
            if (path is null) throw new IOException("Microphone recording is unavailable");
            var recognition = (await SpeechBackend.TranscribeAsync(path, "text", _settings.Quality.SpeechLanguage, request.Token)).Trim();
            request.Token.ThrowIfCancellationRequested();
            var draft = _draft.Render(recognition);
            _overlay?.ApplyDraft(draft.Text, draft.Caret);
            if (_finishAfterStop) { await CommitDraftAsync(request.Token); EndSession(); }
            else
            {
                if (_inline is not null && Win32.GetForegroundWindow() == _target)
                    await UpdateInlineAsync(draft.Text, request.Token);
                SetPaused();
            }
        }
        catch (OperationCanceledException) { await RollbackInlineAsync(); EndSession(); }
        catch (Exception ex)
        {
            if (!_disposed) { SetPaused(); Notifications.Show(T("Dictation", "Диктовка"), ex.Message, true); }
        }
        finally
        {
            _request = null; if (path is not null) OutputPaths.TryDelete(path);
            _recordingPath = null; _finishAfterStop = false;
        }
    }

    private void SetPaused() { _paused = true; _overlay?.SetPaused(); }

    private async Task<bool> RestoreTargetAsync(CancellationToken ct)
    {
        if (_target == IntPtr.Zero || Volatile.Read(ref _targetInterrupted) != 0) return false;
        GetWindowThreadProcessId(_target, out var process);
        if (process != _targetProcess || process == Environment.ProcessId) return false;
        var foreground = Win32.GetForegroundWindow();
        if (foreground == _target) return true;
        // Only a deliberate action in our draft window can return focus to the original application.
        if (foreground != _overlayHandle || _overlayHandle == IntPtr.Zero || !Win32.SetForegroundWindow(_target)) return false;
        for (var i = 0; i < 25 && Win32.GetForegroundWindow() != _target; i++) await Task.Delay(20, ct);
        return Win32.GetForegroundWindow() == _target;
    }

    private static async Task WaitForModifiersAsync(CancellationToken ct)
    {
        for (var i = 0; i < 40 && ModifiersPressed(); i++) await Task.Delay(50, ct);
    }

    private async Task RollbackInlineAsync()
    {
        if (_inline is null || !_inline.HasWritten || _disposed) return;
        try
        {
            await WaitForModifiersAsync(CancellationToken.None);
            await RestoreTargetAsync(CancellationToken.None);
            await _inline.CancelAsync();
        }
        catch (Exception ex) { if (!_disposed) App.Log(ex); }
    }

    private async Task CommitDraftAsync(CancellationToken ct)
    {
        var text = _overlay?.DraftText ?? "";
        if (string.IsNullOrWhiteSpace(text)) return;
        _overlay?.SetProcessing();
        await WaitForModifiersAsync(ct);
        var targetReady = _settings.DictationAutoPaste && await RestoreTargetAsync(ct) && !ModifiersPressed();
        var inlineApplied = false;
        if (targetReady && _inline is not null)
            inlineApplied = await UpdateInlineAsync(text, ct) == InlineUpdate.Applied;
        ct.ThrowIfCancellationRequested();
        var pasteText = _terminal ? InlineDictationTarget.Normalize(text) : text;
        for (var attempt = 0; !inlineApplied; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try { Clipboard.SetText(pasteText); break; }
            catch (COMException) when (attempt < 5) { await Task.Delay(80, ct); }
        }
        GetWindowThreadProcessId(_target, out var process);
        var paste = !inlineApplied && targetReady && Win32.GetForegroundWindow() == _target
            && process == _targetProcess && !ModifiersPressed() && Volatile.Read(ref _targetInterrupted) == 0
            && (_inline is null || !_inline.HasWritten && !_inline.Interrupted)
            && InlineDictationTarget.SendPasteShortcut(_terminal);
        _lastText = text;
        Notifications.Show(T("Dictation", "Диктовка"), inlineApplied ? T("Text updated in the field.", "Текст обновлён в поле.")
            : paste ? T("Complete draft inserted.", "Полный текст вставлен.")
            : _inline?.HasWritten == true ? T("Complete text copied. Replace the preliminary fragment with Ctrl+V.", "Полный текст скопирован. Замените предварительный фрагмент через Ctrl+V.")
            : T("Complete text copied. Use Ctrl+V to paste.", "Полный текст скопирован. Вставьте его через Ctrl+V."));
    }

    private static async Task DisposePreviewAsync(Task preview, CancellationTokenSource? cancellation)
    {
        try { await preview; } finally { cancellation?.Dispose(); }
    }

    private void EndSession()
    {
        _inline?.Dispose(); _inline = null;
        _paused = false; _overlayHandle = IntPtr.Zero;
        _overlay?.Dismiss(); _overlay = null;
    }

    public void ShowLast()
    {
        var box = new TextBox { Text = _lastText, IsReadOnly = true, TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(18), FontSize = 15 };
        new Window { Title = T("Last dictation — not saved", "Последняя диктовка — не сохраняется"),
            Width = 720, Height = 420, WindowStartupLocation = WindowStartupLocation.CenterScreen, Content = box }.Show();
    }

    private void CleanupRecording()
    {
        ++_segmentId;
        var cancellation = _previewCancellation; _previewCancellation = null; cancellation?.Cancel();
        _ = DisposePreviewAsync(_previewTask, cancellation);
        _limit?.Stop(); _limit = null; _capture?.Dispose(); _capture = null;
        lock (_audioLock) { _writer?.Dispose(); _writer = null; }
        _liveAudio?.Dispose(); _liveAudio = null;
        if (_recordingPath is not null) OutputPaths.TryDelete(_recordingPath);
        _recordingPath = null;
    }

    private static bool ModifiersPressed() => new[] { 0x10, 0x11, 0x12, 0x5B, 0x5C }.Any(Pressed);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(Win32.POINT point);

    public void Dispose()
    {
        _disposed = true; _cancelled = true;
        _input.PhysicalKeyDown -= OnPhysicalKey; _input.MouseDown -= OnMouseDown;
        _request?.Cancel(); _hotkey.Dispose(); CleanupRecording(); EndSession();
    }
}
