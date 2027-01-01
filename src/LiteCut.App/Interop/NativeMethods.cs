using System;
using System.Runtime.InteropServices;

namespace LiteCut.App.Interop;

// Ported from the M0 spike (.tmp\spike\MfSpike\Native.cs): minimal hand-written COM slot calls,
// no NuGet, no generated interop. Slot numbers come from the Windows SDK / mingw-w64 headers.

// ---------------------------------------------------------------------------
// Minimal hand-written COM slot calls (no NuGet, no generated interop).
// Slot numbers come from Windows SDK headers (d3d11.h / mfreadwrite.h /
// mfobjects.h / d3d9.h / dxgi.h); the IUnknown slots 0..2 are included.
// ---------------------------------------------------------------------------

internal static unsafe class Com
{
    public static void** Vtbl(IntPtr p) => *(void***)p;

    public static int QueryInterface(IntPtr p, Guid iid, out IntPtr result)
    {
        Guid g = iid;
        IntPtr r;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)Vtbl(p)[0])(p, &g, &r);
        result = r;
        return hr;
    }

    public static uint Release(IntPtr p) =>
        p == IntPtr.Zero ? 0 : ((delegate* unmanaged[Stdcall]<IntPtr, uint>)Vtbl(p)[2])(p);

    public static uint AddRef(IntPtr p) =>
        p == IntPtr.Zero ? 0 : ((delegate* unmanaged[Stdcall]<IntPtr, uint>)Vtbl(p)[1])(p);

    public static void SafeRelease(ref IntPtr p)
    {
        if (p != IntPtr.Zero) { Release(p); p = IntPtr.Zero; }
    }
}

internal static class Guids
{
    public static Guid Parse(string s) => Guid.Parse(s);

    // D3D11
    public static readonly Guid ID3D11Texture2D = Parse("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
    public static readonly Guid ID3D11VideoDevice = Parse("10ec4d5b-975a-4689-b9e4-d0aac30fe333");
    public static readonly Guid ID3D11VideoContext = Parse("61f21c45-3c0e-4a74-9cea-67100d9ad5e4");
    public static readonly Guid IDXGIDevice = Parse("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
    public static readonly Guid IDXGIFactory1 = Parse("770aae78-f26f-4dba-a829-253c83d1b387");
    public static readonly Guid IDXGIResource = Parse("035f3ab4-482e-4e50-b41f-8a7f8bd8960b");
    public static readonly Guid IMFDXGIBuffer = Parse("e7174cfa-1c9e-48b1-8866-626226bfc258");

    // Media Foundation attributes
    public static readonly Guid MF_MT_MAJOR_TYPE = Parse("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
    public static readonly Guid MF_MT_SUBTYPE = Parse("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
    public static readonly Guid MF_MT_FRAME_SIZE = Parse("1652c33d-d6b2-4012-b834-72030849a37d");
    public static readonly Guid MF_MT_FRAME_RATE = Parse("c459a2e8-3d2c-4e44-b132-fee5156c7bb0");
    public static readonly Guid MF_MT_PIXEL_ASPECT_RATIO = Parse("c6376a1e-8d0a-4027-be45-6d9a0ad39bb6");
    public static readonly Guid MF_MT_ALL_SAMPLES_INDEPENDENT = Parse("c9173739-5e56-461c-b713-46fb995cb95f");
    public static readonly Guid MF_MT_INTERLACE_MODE = Parse("e2724bb8-e676-4806-b4b2-a8d6efb44ccd");
    public static readonly Guid MF_MT_DEFAULT_STRIDE = Parse("644b4e48-1e02-4516-b0eb-c01ca9d49ac6");
    public static readonly Guid MF_MT_VIDEO_ROTATION = Parse("c380465d-2271-428c-9b83-ecea3b4a84ee");
    public static readonly Guid MF_MT_YUV_MATRIX = Parse("3e23d450-2c75-4d25-a00e-b91670d12327");
    public static readonly Guid MF_MT_VIDEO_NOMINAL_RANGE = Parse("c21b8ee5-b956-4071-8daf-325edf5cab11");
    public static readonly Guid MF_MT_VIDEO_PRIMARIES = Parse("dbfbe4d7-0740-4ee0-8192-850ab0e21935");
    public static readonly Guid MF_MT_TRANSFER_FUNCTION = Parse("5fb0fce9-be5c-4935-a811-ec838f8eed93");
    public static readonly Guid MF_MT_AVG_BITRATE = Parse("20332624-fb0d-4d9e-bd0d-cbf6786c102e");
    public static readonly Guid MF_PD_DURATION = Parse("6c990d33-bb8e-477a-8598-0d5d96fcd88a");

    // Source reader attributes
    public static readonly Guid MF_SOURCE_READER_D3D_MANAGER = Parse("ec822da2-e1e9-4b29-a0d8-563c719f5269");
    public static readonly Guid MF_SOURCE_READER_DISABLE_DXVA = Parse("aa456cfd-3943-4a1e-a77d-1838c0ea2e35");
    public static readonly Guid MF_SOURCE_READER_ENABLE_VIDEO_PROCESSING = Parse("fb394f3d-ccf1-42ee-bbb3-f9b845d5681d");
    public static readonly Guid MF_SOURCE_READER_ENABLE_ADVANCED_VIDEO_PROCESSING = Parse("0f81da2c-b537-4672-a8b2-a681b17307a3");
    public static readonly Guid MF_SOURCE_READER_D3D11_BIND_FLAGS = Parse("33f3197b-f73a-4e14-8d85-0e4c4368788d");
    public static readonly Guid MF_READWRITE_ENABLE_HARDWARE_TRANSFORMS = Parse("a634a91c-822b-41b9-a494-4de4643612b0");
    public static readonly Guid MF_LOW_LATENCY = Parse("9c27891a-ed7a-40e1-88e8-b22727a024ee");

    // Media types / formats
    public static readonly Guid MFMediaType_Video = Parse("73646976-0000-0010-8000-00aa00389b71");
    public static readonly Guid MFVideoFormat_NV12 = Parse("3231564e-0000-0010-8000-00aa00389b71");
    public static readonly Guid MFVideoFormat_RGB32 = Parse("00000016-0000-0010-8000-00aa00389b71");
    public static readonly Guid MFVideoFormat_H264 = Parse("34363248-0000-0010-8000-00aa00389b71");
    public static readonly Guid MFVideoFormat_HEVC = Parse("43564548-0000-0010-8000-00aa00389b71");
}

internal struct LUID { public uint LowPart; public int HighPart; }

internal struct DXGI_SAMPLE_DESC { public uint Count; public uint Quality; }
internal struct DXGI_RATIONAL { public uint Numerator; public uint Denominator; }

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct DXGI_ADAPTER_DESC
{
    public fixed char Description[128];
    public uint VendorId;
    public uint DeviceId;
    public uint SubSysId;
    public uint Revision;
    public nuint DedicatedVideoMemory;
    public nuint DedicatedSystemMemory;
    public nuint SharedSystemMemory;
    public LUID AdapterLuid;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct DXGI_ADAPTER_DESC1
{
    public fixed char Description[128];
    public uint VendorId;
    public uint DeviceId;
    public uint SubSysId;
    public uint Revision;
    public nuint DedicatedVideoMemory;
    public nuint DedicatedSystemMemory;
    public nuint SharedSystemMemory;
    public LUID AdapterLuid;
    public uint Flags;
}

[StructLayout(LayoutKind.Sequential)]
internal struct D3D11_TEXTURE2D_DESC
{
    public uint Width;
    public uint Height;
    public uint MipLevels;
    public uint ArraySize;
    public uint Format;
    public DXGI_SAMPLE_DESC SampleDesc;
    public uint Usage;
    public uint BindFlags;
    public uint CPUAccessFlags;
    public uint MiscFlags;
}

[StructLayout(LayoutKind.Sequential)]
internal struct D3D11_QUERY_DESC
{
    public uint Query;
    public uint MiscFlags;
}

[StructLayout(LayoutKind.Sequential)]
internal struct D3D11_MAPPED_SUBRESOURCE
{
    public IntPtr pData;
    public uint RowPitch;
    public uint DepthPitch;
}

[StructLayout(LayoutKind.Sequential)]
internal struct RECT { public int Left, Top, Right, Bottom; }

[StructLayout(LayoutKind.Sequential)]
internal struct D3D11_BOX { public uint Left, Top, Front, Right, Bottom, Back; }

[StructLayout(LayoutKind.Sequential)]
internal struct D3D11_VIDEO_PROCESSOR_CONTENT_DESC
{
    public uint InputFrameFormat;
    public DXGI_RATIONAL InputFrameRate;
    public uint InputWidth;
    public uint InputHeight;
    public DXGI_RATIONAL OutputFrameRate;
    public uint OutputWidth;
    public uint OutputHeight;
    public uint Usage;
}

[StructLayout(LayoutKind.Sequential)]
internal struct D3D11_VIDEO_PROCESSOR_INPUT_VIEW_DESC
{
    public uint FourCC;
    public uint ViewDimension;
    public uint MipSlice;
    public uint ArraySlice;
}

[StructLayout(LayoutKind.Sequential)]
internal struct D3D11_VIDEO_PROCESSOR_OUTPUT_VIEW_DESC
{
    public uint ViewDimension;
    public uint MipSlice;
}

[StructLayout(LayoutKind.Sequential)]
internal struct D3D11_VIDEO_PROCESSOR_STREAM
{
    public int Enable;
    public uint OutputIndex;
    public uint InputFrameOrField;
    public uint PastFrames;
    public uint FutureFrames;
    public IntPtr ppPastSurfaces;
    public IntPtr pInputSurface;
    public IntPtr ppFutureSurfaces;
    public IntPtr ppPastSurfacesRight;
    public IntPtr pInputSurfaceRight;
    public IntPtr ppFutureSurfacesRight;
}

[StructLayout(LayoutKind.Sequential)]
internal struct D3DPRESENT_PARAMETERS
{
    public uint BackBufferWidth;
    public uint BackBufferHeight;
    public uint BackBufferFormat;
    public uint BackBufferCount;
    public int MultiSampleType;
    public uint MultiSampleQuality;
    public int SwapEffect;
    public IntPtr hDeviceWindow;
    public int Windowed;
    public int EnableAutoDepthStencil;
    public uint AutoDepthStencilFormat;
    public uint Flags;
    public uint FullScreen_RefreshRateInHz;
    public uint PresentationInterval;
}

internal struct D3DLOCKED_RECT
{
    public int Pitch;
    public IntPtr pBits;
}

[StructLayout(LayoutKind.Sequential)]
internal struct PROPVARIANT
{
    public ushort vt;
    public ushort r1, r2, r3;
    public long hVal;
}

// ---------------------------------------------------------------------------
// API wrappers
// ---------------------------------------------------------------------------

internal static unsafe class Dxgi
{
    [DllImport("dxgi.dll", ExactSpelling = true)]
    public static extern int CreateDXGIFactory1(Guid riid, out IntPtr ppFactory);

    public static int EnumAdapters1(IntPtr factory, uint index, out IntPtr adapter)
    {
        IntPtr r;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)Com.Vtbl(factory)[12])(factory, index, &r);
        adapter = r;
        return hr;
    }

    public static int GetDesc1(IntPtr adapter, out DXGI_ADAPTER_DESC1 desc)
    {
        DXGI_ADAPTER_DESC1 d;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, DXGI_ADAPTER_DESC1*, int>)Com.Vtbl(adapter)[10])(adapter, &d);
        desc = d;
        return hr;
    }

    public static int GetDesc(IntPtr adapter, out DXGI_ADAPTER_DESC desc)
    {
        DXGI_ADAPTER_DESC d;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, DXGI_ADAPTER_DESC*, int>)Com.Vtbl(adapter)[8])(adapter, &d);
        desc = d;
        return hr;
    }

    public static int DeviceGetAdapter(IntPtr dxgiDevice, out IntPtr adapter)
    {
        IntPtr r;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Com.Vtbl(dxgiDevice)[7])(dxgiDevice, &r);
        adapter = r;
        return hr;
    }

    public static int ResourceGetSharedHandle(IntPtr resource, out IntPtr sharedHandle)
    {
        IntPtr r;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Com.Vtbl(resource)[8])(resource, &r);
        sharedHandle = r;
        return hr;
    }
}

internal static unsafe class D3D11
{
    public const uint SDK_VERSION = 7;
    public const uint CREATE_BGRA_SUPPORT = 0x20;
    public const uint DRIVER_TYPE_UNKNOWN = 0;

    [DllImport("d3d11.dll", ExactSpelling = true)]
    public static extern int D3D11CreateDevice(
        IntPtr pAdapter, uint DriverType, IntPtr Software, uint Flags,
        uint* pFeatureLevels, uint FeatureLevels, uint SDKVersion,
        out IntPtr ppDevice, out uint pFeatureLevel, out IntPtr ppImmediateContext);

    public static int CreateTexture2D(IntPtr device, ref D3D11_TEXTURE2D_DESC desc, IntPtr initData, out IntPtr texture)
    {
        IntPtr r;
        fixed (D3D11_TEXTURE2D_DESC* d = &desc)
            { int hr = ((delegate* unmanaged[Stdcall]<IntPtr, D3D11_TEXTURE2D_DESC*, IntPtr, IntPtr*, int>)Com.Vtbl(device)[5])(device, d, initData, &r); texture = r; return hr; }
    }

    public static int CreateRenderTargetView(IntPtr device, IntPtr resource, IntPtr desc, out IntPtr view)
    {
        IntPtr r;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, IntPtr*, int>)Com.Vtbl(device)[9])(device, resource, desc, &r);
        view = r; return hr;
    }

    public static int CreateShaderResourceView(IntPtr device, IntPtr resource, IntPtr desc, out IntPtr view)
    {
        IntPtr r;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, IntPtr*, int>)Com.Vtbl(device)[7])(device, resource, desc, &r);
        view = r; return hr;
    }

    // ID3D11DeviceContext slots (absolute)
    public static int Map(IntPtr ctx, IntPtr resource, uint subresource, uint mapType, uint flags, out D3D11_MAPPED_SUBRESOURCE mapped)
    {
        D3D11_MAPPED_SUBRESOURCE m;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, uint, uint, D3D11_MAPPED_SUBRESOURCE*, int>)Com.Vtbl(ctx)[14])(ctx, resource, subresource, mapType, flags, &m);
        mapped = m; return hr;
    }

    public static int Unmap(IntPtr ctx, IntPtr resource, uint subresource)
        => ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, int>)Com.Vtbl(ctx)[15])(ctx, resource, subresource);

    public static void OMSetRenderTargets(IntPtr ctx, uint numViews, IntPtr* rtvViews)
        => ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, IntPtr, int>)Com.Vtbl(ctx)[33])(ctx, numViews, rtvViews, IntPtr.Zero);

    public static void CopyResource(IntPtr ctx, IntPtr dst, IntPtr src)
        => ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, int>)Com.Vtbl(ctx)[47])(ctx, dst, src);

    // ID3D11DeviceContext::CopySubresourceRegion (absolute slot 46)
    public static void CopySubresourceRegion(IntPtr ctx, IntPtr dst, uint dstSubresource, uint dstX, uint dstY, uint dstZ, IntPtr src, uint srcSubresource, ref D3D11_BOX box)
    {
        fixed (D3D11_BOX* b = &box)
            ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, uint, uint, uint, IntPtr, uint, D3D11_BOX*, int>)Com.Vtbl(ctx)[46])(ctx, dst, dstSubresource, dstX, dstY, dstZ, src, srcSubresource, b);
    }

    public static void ClearRenderTargetView(IntPtr ctx, IntPtr rtv, float* color)
        => ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, float*, int>)Com.Vtbl(ctx)[50])(ctx, rtv, color);

    public static void Flush(IntPtr ctx)
        => ((delegate* unmanaged[Stdcall]<IntPtr, int>)Com.Vtbl(ctx)[111])(ctx);

    // ID3D11Device::CreateQuery (absolute slot 24)
    public static int CreateQuery(IntPtr device, ref D3D11_QUERY_DESC desc, out IntPtr query)
    {
        IntPtr r;
        fixed (D3D11_QUERY_DESC* p = &desc)
        {
            int hr = ((delegate* unmanaged[Stdcall]<IntPtr, D3D11_QUERY_DESC*, IntPtr*, int>)Com.Vtbl(device)[24])(device, p, &r);
            query = r; return hr;
        }
    }

    // ID3D11DeviceContext::End (absolute slot 28)
    public static void End(IntPtr ctx, IntPtr query)
        => ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)Com.Vtbl(ctx)[28])(ctx, query);

    // ID3D11DeviceContext::GetData (absolute slot 29)
    public static int GetData(IntPtr ctx, IntPtr query, IntPtr data, uint dataSize, uint flags)
        => ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, uint, uint, int>)Com.Vtbl(ctx)[29])(ctx, query, data, dataSize, flags);

    // ID3D11Texture2D::GetDesc (absolute slot 10)
    public static int GetDesc(IntPtr texture, out D3D11_TEXTURE2D_DESC desc)
    {
        D3D11_TEXTURE2D_DESC d;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, D3D11_TEXTURE2D_DESC*, int>)Com.Vtbl(texture)[10])(texture, &d);
        desc = d; return hr;
    }

    // ID3D11VideoDevice (absolute slots)
    public static int CreateVideoProcessorEnumerator(IntPtr vdev, ref D3D11_VIDEO_PROCESSOR_CONTENT_DESC desc, out IntPtr enumerator)
    {
        IntPtr r;
        fixed (D3D11_VIDEO_PROCESSOR_CONTENT_DESC* d = &desc)
            { int hr = ((delegate* unmanaged[Stdcall]<IntPtr, D3D11_VIDEO_PROCESSOR_CONTENT_DESC*, IntPtr*, int>)Com.Vtbl(vdev)[10])(vdev, d, &r); enumerator = r; return hr; }
    }

    public static int CreateVideoProcessor(IntPtr vdev, IntPtr enumerator, uint rateConversionIndex, out IntPtr processor)
    {
        IntPtr r;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, IntPtr*, int>)Com.Vtbl(vdev)[4])(vdev, enumerator, rateConversionIndex, &r);
        processor = r; return hr;
    }

    public static int CreateVideoProcessorInputView(IntPtr vdev, IntPtr texture, IntPtr enumerator, ref D3D11_VIDEO_PROCESSOR_INPUT_VIEW_DESC desc, out IntPtr view)
    {
        IntPtr r;
        fixed (D3D11_VIDEO_PROCESSOR_INPUT_VIEW_DESC* d = &desc)
            { int hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, D3D11_VIDEO_PROCESSOR_INPUT_VIEW_DESC*, IntPtr*, int>)Com.Vtbl(vdev)[8])(vdev, texture, enumerator, d, &r); view = r; return hr; }
    }

    public static int CreateVideoProcessorOutputView(IntPtr vdev, IntPtr texture, IntPtr enumerator, ref D3D11_VIDEO_PROCESSOR_OUTPUT_VIEW_DESC desc, out IntPtr view)
    {
        IntPtr r;
        fixed (D3D11_VIDEO_PROCESSOR_OUTPUT_VIEW_DESC* d = &desc)
            { int hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, D3D11_VIDEO_PROCESSOR_OUTPUT_VIEW_DESC*, IntPtr*, int>)Com.Vtbl(vdev)[9])(vdev, texture, enumerator, d, &r); view = r; return hr; }
    }

    // ID3D11VideoContext (absolute slots)
    public static int SetOutputTargetRect(IntPtr vctx, IntPtr vp, bool enable, ref RECT rect)
    {
        fixed (RECT* r = &rect)
            return ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int, RECT*, int>)Com.Vtbl(vctx)[13])(vctx, vp, enable ? 1 : 0, r);
    }

    public static int SetOutputColorSpace(IntPtr vctx, IntPtr vp, uint colorSpace)
        => ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint*, int>)Com.Vtbl(vctx)[15])(vctx, vp, &colorSpace);

    public static int SetOutputAlphaFillMode(IntPtr vctx, IntPtr vp, uint mode, uint streamIndex)
        => ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, uint, int>)Com.Vtbl(vctx)[16])(vctx, vp, mode, streamIndex);

    public static int SetStreamFrameFormat(IntPtr vctx, IntPtr vp, uint streamIndex, uint format)
        => ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, uint, int>)Com.Vtbl(vctx)[27])(vctx, vp, streamIndex, format);

    public static int SetStreamColorSpace(IntPtr vctx, IntPtr vp, uint streamIndex, uint colorSpace)
        => ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, uint*, int>)Com.Vtbl(vctx)[28])(vctx, vp, streamIndex, &colorSpace);

    public static int SetStreamSourceRect(IntPtr vctx, IntPtr vp, uint streamIndex, bool enable, ref RECT rect)
    {
        fixed (RECT* r = &rect)
            return ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, int, RECT*, int>)Com.Vtbl(vctx)[30])(vctx, vp, streamIndex, enable ? 1 : 0, r);
    }

    public static int SetStreamDestRect(IntPtr vctx, IntPtr vp, uint streamIndex, bool enable, ref RECT rect)
    {
        fixed (RECT* r = &rect)
            return ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, int, RECT*, int>)Com.Vtbl(vctx)[31])(vctx, vp, streamIndex, enable ? 1 : 0, r);
    }

    public static int VideoProcessorBlt(IntPtr vctx, IntPtr vp, IntPtr outputView, uint outputFrame, ref D3D11_VIDEO_PROCESSOR_STREAM stream)
    {
        fixed (D3D11_VIDEO_PROCESSOR_STREAM* s = &stream)
            return ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, uint, uint, D3D11_VIDEO_PROCESSOR_STREAM*, int>)Com.Vtbl(vctx)[53])(vctx, vp, outputView, outputFrame, 1, s);
    }
}

internal static unsafe class D3D9
{
    public const uint SDK_VERSION = 32;

    [DllImport("d3d9.dll", ExactSpelling = true)]
    public static extern int Direct3DCreate9Ex(uint sdkVersion, out IntPtr ppD3D);

    public static uint GetAdapterCount(IntPtr d3d9)
        => ((delegate* unmanaged[Stdcall]<IntPtr, uint>)Com.Vtbl(d3d9)[4])(d3d9);

    public static int GetAdapterLUID(IntPtr d3d9, uint adapter, out LUID luid)
    {
        LUID l;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, LUID*, int>)Com.Vtbl(d3d9)[21])(d3d9, adapter, &l);
        luid = l; return hr;
    }

    public static int CreateDeviceEx(IntPtr d3d9, uint adapter, uint deviceType, IntPtr hwnd, uint behaviorFlags, ref D3DPRESENT_PARAMETERS pp, out IntPtr device)
    {
        IntPtr r;
        fixed (D3DPRESENT_PARAMETERS* p = &pp)
            { int hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr, uint, D3DPRESENT_PARAMETERS*, IntPtr, IntPtr*, int>)Com.Vtbl(d3d9)[20])(d3d9, adapter, deviceType, hwnd, behaviorFlags, p, IntPtr.Zero, &r); device = r; return hr; }
    }

    public static int CreateTexture(IntPtr device, uint width, uint height, uint levels, uint usage, uint format, uint pool, out IntPtr texture, ref IntPtr sharedHandle)
    {
        IntPtr r;
        fixed (IntPtr* sh = &sharedHandle)
            { int hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, uint, uint, uint, uint, IntPtr*, IntPtr*, int>)Com.Vtbl(device)[23])(device, width, height, levels, usage, format, pool, &r, sh); texture = r; return hr; }
    }

    public static int GetSurfaceLevel(IntPtr texture, uint level, out IntPtr surface)
    {
        IntPtr r;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)Com.Vtbl(texture)[18])(texture, level, &r);
        surface = r; return hr;
    }

    public static int ColorFill(IntPtr device, IntPtr surface, IntPtr rect, uint color)
        => ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, uint, int>)Com.Vtbl(device)[35])(device, surface, rect, color);

    public static int Clear(IntPtr device, uint count, IntPtr rects, uint flags, uint color, float z, uint stencil)
        => ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, uint, uint, float, uint, int>)Com.Vtbl(device)[43])(device, count, rects, flags, color, z, stencil);

    public static int GetRenderTargetData(IntPtr device, IntPtr renderTarget, IntPtr destSurface)
        => ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, int>)Com.Vtbl(device)[32])(device, renderTarget, destSurface);

    public static int CreateOffscreenPlainSurface(IntPtr device, uint width, uint height, uint format, uint pool, out IntPtr surface, IntPtr sharedHandle)
    {
        IntPtr r;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, uint, uint, IntPtr*, IntPtr, int>)Com.Vtbl(device)[36])(device, width, height, format, pool, &r, sharedHandle);
        surface = r; return hr;
    }

    public static int LockRect(IntPtr surface, out D3DLOCKED_RECT locked, IntPtr rect, uint flags)
    {
        D3DLOCKED_RECT l;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, D3DLOCKED_RECT*, IntPtr, uint, int>)Com.Vtbl(surface)[13])(surface, &l, rect, flags);
        locked = l; return hr;
    }

    public static int UnlockRect(IntPtr surface)
        => ((delegate* unmanaged[Stdcall]<IntPtr, int>)Com.Vtbl(surface)[14])(surface);
}

internal static unsafe class Mf
{
    public const uint MF_VERSION = 0x00020070;
    public const uint FIRST_VIDEO_STREAM = 0xFFFFFFFC;
    public const uint ALL_STREAMS = 0xFFFFFFFE;

    [DllImport("mfplat.dll", ExactSpelling = true)]
    public static extern int MFStartup(uint version, uint flags);
    [DllImport("mfplat.dll", ExactSpelling = true)]
    public static extern int MFShutdown();
    [DllImport("mfplat.dll", ExactSpelling = true)]
    public static extern int MFCreateAttributes(out IntPtr attrs, uint initialSize);
    [DllImport("mfplat.dll", ExactSpelling = true)]
    public static extern int MFCreateMediaType(out IntPtr mediaType);
    [DllImport("mfplat.dll", ExactSpelling = true)]
    public static extern int MFCreateDXGIDeviceManager(out uint resetToken, out IntPtr manager);
    [DllImport("mfreadwrite.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    public static extern int MFCreateSourceReaderFromURL([MarshalAs(UnmanagedType.LPWStr)] string url, IntPtr attrs, out IntPtr reader);
    [DllImport("mfplat.dll", ExactSpelling = true)]
    public static extern int MFTEnumEx(Guid guidCategory, uint flags, void* pInputType, void* pOutputType, out IntPtr pppMFTActivate, out uint pcMFTActivate);
    public static int GetString(IntPtr attrs, Guid key, char* value, uint cch, out uint length)
    {
        uint l; Guid k = key;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, char*, uint, uint*, int>)Com.Vtbl(attrs)[12])(attrs, &k, value, cch, &l);
        length = l; return hr;
    }

    // IMFDXGIDeviceManager
    public static int ResetDevice(IntPtr mgr, IntPtr device, uint resetToken)
        => ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, int>)Com.Vtbl(mgr)[7])(mgr, device, resetToken);

    // IMFAttributes (absolute slots)
    public static int GetUINT32(IntPtr attrs, Guid key, out uint value)
    {
        uint v; Guid k = key;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, uint*, int>)Com.Vtbl(attrs)[7])(attrs, &k, &v);
        value = v; return hr;
    }

    public static int GetUINT64(IntPtr attrs, Guid key, out ulong value)
    {
        ulong v; Guid k = key;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, ulong*, int>)Com.Vtbl(attrs)[8])(attrs, &k, &v);
        value = v; return hr;
    }

    public static int GetGUID(IntPtr attrs, Guid key, out Guid value)
    {
        Guid v; Guid k = key;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, Guid*, int>)Com.Vtbl(attrs)[10])(attrs, &k, &v);
        value = v; return hr;
    }

    public static int SetUINT32(IntPtr attrs, Guid key, uint value)
    {
        Guid k = key;
        return ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, uint, int>)Com.Vtbl(attrs)[21])(attrs, &k, value);
    }

    public static int SetGUID(IntPtr attrs, Guid key, Guid value)
    {
        Guid k = key, v = value;
        return ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, Guid*, int>)Com.Vtbl(attrs)[24])(attrs, &k, &v);
    }

    public static int SetUnknown(IntPtr attrs, Guid key, IntPtr unknown)
    {
        Guid k = key;
        return ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr, int>)Com.Vtbl(attrs)[27])(attrs, &k, unknown);
    }

    // IMFSourceReader (absolute slots)
    public static int SetStreamSelection(IntPtr reader, uint streamIndex, bool selected)
        => ((delegate* unmanaged[Stdcall]<IntPtr, uint, int, int>)Com.Vtbl(reader)[4])(reader, streamIndex, selected ? 1 : 0);

    public static int GetNativeMediaType(IntPtr reader, uint streamIndex, uint mediaTypeIndex, out IntPtr mediaType)
    {
        IntPtr r;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr*, int>)Com.Vtbl(reader)[5])(reader, streamIndex, mediaTypeIndex, &r);
        mediaType = r; return hr;
    }

    public static int GetCurrentMediaType(IntPtr reader, uint streamIndex, out IntPtr mediaType)
    {
        IntPtr r;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)Com.Vtbl(reader)[6])(reader, streamIndex, &r);
        mediaType = r; return hr;
    }

    public static int SetCurrentMediaType(IntPtr reader, uint streamIndex, IntPtr mediaType)
        => ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, IntPtr, int>)Com.Vtbl(reader)[7])(reader, streamIndex, IntPtr.Zero, mediaType);

    public static int SetCurrentPosition(IntPtr reader, long hnsPosition)
    {
        PROPVARIANT pv = new() { vt = 20 /* VT_I8 */, hVal = hnsPosition };
        Guid nullGuid = Guid.Empty;
        return ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, PROPVARIANT, int>)Com.Vtbl(reader)[8])(reader, &nullGuid, pv);
    }

    public static int ReadSample(IntPtr reader, uint streamIndex, uint controlFlags, out uint actualStreamIndex, out uint streamFlags, out long timestamp, out IntPtr sample)
    {
        uint a, f; long t; IntPtr s;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, uint*, uint*, long*, IntPtr*, int>)Com.Vtbl(reader)[9])(reader, streamIndex, controlFlags, &a, &f, &t, &s);
        actualStreamIndex = a; streamFlags = f; timestamp = t; sample = s; return hr;
    }

    public static int Flush(IntPtr reader, uint streamIndex)
        => ((delegate* unmanaged[Stdcall]<IntPtr, uint, int>)Com.Vtbl(reader)[10])(reader, streamIndex);

    // IMFSample (IMFAttributes 30 own slots -> absolute base 33)
    public static int GetSampleTime(IntPtr sample, out long time)
    {
        long t;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, long*, int>)Com.Vtbl(sample)[35])(sample, &t);
        time = t; return hr;
    }

    public static int GetSampleDuration(IntPtr sample, out long duration)
    {
        long t;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, long*, int>)Com.Vtbl(sample)[37])(sample, &t);
        duration = t; return hr;
    }

    public static int GetBufferByIndex(IntPtr sample, uint index, out IntPtr buffer)
    {
        IntPtr r;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)Com.Vtbl(sample)[40])(sample, index, &r);
        buffer = r; return hr;
    }

    // IMFDXGIBuffer (absolute slots)
    public static int DxgiBufferGetResource(IntPtr dxgiBuffer, Guid iid, out IntPtr resource)
    {
        Guid g = iid; IntPtr r;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)Com.Vtbl(dxgiBuffer)[3])(dxgiBuffer, &g, &r);
        resource = r; return hr;
    }

    public static int DxgiBufferGetSubresourceIndex(IntPtr dxgiBuffer, out uint index)
    {
        uint i;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint*, int>)Com.Vtbl(dxgiBuffer)[4])(dxgiBuffer, &i);
        index = i; return hr;
    }
}
