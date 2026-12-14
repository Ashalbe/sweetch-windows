using System.Diagnostics;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using static Sweetch.Core.Loc;

namespace Sweetch.Core.Backends;

/// <summary>Client for the offline, loopback-only GPU Whisper service.</summary>
public static class SpeechBackend
{
    public static string Root => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Sweetch", "speech");
    public static string PythonPath => Path.Combine(Root, ".venv", "Scripts", "pythonw.exe");
    public static bool IsInstalled => OperatingSystem.IsWindows() && File.Exists(PythonPath)
        && File.Exists(Path.Combine(Root, "server.py")) && File.Exists(Path.Combine(Root, "models", "large-v3", "model.bin"));
    private static readonly HttpClient Http = new(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
    { Timeout = Timeout.InfiniteTimeSpan };
    private static readonly SemaphoreSlim Startup = new(1, 1);
    private static string Token => File.ReadAllText(Path.Combine(Root, "auth.key")).Trim();

    public static async Task<bool> IsRunningAsync(CancellationToken ct = default) =>
        await FindRunningAsync(ct).ConfigureAwait(false) is not null;

    private static async Task<Uri?> FindRunningAsync(CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(1));
        try
        {
            if (!File.Exists(Path.Combine(Root, "auth.key"))) return null;
            int port;
            using (var endpoint = new FileStream(Path.Combine(Root, "port"), FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete))
            using (var reader = new StreamReader(endpoint))
            {
                if (endpoint.Length is < 1 or > 5 || !int.TryParse(reader.ReadToEnd(), out port) || port is < 1 or > 65535)
                    return null;
            }
            var baseUri = new Uri($"http://127.0.0.1:{port}/");
            var nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(baseUri, "health"));
            request.Headers.Add("X-Sweetch-Nonce", nonce);
            using var response = await Http.SendAsync(request, timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return null;
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false));
            var valid = json.RootElement.ValueKind == JsonValueKind.Object
                && json.RootElement.TryGetProperty("service", out var service) && service.ValueKind == JsonValueKind.String
                && service.GetString() == "sweetch-speech"
                && json.RootElement.TryGetProperty("protocol", out var protocol) && protocol.ValueKind == JsonValueKind.Number
                && protocol.TryGetInt32(out var version) && version == 1
                && json.RootElement.TryGetProperty("proof", out var proof) && proof.ValueKind == JsonValueKind.String
                && CryptographicOperations.FixedTimeEquals(Convert.FromHexString(proof.GetString() ?? ""),
                    HMACSHA256.HashData(Encoding.UTF8.GetBytes(Token), Encoding.UTF8.GetBytes(nonce)));
            return valid ? baseUri : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException or IOException or FormatException) { return null; }
    }

    public static async Task EnsureStartedAsync(CancellationToken ct = default) =>
        _ = await GetEndpointAsync(ct).ConfigureAwait(false);

    private static async Task<Uri> GetEndpointAsync(CancellationToken ct)
    {
        if (!IsInstalled)
            throw new ConversionException(T("The local speech engine is not installed.", "Локальный движок распознавания речи не установлен."));
        if (await FindRunningAsync(ct).ConfigureAwait(false) is { } running) return running;
        await Startup.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (await FindRunningAsync(ct).ConfigureAwait(false) is { } existing) return existing;
            var start = new ProcessStartInfo(PythonPath) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Root };
            start.ArgumentList.Add(Path.Combine(Root, "server.py"));
            using var process = Process.Start(start);
            for (var i = 0; i < 30; i++)
            {
                await Task.Delay(500, ct).ConfigureAwait(false);
                if (await FindRunningAsync(ct).ConfigureAwait(false) is { } started) return started;
                if (process is not null && process.HasExited) break;
            }
            throw new ConversionException(T("The local speech engine could not start.", "Не удалось запустить локальный движок распознавания речи."));
        }
        finally { Startup.Release(); }
    }

    public static async Task WarmupAsync(CancellationToken ct = default)
    {
        var endpoint = await GetEndpointAsync(ct).ConfigureAwait(false);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(1));
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(endpoint, "warmup"));
        request.Headers.Add("X-Sweetch-Token", Token);
        using var response = await Http.SendAsync(request, timeout.Token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new ConversionException(T("Whisper could not load. Check available GPU memory.", "Не удалось загрузить Whisper. Проверьте свободную память видеокарты."));
    }

    public static async Task<string> TranscribeAsync(string path, string format, string language, CancellationToken ct = default)
    {
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return await TranscribeStreamAsync(input, format, language, ct).ConfigureAwait(false);
    }

    public static async Task<string> PreviewAsync(byte[] wave, string language, CancellationToken ct = default)
    {
        using var input = new MemoryStream(wave, writable: false);
        return await TranscribeStreamAsync(input, "text", language, ct).ConfigureAwait(false);
    }

    private static async Task<string> TranscribeStreamAsync(Stream input, string format, string language, CancellationToken ct)
    {
        if (format is not ("text" or "srt" or "vtt"))
            throw new ArgumentException("Unsupported transcript format", nameof(format));
        var endpoint = await GetEndpointAsync(ct).ConfigureAwait(false);
        using var form = new MultipartFormDataContent();
        form.Add(new StreamContent(input), "file", "input.media");
        form.Add(new StringContent("large-v3"), "model");
        form.Add(new StringContent(language), "language");
        form.Add(new StringContent(format), "response_format");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromHours(2));
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(endpoint, "v1/audio/transcriptions")) { Content = form };
        request.Headers.Add("X-Sweetch-Token", Token);
        using var response = await Http.SendAsync(request, timeout.Token).ConfigureAwait(false);
        var result = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new ConversionException(T("Local transcription failed. Check the audio and free GPU memory.", "Не удалось распознать речь. Проверьте запись и свободную память видеокарты.") + Environment.NewLine + result);
        return result;
    }

    public static async Task<string> ConvertAsync(FileItem item, string extension, OperationContext ctx)
    {
        var format = extension == "txt" ? "text" : extension;
        return await OutputPaths.ProduceAsync(ctx.OutputDirFor(item.Path), item.BaseName, extension, async output =>
        {
            var text = await TranscribeAsync(item.Path, format, ctx.Settings.SpeechLanguage, ctx.CancellationToken).ConfigureAwait(false);
            await File.WriteAllTextAsync(output, text, new UTF8Encoding(false), ctx.CancellationToken).ConfigureAwait(false);
        }).ConfigureAwait(false);
    }
}
