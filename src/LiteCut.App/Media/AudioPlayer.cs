using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using LiteCut.Core.Media;
using LiteCut.Core.Model;

namespace LiteCut.Media;

/// <summary>
/// 用 ffmpeg 解码序列音频为 PCM，经 waveOut 播放；不自行解码。
/// 缓冲槽按 WHDR_DONE 轮转复用，播放位置用 TIME_SAMPLES 采样帧数（此前用 0=无效类型，
/// 位置恒为 0，背压循环把投喂卡死，听感就是“没声音/只有半秒”）。
/// </summary>
public sealed class AudioPlayer : IDisposable
{
    private const int SampleRate = 48000;
    private const int Channels = 2;
    private const int BytesPerSecond = SampleRate * Channels * 2;
    private const int BufferBytes = 16384;
    private const int BufferCount = 6;
    private const uint WhdrDone = 0x00000001;
    private const uint TimeMs = 0x00000001;
    private const uint TimeSamples = 0x00000002;

    private readonly Process _process;
    private readonly IntPtr _device;
    private readonly IntPtr[] _data = new IntPtr[BufferCount];
    private readonly IntPtr[] _headers = new IntPtr[BufferCount];
    private readonly bool[] _prepared = new bool[BufferCount];
    private readonly byte[] _readBuffer = new byte[BufferBytes];
    private Thread? _feeder;
    private volatile bool _stopping;
    private volatile bool _eof;
    private long _writtenBytes;
    private readonly StringBuilder _stderr;

    private AudioPlayer(Process process, IntPtr device, long startUs, StringBuilder stderr)
    {
        _process = process;
        _device = device;
        StartUs = startUs;
        _stderr = stderr;
    }

    public long StartUs { get; }

    /// <summary>ffmpeg stderr 尾部（最多 4000 字符），用于失败诊断。</summary>
    public string LastError { get { lock (_stderr) return _stderr.ToString(); } }

    /// <summary>从设备打开起已播放的时长（微秒）。</summary>
    public long PositionUs
    {
        get
        {
            if (_device == IntPtr.Zero) return 0;
            var samples = new TimeInfo { Type = TimeSamples, Value = 0 };
            if (Winmm.waveOutGetPosition(_device, ref samples, (uint)Marshal.SizeOf<TimeInfo>()) == 0)
                return samples.Value * 1_000_000L / SampleRate;
            var ms = new TimeInfo { Type = TimeMs, Value = 0 };
            if (Winmm.waveOutGetPosition(_device, ref ms, (uint)Marshal.SizeOf<TimeInfo>()) == 0)
                return ms.Value * 1000L;
            return 0;
        }
    }

    /// <summary>本次播放投喂过的 PCM 峰值（0..1），用于日志自证“确实不是静音流”。</summary>
    public double Peak { get; private set; }

    public bool Finished => _eof && _writtenBytes > 0 && PositionUs >= WrittenUs;

    private long WrittenUs => _writtenBytes * 1_000_000L / BytesPerSecond;

    /// <summary>尝试起播 [fromUs, end) 的混音；无音频或 ffmpeg 缺失返回 null。</summary>
    public static AudioPlayer? TryStart(ProjectDocument document, long fromUs, string ffmpeg, out string? error)
    {
        error = null;
        var plan = SequenceComposition.BuildAudioMix(document, fromUs);
        if (plan is null) return null;
        if (!System.IO.File.Exists(ffmpeg))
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
        LiteCut.App.App.Log.Info("audio-cmd", ("args", args.ToString()));

        Process? process = null;
        var device = IntPtr.Zero;
        try
        {
            process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = ffmpeg,
                    Arguments = args.ToString(),
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                }
            };
            var stderr = new StringBuilder();
            process.ErrorDataReceived += (_, e) =>
            {
                if (e.Data is null) return;
                lock (stderr)
                {
                    if (stderr.Length < 4000) stderr.AppendLine(e.Data);
                }
            };
            process.Start();
            process.BeginErrorReadLine();

            var format = new WaveFormat
            {
                FormatTag = 1,
                Channels = Channels,
                SamplesPerSec = SampleRate,
                AvgBytesPerSec = BytesPerSecond,
                BlockAlign = Channels * 2,
                BitsPerSample = 16
            };
            var result = Winmm.waveOutOpen(out device, 0, ref format, IntPtr.Zero, IntPtr.Zero, 0);
            if (result != 0)
            {
                error = "waveout-" + result;
                process.Kill(entireProcessTree: true);
                process.Dispose();
                return null;
            }
            // 显式满音量，避免设备音量被上次会话残留调低
            _ = Winmm.waveOutSetVolume(device, uint.MaxValue);

            var player = new AudioPlayer(process, device, fromUs, stderr);
            player.Initialize();
            player.StartFeeding();
            return player;
        }
        catch (Exception ex)
        {
            error = ex.GetType().Name;
            if (device != IntPtr.Zero) Winmm.waveOutClose(device);
            try
            {
                process?.Kill(entireProcessTree: true);
            }
            catch
            {
                // 忽略
            }
            process?.Dispose();
            return null;
        }
    }

    private void Initialize()
    {
        for (var i = 0; i < BufferCount; i++)
        {
            _data[i] = Marshal.AllocHGlobal(BufferBytes);
            _headers[i] = Marshal.AllocHGlobal(Marshal.SizeOf<WaveHdr>());
            var header = new WaveHdr { Data = _data[i], BufferLength = BufferBytes };
            Marshal.StructureToPtr(header, _headers[i], false);
        }
    }

    private void StartFeeding()
    {
        _feeder = new Thread(Feed)
        {
            IsBackground = true,
            Name = "litecut-audio-feeder"
        };
        _feeder.Start();
    }

    private void Feed()
    {
        var stream = _process.StandardOutput.BaseStream;
        var slot = 0;
        var peak = 0;
        try
        {
            while (!_stopping)
            {
                // 等一个已播完（或从未使用）的缓冲槽
                var waited = 0;
                while (!_stopping && !SlotFree(slot))
                {
                    Thread.Sleep(10);
                    waited += 10;
                    slot = (slot + 1) % BufferCount;
                    if (waited > 2000)
                    {
                        LiteCut.App.App.Log.Warn("audio-feeder-stalled", ("slot", slot));
                        return;
                    }
                }
                if (_stopping) return;

                var read = ReadFully(stream, _readBuffer, BufferBytes);
                if (read <= 0)
                {
                    _eof = true;
                    LiteCut.App.App.Log.Warn("audio-eof", ("stderr", LastError));
                    break;
                }
                if (read < BufferBytes) Array.Clear(_readBuffer, read, BufferBytes - read);

                // 峰值必须按 int 取绝对值：Math.Abs((short)-32768) 会抛 OverflowException，
                // 之前被下面的 catch 静默吞掉，喂料线程直接退出（I-119）。
                var peakSample = PcmLevels.PeakSample(_readBuffer);
                if (peakSample > peak) peak = peakSample;
                Peak = PcmLevels.PeakLevel(peak);

                Marshal.Copy(_readBuffer, 0, _data[slot], BufferBytes);
                var header = new WaveHdr
                {
                    Data = _data[slot],
                    BufferLength = BufferBytes,
                    Flags = 0
                };
                Marshal.StructureToPtr(header, _headers[slot], false);
                if (Winmm.waveOutPrepareHeader(_device, _headers[slot], (uint)Marshal.SizeOf<WaveHdr>()) != 0)
                {
                    LiteCut.App.App.Log.Warn("audio-prepare-failed", ("slot", slot));
                    break;
                }
                _prepared[slot] = true;
                if (Winmm.waveOutWrite(_device, _headers[slot], (uint)Marshal.SizeOf<WaveHdr>()) != 0)
                {
                    LiteCut.App.App.Log.Warn("audio-write-failed", ("slot", slot));
                    break;
                }
                if (_writtenBytes == 0)
                    LiteCut.App.App.Log.Info("audio-first-write", ("bytes", read), ("peak", Math.Round(PcmLevels.PeakLevel(peak), 4)));

                _writtenBytes += BufferBytes;
                slot = (slot + 1) % BufferCount;
            }
        }
        catch (Exception ex)
        {
            // 解码进程被中止属正常停止路径；其余异常绝不能静默（I-119：喂料线程被吞掉后播几秒就没声）。
            if (!_stopping)
            {
                lock (_stderr)
                {
                    if (_stderr.Length < 4000) _stderr.AppendLine("feeder: " + ex.GetType().Name + ": " + ex.Message);
                }
                LiteCut.App.App.Log.Error("audio-feeder-failed", ("exception", ex.GetType().Name), ("message", ex.Message));
            }
        }
        finally
        {
            _eof = true;
        }
    }

    private bool SlotFree(int slot)
    {
        if (!_prepared[slot]) return true;
        var header = Marshal.PtrToStructure<WaveHdr>(_headers[slot]);
        if ((header.Flags & WhdrDone) == 0) return false;
        Winmm.waveOutUnprepareHeader(_device, _headers[slot], (uint)Marshal.SizeOf<WaveHdr>());
        _prepared[slot] = false;
        return true;
    }

    private static int ReadFully(Stream stream, byte[] buffer, int count)
    {
        var total = 0;
        while (total < count)
        {
            var read = stream.Read(buffer, total, count - total);
            if (read <= 0) break;
            total += read;
        }
        return total;
    }

    public void Stop()
    {
        _stopping = true;
        try
        {
            if (_device != IntPtr.Zero) Winmm.waveOutReset(_device);
        }
        catch
        {
            // 忽略
        }
        try
        {
            if (!_process.HasExited) _process.Kill(entireProcessTree: true);
        }
        catch
        {
            // 忽略
        }
    }

    public void Dispose()
    {
        Stop();
        try
        {
            _feeder?.Join(500);
        }
        catch
        {
            // 忽略
        }
        for (var i = 0; i < BufferCount; i++)
        {
            try
            {
                if (_prepared[i]) Winmm.waveOutUnprepareHeader(_device, _headers[i], (uint)Marshal.SizeOf<WaveHdr>());
            }
            catch
            {
                // 忽略
            }
            Marshal.FreeHGlobal(_data[i]);
            Marshal.FreeHGlobal(_headers[i]);
        }
        if (_device != IntPtr.Zero)
        {
            try
            {
                Winmm.waveOutClose(_device);
            }
            catch
            {
                // 忽略
            }
        }
        try
        {
            _process.Dispose();
        }
        catch
        {
            // 忽略
        }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct WaveFormat
    {
        public ushort FormatTag;
        public ushort Channels;
        public uint SamplesPerSec;
        public uint AvgBytesPerSec;
        public ushort BlockAlign;
        public ushort BitsPerSample;
        public ushort ExtraSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WaveHdr
    {
        public IntPtr Data;
        public uint BufferLength;
        public uint BytesRecorded;
        public IntPtr User;
        public uint Flags;
        public uint Loops;
        public IntPtr Next;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TimeInfo
    {
        public uint Type;
        public uint Value;
    }

    private static class Winmm
    {
        [DllImport("winmm.dll")]
        public static extern int waveOutOpen(out IntPtr handle, uint device, ref WaveFormat format, IntPtr callback, IntPtr instance, uint flags);

        [DllImport("winmm.dll")]
        public static extern int waveOutClose(IntPtr handle);

        [DllImport("winmm.dll")]
        public static extern int waveOutPrepareHeader(IntPtr handle, IntPtr header, uint size);

        [DllImport("winmm.dll")]
        public static extern int waveOutUnprepareHeader(IntPtr handle, IntPtr header, uint size);

        [DllImport("winmm.dll")]
        public static extern int waveOutWrite(IntPtr handle, IntPtr header, uint size);

        [DllImport("winmm.dll")]
        public static extern int waveOutReset(IntPtr handle);

        [DllImport("winmm.dll")]
        public static extern int waveOutSetVolume(IntPtr handle, uint volume);

        [DllImport("winmm.dll")]
        public static extern int waveOutGetPosition(IntPtr handle, ref TimeInfo info, uint size);
    }
}
