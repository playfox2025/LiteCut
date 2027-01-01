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
    private IntPtr _hold;
    private IntPtr _holdSample;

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

    /// <summary>
    /// 硬解路径：解码器输出缓冲（IMFDXGIBuffer）的引用。MF 的 DXGI 缓冲池只会在缓冲引用全部释放后
    /// 才把它交给下一次解码；提前释放会让后续解码覆盖仍在队列/正在显示的纹理切片（画面倒跳、撕裂）。
    /// 必须活到本帧 Dispose。
    /// </summary>
    internal IntPtr Hold { get => _hold; init => _hold = value; }

    /// <summary>
    /// 硬解路径：IMFSample 的引用（源 Reader 的输出采样所有权凭证）。MF 的采样分配器只在采样引用全部释放后
    /// 才重用它；必须活到本帧 Dispose，否则下一次解码的采样可能回收同一缓冲。
    /// </summary>
    internal IntPtr HoldSample { get => _holdSample; init => _holdSample = value; }

    /// <summary>可选：Dispose 时把纹理还给解码器纹理池，而不是直接 Release 掉。</summary>
    internal Action<IntPtr>? ReturnToPool;

    public void Dispose()
    {
        var t = _texture;
        _texture = IntPtr.Zero;
        if (t != IntPtr.Zero)
        {
            if (ReturnToPool is not null) ReturnToPool(t);
            else Com.Release(t);
        }
        var h = _hold;
        _hold = IntPtr.Zero;
        if (h != IntPtr.Zero) Com.Release(h);
        var hs = _holdSample;
        _holdSample = IntPtr.Zero;
        if (hs != IntPtr.Zero) Com.Release(hs);
    }
}
