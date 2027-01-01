using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using LiteCut.App.Interop;

namespace LiteCut.App.Playback.Engine;

/// <summary>
/// M3 展示器：把 D3D11 合成结果送到 WPF。D3D11 共享 BGRA8 纹理 → D3D9Ex 共享纹理 → D3DImage。
/// 线程：EnsureSize / Dispose 必须在创建它的 UI 线程调用；Present 在会话 tick 线程调用（只碰 D3D11 与共享纹理，
/// 完成后向 UI 线程投递一次 AddDirtyRect）。D3D9Ex 设备按 LUID 与 GpuDevice 对齐并启用 Multithreaded。
/// </summary>
public sealed class D3DImagePresenter : IScenePresenter
{
    private readonly GpuDevice _gpu;
    private readonly Dispatcher _dispatcher;
    private readonly D3DImage _image = new();
    private readonly object _gate = new();
    private readonly Action _dirtyAction;
    private IntPtr _d3d9, _device9, _tex11, _tex9, _surf9, _staging;
    private int _width, _height;
    private int _version;
    private int _dirtyQueued;
    private long _presentCount;
    private bool _disposed;

    public D3DImagePresenter(GpuDevice gpu, IntPtr hwnd)
    {
        _gpu = gpu ?? throw new ArgumentNullException(nameof(gpu));
        _dispatcher = Dispatcher.CurrentDispatcher;
        _dirtyAction = PresentDirty;
        InitD3D9(hwnd);
        _image.IsFrontBufferAvailableChanged += OnFrontBufferAvailabilityChanged;
    }

    public ImageSource Image => _image;
    public int Version => Volatile.Read(ref _version);
    public int PixelWidth { get { lock (_gate) return _width; } }
    public int PixelHeight { get { lock (_gate) return _height; } }
    public IntPtr OutputTexture { get { lock (_gate) return _tex11; } }
    /// <summary>实际成功创建设备的呈现参数组合（诊断用）。</summary>
    public string PresentVariant { get; private set; } = "";
    public long PresentedFrames => Interlocked.Read(ref _presentCount);

    /// <summary>M6：前缓冲可用性变化（true=恢复，false=不可用：锁屏/RDP 切换等）。在 UI 线程触发。</summary>
    public event Action<bool>? FrontBufferAvailableChanged;

    private void OnFrontBufferAvailabilityChanged(object? sender, DependencyPropertyChangedEventArgs e)
    {
        bool available = _image.IsFrontBufferAvailable;
        if (available)
        {
            // 前缓冲恢复后按 WPF 约定重新 SetBackBuffer 并标脏一次，让 D3DImage 重新接收画面。
            lock (_gate)
            {
                if (!_disposed && _surf9 != IntPtr.Zero && _width > 0 && _height > 0)
                {
                    try
                    {
                        _image.Lock();
                        _image.SetBackBuffer(D3DResourceType.IDirect3DSurface9, _surf9, true);
                        _image.AddDirtyRect(new Int32Rect(0, 0, _width, _height));
                        _image.Unlock();
                    }
                    catch { /* 下一次 Present 会再标脏 */ }
                }
            }
        }
        FrontBufferAvailableChanged?.Invoke(available);
    }

    private void InitD3D9(IntPtr hwnd)
    {
        PlaybackHr.Check(D3D9.Direct3DCreate9Ex(D3D9.SDK_VERSION, out _d3d9), "Direct3DCreate9Ex");
        uint count = D3D9.GetAdapterCount(_d3d9);
        uint adapter = 0;
        bool matched = false;
        for (uint i = 0; i < count; i++)
        {
            if (D3D9.GetAdapterLUID(_d3d9, i, out var l) < 0) continue;
            if (l.LowPart == _gpu.AdapterLuid.LowPart && l.HighPart == _gpu.AdapterLuid.HighPart)
            {
                adapter = i;
                matched = true;
                break;
            }
        }
        if (!matched) throw new InvalidOperationException("D3D9Ex 找不到与 D3D11 相同的适配器（LUID 不匹配）");

        var variants = new (uint format, uint interval, string name)[]
        {
            (21, 0x80000000, "A8R8G8B8+immediate"),
            (21, 0, "A8R8G8B8+default"),
            (0, 0, "unknown+default"),
        };
        int hr = -1;
        foreach (var v in variants)
        {
            var pp = new D3DPRESENT_PARAMETERS
            {
                BackBufferWidth = 1,
                BackBufferHeight = 1,
                BackBufferFormat = v.format,
                BackBufferCount = 1,
                MultiSampleType = 0,
                MultiSampleQuality = 0,
                SwapEffect = 1,
                hDeviceWindow = hwnd,
                Windowed = 1,
                EnableAutoDepthStencil = 0,
                AutoDepthStencilFormat = 0,
                Flags = 0,
                FullScreen_RefreshRateInHz = 0,
                PresentationInterval = v.interval,
            };
            hr = D3D9.CreateDeviceEx(_d3d9, adapter, 1 /*HAL*/, hwnd, 0x46 /*HW VP|MT|FPU*/, ref pp, out _device9);
            if (hr >= 0)
            {
                PresentVariant = v.name;
                break;
            }
        }
        PlaybackHr.Check(hr, "IDirect3D9Ex::CreateDeviceEx");
    }

    /// <summary>按展示尺寸准备输出纹理（偶数宽高）。只在 UI 线程调用。尺寸未变时什么也不做。</summary>
    public void EnsureSize(int width, int height)
    {
        if (_disposed) return;
        if (!_dispatcher.CheckAccess()) throw new InvalidOperationException("D3DImagePresenter.EnsureSize 只能在 UI 线程调用");
        width = Math.Max(2, width & ~1);
        height = Math.Max(2, height & ~1);
        lock (_gate)
        {
            if (_tex11 != IntPtr.Zero && _width == width && _height == height) return;
            ReleaseOutputLocked();

            var desc = new D3D11_TEXTURE2D_DESC
            {
                Width = (uint)width,
                Height = (uint)height,
                MipLevels = 1,
                ArraySize = 1,
                Format = 87, // DXGI_FORMAT_B8G8R8A8_UNORM
                SampleDesc = new DXGI_SAMPLE_DESC { Count = 1, Quality = 0 },
                Usage = 0,
                BindFlags = 0x20 /*RENDER_TARGET*/ | 0x8 /*SHADER_RESOURCE*/,
                CPUAccessFlags = 0,
                MiscFlags = 0x2 /*SHARED*/,
            };
            IntPtr tex11 = IntPtr.Zero, res = IntPtr.Zero, tex9 = IntPtr.Zero, surf9 = IntPtr.Zero, staging = IntPtr.Zero;
            try
            {
                PlaybackHr.Check(D3D11.CreateTexture2D(_gpu.Device, ref desc, IntPtr.Zero, out tex11), "CreateTexture2D(shared output)");
                PlaybackHr.Check(Com.QueryInterface(tex11, Guids.IDXGIResource, out res), "QI IDXGIResource(output)");
                PlaybackHr.Check(Dxgi.ResourceGetSharedHandle(res, out IntPtr sharedHandle), "IDXGIResource::GetSharedHandle");
                Com.SafeRelease(ref res);
                D3D11.Flush(_gpu.Context);
                IntPtr sh = sharedHandle;
                PlaybackHr.Check(D3D9.CreateTexture(_device9, (uint)width, (uint)height, 1, 1 /*RENDERTARGET*/, 21 /*A8R8G8B8*/, 0 /*DEFAULT*/, out tex9, ref sh), "D3D9Ex CreateTexture(shared)");
                PlaybackHr.Check(D3D9.GetSurfaceLevel(tex9, 0, out surf9), "IDirect3DTexture9::GetSurfaceLevel");

                var sd = new D3D11_TEXTURE2D_DESC
                {
                    Width = (uint)Math.Min(GpuCompositor.PatchW, width),
                    Height = (uint)Math.Min(GpuCompositor.PatchH, height),
                    MipLevels = 1,
                    ArraySize = 1,
                    Format = 87,
                    SampleDesc = new DXGI_SAMPLE_DESC { Count = 1, Quality = 0 },
                    Usage = 3 /*STAGING*/,
                    BindFlags = 0,
                    CPUAccessFlags = 0x20000 /*READ*/,
                    MiscFlags = 0,
                };
                PlaybackHr.Check(D3D11.CreateTexture2D(_gpu.Device, ref sd, IntPtr.Zero, out staging), "CreateTexture2D(staging sync)");

                _tex11 = tex11; _tex9 = tex9; _surf9 = surf9; _staging = staging;
                _width = width; _height = height;
                Interlocked.Increment(ref _version);

                _image.Lock();
                _image.SetBackBuffer(D3DResourceType.IDirect3DSurface9, _surf9, true);
                _image.AddDirtyRect(new Int32Rect(0, 0, width, height));
                _image.Unlock();
            }
            catch
            {
                Com.SafeRelease(ref staging);
                Com.SafeRelease(ref surf9);
                Com.SafeRelease(ref tex9);
                Com.SafeRelease(ref tex11);
                Com.SafeRelease(ref res);
                _width = 0; _height = 0;
                throw;
            }
        }
    }

    /// <summary>供会话 tick 线程调用：把 EnsureSize 投递到 UI 线程同步执行。返回 null 表示就绪，否则为失败原因（不抛异常）。</summary>
    public void EnsureSizeOnUi(int width, int height, out string? error)
    {
        error = null;
        if (_disposed) { error = "presenter disposed"; return; }
        // 快路径：尺寸没变就不要每帧同步投递到 UI 线程（60fps 下每帧一次 Invoke 会拖慢 tick 线程）。
        int w = Math.Max(2, width & ~1), h = Math.Max(2, height & ~1);
        lock (_gate)
        {
            if (_tex11 != IntPtr.Zero && _width == w && _height == h) return;
        }
        if (_dispatcher.CheckAccess())
        {
            try { EnsureSize(width, height); }
            catch (Exception ex) { error = ex.Message; }
            return;
        }
        string? lambdaError = null;
        try
        {
            _dispatcher.Invoke(() =>
            {
                try { EnsureSize(width, height); }
                catch (Exception ex) { lambdaError = ex.Message; }
            }, DispatcherPriority.Send, CancellationToken.None, TimeSpan.FromSeconds(3));
        }
        catch (Exception ex)
        {
            error = "ui-marshal: " + ex.Message;
            return;
        }
        error = lambdaError;
    }

    /// <summary>把一帧合成为当前输出纹理并安排一次 D3DImage 更新。可在任意线程调用（通常为会话 tick 线程）。</summary>
    public bool Present(VideoFrame frame, GpuCompositor compositor)
    {
        lock (_gate)
        {
            if (_disposed || _tex11 == IntPtr.Zero || _width <= 0 || _staging == IntPtr.Zero) return false;
            if (!compositor.Blit(frame, _tex11, _width, _height, _staging)) return false;
            Interlocked.Increment(ref _presentCount);
            QueueDirtyLocked();
            return true;
        }
    }

    /// <summary>M5：把一个完整场景（多图层合成）渲染到当前输出纹理并安排一次 D3DImage 更新。tick 线程调用。</summary>
    public bool Present(PlaybackScene scene, SceneCompositor compositor)
    {
        lock (_gate)
        {
            if (_disposed || _tex11 == IntPtr.Zero || _width <= 0 || _staging == IntPtr.Zero) return false;
            if (!compositor.Render(scene, _tex11, _width, _height, _staging)) return false;
            Interlocked.Increment(ref _presentCount);
            QueueDirtyLocked();
            return true;
        }
    }

    private void QueueDirtyLocked()
    {
        if (Interlocked.Exchange(ref _dirtyQueued, 1) != 0) return;
        try
        {
            _dispatcher.BeginInvoke(DispatcherPriority.Render, _dirtyAction);
        }
        catch
        {
            Interlocked.Exchange(ref _dirtyQueued, 0);
        }
    }

    private void PresentDirty()
    {
        Interlocked.Exchange(ref _dirtyQueued, 0);
        lock (_gate)
        {
            if (_disposed || _surf9 == IntPtr.Zero || _width <= 0) return;
            try
            {
                _image.Lock();
                _image.AddDirtyRect(new Int32Rect(0, 0, _width, _height));
                _image.Unlock();
            }
            catch
            {
                // 设备丢失/窗口关闭中：下一次 tick 由控制器降级或停止
            }
        }
    }

    private void ReleaseOutputLocked()
    {
        if (_surf9 != IntPtr.Zero)
        {
            try
            {
                _image.Lock();
                _image.SetBackBuffer(D3DResourceType.IDirect3DSurface9, IntPtr.Zero);
                _image.Unlock();
            }
            catch { /* ignore */ }
        }
        Com.SafeRelease(ref _staging);
        Com.SafeRelease(ref _surf9);
        Com.SafeRelease(ref _tex9);
        Com.SafeRelease(ref _tex11);
        _width = 0; _height = 0;
        Interlocked.Increment(ref _version);
    }

    public void Dispose()
    {
        if (_dispatcher.CheckAccess())
        {
            DisposeCore();
            return;
        }
        try { _dispatcher.Invoke(DisposeCore); } catch { /* dispatcher 已关闭 */ }
    }

    private void DisposeCore()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _image.IsFrontBufferAvailableChanged -= OnFrontBufferAvailabilityChanged;
            ReleaseOutputLocked();
            Com.SafeRelease(ref _device9);
            Com.SafeRelease(ref _d3d9);
        }
    }
}
