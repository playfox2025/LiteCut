using System.IO;
using LiteCut.Core.Media;

namespace LiteCut.App.Media;

public enum ProxyJobOutcome
{
    Done,
    Failed,
    Canceled
}

public sealed class ProxyJob
{
    public required string AssetId { get; init; }
    public required string PresetId { get; init; }
    public required string PresetName { get; init; }
    public required string InputPath { get; init; }
    public required string OutputPath { get; init; }
    public required int Width { get; init; }
    public required int Height { get; init; }
    public required int Fps { get; init; }
    public required long DurationUs { get; init; }
}

public sealed record ProxyJobResult(ProxyJob Job, ProxyJobOutcome Outcome);

public sealed record ProxyQueueSnapshot(
    bool Active,
    bool Paused,
    string? AssetId,
    string? PresetId,
    string? PresetName,
    int Index,
    int Total,
    double Progress,
    int Pending);

/// <summary>
/// 预览代理后台生成队列（Alpha_v0.9.2，与 issue #2 一起）：
/// - 并发 1；子进程 BelowNormal（ProxyService.TranscodeAsync lowPriority）；
/// - 只有用户选到某个代理预设时才为该预设缺代理的视频入队；默认原画不转码；
/// - 正在播放时由主窗置 Paused=true：不启动新任务（当前一条跑完后停住），暂停播放后继续；
/// - 可按优先级插队（时间线当前播放头附近的素材优先），可取消当前与全部；失败不抛出，交回主窗回退原画。
/// 事件通过构造时捕获的 SynchronizationContext（WPF 主窗 UI 线程）回投，订户不用自己切线程。
/// </summary>
public sealed class ProxyGenerationQueue : IDisposable
{
    private readonly string _ffmpegPath;
    private readonly string _proxiesDir;
    private readonly SynchronizationContext? _ui;
    private readonly object _gate = new();
    private readonly List<ProxyJob> _priority = new();
    private readonly List<ProxyJob> _normal = new();
    private readonly AutoResetEvent _signal = new(false);
    private readonly Thread _thread;
    private CancellationTokenSource? _jobCts;
    private ProxyJob? _current;
    private double _progress;
    private int _total;
    private int _done;
    private bool _paused;
    private bool _disposed;
    private long _lastNotifyTick;

    public event Action? Changed;
    public event Action<ProxyJobResult>? Finished;

    public ProxyGenerationQueue(string ffmpegPath, string proxiesDir)
    {
        _ffmpegPath = ffmpegPath;
        _proxiesDir = proxiesDir;
        Directory.CreateDirectory(proxiesDir);
        _ui = SynchronizationContext.Current;
        _thread = new Thread(WorkerLoop) { IsBackground = true, Name = "LiteCut.ProxyQueue" };
        _thread.Start();
    }

    public bool Paused
    {
        get { lock (_gate) return _paused; }
        set
        {
            lock (_gate)
            {
                if (_paused == value) return;
                _paused = value;
            }
            _signal.Set();
            NotifyChanged(force: true);
        }
    }

    public ProxyQueueSnapshot Snapshot
    {
        get
        {
            lock (_gate)
            {
                var running = _current is not null;
                var next = _current ?? (_priority.Count > 0 ? _priority[0] : _normal.Count > 0 ? _normal[0] : null);
                return new ProxyQueueSnapshot(
                    Active: running || _priority.Count > 0 || _normal.Count > 0,
                    Paused: _paused,
                    AssetId: next?.AssetId,
                    PresetId: next?.PresetId,
                    PresetName: next?.PresetName,
                    Index: running ? Math.Min(Math.Max(_total, 1), _done + 1) : _done,
                    Total: _total,
                    Progress: _progress,
                    Pending: _priority.Count + _normal.Count);
            }
        }
    }

    /// <summary>丢掉等待中的任务（正在跑的那条不打断）：切换工程/素材时用，随后再 Enqueue 当前需要的。</summary>
    public void ClearPending()
    {
        lock (_gate)
        {
            _priority.Clear();
            _normal.Clear();
            if (_current is null) { _total = 0; _done = 0; }
            else _total = _done + 1;
        }
        NotifyChanged(force: true);
    }

    /// <summary>入队；priority=true 插到普通任务之前（保持各自 FIFO）。已经在排队或正在跑的同 (素材, 预设) 不重复入队。</summary>
    public void Enqueue(IEnumerable<ProxyJob> jobs, bool priority = false)
    {
        var added = false;
        lock (_gate)
        {
            if (_disposed) return;
            foreach (var job in jobs)
            {
                if (job is null) continue;
                if (Same(_current, job) || _priority.Any(j => Same(j, job)) || _normal.Any(j => Same(j, job))) continue;
                if (priority) _priority.Add(job); else _normal.Add(job);
                _total++;
                added = true;
            }
        }
        if (added)
        {
            _signal.Set();
            NotifyChanged(force: true);
        }
    }

    /// <summary>取消当前任务并清空等待队列；正在写的 .part.mp4 由 TranscodeAsync 清理。</summary>
    public void CancelAll()
    {
        CancellationTokenSource? cts;
        lock (_gate)
        {
            _priority.Clear();
            _normal.Clear();
            cts = _jobCts;
            if (_current is null) { _total = 0; _done = 0; }
        }
        try { cts?.Cancel(); } catch { }
        NotifyChanged(force: true);
    }

    public void Dispose()
    {
        CancellationTokenSource? cts;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _priority.Clear();
            _normal.Clear();
            cts = _jobCts;
        }
        try { cts?.Cancel(); } catch { }
        try { _signal.Set(); } catch { }
        try { _thread.Join(1500); } catch { }
    }

    private static bool Same(ProxyJob? a, ProxyJob b) =>
        a is not null && string.Equals(a.AssetId, b.AssetId, StringComparison.Ordinal) &&
        string.Equals(a.PresetId, b.PresetId, StringComparison.OrdinalIgnoreCase);

    private ProxyJob? TakeNextLocked()
    {
        ProxyJob? job;
        if (_priority.Count > 0)
        {
            job = _priority[0];
            _priority.RemoveAt(0);
            return job;
        }
        if (_normal.Count > 0)
        {
            job = _normal[0];
            _normal.RemoveAt(0);
            return job;
        }
        return null;
    }

    private void WorkerLoop()
    {
        while (true)
        {
            ProxyJob? job = null;
            CancellationTokenSource? cts = null;
            lock (_gate)
            {
                if (_disposed) return;
                var pending = _priority.Count + _normal.Count;
                if (!_paused && pending > 0)
                {
                    job = TakeNextLocked();
                    _current = job;
                    _progress = 0;
                    cts = new CancellationTokenSource();
                    _jobCts = cts;
                }
            }
            if (job is null || cts is null)
            {
                _signal.WaitOne(200);
                continue;
            }

            NotifyChanged(force: true);
            var started = Environment.TickCount64;
            bool ok;
            try
            {
                ok = RunJobAsync(job, cts.Token).GetAwaiter().GetResult();
            }
            catch
            {
                ok = false;
            }
            var canceled = cts.IsCancellationRequested;
            lock (_gate)
            {
                if (ReferenceEquals(_current, job)) _current = null;
                _jobCts = null;
                _done++;
                if (_priority.Count == 0 && _normal.Count == 0)
                {
                    _total = 0;
                    _done = 0;
                }
            }
            cts.Dispose();
            var outcome = ok ? ProxyJobOutcome.Done : canceled ? ProxyJobOutcome.Canceled : ProxyJobOutcome.Failed;
            try
            {
                var evt = outcome switch
                {
                    ProxyJobOutcome.Done => "proxy-job-done",
                    ProxyJobOutcome.Canceled => "proxy-job-canceled",
                    _ => "proxy-job-failed"
                };
                App.Log?.Info(evt, ("asset", job.AssetId), ("preset", job.PresetId), ("ms", Environment.TickCount64 - started));
            }
            catch { /* 日志失败不阻塞 */ }
            PostFinished(new ProxyJobResult(job, outcome));
            NotifyChanged(force: true);
        }
    }

    private async Task<bool> RunJobAsync(ProxyJob job, CancellationToken ct)
    {
        try { Directory.CreateDirectory(Path.GetDirectoryName(job.OutputPath) ?? _proxiesDir); } catch { }
        if (File.Exists(job.OutputPath) && new FileInfo(job.OutputPath).Length > 0)
        {
            lock (_gate) { if (ReferenceEquals(_current, job)) _progress = 1; }
            return true;
        }
        var progress = new SyncProgress(v =>
        {
            lock (_gate)
            {
                if (ReferenceEquals(_current, job)) _progress = Math.Clamp(v, 0, 1);
            }
            NotifyChanged();
        });
        return await ProxyService.TranscodeAsync(_ffmpegPath, job.InputPath, job.OutputPath, job.DurationUs,
            progress, ct, job.Width, job.Height, job.Fps, lowPriority: true,
            pauseRequested: () => Paused).ConfigureAwait(false);
    }

    private void NotifyChanged(bool force = false)
    {
        if (!force)
        {
            var now = Environment.TickCount64;
            if (now - Interlocked.Read(ref _lastNotifyTick) < 80) return;
            Interlocked.Exchange(ref _lastNotifyTick, now);
        }
        Post(() => Changed?.Invoke());
    }

    private void PostFinished(ProxyJobResult result) => Post(() => Finished?.Invoke(result));

    private void Post(Action action)
    {
        if (_ui is not null) _ui.Post(_ => action(), null);
        else action();
    }

    private sealed class SyncProgress : IProgress<double>
    {
        private readonly Action<double> _report;
        public SyncProgress(Action<double> report) => _report = report;
        public void Report(double value) => _report(value);
    }
}
