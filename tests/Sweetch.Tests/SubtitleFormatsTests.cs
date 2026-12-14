using System.Text;
using Sweetch.Core;
using Sweetch.Core.Backends;
using Sweetch.Core.Operations;

namespace Sweetch.Tests;

public class SubtitleFormatsTests
{
    [Fact]
    public void Existing_srt_vtt_and_speech_writers_keep_text_and_timing()
    {
        var cues = new[] { new SubtitleBackend.Cue(TimeSpan.FromSeconds(1.25), TimeSpan.FromSeconds(2.5), "Привет, мир"),
            new SubtitleBackend.Cue(TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(4), "Привет, мир") };
        Assert.Equal(cues, SubtitleBackend.Parse(SubtitleBackend.ToSrt(cues)));
        Assert.Equal(cues, SubtitleBackend.Parse(SubtitleBackend.ToVtt(cues)));
        Assert.Equal("Привет, мир\n", SubtitleBackend.ToText(cues));
        Assert.Equal("[00:00:01] Привет, мир\n[00:00:03] Привет, мир\n", SubtitleBackend.ToTimedText(cues));
        Assert.Equal(cues, SubtitleBackend.ParseAss(SubtitleBackend.ToAss(cues)));
        var literal = new[] { cues[0] with { Text = "Сохрани {это} и C:\\Users" } };
        Assert.Equal(literal, SubtitleBackend.ParseAss(SubtitleBackend.ToAss(literal)));
        Assert.Throws<ConversionException>(() => SubtitleBackend.ToAss([cues[0] with { Text = "literal \\N" }]));
        Assert.Equal("ttml", Formats.KeyOf("subtitles.dfxp"));
        Assert.Equal("smi", Formats.KeyOf("subtitles.sami"));
    }

    [Fact]
    public void Ass_commas_lrc_offsets_sami_and_microdvd_are_parsed()
    {
        var ass = "[Events]\nFormat: Layer, Start, End, Text\nDialogue: 0,0:00:01.00,0:00:02.50,{\\i1}Привет,{\\i0} мир\\Nвторая\n";
        Assert.Equal(new SubtitleBackend.Cue(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2.5), "Привет, мир\nвторая"), SubtitleBackend.ParseAss(ass).Single());
        Assert.Empty(SubtitleBackend.ParseAss("[Events]\nFormat: Layer, Name, Text\nDialogue: 0,x,text"));
        var lrc = SubtitleBackend.ParseLrc("[00:01.00][00:02.00]слово\n[00:03.00]\n[offset:+500]");
        Assert.Equal(TimeSpan.FromSeconds(1.5), lrc[0].Start);
        Assert.Equal(TimeSpan.FromSeconds(3.5), lrc[1].End);
        Assert.Equal(new SubtitleBackend.Cue(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2.5), "Привет,\nмир"),
            SubtitleBackend.ParseSami("<SAMI><BODY><SYNC Start='1000'><P Class=RU>Привет,<br>мир<SYNC Start=2500><P>&nbsp;</BODY></SAMI>").Single());
        Assert.Equal(new SubtitleBackend.Cue(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2.48), "Привет,\nмир"),
            SubtitleBackend.ParseMicroDvd("{1}{1}25\n{25}{62}Привет,|мир\n").Single());
    }

    [Fact]
    public void Ttml_respects_frame_tick_rates_and_parent_offsets_without_inventing_end_times()
    {
        var ttml = """<tt xmlns="http://www.w3.org/ns/ttml" xmlns:ttp="http://www.w3.org/ns/ttml#parameter" ttp:frameRate="25" ttp:tickRate="100"><body><div begin="5s"><p begin="00:00:01:05" dur="50t">Привет,<br/>мир</p><p begin="2s">no end</p></div></body></tt>""";
        Assert.Equal(new SubtitleBackend.Cue(TimeSpan.FromSeconds(6.2), TimeSpan.FromSeconds(6.7), "Привет,\nмир"), SubtitleBackend.ParseTtml(ttml).Single());
        Assert.Throws<ConversionException>(() => SubtitleBackend.ParseTtml("<tt><body timeContainer='seq'><p begin='1s' end='2s'>x</p></body></tt>"));
    }

    [Fact]
    public async Task Encodings_outputs_bad_xml_and_cancellation_leave_sources_intact()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var dir = OutputPaths.TempDirectory();
        try
        {
            var ctx = new OperationContext { Tools = new ToolLocator(), OutputDirectory = dir };
            var input = Path.Combine(dir, "русский.srt");
            var text = "1\n00:00:01,000 --> 00:00:02,500\nСъешь ещё мягких булок\n";
            var bytes = Encoding.GetEncoding(1251).GetBytes(text);
            File.WriteAllBytes(input, bytes);
            var output = await SubtitleBackend.ToUtf8Async(new FileItem(input), ctx);
            Assert.Equal(text, await File.ReadAllTextAsync(output));
            Assert.Equal(bytes, await File.ReadAllBytesAsync(input));
            var timed = await SubtitleBackend.ConvertAsync(new FileItem(input), "timed", ctx);
            Assert.EndsWith(".txt", timed);
            Assert.StartsWith("[00:00:01] Съешь", await File.ReadAllTextAsync(timed));
            var western = Path.Combine(dir, "western.srt");
            File.WriteAllBytes(western, Encoding.GetEncoding(1252).GetBytes("Crème brûlée"));
            Assert.Equal("Crème brûlée", SubtitleBackend.ReadText(western));
            var xml = Path.Combine(dir, "broken.ttml");
            File.WriteAllText(xml, "<tt><body>");
            await Assert.ThrowsAsync<ConversionException>(() => SubtitleBackend.ConvertAsync(new FileItem(xml), "srt", ctx));
            using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => SubtitleBackend.ConvertAsync(new FileItem(input), "srt",
                new OperationContext { Tools = ctx.Tools, CancellationToken = cancelled.Token }));
            Assert.Empty(Directory.GetFiles(dir, "*.part.*"));
        }
        finally { OutputPaths.TryDelete(dir); }
    }

    [Fact]
    public async Task Video_embedded_subtitles_produce_srt_and_timed_text_with_clear_missing_track_error()
    {
        var tools = new ToolLocator();
        if (tools.Ffmpeg is not { } ffmpeg) return;
        var dir = OutputPaths.TempDirectory();
        try
        {
            var srt = Path.Combine(dir, "track.srt");
            File.WriteAllText(srt, "1\n00:00:00,100 --> 00:00:00,900\nПроверка субтитров\n\n");
            var video = Path.Combine(dir, "with-track.mkv");
            await ProcessRunner.RunAsync(ffmpeg, ["-hide_banner", "-nostdin", "-y", "-f", "lavfi", "-i", "color=black:s=160x120:d=1",
                "-i", srt, "-map", "0:v", "-map", "1:s", "-c:v", "libx264", "-c:s", "srt", video], default);
            var op = Catalog.Build().Single(o => o.Id == "video.subtitles");
            var ctx = new OperationContext { Tools = tools, OutputDirectory = Path.Combine(dir, "out") };
            var result = await op.ExecuteAsync([new FileItem(video)], ctx);
            Assert.Equal(2, result.Outputs.Count);
            Assert.Contains("Проверка субтитров", File.ReadAllText(result.Outputs[0]));
            Assert.Contains("[00:00:00] Проверка субтитров", File.ReadAllText(result.Outputs[1]));
            var plain = Path.Combine(dir, "no-track.mp4");
            await ProcessRunner.RunAsync(ffmpeg, ["-hide_banner", "-nostdin", "-y", "-f", "lavfi", "-i", "color=black:s=160x120:d=1", plain], default);
            var ex = await Assert.ThrowsAsync<ConversionException>(() => op.ExecuteAsync([new FileItem(plain)], ctx));
            Assert.Contains("no text subtitles", ex.Message);
        }
        finally { OutputPaths.TryDelete(dir); }
    }
}
