namespace LiteCut.App.Playback.Engine;

/// <summary>
/// 视频解码器抽象（M2）：顺序读出解码帧；定位由调用方用 <see cref="Seek"/> 完成。
/// 实现：MfVideoDecoder（硬解），FfmpegPipeVideoDecoder（软解 fallback）。
/// 非线程安全：同一时刻只能有一个线程调用 ReadFrame / Seek / Dispose。
/// </summary>
public interface IVideoDecoder : IDisposable
{
    /// <summary>后端标识："mf-hw" / "ffmpeg-pipe"。</summary>
    string Backend { get; }
    bool IsHardware { get; }
    /// <summary>解码器协商出的编码尺寸（可能含对齐 padding，如 2592×1088）。</summary>
    int CodedWidth { get; }
    int CodedHeight { get; }
    /// <summary>帧率（来自媒体类型/容器，未必精确）。</summary>
    int FpsNum { get; }
    int FpsDen { get; }
    /// <summary>源时间范围起点（微秒，MF 首帧 PTS 通常为 0）。</summary>
    long StartUs { get; }

    /// <summary>读下一帧（阻塞直到有帧或 EOS）；EOS 返回 null。</summary>
    VideoFrame? ReadFrame();

    /// <summary>
    /// 定位：丢弃已缓冲的帧并跳到 <paramref name="sourceUs"/> 附近，下一次 ReadFrame 返回
    /// PTS 不小于 (sourceUs - 半帧) 的第一帧。软/硬解都按“关键帧 + 丢弃读”实现。
    /// </summary>
    void Seek(long sourceUs);
}
