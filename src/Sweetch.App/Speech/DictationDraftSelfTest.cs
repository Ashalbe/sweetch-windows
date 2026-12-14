using System.Windows.Controls;

namespace Sweetch.App.Speech;

internal static class DictationDraftSelfTest
{
    public static void Run(List<string> log)
    {
        static void Check(bool value, string name) { if (!value) throw new InvalidOperationException("Draft test: " + name); }
        var draft = new DictationDraft();
        draft.Begin("", 0, 0);
        Check(draft.Render("В активное поле").Text == "В активное поле", "first partial");
        var longText = "В активное поле " + string.Join(" ", Enumerable.Repeat("полная фраза продолжается", 100));
        Check(draft.Render(longText).Text == longText, "long transcript never truncated to first partial");
        const string middle = "Проверь расходы.";
        draft.Begin(middle, "Проверь ".Length, 0);
        var inserted = draft.Render("сегодня");
        Check(inserted.Text == "Проверь сегодня расходы." && inserted.Caret == "Проверь сегодня ".Length, "insert at middle cursor");
        draft.Begin("Проверь старые расходы.", "Проверь ".Length, "старые".Length);
        Check(draft.Render("новые").Text == "Проверь новые расходы.", "replace selected draft words");
        Check(draft.Render("").Text == "Проверь старые расходы.", "no speech preserves selected original");
        draft.Begin(middle, middle.Length, 0);
        Check(draft.Render("Сохрани результат.").Text == "Проверь расходы. Сохрани результат.", "continue after punctuation");
        const string corrected = "Текст исправлен вручную. Конец.";
        draft.Begin(corrected, "Текст исправлен вручную. ".Length, 0);
        Check(draft.Render("Новая фраза.").Text == "Текст исправлен вручную. Новая фраза. Конец.", "manual corrections survive continued recognition");
        Check(draft.Render("Совсем другая фраза.").Text == "Текст исправлен вручную. Совсем другая фраза. Конец.", "only active segment is revised");
        Check(DictationTargetPolicy.IsTerminal("Tabby") && DictationTargetPolicy.IsTerminal("tabby")
            && DictationTargetPolicy.IsTerminal("WindowsTerminal") && !DictationTargetPolicy.IsTerminal("chrome"), "terminal route selected before any preview insertion");
        Check(!InlineDictationTarget.Normalize(longText + "\r\nследующая строка").Contains('\n'), "terminal paste is a single line");
        var window = new DictationWindow(() => { }, () => { }, "Ctrl + Shift + Space");
        var editor = (TextBox)System.Windows.LogicalTreeHelper.FindLogicalNode(window, "DictationEditor");
        window.ApplyDraft(corrected, corrected.Length); window.SetPaused();
        Check(!editor.IsReadOnly, "paused draft is editable");
        editor.Text = corrected.Replace("исправлен", "изменён"); editor.CaretIndex = "Текст изменён вручную. ".Length;
        draft.Begin(window.DraftText, window.SelectionStart, window.SelectionLength);
        window.SetRecording();
        Check(editor.IsReadOnly, "recording protects active segment from simultaneous edits");
        var continued = draft.Render("Новая фраза."); window.ApplyDraft(continued.Text, continued.Caret); window.SetPaused();
        Check(window.DraftText == "Текст изменён вручную. Новая фраза. Конец.", "editor resume respects edited text and chosen caret");
        window.Dismiss();
        log.Add("ok editable draft: long transcript, pause/edit/continue at cursor, selected replacement, corrected prefix preserved, no-speech, terminal policy and single-line payload");
    }
}
