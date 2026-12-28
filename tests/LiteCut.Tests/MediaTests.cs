using LiteCut.Core.Diagnostics;
using LiteCut.Core.Media;

namespace LiteCut.Tests;

public static class MediaTests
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

    private static string FixtureDir()
    {
        var root = RepoRoot() ?? AppContext.BaseDirectory;
        var inRepo = Path.Combine(root, "tests", "fixtures", "测试 素材");
        return Directory.Exists(inRepo) ? inRepo : Path.Combine(root, ".tmp", "fixtures", "测试 素材");
    }

    public static void Register()
    {
        TestRunner.Add("media: 扩展名分类与对话框过滤", () =>
        {
            Check.Equal(MediaKind.Video, MediaExtensions.KindOf("a.MP4"), "MP4 视频");
            Check.Equal(MediaKind.Audio, MediaExtensions.KindOf(@"C:\x\y.flac"), "flac 音频");
            Check.Equal(MediaKind.Image, MediaExtensions.KindOf("c.jpeg"), "jpeg 图片");
            Check.Equal(MediaKind.Unknown, MediaExtensions.KindOf("d.xyz"), "未知类型");
            Check.False(MediaExtensions.IsSupported("noext"), "无扩展名不支持");
            Check.True(MediaExtensions.SupportedFileDialogFilter.Contains("*.mp4"), "过滤器含 mp4");
        });

        TestRunner.Add("media: 探测真实素材（需随包 ffmpeg 与夹具）", () =>
        {
            var dir = FixtureDir();
            if (!Directory.Exists(dir))
            {
                Console.WriteLine("        （跳过：缺少夹具目录 " + dir + "）");
                return;
            }

            var ffmpeg = ToolLocator.FindExecutable("ffmpeg", new[] { Path.Combine(RepoRoot() ?? "", "tools", "ffmpeg") });
            Check.True(ffmpeg is not null, "ffmpeg 可定位");
            var probe = new MediaProbe(ffmpeg!);

            var video = probe.Probe(Path.Combine(dir, "clip 测试.mp4"));
            Check.True(video.Ok, "视频可探测：" + video.Error);
            Check.Equal(MediaKind.Video, video.Kind, "视频类型");
            Check.InRange(video.DurationUs, 1_900_000, 2_100_000, "时长约 2s");
            Check.Equal(1280, video.Width, "宽度");
            Check.Equal(720, video.Height, "高度");
            Check.True(video.HasVideo && video.HasAudio, "含视频与音频流");
            Check.Equal("h264", video.VideoCodec, "视频编码（供代理策略判断是否直通原画）");
            Check.Equal("yuv420p", video.VideoPixFmt, "像素格式（8-bit 白名单）");

            var audio = probe.Probe(Path.Combine(dir, "纯音频 测试.mp3"));
            Check.True(audio.Ok, "音频可探测");
            Check.Equal(MediaKind.Audio, audio.Kind, "音频类型");
            Check.InRange(audio.DurationUs, 2_800_000, 3_200_000, "时长约 3s");
            Check.False(audio.HasVideo, "无视频流");

            var image = probe.Probe(Path.Combine(dir, "静帧 测试.png"));
            Check.True(image.Ok, "图片可探测");
            Check.Equal(MediaKind.Image, image.Kind, "图片类型");
            Check.Equal(640, image.Width, "图片宽度");

            var corrupt = probe.Probe(Path.Combine(dir, "损坏 文件.mp4"));
            Check.False(corrupt.Ok, "损坏文件应报错");

            var thumb = probe.ExtractThumbnail(Path.Combine(dir, "clip 测试.mp4"), 160);
            Check.True(thumb is { Length: > 500 }, "缩略图非空");
            Check.Equal((byte)0xFF, thumb![0], "JPEG SOI 0");
            Check.Equal((byte)0xD8, thumb[1], "JPEG SOI 1");
        });

        TestRunner.Add("media: 探测不存在的路径返回错误而非崩溃", () =>
        {
            var ffmpeg = ToolLocator.FindExecutable("ffmpeg",
                new[] { Path.Combine(RepoRoot() ?? "", "tools", "ffmpeg") });
            var probe = new MediaProbe(ffmpeg!);
            var info = probe.Probe(Path.Combine(Path.GetTempPath(), "litecut-missing-" + Guid.NewGuid().ToString("N") + ".mp4"));
            Check.False(info.Ok, "缺失文件不可用");
            Check.True(!string.IsNullOrWhiteSpace(info.Error), "给出错误说明");
        });
    }
}
