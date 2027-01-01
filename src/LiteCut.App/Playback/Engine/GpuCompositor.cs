using System.Diagnostics;
using LiteCut.App.Interop;

namespace LiteCut.App.Playback.Engine;

/// <summary>
/// M3 合成器：把解码器纹理（NV12 或 BGRA）经 D3D11 VideoProcessor 缩放/色彩转换到展示器的 BGRA8 输出纹理。
/// 只在会话 tick 线程的 Present 里同步调用（由 D3DImagePresenter 的锁串行化），不持有自己的线程。
/// 同步：VideoProcessorBlt 是 GPU 异步的，拷 1×1 到 staging 再 Map(READ) 会等它真正完成（M0 的结论：
/// 事件查询会假完成，Map 不会）。否则 D3D9 共享纹理里还是上一帧。
/// </summary>
public sealed class GpuCompositor : IDisposable
{
    private readonly GpuDevice _gpu;
    private readonly Stopwatch _sw = new();
    private IntPtr _enumerator, _processor, _outView, _outTex;
    private int _dstW, _dstH;
    private uint _inW, _inH;
    private bool _inBgra;
    private bool _disposed;

    public GpuCompositor(GpuDevice gpu)
    {
        _gpu = gpu ?? throw new ArgumentNullException(nameof(gpu));
    }

    /// <summary>成功合成到展示纹理的帧数。</summary>
    public long BlittedFrames { get; private set; }
    /// <summary>VideoProcessorBlt 调用耗时（异步，通常很小）。</summary>
    public double LastBlitMs { get; private set; }
    /// <summary>GPU 同步（1×1 拷贝 + Map）耗时，包含 VP blt 实际完成时间。</summary>
    public double LastSyncMs { get; private set; }
    /// <summary>VideoProcessor / 输出视图重建次数（尺寸、输入规格、帧率变化时重建）。</summary>
    public int ProcessorBuilds { get; private set; }
    /// <summary>已建立的在用输入规格/输出纹理描述（诊断日志用）。</summary>
    public string CurrentKey => _processor == IntPtr.Zero ? "" : $"{_inW}x{_inH}{(_inBgra ? "bgra" : "nv12")}->{_dstW}x{_dstH}";
    public string LastError { get; private set; } = "";

    /// <summary>诊断：写回读回用的输出纹理中心小块尺寸。</summary>
    public const int PatchW = 96, PatchH = 54;
    /// <summary>诊断：最近一次 blit 完成后，从输出纹理中心小块读回的亮度均值（0..255）。</summary>
    public double LastSignature { get; private set; }

    public bool Blit(VideoFrame frame, IntPtr dstTexture, int dstW, int dstH, IntPtr staging1x1)
    {
        if (_disposed) return false;
        try
        {
            EnsureProcessor(frame, dstTexture, dstW, dstH);
            var ivd = new D3D11_VIDEO_PROCESSOR_INPUT_VIEW_DESC
            {
                FourCC = 0,
                ViewDimension = 1, // TEXTURE2D
                MipSlice = 0,
                ArraySlice = frame.SubresourceIndex,
            };
            PlaybackHr.Check(D3D11.CreateVideoProcessorInputView(_gpu.VideoDevice, frame.Texture, _enumerator, ref ivd, out IntPtr inView), "CreateVideoProcessorInputView");
            try
            {
                var stream = new D3D11_VIDEO_PROCESSOR_STREAM
                {
                    Enable = 1,
                    OutputIndex = 0,
                    InputFrameOrField = 0,
                    PastFrames = 0,
                    FutureFrames = 0,
                    pInputSurface = inView,
                };
                _sw.Restart();
                PlaybackHr.Check(D3D11.VideoProcessorBlt(_gpu.VideoContext, _processor, _outView, 0, ref stream), "VideoProcessorBlt");
                LastBlitMs = _sw.Elapsed.TotalMilliseconds;
            }
            finally
            {
                Com.Release(inView);
            }

            _sw.Restart();
            int pw = Math.Min(PatchW, dstW), ph = Math.Min(PatchH, dstH);
            int px = (dstW - pw) / 2, py = (dstH - ph) / 2;
            var box = new D3D11_BOX { Left = (uint)px, Top = (uint)py, Front = 0, Right = (uint)(px + pw), Bottom = (uint)(py + ph), Back = 1 };
            D3D11.CopySubresourceRegion(_gpu.Context, staging1x1, 0, 0, 0, 0, dstTexture, 0, ref box);
            PlaybackHr.Check(D3D11.Map(_gpu.Context, staging1x1, 0, 1 /*READ*/, 0, out var mapped), "Map(sync)");
            double sum = 0;
            unsafe
            {
                byte* p = (byte*)mapped.pData;
                for (int y = 0; y < ph; y++)
                {
                    byte* row = p + (long)y * mapped.RowPitch;
                    for (int x = 0; x < pw * 4; x += 4) sum += row[x] + row[x + 1] + row[x + 2];
                }
            }
            D3D11.Unmap(_gpu.Context, staging1x1, 0);
            LastSignature = sum / (pw * ph * 3.0);
            LastSyncMs = _sw.Elapsed.TotalMilliseconds;

            BlittedFrames++;
            LastError = "";
            return true;
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            return false;
        }
    }

    private void EnsureProcessor(VideoFrame frame, IntPtr dstTexture, int dstW, int dstH)
    {
        uint inW = (uint)frame.CodedWidth, inH = (uint)frame.CodedHeight, outW = (uint)dstW, outH = (uint)dstH;
        if (_processor != IntPtr.Zero && _outTex == dstTexture && _dstW == dstW && _dstH == dstH
            && _inW == inW && _inH == inH && _inBgra == frame.IsBgra)
            return;

        ReleaseProcessor();
        // 逐帧按需 blt，不做速率转换；输入/输出帧率给同一个固定值只影响 VP 的隔行/降噪启发式。
        var rate = new DXGI_RATIONAL { Numerator = 30, Denominator = 1 };
        var cd = new D3D11_VIDEO_PROCESSOR_CONTENT_DESC
        {
            InputFrameFormat = 0, // PROGRESSIVE
            InputFrameRate = rate,
            InputWidth = inW,
            InputHeight = inH,
            OutputFrameRate = rate,
            OutputWidth = outW,
            OutputHeight = outH,
            Usage = 0, // PLAYBACK_NORMAL
        };
        PlaybackHr.Check(D3D11.CreateVideoProcessorEnumerator(_gpu.VideoDevice, ref cd, out _enumerator), "CreateVideoProcessorEnumerator");
        PlaybackHr.Check(D3D11.CreateVideoProcessor(_gpu.VideoDevice, _enumerator, 0, out _processor), "CreateVideoProcessor");
        var ovd = new D3D11_VIDEO_PROCESSOR_OUTPUT_VIEW_DESC { ViewDimension = 1 /*TEXTURE2D*/, MipSlice = 0 };
        PlaybackHr.Check(D3D11.CreateVideoProcessorOutputView(_gpu.VideoDevice, dstTexture, _enumerator, ref ovd, out _outView), "CreateVideoProcessorOutputView");

        var vctx = _gpu.VideoContext;
        var vp = _processor;
        // NV12：YCbCr BT.709 limited range；BGRA（ffmpeg 转出来的 RGB）本身就是 full-range RGB
        uint inCs = frame.IsBgra ? 0u : (1u << 2) | (1u << 4);
        PlaybackHr.Check(D3D11.SetStreamColorSpace(vctx, vp, 0, inCs), "VideoProcessorSetStreamColorSpace");
        PlaybackHr.Check(D3D11.SetOutputColorSpace(vctx, vp, 0), "VideoProcessorSetOutputColorSpace");
        PlaybackHr.Check(D3D11.SetOutputAlphaFillMode(vctx, vp, 0 /*OPAQUE*/, 0), "VideoProcessorSetOutputAlphaFillMode");
        PlaybackHr.Check(D3D11.SetStreamFrameFormat(vctx, vp, 0, 0 /*PROGRESSIVE*/), "VideoProcessorSetStreamFrameFormat");
        var srcRect = new RECT { Left = 0, Top = 0, Right = (int)frame.CodedWidth, Bottom = (int)frame.CodedHeight };
        var dstRect = new RECT { Left = 0, Top = 0, Right = dstW, Bottom = dstH };
        PlaybackHr.Check(D3D11.SetStreamSourceRect(vctx, vp, 0, true, ref srcRect), "VideoProcessorSetStreamSourceRect");
        PlaybackHr.Check(D3D11.SetStreamDestRect(vctx, vp, 0, true, ref dstRect), "VideoProcessorSetStreamDestRect");
        PlaybackHr.Check(D3D11.SetOutputTargetRect(vctx, vp, true, ref dstRect), "VideoProcessorSetOutputTargetRect");

        _outTex = dstTexture; _dstW = dstW; _dstH = dstH;
        _inW = inW; _inH = inH; _inBgra = frame.IsBgra;
        ProcessorBuilds++;
    }

    private void ReleaseProcessor()
    {
        // blt 已在 Blit() 里同步完成；这里直接释放视图与处理器
        Com.SafeRelease(ref _outView);
        Com.SafeRelease(ref _processor);
        Com.SafeRelease(ref _enumerator);
        _outTex = IntPtr.Zero;
        _dstW = _dstH = 0;
        _inW = _inH = 0;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        ReleaseProcessor();
    }
}
