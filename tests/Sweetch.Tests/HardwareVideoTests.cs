using System.Globalization;
using System.Text.RegularExpressions;
using Sweetch.Core;
using Sweetch.Core.Backends;
using Xunit.Abstractions;

namespace Sweetch.Tests;

public class HardwareVideoTests(ITestOutputHelper log)
{
    [Fact]
    public void Hardware_preserves_filters_audio_and_explicit_cpu_preferences()
    {
        var settings = new Settings();
        var original = FfmpegBackend.CodecArgs("mp4", settings).ToList();
        var nvenc = FfmpegBackend.HardwareArguments(original, settings)!;
        Assert.Equal("h264_nvenc", nvenc[nvenc.IndexOf("-c:v") + 1]);
        Assert.Equal(settings.VideoCrf.ToString(CultureInfo.InvariantCulture), nvenc[nvenc.IndexOf("-cq") + 1]);
        Assert.DoesNotContain("-crf", nvenc);
        Assert.Equal(original[original.IndexOf("-vf") + 1], nvenc[nvenc.IndexOf("-vf") + 1]);
        Assert.Equal("aac", nvenc[nvenc.IndexOf("-c:a") + 1]);
        Assert.DoesNotContain("-hwaccel", nvenc);
        var slow = original.ToList(); slow[slow.IndexOf("-preset") + 1] = "slow";
        Assert.Null(FfmpegBackend.HardwareArguments(slow, settings));
        settings.PreferHardwareVideoEncoding = false;
        Assert.Null(FfmpegBackend.HardwareArguments(original, settings));
        Assert.Null(FfmpegBackend.HardwareArguments(["-c:v", "copy"], new Settings()));
        Assert.Null(FfmpegBackend.HardwareArguments(FfmpegBackend.CodecArgs("mp4", new Settings { VideoCrf = 0 }), new Settings()));
    }

    [Fact]
    public async Task Real_video_decodes_with_audio_and_quality_checked_against_cpu()
    {
        var tools = new ToolLocator();
        if (tools.Ffmpeg is not { } ffmpeg) return;
        var dir = OutputPaths.TempDirectory();
        try
        {
            var source = Path.Combine(dir, "source.mkv");
            await ProcessRunner.RunAsync(ffmpeg, ["-hide_banner", "-nostdin", "-y", "-f", "lavfi", "-i", "testsrc2=size=1280x720:rate=25:duration=3",
                "-f", "lavfi", "-i", "sine=frequency=440:duration=3", "-c:v", "ffv1", "-c:a", "pcm_s16le", "-shortest", source], default);
            var gpu = await Convert(source, "preferred", true);
            var cpu = await Convert(source, "cpu", false);
            var gpuInfo = await Decode(gpu);
            var cpuInfo = await Decode(cpu);
            Assert.Contains("h264", gpuInfo);
            Assert.Contains("aac", gpuInfo);
            Assert.Contains("libx264", cpuInfo);
            var gpuSsim = await Ssim(gpu);
            var cpuSsim = await Ssim(cpu);
            log.WriteLine($"NVENC preferred encoder: {(gpuInfo.Contains("h264_nvenc") ? "h264_nvenc" : "CPU fallback")}; SSIM={gpuSsim:F6}, CPU={cpuSsim:F6}; bytes={new FileInfo(gpu).Length}/{new FileInfo(cpu).Length}");
            Assert.True(gpuSsim > 0.95 && gpuSsim >= cpuSsim - 0.03, "Conservative NVENC quality must remain close on the synthetic moving reference.");

            // Deliberately force a real NVENC-only limitation: CPU x264 accepts 32x32, NVENC's minimum is larger.
            var tiny = Path.Combine(dir, "tiny.mkv");
            await ProcessRunner.RunAsync(ffmpeg, ["-hide_banner", "-nostdin", "-y", "-f", "lavfi", "-i", "testsrc2=size=32x32:duration=0.4", "-c:v", "ffv1", tiny], default);
            var fallback = await Convert(tiny, "fallback", true);
            Assert.Contains("libx264", await Decode(fallback));

            using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
            var cancelledOutput = Path.Combine(dir, "cancelled.mp4");
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => FfmpegBackend.RunAsync(
                new OperationContext { Tools = tools, CancellationToken = cancelled.Token }, [source],
                FfmpegBackend.CodecArgs("mp4", new Settings()), cancelledOutput, new Progress<double>()));

            async Task<string> Convert(string input, string subdir, bool hardware) =>
                await FfmpegBackend.ConvertAsync(new FileItem(input), "mp4", new OperationContext
                {
                    Tools = tools, OutputDirectory = Path.Combine(dir, subdir),
                    Settings = new Settings { PreferHardwareVideoEncoding = hardware },
                }, new Progress<double>());
            async Task<string> Decode(string input)
            {
                var lines = new List<string>();
                await ProcessRunner.RunAsync(ffmpeg, ["-hide_banner", "-nostdin", "-i", input, "-f", "null", "-"], default, line => lines.Add(line));
                return string.Join('\n', lines);
            }
            async Task<double> Ssim(string input)
            {
                var lines = new List<string>();
                await ProcessRunner.RunAsync(ffmpeg, ["-hide_banner", "-nostdin", "-i", source, "-i", input,
                    "-lavfi", "ssim", "-an", "-f", "null", "-"], default, line => lines.Add(line));
                var match = Regex.Match(string.Join('\n', lines), @"All:([0-9.]+)");
                Assert.True(match.Success);
                return double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
            }
        }
        finally { OutputPaths.TryDelete(dir); }
    }
}
