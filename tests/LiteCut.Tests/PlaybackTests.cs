using LiteCut.Core.Media;

namespace LiteCut.Tests;

public static class PlaybackTests
{
    public static void Register()
    {
        TestRunner.Add("playback: 帧泵参数不含 -re 且按源位置 seek（I-70 回归）", () =>
        {
            var args = VideoPumpPolicy.BuildArgs(@"C:\videos\a b.mp4", 1_084_000, 640, 360, 30);
            Check.False(args.Contains(" -re "), "不能使用 -re（-re 会让 -ss 偏移与起播延迟按真实时间等待）");
            Check.True(args.Contains("-ss 1.084 -i \"C:\\videos\\a b.mp4\" -an"), "带引号路径 + 0.001s 精度的 -ss");
            Check.True(args.Contains("scale=640:360:force_original_aspect_ratio=decrease,pad=640:360:(ow-iw)/2:(oh-ih)/2"), "缩放补边");
            Check.True(args.Contains("-r 30 -f rawvideo -pix_fmt bgra pipe:1"), "BGRA 原始帧输出到管道");
            Check.Equal("0", VideoPumpPolicy.FormatSeconds(0), "0 秒格式");
            Check.Equal("12.345", VideoPumpPolicy.FormatSeconds(12_345_000), "毫秒精度");
            var odd = VideoPumpPolicy.BuildArgs("x.mp4", 0, 641, 361, 30);
            Check.True(odd.Contains("scale=640:360"), "宽高取偶数");
        });

        TestRunner.Add("playback: 帧泵按帧号节拍推帧，落后 1.5 帧丢弃追实时", () =>
        {
            Check.InRange((long)Math.Round(VideoPumpPolicy.IntervalMs(30)), 33, 34, "30fps 帧间隔约 33ms");
            Check.Equal(1000.0, VideoPumpPolicy.IntervalMs(0), "非法 fps 兜底 1fps");

            var first = VideoPumpPolicy.Decide(0, 0, 30);
            Check.False(first.Drop, "首帧不丢");
            Check.Equal(0, first.WaitMs, "首帧立即推");

            var late0 = VideoPumpPolicy.Decide(0, 100, 30);
            Check.True(late0.Drop, "首帧在 100ms 才读到：落后 > 1.5 帧应丢");

            var ahead = VideoPumpPolicy.Decide(4, 100, 30);
            Check.False(ahead.Drop, "未落后不丢");
            Check.Equal(34, ahead.WaitMs, "第 4 帧在 100ms 读到，等到约 133ms 再推");

            var onTime = VideoPumpPolicy.Decide(3, 100, 30);
            Check.False(onTime.Drop, "正点不丢");
            Check.Equal(0, onTime.WaitMs, "正点不等待");

            var farLate = VideoPumpPolicy.Decide(3, 300, 30);
            Check.True(farLate.Drop, "第 3 帧在 300ms 才读到：落后 200ms 应丢（追实时）");
        });

        TestRunner.Add("proxy: 代理默认 1080p30，支持自定义尺寸/帧率", () =>
        {
            var def = string.Join(" ", ProxyService.BuildArgs("ffmpeg", "in.mp4", "out.mp4"));
            Check.True(def.Contains("scale=w=1920:h=1080:force_original_aspect_ratio=decrease:force_divisible_by=2,fps=30"),
                "默认 1920×1080@30：" + def);
            var custom = string.Join(" ", ProxyService.BuildArgs("ffmpeg", "in.mp4", "out.mp4", 1281, 721, 60));
            Check.True(custom.Contains("scale=w=1280:h=720:force_original_aspect_ratio=decrease:force_divisible_by=2,fps=60"),
                "自定义 1280×720@60 且奇数取偶");
            Check.Equal(1920, ProxyService.NormalizeDimension(10, ProxyService.DefaultWidth, ProxyService.MinWidth, ProxyService.MaxWidth), "过小尺寸回默认");
            Check.Equal(30, ProxyService.NormalizeFps(0), "非法帧率回默认 30");
            Check.Equal(120, ProxyService.NormalizeFps(120), "120 帧率可用");
        });
    }
}
