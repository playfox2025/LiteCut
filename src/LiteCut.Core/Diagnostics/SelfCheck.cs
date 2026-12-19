using System.Diagnostics;
using LiteCut.Core.Paths;

namespace LiteCut.Core.Diagnostics;

public sealed class ToolStatus
{
    public required string Name { get; init; }
    public bool Found { get; init; }
    public string? Path { get; init; }
    public string? Version { get; init; }
    public string? Error { get; init; }
}

public sealed class SelfCheckItem
{
    public required string Name { get; init; }
    public required bool Ok { get; init; }
    public string Detail { get; init; } = "";
}

public sealed class SelfCheckResult
{
    public bool AllOk { get; init; }
    public bool Writable { get; init; }
    public required ToolStatus Ffmpeg { get; init; }
    public required ToolStatus Ffprobe { get; init; }
    public IReadOnlyList<string> MissingEncoders { get; init; } = Array.Empty<string>();
    public IReadOnlyList<SelfCheckItem> Items { get; init; } = Array.Empty<SelfCheckItem>();
    public DateTimeOffset At { get; init; } = DateTimeOffset.Now;

    public static IReadOnlyList<string> RequiredEncoders { get; } = new[]
    {
        "libx264", "libx265", "libvpx-vp9", "prores_ks", "aac", "libmp3lame", "flac", "libopus"
    };
}

public static class ToolLocator
{
    public static string? FindExecutable(string fileName, IEnumerable<string>? extraDirs = null)
    {
        var dirs = new List<string>();
        if (extraDirs is not null) dirs.AddRange(extraDirs);
        dirs.Add(AppContext.BaseDirectory);
        dirs.Add(Path.Combine(AppContext.BaseDirectory, "tools", "ffmpeg"));
        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
        dirs.AddRange(pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

        var candidates = fileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? new[] { fileName } : new[] { fileName, fileName + ".exe" };
        foreach (var dir in dirs.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            foreach (var name in candidates)
            {
                try
                {
                    var full = Path.Combine(dir, name);
                    if (File.Exists(full)) return full;
                }
                catch { /* 非法 PATH 项 */ }
            }
        }

        return null;
    }

    public static ToolStatus Probe(string name, IEnumerable<string>? extraDirs = null)
    {
        var exe = FindExecutable(name, extraDirs);
        if (exe is null) return new ToolStatus { Name = name, Found = false, Error = "未找到可执行文件" };
        var (code, output, error) = RunCapture(exe, "-hide_banner -version", TimeSpan.FromSeconds(6));
        if (code != 0)
            return new ToolStatus { Name = name, Found = true, Path = exe, Error = error };
        var first = output.Split('\n').FirstOrDefault(l => l.Contains("version", StringComparison.OrdinalIgnoreCase))?.Trim();
        return new ToolStatus { Name = name, Found = true, Path = exe, Version = first };
    }

    public static (int Code, string StdOut, string StdErr) RunCapture(string exe, string args, TimeSpan timeout)
    {
        try
        {
            using var p = new Process
            {
                StartInfo = new ProcessStartInfo(exe, args)
                {
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                    StandardOutputEncoding = System.Text.Encoding.UTF8,
                    StandardErrorEncoding = System.Text.Encoding.UTF8
                }
            };
            p.Start();
            var stdoutTask = p.StandardOutput.ReadToEndAsync();
            var stderrTask = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit((int)timeout.TotalMilliseconds))
            {
                try { p.Kill(entireProcessTree: true); } catch { }
                return (-1, "", $"超时（{timeout.TotalSeconds:0}s）");
            }

            var stdout = stdoutTask.GetAwaiter().GetResult();
            var stderr = stderrTask.GetAwaiter().GetResult();
            return (p.ExitCode, stdout, stderr);
        }
        catch (Exception ex)
        {
            return (-1, "", ex.Message);
        }
    }
}

public sealed class SelfCheckService
{
    private readonly AppPaths _paths;

    public SelfCheckService(AppPaths paths) => _paths = paths;

    public SelfCheckResult Run(bool checkEncoders = true)
    {
        var dirs = new[] { Path.Combine(_paths.BaseDir, "tools", "ffmpeg") };
        var ffmpeg = ToolLocator.Probe("ffmpeg", dirs);
        var ffprobe = ToolLocator.Probe("ffprobe", dirs);

        var writable = TryWrite(_paths.UserDir);
        var items = new List<SelfCheckItem>
        {
            new() { Name = "writable", Ok = writable, Detail = _paths.UserDir }
        };

        var missing = new List<string>();
        if (checkEncoders && ffmpeg.Found && ffmpeg.Path is not null)
        {
            var (code, stdout, stderr) = ToolLocator.RunCapture(ffmpeg.Path,
                "-hide_banner -encoders", TimeSpan.FromSeconds(10));
            var text = code == 0 ? stdout : stderr;
            foreach (var enc in SelfCheckResult.RequiredEncoders)
            {
                if (!text.Contains(enc, StringComparison.Ordinal)) missing.Add(enc);
            }

            items.Add(new SelfCheckItem
            {
                Name = "encoders",
                Ok = missing.Count == 0,
                Detail = missing.Count == 0 ? "全部可用" : "缺少：" + string.Join(", ", missing)
            });
        }

        items.Add(new SelfCheckItem
        {
            Name = "ffmpeg",
            Ok = ffmpeg.Found,
            Detail = ffmpeg.Found ? (ffmpeg.Version ?? ffmpeg.Path ?? "") : ffmpeg.Error ?? "缺失"
        });
        items.Add(new SelfCheckItem
        {
            Name = "ffprobe",
            Ok = true,
            Detail = ffprobe.Found ? (ffprobe.Version ?? ffprobe.Path ?? "") : "未随包（探测改用 ffmpeg）"
        });

        return new SelfCheckResult
        {
            AllOk = writable && ffmpeg.Found && missing.Count == 0,
            Writable = writable,
            Ffmpeg = ffmpeg,
            Ffprobe = ffprobe,
            MissingEncoders = missing,
            Items = items
        };
    }

    private static bool TryWrite(string dir)
    {
        try
        {
            Directory.CreateDirectory(dir);
            var probe = Path.Combine(dir, ".write-test-" + Guid.NewGuid().ToString("N")[..6]);
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return true;
        }
        catch { return false; }
    }
}
