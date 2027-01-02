using System.Diagnostics;

namespace LiteCut.Core.Export;

/// <summary>可选的视频编码器（CPU 或硬件）。Id 直接对应 ffmpeg 的 -c:v 名称；"auto" 表示按检测结果自动选择。</summary>
public sealed record ExportEncoderOption(string Id, string LabelKey, bool IsHardware, bool IsAvailable);

/// <summary>一次硬件能力检测的结果（每个 ffmpeg 路径在当前进程内只探测一次）。</summary>
public sealed record ExportHardwareReport(
    IReadOnlyList<ExportEncoderOption> Options,
    string RecommendedEncoder,
    string RecommendedLabelKey);

/// <summary>
/// 导出加速能力检测：只做 ffmpeg 层面的编码器可用性探测（NVENC / QSV / AMF + 软件 x264/x265）。
/// 说明：导出滤镜图（缩放/叠加/字幕合成）仍由 CPU 完成；硬件解码通过 -hwaccel auto 让 ffmpeg 在支持时使用 GPU 解码。
/// </summary>
public static class ExportHardware
{
    private static readonly object Gate = new();
    private static readonly Dictionary<string, ExportHardwareReport> Cache = new(StringComparer.OrdinalIgnoreCase);

    private static readonly (string Id, string LabelKey, bool Hardware)[] Known =
    {
        ("auto", "export.encoder.auto", false),
        ("h264_nvenc", "export.encoder.nvencH264", true),
        ("hevc_nvenc", "export.encoder.nvencHevc", true),
        ("h264_qsv", "export.encoder.qsvH264", true),
        ("hevc_qsv", "export.encoder.qsvHevc", true),
        ("h264_amf", "export.encoder.amfH264", true),
        ("hevc_amf", "export.encoder.amfHevc", true),
        ("libx264", "export.encoder.cpuH264", false),
        ("libx265", "export.encoder.cpuHevc", false),
    };

    public static ExportHardwareReport Detect(string ffmpegPath)
    {
        lock (Gate)
        {
            if (Cache.TryGetValue(ffmpegPath, out var cached)) return cached;
            var report = Probe(ffmpegPath);
            Cache[ffmpegPath] = report;
            return report;
        }
    }

    /// <summary>把界面/配置里的选择解析成实际 -c:v 名：auto → 推荐硬件编码器，不可用 → 预设/CPU。</summary>
    public static string Resolve(string? requested, string ffmpegPath, string? presetCodec = null)
    {
        var fallback = presetCodec is "libx264" or "libx265" ? presetCodec : "libx264";
        if (string.IsNullOrWhiteSpace(requested) || requested == "auto")
        {
            var report = Detect(ffmpegPath);
            return report.RecommendedEncoder;
        }
        var option = Detect(ffmpegPath).Options.FirstOrDefault(o => o.Id == requested);
        return option is { IsAvailable: true } ? option.Id : fallback;
    }

    public static bool IsAvailable(string id, string ffmpegPath)
    {
        if (id is "" or "auto") return true;
        return Detect(ffmpegPath).Options.FirstOrDefault(o => o.Id == id) is { IsAvailable: true };
    }

    private static ExportHardwareReport Probe(string ffmpegPath)
    {
        var listed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var psi = new ProcessStartInfo(ffmpegPath)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add("-hide_banner");
            psi.ArgumentList.Add("-encoders");
            using var p = Process.Start(psi);
            if (p != null)
            {
                var stdout = p.StandardOutput.ReadToEnd();
                _ = p.StandardError.ReadToEnd();
                if (!p.WaitForExit(8000)) { try { p.Kill(true); } catch { } }
                foreach (var line in stdout.Split('\n'))
                {
                    var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length >= 2 && parts[0].StartsWith('V')) listed.Add(parts[1]);
                }
            }
        }
        catch
        {
            // 探测失败按 CPU 处理，不阻止导出窗口打开。
        }

        var ok = new System.Collections.Concurrent.ConcurrentDictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        var hardwareIds = Known.Where(k => k.Hardware).Select(k => k.Id).ToArray();
        // NVENC / QSV / AMF 各自独立进程并发探测：串行六个编码器会让导出窗口白等近 1 秒。
        Parallel.ForEach(hardwareIds, id => ok[id] = ProbeEncoder(ffmpegPath, id, listed));
        ok["libx264"] = true;
        ok["libx265"] = true;

        var options = new List<ExportEncoderOption>();
        foreach (var (id, labelKey, hardware) in Known)
        {
            options.Add(new ExportEncoderOption(id, labelKey, hardware, id == "auto" || ok.TryGetValue(id, out var available) && available));
        }

        string recommended = "libx264";
        string labelKeyOut = "export.encoder.cpuH264";
        foreach (var candidate in new[] { "h264_nvenc", "h264_qsv", "h264_amf" })
        {
            if (ok.TryGetValue(candidate, out var available) && available)
            {
                recommended = candidate;
                labelKeyOut = Known.First(k => k.Id == candidate).LabelKey;
                break;
            }
        }
        return new ExportHardwareReport(options, recommended, labelKeyOut);
    }

    private static bool ProbeEncoder(string ffmpegPath, string encoder, HashSet<string> listed)
    {
        if (!listed.Contains(encoder)) return false;
        try
        {
            var psi = new ProcessStartInfo(ffmpegPath)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            foreach (var a in new[] { "-hide_banner", "-loglevel", "error", "-f", "lavfi", "-i", "color=c=black:s=256x256:r=30", "-frames:v", "3", "-c:v", encoder, "-pix_fmt", "yuv420p", "-f", "null", "-" })
                psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            if (p is null) return false;
            var stderrTask = p.StandardError.ReadToEndAsync();
            var stdoutTask = p.StandardOutput.ReadToEndAsync();
            if (!p.WaitForExit(6000))
            {
                try { p.Kill(true); } catch { }
                return false;
            }
            try { Task.WaitAll(new Task[] { stderrTask, stdoutTask }, 500); } catch { }
            return p.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }
}
