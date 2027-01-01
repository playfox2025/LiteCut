using System.Diagnostics;

namespace LiteCut.Core.Playback;

/// <summary>播放时钟（session 时间，微秒）：纯静音/无音频时用 QPC，采音频时用音频时钟。</summary>
public interface IClock
{
    long PositionUs { get; }
    bool IsRunning { get; }
}

/// <summary>会话时钟控制面：引擎只通过这四个动作驱动时钟，QPC 与音频时钟都实现它。</summary>
public interface ISessionClock : IClock
{
    /// <summary>时钟类型（"qpc" / "wasapi"），用于日志与摘要。</summary>
    string Kind { get; }

    /// <summary>从 startPositionUs 开始走。</summary>
    void Start(long startPositionUs = 0);

    /// <summary>暂停并保留位置；Resume 后继续。</summary>
    void Pause();

    /// <summary>从暂停位置继续。</summary>
    void Resume();

    /// <summary>改位置（未走时停在新位置）。</summary>
    void Seek(long positionUs);
}

/// <summary>QPC 时钟的纯数学（可注入刻度与频率，便于单测）。</summary>
public static class QpcClockMath
{
    /// <summary>两个 QPC 刻度之间的微秒数（向下取整；倒退返回 0）。</summary>
    public static long ElapsedUs(long startQpcTicks, long nowQpcTicks, long frequency)
    {
        if (frequency <= 0) throw new ArgumentOutOfRangeException(nameof(frequency));
        var delta = nowQpcTicks - startQpcTicks;
        if (delta <= 0) return 0;
        var seconds = delta / frequency;
        var remainder = delta % frequency;
        return seconds * 1_000_000 + remainder * 1_000_000 / frequency;
    }
}

/// <summary>
/// 锚点外推的 QPC 时钟：Start 记录 (当前位置, 刻度)，运行中 PositionUs = 锚点位置 + 已流逝微秒。
/// 暂停/拖动重建锚点；没有音频会话（纯静音、纯图片/文字）时由它驱动走带。
/// </summary>
public sealed class QpcClock : ISessionClock
{
    private readonly Func<long> _nowTicks;
    private readonly long _frequency;
    private long _anchorTicks;
    private long _anchorPositionUs;
    private bool _running;

    public QpcClock(Func<long>? nowTicks = null, long? frequency = null)
    {
        _frequency = frequency ?? Stopwatch.Frequency;
        if (_frequency <= 0) throw new ArgumentOutOfRangeException(nameof(frequency));
        _nowTicks = nowTicks ?? (() => Stopwatch.GetTimestamp());
    }

    public bool IsRunning => _running;
    public long Frequency => _frequency;
    public string Kind => "qpc";

    public long PositionUs
    {
        get
        {
            if (!_running) return _anchorPositionUs;
            return _anchorPositionUs + QpcClockMath.ElapsedUs(_anchorTicks, _nowTicks(), _frequency);
        }
    }

    /// <summary>从 startPositionUs 开始（重新锚定到当前刻度）。</summary>
    public void Start(long startPositionUs = 0)
    {
        _anchorPositionUs = startPositionUs;
        _anchorTicks = _nowTicks();
        _running = true;
    }

    /// <summary>暂停：停住的位置保留。</summary>
    public void Pause()
    {
        if (!_running) return;
        _anchorPositionUs = PositionUs;
        _running = false;
    }

    /// <summary>从上次暂停的位置继续（重新锚定到当前刻度）。</summary>
    public void Resume()
    {
        if (_running) return;
        _anchorTicks = _nowTicks();
        _running = true;
    }

    /// <summary>改位置：运行中继续走，暂停中则停在新位置。</summary>
    public void Seek(long positionUs)
    {
        _anchorPositionUs = Math.Max(0, positionUs);
        _anchorTicks = _nowTicks();
    }
}

/// <summary>
/// 音频时钟的纯数学：采样帧↔微秒、两次设备位置采样之间的 QPC 外推。
/// 真实设备位置由 WASAPI IAudioClock::GetPosition（以音频帧计）提供，采集层见 UI 工程。
/// </summary>
public static class AudioClockMath
{
    public static long FramesToUs(long frames, int sampleRate) =>
        sampleRate <= 0 ? 0 : (long)Math.Round(frames * 1_000_000.0 / sampleRate);

    public static long UsToFrames(long us, int sampleRate) =>
        sampleRate <= 0 ? 0 : (long)Math.Round(us * sampleRate / 1_000_000.0);

    /// <summary>
    /// 设备位置采样落在上次采样之后：用 QPC 从 sampledAtTicks 外推到 nowTicks（最多 maxExtrapolationUs）。
    /// stalled（欠载/设备无进展）时不外推，直接返回 sampledPositionUs。
    /// </summary>
    public static long ExtrapolatedPositionUs(
        long sampledPositionUs,
        long sampledAtQpcTicks,
        long nowQpcTicks,
        long frequency,
        bool stalled,
        long maxExtrapolationUs = 60_000)
    {
        if (stalled) return sampledPositionUs;
        var extra = QpcClockMath.ElapsedUs(sampledAtQpcTicks, nowQpcTicks, frequency);
        if (extra > maxExtrapolationUs) extra = maxExtrapolationUs;
        return sampledPositionUs + extra;
    }
}
