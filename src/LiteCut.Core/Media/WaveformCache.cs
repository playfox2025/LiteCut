using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using LiteCut.Core.Model;

namespace LiteCut.Core.Media;

/// <summary>
/// 波形缓存：调用 ffmpeg 把音轨解成 16 kHz 单声道 s16le，按 10 ms 桶算 RMS 峰值，
/// 写 <c>cache/waveforms/&lt;assetId&gt;.wfp</c>（SPEC §5.3 / 术语 27）。
/// 只用 ffmpeg 做解码，峰值计算在进程内完成，不链接任何解码库。
/// </summary>
public static class WaveformCache
{
    public const int BucketMs = 10;
    public const int SampleRate = 16000;
    private const int SamplesPerBucket = SampleRate / (1000 / BucketMs);
    private const int BytesPerBucket = SamplesPerBucket * 2;
    private static readonly byte[] Magic = "WFP1"u8.ToArray();

    public static string PathFor(string cacheDir, string assetId) =>
        Path.Combine(cacheDir, assetId + ".wfp");

    /// <summary>优先读缓存；没有就生成。任何失败返回空数组（不影响导入与时间轴）。</summary>
    public static async Task<float[]> LoadOrBuildAsync(
        string ffmpegPath, Asset asset, string cacheDir, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(asset.Id) || string.IsNullOrWhiteSpace(asset.Path)) return Array.Empty<float>();
        var path = PathFor(cacheDir, asset.Id);
        var cached = TryRead(path);
        if (cached is not null) return cached;

        var peaks = await BuildAsync(ffmpegPath, asset.Path, ct).ConfigureAwait(false);
        if (peaks.Length == 0) return peaks;
        try
        {
            Directory.CreateDirectory(cacheDir);
            Write(path, peaks);
        }
        catch
        {
            // 缓存写失败不影响播放/时间轴
        }
        return peaks;
    }

    public static async Task<float[]> BuildAsync(string ffmpegPath, string mediaPath, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(ffmpegPath) || !File.Exists(ffmpegPath)) return Array.Empty<float>();
        if (string.IsNullOrWhiteSpace(mediaPath) || !File.Exists(mediaPath)) return Array.Empty<float>();

        var psi = new ProcessStartInfo(ffmpegPath)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        psi.ArgumentList.Add("-hide_banner");
        psi.ArgumentList.Add("-nostdin");
        psi.ArgumentList.Add("-loglevel");
        psi.ArgumentList.Add("error");
        psi.ArgumentList.Add("-i");
        psi.ArgumentList.Add(mediaPath);
        psi.ArgumentList.Add("-map");
        psi.ArgumentList.Add("0:a:0");
        psi.ArgumentList.Add("-ac");
        psi.ArgumentList.Add("1");
        psi.ArgumentList.Add("-ar");
        psi.ArgumentList.Add(SampleRate.ToString());
        psi.ArgumentList.Add("-f");
        psi.ArgumentList.Add("s16le");
        psi.ArgumentList.Add("pipe:1");

        using var process = new Process { StartInfo = psi };
        try
        {
            if (!process.Start()) return Array.Empty<float>();
        }
        catch
        {
            return Array.Empty<float>();
        }

        var peaks = new List<float>(4096);
        var buffer = new byte[BytesPerBucket * 64];
        try
        {
            var stream = process.StandardOutput.BaseStream;
            var read = 0;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                read = await stream.ReadAsync(buffer.AsMemory(), ct).ConfigureAwait(false);
                if (read <= 0) break;
                for (var offset = 0; offset + BytesPerBucket <= read; offset += BytesPerBucket)
                {
                    double sum = 0;
                    for (var i = 0; i < SamplesPerBucket; i++)
                    {
                        var sample = BinaryPrimitives.ReadInt16LittleEndian(buffer.AsSpan(offset + i * 2, 2)) / 32768.0;
                        sum += sample * sample;
                    }
                    peaks.Add((float)Math.Min(1.0, Math.Sqrt(sum / SamplesPerBucket)));
                }
            }
        }
        catch
        {
            return Array.Empty<float>();
        }
        finally
        {
            try
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
            }
            catch
            {
                // ignore
            }
        }

        return peaks.ToArray();
    }

    public static float[]? TryRead(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var bytes = File.ReadAllBytes(path);
            if (bytes.Length < Magic.Length + 12) return null;
            if (!bytes.AsSpan(0, Magic.Length).SequenceEqual(Magic)) return null;
            var bucketMs = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(4));
            var rate = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(8));
            var count = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(12));
            if (bucketMs != BucketMs || rate != SampleRate || count < 0) return null;
            var expected = 16 + count * 4;
            if (bytes.Length < expected) return null;
            var peaks = new float[count];
            for (var i = 0; i < count; i++)
            {
                var value = BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(16 + i * 4));
                peaks[i] = float.IsFinite(value) ? Math.Clamp(value, 0, 1) : 0;
            }
            return peaks;
        }
        catch
        {
            return null;
        }
    }

    public static void Write(string path, float[] peaks)
    {
        using var stream = File.Create(path);
        stream.Write(Magic);
        Span<byte> header = stackalloc byte[12];
        BinaryPrimitives.WriteInt32LittleEndian(header, BucketMs);
        BinaryPrimitives.WriteInt32LittleEndian(header[4..], SampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(header[8..], peaks.Length);
        stream.Write(header);
        Span<byte> item = stackalloc byte[4];
        foreach (var peak in peaks)
        {
            BinaryPrimitives.WriteSingleLittleEndian(item, Math.Clamp(peak, 0, 1));
            stream.Write(item);
        }
    }
}
