using PdfSharp.Drawing;
using PdfSharp.Pdf;
using Sweetch.Core;
using Sweetch.Core.Backends;

namespace Sweetch.Tests;

public class PdfRenderingTests
{
    [Fact]
    public async Task Multipage_render_preserves_order_pixels_names_and_cleans_cancelled_output()
    {
        var dir = OutputPaths.TempDirectory();
        try
        {
            var input = Path.Combine(dir, "ordered.pdf");
            using (var pdf = new PdfDocument())
            {
                foreach (var color in new[] { XColors.Red, XColors.Green, XColors.Blue })
                {
                    var page = pdf.AddPage(); page.Width = XUnit.FromPoint(72); page.Height = XUnit.FromPoint(72);
                    using var graphics = XGraphics.FromPdfPage(page);
                    graphics.DrawRectangle(new XSolidBrush(color), 0, 0, 72, 72);
                }
                pdf.Save(input);
            }
            var progress = new InlineProgress();
            var ctx = new OperationContext { Tools = new ToolLocator(), OutputDirectory = Path.Combine(dir, "out"), Settings = new Settings { PdfDpi = 72 } };
            var folder = (await PdfBackend.RenderAsync(new FileItem(input), "png", ctx, progress)).Single();
            var files = Directory.GetFiles(folder).Order().ToArray();
            Assert.Equal(3, files.Length);
            var expected = new[] { SkiaSharp.SKColors.Red, SkiaSharp.SKColors.Green, SkiaSharp.SKColors.Blue };
            for (var i = 0; i < files.Length; i++)
            {
                Assert.EndsWith($"- {i + 1}.png", files[i]);
                using var bitmap = SkiaSharp.SKBitmap.Decode(files[i]);
                var pixel = bitmap.GetPixel(36, 36);
                Assert.InRange(Math.Abs(pixel.Red - expected[i].Red), 0, 1);
                Assert.InRange(Math.Abs(pixel.Green - expected[i].Green), 0, 1);
                Assert.InRange(Math.Abs(pixel.Blue - expected[i].Blue), 0, 1);
            }
            Assert.Equal(1, progress.Values.Last());
            using var cancelled = new CancellationTokenSource();
            var cancelledDir = Path.Combine(dir, "cancelled");
            var cancelContext = new OperationContext { Tools = ctx.Tools, Settings = ctx.Settings, OutputDirectory = cancelledDir, CancellationToken = cancelled.Token };
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => PdfBackend.RenderAsync(new FileItem(input), "png", cancelContext,
                new InlineProgress(_ => cancelled.Cancel())));
            Assert.Empty(Directory.EnumerateFileSystemEntries(cancelledDir));
        }
        finally { OutputPaths.TryDelete(dir); }
    }

    private sealed class InlineProgress(Action<double>? action = null) : IProgress<double>
    {
        public List<double> Values { get; } = [];
        public void Report(double value) { Values.Add(value); action?.Invoke(value); }
    }
}
