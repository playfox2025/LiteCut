using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using LiteCut.Core.Playback;

namespace LiteCut.App.Playback.Engine;

public enum EngineSessionState { Idle = 0, Buffering = 1, Playing = 2, Paused = 3, Ended = 4 }

/// <summary>
/// 原生播放引擎会话（M2：无窗口、单帧展示状态；M3 起由 PlaybackEngine 接到 PreviewSurface）。
/// 每条视频图层各一条解码线程 + 一条调度线程：
///  · 解码线程：每图层队列未满（容量 depth）就向自己的解码器要下一帧，映射到 session 时间轴后入队；
///  · 调度线程（≈4 ms）：按 QpcClock 位置跑 PlaybackScheduler，消费队列并换当前帧。
/// 预卷：Play / Seek 后等每个图层队列 ≥ prebufferFrames（或 EOS）才启动/重启时钟。
/// 音频时钟、上屏合成在 M3/M4 接入（M2 只有 QPC 时钟 + 帧队列/解码）。
/// </summary>
public sealed class PlaybackSession : IDisposable
{
    private sealed class Layer
    {
        public required string Key;
        public required PlaybackTrack Track;
        public required PlaybackClip Clip;
        public IVideoDecoder? Decoder;
        public readonly List<VideoFrame> Frames = new();
        public VideoFrame? Shown;
        public bool Eos;
        public string? Error;
        public long FrameDurUs;
        /// <summary>解码线程只把映射时间达到该 session 时间（含半帧容差）的帧入队；预取层用它挡住剪辑入点之前的帧。</summary>
        public long BufferTargetUs;
        public bool IsPrefetch;
        /// <summary>M6：原生解码帧未含容器旋转时要补的顺时针角度（0/90/180/270）。</summary>
        public int RotationCwDegrees;
        /// <summary>本轮 seek 生命周期内该图层的解码线程（每次 ApplySeek 重建；退出前先 join）。</summary>
        public Thread? Worker;
        public AutoResetEvent? Wake;
        public volatile bool Stop;
        /// <summary>非 null = 本层不单独解码，显示的是同源同时间映射的 leader 层当前帧（Shown 只借用不持有）。</summary>
        public Layer? MirrorOf;
    }

    private readonly GpuDevice _gpu;
    private readonly PlaybackSnapshot _snapshot;
    private readonly string? _ffmpegPath;
    private readonly int _capacity;
    private readonly int _prebufferFrames;
    private readonly object _gate = new();
    // 场景合成/预览上屏会读 layer.Shown 的 GPU 纹理，必须与 seek 释放旧帧互斥；同时把并发预览上屏串行化。
    private readonly object _sceneEmitGate = new();
    // 软件解码（MF 软解 / ffmpeg 管道）会 Map 同一个 D3D11 立即上下文，多个软解线程与上屏之间必须互斥。
    // 硬件 MF 解码路径（ReadFrame 只列 Copy 样本、不碰立即上下文）不拿这把锁，可以真正并行。
    private readonly object _gpuSoftwareGate = new();
    private readonly ISessionClock _clock;
    private readonly PlaybackScheduler _scheduler = new();
    private readonly List<Layer> _layers = new();
    // 即将越过剪辑边界时提前打开的新图层：只解码预卷，不进调度/合成，边界到达且就绪后直接转为活跃层。
    private readonly List<Layer> _prefetchLayers = new();
    private long _prefetchBoundaryUs = -1;
    private long _prefetchFailedBoundaryUs = -1;
    private long _prefetchSetupGen;
    private long _prefetchSetupBoundaryUs = -1;
    private bool _prefetchSetupInFlight;
    private Thread? _prefetchSetupThread;
    private const long PrefetchLeadUs = 3_800_000;
    private const long PrefetchPausedHorizonUs = 30_000_000;
    private const int PrefetchPaceMs = 33;
    private readonly Thread _tickThread;
    // M6 性能：调度线程原先是 4 ms 一步的忙等循环（Sleep(0)+SpinWait），暂停时也吃满一个核。
    // 改为高精度可等待定时器（Win10 1803+）阻塞等到下一步；创建失败则回退旧的自旋等待。
    private IntPtr _tickTimer;
    private const uint CREATE_WAITABLE_TIMER_HIGH_RESOLUTION = 0x00000002;
    private const uint SYNCHRONIZE = 0x00100000;
    private const uint TIMER_MODIFY_STATE = 0x0002;
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWaitableTimerExW(IntPtr lpTimerAttributes, string? lpTimerName, uint dwFlags, uint dwDesiredAccess);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetWaitableTimer(IntPtr hTimer, ref long pDueTime, int lPeriod, IntPtr pfnCompletionRoutine, IntPtr lpArgToCompletionRoutine, bool fResume);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(IntPtr hHandle, uint dwMilliseconds);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);
    private readonly Stopwatch _sw = Stopwatch.StartNew();
    private volatile bool _dispose;
    private volatile int _stateInt;
    private bool _wantPlaying;
    private bool _seeking;
    private long _seekGen, _appliedSeekGen;
    private long _seekTargetUs, _bufferTargetUs;
    private long _endSessionUs;
    private long _playStartTicks;
    private long _seekStartTicks;
    private bool _seekLatencyPending;
    private bool _firstFrameReported;

    private long _decoded;
    private long _presented;
    private long _droppedPolicy;
    private long _superseded;
    private long _lateTotal;
    private long _seekCount;
    private long _lastPresentedTicks;
    private long _lastPresentLagUs;
    private long _gapCount;
    private long _stallCount;
    private long _stallTotalUs;
    private long _maxGapUs;
    private readonly ConcurrentQueue<double> _decodeLatencyMs = new();
    private readonly List<double> _presentLagMs = new();
    private readonly List<double> _seekLatencyMs = new();
    private readonly List<double> _seekPreviewMs = new();
    private readonly List<double> _decodeMsScratch = new();
    // 两段式定位（M5/A5）：Seek 后解码器从目标前的关键帧开始吐帧；该关键帧作为定位预览先上屏。
    private bool _seekPreviewPending;
    private long _seekDroppedFrames;
    private long _seekFirstDropPtsUs = -1;
    private long _seekDecodeStartTicks;
    private double _seekDropMs;

    // 临时诊断：环境变量 LITECUT_PB_DIAG 时把状态切换写进 app 日志（排查多图层起播卡顿）
    private static bool DiagOn => Environment.GetEnvironmentVariable("LITECUT_PB_DIAG") is { Length: > 0 };
    private static void Diag(string ev, params (string, object?)[] fields)
    {
        try { LiteCut.App.App.Log.Info(ev, fields); } catch { /* bench 进程里没有 App */ }
    }

    public EngineSessionState State => (EngineSessionState)_stateInt;
    public PlaybackSnapshot Snapshot => _snapshot;
    /// <summary>首帧上屏（帧变化）耗时：从 Play() 到第一次 FrameChanged，毫秒。</summary>
    public double? FirstFrameMs { get; private set; }
    /// <summary>预卷就绪耗时：从 Play()/Seek() 到缓冲完成，毫秒。</summary>
    public double? BufferReadyMs { get; private set; }
    public string BackendSummary { get; private set; } = "";
    public int CodedWidth { get; private set; }
    public int CodedHeight { get; private set; }
    public int FpsNum { get; private set; }
    public int FpsDen { get; private set; } = 1;
    public string? LastError { get; private set; }
    /// <summary>诊断/压测用：强制解码后端（null=自动，mf-hw / mf-sw / ffmpeg）。须在 Play()/Seek() 之前设置。</summary>
    public string? DecoderOverride { get; set; }

    public long DecodedFrames => Interlocked.Read(ref _decoded);
    public long PresentedFrames => Interlocked.Read(ref _presented);
    public long DroppedPolicy => Interlocked.Read(ref _droppedPolicy);
    public long Superseded => Interlocked.Read(ref _superseded);
    public long LateTotal => Interlocked.Read(ref _lateTotal);
    public int QueueDepth => _capacity;
    public int PrebufferFrames => _prebufferFrames;
    public double[] DecodeLatencyMs => _decodeLatencyMs.ToArray();
    public double[] PresentLagMs { get { lock (_presentLagMs) return _presentLagMs.ToArray(); } }
    /// <summary>最近一次换帧的呈现提前量：调度时刻 now − 该帧 session PTS（µs）。负值=提前上屏。</summary>
    public long LastPresentLagUs => Interlocked.Read(ref _lastPresentLagUs);
    public double[] SeekLatencyMs { get { lock (_seekLatencyMs) return _seekLatencyMs.ToArray(); } }
    /// <summary>两段式定位「首响应」耗时（ms）：Seek() 到关键帧预览上屏；没有预览可显时退回落定耗时。</summary>
    public double[] SeekPreviewMs { get { lock (_seekPreviewMs) return _seekPreviewMs.ToArray(); } }

    /// <summary>最近一次 MF 定位的分段耗时（诊断用）。</summary>
    public string? LastSeekDiagnostics
    {
        get
        {
            lock (_gate)
                foreach (var l in _layers)
                    if (l.Decoder is MfVideoDecoder m)
                        return m.SeekDiagnostics + $" drop={_seekDroppedFrames}:{_seekDropMs:0.0} firstDropPts={_seekFirstDropPtsUs / 1000.0:0.0}";
            return null;
        }
    }
    public long SeekCount => Interlocked.Read(ref _seekCount);
    /// <summary>本轮定位为抵达目标已经丢掉的帧数（解码线程推进时递增；用作缓冲看门狗的进度信号）。</summary>
    public long SeekDroppedFrames => Interlocked.Read(ref _seekDroppedFrames);
    /// <summary>相邻两次换帧的间隔样本数。</summary>
    public long GapCount => Interlocked.Read(ref _gapCount);
    /// <summary>卡顿段数：相邻两帧上屏间隔超过 1.5×帧时长（只统计一次播放中途的换帧间隔，seek 后第一帧不算）。</summary>
    public long StallCount => Interlocked.Read(ref _stallCount);
    public double StallTotalMs => Interlocked.Read(ref _stallTotalUs) / 1000.0;
    public double MaxGapMs => Interlocked.Read(ref _maxGapUs) / 1000.0;
    public long ClockPositionUs { get { try { return _clock.PositionUs; } catch { return -1; } } }

    /// <summary>最近一次请求的定位目标（session 时间轴）；Buffering 时调用方据此判断在追的 seek 是否就是当前播放位置。</summary>
    public long RequestedTargetUs { get { lock (_gate) return _seekTargetUs; } }
    /// <summary>当前驱动走带的时钟类型：qpc（无音频/QPC）或 wasapi（音频主时钟）。</summary>
    public string ClockKind => _clock.Kind;
    public int PendingQueueFrames { get { lock (_gate) return _layers.Sum(l => l.Frames.Count); } }
    public int HeldShownFrames { get { lock (_gate) return _layers.Count(l => l.Shown != null); } }

    /// <summary>Seek() 后第一帧上屏时触发（参数：毫秒）。</summary>
    public event Action<double>? SeekPresented;

    /// <summary>当前最顶层视频图层对应的剪辑（没有可解码的视频图层时为 null）。供引擎决定用原生合成还是走旧路径。</summary>
    public PlaybackClip? PrimaryClip
    {
        get { lock (_gate) return _layers.Count > 0 ? _layers[0].Clip : null; }
    }

    /// <summary>
    /// 最顶层图层换上新帧时在 tick 线程同步触发（参数：顶层图层剪辑、当前显示帧）。事件处理器返回前该帧保持有效。
    /// 不做跨线程投递；UI 更新须由调用者自己安排。
    /// </summary>
    public event Action<PlaybackClip, VideoFrame>? FramePresented;

    /// <summary>M5（计划 §10）：场景（全部可见图层 + 各层当前帧）变化时触发，供 GPU 合成整幅画面。</summary>
    public event Action<PlaybackScene>? ScenePresented;
    private long _lastSceneSig;
    private bool _hasSceneSig;

    public PlaybackSession(GpuDevice gpu, PlaybackSnapshot snapshot, string? ffmpegPath = null, int queueDepth = 12, int prebufferFrames = 8, ISessionClock? clock = null)
    {
        _gpu = gpu ?? throw new ArgumentNullException(nameof(gpu));
        _snapshot = snapshot ?? throw new ArgumentNullException(nameof(snapshot));
        _ffmpegPath = ffmpegPath;
        _clock = clock ?? new QpcClock();
        if (queueDepth <= 0) throw new ArgumentOutOfRangeException(nameof(queueDepth));
        _capacity = queueDepth;
        _prebufferFrames = Math.Min(Math.Max(1, prebufferFrames), queueDepth);
        _endSessionUs = ComputeEndSessionUs(snapshot);
        _tickThread = new Thread(TickLoop) { IsBackground = true, Name = "LiteCut.Playback.Tick" };
        try { _tickTimer = CreateWaitableTimerExW(IntPtr.Zero, null, CREATE_WAITABLE_TIMER_HIGH_RESOLUTION, SYNCHRONIZE | TIMER_MODIFY_STATE); } catch { _tickTimer = IntPtr.Zero; }
        _tickThread.Start();
    }

    private static long ComputeEndSessionUs(PlaybackSnapshot s)
    {
        if (s.ToUs.HasValue) return Math.Max(0, s.ToUs.Value - s.FromUs);
        long max = 0;
        foreach (var t in s.VideoTracks)
            if (!t.Muted)
                foreach (var c in t.Clips) max = Math.Max(max, c.EndUs);
        return Math.Max(0, max - s.FromUs);
    }

    // ---------------- public API ----------------

    public void Play()
    {
        if (_dispose) return;
        lock (_gate)
        {
            _wantPlaying = true;
            if ((EngineSessionState)_stateInt == EngineSessionState.Ended)
            {
                // 播完后再按播放：从头（或 FromUs）来
                _seekTargetUs = 0; _seekGen++;
                _seekLatencyPending = false;
                _seekPreviewPending = false;
            }
            if ((EngineSessionState)_stateInt == EngineSessionState.Idle)
            {
                _stateInt = (int)EngineSessionState.Buffering;
                _bufferTargetUs = 0;
                // 首次播放也走一次 ApplySeek（tick 线程里建图层 / 开解码器），否则图层表是空的。
                _seekTargetUs = 0;
                _seekGen++;
                _playStartTicks = Stopwatch.GetTimestamp();
                _seekStartTicks = _playStartTicks;
                BufferReadyMs = null; FirstFrameMs = null;
            }
            else if ((EngineSessionState)_stateInt == EngineSessionState.Paused)
            {
                // 由 tick 线程恢复时钟
            }
        }
        WakeAllDecoders();
    }

    public void Pause()
    {
        if (_dispose) return;
        lock (_gate) _wantPlaying = false;
    }

    /// <summary>跳到 session 时间轴上的 sessionUs（微秒）。定位后保持原来的播放/暂停意图。</summary>
    public void Seek(long sessionUs)
    {
        if (_dispose) return;
        if (sessionUs < 0) sessionUs = 0;
        if (sessionUs > _endSessionUs) sessionUs = _endSessionUs;
        lock (_gate)
        {
            _seekTargetUs = sessionUs;
            _seekGen++;
            Interlocked.Increment(ref _seekCount);
            _seekStartTicks = Stopwatch.GetTimestamp();
            _seekLatencyPending = true;
            _seekPreviewPending = true;
            if ((EngineSessionState)_stateInt == EngineSessionState.Idle)
            {
                _stateInt = (int)EngineSessionState.Buffering;
                _playStartTicks = _seekStartTicks;
            }
        }
        // 不必在这里叫醒解码线程：tick 线程最多 4 ms 内会执行 ApplySeek，统一停旧线程并重建。
    }

    // ---------------- decode workers (one per video layer) ----------------

    /// <summary>叫醒所有图层的解码线程（释放了队列槽位、Play/恢复或重建之后调用）。</summary>
    private void WakeAllDecoders()
    {
        List<AutoResetEvent> wakes;
        lock (_gate)
        {
            if (_layers.Count == 0 && _prefetchLayers.Count == 0) return;
            wakes = new List<AutoResetEvent>(_layers.Count + _prefetchLayers.Count);
            foreach (var l in _layers)
                if (l.Wake is not null) wakes.Add(l.Wake);
            foreach (var l in _prefetchLayers)
                if (l.Wake is not null) wakes.Add(l.Wake);
        }
        foreach (var w in wakes) { try { w.Set(); } catch { /* 图层刚被重建/释放 */ } }
    }

    /// <summary>
    /// 单个视频图层的解码循环。每个解码器只被自己的 worker 在生命周期内调用 ReadFrame；
    /// 下一次 seek 由 tick 线程先把该层 Stop 置位并释放 Frames/Shown，再 join 本线程，之后才 Seek/Dispose 解码器。
    /// </summary>
    private void DecodeLayer(Layer layer)
    {
        while (!_dispose && !layer.Stop)
        {
            IVideoDecoder? dec = null;
            int count = 0;
            lock (_gate)
            {
                if (_dispose || layer.Stop) break;
                bool pending = _seeking || _seekGen != _appliedSeekGen || (EngineSessionState)_stateInt == EngineSessionState.Idle;
                if (!pending && !layer.Eos && layer.Decoder is not null && layer.Frames.Count < _capacity)
                {
                    dec = layer.Decoder;
                    count = layer.Frames.Count;
                }
            }
            if (dec is null)
            {
                try { layer.Wake?.WaitOne(10); } catch { break; }
                continue;
            }

            var sw = Stopwatch.GetTimestamp();
            bool diagRead = DiagOn && Interlocked.Increment(ref _diagReads) <= 400;
            if (diagRead) Diag("ps-read-begin", ("layer", layer.Key), ("n", _diagReads), ("count", count));
            VideoFrame? f;
            try
            {
                if (dec.Backend == "mf-hw") f = dec.ReadFrame();
                else { lock (_gpuSoftwareGate) f = dec.ReadFrame(); }
            }
            catch (Exception ex)
            {
                if (diagRead) Diag("ps-read-throw", ("layer", layer.Key), ("err", ex.Message));
                lock (_gate)
                {
                    if (!layer.Stop && !_dispose)
                    {
                        layer.Error = ex.Message;
                        layer.Eos = true;
                        LastError = ex.Message;
                    }
                }
                break;
            }
            double ms = (Stopwatch.GetTimestamp() - sw) * 1000.0 / Stopwatch.Frequency;
            if (diagRead) Diag("ps-read-end", ("layer", layer.Key), ("ms", ms.ToString("0.0")), ("f", f is not null), ("pts", f?.PtsUs ?? 0), ("arr", f?.ArraySize ?? 0), ("sub", f?.SubresourceIndex ?? 0));
            else if (DiagOn && ms > 15) Diag("ps-read-slow", ("layer", layer.Key), ("ms", ms.ToString("0.0")), ("frames", layer.Frames.Count), ("prefetch", layer.IsPrefetch));
            _decodeLatencyMs.Enqueue(ms);
            if (f is null)
            {
                lock (_gate) { if (!layer.Stop && !_seeking) layer.Eos = true; }
                continue;
            }

            bool abort;
            lock (_gate) abort = _dispose || layer.Stop || _seeking || _seekGen != _appliedSeekGen;
            if (abort)
            {
                f.Dispose();
                if (_dispose || layer.Stop) break;
                continue;
            }

            long timelineUs = MapFrameToTimeline(layer.Clip, f.PtsUs);
            long sessionUs = timelineUs - _snapshot.FromUs;
            if (timelineUs >= layer.Clip.EndUs || sessionUs >= _endSessionUs)
            {
                f.Dispose();
                lock (_gate) { if (!layer.Stop && !_seeking) layer.Eos = true; }
                continue;
            }
            if (timelineUs < layer.Clip.StartUs)
            {
                // 落在剪辑入点之前的帧（关键帧定位的余量）丢弃
                f.Dispose();
                continue;
            }
            // 两段式定位（M5/A5）：目标之前的帧由各层解码线程边解边处理，不阻塞 tick 线程。
            // 该层在缓冲阶段还没有画面时，第一帧（关键帧）先作为定位预览上屏；其余只丢并计数。
            long bufferTarget = layer.BufferTargetUs;
            long layerHalfUs = layer.FrameDurUs > 0 ? layer.FrameDurUs / 2 : 16_667;
            if (sessionUs < bufferTarget - layerHalfUs)
            {
                f.SessionPtsUs = sessionUs;
                f.DurationUs = layer.FrameDurUs;
                bool preview = false;
                double previewMs = 0;
                bool aborted = false;
                lock (_gate)
                {
                    if (_dispose || layer.Stop || _seeking || _seekGen != _appliedSeekGen) aborted = true;
                    else
                    {
                        if (_seekDecodeStartTicks == 0) _seekDecodeStartTicks = Stopwatch.GetTimestamp();
                        if (_seekDroppedFrames == 0) _seekFirstDropPtsUs = f.PtsUs;
                        Interlocked.Increment(ref _seekDroppedFrames);
                        _seekDropMs = (Stopwatch.GetTimestamp() - _seekDecodeStartTicks) * 1000.0 / Stopwatch.Frequency;
                        if ((EngineSessionState)_stateInt == EngineSessionState.Buffering && !_seeking && layer.Shown is null)
                        {
                            layer.Shown = f;
                            preview = true;
                            if (_seekPreviewPending)
                            {
                                _seekPreviewPending = false;
                                previewMs = (Stopwatch.GetTimestamp() - _seekStartTicks) * 1000.0 / Stopwatch.Frequency;
                            }
                        }
                    }
                }
                if (aborted)
                {
                    f.Dispose();
                    if (_dispose || layer.Stop) break;
                    continue;
                }
                if (preview)
                {
                    if (previewMs > 0) { lock (_seekPreviewMs) _seekPreviewMs.Add(previewMs); }
                    EmitScene(bufferTarget);
                }
                else f.Dispose();
                if (layer.IsPrefetch)
                {
                    // 预取层在到达缓冲目标前会从关键帧追到入点：按 30 fps 限速（比源帧率慢），
                    // 给正在播放的图层让出硬件解码时间；提前 3.8 s 安排，约需 2 s 追完 60 帧。
                    int sleepMs = (int)Math.Max(0, PrefetchPaceMs - ms);
                    if (sleepMs > 0)
                    {
                        try { Thread.Sleep(sleepMs); } catch { }
                    }
                }
                continue;
            }
            f.SessionPtsUs = sessionUs;
            f.DurationUs = layer.FrameDurUs;
            bool enqueued = false;
            lock (_gate)
            {
                if (!_dispose && !layer.Stop && !_seeking && _seekGen == _appliedSeekGen &&
                    (EngineSessionState)_stateInt != EngineSessionState.Idle && layer.Frames.Count < _capacity)
                {
                    layer.Frames.Add(f);
                    Interlocked.Increment(ref _decoded);
                    enqueued = true;
                }
            }
            if (!enqueued)
            {
                f.Dispose();
                if (_dispose || layer.Stop) break;
            }
        }
    }

    private static long MapFrameToTimeline(PlaybackClip clip, long sourcePtsUs)
    {
        double speed = clip.Speed <= 0 ? 1.0 : clip.Speed;
        double timeline = clip.StartUs + (sourcePtsUs - clip.SourceInUs) / speed;
        return (long)Math.Round(timeline);
    }

    // ---------------- tick thread ----------------

    private void TickLoop()
    {
        while (!_dispose)
        {
            try
            {
                Step();
            }
            catch (Exception ex)
            {
                LastError = ex.ToString();
            }
            // 混合同步：约 4 ms 一步（Thread.Sleep(1) 在低 timer resolution 下可能是 15 ms）
            long next = Stopwatch.GetTimestamp() + Stopwatch.Frequency * 4 / 1000;
            if (_tickTimer != IntPtr.Zero)
            {
                // 高精度定时器阻塞等到下一步（不再自旋烧 CPU）
                while (!_dispose)
                {
                    long left = next - Stopwatch.GetTimestamp();
                    if (left <= 0) break;
                    long due = Math.Max(1, left * 10_000_000L / Stopwatch.Frequency);
                    if (!SetWaitableTimer(_tickTimer, ref due, 0, IntPtr.Zero, IntPtr.Zero, false)) { Thread.Sleep(1); break; }
                    WaitForSingleObject(_tickTimer, 32);
                }
            }
            else
            {
                while (!_dispose)
                {
                    long left = next - Stopwatch.GetTimestamp();
                    if (left <= 0) break;
                    long leftUs = left * 1_000_000 / Stopwatch.Frequency;
                    if (leftUs > 1500) Thread.Sleep(0);
                    else Thread.SpinWait(400);
                }
            }
        }
    }

    private void Step()
    {
        // 1) 处理 seek 请求
        bool applySeek;
        lock (_gate) applySeek = _seekGen != _appliedSeekGen;
        if (applySeek) ApplySeek();

        EngineSessionState state = (EngineSessionState)_stateInt;
        bool want;
        lock (_gate) want = _wantPlaying;

        if (state == EngineSessionState.Playing && !want)
        {
            if (DiagOn) Diag("ps-pause", ("clock", _clock.PositionUs));
            _clock.Pause();
            _stateInt = (int)EngineSessionState.Paused;
            _lastPresentedTicks = 0; // 暂停/预热点：恢复后的第一帧不把暂停时长算成帧间隔或停顿
            // 暂停时就把下一段边界预热好：新 4K 硬解会话首次读帧会占住 GPU/驱动约 0.3–0.5s，
            // 放在暂停预热点里发生不会掉帧；播放中只在前瞻窗口内启动。
            MaybeSchedulePrefetch(_clock.PositionUs);
            return;
        }
        if (state == EngineSessionState.Paused && want)
        {
            if (DiagOn) Diag("ps-resume", ("clock", _clock.PositionUs));
            _clock.Resume();
            _stateInt = (int)EngineSessionState.Playing;
            state = EngineSessionState.Playing;
        }
        if (state == EngineSessionState.Buffering)
        {
            if (!IsBuffered()) { DiagBuffering(); return; }
            var target = _bufferTargetUs;
            _clock.Seek(target);
            BufferReadyMs = (Stopwatch.GetTimestamp() - _playStartTicks) * 1000.0 / Stopwatch.Frequency;
            if (want)
            {
                _clock.Start(target);
                _stateInt = (int)EngineSessionState.Playing;
                state = EngineSessionState.Playing;
                if (DiagOn) Diag("ps-play", ("target", target), ("bufferReadyMs", BufferReadyMs), ("clock", _clock.PositionUs));
            }
            else
            {
                _stateInt = (int)EngineSessionState.Paused;
                TickAt(target);
                _lastPresentedTicks = 0;
                return;
            }
        }
        if (state != EngineSessionState.Playing) return;

        long now = _clock.PositionUs;
        if (now >= _endSessionUs && _endSessionUs > 0)
        {
            if (DiagOn) Diag("ps-ended", ("now", now), ("end", _endSessionUs));
            _clock.Pause();
            _stateInt = (int)EngineSessionState.Ended;
            return;
        }
        TickAt(now);
    }

    private bool IsBuffered()
    {
        lock (_gate)
        {
            if (_layers.Count == 0) return true;
            foreach (var l in _layers)
                if (l.MirrorOf is null && !l.Eos && l.Frames.Count < _prebufferFrames) return false;
            return true;
        }
    }

    private long _diagBufferLastTicks;
    private long _diagReads;

    /// <summary>临时诊断（LITECUT_PB_DIAG）·多图层长缓冲：每 0.5 s 打一次各层队列/解码器/错误状态。</summary>
    private void DiagBuffering()
    {
        if (!DiagOn) return;
        long now = Stopwatch.GetTimestamp();
        if (now - _diagBufferLastTicks < Stopwatch.Frequency / 2) return;
        _diagBufferLastTicks = now;
        string detail;
        lock (_gate)
        {
            detail = string.Join("|", _layers.Select(l =>
                $"{l.Key}:{(l.Decoder is null ? "nodec" : "dec")}:{l.Frames.Count}:{(l.Eos ? "EOS" : "live")}:{(l.Shown is null ? 0 : 1)}:{(l.Error is null ? "" : l.Error.Replace('|', '/'))}"));
        }
        Diag("ps-buffering", ("target", _bufferTargetUs), ("layers", detail), ("decoded", Interlocked.Read(ref _decoded)),
            ("dropped", _seekDroppedFrames), ("seeking", _seeking), ("last", LastError ?? ""));
    }

    private void ApplySeek()
    {
        long target;
        lock (_gate)
        {
            _appliedSeekGen = _seekGen;
            target = _seekTargetUs;
            _seekDroppedFrames = 0;
            _seekFirstDropPtsUs = -1;
            _seekDecodeStartTicks = 0;
            _seekDropMs = 0;
        }
        if (DiagOn) Diag("ps-seek", ("target", target));
        StartLayerRebind(target, pendingSeek: true);
    }

    /// <summary>
    /// 停掉旧层的 worker、按目标位置重建图层并启动新 worker。用于两类场景：
    ///  · pendingSeek=true：用户/控制器发起的 seek（不变量：_appliedSeekGen 已更新）；
    ///  · pendingSeek=false：顺序播放跨过剪辑边界（时间线进入下一段或进入空隙），时钟先暂停，
    ///    等新层的预缓冲完成后由 Step 的 Buffering 分支从目标位置重新启动时钟。
    /// 重活（join worker、打开解码器）只在 tick 线程执行；_sceneEmitGate 只在改状态/清帧期间持有，
    /// join 前必须先释放，否则阻塞在 EmitScene 的旧 worker 无法退出。
    /// </summary>
    private void StartLayerRebind(long target, bool pendingSeek)
    {
        List<Layer> toJoin;
        List<Layer> prefetchToClear;
        lock (_sceneEmitGate)
        {
            lock (_gate)
            {
                _seeking = true;
                _stateInt = (int)EngineSessionState.Buffering;
                _bufferTargetUs = target;
                _seekDroppedFrames = 0;
                _seekFirstDropPtsUs = -1;
                _seekDecodeStartTicks = 0;
                _seekDropMs = 0;
                if (pendingSeek)
                {
                    _playStartTicks = _seekStartTicks;
                }
                else
                {
                    // 跨剪辑边界的缓冲重试：不计入用户 seek 延迟样本，但重新计时 Buffering 看门狗。
                    _playStartTicks = Stopwatch.GetTimestamp();
                    _seekStartTicks = _playStartTicks;
                    BufferReadyMs = null;
                    _seekLatencyPending = false;
                    _seekPreviewPending = false;
                    _lastPresentedTicks = 0;
                }
                toJoin = new List<Layer>();
                prefetchToClear = new List<Layer>(_prefetchLayers);
                _prefetchSetupGen++;
                _prefetchSetupBoundaryUs = -1;
                _prefetchSetupInFlight = false;
                // 先放掉队列与当前帧持有的解码缓冲：各层 worker 可能正卡在 ReadSample 等空闲输出缓冲。
                // 释放后才能 join 到正在 ReadFrame 的 worker；_sceneEmitGate 保证此刻没有预览上屏在引用 Shown。
                foreach (var l in _layers.Concat(_prefetchLayers))
                {
                    l.Stop = true;
                    if (l.Worker is not null) toJoin.Add(l);
                    foreach (var f in l.Frames) f.Dispose();
                    l.Frames.Clear();
                    if (l.MirrorOf is null) l.Shown?.Dispose();
                    l.Shown = null;
                    l.Eos = false;
                }
            }
        }
        _clock.Pause();
        // 所有旧 worker 已同时收到 Stop；先全部叫醒，再逐个 join（没有 worker 的图层无需 join）。
        foreach (var l in toJoin) { try { l.Wake?.Set(); } catch { } }
        foreach (var l in toJoin)
        {
            var w = l.Worker;
            l.Worker = null;
            try { if (w is not null && w != Thread.CurrentThread) w.Join(); } catch { }
        }
        // 预取层不参与 RebuildLayersLocked 的活跃层复用：join 后释放解码器和唤醒句柄。
        lock (_gate)
        {
            foreach (var l in prefetchToClear)
            {
                l.Decoder?.Dispose();
                l.Decoder = null;
                try { l.Wake?.Dispose(); } catch { }
                l.Wake = null;
            }
            _prefetchLayers.Clear();
            _prefetchBoundaryUs = -1;
            _prefetchFailedBoundaryUs = -1;
        }
        if (_dispose) { lock (_gate) _seeking = false; return; }
        try { RebuildLayersLocked(target); }
        catch (Exception ex) { LastError = ex.ToString(); }
        _scheduler.Reset();
        _lastPresentedTicks = 0;
        var toStart = new List<Layer>();
        lock (_gate)
        {
            if (!_dispose)
            {
                foreach (var l in _layers)
                {
                    if (l.Decoder is null) continue;
                    l.Stop = false;
                    l.Eos = false;
                    l.Wake ??= new AutoResetEvent(false);
                    l.Worker = new Thread(() => DecodeLayer(l)) { IsBackground = true, Name = "LiteCut.Playback.Decode." + l.Key };
                    toStart.Add(l);
                }
            }
            _seeking = false;
        }
        foreach (var l in toStart)
        {
            try { l.Worker?.Start(); }
            catch (Exception ex) { LastError = ex.ToString(); }
        }
    }

    /// <summary>
    /// 时间线上可见的视频剪辑与当前图层表是否一致。顺序播放越过剪辑 EndUs（或进入空隙 / 空隙结束进入下一段）后，
    /// 原来的图层只对应已经结束的旧剪辑，必须按当前时间点重建；否则 EmitScene 找不到新剪辑的帧，画面会一直停住/黑屏。
    /// </summary>
    private bool LayersCoverTimeline(long timelineUs)
    {
        lock (_gate)
        {
            int active = 0;
            foreach (var track in _snapshot.VideoTracks)
            {
                var clip = PlaybackSnapshot.ClipAt(track, timelineUs);
                if (!IsUsableVideo(clip)) continue;
                active++;
                bool found = false;
                for (int i = 0; i < _layers.Count; i++)
                {
                    var l = _layers[i];
                    if (l.Track.TrackId == track.TrackId && l.Clip.ClipId == clip!.ClipId)
                    {
                        found = true;
                        break;
                    }
                }
                if (!found) return false;
            }
            return _layers.Count == active;
        }
    }

    private void RebindAtBoundary(long timelineUs)
    {
        long target = timelineUs - _snapshot.FromUs;
        if (target < 0) target = 0;
        if (DiagOn) Diag("ps-boundary", ("tl", timelineUs), ("target", target));
        StartLayerRebind(target, pendingSeek: false);
    }

    private static bool IsUsableVideo(PlaybackClip? clip) =>
        clip is not null && !clip.IsText && !clip.IsImage && clip.IsOnline && !string.IsNullOrEmpty(clip.AssetPath);

    /// <summary>可共享一条解码流的条件：素材文件、源素材入点、序列上起止点、速度、帧率全部相同。</summary>
    private static (string Path, long StartUs, long EndUs, long SourceInUs, double Speed, int FpsNum, int FpsDen)
        DecodeGroupKey(PlaybackClip c) =>
        (c.AssetPath ?? "", c.StartUs, c.EndUs, c.SourceInUs, c.Speed, c.FpsNum, c.FpsDen);

    /// <summary>按 sessionUs 处可见的剪辑重建/保留各轨图层（tick 线程调；调用前旧 worker 已全部 join 退出）。</summary>
    private void RebuildLayersLocked(long targetSessionUs)
    {
        long timelineUs = _snapshot.FromUs + targetSessionUs;

        // 可见解码图层（按轨道叠放顺序）。同源同时间映射的多层（例如同一素材同时作多个 PiP/叠层）只需解码一路：
        // NVDEC 聚合能力在 4K60 多层时会卡在 ~275fps，4 路需要 240fps、5 路需要 300fps；共享后 leader 解码一次，
        // 兄弟层只镜像 leader 的 Shown（借用不持有），不另开解码器，也不占额外 NVDEC 会话。
        var visible = new List<PlaybackClip>();
        foreach (var track in _snapshot.VideoTracks)
        {
            var vc = PlaybackSnapshot.ClipAt(track, timelineUs);
            if (IsUsableVideo(vc)) visible.Add(vc!);
        }
        var groupKeys = new HashSet<(string, long, long, long, double, int, int)>();
        foreach (var vc in visible) groupKeys.Add(DecodeGroupKey(vc));

        // 混合解码（仅 ≥5 路不同源）：NVDEC 聚合能力不足以撑 5 路 60fps；把像素最多的一组 leader 改走 MF 软解
        // （4K60 H.264 单路单进程实测 71fps），硬解剩 ≤4 路。实测 4 路同源场景靠共享已够，不需要软解。
        // 可用 LITECUT_HYBRID_DECODE=0 关闭；DecoderOverride 优先（压测用）。
        PlaybackClip? softwareClip = null;
        if (DecoderOverride is null && _gpu.HasHardwareDecoder &&
            Environment.GetEnvironmentVariable("LITECUT_HYBRID_DECODE") != "0" && groupKeys.Count >= 5)
        {
            softwareClip = visible.OrderByDescending(c => (long)Math.Max(1, c.Width) * Math.Max(1, c.Height)).First();
        }

        // 先清空队列与当前帧。跟随层的 Shown 是向 leader 借的，不能 Dispose，否则和 leader 重复释放。
        lock (_gate)
        {
            foreach (var l in _layers)
            {
                foreach (var f in l.Frames) f.Dispose();
                l.Frames.Clear();
                if (l.MirrorOf is null) l.Shown?.Dispose();
                l.Shown = null;
                l.Eos = false;
                l.MirrorOf = null;
            }
        }

        // 第一遍：按轨道对齐图层对象（同一 ClipId 复用对象和已有解码器；不再可见的层移除）。
        foreach (var track in _snapshot.VideoTracks)
        {
            PlaybackClip? clip = PlaybackSnapshot.ClipAt(track, timelineUs);
            var existing = _layers.FirstOrDefault(l => l.Track.TrackId == track.TrackId);
            if (!IsUsableVideo(clip))
            {
                if (existing != null)
                {
                    existing.Decoder?.Dispose();
                    existing.Decoder = null;
                    try { existing.Wake?.Dispose(); } catch { }
                    existing.Wake = null;
                    _layers.Remove(existing);
                }
                continue;
            }
            var c = clip!;
            if (existing != null && existing.Clip.ClipId == c.ClipId)
            {
                existing.Clip = c;
                lock (_gate) { existing.Eos = false; existing.BufferTargetUs = targetSessionUs; }
                continue;
            }
            if (existing != null)
            {
                existing.Decoder?.Dispose();
                existing.Decoder = null;
                try { existing.Wake?.Dispose(); } catch { }
                existing.Wake = null;
                _layers.Remove(existing);
            }
            int fd = c.FpsDen > 0 ? c.FpsDen : 1;
            int fn = c.FpsNum > 0 ? c.FpsNum : _snapshot.FpsNum;
            var layer = new Layer
            {
                Key = track.TrackId,
                Track = track,
                Clip = c,
                FrameDurUs = (long)Math.Round(fd * 1_000_000.0 / Math.Max(1, fn)),
            };
            lock (_gate) _layers.Add(layer);
        }
        // 恢复“上层在前”的顺序：_layers[0] 是最顶层轨道；后续 leader 选择也按此顺序。
        lock (_gate) _layers.Sort((a, b) => b.Track.TrackIndex.CompareTo(a.Track.TrackIndex));
        lock (_gate)
        {
            foreach (var l in _layers) l.BufferTargetUs = targetSessionUs;
        }

        // 第二遍：按 DecodeGroupKey 分组，每组第一个轨道图层为 leader 并负责解码，其余只镜像。
        var leaders = new Dictionary<(string, long, long, long, double, int, int), Layer>();
        foreach (var layer in _layers.ToList())
        {
            var c = layer.Clip;
            var key = DecodeGroupKey(c);
            if (leaders.TryGetValue(key, out var leader))
            {
                layer.Decoder?.Dispose();
                layer.Decoder = null;
                layer.MirrorOf = leader;
                layer.RotationCwDegrees = leader.RotationCwDegrees;
                layer.Eos = false;
                continue;
            }
            leaders[key] = layer;
            layer.MirrorOf = null;
            long sourceUs = PlaybackSnapshot.TimelineUsToSourceUs(c, timelineUs);
            if (layer.Decoder != null)
            {
                // 同一剪辑：只用解码器定位
                try { layer.Decoder.Seek(sourceUs); }
                catch (Exception ex) { LastError = ex.ToString(); }
                lock (_gate) layer.Eos = false;
                continue;
            }
            IVideoDecoder? dec = null;
            try
            {
                dec = CreateDecoder(c, softwareClip is not null && softwareClip.ClipId == c.ClipId);
                dec.Seek(sourceUs);
            }
            catch (Exception ex)
            {
                LastError = ex.ToString();
                try { dec?.Dispose(); } catch { }
                continue;
            }
            int fn = dec!.FpsNum > 0 ? dec.FpsNum : c.FpsNum;
            int fd = dec.FpsNum > 0 ? dec.FpsDen : c.FpsDen;
            if (fn <= 0) { fn = _snapshot.FpsNum; fd = _snapshot.FpsDen; }
            if (fd <= 0) fd = 1;
            layer.Decoder = dec;
            layer.FrameDurUs = (long)Math.Round(fd * 1_000_000.0 / fn);
            layer.RotationCwDegrees = SourceRotationCw(c, dec);
            BackendSummary = dec.Backend;
            CodedWidth = dec.CodedWidth;
            CodedHeight = dec.CodedHeight;
            FpsNum = fn; FpsDen = fd;
        }
    }

    private IVideoDecoder CreateDecoder(PlaybackClip clip, bool preferSoftware = false)
    {
        switch (DecoderOverride)
        {
            case "mf-hw": return new MfVideoDecoder(_gpu, clip.AssetPath!, false);
            case "mf-sw": return new MfVideoDecoder(_gpu, clip.AssetPath!, true);
            case "ffmpeg":
                if (string.IsNullOrEmpty(_ffmpegPath)) throw new InvalidOperationException("没有配置 ffmpeg 路径");
                return new FfmpegPipeVideoDecoder(_gpu, clip.AssetPath!, _ffmpegPath);
        }
        if (_gpu.HasHardwareDecoder && !preferSoftware)
        {
            try { return new MfVideoDecoder(_gpu, clip.AssetPath!); }
            catch (Exception ex)
            {
                LastError = "MF 硬解打开失败，尝试 MF 软解: " + ex.Message;
                try { return new MfVideoDecoder(_gpu, clip.AssetPath!, true); }
                catch (Exception ex2)
                {
                    LastError = "MF 软解打开失败，尝试 FFmpeg fallback: " + ex2.Message;
                    if (string.IsNullOrEmpty(_ffmpegPath)) throw;
                }
            }
        }
        if (preferSoftware)
        {
            try { return new MfVideoDecoder(_gpu, clip.AssetPath!, true); }
            catch (Exception ex)
            {
                LastError = "混合解码：MF 软解打开失败，回退硬解: " + ex.Message;
                // 退回通用选择（硬解优先；硬解也失败再走 fallback）。
                if (_gpu.HasHardwareDecoder)
                {
                    try { return new MfVideoDecoder(_gpu, clip.AssetPath!); }
                    catch { }
                }
            }
        }
        if (string.IsNullOrEmpty(_ffmpegPath)) throw new InvalidOperationException("没有可用的硬解，也没有配置 ffmpeg fallback");
        return new FfmpegPipeVideoDecoder(_gpu, clip.AssetPath!, _ffmpegPath);
    }

    /// <summary>
    /// ffmpeg displaymatrix 口径（正角度 = 逆时针校正，autorotate 用 transpose=cclock）→ 顺时针角度（UV 旋转用）。
    /// </summary>
    internal static int NormalizeRotationCw(double displayRotationDeg)
    {
        if (double.IsNaN(displayRotationDeg) || double.IsInfinity(displayRotationDeg)) return 0;
        int ccw = (int)(Math.Round(displayRotationDeg / 90.0) * 90) % 360;
        if (ccw < 0) ccw += 360;
        return (360 - ccw) % 360;
    }

    /// <summary>M6：只有 MF 路径（解码帧未自动旋转、且不是 ffmpeg 转出的代理）需要由合成器补旋转。</summary>
    private static int SourceRotationCw(PlaybackClip clip, IVideoDecoder dec)
    {
        if (clip.IsProxy) return 0;
        if (dec.Backend == "ffmpeg-pipe") return 0;
        return NormalizeRotationCw(clip.RotationDeg);
    }

    private void TickAt(long nowUs)
    {
        // 与各层解码线程的“关键帧预览上屏”串行：否则预览事件可能正在读 layer.Shown，
        // 而 tick 线程消费队列时替换/释放了旧 Shown。
        long timelineUs = _snapshot.FromUs + nowUs;
        List<Layer>? removed = null;
        bool rebind = false;
        lock (_sceneEmitGate)
        {
            if (LayersCoverTimeline(timelineUs))
            {
                TickAtCore(nowUs);
            }
            else if (TryActivateBoundaryLocked(timelineUs, out var gone, out var added))
            {
                removed = gone;
                if (DiagOn)
                {
                    string detail;
                    lock (_gate) detail = string.Join("|", _layers.Select(l => l.Key + ":" + l.Frames.Count + ":" + (l.Decoder?.Backend ?? "none")));
                    Diag("ps-activate", ("tl", timelineUs), ("added", string.Join("|", added.Select(l => l.Clip.ClipId))),
                        ("removed", string.Join("|", gone.Select(l => l.Clip.ClipId))), ("layers", detail));
                }
                TickAtCore(nowUs);
            }
            else
            {
                rebind = true;
            }
        }
        // join 旧 worker 必须在释放 _sceneEmitGate 之后进行（worker 的预览上屏也要拿这把锁）。
        if (rebind)
        {
            RebindAtBoundary(timelineUs);
            MaybeSchedulePrefetch(timelineUs);
            return;
        }
        if (removed is { Count: > 0 })
        {
            foreach (var l in removed) { try { l.Wake?.Set(); } catch { } }
            foreach (var l in removed)
            {
                var w = l.Worker;
                l.Worker = null;
                try { if (w is not null && w != Thread.CurrentThread) w.Join(); } catch { }
                try { l.Decoder?.Dispose(); } catch { }
                l.Decoder = null;
                try { l.Wake?.Dispose(); } catch { }
                l.Wake = null;
            }
        }
        MaybeSchedulePrefetch(timelineUs);
    }

    /// <summary>
    /// 边界增量切换（调用方持有 _sceneEmitGate）：保留未受影响的活跃层（时钟、队列、当前帧都不动），
    /// 移除已不可见的层，并把下一段已预取且就绪的层转为活跃层。任何不确定情况都返回 false 让调用方走整套重绑。
    /// </summary>
    private bool TryActivateBoundaryLocked(long timelineUs, out List<Layer> removed, out List<Layer> added)
    {
        removed = new List<Layer>();
        added = new List<Layer>();
        var visible = new List<(PlaybackTrack Track, PlaybackClip Clip)>();
        foreach (var track in _snapshot.VideoTracks)
        {
            var clip = PlaybackSnapshot.ClipAt(track, timelineUs);
            if (IsUsableVideo(clip)) visible.Add((track, clip!));
        }

        lock (_gate)
        {
            foreach (var l in _layers)
            {
                bool still = false;
                foreach (var v in visible)
                    if (v.Track.TrackId == l.Track.TrackId && v.Clip.ClipId == l.Clip.ClipId) { still = true; break; }
                if (!still) removed.Add(l);
            }
            // 保留层的 leader 若正在退出，镜像层会悬空 → 整套重绑。
            foreach (var l in _layers)
            {
                if (removed.Contains(l)) continue;
                if (l.MirrorOf is not null && removed.Contains(l.MirrorOf)) return false;
            }
            var usedPrefetch = new List<Layer>();
            foreach (var v in visible)
            {
                bool kept = false;
                foreach (var l in _layers)
                    if (!removed.Contains(l) && l.Track.TrackId == v.Track.TrackId && l.Clip.ClipId == v.Clip.ClipId)
                    {
                        kept = true;
                        break;
                    }
                if (kept) continue;
                Layer? pf = null;
                foreach (var p in _prefetchLayers)
                    if (p.Track.TrackId == v.Track.TrackId && p.Clip.ClipId == v.Clip.ClipId) { pf = p; break; }
                if (pf is null || pf.Stop || pf.Worker is null || pf.Error is not null) return false;
                if (pf.Frames.Count < _prebufferFrames && !pf.Eos) return false;
                if (!usedPrefetch.Contains(pf)) usedPrefetch.Add(pf);
            }

            // 全部就绪：只动变化轨道。
            foreach (var l in removed)
            {
                l.Stop = true;
                foreach (var f in l.Frames) f.Dispose();
                l.Frames.Clear();
                if (l.MirrorOf is null) l.Shown?.Dispose();
                l.Shown = null;
                l.Eos = false;
                _layers.Remove(l);
                _scheduler.ResetLayer(l.Track.TrackId);
            }
            foreach (var pf in usedPrefetch)
            {
                _prefetchLayers.Remove(pf);
                _layers.Add(pf);
                added.Add(pf);
                _scheduler.ResetLayer(pf.Track.TrackId);
            }
            if (added.Count > 0)
            {
                _layers.Sort((a, b) => b.Track.TrackIndex.CompareTo(a.Track.TrackIndex));
                foreach (var l in added)
                {
                    var dec = l.Decoder;
                    if (dec is null) continue;
                    BackendSummary = dec.Backend;
                    CodedWidth = dec.CodedWidth;
                    CodedHeight = dec.CodedHeight;
                    int fn = dec.FpsNum > 0 ? dec.FpsNum : l.Clip.FpsNum;
                    int fd = dec.FpsNum > 0 ? dec.FpsDen : l.Clip.FpsDen;
                    if (fn > 0) { FpsNum = fn; FpsDen = fd > 0 ? fd : 1; }
                }
            }
            if (_prefetchLayers.Count == 0) _prefetchBoundaryUs = -1;
            return true;
        }
    }

    private long FindNextBoundary(long timelineUs)
    {
        long next = long.MaxValue;
        foreach (var track in _snapshot.VideoTracks)
            foreach (var c in track.Clips)
            {
                if (!IsUsableVideo(c)) continue;
                if (c.StartUs > timelineUs && c.StartUs < next) next = c.StartUs;
                if (c.EndUs > timelineUs && c.EndUs < next) next = c.EndUs;
            }
        if (next == long.MaxValue) return -1;
        long end = _snapshot.FromUs + _endSessionUs;
        return next <= end ? next : -1;
    }

    private Layer? TryCreatePrefetchLayer(PlaybackTrack track, PlaybackClip clip, long boundaryTimelineUs)
    {
        long targetSessionUs = boundaryTimelineUs - _snapshot.FromUs;
        long sourceUs = PlaybackSnapshot.TimelineUsToSourceUs(clip, boundaryTimelineUs);
        IVideoDecoder? dec = null;
        try
        {
            dec = CreateDecoder(clip);
            dec.Seek(sourceUs);
        }
        catch (Exception ex)
        {
            LastError = ex.ToString();
            try { dec?.Dispose(); } catch { }
            return null;
        }
        int fn = dec.FpsNum > 0 ? dec.FpsNum : clip.FpsNum;
        int fd = dec.FpsNum > 0 ? dec.FpsDen : clip.FpsDen;
        if (fn <= 0) { fn = _snapshot.FpsNum; fd = _snapshot.FpsDen; }
        if (fd <= 0) fd = 1;
        var layer = new Layer
        {
            Key = track.TrackId,
            Track = track,
            Clip = clip,
            Decoder = dec,
            FrameDurUs = (long)Math.Round(fd * 1_000_000.0 / fn),
            BufferTargetUs = targetSessionUs,
            IsPrefetch = true,
            RotationCwDegrees = SourceRotationCw(clip, dec),
            Wake = new AutoResetEvent(false),
        };
        layer.Worker = new Thread(() => DecodeLayer(layer)) { IsBackground = true, Name = "LiteCut.Playback.Prefetch." + layer.Key };
        return layer;
    }

    private void CancelPrefetch()
    {
        List<Layer> toJoin;
        lock (_gate)
        {
            toJoin = new List<Layer>(_prefetchLayers);
            foreach (var l in toJoin)
            {
                l.Stop = true;
                foreach (var f in l.Frames) f.Dispose();
                l.Frames.Clear();
                l.Shown?.Dispose();
                l.Shown = null;
            }
            _prefetchLayers.Clear();
            _prefetchBoundaryUs = -1;
            _prefetchFailedBoundaryUs = -1;
            _prefetchSetupGen++;
            _prefetchSetupBoundaryUs = -1;
            _prefetchSetupInFlight = false;
        }
        foreach (var l in toJoin) { try { l.Wake?.Set(); } catch { } }
        foreach (var l in toJoin)
        {
            var w = l.Worker;
            l.Worker = null;
            try { if (w is not null && w != Thread.CurrentThread) w.Join(); } catch { }
            try { l.Decoder?.Dispose(); } catch { }
            l.Decoder = null;
            try { l.Wake?.Dispose(); } catch { }
            l.Wake = null;
        }
    }

    /// <summary>
    /// 播放时提前 2.5 s 为下一道图层边界（叠加层进入/退出、顺序换段、空隙结束）打开将要进入的图层并预卷；
    /// 边界到达时若已就绪，由 TryActivateBoundaryLocked 增量接入，时钟不停、其他图层不受影响。
    /// </summary>
    private void MaybeSchedulePrefetch(long timelineUs)
    {
        if (_dispose) return;
        long boundary = FindNextBoundary(timelineUs);
        bool setupSame, setupAny, registered;
        lock (_gate)
        {
            if (_prefetchFailedBoundaryUs != boundary) _prefetchFailedBoundaryUs = -1;
            setupAny = _prefetchSetupInFlight;
            setupSame = _prefetchSetupInFlight && _prefetchSetupBoundaryUs == boundary;
            registered = _prefetchLayers.Count > 0;
        }
        if (boundary < 0)
        {
            if (registered || setupAny) CancelPrefetch();
            else lock (_gate) _prefetchBoundaryUs = -1;
            return;
        }
        if (setupSame) return;

        var incoming = new List<(PlaybackTrack Track, PlaybackClip Clip)>();
        lock (_gate)
        {
            foreach (var track in _snapshot.VideoTracks)
            {
                var clip = PlaybackSnapshot.ClipAt(track, boundary);
                if (!IsUsableVideo(clip)) continue;
                bool active = false;
                for (int i = 0; i < _layers.Count; i++)
                    if (_layers[i].Track.TrackId == track.TrackId && _layers[i].Clip.ClipId == clip!.ClipId) { active = true; break; }
                if (!active) incoming.Add((track, clip!));
            }
        }
        if (incoming.Count == 0)
        {
            if (registered || setupAny) CancelPrefetch();
            return;
        }
        bool paused = (EngineSessionState)_stateInt != EngineSessionState.Playing;
        long allowedLead = paused ? PrefetchPausedHorizonUs : PrefetchLeadUs;
        if (boundary - timelineUs > allowedLead)
        {
            bool keepRegistered, keepSetup;
            lock (_gate)
            {
                keepRegistered = _prefetchLayers.Count > 0 && _prefetchBoundaryUs == boundary;
                keepSetup = _prefetchSetupInFlight && _prefetchSetupBoundaryUs == boundary;
            }
            if (!keepRegistered && !keepSetup && (registered || setupAny)) CancelPrefetch();
            return;
        }
        lock (_gate)
        {
            if (_prefetchFailedBoundaryUs == boundary) return;
        }

        bool matches;
        lock (_gate)
        {
            matches = _prefetchLayers.Count == incoming.Count && _prefetchBoundaryUs == boundary;
            if (matches)
            {
                foreach (var v in incoming)
                {
                    bool found = false;
                    for (int i = 0; i < _prefetchLayers.Count; i++)
                        if (_prefetchLayers[i].Track.TrackId == v.Track.TrackId && _prefetchLayers[i].Clip.ClipId == v.Clip.ClipId)
                        {
                            found = true;
                            break;
                        }
                    if (!found) { matches = false; break; }
                }
            }
        }
        if (matches) return;

        // 若有一组旧预取（或旧的后台 setup）不匹配当前边界，先作废。
        if (registered || setupAny) CancelPrefetch();

        // 解码器打开 + Seek 可能耗时几十到几百毫秒，必须离开 tick 线程；否则预取本身会造成画面停顿。
        var copy = incoming.ToList();
        lock (_gate)
        {
            if (_dispose || _seeking) return;
            _prefetchSetupGen++;
            long gen = _prefetchSetupGen;
            _prefetchSetupBoundaryUs = boundary;
            _prefetchSetupInFlight = true;
            _prefetchBoundaryUs = boundary;
            var th = new Thread(() => SetupPrefetch(copy, boundary, gen))
            {
                IsBackground = true,
                Name = "LiteCut.Playback.PrefetchSetup",
            };
            _prefetchSetupThread = th;
            try { th.Start(); }
            catch (Exception ex)
            {
                LastError = ex.ToString();
                _prefetchSetupInFlight = false;
                _prefetchSetupBoundaryUs = -1;
                _prefetchBoundaryUs = -1;
                _prefetchSetupThread = null;
                _prefetchFailedBoundaryUs = boundary;
            }
        }
    }

    private void SetupPrefetch(List<(PlaybackTrack Track, PlaybackClip Clip)> incoming, long boundary, long gen)
    {
        var created = new List<Layer>();
        bool failed = false;
        foreach (var v in incoming)
        {
            bool current;
            lock (_gate) current = gen == _prefetchSetupGen && !_dispose && !_seeking && _seekGen == _appliedSeekGen;
            if (!current) { failed = true; break; }
            var pf = TryCreatePrefetchLayer(v.Track, v.Clip, boundary);
            if (pf is null) { failed = true; break; }
            created.Add(pf);
        }

        bool discard = failed;
        bool discardLate = false;
        lock (_gate)
        {
            if (gen != _prefetchSetupGen || _dispose || _seeking || _seekGen != _appliedSeekGen)
            {
                discardLate = true;
            }
            else if (!failed)
            {
                _prefetchSetupInFlight = false;
                _prefetchSetupBoundaryUs = -1;
                _prefetchBoundaryUs = boundary;
                foreach (var l in created)
                {
                    _prefetchLayers.Add(l);
                    try { l.Worker!.Start(); }
                    catch (Exception ex)
                    {
                        l.Worker = null;
                        l.Error = ex.Message;
                        LastError = ex.ToString();
                    }
                }
            }
            else
            {
                _prefetchSetupInFlight = false;
                _prefetchSetupBoundaryUs = -1;
                _prefetchFailedBoundaryUs = boundary;
                if (_prefetchLayers.Count == 0) _prefetchBoundaryUs = -1;
            }
        }

        if (discard || discardLate)
        {
            foreach (var l in created)
            {
                l.Stop = true;
                try { l.Decoder?.Dispose(); } catch { }
                l.Decoder = null;
                try { l.Wake?.Dispose(); } catch { }
                l.Wake = null;
            }
        }

        if (!discard && !discardLate && DiagOn)
            Diag("ps-prefetch", ("tl", boundary), ("clips", string.Join("|", created.Select(l => l.Clip.ClipId))));
        lock (_gate)
        {
            if (ReferenceEquals(_prefetchSetupThread, Thread.CurrentThread)) _prefetchSetupThread = null;
        }
    }

    private void TickAtCore(long nowUs)
    {
        long halfFrameUs = (long)(_snapshot.SequenceFrameDurationUs / 2.0);
        if (halfFrameUs <= 0) halfFrameUs = 16_667;
        List<SchedulerLayerInput> inputs;
        long baseSessionUs = _snapshot.FromUs;
        lock (_gate)
        {
            inputs = new List<SchedulerLayerInput>(_layers.Count);
            foreach (var l in _layers)
            {
                if (l.MirrorOf is not null) continue;
                var stamps = new FrameStamp[l.Frames.Count];
                for (int i = 0; i < stamps.Length; i++)
                    stamps[i] = new FrameStamp(l.Frames[i].SessionPtsUs, l.Frames[i].DurationUs > 0 ? l.Frames[i].DurationUs : l.FrameDurUs);
                // 候选容差取该层素材自己的半个展示帧（60 fps 素材配 30 fps 序列时不能拿序列的半帧 16.7 ms 提前切帧）。
                long layerHalf = l.FrameDurUs > 0 ? l.FrameDurUs / 2 : 0;
                inputs.Add(new SchedulerLayerInput { LayerKey = l.Key, Queue = stamps, HalfFrameUs = layerHalf > 0 ? layerHalf : halfFrameUs });
            }
        }
        if (inputs.Count == 0)
        {
            EmitScene(nowUs);
            return;
        }
        SchedulerTick tick = _scheduler.Tick(nowUs, inputs);
        double seekMs = -1;
        PlaybackClip? topClip = null;
        VideoFrame? topFrame = null;
        bool consumedAny = false;
        lock (_gate)
        {
            foreach (var r in tick.Layers)
            {
                var layer = _layers.FirstOrDefault(l => l.Key == r.LayerKey);
                if (layer is null) continue;
                VideoFrame? candidate = null;
                int consume = Math.Min(r.ConsumeCount, layer.Frames.Count);
                if (consume > 0) consumedAny = true;
                for (int i = 0; i < consume; i++)
                {
                    var f = layer.Frames[0];
                    layer.Frames.RemoveAt(0);
                    if (r.HasCandidate && i == r.CandidateIndex) candidate = f;
                    else f.Dispose();
                }
                if (r.HasCandidate && candidate != null)
                {
                    if (r.FrameChanged)
                    {
                        layer.Shown?.Dispose();
                        layer.Shown = candidate;
                        int mirrorCount = 0;
                        foreach (var m in _layers)
                        {
                            if (!ReferenceEquals(m.MirrorOf, layer)) continue;
                            // 跟随层只借用 leader 的帧：这里替换指针，不 Dispose（帧归 leader 所有）。
                            m.Shown = candidate;
                            mirrorCount++;
                            if (ReferenceEquals(m, _layers[0])) { topClip = m.Clip; topFrame = candidate; }
                        }
                        if (ReferenceEquals(layer, _layers[0])) { topClip = layer.Clip; topFrame = candidate; }
                        Interlocked.Increment(ref _presented);
                        if (mirrorCount > 0) Interlocked.Add(ref _presented, mirrorCount);
                        long nowTicks = Stopwatch.GetTimestamp();
                        if (_lastPresentedTicks != 0)
                        {
                            long gapUs = (nowTicks - _lastPresentedTicks) * 1_000_000 / Stopwatch.Frequency;
                            Interlocked.Increment(ref _gapCount);
                            long prevMax;
                            while (gapUs > (prevMax = Interlocked.Read(ref _maxGapUs)) &&
                                   Interlocked.CompareExchange(ref _maxGapUs, gapUs, prevMax) != prevMax) { }
                            long frameDurUs = layer.FrameDurUs > 0 ? layer.FrameDurUs : 16667;
                            if (gapUs * 2 > frameDurUs * 3)
                            {
                                Interlocked.Increment(ref _stallCount);
                                Interlocked.Add(ref _stallTotalUs, gapUs - frameDurUs);
                            }
                        }
                        _lastPresentedTicks = nowTicks;
                        double lagMs = (nowUs - candidate.SessionPtsUs) / 1000.0;
                        _presentLagMs.Add(lagMs);
                        Interlocked.Exchange(ref _lastPresentLagUs, nowUs - candidate.SessionPtsUs);
                        if (!_firstFrameReported)
                        {
                            _firstFrameReported = true;
                            FirstFrameMs = (Stopwatch.GetTimestamp() - _playStartTicks) * 1000.0 / Stopwatch.Frequency;
                        }
                        if (_seekLatencyPending)
                        {
                            _seekLatencyPending = false;
                            seekMs = (Stopwatch.GetTimestamp() - _seekStartTicks) * 1000.0 / Stopwatch.Frequency;
                            _seekLatencyMs.Add(seekMs);
                        }
                    }
                    else candidate.Dispose();
                }
                Interlocked.Add(ref _droppedPolicy, r.DroppedCount);
                Interlocked.Add(ref _superseded, r.SupersededCount);
            }
        }
        // 消费释放了队列槽位：立刻叫醒各层解码线程补帧。
        if (consumedAny) WakeAllDecoders();
        // 迟到段数（与 PlaybackScheduler.LateTotal 定义一致：每个图层连续无候选的一段计 1）。
        // 正常播放时两帧之间“保持上一画面”的等待也属于一段，它不代表卡顿；真正的卡顿看帧间隔（bench 里测）。
        Interlocked.Add(ref _lateTotal, tick.Layers.Count(r => r.Late && r.LateStreak == 1));
        if (seekMs >= 0) SeekPresented?.Invoke(seekMs);
        if (topFrame != null && topClip != null)
        {
            lock (_gpuSoftwareGate)
            {
                try { FramePresented?.Invoke(topClip, topFrame); }
                catch (Exception ex) { LastError = "FramePresented: " + ex.Message; }
            }
        }
        EmitScene(nowUs);
    }

    /// <summary>把当前可见图层（含图片/文字/所有视频层）做成 PlaybackScene；内容指纹没变就不触发。</summary>
    private void EmitScene(long nowUs)
    {
        // 多图层并发缓冲时各层 worker 都可能发出首帧定位预览，ScenePresented 的合成器/上屏不是线程安全的，必须串行。
        lock (_sceneEmitGate) EmitSceneCore(nowUs);
    }

    private void EmitSceneCore(long nowUs)
    {
        if (ScenePresented is null) return;
        long timelineUs = _snapshot.FromUs + nowUs;
        var visible = _snapshot.VisibleClipsAt(timelineUs);
        PlaybackScene scene;
        lock (_gate)
        {
            long sig = 1469598103934665603L;
            var layers = new List<SceneLayer>(visible.Count);
            for (int vi = 0; vi < visible.Count; vi++)
            {
                var clip = visible[vi];
                VideoFrame? frame = null;
                int rotationCw = 0;
                if (!clip.IsText && !clip.IsImage)
                {
                    for (int i = 0; i < _layers.Count; i++)
                        if (_layers[i].Clip.ClipId == clip.ClipId)
                        {
                            frame = _layers[i].Shown;
                            rotationCw = _layers[i].RotationCwDegrees;
                            break;
                        }
                }
                layers.Add(new SceneLayer { Clip = clip, Frame = frame, RotationCwDegrees = rotationCw });
                unchecked
                {
                    sig = sig * 1099511628211L ^ (long)StringComparer.Ordinal.GetHashCode(clip.ClipId);
                    sig = sig * 1099511628211L ^ (frame is null ? 0 : System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(frame));
                }
            }
            if (_hasSceneSig && sig == _lastSceneSig) return;
            _lastSceneSig = sig; _hasSceneSig = true;
            scene = new PlaybackScene
            {
                Layers = layers,
                SequenceWidth = _snapshot.SequenceWidth,
                SequenceHeight = _snapshot.SequenceHeight,
                TimelineUs = timelineUs,
                Signature = sig,
            };
        }
        // 事件在锁外触发：Present 会切到 UI 线程（EnsureSizeOnUi），锁内触发可能死锁。
        if (DiagOn) Diag("ps-emit-begin", ("tl", timelineUs), ("layers", scene.Layers.Count));
        lock (_gpuSoftwareGate)
        {
            try { ScenePresented?.Invoke(scene); }
            catch (Exception ex) { LastError = "ScenePresented: " + ex.Message; }
        }
        if (DiagOn) Diag("ps-emit-end", ("tl", timelineUs));
    }

    // ---------------- dispose ----------------

    public void Dispose()
    {
        if (_dispose) return;
        _dispose = true;
        // 先给所有图层置 Stop，并放掉队列/当前帧持有的解码缓冲：worker 可能正卡在 ReadSample 等输出缓冲。
        // 不停掉 worker 就 Dispose 解码器会让 ReadSample 访问已释放的 COM 对象，所以下面必须 join。
        var toSignal = new List<Layer>();
        try
        {
            lock (_gate)
            {
                _wantPlaying = false;
                _prefetchSetupGen++;
                _prefetchSetupBoundaryUs = -1;
                _prefetchSetupInFlight = false;
                foreach (var l in _layers.Concat(_prefetchLayers))
                {
                    l.Stop = true;
                    if (l.Worker is not null) toSignal.Add(l);
                    foreach (var f in l.Frames) f.Dispose();
                    l.Frames.Clear();
                    if (l.MirrorOf is null) l.Shown?.Dispose();
                    l.Shown = null;
                }
            }
        }
        catch { }
        foreach (var l in toSignal) { try { l.Wake?.Set(); } catch { } }
        try { if (Thread.CurrentThread != _tickThread) _tickThread.Join(1500); } catch { }
        Thread? setupThread;
        lock (_gate) setupThread = _prefetchSetupThread;
        if (setupThread is not null && setupThread != Thread.CurrentThread)
        {
            try { setupThread.Join(); } catch { }
        }
        // tick 线程停下后不会再创建新 worker：重新取一次清单，逐个 join（join 前再 Set 一次防止漏叫醒）。
        List<Layer> all;
        lock (_gate)
        {
            all = new List<Layer>(_layers);
            all.AddRange(_prefetchLayers);
        }
        foreach (var l in all) { try { l.Wake?.Set(); } catch { } }
        foreach (var l in all)
        {
            var w = l.Worker;
            if (w is not null && w != Thread.CurrentThread)
            {
                try { w.Join(); } catch { }
            }
            l.Worker = null;
        }
        try { if (_tickTimer != IntPtr.Zero) { CloseHandle(_tickTimer); _tickTimer = IntPtr.Zero; } } catch { }
        lock (_gate)
        {
            foreach (var l in _layers.Concat(_prefetchLayers))
            {
                foreach (var f in l.Frames) f.Dispose();
                l.Frames.Clear();
                if (l.MirrorOf is null) l.Shown?.Dispose();
                l.Shown = null;
                l.Decoder?.Dispose();
                l.Decoder = null;
                try { l.Wake?.Dispose(); } catch { }
                l.Wake = null;
            }
            _layers.Clear();
            _prefetchLayers.Clear();
            _prefetchBoundaryUs = -1;
            _prefetchFailedBoundaryUs = -1;
        }
    }
}
