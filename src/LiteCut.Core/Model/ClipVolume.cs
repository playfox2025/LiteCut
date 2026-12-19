namespace LiteCut.Core.Model;

/// <summary>
/// 剪辑音量（dB）的统一约束：范围 ±100 dB，最小步进 0.5 dB（用户 2026-12-15 需求，I-72）。
/// </summary>
public static class ClipVolume
{
    public const double MinDb = -100;
    public const double MaxDb = 100;
    public const double StepDb = 0.5;

    /// <summary>过滤非有限值、按 0.5 dB 取整（远离零）并夹到 ±100。</summary>
    public static double Clamp(double db)
    {
        if (double.IsNaN(db) || double.IsInfinity(db)) return 0;
        var snapped = Math.Round(db / StepDb, MidpointRounding.AwayFromZero) * StepDb;
        return Math.Clamp(snapped, MinDb, MaxDb);
    }

    /// <summary>按 0.5 dB 步数增减（键盘左右键 / 鼠标滚轮），结果仍按 0.5 dB 对齐并夹到 ±100。</summary>
    public static double Step(double db, int steps) => Clamp(Clamp(db) + steps * StepDb);
}
