using System.Globalization;

namespace Sweetch.Core.Backends;

public static partial class FfmpegBackend
{
    private static readonly SemaphoreSlim EncoderProbeLock = new(1, 1);
    private static readonly Dictionary<string, bool> EncoderProbes = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Prefer NVENC for ordinary H.264/HEVC conversions. Preserve slow compression and lossless CRF 0.</summary>
    public static List<string>? HardwareArguments(IEnumerable<string> arguments, Settings settings)
    {
        if (!settings.PreferHardwareVideoEncoding) return null;
        var args = arguments.ToList();
        var codecAt = args.IndexOf("-c:v");
        var crfAt = args.IndexOf("-crf");
        var presetAt = args.IndexOf("-preset");
        if (codecAt < 0 || codecAt + 1 >= args.Count || args[codecAt + 1] is not ("libx264" or "libx265")
            || crfAt < 0 || crfAt + 1 >= args.Count
            || !int.TryParse(args[crfAt + 1], NumberStyles.None, CultureInfo.InvariantCulture, out var quality)
            || quality is < 1 or > 51
            || (presetAt >= 0 && presetAt + 1 < args.Count && args[presetAt + 1] is "slow" or "slower" or "veryslow" or "placebo"))
            return null;
        var result = new List<string>();
        for (var i = 0; i < args.Count; i++)
        {
            switch (args[i])
            {
                case "-c:v":
                    result.AddRange(["-c:v", args[++i] == "libx264" ? "h264_nvenc" : "hevc_nvenc"]);
                    break;
                case "-preset":
                case "-x265-params":
                    i++;
                    break;
                case "-crf":
                    // CQ and CRF are different scales: prefer conservative CQ=N, without claiming equivalence.
                    result.AddRange(["-preset", "p5", "-rc", "vbr", "-cq", args[++i], "-b:v", "0"]);
                    break;
                default:
                    result.Add(args[i]);
                    break;
            }
        }
        return result;
    }

    private static async Task<bool> CanEncodeAsync(string ffmpeg, string encoder, CancellationToken ct)
    {
        var key = ffmpeg + "|" + encoder;
        await EncoderProbeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (EncoderProbes.TryGetValue(key, out var available)) return available;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(8));
            try
            {
                await ProcessRunner.RunAsync(ffmpeg,
                    ["-hide_banner", "-nostdin", "-f", "lavfi", "-i", "color=black:s=320x240:d=0.2",
                     "-frames:v", "3", "-c:v", encoder, "-f", "null", "-"], timeout.Token).ConfigureAwait(false);
                available = true;
            }
            catch (ConversionException) { available = false; }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { available = false; }
            EncoderProbes[key] = available;
            return available;
        }
        finally { EncoderProbeLock.Release(); }
    }
}
