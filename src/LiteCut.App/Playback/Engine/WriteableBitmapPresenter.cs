using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LiteCut.App.Interop;

namespace LiteCut.App.Playback.Engine;

/// <summary>
/// M6 呈现回退：D3DImage 不可用（D3D9Ex/共享句柄失败、跨适配器、前缓冲不可用、WPF 软件渲染）时的软件拷贝路径。
/// 合成仍在 D3D11 上完成：输出纹理 CopyResource → STAGING → Map(READ) 拷进托管缓冲 → UI 线程
/// WriteableBitmap.WritePixels 交给 WPF。比 D3DImage 慢（1080p 每帧 ≈ 8 MB 读回 + 一次托管拷贝），只在回退时启用。
/// 线程：EnsureSize / Dispose 在 UI 线程；Present 在会话 tick 线程（锁串行化）；双缓冲避免 UI 写时被覆盖。
/// </summary>
public sealed class WriteableBitmapPresenter : IScenePresenter
{
    private readonly GpuDevice _gpu;
    private readonly Dispatcher _dispatcher;
    private readonly object _gate = new();
    private readonly Action _writeAction;
    private WriteableBitmap _bitmap;
    private IntPtr _tex, _staging, _sig;
    private int _width, _height;
    private int _writeQueued;
    private byte[] _pending = Array.Empty<byte>();
    private byte[] _writing = Array.Empty<byte>();
    private bool _pendingValid;
    private long _presentCount;
    private bool _disposed;

    public WriteableBitmapPresenter(GpuDevice gpu)
    {
        _gpu = gpu ?? throw new ArgumentNullException(nameof(gpu));
        _dispatcher = Dispatcher.CurrentDispatcher;
        _writeAction = UiWrite;
        _bitmap = new WriteableBitmap(2, 2, 96, 96, PixelFormats.Bgra32, null);
    }

    public ImageSource Image
    {
        get { lock (_gate) return _bitmap; }
    }

    public string PresentVariant => "WriteableBitmap";
    public long PresentedFrames => Interlocked.Read(ref _presentCount);

    /// <summary>按展示尺寸准备输出纹理（偶数宽高）与 WriteableBitmap。只在 UI 线程调用。尺寸未变时什么也不做。</summary>
    public void EnsureSize(int width, int height)
    {
        if (_disposed) return;
        if (!_dispatcher.CheckAccess()) throw new InvalidOperationException("WriteableBitmapPresenter.EnsureSize 只能在 UI 线程调用");
        width = Math.Max(2, width & ~1);
        height = Math.Max(2, height & ~1);
        lock (_gate)
        {
            if (_tex != IntPtr.Zero && _width == width && _height == height) return;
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
                MiscFlags = 0, // 不需要共享：不跨 D3D9
            };
            var sd = new D3D11_TEXTURE2D_DESC
            {
                Width = (uint)width,
                Height = (uint)height,
                MipLevels = 1,
                ArraySize = 1,
                Format = 87,
                SampleDesc = new DXGI_SAMPLE_DESC { Count = 1, Quality = 0 },
                Usage = 3 /*STAGING*/,
                BindFlags = 0,
                CPUAccessFlags = 0x20000 /*READ*/,
                MiscFlags = 0,
            };
            var gd = new D3D11_TEXTURE2D_DESC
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
            IntPtr tex = IntPtr.Zero, staging = IntPtr.Zero, sig = IntPtr.Zero;
            try
            {
                PlaybackHr.Check(D3D11.CreateTexture2D(_gpu.Device, ref desc, IntPtr.Zero, out tex), "CreateTexture2D(wbm output)");
                PlaybackHr.Check(D3D11.CreateTexture2D(_gpu.Device, ref sd, IntPtr.Zero, out staging), "CreateTexture2D(wbm staging)");
                PlaybackHr.Check(D3D11.CreateTexture2D(_gpu.Device, ref gd, IntPtr.Zero, out sig), "CreateTexture2D(wbm sig staging)");
                _tex = tex; _staging = staging; _sig = sig;
                _width = width; _height = height;
                _bitmap = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgra32, null);
                _pending = new byte[width * height * 4];
                _writing = new byte[width * height * 4];
                _pendingValid = false;
            }
            catch
            {
                Com.SafeRelease(ref sig);
                Com.SafeRelease(ref staging);
                Com.SafeRelease(ref tex);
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
        int w = Math.Max(2, width & ~1), h = Math.Max(2, height & ~1);
        lock (_gate)
        {
            if (_tex != IntPtr.Zero && _width == w && _height == h) return;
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

    public bool Present(VideoFrame frame, GpuCompositor compositor)
    {
        lock (_gate)
        {
            if (_disposed || _tex == IntPtr.Zero || _width <= 0 || _staging == IntPtr.Zero || _sig == IntPtr.Zero) return false;
            if (!compositor.Blit(frame, _tex, _width, _height, _sig)) return false;
            return CopyBackAndQueueLocked();
        }
    }

    public bool Present(PlaybackScene scene, SceneCompositor compositor)
    {
        lock (_gate)
        {
            if (_disposed || _tex == IntPtr.Zero || _width <= 0 || _staging == IntPtr.Zero || _sig == IntPtr.Zero) return false;
            if (!compositor.Render(scene, _tex, _width, _height, _sig)) return false;
            return CopyBackAndQueueLocked();
        }
    }

    /// <summary>持有 _gate 时调用：GPU 渲染结果读回到 _pending，并安排一次 UI 线程写入。</summary>
    private unsafe bool CopyBackAndQueueLocked()
    {
        var ctx = _gpu.Context;
        D3D11.CopyResource(ctx, _staging, _tex);
        int hr = D3D11.Map(ctx, _staging, 0, 1 /*READ*/, 0, out var mp);
        if (hr < 0) return false;
        try
        {
            int stride = _width * 4;
            byte* src = (byte*)mp.pData;
            var dst = _pending;
            for (int y = 0; y < _height; y++)
                Marshal.Copy((IntPtr)(src + (nint)y * mp.RowPitch), dst, y * stride, stride);
            _pendingValid = true;
        }
        finally
        {
            D3D11.Unmap(ctx, _staging, 0);
        }
        Interlocked.Increment(ref _presentCount);
        if (Interlocked.Exchange(ref _writeQueued, 1) == 0)
        {
            try { _dispatcher.BeginInvoke(DispatcherPriority.Render, _writeAction); }
            catch { Interlocked.Exchange(ref _writeQueued, 0); }
        }
        return true;
    }

    /// <summary>UI 线程：把最新的已拷贝缓冲换出来，写入 WriteableBitmap。</summary>
    private void UiWrite()
    {
        Interlocked.Exchange(ref _writeQueued, 0);
        WriteableBitmap? bmp;
        byte[] buf;
        int w, h;
        lock (_gate)
        {
            if (_disposed || !_pendingValid || _width <= 0) return;
            (_pending, _writing) = (_writing, _pending);
            _pendingValid = false;
            bmp = _bitmap;
            buf = _writing;
            w = _width;
            h = _height;
            if (buf.Length < w * h * 4) return;
        }
        try { bmp.WritePixels(new Int32Rect(0, 0, w, h), buf, w * 4, 0); }
        catch { /* 窗口关闭/尺寸切换中 */ }
    }

    private void ReleaseOutputLocked()
    {
        Com.SafeRelease(ref _sig);
        Com.SafeRelease(ref _staging);
        Com.SafeRelease(ref _tex);
        _width = 0; _height = 0;
        _pendingValid = false;
        _pending = Array.Empty<byte>();
        _writing = Array.Empty<byte>();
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
            ReleaseOutputLocked();
        }
    }
}
