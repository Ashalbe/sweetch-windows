using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Input;
using System.Windows.Threading;

namespace Sweetch.App.Speech;

/// <summary>Integration fixture in a separate, disposable process. Never targets a user's document.</summary>
internal static class InlineDictationSelfTest
{
    private const string Prefix = "Существующий текст: ";
    internal record State(long Window, int Process, string Text, bool EnterSeen = false, string PasteModifiers = "");
    internal static string TerminalFixture => string.Join(" ", Enumerable.Range(1, 100).Select(i => "слово" + i));
    internal record Command(string Action, string Value = "");

    public static int RunTarget(string directory)
    {
        Directory.CreateDirectory(directory);
        var app = new Application();
        var input = new TextBox { Text = Prefix, FontSize = 18, Margin = new Thickness(20), AcceptsReturn = true, TextWrapping = TextWrapping.Wrap };
        var window = new Window { Title = "Sweetch — проверка ввода (тестовые данные)", Width = 660, Height = 230, Content = input };
        var statePath = Path.Combine(directory, "state.json");
        var enterSeen = false;
        var pasteModifiers = "";
        void Publish()
        {
            var state = new State(new WindowInteropHelper(window).Handle.ToInt64(), Environment.ProcessId, input.Text, enterSeen, pasteModifiers);
            var temp = statePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(state, InlineTestJson.Default.State));
            File.Move(temp, statePath, true);
        }
        input.TextChanged += (_, _) => { if (new WindowInteropHelper(window).Handle != IntPtr.Zero) Publish(); };
        CommandManager.AddPreviewExecutedHandler(window, (_, e) =>
        {
            if (e.Command != ApplicationCommands.Paste) return;
            e.Handled = true; pasteModifiers = Keyboard.Modifiers.ToString(); input.SelectedText = TerminalFixture;
            input.CaretIndex = input.SelectionStart + input.SelectionLength;
            Publish();
        });
        window.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { enterSeen = true; Publish(); }
        };
        window.ContentRendered += (_, _) => { input.Focus(); input.CaretIndex = input.Text.Length; Publish(); };
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
        timer.Tick += (_, _) =>
        {
            var file = Path.Combine(directory, "command.json");
            if (!File.Exists(file)) return;
            var command = JsonSerializer.Deserialize(File.ReadAllText(file), InlineTestJson.Default.Command)!;
            File.Delete(file);
            switch (command.Action)
            {
                case "reset": input.Text = Prefix; input.CaretIndex = input.Text.Length; break;
                case "select": input.Select(0, 3); break;
                case "move": input.CaretIndex = 0; break;
                case "edit": input.Text = Prefix + "Ручная правка"; input.CaretIndex = input.Text.Length; break;
                case "close": window.Close(); return;
            }
            Publish();
            File.WriteAllText(Path.Combine(directory, "ack"), command.Action);
        };
        timer.Start();
        return app.Run(window);
    }

    public static void Run(string outDir, List<string> log)
    {
        var dir = Path.Combine(outDir, "inline-target");
        Directory.CreateDirectory(dir);
        var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, WorkingDirectory = AppContext.BaseDirectory };
        start.ArgumentList.Add("--inline-test-target"); start.ArgumentList.Add(dir);
        using var target = Process.Start(start) ?? throw new InvalidOperationException("Could not start inline fixture");
        State Read() => JsonSerializer.Deserialize(File.ReadAllText(Path.Combine(dir, "state.json")), InlineTestJson.Default.State)!;
        void Check(bool value, string description) { if (!value) throw new InvalidOperationException("Inline test: " + description); }
        void Wait(Func<bool> condition, int seconds = 8)
        {
            var until = DateTime.UtcNow.AddSeconds(seconds);
            while (DateTime.UtcNow < until) { try { if (condition()) return; } catch (IOException) { } Thread.Sleep(30); }
            throw new TimeoutException("Inline fixture did not reach expected state");
        }
        void Send(string action)
        {
            var ack = Path.Combine(dir, "ack"); File.Delete(ack);
            var file = Path.Combine(dir, "command.json");
            File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(new Command(action), InlineTestJson.Default.Command));
            File.Move(file + ".tmp", file, true);
            Wait(() => File.Exists(ack));
        }
        InlineDictationTarget Capture()
        {
            var state = Read();
            Check(state.Process == target.Id, "only the newly started fixture may receive input");
            return new InlineDictationTarget(new IntPtr(state.Window), (uint)target.Id);
        }
        InlineUpdate Update(InlineDictationTarget session, string value)
        {
            var result = Task.Run(() => session.UpdateAsync(value, CancellationToken.None)).GetAwaiter().GetResult();
            log.Add("inline fixture: " + result + "; " + session.Diagnostic);
            return result;
        }
        void Cancel(InlineDictationTarget session) => Task.Run(session.CancelAsync).GetAwaiter().GetResult();
        try
        {
            Wait(() => File.Exists(Path.Combine(dir, "state.json")));
            Wait(() => Native.Win32.GetForegroundWindow() == new IntPtr(Read().Window), 30);
            using (var session = Capture())
            {
                var first = Update(session, "Добрый день");
                Check(first == InlineUpdate.Applied, "first partial inserted into the field: " + first + "; " + session.Diagnostic);
                Wait(() => Read().Text == Prefix + "Добрый день");
                Check(Update(session, "Добрый день. Расходы — 5080 ₽, 🙂.") == InlineUpdate.Applied, "Russian/Unicode correction replaced only dictated span");
                Wait(() => Read().Text == Prefix + "Добрый день. Расходы — 5080 ₽, 🙂.");
                Cancel(session); Wait(() => Read().Text == Prefix);
            }
            Send("reset");
            using (var session = Capture())
            {
                Check(Update(session, "Первый вариант") == InlineUpdate.Applied, "second session works");
                Send("move");
                Check(Update(session, "Изменённый вариант") == InlineUpdate.Detached, "moving caret stops replacement");
                Cancel(session); Check(Read().Text == Prefix + "Первый вариант", "cancel after cursor move preserves field");
            }
            Send("reset");
            using (var session = Capture())
            {
                Check(Update(session, "Промежуточный текст") == InlineUpdate.Applied, "third session works");
                Send("edit");
                Check(Update(session, "Итог") == InlineUpdate.Detached, "manual text edits stop replacement");
                Cancel(session); Check(Read().Text == Prefix + "Ручная правка", "manual edit survives cancel");
            }
            Send("reset"); Send("select");
            using (var session = Capture())
            {
                Check(Update(session, "Итог") == InlineUpdate.Unavailable, "pre-existing selection is not overwritten by preview");
                Check(Read().Text == Prefix, "selected original text is unchanged");
            }
            Send("reset");
            using (var session = Capture())
            {
                Check(Update(session, "Текст") == InlineUpdate.Applied, "empty correction setup");
                Check(Update(session, "") == InlineUpdate.Applied, "empty correction removes only dictated text");
                Cancel(session); Check(Read().Text == Prefix, "cancel after empty correction never backspaces original text");
            }
            Send("reset");
            using (var session = Capture())
            {
                session.Detach();
                Check(Update(session, "Итог") == InlineUpdate.Detached && Read().Text == Prefix, "interrupted session never inserts");
            }
            Send("reset");
            Check(InlineDictationTarget.SendPasteShortcut(terminal: true), "terminal Ctrl+Shift+V sent as a complete chord");
            Wait(() => Read().Text == Prefix + TerminalFixture);
            Check(!Read().EnterSeen, "terminal insertion never sends Enter");
            log.Add("ok inline input in isolated WPF field: Russian/Unicode replacement, original prefix preserved, cancel, caret move, manual edit, existing selection, empty correction, detached session; no clipboard writes");
            log.Add("ok terminal shortcut: Ctrl+Shift+V inserts complete 100-word synthetic fixture; no Enter, no clipboard access, no terminal application automated");
        }
        finally
        {
            if (!target.HasExited) { target.Kill(); target.WaitForExit(3000); }
        }
    }
}

[JsonSerializable(typeof(InlineDictationSelfTest.State))]
[JsonSerializable(typeof(InlineDictationSelfTest.Command))]
internal partial class InlineTestJson : JsonSerializerContext { }
