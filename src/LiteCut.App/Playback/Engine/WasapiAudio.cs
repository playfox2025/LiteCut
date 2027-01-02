using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using LiteCut.Core.Playback;

namespace LiteCut.App.Playback.Engine;

/// <summary>WASAPI 常量 / COM 声明（共享模式、事件驱动渲染、默认输出端点）。</summary>
internal static class WasapiNative
{
    public const int eRender = 0;
    public const int eConsole = 0;
    public const uint CLSCTX_ALL = 23;
    public const uint AUDCLNT_SHAREMODE_SHARED = 0;
    public const uint AUDCLNT_STREAMFLAGS_EVENTCALLBACK = 0x00040000;

    public static readonly Guid CLSID_MMDeviceEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    public static readonly Guid IID_IAudioClient = new("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2");
    public static readonly Guid IID_IAudioRenderClient = new("F294ACFC-3146-4483-A7BF-ADDCA7C260E2");
    public static readonly Guid IID_IAudioClock = new("CD63314F-3FBA-4a1b-812C-EF96358728E7");
    public static readonly Guid KSDATAFORMAT_SUBTYPE_IEEE_FLOAT = new("00000003-0000-0010-8000-00aa00389b71");
    public static readonly Guid KSDATAFORMAT_SUBTYPE_PCM = new("00000001-0000-0010-8000-00aa00389b71");

    [DllImport("ole32.dll")]
    public static extern int CoCreateInstance(ref Guid clsid, IntPtr pUnkOuter, uint clsContext, ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object? ppv);

    [DllImport("ole32.dll")]
    public static extern IntPtr CoTaskMemFree(IntPtr pv);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern IntPtr CreateEventW(IntPtr attrs, [MarshalAs(UnmanagedType.Bool)] bool manualReset, [MarshalAs(UnmanagedType.Bool)] bool initialState, IntPtr name);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool CloseHandle(IntPtr h);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern uint WaitForSingleObject(IntPtr h, uint ms);
}

[ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioClient
{
    [PreserveSig] int Initialize(uint ShareMode, uint StreamFlags, long hnsBufferDuration, long hnsPeriodicity, IntPtr pFormat, ref Guid AudioSessionGuid);
    [PreserveSig] int GetBufferSize(out uint pNumBufferFrames);
    [PreserveSig] int GetStreamLatency(out long phnsLatency);
    [PreserveSig] int GetCurrentPadding(out uint pNumPaddingFrames);
    [PreserveSig] int IsFormatSupported(uint ShareMode, IntPtr pFormat, out IntPtr ppClosestMatch);
    [PreserveSig] int GetMixFormat(out IntPtr ppDeviceFormat);
    [PreserveSig] int GetDevicePeriod(out long phnsDefaultDevicePeriod, out long phnsMinimumDevicePeriod);
    [PreserveSig] int Start();
    [PreserveSig] int Stop();
    [PreserveSig] int Reset();
    [PreserveSig] int SetEventHandle(IntPtr eventHandle);
    [PreserveSig] int GetService(ref Guid riid, out IntPtr ppv);
}

[ComImport, Guid("F294ACFC-3146-4483-A7BF-ADDCA7C260E2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioRenderClient
{
    [PreserveSig] int GetBuffer(uint NumFramesRequested, out IntPtr ppData);
    [PreserveSig] int ReleaseBuffer(uint NumFramesWritten, uint dwFlags);
}

[ComImport, Guid("CD63314F-3FBA-4a1b-812C-EF96358728E7"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioClock
{
    [PreserveSig] int GetFrequency(out ulong pu64Frequency);
    [PreserveSig] int GetPosition(out ulong pu64Position, out ulong pu64QPCPosition);
    [PreserveSig] int GetCharacteristics(out uint pdwCharacteristics);
}

[ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDeviceEnumerator
{
    [PreserveSig] int EnumAudioEndpoints(int dataFlow, uint stateMask, out IntPtr ppDevices);
    [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, [MarshalAs(UnmanagedType.Interface)] out IMMDevice ppEndpoint);
    [PreserveSig] int GetDevice(IntPtr pwstrId, [MarshalAs(UnmanagedType.Interface)] out IMMDevice ppDevice);
    [PreserveSig] int RegisterEndpointNotificationCallback(IntPtr pClient);
    [PreserveSig] int UnregisterEndpointNotificationCallback(IntPtr pClient);
}

[ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDevice
{
    [PreserveSig] int Activate(ref Guid iid, uint clsCtx, IntPtr activationParams, out IntPtr ppInterface);
    [PreserveSig] int OpenPropertyStore(uint access, out IntPtr ppProperties);
    [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string ppstrId);
    [PreserveSig] int GetState(out uint pdwState);
}

/// <summary>
/// WASAPI 共享模式输出（事件驱动）：把 <see cref="AudioPipe"/> 的 s16/48k/立体声 PCM 转成设备混音格式并写入默认渲染端点。
/// 同时周期采样 IAudioClock::GetPosition 供 <see cref="WasapiAudioClock"/> 外推。
/// 任何初始化失败抛异常，由调用方决定回退（QPC 时钟）。
/// </summary>
internal sealed class WasapiAudioSink : IDisposable
{
    private readonly AudioPipe _pipe;
    private IAudioClient? _client;
    private IAudioRenderClient? _render;
    private IAudioClock? _clock;
    private IntPtr _eventHandle = IntPtr.Zero;
    private Thread? _thread;
    private volatile bool _dispose;
    private volatile bool _running;
    private volatile bool _everStarted;
    private uint _bufferFrames;
    private ulong _freq = 48000;
    private int _sampleRate = 48000;
    private int _channels = 2;
    private int _blockAlign;
    private bool _isFloat;

    private readonly byte[] _s16 = new byte[16384 * 4];
    private int _pendingFrames, _pendingOff;
    private float[] _fconv = new float[16384 * 2];
    // 诊断：环境变量 LITECUT_AUDIO_TAP=<文件路径> 时，把真正写进设备的 PCM 原样落盘（s16/48k/立体声，
    // 与 AudioPipe 同格式），用于核对暂停态 seek 后音频流的起点。不设置时零开销，仅排查用。
    private readonly FileStream? _tap;

    private long _posFrames, _posTicks;
    private long _realFrames, _underrunFrames;

    public int SampleRate => _sampleRate;
    public int Channels => _channels;
    public int BlockAlign => _blockAlign;
    public bool IsFloat => _isFloat;
    public ulong ClockFrequency => _freq;
    public uint BufferFrames => _bufferFrames;
    public long SampledFrames => Volatile.Read(ref _posFrames);
    public long SampledTicks => Volatile.Read(ref _posTicks);
    public long RealFrames => Interlocked.Read(ref _realFrames);
    public long UnderrunFrames => Interlocked.Read(ref _underrunFrames);
    public string LastError { get; private set; } = "";

    public WasapiAudioSink(AudioPipe pipe)
    {
        _pipe = pipe ?? throw new ArgumentNullException(nameof(pipe));

        Guid clsid = WasapiNative.CLSID_MMDeviceEnumerator;
        Guid iidEnum = typeof(IMMDeviceEnumerator).GUID;
        int hr = WasapiNative.CoCreateInstance(ref clsid, IntPtr.Zero, WasapiNative.CLSCTX_ALL, ref iidEnum, out object? obj);
        if (hr < 0 || obj is null) throw new InvalidOperationException($"CoCreateInstance(MMDeviceEnumerator) hr=0x{hr:X8}");
        var enumerator = (IMMDeviceEnumerator)obj;

        hr = enumerator.GetDefaultAudioEndpoint(WasapiNative.eRender, WasapiNative.eConsole, out IMMDevice? dev);
        if (hr < 0 || dev is null) throw new InvalidOperationException($"GetDefaultAudioEndpoint hr=0x{hr:X8}");
        try
        {
            Guid iidClient = WasapiNative.IID_IAudioClient;
            hr = dev.Activate(ref iidClient, WasapiNative.CLSCTX_ALL, IntPtr.Zero, out IntPtr pClient);
            if (hr < 0 || pClient == IntPtr.Zero) throw new InvalidOperationException($"IMMDevice.Activate(IAudioClient) hr=0x{hr:X8}");
            _client = (IAudioClient)Marshal.GetObjectForIUnknown(pClient);
            Marshal.Release(pClient);
        }
        finally
        {
            try { Marshal.ReleaseComObject(dev); } catch { }
        }

        hr = _client.GetMixFormat(out IntPtr fmt);
        if (hr < 0 || fmt == IntPtr.Zero) throw new InvalidOperationException($"IAudioClient.GetMixFormat hr=0x{hr:X8}");
        try
        {
            ushort tag = (ushort)Marshal.ReadInt16(fmt, 0);
            _channels = Marshal.ReadInt16(fmt, 2);
            _sampleRate = Marshal.ReadInt32(fmt, 4);
            _blockAlign = Marshal.ReadInt16(fmt, 12);
            int bits = Marshal.ReadInt16(fmt, 14);
            int cbSize = Marshal.ReadInt16(fmt, 16);
            bool isFloat;
            if (tag == 3) isFloat = true;
            else if (tag == 1) isFloat = false;
            else
            {
                // WAVE_FORMAT_EXTENSIBLE：SubFormat 在偏移 24（wValidBits 2 + channelMask 4）
                Guid sub = cbSize >= 22 ? Marshal.PtrToStructure<Guid>(IntPtr.Add(fmt, 24)) : Guid.Empty;
                if (sub == WasapiNative.KSDATAFORMAT_SUBTYPE_IEEE_FLOAT) isFloat = true;
                else if (sub == WasapiNative.KSDATAFORMAT_SUBTYPE_PCM) isFloat = false;
                else isFloat = bits == 32;   // 共享混音流几乎总是 32 位浮点
                if (cbSize >= 22 && sub != WasapiNative.KSDATAFORMAT_SUBTYPE_IEEE_FLOAT && sub != WasapiNative.KSDATAFORMAT_SUBTYPE_PCM && bits == 32)
                    isFloat = true;
            }
            _isFloat = isFloat;
            int expectAlign = _isFloat ? _channels * 4 : _channels * (bits / 8);
            if (_sampleRate != 48000 || _channels != 2 || _blockAlign != expectAlign)
                throw new NotSupportedException($"mix format {_sampleRate}Hz {_channels}ch {bits}bit align={_blockAlign} not supported (need 48000/2ch)");

            Guid noSession = Guid.Empty;
            hr = _client.Initialize(WasapiNative.AUDCLNT_SHAREMODE_SHARED, WasapiNative.AUDCLNT_STREAMFLAGS_EVENTCALLBACK, 0, 0, fmt, ref noSession);
            if (hr < 0)
                hr = _client.Initialize(WasapiNative.AUDCLNT_SHAREMODE_SHARED, WasapiNative.AUDCLNT_STREAMFLAGS_EVENTCALLBACK, 1_000_000, 0, fmt, ref noSession);
            if (hr < 0) throw new InvalidOperationException($"IAudioClient.Initialize hr=0x{hr:X8}");
        }
        finally
        {
            WasapiNative.CoTaskMemFree(fmt);
        }

        hr = _client.GetBufferSize(out _bufferFrames);
        if (hr < 0 || _bufferFrames == 0) throw new InvalidOperationException($"IAudioClient.GetBufferSize hr=0x{hr:X8}");

        Guid iidRender = WasapiNative.IID_IAudioRenderClient;
        hr = _client.GetService(ref iidRender, out IntPtr pRender);
        if (hr < 0 || pRender == IntPtr.Zero) throw new InvalidOperationException($"GetService(IAudioRenderClient) hr=0x{hr:X8}");
        _render = (IAudioRenderClient)Marshal.GetObjectForIUnknown(pRender);
        Marshal.Release(pRender);

        Guid iidClock = WasapiNative.IID_IAudioClock;
        hr = _client.GetService(ref iidClock, out IntPtr pClock);
        if (hr < 0 || pClock == IntPtr.Zero) throw new InvalidOperationException($"GetService(IAudioClock) hr=0x{hr:X8}");
        _clock = (IAudioClock)Marshal.GetObjectForIUnknown(pClock);
        Marshal.Release(pClock);

        hr = _clock.GetFrequency(out _freq);
        if (hr < 0 || _freq == 0) _freq = (ulong)_sampleRate;

        _eventHandle = WasapiNative.CreateEventW(IntPtr.Zero, false, false, IntPtr.Zero);
        if (_eventHandle == IntPtr.Zero) throw new InvalidOperationException("CreateEvent failed");
        hr = _client.SetEventHandle(_eventHandle);
        if (hr < 0) throw new InvalidOperationException($"IAudioClient.SetEventHandle hr=0x{hr:X8}");

        var tapPath = Environment.GetEnvironmentVariable("LITECUT_AUDIO_TAP");
        if (!string.IsNullOrEmpty(tapPath))
        {
            try { _tap = new FileStream(tapPath, FileMode.Create, FileAccess.Write, FileShare.Read); }
            catch { _tap = null; }
        }

        _thread = new Thread(PumpLoop) { IsBackground = true, Name = "LiteCut.Wasapi.Pump" };
        _thread.Start();
    }

    private void SamplePosition()
    {
        var c = _clock;
        if (c is null) return;
        int hr = c.GetPosition(out ulong pos, out _);
        if (hr < 0) return;
        Volatile.Write(ref _posFrames, (long)pos);
        Volatile.Write(ref _posTicks, Stopwatch.GetTimestamp());
    }

    private void PumpLoop()
    {
        while (!_dispose)
        {
            WasapiNative.WaitForSingleObject(_eventHandle, 15);
            if (_dispose) break;
            if (!_running) continue;
            SamplePosition();
            try { Pump(); }
            catch (Exception ex) { LastError = ex.Message; }
        }
    }

    private void Pump()
    {
        var client = _client;
        var render = _render;
        if (client is null || render is null) return;
        int hr = client.GetCurrentPadding(out uint padding);
        if (hr < 0) return;
        uint free = padding < _bufferFrames ? _bufferFrames - padding : 0;
        if (free == 0) return;
        uint written = 0;
        while (written < free)
        {
            if (_pendingFrames <= 0)
            {
                int got = _pipe.Read(_s16, 0, _s16.Length);
                if (got < 4) break;
                _pendingFrames = got / 4;
                _pendingOff = 0;
            }
            uint want = (uint)Math.Min((long)(free - written), _pendingFrames);
            if (want == 0) break;
            hr = render.GetBuffer(want, out IntPtr dst);
            if (hr < 0) break;
            CopyPcm(dst, _pendingOff, (int)want);
            TapPcm(_pendingOff, (int)want);
            render.ReleaseBuffer(want, 0);
            _pendingOff += (int)want;
            _pendingFrames -= (int)want;
            written += want;
            Interlocked.Add(ref _realFrames, want);
        }
        if (written < free)
        {
            uint rest = free - written;
            hr = render.GetBuffer(rest, out IntPtr dst);
            if (hr >= 0)
            {
                int bytes = (int)rest * _blockAlign;
                var zeros = new byte[bytes];
                Marshal.Copy(zeros, 0, dst, bytes);
                render.ReleaseBuffer(rest, 0);
                Interlocked.Add(ref _underrunFrames, rest);
            }
        }
    }

    private void CopyPcm(IntPtr dst, int frameOffset, int frames)
    {
        if (frames <= 0) return;
        if (_isFloat)
        {
            int n = frames * _channels;
            if (_fconv.Length < n) _fconv = new float[n];
            int baseIdx = frameOffset * 4;
            for (int i = 0; i < n; i++)
                _fconv[i] = BitConverter.ToInt16(_s16, baseIdx + i * 2) / 32768f;
            Marshal.Copy(_fconv, 0, dst, n);
        }
        else
        {
            Marshal.Copy(_s16, frameOffset * 4, dst, frames * 4);
        }
    }

    private void TapPcm(int frameOffset, int frames)
    {
        var tap = _tap;
        if (tap is null || frames <= 0) return;
        try { lock (tap) { tap.Write(_s16, frameOffset * 4, frames * 4); } } catch { }
    }

    /// <summary>首次 Start 前预填设备缓冲（最多 120 ms；数据未到最多等 600 ms）。</summary>
    private void Prime()
    {
        int target = (int)Math.Min(_bufferFrames, (uint)(48000 * 120 / 1000));
        int got = 0;
        var sw = Stopwatch.StartNew();
        while (got < target && sw.ElapsedMilliseconds < 600)
        {
            int hr = _client!.GetCurrentPadding(out uint padding);
            if (hr < 0) break;
            uint free = _bufferFrames - padding;
            if (free == 0) break;
            uint want = (uint)Math.Min((long)free, target - got);
            int n = _pipe.Read(_s16, 0, (int)(want * 4));
            int frames = n / 4;
            if (frames <= 0) { Thread.Sleep(2); continue; }
            if ((uint)frames > want) frames = (int)want;
            hr = _render!.GetBuffer((uint)frames, out IntPtr dst);
            if (hr < 0) break;
            CopyPcm(dst, 0, frames);
            TapPcm(0, frames);
            _render.ReleaseBuffer((uint)frames, 0);
            Interlocked.Add(ref _realFrames, frames);
            got += frames;
        }
    }

    /// <summary>（重新）启动设备。首次调用先预填 PCM（预缓冲 ~120 ms）。</summary>
    public void StartDevice()
    {
        if (_dispose) throw new ObjectDisposedException(nameof(WasapiAudioSink));
        if (!_everStarted)
        {
            _everStarted = true;
            Prime();
        }
        _running = true;
        int hr = _client!.Start();
        if (hr < 0)
        {
            _running = false;
            throw new InvalidOperationException($"IAudioClient.Start hr=0x{hr:X8}");
        }
        SamplePosition();
    }

    public void StopDevice()
    {
        if (!_running) return;
        _running = false;
        try { _client?.Stop(); } catch { }
        SamplePosition();
    }

    public void Dispose()
    {
        if (_dispose) return;
        _dispose = true;
        _running = false;
        try { _client?.Stop(); } catch { }
        try { _tap?.Flush(); _tap?.Dispose(); } catch { }
        try
        {
            if (_eventHandle != IntPtr.Zero)
            {
                WasapiNative.CloseHandle(_eventHandle);
                _eventHandle = IntPtr.Zero;
            }
        }
        catch { }
    }
}

/// <summary>
/// M4 音频主时钟：位置 = 会话偏移 +（设备已播放帧的外推位置 − 恢复时的设备基线），
/// 上限是「已写实帧数」（欠载时设备继续走静音，但时钟不领先于真实数据）。
/// IAudioClock 采样每事件一次（约 10 ms）；两次采样间用 QPC 外推（最多 60 ms）。
/// </summary>
public sealed class WasapiAudioClock : ISessionClock, IDisposable
{
    private readonly WasapiAudioSink _sink;
    private readonly AudioPipe _pipe;
    private readonly object _gate = new();
    private volatile bool _running;
    private long _offsetUs;
    private long _frozenUs;
    private long _resumeBaseUs;
    private long _resumeBaselineUs;
    private volatile bool _awaitingBaseline = true;

    public string Kind => "wasapi";
    public bool IsRunning => _running;
    public int SampleRate => _sink.SampleRate;
    public uint BufferFrames => _sink.BufferFrames;
    public bool IsSilence => _pipe.IsSilence;
    public long UnderrunFrames => _sink.UnderrunFrames;
    public long RealFrames => _sink.RealFrames;
    /// <summary>IAudioClock 的位置单位频率（Hz）。GetPosition 返回的是这个时钟的计数，不是采样帧。</summary>
    public ulong ClockFrequency => _sink.ClockFrequency;
    public string LastError { get; private set; } = "";

    private WasapiAudioClock(WasapiAudioSink sink, AudioPipe pipe)
    {
        _sink = sink;
        _pipe = pipe;
    }

    /// <summary>打开默认渲染端点并建立时钟；失败返回 null 并给出原因（调用方回退 QPC）。</summary>
    public static WasapiAudioClock? TryCreate(AudioPipe pipe, out string? error)
    {
        error = null;
        try
        {
            var sink = new WasapiAudioSink(pipe);
            return new WasapiAudioClock(sink, pipe);
        }
        catch (Exception ex)
        {
            error = "wasapi-unavailable: " + ex.Message;
            return null;
        }
    }

    /// <summary>调试用：记录 PositionUs 每次读数的原料（bench 的 LITECUT_TRACE_WASAPI 开关）。</summary>
    public static volatile bool DebugOn;
    public static readonly System.Collections.Concurrent.ConcurrentQueue<string> DebugLog = new();

    public long PositionUs
    {
        get
        {
            if (!_running) return _frozenUs;
            long frames = _sink.SampledFrames;
            long sampledTicks = _sink.SampledTicks;
            // IAudioClock::GetPosition 的单位是 GetFrequency() 的时钟计数（共享模式不一定等于采样率），
            // 不能按采样帧 / SampleRate 换算，否则设备位置会以 (ClockFrequency / SampleRate) 倍速前进。
            ulong freq = _sink.ClockFrequency;
            if (freq == 0) freq = (ulong)_sink.SampleRate;
            long sampleUs = (long)((ulong)frames * 1_000_000UL / freq);
            if (_awaitingBaseline)
            {
                if (sampledTicks == 0) return _resumeBaseUs;
                _resumeBaselineUs = sampleUs;
                _awaitingBaseline = false;
            }
            long nowTicks = Stopwatch.GetTimestamp();
            long extrap = AudioClockMath.ExtrapolatedPositionUs(sampleUs, sampledTicks, nowTicks, Stopwatch.Frequency, stalled: false, maxExtrapolationUs: 60_000);
            long pos = _resumeBaseUs + (extrap - _resumeBaselineUs);
            long cap = _offsetUs + AudioClockMath.FramesToUs(_sink.RealFrames, _sink.SampleRate);
            if (DebugOn && DebugLog.Count < 60000)
                DebugLog.Enqueue($"{nowTicks},{sampledTicks},{frames},{sampleUs},{extrap},{_resumeBaseUs},{_resumeBaselineUs},{pos},{cap},{(_running ? 1 : 0)},{freq}");
            if (pos > cap) pos = cap;
            if (pos < 0) pos = 0;
            return pos;
        }
    }

    public void Start(long startPositionUs = 0)
    {
        lock (_gate)
        {
            _offsetUs = startPositionUs;
            _frozenUs = startPositionUs;
            _resumeBaseUs = startPositionUs;
            _awaitingBaseline = true;
            _running = true;
        }
        try
        {
            _sink.StartDevice();
        }
        catch (Exception ex)
        {
            _running = false;
            LastError = ex.Message;
            throw;
        }
    }

    public void Pause()
    {
        if (!_running) return;
        lock (_gate)
        {
            _frozenUs = PositionUs;
            _running = false;
        }
        try { _sink.StopDevice(); } catch { }
    }

    public void Resume()
    {
        lock (_gate)
        {
            if (_running) return;
            _resumeBaseUs = _frozenUs;
            _awaitingBaseline = true;
            _running = true;
        }
        try
        {
            _sink.StartDevice();
        }
        catch (Exception ex)
        {
            _running = false;
            LastError = ex.Message;
            throw;
        }
    }

    public void Seek(long positionUs)
    {
        lock (_gate)
        {
            _offsetUs = Math.Max(0, positionUs);
            _frozenUs = _offsetUs;
            if (_running)
            {
                _resumeBaseUs = _offsetUs;
                _awaitingBaseline = true;
            }
        }
    }

    public void Dispose()
    {
        _running = false;
        try { _sink.Dispose(); } catch { }
    }
}
