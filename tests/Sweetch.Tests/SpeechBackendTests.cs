using System.Security.Cryptography;
using Sweetch.Core;
using Sweetch.Core.Backends;
using Sweetch.Core.Operations;

namespace Sweetch.Tests;

public class SpeechBackendTests
{
    [Fact]
    public void Transcript_operations_apply_only_to_audio_and_video()
    {
        var ops = Catalog.Build().Where(op => op.Id.StartsWith("speech.")).ToList();
        Assert.Equal(4, ops.Count);
        foreach (var op in ops)
        {
            Assert.Contains(ExternalTool.Whisper, op.Requires);
            Assert.True(op.AppliesTo([new FileItem("recording.mp3")]));
            Assert.True(op.AppliesTo([new FileItem("meeting.mp4")]));
            Assert.False(op.AppliesTo([new FileItem("spreadsheet.xlsx")]));
            Assert.False(op.AppliesTo([new FileItem("photo.png")]));
        }
    }

    [Fact]
    public async Task Gpu_engine_exports_text_and_subtitles_without_changing_source()
    {
        var fixture = Path.Combine(SpeechBackend.Root, "russian-test.wav");
        if (!SpeechBackend.IsInstalled || !File.Exists(fixture)) return;
        var dir = OutputPaths.TempDirectory();
        try
        {
            var input = Path.Combine(dir, "Проверка ' $ речи.wav");
            File.Copy(fixture, input);
            var hash = SHA256.HashData(await File.ReadAllBytesAsync(input));
            var existing = Path.Combine(dir, "Проверка ' $ речи.txt");
            await File.WriteAllTextAsync(existing, "Do not overwrite this existing result");
            var context = new OperationContext { Tools = new ToolLocator(), OutputDirectory = dir };
            foreach (var extension in new[] { "txt", "srt", "vtt" })
            {
                var op = Catalog.Build().Single(op => op.Id == "speech.to." + extension);
                var items = new[] { new FileItem(input) };
                Assert.True(op.IsAvailable(context.Tools, items));
                var output = Assert.Single((await op.ExecuteAsync(items, context)).Outputs);
                Assert.NotEqual(existing, output);
                var text = await File.ReadAllTextAsync(output);
                Assert.Contains("расходы", text);
                if (extension != "txt") Assert.Contains(" --> ", text);
                if (extension == "vtt") Assert.StartsWith("WEBVTT", text);
            }
            Assert.Equal("Do not overwrite this existing result", await File.ReadAllTextAsync(existing));
            Assert.Equal(hash, SHA256.HashData(await File.ReadAllBytesAsync(input)));
            Assert.Empty(Directory.GetFiles(dir, "*.part.*"));
        }
        finally { OutputPaths.TryDelete(dir); }
    }

    [Fact]
    public async Task Invalid_audio_does_not_leave_partial_transcripts()
    {
        if (!SpeechBackend.IsInstalled) return;
        var dir = OutputPaths.TempDirectory();
        try
        {
            var input = Path.Combine(dir, "invalid.wav");
            await File.WriteAllTextAsync(input, "Not an audio file");
            await Assert.ThrowsAsync<ConversionException>(() => SpeechBackend.ConvertAsync(new FileItem(input), "txt",
                new OperationContext { Tools = new ToolLocator(), OutputDirectory = dir }));
            Assert.Single(Directory.GetFiles(dir));
        }
        finally { OutputPaths.TryDelete(dir); }
    }
}
