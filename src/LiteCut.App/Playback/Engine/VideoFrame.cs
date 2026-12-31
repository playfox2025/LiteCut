using LiteCut.App.Interop;

namespace LiteCut.App.Playback.Engine;

/// <summary>
/// 一帧已解码的画面：持有解码器输出纹理（ID3D11Texture2D，AddRef 过；Dispose 释放）。
/// 硬解路径下纹理来自 MF 解码器的纹理数组，<see cref="SubresourceIndex"/> 是数组切片；
/// 软件/fallback 路径是引擎自有纹理的切片 0。
/// </summary>
public sealed class VideoFrame : IDisposable
{
    private IntPtr _texture;

    public IntPtr Texture => _texture;
    /// <summary>解码器输出的源 PTS（微秒）。</summary>
    public long PtsUs { get; init; }
    /// <summary>映射到 session 时间轴后的 PTS（微秒），由 PlaybackSession 填。</summary>
    public long SessionPtsUs { get; set; }
    /// <summary>该帧在展示时间轴上的时长（微秒），由 PlaybackSession 填。</summary>
    public long DurationUs { get; set; }
    public uint SubresourceIndex { get; init; }
    public int CodedWidth { get; init; }
    public int CodedHeight { get; init; }
    /// <summary>true = BGRA8（FFmpeg 软解 fallback），false = NV12（MF 硬解）。</summary>
    public bool IsBgra { get; init; }
    /// <summary>纹理数组底层数组大小（诊断用）。</summary>
    public uint ArraySize { get; init; }

    internal VideoFrame(IntPtr texture) { _texture = texture; }

    /// <summary>可选：Dispose 时把纹理还给解码器纹理池，而不是直接 Release 掉。</summary>
    internal Action<IntPtr>? ReturnToPool;

    public void Dispose()
    {
        var t = _texture;
        _texture = IntPtr.Zero;
        if (t == IntPtr.Zero) return;
        if (ReturnToPool is not null) ReturnToPool(t);
        else Com.Release(t);
    }
}
