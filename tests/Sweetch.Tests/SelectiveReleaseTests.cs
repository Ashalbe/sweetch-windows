using PdfSharp.Pdf;
using PdfSharp.Drawing;
using PdfSharp.Pdf.IO;
using Sweetch.Core;
using Sweetch.Core.Backends;
using Sweetch.Core.Operations;

namespace Sweetch.Tests;

public class SelectiveReleaseTests
{
    [Fact]
    public void Coverage_keeps_alternatives_combined_helpers_and_native_routes()
    {
        var coverage = ToolCoverage.Build(Catalog.Build());
        Assert.Empty(ToolCoverage.For(coverage, ".PNG"));
        Assert.Contains(ExternalTool.Ffmpeg, ToolCoverage.For(coverage, "movie.mp4"));
        Assert.Contains(ExternalTool.Whisper, ToolCoverage.For(coverage, "movie.mp4"));
        Assert.Contains(coverage[ExternalTool.LibreOffice], g => g.Formats.Contains("xlsx") && g.Converts.Contains("PDF"));
        if (OperatingSystem.IsWindows())
            Assert.Contains(coverage[ExternalTool.Excel], g => g.Formats.Contains("xlsx") && g.Converts.Contains("PDF"));
        Assert.Contains(coverage[ExternalTool.Pandoc], g => g.Formats.Contains("doc") && g.Converts.Any(c => c.StartsWith("EPUB") && c.Contains("LibreOffice")));
        Assert.Contains(coverage[ExternalTool.LibreOffice], g => g.Formats.Contains("doc") && g.Converts.Any(c => c.StartsWith("EPUB") && c.Contains("Pandoc")));
        Assert.Contains(coverage[ExternalTool.Pandoc], g => g.Formats.Contains("md") && g.Converts.Any(c => c.StartsWith("PDF") && c.Contains("LibreOffice")));
        Assert.Equal([ExternalTool.Ffmpeg], ToolCoverage.For(coverage, "ALAC"));
        Assert.DoesNotContain(coverage[ExternalTool.Excel], g => g.Formats.Contains("xlsx") && g.Converts.Contains("CSV"));
        Assert.Equal("tar.gz", ToolCoverage.Normalize("archive.tar.gz"));
        Assert.Equal("tar.gz", ToolCoverage.Normalize("*.tar.gz"));
        Assert.Equal("jpg", ToolCoverage.Normalize("photo.JPEG"));
        Assert.Empty(ToolCoverage.For(coverage, "tar.gz"));
        Assert.False(ToolLocator.Pretending([]).Has(ExternalTool.Excel));
        Assert.True(ToolLocator.Pretending([ExternalTool.Excel]).Has(ExternalTool.Excel));
    }

    [Fact]
    public async Task Page_selection_preserves_order_duplicates_source_and_cancel_cleanup()
    {
        Assert.Equal([0, 1, 2, 4, 7, 8, 9], PdfBackend.ParsePages("1-3, 5; 8-", 10));
        foreach (var invalid in new[] { "", "abc", "0", "9-12", "3-2", "1/2", "1-2-3" })
            Assert.Throws<ConversionException>(() => PdfBackend.ParsePages(invalid, 10));
        var dir = OutputPaths.TempDirectory();
        try
        {
            var source = Path.Combine(dir, "source.pdf");
            using (var pdf = new PdfDocument())
            {
                foreach (var width in new[] { 300, 400, 500 }) pdf.AddPage().Width = XUnit.FromPoint(width);
                pdf.Save(source);
            }
            var hash = System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(source));
            var op = Catalog.Build().Single(o => o.Id == "pdf.pages");
            var result = await op.ExecuteAsync([new FileItem(source)], new OperationContext
            {
                Tools = ToolLocator.Pretending([]), OutputDirectory = dir,
                Parameters = new Dictionary<string, string> { ["pages"] = "3, 1, 3" },
            });
            using (var output = PdfReader.Open(result.Outputs.Single(), PdfDocumentOpenMode.Import))
                Assert.Equal(new[] { 500d, 300d, 500d }, output.Pages.Cast<PdfPage>().Select(p => p.Width.Point));
            Assert.Equal(hash, System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(source)));
            using var cancel = new CancellationTokenSource(); cancel.Cancel();
            var cancelDir = Path.Combine(dir, "cancelled");
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => op.ExecuteAsync([new FileItem(source)],
                new OperationContext { Tools = ToolLocator.Pretending([]), OutputDirectory = cancelDir, CancellationToken = cancel.Token }));
            Assert.True(!Directory.Exists(cancelDir) || Directory.GetFiles(cancelDir).Length == 0);
        }
        finally { OutputPaths.TryDelete(dir); }
    }

    [Theory]
    [InlineData("alac", "m4a", "alac")]
    [InlineData("wv", "wv", "wavpack")]
    [InlineData("tta", "tta", "tta")]
    [InlineData("ac3", "ac3", "ac3")]
    public async Task New_audio_formats_encode_decode_with_the_correct_codec(string format, string extension, string codec)
    {
        var tools = new ToolLocator();
        var ffmpeg = tools.Require(ExternalTool.Ffmpeg);
        var dir = OutputPaths.TempDirectory();
        try
        {
            var source = Path.Combine(dir, "tone.wav");
            await ProcessRunner.RunAsync(ffmpeg, ["-hide_banner", "-nostdin", "-y", "-f", "lavfi", "-i", "sine=frequency=440:duration=0.5", source], default);
            if (format == "wv")
            {
                var mp3 = Path.Combine(dir, "source.mp3");
                await ProcessRunner.RunAsync(ffmpeg, ["-hide_banner", "-nostdin", "-y", "-i", source, "-c:a", "libmp3lame", mp3], default);
                source = mp3; // Regression: MP3 decoder priming frame used to break WavPack on FFmpeg 9.
            }
            var result = await FfmpegBackend.ConvertAsync(new FileItem(source), format,
                new OperationContext { Tools = tools, OutputDirectory = dir }, new Progress<double>());
            Assert.Equal("." + extension, Path.GetExtension(result));
            var lines = new List<string>();
            await ProcessRunner.RunAsync(ffmpeg, ["-hide_banner", "-nostdin", "-i", result, "-f", "null", "-"], default, lines.Add);
            Assert.Contains("Audio: " + codec, string.Join('\n', lines));
            if (format != "alac")
            {
                var roundtrip = await FfmpegBackend.ConvertAsync(new FileItem(result), "wav",
                    new OperationContext { Tools = tools, OutputDirectory = dir }, new Progress<double>());
                Assert.True(new FileInfo(roundtrip).Length > 1000);
            }
        }
        finally { OutputPaths.TryDelete(dir); }
    }
}
