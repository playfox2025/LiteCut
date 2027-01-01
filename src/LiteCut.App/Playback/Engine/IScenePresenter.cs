using System.Windows.Media;

namespace LiteCut.App.Playback.Engine;

/// <summary>
/// M6：场景呈现器统一接口。主路径 <see cref="D3DImagePresenter"/>（D3D11 共享纹理 → D3D9Ex → D3DImage），
/// 回退 <see cref="WriteableBitmapPresenter"/>（D3D11 staging 读回 → WriteableBitmap，WPF 软件呈现也能显示）。
/// 线程约定：EnsureSize* / Dispose 在 UI 线程；Present* 在会话 tick 线程调用（实现内部用锁串行化）。
/// </summary>
public interface IScenePresenter : IDisposable
{
    /// <summary>交给 WPF 的当前图像（D3DImage 或 WriteableBitmap；WriteableBitmap 在尺寸变化时换新对象）。</summary>
    ImageSource Image { get; }

    /// <summary>诊断用的呈现路径名（写入 native-engine-attached 日志与摘要）。</summary>
    string PresentVariant { get; }

    /// <summary>成功上屏（呈现器接受）的帧数。</summary>
    long PresentedFrames { get; }

    /// <summary>会话 tick 线程调用：把 EnsureSize 投递到 UI 线程同步执行。返回 null 表示就绪，否则为失败原因（不抛异常）。</summary>
    void EnsureSizeOnUi(int width, int height, out string? error);

    /// <summary>M3 单层路径：把一帧合成到当前输出纹理并安排一次上屏。</summary>
    bool Present(VideoFrame frame, GpuCompositor compositor);

    /// <summary>M5 场景路径：把完整场景合成到当前输出纹理并安排一次上屏。</summary>
    bool Present(PlaybackScene scene, SceneCompositor compositor);
}
