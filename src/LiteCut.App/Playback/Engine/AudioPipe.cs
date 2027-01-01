using System.Diagnostics;
using System.Text;
using LiteCut.Core.Media;

namespace LiteCut.App.Playback.Engine;

/// <summary>
/// M4 原生引擎的 PCM 源：ffmpeg 解码序列混音（s16le / 48000 Hz / 立体声）写进环形缓冲，供 WASAPI 泵非阻塞读。
///  · ffmpeg 模式：序列 [fromUs, fromUs+window) 的混音（含末尾静音补齐，行长 = 窗口长度）；
///  · silence 模式：窗口内有音频轨但全部静音/分离/音量 0 时产生等长零数据——设备照常输出静音流，音频时钟照走。
/// 完全没有音频轨时不创建 AudioPipe（会话走 QPC 时钟）。
/// </summary>
public sealed class AudioPipe : IDisposable
{
    public const int SampleRate = 48000;
    public const int Channels = 2;
    public const int BytesPerFrame = Channels * 2; // s16
    public const int BytesPerSecond = SampleRate * BytesPerFrame;

    private readonly byte[] _ring;
    private readonly object _gate = new();
    private int _readPos, _writePos, _count;
    private readonly Process? _process;
    private readonly Thread? _reader;
    private readonly bool _silence;
    private readonly StringBuilder _stderr = new();
    private volatile bool _eof;
    private volatile bool _disposed;
    private long _writtenBytes;
    private long _peak;

    public bool IsSilence => _silence;
    public bool IsFinished => _eof && _count == 0;
    public long WrittenBytes => Interlocked.Read(ref _writtenBytes);
    /// <summary>本次投喂 PCM 的峰值（0..1），用于日志自证不是静音流。</summary>
    public double Peak => Interlocked.Read(ref _peak) / 32768.0;
    public string LastError { get { lock (_stderr) return _stderr.ToString(); } }

    private AudioPipe(int ringBytes, Process? process, bool silence)
    {
        _ring = new byte[ringBytes];
        _process = process;
        _silence = silence;
        if (silence)
        {
            _eof = true;
        }
        else
        {
            _reader = new Thread(ReadLoop) { IsBackground = true, Name = "LiteCut.AudioPipe" };
        }
    }

    /// <summary>读线程必须在进程启动后才能取 StandardOutput（否则会抛异常直接退出）。</summary>
    private void StartReader() => _reader?.Start();

    /// <summary>静音源：读总是立即返回全零的等长数据（当作「真实数据」推进时钟）。</summary>
    public static AudioPipe CreateSilence() => new(SampleRate * BytesPerFrame * 2, null, silence: true);

    /// <summary>启动 ffmpeg 混音管线。失败返回 null 并带 error。</summary>
    public static AudioPipe? Start(string ffmpegPath, AudioMixPlan plan, out string? error)
    {
        error = null;
        if (!System.IO.File.Exists(ffmpegPath))
        {
            error = "ffmpeg-missing";
            return null;
        }
        var args = new StringBuilder("-hide_banner -nostdin -loglevel error ");
        foreach (var part in plan.InputArguments)
        {
            args.Append(part);
            args.Append(' ');
        }
        args.Append("-filter_complex \"");
        args.Append(plan.FilterComplex.Replace("\"", "\\\""));
        args.Append("\" -map [mix] -f s16le -ar ");
        args.Append(SampleRate);
        args.Append(" -ac ");
        args.Append(Channels);
        args.Append(" pipe:1");
        try { LiteCut.App.App.Log.Info("native-audio-cmd", ("args", args.ToString())); } catch { /* bench 进程里没有 App */ }

        Process? process = null;
        try
        {
            process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = ffmpegPath,
                    Arguments = args.ToString(),
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                }
            };
            var pipe = new AudioPipe(SampleRate * BytesPerFrame * 4, process, silence: false);
            process.ErrorDataReceived += (_, e) =>
            {
                if (e.Data is null) return;
                lock (pipe._stderr)
                {
                    if (pipe._stderr.Length < 4000) pipe._stderr.AppendLine(e.Data);
                }
            };
            process.Start();
            process.BeginErrorReadLine();
            pipe.StartReader();
            return pipe;
        }
        catch (Exception ex)
        {
            error = "audio-pipe: " + ex.Message;
            try { process?.Kill(entireProcessTree: true); } catch { }
            process?.Dispose();
            return null;
        }
    }

    private void ReadLoop()
    {
        var buf = new byte[32768];
        try
        {
            var stream = _process!.StandardOutput.BaseStream;
            while (!_disposed)
            {
                int n = stream.Read(buf, 0, buf.Length);
                if (n <= 0) break;
                int off = 0;
                while (off < n && !_disposed)
                {
                    lock (_gate)
                    {
                        while (_count >= _ring.Length && !_disposed) Monitor.Wait(_gate, 50);
                        if (_disposed) return;
                        int space = _ring.Length - _count;
                        int take = Math.Min(space, n - off);
                        int first = Math.Min(take, _ring.Length - _writePos);
                        Buffer.BlockCopy(buf, off, _ring, _writePos, first);
                        if (take > first) Buffer.BlockCopy(buf, off + first, _ring, 0, take - first);
                        _writePos = (_writePos + take) % _ring.Length;
                        _count += take;
                        Interlocked.Add(ref _writtenBytes, take);
                        long peak = Interlocked.Read(ref _peak);
                        for (int k = off; k + 1 < off + take; k += 2)
                        {
                            int a = Math.Abs((int)(short)(buf[k] | (buf[k + 1] << 8)));
                            if (a > peak) peak = a;
                        }
                        Interlocked.Exchange(ref _peak, peak);
                        off += take;
                        Monitor.PulseAll(_gate);
                    }
                }
            }
        }
        catch
        {
            // 读线程中止/进程被杀：按 EOS 处理
        }
        finally
        {
            _eof = true;
            lock (_gate) Monitor.PulseAll(_gate);
        }
    }

    /// <summary>非阻塞读：拷出当前可用的最多 count 字节（整帧）。无数据返回 0；静音源总是返回填零的 count 字节。</summary>
    public int Read(byte[] buffer, int offset, int count)
    {
        count -= count % BytesPerFrame;
        if (count <= 0) return 0;
        if (_silence)
        {
            Array.Clear(buffer, offset, count);
            Interlocked.Add(ref _writtenBytes, count);
            return count;
        }
        lock (_gate)
        {
            int n = Math.Min(count, _count);
            n -= n % BytesPerFrame;
            if (n <= 0) return 0;
            int first = Math.Min(n, _ring.Length - _readPos);
            Buffer.BlockCopy(_ring, _readPos, buffer, offset, first);
            if (n > first) Buffer.BlockCopy(_ring, 0, buffer, offset + first, n - first);
            _readPos = (_readPos + n) % _ring.Length;
            _count -= n;
            Monitor.PulseAll(_gate);
            return n;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        lock (_gate) Monitor.PulseAll(_gate);
        try { if (_process is { HasExited: false }) _process.Kill(entireProcessTree: true); } catch { }
        try { _process?.WaitForExit(500); } catch { }
        try { _process?.Dispose(); } catch { }
        _eof = true;
    }
}
