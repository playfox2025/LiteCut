using System.Diagnostics;

namespace LiteCut.Core.Media;

/// <summary>
/// 导入期代理转码：把视频压成 1920×1080 / 30 fps 的 H.264 轻量副本用于预览与播放（可在设置里改），
/// 导出仍使用原始素材；代理路径记录在工程文件（Asset.ProxyPath）里。
/// </summary>
public static class ProxyService
{
    public const int DefaultWidth = 1920;
    public const int DefaultHeight = 1080;
    public const int DefaultFps = 30;
    public const int MinWidth = 160, MaxWidth = 7680;
    public const int MinHeight = 160, MaxHeight = 4320;
    public const int MinFps = 1, MaxFps = 120;

    public static string PreviewPath(Model.Asset asset) =>
        !string.IsNullOrEmpty(asset.ProxyPath) && File.Exists(asset.ProxyPath) ? asset.ProxyPath : asset.Path;

    /// <summary>把尺寸/帧率归一成 ffmpeg 可接受的值（偶数尺寸、合理范围）。</summary>
    public static int NormalizeDimension(int value, int fallback, int min, int max) =>
        value < min || value > max ? fallback & ~1 : value & ~1;

    public static int NormalizeFps(int fps) =>
        fps < MinFps || fps > MaxFps ? DefaultFps : fps;

    public static IReadOnlyList<string> BuildArgs(string ffmpeg, string input, string output,
        int width = DefaultWidth, int height = DefaultHeight, int fps = DefaultFps)
    {
        var w = NormalizeDimension(width, DefaultWidth, MinWidth, MaxWidth);
        var h = NormalizeDimension(height, DefaultHeight, MinHeight, MaxHeight);
        var f = NormalizeFps(fps);
        var scale = $"scale=w={w}:h={h}:force_original_aspect_ratio=decrease:force_divisible_by=2,fps={f}";
        return new[]
        {
            "-hide_banner", "-nostdin", "-loglevel", "error", "-y",
            "-i", input,
            "-vf", scale,
            "-c:v", "libx264", "-preset", "veryfast", "-crf", "26", "-pix_fmt", "yuv420p",
            "-c:a", "aac", "-b:a", "128k", "-ac", "2",
            "-movflags", "+faststart",
            "-progress", "pipe:1", "-nostats",
            output
        };
    }

    /// <summary>把 input 转码为 output；返回 true=成功，false=失败/取消（半成品会被删除）。</summary>
    public static async Task<bool> TranscodeAsync(string ffmpeg, string input, string output,
        long durationUs, IProgress<double>? progress, CancellationToken ct,
        int width = DefaultWidth, int height = DefaultHeight, int fps = DefaultFps)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        var tmp = output + ".part.mp4";
        if (File.Exists(tmp)) File.Delete(tmp);
        using var proc = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = ffmpeg,
                Arguments = string.Join(" ", BuildArgs(ffmpeg, input, tmp, width, height, fps).Select(a => a.Contains(' ') || a.Contains(':') || a.Contains('=') ? "\"" + a + "\"" : a)),
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            }
        };
        try
        {
            proc.Start();
            var errTask = proc.StandardError.ReadToEndAsync(ct);
            while (true)
            {
                var line = await proc.StandardOutput.ReadLineAsync(ct);
                if (line is null) break;
                if (line.StartsWith("out_time_us=", StringComparison.Ordinal) && durationUs > 0 &&
                    long.TryParse(line["out_time_us=".Length..], out var us) && us >= 0)
                    progress?.Report(Math.Clamp((double)us / durationUs, 0, 1));
            }
            await proc.WaitForExitAsync(ct);
            if (proc.ExitCode == 0 && File.Exists(tmp) && new FileInfo(tmp).Length > 0)
            {
                File.Move(tmp, output, overwrite: true);
                progress?.Report(1);
                return true;
            }
            TryDelete(tmp);
            return false;
        }
        catch (OperationCanceledException)
        {
            try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
            TryDelete(tmp);
            return false;
        }
        catch
        {
            try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
            TryDelete(tmp);
            return false;
        }
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}