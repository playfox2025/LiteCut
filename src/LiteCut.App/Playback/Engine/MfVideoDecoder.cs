using LiteCut.App.Interop;

namespace LiteCut.App.Playback.Engine;

/// <summary>
/// Media Foundation SourceReader 解码器。
/// 硬解（默认）：D3D manager + MF_READWRITE_ENABLE_HARDWARE_TRANSFORMS，输出 IMFSample → IMFDXGIBuffer →
/// ID3D11Texture2D（NV12 纹理数组切片），零拷贝。
/// 软解（software=true）：不挂 D3D manager，MF 自带的软件解码器输出系统内存 NV12，拷进本类的动态纹理池，
/// 之后和硬解帧一样交给合成器（Backend = "mf-sw"）。
/// </summary>
public sealed unsafe class MfVideoDecoder : IVideoDecoder
{
    private static readonly Guid Iid2D = new("7DC9D5F9-9ED9-44ec-9BBB-6B3351F5F5C3"); // IMF2DBuffer

    private readonly GpuDevice _gpu;
    private readonly bool _software;
    private readonly object _poolLock = new();
    private readonly Stack<IntPtr> _free = new();
    private IntPtr _reader, _curType, _nativeType;
    private VideoFrame? _pending;
    private bool _eos, _disposed;

    public string Backend => _software ? "mf-sw" : "mf-hw";
    public bool IsHardware => !_software;
    public int CodedWidth { get; private set; }
    public int CodedHeight { get; private set; }
    public int FpsNum { get; private set; }
    public int FpsDen { get; private set; } = 1;
    public int OrigFpsNum { get; private set; }
    public int OrigFpsDen { get; private set; } = 1;
    public long StartUs => 0;
    // 定位诊断（M2 基准：看 seek 时间花在哪一段）
    public double LastSeekFlushMs { get; private set; }
    public double LastSeekSetPosMs { get; private set; }
    public double LastSeekDropMs { get; private set; }
    public long LastSeekDropped { get; private set; }
    public long LastSeekFirstPtsUs { get; private set; }
    public string SeekDiagnostics => $"flush={LastSeekFlushMs:0.0} setpos={LastSeekSetPosMs:0.0} drop={LastSeekDropped}:{LastSeekDropMs:0.0} firstPts={LastSeekFirstPtsUs / 1000.0:0.0}";

    public MfVideoDecoder(GpuDevice gpu, string path, bool software = false)
    {
        _gpu = gpu ?? throw new ArgumentNullException(nameof(gpu));
        _software = software;
        try { Open(path); }
        catch { Dispose(); throw; }
    }

    private void Open(string path)
    {
        PlaybackHr.Check(Mf.MFCreateAttributes(out IntPtr attrs, 8), "MFCreateAttributes");
        try
        {
            if (!_software)
            {
                PlaybackHr.Check(Mf.SetUnknown(attrs, Guids.MF_SOURCE_READER_D3D_MANAGER, _gpu.MfManager), "SetUnknown(MF_SOURCE_READER_D3D_MANAGER)");
                PlaybackHr.Check(Mf.SetUINT32(attrs, Guids.MF_READWRITE_ENABLE_HARDWARE_TRANSFORMS, 1), "SetUINT32(MF_READWRITE_ENABLE_HARDWARE_TRANSFORMS)");
            }
            PlaybackHr.Check(Mf.SetUINT32(attrs, Guids.MF_SOURCE_READER_ENABLE_ADVANCED_VIDEO_PROCESSING, 1), "SetUINT32(ENABLE_ADVANCED_VIDEO_PROCESSING)");
            PlaybackHr.Check(Mf.MFCreateSourceReaderFromURL(path, attrs, out _reader), "MFCreateSourceReaderFromURL");
        }
        finally { Com.Release(attrs); }

        PlaybackHr.Check(Mf.SetStreamSelection(_reader, Mf.ALL_STREAMS, false), "SetStreamSelection(ALL,false)");
        PlaybackHr.Check(Mf.SetStreamSelection(_reader, Mf.FIRST_VIDEO_STREAM, true), "SetStreamSelection(video,true)");
        PlaybackHr.Check(Mf.GetNativeMediaType(_reader, Mf.FIRST_VIDEO_STREAM, 0, out _nativeType), "GetNativeMediaType");
        PlaybackHr.Check(Mf.GetGUID(_nativeType, Guids.MF_MT_MAJOR_TYPE, out Guid major), "GetGUID(MAJOR_TYPE)");
        if (major != Guids.MFMediaType_Video) throw new InvalidOperationException("源不是视频流: " + major);
        ReadRate(_nativeType, out int on, out int od);
        OrigFpsNum = on; OrigFpsDen = od;

        PlaybackHr.Check(Mf.MFCreateMediaType(out IntPtr want), "MFCreateMediaType");
        try
        {
            PlaybackHr.Check(Mf.SetGUID(want, Guids.MF_MT_MAJOR_TYPE, Guids.MFMediaType_Video), "SetGUID(MAJOR_TYPE)");
            PlaybackHr.Check(Mf.SetGUID(want, Guids.MF_MT_SUBTYPE, Guids.MFVideoFormat_NV12), "SetGUID(SUBTYPE=NV12)");
            PlaybackHr.Check(Mf.SetCurrentMediaType(_reader, Mf.FIRST_VIDEO_STREAM, want), "SetCurrentMediaType(NV12)");
        }
        finally { Com.Release(want); }

        PlaybackHr.Check(Mf.GetCurrentMediaType(_reader, Mf.FIRST_VIDEO_STREAM, out _curType), "GetCurrentMediaType");
        PlaybackHr.Check(Mf.GetGUID(_curType, Guids.MF_MT_SUBTYPE, out Guid sub), "GetGUID(SUBTYPE)");
        if (sub != Guids.MFVideoFormat_NV12) throw new InvalidOperationException("协商结果不是 NV12: " + sub);
        if (Mf.GetUINT64(_curType, Guids.MF_MT_FRAME_SIZE, out ulong size) < 0 || size == 0)
        {
            // 有些容器 current type 不带 FRAME_SIZE：退回 native type
            PlaybackHr.Check(Mf.GetUINT64(_nativeType, Guids.MF_MT_FRAME_SIZE, out size), "GetUINT64(FRAME_SIZE)");
        }
        CodedWidth = (int)(size >> 32);
        CodedHeight = (int)(size & 0xFFFFFFFF);
        if (_software && ((CodedWidth & 1) != 0 || (CodedHeight & 1) != 0))
            throw new InvalidOperationException($"软解输出尺寸不是偶数，无法建 NV12 纹理: {CodedWidth}x{CodedHeight}");
        ReadRate(_curType, out int cn, out int cd);
        if (cn <= 0 || cd <= 0) { cn = on; cd = od; }
        if (cn <= 0 || cd <= 0) { cn = 30; cd = 1; }
        FpsNum = cn; FpsDen = cd;
    }

    private static void ReadRate(IntPtr type, out int num, out int den)
    {
        num = 0; den = 1;
        if (Mf.GetUINT64(type, Guids.MF_MT_FRAME_RATE, out ulong rate) == 0 && rate != 0)
        {
            num = (int)(rate >> 32);
            den = (int)(rate & 0xFFFFFFFF);
            if (den <= 0) den = 1;
        }
    }

    public VideoFrame? ReadFrame()
    {
        if (_pending is not null) { var p = _pending; _pending = null; return p; }
        return ReadRaw();
    }

    private VideoFrame? ReadRaw()
    {
        if (_eos) return null;
        for (int guard = 0; guard < 2_000_000; guard++)
        {
            int hr = Mf.ReadSample(_reader, Mf.FIRST_VIDEO_STREAM, 0, out _, out uint flags, out long ts, out IntPtr sample);
            PlaybackHr.Check(hr, "IMFSourceReader::ReadSample");
            if (sample != IntPtr.Zero)
            {
                bool handedOff = false;
                try
                {
                    if (_software) return ReadSoftwareSample(sample, ts / 10);
                    PlaybackHr.Check(Mf.GetBufferByIndex(sample, 0, out IntPtr buf), "IMFSample::GetBufferByIndex");
                    try
                    {
                        PlaybackHr.Check(Com.QueryInterface(buf, Guids.IMFDXGIBuffer, out IntPtr dxgiBuf), "QI IMFDXGIBuffer");
                        try
                        {
                            PlaybackHr.Check(Mf.DxgiBufferGetSubresourceIndex(dxgiBuf, out uint subIdx), "IMFDXGIBuffer::GetSubresourceIndex");
                            PlaybackHr.Check(Mf.DxgiBufferGetResource(dxgiBuf, Guids.ID3D11Texture2D, out IntPtr tex), "IMFDXGIBuffer::GetResource");
                            uint arr = 1;
                            if (tex != IntPtr.Zero && D3D11.GetDesc(tex, out D3D11_TEXTURE2D_DESC d) == 0) arr = d.ArraySize;
                            var vf = new VideoFrame(tex)
                            {
                                PtsUs = ts / 10,
                                SubresourceIndex = subIdx,
                                CodedWidth = CodedWidth,
                                CodedHeight = CodedHeight,
                                IsBgra = false,
                                ArraySize = arr,
                                Hold = dxgiBuf,
                                HoldSample = sample,
                            };
                            // 采样与 DXGI 缓冲的引用随帧交给播放队列：直到该帧被展示完/丢弃才释放，
                            // 避免解码器回收该采样并把仍在队列/正在显示的纹理切片复写掉（画面倒跳）。
                            handedOff = true;
                            return vf;
                        }
                        finally { if (!handedOff) Com.Release(dxgiBuf); }
                    }
                    finally { Com.Release(buf); }
                }
                finally { if (!handedOff) Com.Release(sample); }
            }
            if ((flags & 0x2) != 0) { _eos = true; return null; }   // MF_SOURCE_READERF_ENDOFSTREAM
        }
        throw new InvalidOperationException("ReadSample 空转过多");
    }

    // ---------------- 软解：系统内存 NV12 → 动态纹理池 ----------------

    private VideoFrame ReadSoftwareSample(IntPtr sample, long ptsUs)
    {
        PlaybackHr.Check(Mf.GetBufferByIndex(sample, 0, out IntPtr buf), "IMFSample::GetBufferByIndex");
        try
        {
            if (Com.QueryInterface(buf, Iid2D, out IntPtr b2d) >= 0)
            {
                try
                {
                    byte* scan0 = null;
                    int pitch = 0;
                    int hr2 = ((delegate* unmanaged[Stdcall]<IntPtr, byte**, int*, int>)Com.Vtbl(b2d)[3])(b2d, &scan0, &pitch);
                    if (hr2 >= 0)
                    {
                        try { return Upload(scan0, pitch, ptsUs); }
                        finally { ((delegate* unmanaged[Stdcall]<IntPtr, int>)Com.Vtbl(b2d)[4])(b2d); } // Unlock2D
                    }
                }
                finally { Com.Release(b2d); }
            }
            // 连续缓冲（NV12 打包）：Y 占 CodedHeight 行、行宽 CodedWidth；UV 紧随其后
            byte* ptr1d = null;
            uint maxLen = 0, curLen = 0;
            int hr = ((delegate* unmanaged[Stdcall]<IntPtr, byte**, uint*, uint*, int>)Com.Vtbl(buf)[3])(buf, &ptr1d, &maxLen, &curLen); // Lock
            PlaybackHr.Check(hr, "IMFMediaBuffer::Lock");
            try
            {
                uint need = (uint)((long)CodedWidth * CodedHeight * 3 / 2);
                if (curLen < need) throw new InvalidOperationException($"软解缓冲太小: {curLen} < {need}");
                return Upload(ptr1d, CodedWidth, ptsUs);
            }
            finally { ((delegate* unmanaged[Stdcall]<IntPtr, int>)Com.Vtbl(buf)[4])(buf); } // Unlock
        }
        finally { Com.Release(buf); }
    }

    private IntPtr AcquireTexture()
    {
        lock (_poolLock)
        {
            if (_free.Count > 0) return _free.Pop();
        }
        var desc = new D3D11_TEXTURE2D_DESC
        {
            Width = (uint)CodedWidth,
            Height = (uint)CodedHeight,
            MipLevels = 1,
            ArraySize = 1,
            Format = 103, // DXGI_FORMAT_NV12
            SampleDesc = new DXGI_SAMPLE_DESC { Count = 1, Quality = 0 },
            Usage = 2,          // D3D11_USAGE_DYNAMIC
            BindFlags = 0x8,    // D3D11_BIND_SHADER_RESOURCE
            CPUAccessFlags = 0x10000, // D3D11_CPU_ACCESS_WRITE
            MiscFlags = 0,
        };
        int hr = D3D11.CreateTexture2D(_gpu.Device, ref desc, IntPtr.Zero, out var tex);
        if (hr < 0) throw new InvalidOperationException($"软解创建 NV12 纹理失败: 0x{(uint)hr:X8}");
        return tex;
    }

    private void ReturnTexture(IntPtr tex)
    {
        bool release;
        lock (_poolLock)
        {
            release = _disposed || _free.Count >= 8;
            if (!release) _free.Push(tex);
        }
        if (release) Com.Release(tex);
    }

    private VideoFrame Upload(byte* src, int srcPitch, long ptsUs)
    {
        int w = CodedWidth, h = CodedHeight;
        IntPtr tex = AcquireTexture();
        D3D11_MAPPED_SUBRESOURCE mapped;
        int hr = D3D11.Map(_gpu.Context, tex, 0, 4 /* WRITE_DISCARD */, 0, out mapped);
        if (hr < 0) { ReturnTexture(tex); throw new InvalidOperationException($"Map(NV12 upload) failed: 0x{(uint)hr:X8}"); }
        try
        {
            byte* dst = (byte*)mapped.pData;
            for (int y = 0; y < h; y++)
                Buffer.MemoryCopy(src + (long)y * srcPitch, dst + (long)y * mapped.RowPitch, mapped.RowPitch, w);
            byte* srcUv = src + (long)h * srcPitch;
            byte* dstUv = dst + (long)mapped.RowPitch * h;
            for (int y = 0; y < h / 2; y++)
                Buffer.MemoryCopy(srcUv + (long)y * srcPitch, dstUv + (long)y * mapped.RowPitch, mapped.RowPitch, w);
        }
        finally { D3D11.Unmap(_gpu.Context, tex, 0); }
        var frame = new VideoFrame(tex)
        {
            PtsUs = ptsUs,
            SubresourceIndex = 0,
            CodedWidth = CodedWidth,
            CodedHeight = CodedHeight,
            IsBgra = false,
            ArraySize = 1,
        };
        frame.ReturnToPool = ReturnTexture;
        return frame;
    }

    public void Seek(long sourceUs)
    {
        if (sourceUs < 0) sourceUs = 0;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        PlaybackHr.Check(Mf.Flush(_reader, Mf.FIRST_VIDEO_STREAM), "IMFSourceReader::Flush");
        LastSeekFlushMs = sw.Elapsed.TotalMilliseconds;
        sw.Restart();
        PlaybackHr.Check(Mf.SetCurrentPosition(_reader, sourceUs * 10), "IMFSourceReader::SetCurrentPosition");
        LastSeekSetPosMs = sw.Elapsed.TotalMilliseconds;
        sw.Restart();
        LastSeekDropped = 0;
        LastSeekDropMs = 0;
        LastSeekFirstPtsUs = -1;
        _eos = false;
        _pending?.Dispose();
        _pending = null;
        if (sourceUs <= 0) return;

        long halfFrameUs = FpsNum > 0 && FpsDen > 0 ? FpsDen * 1_000_000L / (2L * FpsNum) : 16_667;
        long threshold = sourceUs - halfFrameUs;
        if (threshold <= 0) return;

        // SetCurrentPosition 落在目标前的关键帧：丢掉早于目标的帧，把第一帧够格的留作下一帧返回。
        while (true)
        {
            var f = ReadRaw();
            if (f == null) return;
            LastSeekDropped++;
            if (LastSeekFirstPtsUs < 0) LastSeekFirstPtsUs = f.PtsUs;
            LastSeekDropMs = sw.Elapsed.TotalMilliseconds;
            if (f.PtsUs >= threshold) { _pending = f; return; }
            f.Dispose();
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _pending?.Dispose();
        _pending = null;
        if (_reader != IntPtr.Zero) { try { Mf.Flush(_reader, Mf.ALL_STREAMS); } catch { } }
        Com.SafeRelease(ref _curType);
        Com.SafeRelease(ref _nativeType);
        Com.SafeRelease(ref _reader);
        lock (_poolLock)
        {
            while (_free.Count > 0) Com.Release(_free.Pop());
        }
    }
}
