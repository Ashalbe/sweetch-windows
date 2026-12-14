using System.Windows.Controls;
using Sweetch.App.Speech;
using Sweetch.App.Shell;
using Sweetch.Core.Backends;
using Sweetch.Core;
using static Sweetch.App.UI.Controls;
using static Sweetch.Core.Loc;

namespace Sweetch.App.UI;

internal sealed partial class SettingsWindow
{
    public static Action? ToggleDictation { get; set; }
    public static Action? ShowLastDictation { get; set; }

    private void SpeechPage(Panel root)
    {
        PageHeader(root, PageName(SettingsPage.Speech), T("Transcribe files or dictate into any text field. Audio stays on this PC.", "Расшифровывайте файлы или диктуйте в любое текстовое поле. Аудио обрабатывается на этом ПК."));
        root.Children.Add(SectionHeader(T("Speech engine", "Движок распознавания")));
        root.Children.Add(Card("Whisper large-v3", T("Local model · NVIDIA GPU · released from GPU memory after two idle minutes.", "Локальная модель · видеокарта NVIDIA · освобождает видеопамять через две минуты простоя."),
            Badge(SpeechBackend.IsInstalled ? T("installed", "установлено") : T("missing", "отсутствует"), SpeechBackend.IsInstalled),
            below: Button(T("Check engine", "Проверить движок"), async () =>
            {
                try
                {
                    await SpeechBackend.WarmupAsync();
                    Notifications.Show("Whisper large-v3", T("Model loaded. Ready for transcription.", "Модель загружена. Можно распознавать речь."));
                }
                catch (Exception ex) { Notifications.Show("Whisper large-v3", ex.Message, true); }
            }), glyph: Glyphs.Equalizer));
        root.Children.Add(Card(T("Recognition language", "Язык распознавания"), null,
            Segmented<string>([(T("Russian", "Русский"), "ru"), (T("Automatic", "Автоматически"), "auto"), ("English", "en")],
                _settings.Quality.SpeechLanguage, value => { _settings.Quality.SpeechLanguage = value; Save(); }), glyph: Glyphs.Language));

        root.Children.Add(SectionHeader(T("Microphone dictation", "Диктовка с микрофона")));
        root.Children.Add(Card(T("Enable dictation", "Включить диктовку"),
            T("Shortcut: start or insert. Pause to edit; Continue dictates at the draft cursor. Each recording segment is limited to two minutes.",
                "Клавиша начинает запись или вставляет результат. На паузе правьте текст; «Продолжить» диктует с курсора. Каждый фрагмент — до двух минут."),
            Toggle(_settings.DictationEnabled, value => { _settings.DictationEnabled = value; Save(); }), glyph: Glyphs.Equalizer));
        root.Children.Add(Card(T("Shortcut", "Горячая клавиша"), DictationController.ShortcutName(_settings.DictationHotkey), null,
            below: Segmented<DictationShortcut>([("Ctrl + Shift + Space", DictationShortcut.CtrlShiftSpace), ("Alt + V", DictationShortcut.AltV),
                ("Ctrl + Shift + F9", DictationShortcut.CtrlShiftF9), (T("Off", "Выкл."), DictationShortcut.None)],
                _settings.DictationHotkey, value => { _settings.DictationHotkey = value; Save(); Rebuild(); }), glyph: Glyphs.Keyboard));
        root.Children.Add(Card(T("Text while recording", "Текст во время записи"),
            T("Updates the transcript every few seconds. Preliminary words may change.",
                "Обновляет расшифровку каждые несколько секунд. Предварительные слова могут уточняться."),
            Toggle(_settings.DictationLivePreview, value => { _settings.DictationLivePreview = value; Save(); }), glyph: Glyphs.Text));
        root.Children.Add(Card(T("Show text in the input field", "Текст прямо в поле ввода"),
            T("Requires text insertion below. Editing or moving the cursor stops updates. Unsupported fields use the preview window.",
                "Работает при включённой вставке ниже. Tabby и Windows Terminal получают полный текст после проверки в редакторе. Во внешнем поле ручная правка останавливает обновление."),
            Toggle(_settings.DictationInlinePreview, value => { _settings.DictationInlinePreview = value; Save(); }), glyph: Glyphs.Copy));
        root.Children.Add(Card(T("Insert recognized text", "Вставлять распознанный текст"),
            T("Live field input leaves the clipboard unchanged. Final-only insertion and fallback also copy the result for Ctrl+V.",
                "Ввод на лету сохраняет буфер обмена. Итоговая вставка и резервный режим копируют результат для Ctrl+V."),
            Toggle(_settings.DictationAutoPaste, value => { _settings.DictationAutoPaste = value; Save(); }), glyph: Glyphs.Copy));
        var actions = new WrapPanel();
        actions.Children.Add(Button(T("Start / finish dictation", "Начать / закончить диктовку"), () => ToggleDictation?.Invoke(), primary: true));
        var last = Button(T("Last transcript", "Последний текст"), () => ShowLastDictation?.Invoke());
        last.Margin = new System.Windows.Thickness(10, 0, 0, 0);
        actions.Children.Add(last);
        root.Children.Add(Wrap(actions));
        root.Children.Add(SectionHeader(T("Audio and video files", "Аудио- и видеофайлы")));
        root.Children.Add(Card(T("TXT / SRT / VTT", "TXT / SRT / VTT"),
            T("Drop a file on the wheel and select a transcript or subtitle format. The Tools wheel also has Transcribe. Originals are unchanged.", "Перетащите файл в круговое меню и выберите TXT, SRT или VTT. В инструментах также есть «Расшифровать». Исходный файл не меняется."), null, glyph: Glyphs.Subtitles));
        root.Children.Add(Text(T("Microphone: default Windows recording device. Temporary microphone recordings are deleted after recognition or cancellation. No transcript history is saved.",
            "Микрофон: устройство записи Windows по умолчанию. Временная запись удаляется после распознавания или отмены. История диктовки не сохраняется."), 12, brush: Theme.Muted));
    }
}
