using System.Globalization;

namespace LiteCut.Core.Media;

/// <summary>
/// 播放期视频帧泵的纯逻辑（ffmpeg 参数 + 推送节拍），放 Core 便于单测。
/// 2026-12-14 修复「播放只有声音、预览卡住」：
/// 1) 原参数把 -re 和 -ss 放在一起：ffmpeg 会按真实时间等待 ss 偏移，且起播本身约 0.7s，
///    实测 -ss 0 首帧 656ms、-ss 1.084s 首帧 1719ms；而 MainWindow 每 500ms 重起泵，
///    泵在出第一帧前就被杀掉，预览永远不动。
/// 2) 现在 ffmpeg 不加 -re（全速解码，实测首帧约 94ms），由读取线程按帧号节拍推帧，
///    落后超过 1.5 帧就丢帧追实时。
/// </summary>
public static class VideoPumpPolicy
{
    /// <summary>帧泵的 ffmpeg 参数（注意：不能包含 -re）。width×height 是帧画布尺寸，调用方先用 FitFrameSize 按素材比例算好。</summary>
    public static string BuildArgs(string inputPath, long sourceUs, int width, int height, int fps)
    {
        var w = Math.Max(2, width & ~1);
        var h = Math.Max(2, height & ~1);
        return $"-hide_banner -nostdin -loglevel error -ss {FormatSeconds(sourceUs)} -i \"{inputPath}\" -an " +
               $"-vf \"scale={w}:{h}:force_original_aspect_ratio=decrease\" " +
               $"-r {fps} -f rawvideo -pix_fmt bgra pipe:1";
    }

    /// <summary>
    /// 帧泵画布尺寸：width×height 只是画质上限，按素材宽高比例等比适配（宽高取偶）。
    /// 2026-12-20 修复「按下播放后画面瞬间缩小」：原来固定把帧补边到 16:9 画布（1280×720 等），
    /// PreviewSurface 按帧自身宽高做 Fit，21:9 素材一开播就被当成 16:9 缩进序列中间；
    /// 画布按素材比例定后，暂停静帧（不补边的 PNG）与播放帧的图层边界一致。
    /// 素材宽高未知（≤0）时退回上限本身。
    /// 2026-12-20 晚（Alpha_v0.9.2）：scale 不再 pad —— 出帧就是内容比例（与停播静帧一致），
    /// 这样代理可以按预设等比缩小（如 2580×1080 在 1280×720 预设下出 1280×536），
    /// 不会把 21:9 内容补成 16:9 画布再被当成 16:9 位图。
    /// </summary>
    public static (int Width, int Height) FitFrameSize(int width, int height, int contentWidth, int contentHeight)
    {
        var maxW = Math.Max(2, width & ~1);
        var maxH = Math.Max(2, height & ~1);
        if (contentWidth <= 0 || contentHeight <= 0) return (maxW, maxH);
        var k = Math.Min(maxW / (double)contentWidth, maxH / (double)contentHeight);
        var w = Math.Max(2, (int)Math.Round(contentWidth * k) & ~1);
        var h = Math.Max(2, (int)Math.Round(contentHeight * k) & ~1);
        return (Math.Min(w, maxW), Math.Min(h, maxH));
    }

    public static string FormatSeconds(long us) =>
        (us / 1_000_000.0).ToString("0.###", CultureInfo.InvariantCulture);

    public static double IntervalMs(int fps) => 1000.0 / Math.Max(1, fps);

    /// <summary>
    /// 读取第 frameIndex 帧（0 起）时的动作。elapsedMs 为泵启动到现在的毫秒数。
    /// Drop=true 表示这一帧已落后超过 1.5 帧，丢弃以追回实时；否则 WaitMs 后推送（0 = 立即推）。
    /// </summary>
    public static PumpDecision Decide(long frameIndex, double elapsedMs, int fps)
    {
        var interval = IntervalMs(fps);
        var dueMs = frameIndex * interval;
        if (elapsedMs > dueMs + interval * 1.5) return new PumpDecision(true, 0);
        var wait = dueMs - elapsedMs;
        return new PumpDecision(false, wait > 1 ? (int)Math.Ceiling(wait) : 0);
    }
}

public readonly record struct PumpDecision(bool Drop, int WaitMs);
