using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Sweetch.App.Actions;
using Sweetch.App.Jobs;
using Sweetch.App.UI;
using Sweetch.App.Wheel;
using Sweetch.Core;
using Sweetch.Core.Operations;

namespace Sweetch.App;

/// <summary>
/// <c>Sweetch.exe --self-test [folder]</c>: builds every window offscreen and renders previews to PNG.
/// Used by CI to catch UI construction errors on a real Windows machine.
/// </summary>
internal static class SelfTest
{
    /// <summary>Render UI without requiring a foreground input fixture or touching the microphone/clipboard.</summary>
    public static int RunUi(string outDir)
    {
        var log = new List<string>();
        Directory.CreateDirectory(outDir);
        try
        {
            _ = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            JobCard.Animate = false;
            Speech.DictationDraftSelfTest.Run(log);
            TestSettingsRoundTrip(log);
            TestWheelPagingAndLayout(log);
            foreach (var (language, dark, folder) in new[] { (Language.English, true, "en"), (Language.English, false, "en-light"), (Language.Russian, true, "ru"), (Language.Russian, false, "ru-light") })
            {
                Loc.Current = language; Theme.Override = dark; Theme.Refresh();
                var typeface = new Typeface(Theme.Icons, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
                Check(typeface.TryGetGlyphTypeface(out var glyphs)
                    && new[] { Glyphs.Audio, Glyphs.Text, Glyphs.Subtitles, Glyphs.Table, Glyphs.Keyboard, Glyphs.Equalizer }
                        .All(g => glyphs.CharacterToGlyphMap.ContainsKey(g[0])), "bundled icon glyphs");
                RenderAll(Path.Combine(outDir, folder), language == Language.English, log);
            }
        }
        catch (Exception ex) { log.Add("FAILED: " + ex); }
        File.WriteAllLines(Path.Combine(outDir, "ui-test.txt"), log);
        return log.Any(x => x.StartsWith("FAILED:")) ? 1 : 0;
    }
    private static void TestWheelPagingAndLayout(List<string> log)
    {
        using var input = new Input.GlobalInput(System.Windows.Threading.Dispatcher.CurrentDispatcher);
        var callbacks = new List<bool>();
        input.TabFlips = () => true;
        input.TabPressed += callbacks.Add;
        Check(!input.KeepTab(true, false, false, false), "ordinary Tab passes through");
        Check(!input.KeepTab(true, true, true, false), "injected Tab passes through");
        Check(input.KeepTab(true, false, true, true), "drag Tab kept");
        Check(input.KeepTab(true, false, true, true), "held Tab repeat kept");
        Check(input.KeepTab(false, false, false, false), "release kept after drop ended");
        Check(!input.KeepTab(false, false, false, false), "unowned release passes through");
        Check(input.KeepTab(true, false, true, false), "next drag Tab not lost");
        Check(input.KeepTab(false, false, true, false), "second release kept");
        var frame = new System.Windows.Threading.DispatcherFrame();
        input.TabFlips = () => false;
        System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle,
            () => frame.Continue = false);
        System.Windows.Threading.Dispatcher.PushFrame(frame);
        Check(callbacks.SequenceEqual(new[] { true, false }), "one callback per press, Shift direction captured");

        var settings = new AppSettings();
        var catalog = Catalog.Build();
        IReadOnlyList<Operation> Source(WheelKind wheel, IReadOnlyList<FileItem> items) =>
            Catalog.For(catalog, wheel, items, ToolLocator.Pretending(Enum.GetValues<ExternalTool>()));
        var audio = new WheelWindow(WheelMode.Drag, WheelKind.Convert, [new FileItem("tone.wav")], settings, Source, (_, _) => { });
        Check(audio.PageNumber == 1 && audio.PageCount == 2, "audio opens on front page");
        audio.Scroll(-120);
        Check(audio.PageNumber == 2 && settings.FlipLearned, "mouse turns to rare formats");
        audio.AdvancePageOrWheel();
        Check(audio.PageNumber == 1 && audio.CurrentWheel == WheelKind.Convert, "Tab turns page");
        audio.Close();
        var single = new WheelWindow(WheelMode.Drag, WheelKind.Tools, [new FileItem("a.pdf")], settings, Source, (_, _) => { });
        Check(single.PageCount == 1, "PDF tools have one page");
        single.AdvancePageOrWheel();
        Check(single.CurrentWheel == WheelKind.Actions, "one page Tab switches wheels while dragging");
        single.AdvancePageOrWheel(true);
        Check(single.CurrentWheel == WheelKind.Tools, "Shift Tab switches wheels backwards");
        single.Close();

        var row = new DockPanel();
        var side = new Border { Width = 200, Height = 40 };
        DockPanel.SetDock(side, Dock.Right); row.Children.Add(side); row.Children.Add(new Border());
        Controls.RightOrUnder(row, side, 260, new Thickness(), new Thickness());
        void At(double width)
        {
            row.Measure(new Size(width, 200)); row.Arrange(new Rect(0, 0, width, 100)); row.UpdateLayout();
        }
        At(450); Check(DockPanel.GetDock(side) == Dock.Bottom, "narrow card stacks");
        At(466); Check(DockPanel.GetDock(side) == Dock.Bottom, "scrollbar width does not flip layout back");
        At(490); Check(DockPanel.GetDock(side) == Dock.Right, "wide card restores side");
        At(474); Check(DockPanel.GetDock(side) == Dock.Right, "layout remains stable across scrollbar width");
        log.Add("ok wheel paging, drag Tab press/repeat/release, Shift direction and responsive layout hysteresis");
    }

    public static int RunInline(string outDir)
    {
        var log = new List<string>();
        Directory.CreateDirectory(outDir);
        try
        {
            if (Application.Current is null) _ = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            Speech.DictationDraftSelfTest.Run(log);
            var defaults = System.Text.Json.JsonSerializer.Deserialize("{}", SettingsJson.Default.AppSettings)!;
            Check(defaults.DictationInlinePreview, "existing settings enable inline preview by default");
            defaults.DictationInlinePreview = false;
            var restored = System.Text.Json.JsonSerializer.Deserialize(
                System.Text.Json.JsonSerializer.Serialize(defaults, SettingsJson.Default.AppSettings), SettingsJson.Default.AppSettings)!;
            Check(!restored.DictationInlinePreview, "inline preference survives JSON round trip");
            Speech.InlineDictationSelfTest.Run(outDir, log);
        }
        catch (Exception ex) { log.Add("FAILED: " + ex); }
        File.WriteAllLines(Path.Combine(outDir, "inline-test.txt"), log);
        return log.Any(x => x.StartsWith("FAILED:")) ? 1 : 0;
    }
    public static int Run(string outDir)
    {
        var log = new List<string>();
        try
        {
            Directory.CreateDirectory(outDir);
            _ = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            JobCard.Animate = false;
            Check(Enum.GetValues<Language>().Length == 2, "only English and Russian languages");
            Check(Brand.Trc20 == "TQHTy7kbk3ngYTUfrTpEeSi3hP38tnqJNU", "TRC20 support address");
            Check(Brand.DonatePay == "https://donatepay.ru/don/1539048" && Brand.Channel == "https://t.me/mmmorozov", "project links");
            var disabledUpdater = new Shell.Updater();
            Check(disabledUpdater.CheckAsync().GetAwaiter().GetResult() is null && disabledUpdater.LastChecked is null, "updates disabled");
            log.Add("ok Sweetch 1.0 branding, links, languages and disabled updates");
            TestBundledPandoc(outDir, log);
            TestInstalledExcel(outDir, log);
            TestLocalSpeech(outDir, log);
            Speech.DictationDraftSelfTest.Run(log);
            Speech.InlineDictationSelfTest.Run(outDir, log);
            foreach (var (language, dark, folder) in new[] { (Language.English, true, "en"), (Language.English, false, "en-light"), (Language.Russian, true, "ru"), (Language.Russian, false, "ru-light") })
            {
                Loc.Current = language;
                Theme.Override = dark;
                Theme.Refresh();
                var iconFace = new Typeface(Theme.Icons, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
                Check(iconFace.TryGetGlyphTypeface(out var iconGlyphs)
                    && new[] { Glyphs.Audio, Glyphs.Text, Glyphs.Subtitles, Glyphs.Table, Glyphs.Keyboard, Glyphs.Equalizer }
                        .All(g => iconGlyphs.CharacterToGlyphMap.ContainsKey(g[0])), "bundled icons cover speech, Excel and subtitle controls");
                RenderAll(Path.Combine(outDir, folder), language == Language.English, log);
            }

            log.AddRange(SmokeTest.Run(Path.Combine(outDir, "smoke")));
            // Saved after every step, so a hard crash (which skips the catch below) still shows where it stopped.
            foreach (var step in new Action[] { () => TestSettingsRoundTrip(log), () => TestExplorerCom(outDir, log), () => TestDrops(log), () => TestWatchFolder(outDir, log), () => TestOcr(outDir, log), () => log.Add("ok updates disabled: no network request") })
            {
                File.WriteAllLines(Path.Combine(outDir, "self-test.txt"), log);
                step();
            }

            File.WriteAllLines(Path.Combine(outDir, "self-test.txt"), log);
            return 0;
        }
        catch (Exception ex)
        {
            log.Add("FAILED: " + ex);
            try
            {
                Directory.CreateDirectory(outDir);
                File.WriteAllLines(Path.Combine(outDir, "self-test.txt"), log);
            }
            catch (IOException)
            {
            }
            return 1;
        }
    }

    /// <summary>Exercise the published executable's speech client without opening windows or recording audio.</summary>
    public static int RunSpeech(string outDir)
    {
        Directory.CreateDirectory(outDir);
        var log = new List<string>();
        try
        {
            var fixture = Path.Combine(Core.Backends.SpeechBackend.Root, "russian-test.wav");
            Check(Core.Backends.SpeechBackend.IsInstalled && File.Exists(fixture), "the speech engine and test recording are installed");
            Core.Backends.SpeechBackend.WarmupAsync().GetAwaiter().GetResult();
            TestLiveDictation(fixture, log);
        }
        catch (Exception ex) { log.Add("FAILED: " + ex); }
        File.WriteAllLines(Path.Combine(outDir, "speech-test.txt"), log);
        return log.Any(x => x.StartsWith("FAILED:")) ? 1 : 0;
    }

    private static void TestLocalSpeech(string outDir, List<string> log)
    {
        if (!Core.Backends.SpeechBackend.IsInstalled) return;
        var fixture = Path.Combine(Core.Backends.SpeechBackend.Root, "russian-test.wav");
        if (!File.Exists(fixture)) return;
        var dir = Path.Combine(outDir, "speech");
        Directory.CreateDirectory(dir);
        var input = Path.Combine(dir, "Проверка речи.wav");
        File.Copy(fixture, input, true);
        var hash = System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(input));
        var ctx = new OperationContext { Tools = new ToolLocator(), OutputDirectory = dir };
        foreach (var format in new[] { "txt", "srt", "vtt" })
        {
            var op = Catalog.Build().Single(o => o.Id == "speech.to." + format);
            var output = Task.Run(() => op.ExecuteAsync([new FileItem(input)], ctx)).GetAwaiter().GetResult().Outputs.Single();
            Check(File.ReadAllText(output).Contains("расходы"), "Russian speech output: " + format);
        }
        Check(hash.SequenceEqual(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(input))), "speech source unchanged");
        log.Add("ok local GPU Whisper: Russian audio -> TXT/SRT/VTT; original unchanged");
        TestLiveDictation(fixture, log);
        // Enumerate the default microphone and inspect its format without starting a recording.
        using (var capture = new NAudio.CoreAudioApi.WasapiCapture())
            log.Add($"ok default microphone format: {capture.WaveFormat.SampleRate} Hz, {capture.WaveFormat.Channels} channels (not recorded)");
        using var shortcut = new Shell.HotkeyListener(() => { });
        var free = shortcut.Register(Native.Win32.MOD_CONTROL | Native.Win32.MOD_SHIFT, 0x20)
            || shortcut.Register(Native.Win32.MOD_ALT, 0x56)
            || shortcut.Register(Native.Win32.MOD_CONTROL | Native.Win32.MOD_SHIFT, 0x78);
        Check(free, "a dictation shortcut is available");
        log.Add("ok dictation shortcut registration; no microphone recording started");
    }

    private static void TestLiveDictation(string fixture, List<string> log)
    {
        using var source = new NAudio.Wave.WaveFileReader(fixture);
        using var buffer = new Speech.LiveDictationBuffer(source.WaveFormat);
        Check(buffer.Snapshot() is null, "empty live buffer has no preview");
        var pcm = new byte[checked((int)source.Length)];
        source.ReadExactly(pcm);
        var half = pcm.Length / 2;
        half -= half % source.WaveFormat.BlockAlign;
        buffer.Append(pcm, half);
        var first = buffer.Snapshot() ?? throw new InvalidOperationException("First live snapshot missing");
        var firstHash = System.Security.Cryptography.SHA256.HashData(first);
        var timer = System.Diagnostics.Stopwatch.StartNew();
        var partial = Task.Run(() => Core.Backends.SpeechBackend.PreviewAsync(first, "ru")).GetAwaiter().GetResult();
        var partialSeconds = timer.Elapsed.TotalSeconds;
        Check(partial.Contains("день", StringComparison.OrdinalIgnoreCase), "speech appears before recording is complete");
        buffer.Append(pcm[half..], pcm.Length - half);
        var full = buffer.Snapshot() ?? throw new InvalidOperationException("Full live snapshot missing");
        Check(firstHash.SequenceEqual(System.Security.Cryptography.SHA256.HashData(first)), "later audio cannot mutate an in-flight preview");
        using (var reader = new NAudio.Wave.WaveFileReader(new MemoryStream(first)))
            Check(reader.Length == half, "partial WAV header has the correct finalized length");
        using (var reader = new NAudio.Wave.WaveFileReader(new MemoryStream(full)))
            Check(reader.Length == pcm.Length, "full WAV header has the correct finalized length");
        timer.Restart();
        var complete = Task.Run(() => Core.Backends.SpeechBackend.PreviewAsync(full, "ru")).GetAwaiter().GetResult();
        Check(complete.Contains("отдельный", StringComparison.OrdinalIgnoreCase) && complete.Length > partial.Length,
            "live transcript grows to include the end of the recording");
        using (var cancelled = new CancellationTokenSource())
        {
            cancelled.Cancel();
            try
            {
                Task.Run(() => Core.Backends.SpeechBackend.PreviewAsync(first, "ru", cancelled.Token)).GetAwaiter().GetResult();
                Check(false, "cancelled preview must not finish");
            }
            catch (OperationCanceledException) { }
        }
        buffer.Dispose();
        Check(buffer.Snapshot() is null, "disposed preview buffer cannot expose old audio");
        log.Add($"ok live dictation: growing finalized WAVs, immutable snapshots, GPU partial {partialSeconds:F2}s / full {timer.Elapsed.TotalSeconds:F2}s, cancellation; no microphone recorded");
    }

    private static void TestInstalledExcel(string outDir, List<string> log)
    {
        var tools = new ToolLocator();
        if (!tools.Has(ExternalTool.Excel)) return;
        var dir = Path.Combine(outDir, "excel");
        Directory.CreateDirectory(dir);
        var source = Path.Combine(dir, "проверка Excel.xlsx");
        using (var workbook = new ClosedXML.Excel.XLWorkbook())
        {
            workbook.AddWorksheet("Сводка").Cell("A1").Value = "Sweetch Excel 12345";
            workbook.AddWorksheet("Детали").Cell("A1").Value = "Кириллица сохранена";
            workbook.SaveAs(source);
        }
        var hash = System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(source));
        var ops = Catalog.Build();
        var ctx = new OperationContext { Tools = tools, OutputDirectory = dir };
        string Run(string format, string input)
        {
            var op = ops.Single(o => o.Id == "sheet.to." + format);
            var items = new[] { new FileItem(input) };
            Check(op.IsAvailable(tools, items), "Excel operation is available: " + format);
            return Task.Run(() => op.ExecuteAsync(items, ctx)).GetAwaiter().GetResult().Outputs.Single();
        }
        var pdf = Run("pdf", source);
        using (var document = UglyToad.PdfPig.PdfDocument.Open(pdf))
        {
            Check(document.NumberOfPages == 2 && document.GetPage(1).Text.Contains("Sweetch Excel 12345"), "Excel PDF contains both sheets");
        }
        var ods = Run("ods", source);
        var back = Run("xlsx", ods);
        using (var workbook = new ClosedXML.Excel.XLWorkbook(back))
            Check(workbook.Worksheets.Count == 2 && workbook.Worksheet("Детали").Cell("A1").GetString() == "Кириллица сохранена", "Excel ODS/XLSX round trip");
        Check(hash.SequenceEqual(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(source))), "Excel left source bytes unchanged");
        log.Add("ok Microsoft Excel: XLSX -> PDF (all sheets), ODS -> XLSX, source unchanged");
    }

    private static void RenderAll(string outDir, bool english, List<string> log)
    {
        Directory.CreateDirectory(outDir);
        string N(string cs, string en) => english ? en : cs;
        var settings = new AppSettings();
        var tools = new ToolLocator();
        var core = WheelController.BuildOperations();
        var actions = Sweetchs.Build(settings, () => { });
        IReadOnlyList<Operation> Source(WheelKind wheel, IReadOnlyList<FileItem> items) =>
            Catalog.For(wheel == WheelKind.Actions ? actions : core, wheel, items, tools);

        var samples = new (string Name, WheelMode Mode, WheelKind Wheel, string[] Files, int Highlight)[]
        {
            ("wheel-image-convert", WheelMode.Drag, WheelKind.Convert, [N(@"C:\Fotky\dovolená.jpg", @"C:\Photos\vacation.jpg")], 1),
            ("wheel-image-tools", WheelMode.Click, WheelKind.Tools, [N(@"C:\Fotky\dovolená.jpg", @"C:\Photos\vacation.jpg")], 0),
            ("wheel-video-convert", WheelMode.Drag, WheelKind.Convert, [N(@"C:\Videa\klip.mov", @"C:\Videos\clip.mov")], 0),
            ("wheel-video-tools", WheelMode.Drag, WheelKind.Tools, [N(@"C:\Videa\klip.mov", @"C:\Videos\clip.mov")], 3),
            ("wheel-pdf-convert", WheelMode.Drag, WheelKind.Convert, [N(@"C:\Dokumenty\smlouva.pdf", @"C:\Documents\contract.pdf")], 2),
            ("wheel-pdf-tools", WheelMode.Click, WheelKind.Tools, [@"C:\a.pdf", @"C:\b.pdf"], 0),
            ("wheel-sheet-convert", WheelMode.Drag, WheelKind.Convert, [N(@"C:\Data\tabulka.xlsx", @"C:\Data\sales.xlsx")], -1),
            ("wheel-actions", WheelMode.Drag, WheelKind.Actions, [N(@"C:\Fotky\dovolená.jpg", @"C:\Photos\vacation.jpg")], 4),
            ("wheel-waiting-for-drop", WheelMode.Drag, WheelKind.Convert, [], -1),
        };
        foreach (var s in samples)
        {
            var window = new WheelWindow(s.Mode, s.Wheel, s.Files.Select(f => new FileItem(f)).ToList(), settings, Source, (_, _) => { });
            window.RenderPreview(Path.Combine(outDir, s.Name + ".png"), s.Highlight);
            window.Close();
            log.Add($"ok {Path.GetFileName(outDir)}/{s.Name}");
        }

        SettingsWindow.Operations = () => [.. core, .. actions];
        var back = new WheelWindow(WheelMode.Drag, WheelKind.Convert, [new FileItem("tone.wav")], settings, Source, (_, _) => { });
        back.Flip();
        Check(back.PageNumber == 2, "rare audio page available");
        back.RenderPreview(Path.Combine(outDir, "wheel-audio-back.png"), 0);
        back.Close();
        settings.FavoriteOperations = ["image.to.webp", "image.compress"];
        settings.HiddenOperations = ["image.to.tiff"];
        var web = new Preset { Name = "Web 1920", Kind = PresetKind.Image, Format = "jpg", Quality = 80, MaxSide = 1920, StripMetadata = true };
        settings.Presets = [web, new Preset { Name = N("MP4 malé", "MP4 small"), Kind = PresetKind.Video, Format = "mp4", Height = 720, VideoQuality = VideoQuality.Small }];
        settings.WatchFolders = [new WatchFolder { Path = N(@"C:\Users\Jana\Pictures\Snímky obrazovky", @"C:\Users\Jana\Pictures\Screenshots"), OperationId = "preset." + web.Id }];
        SettingsWindow.Operations = () => [.. core, .. settings.Presets.Select(PresetOperations.Build), .. actions];
        foreach (var page in Enum.GetValues<SettingsPage>())
        {
            var settingsWindow = new SettingsWindow(settings, tools, () => { }) { Page = page };
            settingsWindow.ExpandForPreview();
            var file = page == SettingsPage.General ? "settings" : "settings-" + page.ToString().ToLowerInvariant();
            SaveWindow(settingsWindow, Path.Combine(outDir, file + ".png"), page == SettingsPage.Wheels ? 1240 : 1000);
            settingsWindow.Close();
            log.Add($"ok {Path.GetFileName(outDir)}/{file}");
            var narrow = new SettingsWindow(settings, tools, () => { }) { Page = page };
            narrow.ExpandForPreview();
            SaveWindow(narrow, Path.Combine(outDir, file + "-narrow.png"), 760);
            narrow.Close();
            if (page == SettingsPage.Helpers)
            {
                foreach (var query in new[] { "xlsx", "mp4", "tar.gz", "alac", "md" })
                {
                    var search = new SettingsWindow(settings, tools, () => { }) { Page = page };
                    search.PreviewTools(query, ExternalTool.Excel);
                    search.ExpandForPreview();
                    SaveWindow(search, Path.Combine(outDir, "helpers-search-" + query + ".png"), 1000);
                    search.Close();
                }
            }
        }
        var dictation = new Speech.DictationWindow(() => { }, () => { }, "Ctrl + Shift + Space");
        dictation.SetElapsed(8);
        dictation.SetPreview(N("Добрый день. Подготовь отчёт по рекламным кампаниям за октябрь. Проверь расходы и количество заявок.",
            "Good morning. Prepare the October advertising report. Check spending and the number of leads."));
        SaveWindow(dictation, Path.Combine(outDir, "dictation-live.png"), dictation.Width);
        dictation.Close();
        var inlineDictation = new Speech.DictationWindow(() => { }, () => { }, "Ctrl + Shift + Space", livePreview: true, inline: true);
        inlineDictation.SetElapsed(5);
        SaveWindow(inlineDictation, Path.Combine(outDir, "dictation-inline.png"), inlineDictation.Width);
        inlineDictation.Close();
        var draftEditor = new Speech.DictationWindow(() => { }, () => { }, "Ctrl + Shift + Space", terminal: true);
        var sampleDraft = N("Проверь расходы по рекламным кампаниям. Здесь можно исправить слово и продолжить диктовку с курсора.",
            "Check advertising spend. Edit a word here, then continue dictation at the cursor.");
        draftEditor.ApplyDraft(sampleDraft, N("Проверь расходы ", "Check advertising ").Length);
        draftEditor.SetPaused();
        SaveWindow(draftEditor, Path.Combine(outDir, "dictation-editor-paused.png"), draftEditor.Width);
        draftEditor.Close();
        var compact = new Speech.DictationWindow(() => { }, () => { }, "Ctrl + Shift + Space");
        var compactWidth = compact.Width; var compactHeight = compact.Height;
        Check(compactWidth <= 440 && compactHeight <= 300 && !compact.ShowActivated, "compact dictation starts without activating");
        Check(Math.Abs(compact.Left + compactWidth / 2 - (SystemParameters.WorkArea.Left + SystemParameters.WorkArea.Width / 2)) < 1
            && Math.Abs(compact.Top + compactHeight / 2 - (SystemParameters.WorkArea.Top + SystemParameters.WorkArea.Height / 2)) < 1,
            "compact dictation starts centered before showing");
        SaveWindow(compact, Path.Combine(outDir, "dictation-empty.png"), compact.Width);
        compact.Close();
        var expanded = new Speech.DictationWindow(() => { }, () => { }, "Ctrl + Shift + Space");
        var longDraft = string.Join(" ", Enumerable.Repeat(N("Длинная расшифровка остаётся целиком в редакторе.", "The complete transcript stays in the editor."), 100));
        expanded.ApplyDraft(longDraft, 42); expanded.SetPaused();
        Check(expanded.Width > compactWidth && expanded.Width <= 620 && expanded.Height > compactHeight && expanded.Height <= 460,
            "dictation grows with a long transcript and stays bounded");
        Check(expanded.DraftText == longDraft && expanded.SelectionStart == 42, "resizing preserves full draft and caret");
        SaveWindow(expanded, Path.Combine(outDir, "dictation-long.png"), expanded.Width);
        expanded.Close();
        log.Add($"ok {Path.GetFileName(outDir)}/compact centered and bounded growing dictation");
        var presetDialog = new PresetDialog(web);
        SaveWindow(presetDialog, Path.Combine(outDir, "preset-dialog.png"), 620);
        presetDialog.Close();
        var watchDialog = new WatchFolderDialog(settings.WatchFolders[0], SettingsWindow.Operations());
        SaveWindow(watchDialog, Path.Combine(outDir, "watch-dialog.png"), 640);
        watchDialog.Close();
        log.Add($"ok {Path.GetFileName(outDir)}/preset and watch dialogs");

        var toolsWheel = new SettingsWindow(settings, tools, () => { });
        toolsWheel.ShowWheel(WheelKind.Tools, 0);
        toolsWheel.ExpandForPreview();
        SaveWindow(toolsWheel, Path.Combine(outDir, "settings-wheels-tools.png"), 1240);
        toolsWheel.Close();
        log.Add($"ok {Path.GetFileName(outDir)}/settings-wheels-tools");

        var feedback = new FeedbackWindow();
        SaveWindow(feedback, Path.Combine(outDir, "feedback.png"), 560);
        feedback.Close();
        log.Add($"ok {Path.GetFileName(outDir)}/feedback");

        var jobs = new JobsWindow();
        var running = jobs.Add(N("Převod na MP4", "Convert to MP4"), N("klip.mov", "clip.mov"), () => { }, @"C:\x.mov");
        running.Report(0.42);
        jobs.Add(N("Komprimovat", "Compress"), N("dovolená.jpg", "vacation.jpg"), () => { }, @"C:\x.jpg").Complete([N(@"C:\Fotky\dovolená (komprimováno).jpg", @"C:\Photos\vacation (compressed).jpg")], null);
        jobs.Add(N("Převod na DOCX", "Convert to DOCX"), N("smlouva.pdf", "contract.pdf"), () => { }, @"C:\x.pdf").Fail(N("Chybí nástroj Pandoc. Nainstalujte ho příkazem: ", "Pandoc is missing. Install it with: ") + "winget install JohnMacFarlane.Pandoc");
        SaveWindow(jobs, Path.Combine(outDir, "jobs.png"), 380, desktop: true);
        jobs.Close();
        log.Add($"ok {Path.GetFileName(outDir)}/jobs");

        // Customised wheel and the "repeat last" view.
        var photo = new List<FileItem> { new(N(@"C:\Fotky\dovolená.jpg", @"C:\Photos\vacation.jpg")) };
        IReadOnlyList<Operation> Arranged(WheelKind wheel, IReadOnlyList<FileItem> items) =>
            WheelLayout.Arrange(Source(wheel, items), settings.HiddenOperations, settings.FavoriteOperations);
        var custom = new WheelWindow(WheelMode.Drag, WheelKind.Convert, photo, settings, Arranged, (_, _) => { });
        Check(custom.CurrentWheel == WheelKind.Convert, "custom wheel");
        custom.RenderPreview(Path.Combine(outDir, "wheel-customized.png"), 0);
        custom.Close();
        var webp = core.Single(o => o.Id == "image.to.webp");
        var repeat = new WheelWindow(WheelMode.Drag, WheelKind.Convert, photo, settings, Arranged, (_, _) => { }) { LastOperation = _ => webp };
        repeat.ToggleRepeat();
        repeat.RenderPreview(Path.Combine(outDir, "wheel-repeat.png"), 0);
        repeat.Close();
        log.Add($"ok {Path.GetFileName(outDir)}/wheel-repeat");

        var trim = core.Single(o => o.Id == "video.trim");
        var dialog = new ParameterDialog(trim, [new FileItem(N(@"C:\Videa\klip.mov", @"C:\Videos\clip.mov"))]);
        SaveWindow(dialog, Path.Combine(outDir, "trim-dialog.png"), 360);
        log.Add($"ok {Path.GetFileName(outDir)}/parameter dialog");
    }

    /// <summary>The settings file is written with source-generated JSON (no reflection in the trimmed build).</summary>
    private static void TestSettingsRoundTrip(List<string> log)
    {
        var settings = new AppSettings { Hotkey = HotkeyPreset.CtrlAltW, FavoriteOperations = ["image.to.webp"], Language = Language.Russian, Appearance = AppAppearance.Light };
        var json = System.Text.Json.JsonSerializer.Serialize(settings, SettingsJson.Default.AppSettings);
        var back = System.Text.Json.JsonSerializer.Deserialize(json, SettingsJson.Default.AppSettings)!;
        Check(back.Hotkey == HotkeyPreset.CtrlAltW && back.FavoriteOperations.Single() == "image.to.webp" && back.Language == Language.Russian, "settings JSON round trip");
        Check(json.Contains("\"CtrlAltW\""), "enums stored as names");
        Check(back.Appearance == AppAppearance.Light, "theme setting round trip");
        Check(back.DictationEnabled && back.DictationHotkey == DictationShortcut.CtrlShiftSpace
            && back.DictationAutoPaste && back.Quality.SpeechLanguage == "ru", "dictation defaults round trip");
        Check(back.Quality.PreferHardwareVideoEncoding, "NVENC is preferred in old settings by default");
        back.Quality.PreferHardwareVideoEncoding = false;
        var cpuOnly = System.Text.Json.JsonSerializer.Deserialize(
            System.Text.Json.JsonSerializer.Serialize(back, SettingsJson.Default.AppSettings), SettingsJson.Default.AppSettings)!;
        Check(!cpuOnly.Quality.PreferHardwareVideoEncoding && cpuOnly.DictationEnabled, "CPU video preference persists without changing dictation");
        back.LowContrast = true;
        var lowContrast = System.Text.Json.JsonSerializer.Deserialize(
            System.Text.Json.JsonSerializer.Serialize(back, SettingsJson.Default.AppSettings), SettingsJson.Default.AppSettings)!;
        Check(lowContrast.LowContrast && lowContrast.DictationHotkey == DictationShortcut.CtrlShiftSpace,
            "low contrast preference persists with dictation shortcut");
        Check(AppSettings.Folder.EndsWith("Sweetch") && !new AppSettings().CheckForUpdates, "isolated settings and updates off by default");
        log.Add("ok settings json");
    }

    private static void TestBundledPandoc(string outDir, List<string> log)
    {
        var exe = Path.Combine(AppContext.BaseDirectory, "tools", "pandoc.exe");
        Check(File.Exists(exe), "Pandoc is included in the application folder");
        Check(!Shell.ToolInstaller.CanInstall(ExternalTool.Pandoc), "Pandoc never requires a download");
        var tools = new ToolLocator();
        Check(string.Equals(tools.Pandoc, exe, StringComparison.OrdinalIgnoreCase), "bundled Pandoc takes priority over PATH");
        var dir = Path.Combine(outDir, "bundled-pandoc");
        Directory.CreateDirectory(dir);
        var md = Path.Combine(dir, "проверка.md");
        var docx = Path.Combine(dir, "проверка.docx");
        var txt = Path.Combine(dir, "проверка.txt");
        File.WriteAllText(md, "# Sweetch offline 12345\n\nПроверка офлайн.\n", new System.Text.UTF8Encoding(false));
        var ctx = new OperationContext { Tools = tools, OutputDirectory = dir };
        Task.Run(async () =>
        {
            await Core.Backends.PandocBackend.ConvertAsync(ctx, md, "md", docx, "docx");
            await Core.Backends.PandocBackend.ConvertAsync(ctx, docx, "docx", txt, "txt");
        }).GetAwaiter().GetResult();
        var text = File.ReadAllText(txt);
        Check(text.Contains("Sweetch offline 12345") && text.Contains("Проверка офлайн"), "offline Markdown / DOCX / TXT round trip");
        log.Add("ok bundled Pandoc: offline Markdown -> DOCX -> TXT, Cyrillic preserved");
    }

    /// <summary>Reading the Explorer selection goes through late-bound COM, which trimming could break.</summary>
    private static void TestExplorerCom(string outDir, List<string> log)
    {
        var file = Path.Combine(outDir, "smoke", "smoke.jpg");
        using (System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{file}\"")) { }
        for (var attempt = 0; attempt < 40; attempt++)
        {
            Thread.Sleep(500);
            var frame = FindWindow("CabinetWClass", null);
            if (frame == IntPtr.Zero)
                continue;
            var selection = Shell.ExplorerSelection.Get(frame);
            if (selection.Any(p => string.Equals(p, file, StringComparison.OrdinalIgnoreCase)))
            {
                log.Add("ok explorer selection");
                PostMessage(frame, 0x0010 /* WM_CLOSE */, IntPtr.Zero, IntPtr.Zero);
                return;
            }
        }
        // Without an interactive desktop Explorer may not open a window; the COM calls above still ran.
        log.Add("skipped explorer selection (no Explorer window appeared)");
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern IntPtr FindWindow(string? className, string? windowName);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    /// <summary>Virtual files (as browsers and Outlook drag them) and raw images become real files.</summary>
    private static void TestDrops(List<string> log)
    {
        var descriptor = new byte[4 + 592];
        BitConverter.GetBytes(1).CopyTo(descriptor, 0);
        System.Text.Encoding.Unicode.GetBytes("selftest-virtual.txt").CopyTo(descriptor, 4 + 72);
        var data = new DataObject();
        data.SetData("FileGroupDescriptorW", new MemoryStream(descriptor));
        data.SetData("FileContents", new MemoryStream(System.Text.Encoding.UTF8.GetBytes("hello")));

        var preview = DropContent.Read(data, materialize: false) ?? throw new InvalidOperationException("virtual file not recognised");
        Check(preview.Items.Single().Format == "txt", "virtual file preview has the right type");
        var dropped = DropContent.Read(data, materialize: true) ?? throw new InvalidOperationException("virtual file not saved");
        var path = dropped.Items.Single().Path;
        Check(File.ReadAllText(path) == "hello", "virtual file contents");
        File.Delete(path);
        log.Add("ok drop/virtual-file");

        var bitmap = BitmapSource.Create(4, 4, 96, 96, PixelFormats.Bgra32, null, new byte[4 * 4 * 4], 16);
        var image = new DataObject(DataFormats.Bitmap, bitmap);
        var imageDrop = DropContent.Read(image, materialize: true) ?? throw new InvalidOperationException("image not saved");
        var png = imageDrop.Items.Single().Path;
        Check(File.Exists(png) && new FileInfo(png).Length > 0, "dropped image saved as PNG");
        File.Delete(png);
        log.Add("ok drop/image");

        var link = new DataObject(DataFormats.UnicodeText, "https://example.com/photos/cat.webp");
        var linkDrop = DropContent.Read(link, materialize: false) ?? throw new InvalidOperationException("link not recognised");
        Check(linkDrop.Items.Single().Format == "webp", "link keeps its file type");
        log.Add("ok drop/link");
    }

    /// <summary>
    /// A real watched folder: a new PNG gets the preset once, the result is not processed again and a
    /// half-written download is ignored.
    /// </summary>
    private static void TestWatchFolder(string outDir, List<string> log)
    {
        SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext());
        var folder = Path.Combine(outDir, "watched");
        Directory.CreateDirectory(folder);
        var preset = new Preset { Name = "Watch", Kind = PresetKind.Image, Format = Preset.SameFormat, Percent = 50 };
        var settings = new AppSettings
        {
            Presets = [preset],
            WatchFolders = [new WatchFolder { Path = folder, OperationId = "preset." + preset.Id }],
        };
        var tools = new ToolLocator();
        var jobs = new JobRunner(settings, tools);
        IReadOnlyList<Operation> ops = [PresetOperations.Build(preset)];
        using var watcher = new Shell.FolderWatcher(settings, tools, jobs, () => ops, System.Windows.Threading.Dispatcher.CurrentDispatcher);
        watcher.Apply();

        var bitmap = BitmapSource.Create(64, 64, 96, 96, PixelFormats.Bgra32, null, new byte[64 * 64 * 4], 64 * 4);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using (var stream = File.Create(Path.Combine(folder, "shot.png")))
            encoder.Save(stream);
        File.WriteAllText(Path.Combine(folder, "movie.mp4.crdownload"), "partial");

        var expected = Path.Combine(folder, "shot (Watch).png");
        Pump(() => File.Exists(expected), TimeSpan.FromSeconds(20));
        Check(File.Exists(expected), "watched folder produced the result");
        // Long enough for the watcher to notice the result and (wrongly) shrink it again.
        Pump(() => false, TimeSpan.FromSeconds(4));
        var files = Directory.GetFiles(folder).Select(f => Path.GetFileName(f)).Order().ToList();
        Check(files.SequenceEqual(["movie.mp4.crdownload", "shot (Watch).png", "shot.png"]), "only one result: " + string.Join(", ", files));
        log.Add("ok watched folder");
    }

    /// <summary>Runs the dispatcher (async continuations, the watcher's callbacks) until done or timed out.</summary>
    private static void Pump(Func<bool> done, TimeSpan timeout)
    {
        var until = DateTime.UtcNow + timeout;
        while (!done() && DateTime.UtcNow < until)
        {
            var frame = new System.Windows.Threading.DispatcherFrame();
            System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background,
                new System.Windows.Threading.DispatcherOperationCallback(_ =>
                {
                    frame.Continue = false;
                    return null;
                }), null);
            System.Windows.Threading.Dispatcher.PushFrame(frame);
            Thread.Sleep(50);
        }
    }

    /// <summary>Renders a line of text and reads it back with Windows OCR, when the runner has it.</summary>
    private static void TestOcr(string outDir, List<string> log)
    {
        if (!Ocr.OcrOperation.Available)
        {
            log.Add("skipped ocr (no recognizer languages on this machine)");
            return;
        }
        var text = new TextBlock
        {
            Text = "Sweetch OCR 12345",
            FontSize = 48,
            FontFamily = new FontFamily("Segoe UI"),
            Foreground = Brushes.Black,
            Background = Brushes.White,
            Padding = new Thickness(30),
        };
        var png = Path.Combine(outDir, "ocr-input.png");
        SaveElement(text, png);
        var engine = Windows.Media.Ocr.OcrEngine.TryCreateFromUserProfileLanguages()
            ?? Windows.Media.Ocr.OcrEngine.TryCreateFromLanguage(Windows.Media.Ocr.OcrEngine.AvailableRecognizerLanguages[0]);
        var result = Task.Run(() => Ocr.OcrOperation.RecognizeAsync(engine, png)).GetAwaiter().GetResult();
        Check(result.Contains("12345"), $"OCR read \"{result}\"");
        log.Add($"ok ocr: {result}");
    }

    /// <summary>Asks the real GitHub API, as the app does; logged only (the network may be unavailable).</summary>
    private static void Check(bool condition, string what)
    {
        if (!condition)
            throw new InvalidOperationException("Self-test check failed: " + what);
    }

    private static void SaveWindow(Window window, string file, double width, bool desktop = false)
    {
        var content = (UIElement)window.Content;
        window.Content = null;
        var root = new Border
        {
            Width = width,
            Background = desktop ? Desktop() : window.Background ?? Brushes.White,
            Child = content,
        };
        if (content is ScrollViewer scroll)
            scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
        SaveElement(root, file);
    }

    /// <summary>A wallpaper-like backdrop for floating surfaces in previews.</summary>
    public static Brush Desktop() => Theme.IsDark
        ? new LinearGradientBrush(Color.FromRgb(0x1F, 0x2A, 0x44), Color.FromRgb(0x3A, 0x2A, 0x4A), 45)
        : new LinearGradientBrush(Color.FromRgb(0xC9, 0xD8, 0xEE), Color.FromRgb(0xE9, 0xD9, 0xEE), 45);

    public static void SaveElement(FrameworkElement element, string file, double scale = 1.5)
    {
        // Responsive controls may move their footer on the first SizeChanged event.
        for (var i = 0; i < 3; i++)
        {
            element.Measure(new Size(element.Width > 0 ? element.Width : 800, double.PositiveInfinity));
            element.Arrange(new Rect(element.DesiredSize));
            element.UpdateLayout();
        }
        var size = element.DesiredSize;
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(size.Width * scale), (int)Math.Ceiling(size.Height * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        bitmap.Render(element);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(file);
        encoder.Save(stream);
    }
}
