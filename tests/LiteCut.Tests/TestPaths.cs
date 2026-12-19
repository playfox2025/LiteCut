using LiteCut.Core.Paths;
using LiteCut.Core.Model;

namespace LiteCut.Tests;

/// <summary>测试用的工作区/工具定位，避免每个测试各写一份路径拼接。</summary>
internal static class TestPaths
{
    public static string Root { get; } = FindRoot();

    public static string TempRoot => Path.Combine(Root, ".tmp");

    /// <summary>v0.9.0：夹具随源码一起走（tests\fixtures），干净克隆即可跑全量测试。</summary>
    public static string FixturesRoot => Path.Combine(Root, "tests", "fixtures");

    public static string MediaRoot => Path.Combine(FixturesRoot, "测试 素材");

    public static string FixtureProject()
    {
        var inRepo = Path.Combine(FixturesRoot, "fixture-lcproj.lcproj");
        return File.Exists(inRepo) ? inRepo : Path.Combine(Root, ".tmp", "fixtures", "fixture-lcproj.lcproj");
    }

    /// <summary>夹具工程里存的是打包机器的绝对路径；加载后把素材路径改指到本仓库的 tests\fixtures\测试 素材。</summary>
    public static void RelocateFixtureAssets(ProjectDocument doc)
    {
        foreach (var asset in doc.Assets)
        {
            if (File.Exists(asset.Path)) continue;
            var local = Path.Combine(MediaRoot, asset.Name);
            if (File.Exists(local)) asset.Path = local;
        }
    }

    public static string FindFfmpeg()
    {
        var local = Path.Combine(Root, "tools", "ffmpeg", "ffmpeg.exe");
        if (File.Exists(local)) return local;
        var pathVar = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in pathVar.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(dir.Trim(), "ffmpeg.exe");
            if (File.Exists(candidate)) return candidate;
        }

        return local;
    }

    public static string FindFfprobe()
    {
        var local = Path.Combine(Root, "tools", "ffmpeg", "ffprobe.exe");
        if (File.Exists(local)) return local;
        var pathVar = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in pathVar.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(dir.Trim(), "ffprobe.exe");
            if (File.Exists(candidate)) return candidate;
        }

        return local;
    }

    public static void Log(string line)
    {
        try
        {
            var dir = Path.Combine(Root, ".out");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "test-run.log"), line + "\n");
        }
        catch
        {
            // 日志失败不影响测试结论。
        }
    }

    private static string FindRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "LiteCut.slnx"))) return dir.FullName;
            dir = dir.Parent;
        }

        return Directory.GetCurrentDirectory();
    }
}
