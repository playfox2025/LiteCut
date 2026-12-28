using System.Diagnostics;
using System.Runtime.InteropServices;
using LiteCut.Core.Config;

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
    public const string ProxiesDirName = "proxies";

    /// <summary>旧调用兼容：有旧代理路径且文件存在就用它。新预览链路统一走 PreviewSourceResolver。</summary>
    public static string PreviewPath(Model.Asset asset) =>
        !string.IsNullOrEmpty(asset.ProxyPath) && File.Exists(asset.ProxyPath) ? asset.ProxyPath : asset.Path;

    public static string ProxiesDir(string userDir) => Path.Combine(userDir, ProxiesDirName);

    /// <summary>预设规格键：宽x高@帧率。改名不变，改尺寸/帧率即换键（旧代理作废）。</summary>
    public static string SpecKey(ProxyPreset preset) => $"{preset.Width}x{preset.Height}@{preset.Fps}";

    public static string ProxyFileName(string assetId, ProxyPreset preset) => $"{assetId}-{SpecKey(preset)}.mp4";

    public static string ProxyPathFor(string userDir, string assetId, ProxyPreset preset) =>
        Path.Combine(ProxiesDir(userDir), ProxyFileName(assetId, preset));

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

    [DllImport("ntdll.dll")] private static extern int NtSuspendProcess(IntPtr processHandle);
    [DllImport("ntdll.dll")] private static extern int NtResumeProcess(IntPtr processHandle);

    /// <summary>
    /// 把 input 转码为 output；返回 true=成功，false=失败/取消（半成品会被删除）。
    /// pauseRequested：返回 true 时把 ffmpeg 子进程挂起（NtSuspendProcess），返回 false 再恢复；
    /// 主窗在播放期间置为 true，避免后台转码与软解抢 CPU（Alpha_v0.9.2）。取消时子进程会被杀掉并清理半成品。
    /// </summary>
    public static async Task<bool> TranscodeAsync(string ffmpeg, string input, string output,
        long durationUs, IProgress<double>? progress, CancellationToken ct,
        int width = DefaultWidth, int height = DefaultHeight, int fps = DefaultFps, bool lowPriority = false,
        Func<bool>? pauseRequested = null)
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
        CancellationTokenSource? pauseCts = null;
        try
        {
            proc.Start();
            if (lowPriority)
            {
                try { proc.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { /* 设不了优先级不阻塞转码 */ }
            }
            pauseCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var suspended = false;
            var pauseSource = pauseCts;
            var pauseTask = Task.Run(async () =>
            {
                if (pauseRequested is null) return;
                while (!pauseSource.IsCancellationRequested)
                {
                    try { await Task.Delay(120, pauseSource.Token).ConfigureAwait(false); } catch { return; }
                    var want = false;
                    try { want = pauseRequested(); } catch { }
                    if (want == suspended) continue;
                    try
                    {
                        if (proc.HasExited) return;
                        var rc = want ? NtSuspendProcess(proc.Handle) : NtResumeProcess(proc.Handle);
                        if (rc == 0) suspended = want;
                    }
                    catch { /* 进程已退出或句柄不可用：忽略 */ }
                }
            });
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
            pauseCts.Cancel();
            try { await pauseTask.ConfigureAwait(false); } catch { }
            pauseCts.Dispose();
            pauseCts = null;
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
            try { pauseCts?.Cancel(); } catch { }
            try { if (proc.HasExited == false) NtResumeProcess(proc.Handle); } catch { }
            try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
            TryDelete(tmp);
            return false;
        }
        catch
        {
            try { pauseCts?.Cancel(); } catch { }
            try { if (!proc.HasExited) NtResumeProcess(proc.Handle); } catch { }
            try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
            TryDelete(tmp);
            return false;
        }
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    // ---------------- 代理缓存占用 / 清理（Alpha_v0.9.2） ----------------

    /// <summary>统计代理目录占用（全部文件数 / 字节数）；目录不存在返回 (0, 0)。</summary>
    public static (int Files, long Bytes) GetDirectoryUsage(string dir)
    {
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return (0, 0);
        var files = 0;
        long bytes = 0;
        try
        {
            foreach (var f in Directory.EnumerateFiles(dir))
            {
                try
                {
                    bytes += new FileInfo(f).Length;
                    files++;
                }
                catch { /* 文件刚被删/占用：跳过 */ }
            }
        }
        catch { /* 目录不可枚举：按已统计的算 */ }
        return (files, bytes);
    }

    /// <summary>
    /// 文件名是否对应某个现存预设规格的代理：`{assetId}-{w}x{h}@{fps}.mp4` 且规格键在 presets 里。
    /// 改名的预设规格键不变，代理仍然有效；改尺寸/帧率的旧规格不再被引用，可被清理。
    /// </summary>
    public static bool IsReferencedByPreset(string fileName, IEnumerable<ProxyPreset> presets)
    {
        var name = Path.GetFileName(fileName ?? "");
        if (!name.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase)) return false;
        var stem = name[..^4];
        if (stem.EndsWith(".part", StringComparison.OrdinalIgnoreCase)) return false; // 半成品不是有效代理
        var dash = stem.IndexOf('-');
        if (dash <= 0 || dash >= stem.Length - 1) return false;
        var spec = stem[(dash + 1)..];
        if (presets is null) return false;
        foreach (var p in presets)
        {
            if (p is not null && string.Equals(spec, SpecKey(p), StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    /// <summary>
    /// 清理未使用的代理：规格不再被任何现存预设引用、旧版 `{assetId}.mp4`、`*.part.mp4` 半成品一律删除；
    /// 被任一现存预设规格引用的代理保留（其它工程仍可能在用，不按当前打开的工程判断）。
    /// 只动本目录的 *.mp4；删除失败（正被占用）的跳过。返回 (删除文件数, 释放字节数)。
    /// </summary>
    public static (int Files, long Bytes) CleanupUnused(string dir, IEnumerable<ProxyPreset> presets)
    {
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return (0, 0);
        var list = presets?.Where(p => p is not null).ToList() ?? new List<ProxyPreset>();
        var removed = 0;
        long bytes = 0;
        List<string> files;
        try { files = Directory.EnumerateFiles(dir, "*.mp4", SearchOption.TopDirectoryOnly).ToList(); }
        catch { return (0, 0); }
        foreach (var f in files)
        {
            var name = Path.GetFileName(f);
            if (IsReferencedByPreset(name, list)) continue;
            long len = 0;
            try { len = new FileInfo(f).Length; } catch { }
            try
            {
                File.Delete(f);
                removed++;
                bytes += len;
            }
            catch { /* 正被写入/占用：跳过，下次再清 */ }
        }
        return (removed, bytes);
    }
}
