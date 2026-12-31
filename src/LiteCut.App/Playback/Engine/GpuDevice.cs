using System.Runtime.InteropServices;
using LiteCut.App.Interop;

namespace LiteCut.App.Playback.Engine;

internal static class PlaybackHr
{
    public static void Check(int hr, string what)
    {
        if (hr < 0) throw new InvalidOperationException($"{what} failed: 0x{(uint)hr:X8}");
    }
}

/// <summary>
/// 原生播放引擎共享的 D3D11 设备（M2 起由 MfVideoDecoder 使用，M3 起合成器与展示器也共用）。
/// 选择带显存最大的 NVIDIA 适配器，退化到显存最大的适配器。
/// 注意：必须启用 ID3D10Multithread::SetMultithreadProtected(TRUE)（vtable 槽 5），否则 MF 工作线程与
/// 引擎线程并发访问 D3D11 会挂死 / Map 报 E_OUTOFMEMORY（M0 踩坑记录）。
/// 设备丢失重建留到 M6。
/// </summary>
public sealed unsafe class GpuDevice : IDisposable
{
    private IntPtr _device, _context, _videoDevice, _videoContext, _mfManager;
    private bool _mfStarted, _disposed;

    public IntPtr Device => _device;
    public IntPtr Context => _context;
    public IntPtr VideoDevice => _videoDevice;
    public IntPtr VideoContext => _videoContext;
    public IntPtr MfManager => _mfManager;
    public string AdapterName { get; private set; } = "";
    public uint VendorId { get; private set; }
    internal LUID AdapterLuid { get; private set; }
    public bool HasHardwareDecoder { get; private set; }

    private GpuDevice() { }

    public static GpuDevice Create()
    {
        var g = new GpuDevice();
        try { g.Init(); return g; }
        catch { g.Dispose(); throw; }
    }

    private void Init()
    {
        PlaybackHr.Check(Dxgi.CreateDXGIFactory1(Guids.IDXGIFactory1, out IntPtr factory), "CreateDXGIFactory1");
        IntPtr chosen = IntPtr.Zero;
        DXGI_ADAPTER_DESC1 desc = default;
        ulong bestMem = 0;
        bool bestNv = false;
        try
        {
            for (uint i = 0; ; i++)
            {
                if (Dxgi.EnumAdapters1(factory, i, out IntPtr ad) != 0) break;
                PlaybackHr.Check(Dxgi.GetDesc1(ad, out var d), "IDXGIAdapter1::GetDesc1");
                bool nv = d.VendorId == 0x10DE;
                ulong mem = (ulong)d.DedicatedVideoMemory;
                if (chosen == IntPtr.Zero || (nv && !bestNv) || (nv == bestNv && mem > bestMem))
                {
                    if (chosen != IntPtr.Zero) Com.Release(chosen);
                    chosen = ad;
                    desc = d;
                    bestMem = mem;
                    bestNv = nv;
                }
                else Com.Release(ad);
            }
            if (chosen == IntPtr.Zero) throw new InvalidOperationException("没有可用的 DXGI 适配器");
            AdapterName = new string(desc.Description).TrimEnd('\0');
            VendorId = desc.VendorId;
            AdapterLuid = desc.AdapterLuid;

            uint* levels = stackalloc uint[2] { 0xb100u, 0xb000u };
            PlaybackHr.Check(D3D11.D3D11CreateDevice(chosen, D3D11.DRIVER_TYPE_UNKNOWN, IntPtr.Zero,
                0x20u /* BGRA_SUPPORT */ | 0x800u /* VIDEO_SUPPORT */, levels, 2, D3D11.SDK_VERSION,
                out _device, out _, out _context), "D3D11CreateDevice");
        }
        finally
        {
            if (chosen != IntPtr.Zero) Com.Release(chosen);
            Com.Release(factory);
        }

        Guid iidMt = Guid.Parse("9b7e4e00-342c-4106-a19f-4f2704f689f0");
        PlaybackHr.Check(Com.QueryInterface(_device, iidMt, out IntPtr mt), "QI ID3D10Multithread");
        try
        {
            int hrm = ((delegate* unmanaged[Stdcall]<IntPtr, int, int>)Com.Vtbl(mt)[5])(mt, 1);
            PlaybackHr.Check(hrm, "ID3D10Multithread::SetMultithreadProtected");
        }
        finally { Com.Release(mt); }

        PlaybackHr.Check(Com.QueryInterface(_device, Guids.ID3D11VideoDevice, out _videoDevice), "QI ID3D11VideoDevice");
        PlaybackHr.Check(Com.QueryInterface(_context, Guids.ID3D11VideoContext, out _videoContext), "QI ID3D11VideoContext");
        PlaybackHr.Check(Mf.MFStartup(Mf.MF_VERSION, 0), "MFStartup");
        _mfStarted = true;
        PlaybackHr.Check(Mf.MFCreateDXGIDeviceManager(out uint token, out _mfManager), "MFCreateDXGIDeviceManager");
        PlaybackHr.Check(Mf.ResetDevice(_mfManager, _device, token), "IMFDXGIDeviceManager::ResetDevice");
        // ID3D11VideoDevice::GetVideoDecoderProfileCount is vtable slot 11 and returns UINT (not HRESULT).
        uint count = ((delegate* unmanaged[Stdcall]<IntPtr, uint>)Com.Vtbl(_videoDevice)[11])(_videoDevice);
        HasHardwareDecoder = count > 0;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Com.SafeRelease(ref _videoContext);
        Com.SafeRelease(ref _videoDevice);
        Com.SafeRelease(ref _mfManager);
        Com.SafeRelease(ref _context);
        Com.SafeRelease(ref _device);
        if (_mfStarted)
        {
            try { Mf.MFShutdown(); } catch { /* ignore */ }
            _mfStarted = false;
        }
    }
}
