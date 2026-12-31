using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using LiteCut.App.Interop;
using LiteCut.Core.Media;

namespace LiteCut.App.Playback.Engine;

/// <summary>
/// FFmpeg 管道兜底解码器：ffmpeg 输出 raw BGRA 帧到 stdout，本类把整帧拷进 D3D11 动态纹理（纹理池复用）。
/// 仅在 MF 硬解/软解不可用（或打开失败）时使用。PTS 取自滤镜 showinfo 打印的 pts_time（VFR 也准）；
/// 某帧没等到 pts 行时退回固定帧率估算。
/// </summary>
public sealed unsafe class FfmpegPipeVideoDecoder : IVideoDecoder
{
    private static readonly Regex PtsTimeRx = new(@"pts_time:\s*(-?[0-9]+(?:\.[0-9]+)?)", RegexOptions.Compiled);
    private readonly GpuDevice _gpu;
    private readonly string _path;
    private readonly string _ffmpegPath;
    private readonly int _width;
    private readonly int _height;
    private readonly int _fpsNum;
    private readonly int _fpsDen;
    private readonly long _frameDurUs;
    private readonly int _frameBytes;
    private readonly byte[] _buffer;
    private readonly object _poolLock = new();
    private readonly Stack<IntPtr> _free = new();
    private readonly StringBuilder _stderr = new();
    private Process? _proc;
    private Stream? _stdout;
    private Thread? _stderrThread;
    private ConcurrentQueue<long> _ptsQueue = new();
    private long _startUs;
    private long _nextPtsUs;
    private bool _disposed;
    private long _ptsFromShowinfo;
    private long _framesWithoutPts;

    public string Backend => "ffmpeg-pipe";
    public bool IsHardware => false;
    public int CodedWidth => _width;
    public int CodedHeight => _height;
    public int FpsNum => _fpsNum;
    public int FpsDen => _fpsDen;
    public long StartUs => _startUs;

    public FfmpegPipeVideoDecoder(GpuDevice gpu, string path, string ffmpegPath)
    {
        _gpu = gpu ?? throw new ArgumentNullException(nameof(gpu));
        _path = path ?? throw new ArgumentNullException(nameof(path));
        _ffmpegPath = ffmpegPath ?? throw new ArgumentNullException(nameof(ffmpegPath));
        if (!File.Exists(_ffmpegPath)) throw new InvalidOperationException("找不到 ffmpeg: " + ffmpegPath);
        var info = new MediaProbe(ffmpegPath).Probe(path);
        if (!info.Ok || !info.HasVideo || info.Width <= 0 || info.Height <= 0)
            throw new InvalidOperationException("FFmpeg fallback 无法读取视频规格: " + path);
        _width = Math.Max(2, info.Width & ~1);
        _height = Math.Max(2, info.Height & ~1);
        double fps = info.Fps > 0.5 && info.Fps < 240 ? info.Fps : 30.0;
        long fn = (long)Math.Round(fps * 1000.0);
        long fd = 1000;
        long a = fn, b = fd;
        while (b != 0) { long t = a % b; a = b; b = t; }
        _fpsNum = (int)(fn / a);
        _fpsDen = (int)(fd / a);
        _frameDurUs = (long)Math.Round(1_000_000.0 / fps);
        _frameBytes = _width * _height * 4;
        _buffer = new byte[_frameBytes];
        Start(0);
    }

    private void Start(long sourceUs)
    {
        StopProcess();
        _startUs = sourceUs;
        _nextPtsUs = sourceUs;
        var ptsQ = new ConcurrentQueue<long>();
        _ptsQueue = ptsQ;
        Interlocked.Exchange(ref _ptsFromShowinfo, 0);
        Interlocked.Exchange(ref _framesWithoutPts, 0);
        string ss = (sourceUs / 1_000_000.0).ToString("0.######", CultureInfo.InvariantCulture);
        // -loglevel info：showinfo 的 pts_time 走 info 级别（error 级别会被吞掉）。
        string args =
            $"-hide_banner -nostdin -loglevel info -ss {ss} -i \"{_path}\" -an " +
            $"-vf \"scale={_width}:{_height}:flags=fast_bilinear,showinfo\" -pix_fmt bgra -f rawvideo pipe:1";
        var psi = new ProcessStartInfo
        {
            FileName = _ffmpegPath,
            Arguments = args,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        var p = new Process { StartInfo = psi };
        p.Start();
        _proc = p;
        _stdout = p.StandardOutput.BaseStream;
        _stderrThread = new Thread(() =>
        {
            try
            {
                string? line;
                while ((line = p.StandardError.ReadLine()) is not null)
                {
                    var m = PtsTimeRx.Match(line);
                    if (m.Success && double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double sec))
                    {
                        ptsQ.Enqueue(sourceUs + (long)Math.Round(sec * 1_000_000.0));
                    }
                    else
                    {
                        lock (_stderr) { if (_stderr.Length < 8000) _stderr.AppendLine(line); }
                    }
                }
            }
            catch { }
        }) { IsBackground = true, Name = "LiteCut.FfmpegPipe.Stderr" };
        _stderrThread.Start();
    }

    private void StopProcess()
    {
        var p = _proc;
        _proc = null;
        _stdout = null;
        if (p is null) return;
        try { if (!p.HasExited) p.Kill(); } catch { }
        try { p.WaitForExit(1500); } catch { }
        try { p.Dispose(); } catch { }
    }

    private IntPtr AcquireTexture()
    {
        lock (_poolLock)
        {
            if (_free.Count > 0) return _free.Pop();
        }
        var desc = new D3D11_TEXTURE2D_DESC
        {
            Width = (uint)_width,
            Height = (uint)_height,
            MipLevels = 1,
            ArraySize = 1,
            Format = 87, // DXGI_FORMAT_B8G8R8A8_UNORM
            SampleDesc = new DXGI_SAMPLE_DESC { Count = 1, Quality = 0 },
            Usage = 2,          // D3D11_USAGE_DYNAMIC
            BindFlags = 0x8,    // D3D11_BIND_SHADER_RESOURCE
            CPUAccessFlags = 0x10000, // D3D11_CPU_ACCESS_WRITE
            MiscFlags = 0,
        };
        int hr = D3D11.CreateTexture2D(_gpu.Device, ref desc, IntPtr.Zero, out var tex);
        if (hr < 0) throw new InvalidOperationException($"FFmpeg fallback 创建纹理失败: 0x{hr:X8}");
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

    public VideoFrame? ReadFrame()
    {
        if (_disposed) return null;
        var stdout = _stdout;
        if (stdout is null) return null;
        int got = 0;
        while (got < _frameBytes)
        {
            int n;
            try { n = stdout.Read(_buffer, got, _frameBytes - got); }
            catch { break; }
            if (n <= 0) break;
            got += n;
        }
        if (got < _frameBytes) return null;

        // 取这一帧的 showinfo PTS（滤镜在帧写到 stdout 之前打印该行，通常已在队列里，最多等 200 ms）。
        long ptsUs = _nextPtsUs;
        var q = _ptsQueue;
        bool havePts = false;
        for (int i = 0; i < 200; i++)
        {
            if (q.TryDequeue(out long p)) { ptsUs = p; havePts = true; break; }
            Thread.Sleep(1);
        }
        if (havePts) Interlocked.Increment(ref _ptsFromShowinfo);
        else { Interlocked.Increment(ref _framesWithoutPts); ptsUs = _nextPtsUs; }
        _nextPtsUs = ptsUs + _frameDurUs;

        IntPtr tex = AcquireTexture();
        D3D11_MAPPED_SUBRESOURCE mapped;
        int hr = D3D11.Map(_gpu.Context, tex, 0, 4 /* WRITE_DISCARD */, 0, out mapped);
        if (hr < 0) { ReturnTexture(tex); return null; }
        try
        {
            fixed (byte* src0 = _buffer)
            {
                byte* src = src0;
                byte* dst = (byte*)mapped.pData;
                int rowBytes = _width * 4;
                for (int y = 0; y < _height; y++)
                    Buffer.MemoryCopy(src + (long)y * rowBytes, dst + (long)y * mapped.RowPitch, mapped.RowPitch, rowBytes);
            }
        }
        finally
        {
            D3D11.Unmap(_gpu.Context, tex, 0);
        }
        var frame = new VideoFrame(tex)
        {
            PtsUs = ptsUs,
            CodedWidth = _width,
            CodedHeight = _height,
            IsBgra = true,
            ArraySize = 1,
        };
        frame.ReturnToPool = ReturnTexture;
        return frame;
    }

    public void Seek(long sourceUs)
    {
        if (_disposed) return;
        if (sourceUs < 0) sourceUs = 0;
        Start(sourceUs);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopProcess();
        lock (_poolLock)
        {
            while (_free.Count > 0) Com.Release(_free.Pop());
        }
    }
}
