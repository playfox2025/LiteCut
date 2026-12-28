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
            Check.True(args.Contains("-vf \"scale=640:360:force_original_aspect_ratio=decrease\" "), "只等比缩放不补边（Alpha_v0.9.2：帧就是内容比例）");
            Check.False(args.Contains("pad="), "不能再用 pad 把内容补成预设比例（会被当成位图自身比例）");
            Check.True(args.Contains("-r 30 -f rawvideo -pix_fmt bgra pipe:1"), "BGRA 原始帧输出到管道");
            Check.Equal("0", VideoPumpPolicy.FormatSeconds(0), "0 秒格式");
            Check.Equal("12.345", VideoPumpPolicy.FormatSeconds(12_345_000), "毫秒精度");
            var odd = VideoPumpPolicy.BuildArgs("x.mp4", 0, 641, 361, 30);
            Check.True(odd.Contains("scale=640:360"), "宽高取偶数");
        });

        TestRunner.Add("playback: 帧泵画布按素材比例适配，不把 21:9 补成 16:9（I-121 回归）", () =>
        {
            // 旧行为：画布永远是 1280×720，2580×1080 素材的帧被当成 16:9，播放时缩成 1920×1080。
            var wide = VideoPumpPolicy.FitFrameSize(1280, 720, 2580, 1080);
            Check.Equal(1280, wide.Width, "21:9 中等画质宽");
            Check.Equal(536, wide.Height, "21:9 中等画质高（不再固定 720）");
            var high = VideoPumpPolicy.FitFrameSize(1920, 1080, 2580, 1080);
            Check.Equal(1920, high.Width, "高画质宽");
            Check.Equal(804, high.Height, "高画质高");
            var low = VideoPumpPolicy.FitFrameSize(854, 480, 2580, 1080);
            Check.Equal(854, low.Width, "低画质宽");
            Check.Equal(356, low.Height, "低画质高");
            var tall = VideoPumpPolicy.FitFrameSize(1280, 720, 1080, 1920);
            Check.Equal(404, tall.Width, "竖屏宽");
            Check.Equal(720, tall.Height, "竖屏高");
            var normal = VideoPumpPolicy.FitFrameSize(1280, 720, 1920, 1080);
            Check.Equal(1280, normal.Width, "16:9 宽不变");
            Check.Equal(720, normal.Height, "16:9 高不变");
            var unknown = VideoPumpPolicy.FitFrameSize(1280, 720, 0, 0);
            Check.Equal(1280, unknown.Width, "素材尺寸未知退回上限宽");
            Check.Equal(720, unknown.Height, "素材尺寸未知退回上限高");
            var odd = VideoPumpPolicy.FitFrameSize(1281, 721, 2581, 1081);
            Check.True((odd.Width & 1) == 0 && (odd.Height & 1) == 0, "画布宽高取偶数");
            Check.True(odd.Width <= 1280 && odd.Height <= 720, "不超过画质上限");
            var wideFrame = VideoPumpPolicy.BuildArgs("a.mp4", 0, wide.Width, wide.Height, 30);
            Check.True(wideFrame.Contains("scale=1280:536:force_original_aspect_ratio=decrease"), "帧泵画布为素材比例 1280×536");
            Check.False(wideFrame.Contains("pad="), "1280×536 画布不再补边");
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

        TestRunner.Add("playback: PCM 峰值遇到 -32768 不抛异常，满幅归一化封顶 1（I-119 回归）", () =>
        {
            // 旧写法 Math.Abs((short)short.MinValue) 会抛 OverflowException，喂料线程被 catch 吞掉后静默退出
            Check.Throws<OverflowException>(() => Math.Abs((short)-32768), "旧写法确实会抛");
            var pcm = new byte[] { 0x00, 0x80, 0x00, 0x00 }; // 小端 -32768 与 0
            Check.Equal(32768, PcmLevels.PeakSample(pcm), "-32768 取绝对值 32768");
            Check.Equal(1.0, PcmLevels.PeakLevel(32768), "满幅归一化为 1，不超过 1");
            Check.Equal(32767, PcmLevels.PeakSample(new byte[] { 0xFF, 0x7F }), "32767 原值");
            Check.Equal(32767, PcmLevels.PeakSample(new byte[] { 0x01, 0x00, 0xFF, 0x7F }), "多个采样取最大绝对值");
            Check.Equal(-1, (int)unchecked((short)0xFFFF), "-1 采样（0xFFFF）解析正确");
            Check.Equal(32768, PcmLevels.PeakSample(new byte[] { 0xFF, 0xFF, 0x00, 0x80 }), "混合正负采样取绝对值最大");
            Check.Equal(0, PcmLevels.PeakSample(new byte[] { 0, 0, 0, 0 }), "静音峰值为 0");
            Check.Equal(0, PcmLevels.PeakSample(ReadOnlySpan<byte>.Empty), "空输入不越界");
            Check.True(PcmLevels.PeakLevel(16384) is > 0.499 and < 0.501, "半幅约 0.5");
        });
    }
}
