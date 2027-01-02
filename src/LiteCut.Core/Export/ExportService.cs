using System.Diagnostics;
using System.Globalization;
using System.Text;
using LiteCut.Core.Model;

namespace LiteCut.Core.Export;

public sealed record ExportProgress(double Fraction, long OutTimeUs, double Speed, bool Finalizing = false);

public sealed record ExportResult(
    bool Ok,
    bool Canceled,
    string OutputPath,
    string? LogPath,
    string? Error,
    int ExitCode);

/// <summary>执行导出：一条 ffmpeg 命令 + 进度解析 + 取消/失败清理（§5.7）。</summary>
public sealed class ExportService
{
    private const int StderrTailLines = 100;

    public ExportService(string ffmpegPath)
    {
        FfmpegPath = ffmpegPath;
    }

    public string FfmpegPath { get; }

    public async Task<ExportResult> RunAsync(
        ProjectDocument doc,
        ExportSettings settings,
        string tempRoot,
        string logDir,
        IProgress<ExportProgress>? progress,
        CancellationToken ct,
        IReadOnlyDictionary<string, string>? textImages = null)
    {
        if (string.IsNullOrWhiteSpace(FfmpegPath) || !File.Exists(FfmpegPath))
        {
            return new ExportResult(false, false, settings.OutputPath, null,
                "ffmpeg-missing:" + FfmpegPath, -1);
        }

        var plan = ExportPlanner.Build(doc, settings, textImages);
        if (settings.Preset.Kind == ExportKind.Audio && !plan.HasAudio)
        {
            return new ExportResult(false, false, settings.OutputPath, null, "export.noAudio", -1);
        }
        var jobId = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-" +
                    Guid.NewGuid().ToString("N")[..4];
        var jobDir = Path.Combine(tempRoot, "export-" + jobId);
        Directory.CreateDirectory(jobDir);
        var scriptPath = Path.Combine(jobDir, "filter.txt");
        File.WriteAllText(scriptPath, plan.FilterScript ?? "");

        var args = plan.Arguments
            .Select(a => a == ExportPlanner.FilterPlaceholder ? scriptPath : a)
            .ToArray();

        var stderr = new Queue<string>();
        var started = Stopwatch.StartNew();
        try
        {
            var psi = new ProcessStartInfo(FfmpegPath)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                // ffmpeg 日志/进度是 UTF-8；不指定会按控制台代码页解码，中文路径与 mp4 错误会变乱码。
                StandardOutputEncoding = new UTF8Encoding(false),
                StandardErrorEncoding = new UTF8Encoding(false),
            };
            foreach (var a in args) psi.ArgumentList.Add(a);

            using var process = new Process { StartInfo = psi };
            process.Start();

            var stdoutTask = Task.Run(async () =>
            {
                while (await process.StandardOutput.ReadLineAsync(CancellationToken.None) is { } line)
                {
                    if (ct.IsCancellationRequested) continue;
                    var fraction = ParseProgress(line, plan.DurationUs, out var outUs);
                    if (fraction is { } f)
                    {
                        // out_time 到达片尾只代表最后一帧已编码；ffmpeg 还要写 trailer、+faststart 还会重写索引。
                        // 此时进程尚未退出，不能报 100%，统一显示“正在完成收尾…”，成功后才由窗口置 100%。
                        var finalizing = f >= 1.0;
                        progress?.Report(new ExportProgress(finalizing ? 0.99 : f, outUs,
                            (double)outUs / Math.Max(1, started.Elapsed.TotalMilliseconds) * 1000, finalizing));
                    }
                }
            });

            var stderrTask = Task.Run(async () =>
            {
                while (await process.StandardError.ReadLineAsync(CancellationToken.None) is { } line)
                {
                    lock (stderr)
                    {
                        stderr.Enqueue(line);
                        if (stderr.Count > StderrTailLines) stderr.Dequeue();
                    }
                }
            });

            while (!process.WaitForExit(100))
            {
                if (ct.IsCancellationRequested)
                {
                    TryKill(process);
                    await Task.WhenAny(Task.WhenAll(stdoutTask, stderrTask), Task.Delay(1000));
                    Cleanup(plan.OutputPath, jobDir);
                    return new ExportResult(false, true, plan.OutputPath, null, null, -1);
                }
            }

            await Task.WhenAny(Task.WhenAll(stdoutTask, stderrTask), Task.Delay(2000));
            if (process.ExitCode == 0 && File.Exists(plan.OutputPath))
            {
                Cleanup(jobDir: jobDir, outputPath: null);
                return new ExportResult(true, false, plan.OutputPath, null, null, 0);
            }

            string tail;
            lock (stderr) tail = string.Join("\n", stderr);
            var logPath = WriteFailureLog(logDir, jobId, args, plan, tail, process.ExitCode);
            Cleanup(plan.OutputPath, jobDir);
            return new ExportResult(false, false, plan.OutputPath, logPath, tail, process.ExitCode);
        }
        catch (Exception ex)
        {
            var logPath = WriteFailureLog(logDir, jobId, args, plan, ex.ToString(), -1);
            Cleanup(settings.OutputPath, jobDir);
            return new ExportResult(false, false, settings.OutputPath, logPath, ex.Message, -1);
        }
    }

    internal static double? ParseProgress(string line, long durationUs, out long outUs)
    {
        outUs = 0;
        var idx = line.IndexOf("out_time_us=", StringComparison.Ordinal);
        if (idx >= 0 && long.TryParse(line[(idx + 12)..].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var us))
        {
            outUs = us;
            return durationUs <= 0 ? 0 : Math.Clamp((double)us / durationUs, 0, 1);
        }

        idx = line.IndexOf("out_time_ms=", StringComparison.Ordinal);
        if (idx >= 0 && long.TryParse(line[(idx + 12)..].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var ms))
        {
            // ffmpeg 的 -progress 输出里 out_time_ms 实际也是微秒（历史遗留的命名错误），
            // 再乘 1000 会让进度瞬间冲到 100%（8 秒视频编码到 8ms 就“完成”）。
            outUs = ms;
            return durationUs <= 0 ? 0 : Math.Clamp((double)outUs / durationUs, 0, 1);
        }

        return null;
    }

    private string WriteFailureLog(string logDir, string jobId, string[] args, ExportPlan plan, string stderrTail, int exitCode)
    {
        Directory.CreateDirectory(logDir);
        var path = Path.Combine(logDir, "export-" + jobId + ".log");
        var sb = new StringBuilder();
        sb.AppendLine("LiteCut export failure " + DateTime.Now.ToString("O", CultureInfo.InvariantCulture));
        sb.AppendLine("exit=" + exitCode);
        sb.AppendLine("durationUs=" + plan.DurationUs);
        sb.AppendLine("command:");
        sb.AppendLine("ffmpeg " + string.Join(" ", args.Select(Quote)));
        sb.AppendLine("filter:");
        sb.AppendLine(plan.FilterScript ?? "");
        sb.AppendLine("stderr tail:");
        sb.AppendLine(stderrTail);
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
        return path;
    }

    private static string Quote(string value) => value.Contains(' ') ? "\"" + value + "\"" : value;

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            process.WaitForExit(3000);
        }
        catch
        {
            // 进程已退出或无权结束，交由清理逻辑处理文件。
        }
    }

    private static void Cleanup(string? outputPath, string? jobDir)
    {
        try
        {
            if (!string.IsNullOrEmpty(outputPath) && File.Exists(outputPath)) File.Delete(outputPath);
            if (!string.IsNullOrEmpty(jobDir) && Directory.Exists(jobDir)) Directory.Delete(jobDir, recursive: true);
        }
        catch
        {
            // 清理失败不掩盖原始错误。
        }
    }
}
