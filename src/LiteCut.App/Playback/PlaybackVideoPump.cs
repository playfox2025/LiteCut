using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace LiteCut.Playback;

/// <summary>
/// 播放期的视频帧泵：为当前剪辑启动一个 ffmpeg 进程，用 -re 按实时速度输出
/// 固定尺寸 BGRA 原始帧，读线程把帧推给 UI。相比「每个播放 tick 起一次 ffmpeg
/// 抽单帧」，省掉了进程启动与关键帧回溯，播放才可能接近 30fps。
/// </summary>
public sealed class PlaybackVideoPump : IDisposable
{
    private Process? _process;
    private Thread? _reader;
    private CancellationTokenSource? _cts;

    public bool IsRunning => _reader is not null && _process is { HasExited: false };
    public string? LastError { get; private set; }

    public event Action<BitmapSource>? FrameReady;
    public event Action<string>? Failed;

    public void Start(string ffmpegPath, string inputPath, long sourceUs, int width, int height, int fps)
    {
        Stop();
        try
        {
            var w = Math.Max(2, width & ~1);
            var h = Math.Max(2, height & ~1);
            var args = LiteCut.Core.Media.VideoPumpPolicy.BuildArgs(inputPath, sourceUs, w, h, fps);

            var clock = Stopwatch.StartNew();
            var psi = new ProcessStartInfo(ffmpegPath, args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = true
            };
            _process = Process.Start(psi) ?? throw new InvalidOperationException("ffmpeg 启动失败");
            _process.ErrorDataReceived += (_, e) =>
            {
                if (!string.IsNullOrWhiteSpace(e.Data)) LastError = e.Data;
            };
            _process.BeginErrorReadLine();

            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            var stream = _process.StandardOutput.BaseStream;
            var frameBytes = w * h * 4;
            var stride = w * 4;
            _reader = new Thread(() => ReadLoop(stream, token, w, h, stride, frameBytes, fps, clock))
            {
                IsBackground = true,
                Name = "LiteCut.PlaybackPump"
            };
            _reader.Start();
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            Failed?.Invoke(ex.Message);
            Stop();
        }
    }

    private void ReadLoop(Stream stream, CancellationToken token, int width, int height, int stride, int frameBytes, int fps, Stopwatch clock)
    {
        var buffer = new byte[frameBytes];
        long frameIndex = 0;
        try
        {
            while (!token.IsCancellationRequested)
            {
                var read = 0;
                while (read < frameBytes)
                {
                    var n = stream.Read(buffer, read, frameBytes - read);
                    if (n <= 0) return;
                    read += n;
                }

                // ffmpeg 不加 -re（见 VideoPumpPolicy）：由这里按帧号节拍推帧，
                // 落后超过 1.5 帧就丢帧追回实时，避免 Dispatcher 排队。
                var decision = LiteCut.Core.Media.VideoPumpPolicy.Decide(frameIndex, clock.Elapsed.TotalMilliseconds, fps);
                frameIndex++;
                if (decision.Drop) continue;
                if (decision.WaitMs > 0 && token.WaitHandle.WaitOne(decision.WaitMs)) return;

                var frame = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, buffer, stride);
                frame.Freeze();
                FrameReady?.Invoke(frame);
            }
        }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested) LastError = ex.Message;
        }
    }

    public void Stop()
    {
        try { _cts?.Cancel(); } catch { }
        try
        {
            if (_process is { HasExited: false })
            {
                _process.Kill(entireProcessTree: true);
            }
        }
        catch { }
        try { _process?.Dispose(); } catch { }
        _process = null;
        _reader = null;
        _cts?.Dispose();
        _cts = null;
    }

    public void Dispose() => Stop();
}
