using System.Diagnostics;
using System.Windows.Media;
using System.Windows.Threading;
using LiteCut.App.Playback.Engine;
using LiteCut.Core.Config;
using LiteCut.Core.Media;
using LiteCut.Core.Model;
using LiteCut.Core.Playback;
using LiteCut.Media;

namespace LiteCut.Playback;

public enum PlaybackState
{
    Stopped,
    Starting,
    Playing,
    Ended,
    Error
}

/// <summary>序列播放：音频为主时钟，播放头按真实时间推进；空格/按钮共用。</summary>
public sealed class PlaybackController : IDisposable
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(33) };
    private readonly Stopwatch _clock = new();
    private ProjectDocument? _document;
    private string _ffmpeg = "";
    private Preferences? _prefs;
    private string? _proxiesDir;
    private AudioPlayer? _audio;
    private long _endUs;
    private long _startUs;
    private long _positionUs;
    private double _lastPeak;
    private long _lastAudioPos;
    private string _lastAudioError = "";

    // ---- M3 原生播放引擎（MF 解码 + D3D11 合成 + D3DImage 展示）----
    private GpuDevice? _gpu;
    private IScenePresenter? _presenter;
    private D3DImagePresenter? _d3dPresenter;
    private WriteableBitmapPresenter? _softPresenter;
    private volatile bool _usingSoftPresenter;
    private GpuCompositor? _compositor;
    private SceneCompositor? _sceneCompositor;
    private PlaybackSession? _engine;
    private PlaybackSnapshot? _snapshot;
    private Action<PlaybackClip, VideoFrame>? _frameHandler;
    private Action<PlaybackScene>? _sceneHandler;
    private bool _nativeRequested;
    private bool _nativeFailed;
    private string _nativeError = "";
    private string? _nativeClipId;
    private AudioPipe? _nativePipe;
    private WasapiAudioClock? _nativeClock;
    private long _nativeSessionFromUs;
    private long _nativeRequestedFromUs;
    // 暂停态 scrub 复用同一会话时只移动了画面/时钟（PlaybackSession.Seek），AudioPipe 的混音仍从
    // 建会话时的 fromUs 顺序输出。一旦挪过位置，这个会话的音频就不再对齐：按播放/预热必须整段重建。
    private bool _nativePausedAudioStale;
    private volatile bool _nativePresentFailed;
    private long _nativeStateSinceTicks;
    private long _nativeProgressSeen = -1;
    private PlaybackState _nativeLastMapped;
    private long _statsLastTicks;
    private long _nativeBufferingWatchdogMs = 4000;
    private static bool DiagOn => Environment.GetEnvironmentVariable("LITECUT_PB_DIAG") is { Length: > 0 };
    private long _diagLastTicks;

    // 诊断：环境变量 LITECUT_TRACE_PRESENT=<文件路径> 时，把每次上屏帧的 PTS / 时刻写成 CSV（仅排查用）
    private static readonly object _traceLock = new();
    private static readonly long _traceOriginTicks = Stopwatch.GetTimestamp();
    private static System.IO.StreamWriter? _traceWriter;
    private static bool _traceInit;
    private static bool _traceFailed;

    private static void TraceLine(string line)
    {
        if (!_traceInit && !_traceFailed)
        {
            _traceInit = true;
            try
            {
                var path = Environment.GetEnvironmentVariable("LITECUT_TRACE_PRESENT");
                if (!string.IsNullOrEmpty(path))
                {
                    _traceWriter = new System.IO.StreamWriter(path, append: false) { AutoFlush = true };
                    _traceWriter.WriteLine("t_ms,pos_us,frame_session_us,frame_src_pts_us,w,h,clip,sub,sig,present_lag_us");
                }
            }
            catch { _traceFailed = true; }
        }
        var writer = _traceWriter;
        if (writer is null) return;
        lock (_traceLock) { try { writer.WriteLine(line); } catch { } }
    }

    public PlaybackController()
    {
        _timer.Tick += OnTick;
    }

    public PlaybackState State { get; private set; } = PlaybackState.Stopped;

    public long PositionUs
    {
        get => _positionUs;
        private set
        {
            if (value == _positionUs) return;
            _positionUs = value;
            PositionChanged?.Invoke();
        }
    }

    public event Action? PositionChanged;

    public event Action? StateChanged;

    public bool IsActive => State is PlaybackState.Starting or PlaybackState.Playing;

    public string? AudioError { get; private set; }

    public bool AudioStarted => _audio is not null || (_nativePipe is not null && _engine is not null);

    /// <summary>本次播放投喂 PCM 的峰值（0..1）；用于日志自证不是静音流。</summary>
    public double AudioPeak => _audio?.Peak ?? _nativePipe?.Peak ?? _lastPeak;

    /// <summary>音频设备自打开起已播放的时长（微秒）；用于播放停止日志。</summary>
    public long AudioPositionUs => _audio?.PositionUs ?? (_engine is not null ? _engine.ClockPositionUs : _lastAudioPos);

    public string AudioLastError
    {
        get
        {
            if (_audio is not null) return _audio.LastError;
            if (_nativeClock is not null && _nativeClock.LastError.Length > 0) return _nativeClock.LastError;
            if (_nativePipe is not null && _nativePipe.LastError.Length > 0) return _nativePipe.LastError;
            return _lastAudioError;
        }
    }

    // ---------------- 原生引擎的对外状态（MainWindow 读） ----------------

    /// <summary>尝试过挂原生引擎（环境变量 LITECUT_PLAYBACK_ENGINE=legacy 时为 false）。</summary>
    public bool NativeRequested => _nativeRequested;
    /// <summary>原生引擎当前是否负责本次播放的画面（失败/未挂载时为 false，走旧的帧泵）。</summary>
    public bool UseNativePreview => _engine is not null && _presenter is not null && !_nativeFailed;
    /// <summary>原生引擎输出的 D3DImage（UI 线程使用）。</summary>
    public ImageSource? NativeImage => _presenter?.Image;
    /// <summary>最近一次由原生引擎上屏的顶层剪辑 id；尚未出帧时为 null。</summary>
    public string? NativeClipId => UseNativePreview ? Volatile.Read(ref _nativeClipId) : null;
    public string NativeError => _nativeError;
    /// <summary>诊断用：最近一次原生会话的统计摘要（写进播放日志）。</summary>
    public string NativeSummary
    {
        get
        {
            var eng = _engine;
            if (eng is null) return "inactive";
            return $"backend={eng.BackendSummary} clock={eng.ClockKind} audio={(_nativePipe is null ? "none" : _nativePipe.IsSilence ? "silence" : "mix")} underrunFrames={_nativeClock?.UnderrunFrames ?? 0} decoded={eng.DecodedFrames} presented={eng.PresentedFrames} dropped={eng.DroppedPolicy} superseded={eng.Superseded} " +
                   $"peak={(_nativePipe?.Peak ?? 0):0.000} " +
                   $"firstFrameMs={eng.FirstFrameMs?.ToString("0.0") ?? "-"} bufferMs={eng.BufferReadyMs?.ToString("0.0") ?? "-"} stalls={eng.StallCount} maxGapMs={eng.MaxGapMs:0.0} " +
                   $"blits={_compositor?.BlittedFrames ?? 0} vpBuilds={_compositor?.ProcessorBuilds ?? 0} lastBlitMs={_compositor?.LastBlitMs ?? 0:0.00} lastSyncMs={_compositor?.LastSyncMs ?? 0:0.00} " +
                   $"sceneBlits={_sceneCompositor?.BlittedFrames ?? 0} sceneLayers={_sceneCompositor?.LayersDrawn ?? 0} sceneSyncMs={_sceneCompositor?.LastSyncMs ?? 0:0.00} " +
                   $"presented9={_presenter?.PresentedFrames ?? 0} err={eng.LastError ?? ""}";
        }
    }

    /// <summary>
    /// 在 UI 线程挂载原生展示链（D3D11 设备 + D3DImage 展示器）。失败只记日志并返回 false：
    /// 之后的播放自动走旧的 FFmpeg 帧泵。环境变量 LITECUT_PLAYBACK_ENGINE=legacy 强制旧路径。
    /// </summary>
    public bool AttachNative(IntPtr hwnd)
    {
        if (string.Equals(Environment.GetEnvironmentVariable("LITECUT_PLAYBACK_ENGINE"), "legacy", StringComparison.OrdinalIgnoreCase))
            return false;
        if (_nativeRequested && !_nativeFailed) return true;
        try
        {
            _gpu = GpuDevice.Create();
            _compositor = new GpuCompositor(_gpu);
            _sceneCompositor = new SceneCompositor(_gpu);
            _frameHandler = OnEngineFrame;
            _softPresenter = new WriteableBitmapPresenter(_gpu);
            string forced = Environment.GetEnvironmentVariable("LITECUT_PRESENT") ?? "";
            if (string.Equals(forced, "wbm", StringComparison.OrdinalIgnoreCase))
            {
                _presenter = _softPresenter;
                _usingSoftPresenter = true;
                LiteCut.App.App.Log.Info("native-presenter-forced", ("to", "writeable-bitmap"));
            }
            else
            {
                try
                {
                    var d3d = new D3DImagePresenter(_gpu, hwnd);
                    _d3dPresenter = d3d;
                    d3d.FrontBufferAvailableChanged += OnFrontBufferAvailableChanged;
                    _presenter = d3d;
                }
                catch (Exception ex)
                {
                    _d3dPresenter = null;
                    _presenter = _softPresenter;
                    _usingSoftPresenter = true;
                    LiteCut.App.App.Log.Warn("native-presenter-fallback", ("to", "writeable-bitmap"), ("reason", "d3dimage: " + ex.Message));
                }
            }
            _nativeRequested = true;
            _nativeFailed = false;
            _nativeError = "";
            LiteCut.App.App.Log.Info("native-engine-attached", ("adapter", _gpu.AdapterName), ("present", _presenter.PresentVariant), ("hwDecode", _gpu.HasHardwareDecoder));
            return true;
        }
        catch (Exception ex)
        {
            _nativeFailed = true;
            _nativeError = "attach: " + ex.Message;
            LiteCut.App.App.Log.Warn("native-engine-attach-failed", ("error", ex.Message));
            ReleaseNativeObjects();
            return false;
        }
    }

    /// <summary>M6：D3DImage 前缓冲不可用（锁屏/RDP 切换等）时切到软件拷贝呈现，恢复后切回 D3DImage。UI 线程触发。</summary>
    private void OnFrontBufferAvailableChanged(bool available)
    {
        if (_nativeFailed) return;
        if (!available)
        {
            if (!_usingSoftPresenter && _softPresenter is not null)
            {
                _presenter = _softPresenter;
                _usingSoftPresenter = true;
                LiteCut.App.App.Log.Warn("native-presenter-switch", ("to", "writeable-bitmap"), ("reason", "front-buffer-unavailable"));
            }
        }
        else if (_usingSoftPresenter && _d3dPresenter is not null)
        {
            _presenter = _d3dPresenter;
            _usingSoftPresenter = false;
            LiteCut.App.App.Log.Info("native-presenter-switch", ("to", "d3dimage"), ("reason", "front-buffer-restored"));
        }
    }

    public void Configure(ProjectDocument document, string ffmpeg, Preferences? prefs = null, string? proxiesDir = null)
    {
        Stop();
        _document = document;
        _ffmpeg = ffmpeg;
        _prefs = prefs;
        _proxiesDir = proxiesDir;
    }

    public void Toggle(long playheadUs)
    {
        if (IsActive) Pause();
        else Play(playheadUs);
    }

    public void Play(long fromUs)
    {
        if (_document is null) return;
        var end = _document.Tracks.SelectMany(t => t.Clips).Select(c => c.End).DefaultIfEmpty(0).Max();
        if (end <= 0) return;
        if (fromUs >= end) fromUs = 0;

        DisposeAudio();
        _startUs = fromUs;
        _endUs = end;
        PositionUs = fromUs;
        _statsLastTicks = 0;

        bool native = _nativeRequested && !_nativeFailed && _gpu is not null && _presenter is not null && _compositor is not null;
        if (native)
        {
            // 原生引擎接管声音（WASAPI 音频主时钟 + AudioPipe 混音）；只有原生没起来时才回旧 AudioPlayer。
            AudioError = null;
            State = PlaybackState.Starting;
            _clock.Restart();
            _timer.Start();
            try { StartOrResumeNative(fromUs, end); }
            catch (Exception ex) { FailNative("start", ex); }
            if (_engine is null)
            {
                _audio = AudioPlayer.TryStart(_document, fromUs, _ffmpeg, out var fallbackError);
                AudioError = fallbackError;
                if (fallbackError is not null && fallbackError != "ffmpeg-missing") State = PlaybackState.Error;
            }
            StateChanged?.Invoke();
            return;
        }

        _audio = AudioPlayer.TryStart(_document, fromUs, _ffmpeg, out var error);
        AudioError = error;
        if (error is not null && error != "ffmpeg-missing")
        {
            State = PlaybackState.Error;
        }
        else
        {
            State = PlaybackState.Starting;
        }
        _clock.Restart();
        _timer.Start();
        StateChanged?.Invoke();
    }

    public void Pause()
    {
        if (!IsActive) return;
        _timer.Stop();
        _clock.Stop();
        DisposeAudio();
        if (_engine is not null)
        {
            try { _engine.Pause(); } catch { /* ignore */ }
        }
        if (State != PlaybackState.Stopped)
        {
            State = PlaybackState.Stopped;
            StateChanged?.Invoke();
        }
    }

    public void Stop()
    {
        _timer.Stop();
        _clock.Stop();
        DisposeAudio();
        DisposeEngine();
        if (State != PlaybackState.Stopped)
        {
            State = PlaybackState.Stopped;
            StateChanged?.Invoke();
        }
    }

    public void Seek(long us)
    {
        if (_document is null) return;
        if (!IsActive)
        {
            PositionUs = Math.Max(0, us);
            return;
        }
        Play(us);
    }

    /// <summary>M6：暂停后会话还在（解码器/队列/合成纹理都热着），可继续用它出静帧。</summary>
    public bool HasPausedScene => _engine is not null && _presenter is not null && !_nativeFailed;

    /// <summary>
    /// M6 §3.4：停播超时（30 s 空闲）释放预热会话：解码器、队列、音频预缓冲、波形/时钟一并释放（省内存与显存）；
    /// 保留 GPU 设备与呈现器，下一次 Play 会在原位置重建原生会话。返回 true 表示确实释放了会话。
    /// </summary>
    public bool ReleaseIdle()
    {
        if (IsActive || _engine is null) return false;
        DisposeEngine();
        return true;
    }

    /// <summary>
    /// M6 scrub 引擎化：暂停态把会话 seek 到目标位置，由同一套场景合成出静帧（与播放同源）。
    /// 返回 false＝该位置超出当前会话范围或引擎不在，调用方回退旧的逐层静帧路径。
    /// </summary>
    public bool SeekPausedStill(long us)
    {
        if (_engine is not { } eng || _presenter is null || _nativeFailed || _snapshot is null) return false;
        if (eng.State is EngineSessionState.Ended or EngineSessionState.Idle) return false;
        if (us < _snapshot.FromUs || us >= _endUs) return false;
        if (_nativePresentFailed) return false;
        long cur = _snapshot.FromUs + Math.Max(0, eng.ClockPositionUs);
        PositionUs = Math.Max(0, us);
        try
        {
            eng.Seek(us - _snapshot.FromUs);
            if (Math.Abs(us - cur) >= 1_000) _nativePausedAudioStale = true;
            return true;
        }
        catch { return false; }
    }

    private void OnTick(object? sender, EventArgs e)
    {
        if (_document is null) return;
        if (_engine is not null)
        {
            UpdateFromEngine(_engine);
            return;
        }
        if (State == PlaybackState.Starting && _clock.ElapsedMilliseconds > 30)
        {
            State = PlaybackState.Playing;
            StateChanged?.Invoke();
        }

        var clockUs = _clock.ElapsedTicks * 1_000_000L / Stopwatch.Frequency;
        var audioUs = _audio?.PositionUs ?? 0;
        var elapsed = Math.Max(clockUs, audioUs);
        var next = _startUs + elapsed;
        if (next >= _endUs)
        {
            PositionUs = _endUs;
            _timer.Stop();
            _clock.Stop();
            DisposeAudio();
            State = PlaybackState.Ended;
            StateChanged?.Invoke();
            return;
        }
        PositionUs = next;
    }

    // ---------------- 原生引擎驱动 ----------------

    private void StartOrResumeNative(long fromUs, long endUs, bool autoPlay = true)
    {
        if (_engine is { } existing && _snapshot is not null)
        {
            var st = existing.State;
            long cur = _snapshot.FromUs + Math.Max(0, existing.ClockPositionUs);
            bool samePos = Math.Abs(cur - fromUs) < 60_000;
            if (st == EngineSessionState.Paused && samePos && !_nativePausedAudioStale)
            {
                if (autoPlay) existing.Play();
                return;
            }
            // 预热点/scrub 后引擎可能还在追上一次 seek（Buffering）：目标就是按下播放的位置时，
            // 不要重建引擎，直接接上这次 seek 的播放意图（重建只会再付一次冷缓冲）。
            long inFlightTargetUs = _snapshot.FromUs + existing.RequestedTargetUs;
            if (st == EngineSessionState.Buffering &&
                (Math.Abs(_nativeRequestedFromUs - fromUs) < 60_000 || Math.Abs(inFlightTargetUs - fromUs) < 60_000) &&
                !_nativePausedAudioStale)
            {
                if (autoPlay) existing.Play();
                return;
            }
        }
        DisposeEngine();
        var document = _document ?? throw new InvalidOperationException("no document");
        var snap = PlaybackSnapshot.Compile(document, _prefs, _proxiesDir, fromUs, endUs);

        // ---- M4：音频主时钟（WASAPI 共享模式事件驱动 + ffmpeg 混音管线）----
        ISessionClock? clock = null;
        AudioPipe? pipe = null;
        if (SequenceComposition.HasAudioContent(document, fromUs, endUs))
        {
            try
            {
                var plan = SequenceComposition.BuildAudioMix(document, fromUs, endUs, padSilence: true);
                if (plan is null)
                {
                    pipe = AudioPipe.CreateSilence();
                }
                else
                {
                    pipe = AudioPipe.Start(_ffmpeg, plan, out var perr);
                    if (pipe is null) LiteCut.App.App.Log.Warn("native-audio-failed", ("error", perr ?? ""));
                }
            }
            catch (Exception ex)
            {
                LiteCut.App.App.Log.Warn("native-audio-failed", ("error", ex.Message));
                try { pipe?.Dispose(); } catch { }
                pipe = null;
            }
            if (pipe is not null)
            {
                var w = WasapiAudioClock.TryCreate(pipe, out var werr);
                if (w is not null) clock = w;
                else
                {
                    LiteCut.App.App.Log.Warn("native-audio-unavailable", ("error", werr ?? ""));
                    try { pipe.Dispose(); } catch { }
                    pipe = null;
                }
            }
            if (clock is null)
            {
                // 计划 §4.2：WASAPI 初始化失败 → 退回现有 waveOut（旧 AudioPlayer 仍作主时钟）；
                // 旧 AudioPlayer 也起不来时由它自己转 QPC + 视频无声。抛出让 Play() 的 catch → FailNative("start", ex)。
                throw new InvalidOperationException("audio clock unavailable -> waveOut fallback");
            }
        }

        // MF 硬解的样本池有限：我们为修「回抽」而长持 IMFSample/IMFDXGIBuffer，缓冲/暂停期间最多只能攥住约 8–10 个采样，
        // 超过后 ReadSample 会一直阻塞等空闲输出采样（多图层时会把 Buffering 拖死）。队列 6 + 预缓冲 4，留出安全余量。
        int qd = 6, pb = 4;
        if (int.TryParse(Environment.GetEnvironmentVariable("LITECUT_QUEUE_DEPTH"), out var qdEnv) && qdEnv > 0) qd = qdEnv;
        if (int.TryParse(Environment.GetEnvironmentVariable("LITECUT_PREBUFFER"), out var pbEnv) && pbEnv > 0) pb = pbEnv;
        var eng = new PlaybackSession(_gpu!, snap, _ffmpeg, queueDepth: qd, prebufferFrames: pb, clock);
        if (_sceneCompositor is not null)
        {
            // M5（计划 §10）：原生路径改成整幅场景合成（多视频层 + 图片 + 文字 + 变换/透明度）。
            if (_sceneHandler is null) _sceneHandler = OnEngineScene;
            try { _sceneCompositor.SetContent(SceneContentBuilder.Build(snap, fromUs, endUs)); }
            catch (Exception ex) { LiteCut.App.App.Log.Warn("native-scene-content-failed", ("error", ex.Message)); }
            eng.ScenePresented += _sceneHandler;
        }
        else
        {
            if (_frameHandler is null) _frameHandler = OnEngineFrame;
            eng.FramePresented += _frameHandler;
        }
        _snapshot = snap;
        _engine = eng;
        _nativePausedAudioStale = false;
        _nativePipe = pipe;
        _nativeClock = clock as WasapiAudioClock;
        _nativeSessionFromUs = fromUs;
        _nativeRequestedFromUs = fromUs;
        Volatile.Write(ref _nativeClipId, null);
        _nativePresentFailed = false;
        _nativeLastMapped = PlaybackState.Starting;
        _nativeStateSinceTicks = Stopwatch.GetTimestamp();
        _nativeProgressSeen = -1;
        LiteCut.App.App.Log.Info("native-engine-start", ("fromUs", fromUs), ("endUs", endUs), ("hw", _gpu!.HasHardwareDecoder),
            ("layers", snap.VideoTracks.Count(t => t.Clips.Any(c => c.IsOnline && !c.IsText && !c.IsImage && !string.IsNullOrEmpty(c.AssetPath)))),
            ("queue", eng.QueueDepth), ("prebuffer", eng.PrebufferFrames), ("clock", eng.ClockKind),
            ("audio", pipe is null ? "none" : pipe.IsSilence ? "silence" : "mix"));
        if (autoPlay) eng.Play();
        else eng.Seek(0); // M6 预热点：不启动时钟，先让会话缓冲到目标帧并呈现暂停画面；按 Play 时热启动
    }

    /// <summary>
    /// M6 预热点：停在某位置时预建原生会话（解码器 + 队列 + 音频预缓冲 + 目标帧场景），但不启动时钟。
    /// 已有暂停会话只做同会话 seek；缓冲中不打断。按 Play 时命中「暂停且同位置」分支直接启动时钟。
    /// </summary>
    public void Prepare(long fromUs)
    {
        if (_document is null || !_nativeRequested || _nativeFailed) return;
        if (_gpu is null || _presenter is null || _compositor is null) return;
        if (IsActive) return;
        var end = _document.Tracks.SelectMany(t => t.Clips).Select(c => c.End).DefaultIfEmpty(0).Max();
        if (end <= 0) return;
        if (fromUs < 0) fromUs = 0;
        if (fromUs >= end) return;
        _endUs = end;
        if (_engine is { } existing && _snapshot is not null)
        {
            var st = existing.State;
            if (!_nativePausedAudioStale)
            {
                if (st == EngineSessionState.Buffering) return; // 正在缓冲/定位，别打断
                if (st is EngineSessionState.Paused or EngineSessionState.Playing)
                {
                    long cur = _snapshot.FromUs + Math.Max(0, existing.ClockPositionUs);
                    if (Math.Abs(cur - fromUs) < 60_000) return; // 已在目标位置
                    // 位置不同：不能只让会话 seek（AudioPipe 还停在建会话时的起点），下面按新位置重建。
                }
            }
        }
        try
        {
            StartOrResumeNative(fromUs, end, autoPlay: false);
            LiteCut.App.App.Log.Info("native-engine-prepare", ("fromUs", fromUs), ("endUs", end), ("reuse", false));
        }
        catch (Exception ex)
        {
            LiteCut.App.App.Log.Warn("native-prepare-failed", ("error", ex.Message));
            DisposeEngine();
        }
    }

    /// <summary>在会话 tick 线程同步调用：此刻帧有效。把顶层帧合成到 D3DImage 输出纹理。</summary>
    private void OnEngineFrame(PlaybackClip clip, VideoFrame frame)
    {
        var compositor = _compositor;
        var presenter = _presenter;
        if (compositor is null || presenter is null) return;
        // 输出纹理按剪辑在序列里的展示尺寸（素材像素尺寸；与旧暂停帧的 LoadBitmap 口径一致）
        int w = clip.Width > 0 ? clip.Width : frame.CodedWidth;
        int h = clip.Height > 0 ? clip.Height : frame.CodedHeight;
        if (w <= 0) w = frame.CodedWidth;
        if (h <= 0) h = frame.CodedHeight;
        presenter.EnsureSizeOnUi(w, h, out var err);
        if (err is not null)
        {
            _nativePresentFailed = true;
            _nativeError = "presenter: " + err;
            return;
        }
        if (!presenter.Present(frame, compositor))
        {
            _nativePresentFailed = true;
            _nativeError = "compositor: " + (compositor.LastError.Length > 0 ? compositor.LastError : "blit failed");
            return;
        }
        Volatile.Write(ref _nativeClipId, clip.ClipId);
        if (!_traceFailed)
        {
            double tMs = (Stopwatch.GetTimestamp() - _traceOriginTicks) * 1000.0 / Stopwatch.Frequency;
            TraceLine($"{tMs:0.000},{_nativeSessionFromUs + Math.Max(0, _engine?.ClockPositionUs ?? 0)},{frame.SessionPtsUs},{frame.PtsUs},{w},{h},{clip.ClipId},{frame.SubresourceIndex},{compositor.LastSignature:0.00},{_engine?.LastPresentLagUs ?? 0}");
        }
    }

    /// <summary>M5：在会话 tick 线程同步调用：场景（所有可见图层 + 各层当前帧）有变化。
    /// 按序列尺寸准备输出纹理，把整幅场景合成进去并安排 D3DImage 更新。</summary>
    private void OnEngineScene(PlaybackScene scene)
    {
        var compositor = _sceneCompositor;
        var presenter = _presenter;
        if (compositor is null || presenter is null) return;
        if (DiagOn) LiteCut.App.App.Log.Info("scene-begin", ("layers", scene.Layers.Count));
        int w = Math.Max(2, scene.SequenceWidth), h = Math.Max(2, scene.SequenceHeight);
        presenter.EnsureSizeOnUi(w, h, out var err);
        if (err is not null)
        {
            _nativePresentFailed = true;
            _nativeError = "presenter: " + err;
            return;
        }
        if (!presenter.Present(scene, compositor))
        {
            _nativePresentFailed = true;
            _nativeError = "scene: " + (compositor.LastError.Length > 0 ? compositor.LastError : "render failed");
            return;
        }
        if (DiagOn) LiteCut.App.App.Log.Info("scene-presented", ("layers", scene.Layers.Count));
        // 诊断：顶层视频剪辑 id（第一层带视频帧的）。
        string? topClip = null;
        VideoFrame? topFrame = null;
        foreach (var layer in scene.Layers)
        {
            if (layer.Frame is { } f && topClip is null) { topClip = layer.Clip.ClipId; topFrame = f; }
        }
        Volatile.Write(ref _nativeClipId, topClip);
        if (!_traceFailed)
        {
            double tMs = (Stopwatch.GetTimestamp() - _traceOriginTicks) * 1000.0 / Stopwatch.Frequency;
            TraceLine($"{tMs:0.000},{_nativeSessionFromUs + Math.Max(0, _engine?.ClockPositionUs ?? 0)},{topFrame?.SessionPtsUs ?? 0},{topFrame?.PtsUs ?? 0},{w},{h},{topClip ?? "scene"},{topFrame?.SubresourceIndex ?? 0},{compositor.LastSignature:0.00},{_engine?.LastPresentLagUs ?? 0}");
        }
    }

    private void UpdateFromEngine(PlaybackSession eng)
    {
        if (_nativePresentFailed)
        {
            FailNative("present", new InvalidOperationException(_nativeError.Length > 0 ? _nativeError : "present failed"));
            return;
        }
        var st = eng.State;
        var mapped = st switch
        {
            EngineSessionState.Buffering or EngineSessionState.Idle => PlaybackState.Starting,
            EngineSessionState.Playing => PlaybackState.Playing,
            EngineSessionState.Paused => PlaybackState.Stopped,
            EngineSessionState.Ended => PlaybackState.Ended,
            _ => PlaybackState.Starting
        };
        if (mapped != _nativeLastMapped)
        {
            _nativeLastMapped = mapped;
            _nativeStateSinceTicks = Stopwatch.GetTimestamp();
            if (DiagOn) LiteCut.App.App.Log.Info("pc-state", ("from", State.ToString()), ("mapped", mapped.ToString()), ("engine", st.ToString()), ("pos", _nativeSessionFromUs + Math.Max(0, eng.ClockPositionUs)));
        }
        else if (mapped == PlaybackState.Starting)
        {
            // 进度感知看门狗：只要解码线程还在推进（入队 / 丢帧接近目标 / 换帧上屏），就重新计时。
            // 4K 长 GOP 的 seek 要从关键帧逐帧丢到目标，单层就可能 2 s+；仍无任何进展才判卡死并回退。
            long progress = eng.DecodedFrames + eng.SeekDroppedFrames + eng.PresentedFrames;
            if (progress != _nativeProgressSeen)
            {
                _nativeProgressSeen = progress;
                _nativeStateSinceTicks = Stopwatch.GetTimestamp();
            }
            double ms = (Stopwatch.GetTimestamp() - _nativeStateSinceTicks) * 1000.0 / Stopwatch.Frequency;
            if (ms > _nativeBufferingWatchdogMs)
            {
                FailNative("buffering-watchdog", new TimeoutException($"buffering > {_nativeBufferingWatchdogMs:0} ms"));
                return;
            }
        }

        long pos = _nativeSessionFromUs + Math.Max(0, eng.ClockPositionUs);
        if (pos > _endUs) pos = _endUs;
        if (mapped == PlaybackState.Ended)
        {
            var summary = NativeSummary;
            LiteCut.App.App.Log.Info("native-engine-end", ("summary", summary));
            PositionUs = _endUs;
            _timer.Stop();
            _clock.Stop();
            DisposeAudio();
            DisposeEngine();
            if (State != PlaybackState.Ended)
            {
                State = PlaybackState.Ended;
                StateChanged?.Invoke();
            }
            return;
        }
        if (mapped != State)
        {
            State = mapped;
            StateChanged?.Invoke();
            if (_engine is null) return; // StateChanged 处理器里可能 Stop
        }
        if ((eng.LastError ?? "").Length > 0 && State == PlaybackState.Starting && eng.BufferReadyMs is null)
        {
            // 解码器打开失败且没有任何图层 → 没有画面可放，直接回退旧路径
            if (eng.PrimaryClip is null)
            {
                FailNative("decode", new InvalidOperationException(eng.LastError!));
                return;
            }
        }
        PositionUs = pos;
        // M6：每 10 s 一条 playback-stats 汇总（presented/dropped/late/av-lag/clock/backend）。
        if (st == EngineSessionState.Playing)
        {
            long nowStats = Stopwatch.GetTimestamp();
            if (_statsLastTicks == 0) _statsLastTicks = nowStats;
            else if (nowStats - _statsLastTicks >= Stopwatch.Frequency * 10)
            {
                _statsLastTicks = nowStats;
                try
                {
                    LiteCut.App.App.Log.Info("playback-stats", ("pos", pos), ("lagUs", eng.LastPresentLagUs), ("summary", NativeSummary));
                }
                catch { /* 日志不可用时不影响播放 */ }
            }
        }
        if (DiagOn)
        {
            long nowDiag = Stopwatch.GetTimestamp();
            if (nowDiag - _diagLastTicks > Stopwatch.Frequency / 2)
            {
                _diagLastTicks = nowDiag;
                LiteCut.App.App.Log.Info("pc-diag", ("state", State.ToString()), ("engine", st.ToString()), ("pos", pos), ("clock", eng.ClockPositionUs));
            }
        }
    }

    /// <summary>原生路径失败：结束当前原生会话并重启旧的 QPC/音频时钟 + FFmpeg 帧泵。</summary>
    private void FailNative(string where, Exception ex)
    {
        _nativeFailed = true;
        _nativeError = where + ": " + ex.Message;
        LiteCut.App.App.Log.Warn("native-engine-failed", ("where", where), ("error", ex.Message));
        DisposeEngine();
        if (!IsActive) return;
        // 旧路径回退：时钟清零、继续从 _startUs 走
        if (_audio is null && _document is not null)
        {
            _audio = AudioPlayer.TryStart(_document, _startUs, _ffmpeg, out var err);
            AudioError = err;
        }
        _clock.Restart();
        State = PlaybackState.Starting;
        _timer.Start();
        StateChanged?.Invoke();
    }

    private void DisposeEngine()
    {
        var eng = _engine;
        _engine = null;
        _snapshot = null;
        _nativePausedAudioStale = false;
        Volatile.Write(ref _nativeClipId, null);
        _nativePresentFailed = false;
        if (eng is null) return;
        try { if (_frameHandler is not null) eng.FramePresented -= _frameHandler; } catch { }
        try { if (_sceneHandler is not null) eng.ScenePresented -= _sceneHandler; } catch { }
        try { eng.Dispose(); } catch { }
        try { _nativeClock?.Dispose(); } catch { }
        _nativeClock = null;
        try { _nativePipe?.Dispose(); } catch { }
        _nativePipe = null;
    }

    private void ReleaseNativeObjects()
    {
        DisposeEngine();
        try { _compositor?.Dispose(); } catch { }
        _compositor = null;
        try { _sceneCompositor?.Dispose(); } catch { }
        _sceneCompositor = null;
        try { _d3dPresenter?.Dispose(); } catch { }
        _d3dPresenter = null;
        try { _softPresenter?.Dispose(); } catch { }
        _softPresenter = null;
        _presenter = null;
        _usingSoftPresenter = false;
        try { _gpu?.Dispose(); } catch { }
        _gpu = null;
    }

    private void DisposeAudio()
    {
        if (_audio is { } audio)
        {
            _lastPeak = audio.Peak;
            _lastAudioPos = audio.PositionUs;
            _lastAudioError = audio.LastError;
            audio.Dispose();
        }
        _audio = null;
    }

    public void Dispose()
    {
        _timer.Stop();
        DisposeAudio();
        ReleaseNativeObjects();
    }
}
