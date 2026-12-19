using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace LiteCut.Media;

/// <summary>按需从 ffmpeg 取一帧（PNG 缓存），不自行解码。</summary>
public sealed class FrameService
{
    private readonly string _ffmpeg;
    private readonly string _cacheDir;

    public FrameService(string ffmpeg, string cacheDir)
    {
        _ffmpeg = ffmpeg;
        _cacheDir = cacheDir;
        Directory.CreateDirectory(_cacheDir);
    }

    public string CacheDir => _cacheDir;

    /// <summary>取某素材在 sourceUs 处缩放到 width×height 内的单帧；失败返回 null。</summary>
    public async Task<string?> ExtractAsync(string assetPath, long sourceUs, int width, int height, CancellationToken ct)
    {
        if (!File.Exists(_ffmpeg) || !File.Exists(assetPath)) return null;
        width = Math.Max(32, width);
        height = Math.Max(32, height);
        var key = Key(assetPath, sourceUs, width, height);
        var target = Path.Combine(_cacheDir, key + ".png");
        if (File.Exists(target) && new FileInfo(target).Length > 0) return target;

        var seconds = (sourceUs / 1_000_000.0).ToString("0.######", CultureInfo.InvariantCulture);
        var tmp = target + "." + Guid.NewGuid().ToString("N")[..6] + ".png";
        var args =
            $"-hide_banner -nostdin -loglevel error -ss {seconds} -i \"{assetPath}\" " +
            $"-frames:v 1 -vf \"scale={width}:{height}:force_original_aspect_ratio=decrease\" -y \"{tmp}\"";

        try
        {
            using var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = _ffmpeg,
                    Arguments = args,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardError = true,
                    RedirectStandardOutput = true
                },
                EnableRaisingEvents = true
            };
            process.Start();
            var stderr = process.StandardError.ReadToEndAsync(ct);
            await process.WaitForExitAsync(ct);
            await stderr;
            if (process.ExitCode != 0 || !File.Exists(tmp) || new FileInfo(tmp).Length == 0)
            {
                TryDelete(tmp);
                return null;
            }
            File.Move(tmp, target, overwrite: true);
            return target;
        }
        catch (OperationCanceledException)
        {
            TryDelete(tmp);
            throw;
        }
        catch
        {
            TryDelete(tmp);
            return null;
        }
    }

    /// <summary>限制缓存帧数，删除最旧文件。</summary>
    public void Trim(int keep)
    {
        try
        {
            var files = new DirectoryInfo(_cacheDir).GetFiles("*.png")
                .OrderByDescending(f => f.LastWriteTimeUtc).Skip(keep).ToList();
            foreach (var file in files) TryDelete(file.FullName);
        }
        catch
        {
            // 缓存清理失败不影响播放
        }
    }

    public void Clear()
    {
        try
        {
            if (Directory.Exists(_cacheDir)) Directory.Delete(_cacheDir, recursive: true);
        }
        catch
        {
            // 忽略
        }
    }

    private static string Key(string path, long us, int width, int height)
    {
        var raw = Encoding.UTF8.GetBytes($"{path}|{us}|{width}x{height}");
        var hash = SHA1.HashData(raw);
        return Convert.ToHexString(hash)[..24].ToLowerInvariant();
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // 忽略
        }
    }
}
