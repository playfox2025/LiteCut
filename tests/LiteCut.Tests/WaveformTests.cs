using LiteCut.Core.Diagnostics;
using LiteCut.Core.Media;
using LiteCut.Core.Model;

namespace LiteCut.Tests;

public static class WaveformTests
{
    private static string? RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 8 && dir is not null; i++, dir = dir.Parent)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "tools", "ffmpeg"))) return dir.FullName;
        }
        return null;
    }

    public static void Register()
    {
        TestRunner.Add("wave: 真实 mp3 生成 10ms 桶峰值并缓存", () =>
        {
        var root = RepoRoot();
            var fixture = root is null ? null : Path.Combine(root, "tests", "fixtures", "测试 素材", "纯音频 测试.mp3");
            if (fixture is not null && !File.Exists(fixture)) fixture = root is null ? null : Path.Combine(root, ".tmp", "fixtures", "测试 素材", "纯音频 测试.mp3");
            if (root is null || fixture is null || !File.Exists(fixture))
            {
                Console.WriteLine("        （跳过：缺少夹具或随包 ffmpeg）");
                return;
            }

            var ffmpeg = ToolLocator.FindExecutable("ffmpeg", new[] { Path.Combine(root, "tools", "ffmpeg") });
            Check.True(ffmpeg is not null, "ffmpeg 可定位");
            var cacheDir = Path.Combine(Path.GetTempPath(), "litecut-wave-" + Guid.NewGuid().ToString("N"));
            var asset = new Asset
            {
                Id = "ast_wave_test",
                Path = fixture,
                Name = "纯音频 测试.mp3",
                Kind = AssetKind.Audio,
                HasAudio = true,
                DurationUs = 3_000_000
            };

            var peaks = WaveformCache.LoadOrBuildAsync(ffmpeg!, asset, cacheDir).GetAwaiter().GetResult();
            Check.InRange(peaks.Length, 250, 330, "10 ms 桶数量对应约 3 s");
            Check.True(peaks.Any(p => p > 0.01f), "波形有能量");
            Check.True(peaks.All(p => p is >= 0 and <= 1), "峰值在 0..1");

            var cacheFile = WaveformCache.PathFor(cacheDir, asset.Id);
            Check.True(File.Exists(cacheFile), "生成 .wfp 缓存");
            var stamp = File.GetLastWriteTimeUtc(cacheFile);
            var again = WaveformCache.LoadOrBuildAsync(ffmpeg!, asset, cacheDir).GetAwaiter().GetResult();
            Check.Equal(peaks.Length, again.Length, "缓存命中长度一致");
            Check.Equal(stamp, File.GetLastWriteTimeUtc(cacheFile), "缓存命中不重写文件");
            try { Directory.Delete(cacheDir, recursive: true); } catch { }
        });
    }
}
