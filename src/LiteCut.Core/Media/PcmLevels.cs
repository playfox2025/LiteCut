namespace LiteCut.Core.Media;

/// <summary>PCM s16le 电平统计（播放峰值自证用）。</summary>
public static class PcmLevels
{
    /// <summary>
    /// s16le 采样峰值（0..32768 的整数幅度，小端）。
    /// 必须先把 short 提升为 int 再取绝对值：<c>Math.Abs((short)short.MinValue)</c> 会抛 OverflowException，
    /// 喂料线程被外层 catch 吞掉后静默退出，听感是播几秒后彻底没声（I-119）。
    /// </summary>
    public static int PeakSample(ReadOnlySpan<byte> s16le)
    {
        var peak = 0;
        for (var i = 0; i + 1 < s16le.Length; i += 2)
        {
            var v = Math.Abs((int)(short)(s16le[i] | (s16le[i + 1] << 8)));
            if (v > peak) peak = v;
        }
        return peak;
    }

    /// <summary>把整数幅度归一化到 0..1；-32768 记为满幅 1。</summary>
    public static double PeakLevel(int peakSample) => Math.Min(1.0, peakSample / (double)short.MaxValue);
}
