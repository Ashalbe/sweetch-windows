using System.IO;
using NAudio.Wave;

namespace Sweetch.App.Speech;

/// <summary>Bounded PCM copy for finalized WAV snapshots without reading the recording's open file.</summary>
internal sealed class LiveDictationBuffer(WaveFormat format) : IDisposable
{
    private readonly object _gate = new();
    private readonly MemoryStream _audio = new();
    private readonly long _maximumBytes = (long)format.AverageBytesPerSecond * 122;
    private bool _disposed;

    public void Append(byte[] data, int count)
    {
        lock (_gate)
        {
            if (_disposed) return;
            var length = (int)Math.Min(count, _maximumBytes - _audio.Length);
            length -= length % format.BlockAlign;
            if (length > 0) _audio.Write(data, 0, length);
        }
    }

    public byte[]? Snapshot()
    {
        byte[] pcm;
        lock (_gate)
        {
            if (_disposed || _audio.Length < format.AverageBytesPerSecond) return null;
            pcm = _audio.ToArray();
        }
        using var output = new MemoryStream();
        using (var writer = new WaveFileWriter(output, format)) writer.Write(pcm, 0, pcm.Length);
        return output.ToArray(); // MemoryStream permits ToArray after the writer closes it.
    }

    public void Dispose()
    {
        lock (_gate) { _disposed = true; _audio.Dispose(); }
    }
}
