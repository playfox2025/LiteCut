using System.Globalization;

namespace LiteCut.Core.Time;

/// <summary>有理数帧率，全整数运算（SPEC §5.1）。</summary>
public readonly record struct FrameRate(int Num, int Den)
{
    public static readonly FrameRate Fps30 = new(30, 1);
    public static readonly FrameRate Fps2997 = new(30000, 1001);
    public static readonly FrameRate Fps25 = new(25, 1);
    public static readonly FrameRate Fps24 = new(24, 1);
    public static readonly FrameRate Fps60 = new(60, 1);

    public double Value => Num / (double)Den;
    public int Nominal => Math.Max(1, (int)Math.Round(Value, MidpointRounding.AwayFromZero));

    public bool IsValid => Num > 0 && Den > 0 && Num <= 1_000_000 && Den <= 1_000_000;

    public long FrameToUs(long frame) => frame * 1_000_000L * Den / Num;

    public long UsToFrame(long us) => us <= 0 ? 0 : (long)((decimal)us * Num / (1_000_000m * Den));

    /// <summary>四舍五入到最近帧号：FrameToUs 是截断，UsToFrame 再截断会把 33333µs 判回第 0 帧（逐帧步进会卡在第 1 帧）。</summary>
    public long UsToFrameRounded(long us) =>
        us <= 0 ? 0 : (long)Math.Round((double)us * Num / (1_000_000.0 * Den), MidpointRounding.AwayFromZero);

    public long SnapUs(long us) => FrameToUs((long)Math.Round((double)us * Num / (1_000_000.0 * Den), MidpointRounding.AwayFromZero));

    public long FrameDurationUs => Math.Max(1, (long)Math.Round(1_000_000.0 * Den / Num));

    public string Display => Num == 30 && Den == 1 ? "30" : $"{Num}/{Den}";
}

public static class Timecode
{
    public static long FramesToUs(long frames, FrameRate fps) => fps.FrameToUs(frames);

    public static long UsToFrames(long us, FrameRate fps) => fps.UsToFrame(us);

    /// <summary>HH:MM:SS:FF（非丢帧）。</summary>
    public static string Format(long us, FrameRate fps)
    {
        if (us < 0) us = 0;
        var nominal = fps.Nominal;
        var totalFrames = fps.UsToFrame(us);
        var frameInSecond = totalFrames % nominal;
        var totalSeconds = us / 1_000_000L;
        var hh = totalSeconds / 3600;
        var mm = totalSeconds / 60 % 60;
        var ss = totalSeconds % 60;
        return $"{hh:00}:{mm:00}:{ss:00}:{frameInSecond:00}";
    }

    /// <summary>解析 HH:MM:SS:FF / MM:SS:FF / SS:FF / 秒数；失败返回 false。结果吸附到帧。</summary>
    public static bool TryParse(string? text, FrameRate fps, out long us)
    {
        us = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        text = text.Trim();
        var parts = text.Split(':', StringSplitOptions.TrimEntries);
        if (parts.Length is < 2 or > 4) return false;
        var nums = new long[parts.Length];
        for (var i = 0; i < parts.Length; i++)
        {
            if (!long.TryParse(parts[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out nums[i]) ||
                nums[i] < 0) return false;
        }

        long frames;
        long seconds;
        switch (parts.Length)
        {
            case 2: // SS:FF
                seconds = nums[0];
                frames = nums[1];
                break;
            case 3: // MM:SS:FF
                seconds = nums[0] * 60 + nums[1];
                frames = nums[2];
                break;
            default: // HH:MM:SS:FF
                seconds = nums[0] * 3600 + nums[1] * 60 + nums[2];
                frames = nums[3];
                break;
        }

        if (frames >= fps.Nominal) return false;
        us = seconds * 1_000_000L + fps.FrameToUs(frames);
        return true;
    }

    public static string FormatDuration(long us)
    {
        if (us < 0) us = 0;
        var t = TimeSpan.FromTicks(us * 10);
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes:00}:{t.Seconds:00}";
    }
}
