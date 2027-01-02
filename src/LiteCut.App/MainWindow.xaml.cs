using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LiteCut.App.Controls;
using LiteCut.App.I18n;
using LiteCut.App.Media;
using LiteCut.App.Preview;
using LiteCut.App.ViewModels;
using LiteCut.Media;
using LiteCut.Playback;
using LiteCut.Core;
using LiteCut.Core.Config;
using LiteCut.Core.Diagnostics;
using LiteCut.Core.Editing;
using LiteCut.Core.Time;
using LiteCut.Core.I18n;
using LiteCut.Core.Media;
using LiteCut.Core.Model;
using LiteCut.Core.Serialization;
using Microsoft.Win32;
using Track = LiteCut.Core.Model.Track;

namespace LiteCut.App;

public partial class MainWindow : Window
{
    private static readonly HashSet<string> VideoExt = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mov", ".mkv", ".webm", ".m4v", ".avi", ".wmv", ".flv", ".mts", ".m2ts", ".mpg", ".mpeg"
    };

    private static readonly HashSet<string> AudioExt = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp3", ".wav", ".m4a", ".aac", ".flac", ".ogg", ".opus", ".wma", ".aiff", ".aif"
    };

    private static readonly HashSet<string> ImageExt = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".bmp", ".gif", ".tif", ".tiff", ".webp"
    };

    private ProjectDocument _project;
    private readonly ObservableCollection<AssetRow> _rows = new();
    private string? _projectPath;
    private bool _dirty;
    private EditSession _session = null!;
    private readonly FrameService _frames;
    private readonly PlaybackController _playback = new();
    private readonly System.Windows.Threading.DispatcherTimer _preheatTimer = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private readonly System.Windows.Threading.DispatcherTimer _preheatIdleTimer = new() { Interval = TimeSpan.FromSeconds(30) };
    // M6 scrub 节流：暂停态拖动播放头最多每 ScrubIntervalMs 向引擎发一次 seek（≈15 fps），期间的移动合并到最新位置。
    private const long ScrubIntervalMs = 67;
    private readonly System.Windows.Threading.DispatcherTimer _scrubTimer = new() { Interval = TimeSpan.FromMilliseconds(ScrubIntervalMs) };
    private long _lastScrubSeekMs = -1000;
    private CancellationTokenSource? _waveformCts;
    private bool _waveformsRunning;
    private bool _waveformsDirty;
    private string _ffmpegPath = "";
    private PlaybackVideoPump? _videoPump;
    private string? _videoPumpClipId;
    private int _videoPumpWidth;
    private int _videoPumpHeight;
    private long _videoPumpSourceUs;
    private long _videoPumpPositionUs;
    private string? _videoPumpPath;
    private string? _nativeMediaClipId;
    private int _previewGeneration;
    private readonly HashSet<string> _previewLoadedMedia = new();
    private bool _syncingPlayhead;
    private string? _propsClipId;
    private bool _textContentDirty;
    private string? _textContentUndoBase;
    private bool _syncingVScroll;
    private string? _volumeClipId;
    private bool _volumeDragging;
    private string? _volumeUndoBase;
    private bool _syncingProps;
    private bool _syncingSource;
    private ProxyGenerationQueue? _proxyQueue;
    private string _proxiesDir = "";
    private string? _proxyNotice;
    private Point _binDragStart;
    private AssetRow? _binDragRow;

    private static LocalizationSource Loc => LocalizationSource.Current;
    public MainWindow()
    {
        InitializeComponent();
        AssetList.ItemsSource = _rows;
        _ffmpegPath = ToolLocator.FindExecutable("ffmpeg", new[] { Path.Combine(App.Paths.BaseDir, "tools", "ffmpeg") })
                      ?? Path.Combine(App.Paths.BaseDir, "tools", "ffmpeg", "bin", "ffmpeg.exe");
        _frames = new FrameService(_ffmpegPath, Path.Combine(App.Paths.UserDir, "cache", "frames"));
        _proxiesDir = ProxyService.ProxiesDir(App.Paths.UserDir);
        if (_ffmpegPath.Length > 0)
        {
            _proxyQueue = new ProxyGenerationQueue(_ffmpegPath, _proxiesDir);
            _proxyQueue.Changed += OnProxyQueueChanged;
            _proxyQueue.Finished += OnProxyJobFinished;
        }
        _playback.PositionChanged += OnPlaybackPosition;
        _playback.StateChanged += OnPlaybackState;
        _preheatTimer.Tick += OnPreheatTimerTick;
        _preheatIdleTimer.Tick += OnPreheatIdleTimerTick;
        _scrubTimer.Tick += OnScrubTimerTick;
        VolumeSlider.AddHandler(Thumb.DragStartedEvent, new DragStartedEventHandler(VolumeSlider_DragStarted));
        VolumeSlider.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler(VolumeSlider_DragCompleted));
        VolumeSlider.PreviewMouseWheel += VolumeSlider_PreviewMouseWheel;
        // 预览来源下拉：整个框（文字区/空白区/箭头区）都能点开。
        SourceCombo.PreviewMouseLeftButtonDown += SourceCombo_PreviewMouseLeftButtonDown;
        AssetList.PreviewMouseLeftButtonDown += AssetList_PreviewMouseLeftButtonDown;
        AssetList.PreviewMouseMove += AssetList_PreviewMouseMove;
        AssetList.PreviewMouseLeftButtonUp += (_, _) => _binDragRow = null;
        // I-58：时间轴控件自己接住 FileDrop 并置 Handled，必须在构造时订阅它引发的事件，
        // 否则资源管理器拖入时间轴会被 OnDrop 吞掉（Window_Drop 收不到）。
        Timeline.FilesDropped += OnTimelineFilesDropped;
        // 时间轴控件内部发出的提示（目标轨/增删轨/静音/插入/删除等）转到底部状态栏；缺了这行这些提示会被丢掉。
        Timeline.StatusMessage += (_, msg) => StatusText.Text = msg;
        PreviewSurface.TransformCommitted += (_, _) =>
        {
            StatusText.Text = Loc["status.transform"];
            UpdateProperties();
            Timeline.InvalidateVisual();
        };
        Timeline.ScrollMetricsChanged += (_, _) => UpdateScrollBar();
        Timeline.VerticalMetricsChanged += (_, _) => UpdateVerticalScrollBar();
        UpdateSourceCombo();
        BuildTextAlignCombo();
        _project = NewDocument();
        BindSession();
        App.Languages.Changed += (_, _) => OnLanguageChanged();
        App.PreviewSettingsChanged += OnPreviewSettingsChanged;
        App.SkinApplied += (_, id) =>
        {
            StatusText.Text = string.Format(Loc["status.skinApplied"], App.Skins.Current.DisplayName(App.Languages.Current.Locale));
            Timeline.InvalidateVisual();
        };
        Loaded += (_, _) =>
        {
            try
            {
                var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
                if (hwnd != IntPtr.Zero) _playback.AttachNative(hwnd);
            }
            catch (Exception ex)
            {
                App.Log.Warn("native-engine-attach-failed", ("error", ex.Message));
            }
            UpdateTexts();
            UpdateDirty();
            UpdateBin();
            foreach (var notice in App.StartupNotices)
            {
                if (!string.IsNullOrWhiteSpace(notice))
                {
                    StatusText.Text = notice;
                    break;
                }
            }

            LogText.ToolTip = App.Log.LogFilePath;
            LogText.MouseLeftButtonUp += (_, _) => OpenLogs();
            LogText.Cursor = Cursors.Hand;
        };
    }

    private static ProjectDocument NewDocument()
    {
        var doc = ProjectDocument.CreateNew(LocalizationSource.Current["app.untitled"]);
        doc.Sequence.Name = LocalizationSource.Current["app.sequenceDefault"];
        doc.Ui ??= new UiState();
        doc.Ui.Language = App.Languages.Current.Locale;
        return doc;
    }

    // ---------- 文案 ----------

    private void OnLanguageChanged()
    {
        UpdateTexts();
        foreach (var row in _rows) row.RefreshLanguage();
        // 状态栏与时间轴标签是运行时绘制的，切语言后立即重绘（SPEC §1.3：切换即生效）。
        StatusText.Text = Loc["status.ready"];
        Timeline.InvalidateVisual();
        BuildTextAlignCombo();
        UpdateProperties();
    }

    private string DisplayName => _projectPath is null
        ? Loc["app.untitled"]
        : Path.GetFileNameWithoutExtension(_projectPath);

    private void UpdateTexts()
    {
        Title = string.Format(Loc["app.title"], DisplayName + (_dirty ? " *" : ""));
        // A10：Speed 字段预留，加速剪辑尚未渲染变速：在工程名旁提示按 1× 导出。
        var hasSpeed = _session is not null && _session.Document.Tracks.SelectMany(t => t.Clips).Any(c => Math.Abs(c.Speed - 1) > 1e-6);
        ProjectHint.Text = DisplayName + (_dirty ? " *" : "") + (hasSpeed ? " · " + Loc["status.speedUnsupported"] : "");
        BinCount.Text = string.Format(Loc["bin.count"], _rows.Count);
        BinEmpty.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateSelfCheckText();
        if (string.IsNullOrWhiteSpace(StatusText.Text)) StatusText.Text = Loc["status.ready"];
        UpdateSourceCombo();
        UpdateProxyStatus();
        UpdateTimelineUi();
    }

    private void UpdateSelfCheckText()
    {
        var sc = App.LastSelfCheck;
        if (sc is null)
        {
            SelfCheckText.Text = Loc["status.ready"];
            return;
        }

        var failed = sc.Items.Count(i => !i.Ok);
        SelfCheckText.Text = failed == 0
            ? Loc["status.selfcheck.ok"]
            : string.Format(Loc["status.selfcheck.fail"], failed);
        SelfCheckText.ToolTip = string.Join("\n", sc.Items.Select(i => $"{i.Name}: {(i.Ok ? "OK" : i.Detail)}"));
    }

    public void OnSelfCheckReady(SelfCheckResult result)
    {
        // 状态栏左侧只显示用户动作；自检结果固定在右侧，避免互相覆盖（M7 观察项）。
        UpdateSelfCheckText();
    }

    // ---------- 素材箱 ----------

    private void UpdateBin()
    {
        BinCount.Text = string.Format(Loc["bin.count"], _rows.Count);
        BinEmpty.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void ImportDialog()
    {
        var media = Loc["dlg.filter.media"];
        var all = Loc["dlg.filter.all"];
        var pattern = string.Join(";", VideoExt.Concat(AudioExt).Concat(ImageExt).Select(e => "*" + e));
        var dlg = new OpenFileDialog
        {
            Multiselect = true,
            Title = Loc["bin.import"],
            Filter = $"{media} ({pattern})|{pattern}|{all}|*.*"
        };
        if (dlg.ShowDialog(this) == true) await AddFilesAsync(dlg.FileNames);
    }

    private Task AddFilesAsync(IEnumerable<string> paths) => ImportFilesAsync(paths);

    private const int ImportProbeParallelism = 4;

    private sealed class ImportCandidate
    {
        public required string FullPath { get; init; }
        public required MediaKind Kind { get; init; }
        public FileInfo? Info { get; set; }
        public MediaInfo? Probe { get; set; }
        public bool Missing { get; set; }
        public Exception? Failure { get; set; }
    }

    private async Task<List<Asset>> ImportFilesAsync(IEnumerable<string> paths)
    {
        var imported = new List<Asset>();
        var added = 0;
        var failed = 0;
        var skipped = 0;
        var project = _project;
        var originalCursor = Cursor;
        Cursor = Cursors.Wait;
        try
        {
            var known = new HashSet<string>(project.Assets.Select(a => a.Path), StringComparer.OrdinalIgnoreCase);
            var candidates = new List<ImportCandidate>();
            foreach (var raw in paths)
            {
                string full;
                try { full = Path.GetFullPath(raw); }
                catch { skipped++; continue; }
                if (!known.Add(full))
                {
                    skipped++;
                    continue;
                }

                var kind = MediaExtensions.KindOf(full);
                if (kind == MediaKind.Unknown)
                {
                    skipped++;
                    App.Log.Warn("import-unsupported", ("path", full));
                    continue;
                }

                candidates.Add(new ImportCandidate { FullPath = full, Kind = kind });
            }

            if (candidates.Count > 0)
            {
                // 探测要起 ffmpeg 子进程并等它结束，放到有界的后台线程做；UI 线程只负责最后落表。
                var pending = new ConcurrentQueue<ImportCandidate>(candidates);
                var workers = Math.Min(ImportProbeParallelism, candidates.Count);
                var probeWorkers = new Task[workers];
                for (var i = 0; i < workers; i++)
                {
                    probeWorkers[i] = Task.Factory.StartNew(() =>
                    {
                        while (pending.TryDequeue(out var candidate)) ProbeImportCandidate(candidate);
                    }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
                }
                await Task.WhenAll(probeWorkers);
            }

            // 探测期间工程可能被关闭/替换：丢弃这一批，避免把资产写进别的工程。
            if (!ReferenceEquals(_project, project))
            {
                App.Log.Warn("import-discarded", ("count", candidates.Count));
                return imported;
            }

            foreach (var candidate in candidates)
            {
                if (candidate.Missing) { skipped++; continue; }
                if (candidate.Failure is not null)
                {
                    skipped++;
                    App.Log.Error("import-failed", ("path", candidate.FullPath), ("exception", candidate.Failure));
                    continue;
                }
                if (candidate.Info is not FileInfo info) { skipped++; continue; }
                if (_project.Assets.Any(a => string.Equals(a.Path, candidate.FullPath, StringComparison.OrdinalIgnoreCase)))
                {
                    skipped++;
                    continue;
                }

                try
                {
                    var probe = candidate.Probe;
                    var asset = new Asset
                    {
                        Path = candidate.FullPath,
                        Name = info.Name,
                        Kind = candidate.Kind switch
                        {
                            MediaKind.Video => AssetKind.Video,
                            MediaKind.Audio => AssetKind.Audio,
                            _ => AssetKind.Image
                        },
                        SizeBytes = info.Length,
                        MtimeUtc = info.LastWriteTimeUtc.ToString("O"),
                        HasVideo = probe?.HasVideo ?? candidate.Kind is MediaKind.Video or MediaKind.Image,
                        HasAudio = probe?.HasAudio ?? candidate.Kind is MediaKind.Video or MediaKind.Audio,
                        DurationUs = probe?.DurationUs ?? 0,
                        Width = probe?.Width > 0 ? probe.Width : null,
                        Height = probe?.Height > 0 ? probe.Height : null,
                        RotationDeg = probe?.RotationDeg ?? 0,
                        Status = probe is { Ok: false } ? AssetStatus.Offline : AssetStatus.Online
                    };
                    if (probe?.Fps is > 0)
                    {
                        asset.FpsNum = (int)Math.Round(probe.Fps * 1000);
                        asset.FpsDen = 1000;
                    }

                    _project.Assets.Add(asset);
                    imported.Add(asset);
                    AddRow(new AssetRow(asset, App.Probe, probe?.Error));
                    added++;
                    if (probe is { Ok: false }) failed++;
                    App.Log.Info("import-asset",
                        ("path", candidate.FullPath),
                        ("kind", asset.Kind),
                        ("durationUs", asset.DurationUs),
                        ("size", $"{asset.Width}x{asset.Height}"),
                        ("error", probe?.Error));
                }
                catch (Exception ex)
                {
                    skipped++;
                    App.Log.Error("import-failed", ("path", candidate.FullPath), ("exception", ex));
                }
            }
        }
        finally
        {
            Cursor = originalCursor;
        }

        var adapted = false;
        if (added > 0)
        {
            // 非 16:9 / 高帧率素材适配（v0.2.1）：首个画面素材决定序列规格（仅当还没有任何剪辑与画面素材时）。
            var firstVisual = imported.FirstOrDefault(a => a.Kind is AssetKind.Video or AssetKind.Image);
            if (firstVisual is not null && _session.AdaptSequenceToAsset(firstVisual))
            {
                adapted = true;
                App.Log.Info("sequence-adapted", ("size", $"{firstVisual.Width}x{firstVisual.Height}"),
                    ("fps", $"{firstVisual.FpsNum}/{firstVisual.FpsDen}"), ("asset", firstVisual.Name));
            }
            MarkDirty();
            _ = EnsureWaveformsAsync();
            SyncProxyQueue();
        }
        UpdateBin();
        if (added > 0)
        {
            var seq = _project.Sequence;
            StatusText.Text = adapted
                ? string.Format(Loc["status.imported"], added) + " · " + string.Format(Loc["status.sequenceAdapted"], seq.Width, seq.Height, seq.FpsNum / (double)seq.FpsDen)
                : string.Format(Loc["status.imported"], added);
        }
        if (failed > 0) App.Log.Warn("import-corrupt", ("count", failed));
        if (skipped > 0) App.Log.Warn("import-skipped", ("count", skipped));
        return imported;
    }

    private void ProbeImportCandidate(ImportCandidate candidate)
    {
        try
        {
            var info = new FileInfo(candidate.FullPath);
            if (!info.Exists) { candidate.Missing = true; return; }
            candidate.Info = info;
            if (App.Probe is null) return;
            try { candidate.Probe = App.Probe.Probe(candidate.FullPath); }
            catch (Exception ex) { App.Log.Warn("probe-failed", ("path", candidate.FullPath), ("exception", ex)); }
        }
        catch (Exception ex)
        {
            candidate.Failure = ex;
        }
    }

    // ---------------- 预览代理后台队列（Alpha_v0.9.2，与 issue #2 一起） ----------------

    /// <summary>
    /// 按当前 PreviewSource 与工程素材同步后台队列：
    /// 原画 → 取消未完成任务、不转码；某预设 → 为缺该规格代理的视频入队（时间线正在用/离播放头近的优先，其余素材箱按顺序）。
    /// </summary>
    private void SyncProxyQueue()
    {
        if (_proxyQueue is null || _session is null) return;
        var preset = App.Prefs.ActivePreset;
        if (preset is null)
        {
            var had = _proxyQueue.Snapshot;
            if (had.Active) _proxyQueue.CancelAll();
            UpdateProxyStatus();
            return;
        }

        var snap = _proxyQueue.Snapshot;
        if (snap.Active && !string.Equals(snap.PresetId, preset.Id, StringComparison.OrdinalIgnoreCase))
        {
            // 换了预设：旧规格的任务不再需要
            _proxyQueue.CancelAll();
        }

        var playhead = _playback.IsActive ? _playback.PositionUs : Timeline.PlayheadUs;
        var timelineDistance = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var track in _session.Document.Tracks)
        {
            foreach (var clip in track.Clips)
            {
                if (clip.Kind == ClipKind.Text) continue;
                var dist = playhead < clip.StartUs ? clip.StartUs - playhead : playhead >= clip.End ? playhead - clip.End : 0;
                if (!timelineDistance.TryGetValue(clip.AssetId, out var cur) || dist < cur) timelineDistance[clip.AssetId] = dist;
            }
        }

        var jobs = new List<ProxyJob>();
        foreach (var asset in _session.Document.Assets)
        {
            if (asset.Kind != AssetKind.Video || !asset.HasVideo || asset.Status != AssetStatus.Online) continue;
            if (asset.DurationUs <= 0) continue;
            PreviewResolution resolution;
            try { resolution = PreviewSourceResolver.Resolve(asset, App.Prefs, _proxiesDir); }
            catch { continue; }
            if (!resolution.NeedsBuild) continue;
            jobs.Add(new ProxyJob
            {
                AssetId = asset.Id,
                PresetId = preset.Id,
                PresetName = preset.Name,
                InputPath = asset.Path,
                OutputPath = Path.Combine(_proxiesDir, ProxyService.ProxyFileName(asset.Id, preset)),
                Width = preset.Width,
                Height = preset.Height,
                Fps = preset.Fps,
                DurationUs = asset.DurationUs
            });
        }
        var ordered = jobs
            .OrderBy(j => timelineDistance.ContainsKey(j.AssetId) ? 0 : 1)
            .ThenBy(j => timelineDistance.TryGetValue(j.AssetId, out var d) ? d : long.MaxValue)
            .ToList();
        if (ordered.Count > 0)
        {
            App.Log.Info("proxy-enqueue", ("preset", preset.Id), ("count", ordered.Count));
            _proxyQueue.Enqueue(ordered);
        }
        UpdateProxyStatus();
    }

    private void OnProxyQueueChanged() => UpdateProxyStatus();

    private void OnProxyJobFinished(ProxyJobResult result)
    {
        var job = result.Job;
        if (result.Outcome == ProxyJobOutcome.Done)
        {
            var asset = _session?.Document.Assets.FirstOrDefault(a => a.Id == job.AssetId);
            if (asset is not null)
            {
                asset.Proxies ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                asset.Proxies[job.PresetId] = job.OutputPath;
                MarkDirty();
            }
            var bytes = 0L;
            try { bytes = new FileInfo(job.OutputPath).Length; } catch { }
            App.Log.Info("proxy-done", ("asset", job.AssetId), ("preset", job.PresetId), ("bytes", bytes));
            _proxyNotice = string.Format(Loc["preview.proxy.ready"], job.PresetName);
            if (string.Equals(App.Prefs.ActivePreset?.Id, job.PresetId, StringComparison.OrdinalIgnoreCase))
                RefreshPreviewForSourceChange();
        }
        else if (result.Outcome == ProxyJobOutcome.Failed)
        {
            App.Log.Warn("proxy-failed", ("asset", job.AssetId), ("preset", job.PresetId), ("path", job.InputPath));
            _proxyNotice = string.Format(Loc["preview.proxy.failed"], job.PresetName);
        }
        UpdateProxyStatus();
    }

    private void UpdateProxyQueuePause()
    {
        if (_proxyQueue is null) return;
        var want = _playback.IsActive;
        if (_proxyQueue.Paused != want) _proxyQueue.Paused = want;
    }

    private void UpdateProxyStatus()
    {
        if (ProxyStatusPanel is null) return;
        var snap = _proxyQueue?.Snapshot;
        if (snap is { Active: true })
        {
            var pct = (int)Math.Round(Math.Clamp(snap.Progress, 0, 1) * 100);
            var text = string.Format(Loc["preview.proxy.generating"], snap.PresetName ?? "", snap.Index, Math.Max(1, snap.Total), pct);
            if (snap.Paused) text += " · " + Loc["preview.proxy.paused"];
            ProxyStatusText.Text = text;
            ProxyStatusText.ToolTip = Loc["preview.proxy.tooltip"];
            ProxyStatusPanel.Visibility = Visibility.Visible;
            ProxyCancelButton.Visibility = Visibility.Visible;
            ProxyCancelButton.Content = Loc["preview.proxy.cancel"];
            ProxyCancelButton.ToolTip = Loc["preview.proxy.cancelTip"];
        }
        else if (!string.IsNullOrEmpty(_proxyNotice))
        {
            ProxyStatusText.Text = _proxyNotice;
            ProxyStatusText.ToolTip = null;
            ProxyStatusPanel.Visibility = Visibility.Visible;
            ProxyCancelButton.Visibility = Visibility.Collapsed;
        }
        else
        {
            ProxyStatusPanel.Visibility = Visibility.Collapsed;
        }
    }

    private void ProxyCancelButton_Click(object sender, RoutedEventArgs e)
    {
        _proxyQueue?.CancelAll();
        _proxyNotice = Loc["preview.proxy.canceled"];
        UpdateProxyStatus();
    }

    private void BinRemove_Click(object sender, RoutedEventArgs e)
    {
        var selected = AssetList.SelectedItems.Cast<AssetRow>().ToList();
        if (selected.Count == 0) return;
        foreach (var row in selected)
        {
            _project.Assets.Remove(row.Asset);
            _rows.Remove(row);
            App.Log.Info("bin-remove", ("path", row.Asset.Path));
        }

        MarkDirty();
        UpdateBin();
        StatusText.Text = string.Format(Loc["status.removed"], selected.Count);
    }

    private void BinReveal_Click(object sender, RoutedEventArgs e)
    {
        var row = AssetList.SelectedItem as AssetRow ?? _rows.FirstOrDefault();
        if (row is null) return;
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{row.Asset.Path}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            App.Log.Error("reveal-failed", ("exception", ex));
        }
    }

    private void BinInsert_Click(object sender, RoutedEventArgs e) => InsertSelectedAssets();

    private void AssetList_MouseDoubleClick(object sender, MouseButtonEventArgs e) => InsertSelectedAssets();

    private void InsertSelectedAssets()
    {
        var rows = AssetList.SelectedItems.Cast<AssetRow>().ToList();
        if (rows.Count == 0) return;
        var inserted = 0;
        foreach (var row in rows)
        {
            try
            {
                InsertAsset(row.Asset);
                inserted++;
            }
            catch (Exception ex)
            {
                App.Log.Error("insert-asset-failed", ("path", row.Asset.Path), ("exception", ex));
            }
        }

        if (inserted > 0) StatusText.Text = string.Format(Loc["status.inserted"], inserted);
    }

    private void InsertAsset(Asset asset)
    {
        var trackId = asset.Kind == AssetKind.Audio ? "A1" : "V1";
        var kind = asset.Kind switch
        {
            AssetKind.Audio => ClipKind.Audio,
            AssetKind.Image => ClipKind.Image,
            _ => ClipKind.Video
        };
        var duration = kind == ClipKind.Image ? 5_000_000 : asset.DurationUs > 0 ? asset.DurationUs : 5_000_000;
        var clip = new Clip
        {
            AssetId = asset.Id,
            Kind = kind,
            Name = asset.Name,
            StartUs = Timeline.PlayheadUs,
            DurationUs = duration,
            SourceInUs = 0
        };
        _session.AddClip(trackId, clip);
        App.Log.Info("timeline-insert", ("asset", asset.Path), ("track", trackId), ("startUs", clip.StartUs), ("durationUs", duration));
    }

    private void BindSession()
    {
        _session = new EditSession(_project, _projectPath);
        _session.Changed += OnSessionChanged;
        _session.SelectionChanged += OnSessionChanged;
        _session.UndoStateChanged += OnSessionChanged;
        _session.Changed += OnDocumentChanged;
        Timeline.Session = _session;
        PreviewSurface.Session = _session;
        _scrubTimer.Stop();
        _lastScrubSeekMs = -1000;
        Timeline.PlayheadChanged += (_, _) =>
        {
            UpdatePlayheadText();
            if (_syncingPlayhead) return;
            if (_playback.IsActive)
            {
                _playback.Seek(Timeline.PlayheadUs);
                RequestPreview(Timeline.PlayheadUs, allowPausedScene: true);
            }
            else
            {
                // M6 scrub 节流：暂停态拖动时 ≤15 fps 出关键帧草图，松手后由尾部那次 seek 落定到准确帧。
                RequestScrubPreview(Timeline.PlayheadUs);
            }
            QueuePreheat();
        };
        Timeline.PlayheadUs = _project.Timeline.PlayheadUs;
        _nativeMediaClipId = null;
        _playback.Configure(_project, _ffmpegPath, App.Prefs, _proxiesDir);
        Timeline.ZoomToFit();
        UpdateTimelineUi();
        UpdatePlayheadText();
        UpdateProperties();
        RequestPreview(Timeline.PlayheadUs);
        QueuePreheat();
        _ = EnsureWaveformsAsync();
        // 换工程/首次打开：丢掉旧工程排队的转码任务，按新工程的素材重新排队（默认原画不起任务）。
        _proxyQueue?.ClearPending();
        SyncProxyQueue();
    }

    private void OnSessionChanged(object? sender, EventArgs e)
    {
        if (_session.IsDirty) MarkDirty();
        UpdateTimelineUi();
        UpdatePlayheadText();
        UpdateProperties();
        if (!_playback.IsActive)
        {
            RequestPreview(Timeline.PlayheadUs);
            QueuePreheat();
        }
    }

    private void OnDocumentChanged(object? sender, EventArgs e)
    {
        // 文档改了：预热/暂停会话的 snapshot 已作废，释放后重新出静帧并重新预热。
        if (!_playback.IsActive) _playback.Stop();
    }

    /// <summary>M6 预热点：播放头/文档变化停 150 ms 后，为当前位置预建原生会话（不启动时钟）。</summary>
    private void QueuePreheat()
    {
        _preheatTimer.Stop();
        _preheatIdleTimer.Stop();
        if (_session is null || _playback.IsActive || !_playback.NativeRequested) return;
        _preheatTimer.Start();
    }

    private void OnPreheatTimerTick(object? sender, EventArgs e)
    {
        _preheatTimer.Stop();
        if (_session is null || _playback.IsActive || _session.Document.Tracks.All(t => t.Clips.Count == 0)) return;
        _playback.Prepare(Timeline.PlayheadUs);
        if (_playback.HasPausedScene) _preheatIdleTimer.Start();
    }

    /// <summary>M6 §3.4：停播超时（30 s）释放预热会话的解码器/队列/音频预缓冲，省内存与显存；之后预览走旧的逐层静帧。</summary>
    private void OnPreheatIdleTimerTick(object? sender, EventArgs e)
    {
        _preheatIdleTimer.Stop();
        if (_session is null || _playback.IsActive) return;
        if (_playback.ReleaseIdle())
        {
            App.Log.Info("native-preheat-released", ("afterMs", 30000), ("atUs", Timeline.PlayheadUs));
            RequestPreview(Timeline.PlayheadUs);
        }
    }

    private void UpdateTimelineUi()
    {
        if (_session is null) return;
        var has = _session.HasSelection;
        var playhead = _session.Document.Timeline.PlayheadUs;
        var canSplit = has && _session.SelectedClips().Any(pair => playhead > pair.Clip.StartUs && playhead < pair.Clip.End);
        // 编辑菜单已移除（v0.2 UI-10），工具条按钮承担置灰矩阵（SPEC §3.6）
        UndoButton.IsEnabled = _session.CanUndo;
        RedoButton.IsEnabled = _session.CanRedo;
        SplitButton.IsEnabled = canSplit;
        DeleteButton.IsEnabled = has;
        DetachButton.IsEnabled = has && _session.SelectedClips().Any(pair => pair.Clip.Kind == ClipKind.Video && HasAudio(pair.Clip));
        MuteButton.IsEnabled = has;
        InButton.IsEnabled = true;
        OutButton.IsEnabled = true;
        var seq = _session.Document.Sequence;
        ClearInMenuItem.IsEnabled = seq.InPointUs.HasValue;
        ClearOutMenuItem.IsEnabled = seq.OutPointUs.HasValue;
        ClearInOutMenuItem.IsEnabled = seq.InPointUs.HasValue || seq.OutPointUs.HasValue;
        var clipCount = _session.Document.Tracks.Sum(t => t.Clips.Count);
        TimelineStats.Text = string.Format(Loc["timeline.stats"], clipCount, Timecode.FormatDuration(_session.Document.SequenceEndUs));
        var canPlay = clipCount > 0;
        PlayPauseButton.IsEnabled = canPlay;
        HomeButton.IsEnabled = canPlay;
        EndButton.IsEnabled = canPlay;
        PrevFrameButton.IsEnabled = canPlay;
        NextFrameButton.IsEnabled = canPlay;
        ExportMenuItem.IsEnabled = canPlay;
        ExportButton.IsEnabled = canPlay;
        if (!canPlay)
        {
            PreviewHint.Visibility = Visibility.Visible;
            PreviewHint.Text = Loc["preview.noSequence"];
        }
        UpdateScrollBar();
        UpdateVerticalScrollBar();
        UpdatePlaybackUi();
    }

    private void UpdatePlaybackUi()
    {
        var playing = _playback.IsActive;
        PlayPauseButton.Content = playing ? "⏸" : "▶";
        PlayPauseButton.ToolTip = playing ? Loc["preview.pause"] : Loc["preview.play"];
        PreviewStatus.Text = _playback.State switch
        {
            PlaybackState.Starting => Loc["preview.preparing"],
            PlaybackState.Playing => Loc["preview.statusPlaying"],
            PlaybackState.Ended => Loc["preview.statusEnded"],
            PlaybackState.Error => Loc["preview.error"],
            _ => ""
        };
    }

    private async Task EnsureWaveformsAsync()
    {
        if (_session is null) return;
        if (_waveformsRunning) { _waveformsDirty = true; return; }
        _waveformsRunning = true;
        try
        {
            do
            {
                _waveformsDirty = false;
                var dir = Path.Combine(App.Paths.UserDir, "cache", "waveforms");
                foreach (var asset in _session.Document.Assets.ToList())
                {
                    if (!asset.HasAudio || asset.Status != AssetStatus.Online || asset.Kind == AssetKind.Image) continue;
                    // M6 后台让路：播放期间不启动波形构建；已经在构建的由 StateChanged 取消，停播后再续。
                    while (_playback.IsActive) await Task.Delay(200);
                    var done = false;
                    while (!done)
                    {
                        var cts = new CancellationTokenSource();
                        _waveformCts = cts;
                        try
                        {
                            // 进程启动与管道读取都放到后台线程，避免在 UI 线程上同步 Start 造成停顿。
                            var peaks = await Task.Run(() => WaveformCache.LoadOrBuildAsync(_ffmpegPath, asset, dir, cts.Token));
                            if (cts.IsCancellationRequested || _playback.IsActive) { /* 被播放打断：等停播后重来 */
                                App.Log.Info("waveform-yielded", ("asset", asset.Id));
                            }
                            else
                            {
                                if (peaks.Length > 0) Timeline.SetWaveform(asset.Id, peaks);
                                done = true;
                            }
                        }
                        catch (Exception ex)
                        {
                            if (!cts.IsCancellationRequested)
                            {
                                App.Log.Warn("waveform-failed", ("asset", asset.Id), ("exception", ex.Message));
                                done = true;
                            }
                        }
                        finally
                        {
                            if (ReferenceEquals(_waveformCts, cts)) _waveformCts = null;
                            cts.Dispose();
                        }
                        if (!done) while (_playback.IsActive) await Task.Delay(200);
                    }
                }
            } while (_waveformsDirty && _session is not null);
        }
        finally
        {
            _waveformsRunning = false;
        }
    }

    private void UpdateProperties()
    {
        if (_session is null) return;
        var selected = _session.SelectedClips().ToList();
        _syncingProps = true;
        try
        {
            if (selected.Count == 1)
            {
                var (track, clip) = selected[0];
                _volumeClipId = clip.Id;
                _propsClipId = clip.Id;
                PropertyScroll.Visibility = Visibility.Visible;
                PropertyHint.Visibility = Visibility.Collapsed;
                PropName.Text = string.IsNullOrWhiteSpace(clip.Name) ? clip.Id : clip.Name;
                var kind = clip.Kind switch
                {
                    ClipKind.Audio => Loc["bin.kind.audio"],
                    ClipKind.Image => Loc["bin.kind.image"],
                    ClipKind.Text => Loc["bin.kind.text"],
                    _ => Loc["bin.kind.video"]
                };
                PropMeta.Text = $"{kind} · {Timecode.FormatDuration(clip.DurationUs)} · {TrackLabel(track)}";
                // I-72：拖动中不能回写滑块，否则 Thumb 每次只挪一小格
                if (!_volumeDragging || _volumeClipId != clip.Id)
                    VolumeSlider.Value = ClipVolume.Clamp(clip.VolumeDb);
                PropVolumeText.Text = FormatVolume(clip.VolumeDb);
                MuteCheck.IsChecked = clip.Muted;

                // ---- 变换（v0.2.0）：位置/缩放/旋转/不透明度/锚点 ----
                var seq = _session.Document.Sequence;
                var t = (clip.Transform ?? TransformState.Center(seq.Width, seq.Height)).Clone();
                t.Clamp();
                TransformSection.Visibility = Visibility.Visible;
                PropX.Text = Num(t.X);
                PropY.Text = Num(t.Y);
                PropScaleX.Text = Num(t.ScaleX * 100);
                PropScaleY.Text = Num(t.ScaleY * 100);
                PropRotation.Text = Num(t.Rotation);
                PropOpacity.Text = Num(t.Opacity * 100);
                PropAnchorX.Text = Num(t.AnchorX * 100);
                PropAnchorY.Text = Num(t.AnchorY * 100);

                var isText = clip.Kind == ClipKind.Text;
                TextSection.Visibility = isText ? Visibility.Visible : Visibility.Collapsed;
                if (isText && clip.Text is not null) FillTextProps(clip.Text);
            }
            else
            {
                _volumeClipId = null;
                _propsClipId = null;
                _textContentDirty = false;
                _textContentUndoBase = null;
                PropertyScroll.Visibility = Visibility.Collapsed;
                PropertyHint.Visibility = Visibility.Visible;
            }
        }
        finally
        {
            _syncingProps = false;
        }
    }

    private static string TrackLabel(Track track) => (track.Kind == TrackKind.Video ? "V" : "A") + track.Index;

    private static string FormatVolume(double db)
    {
        var v = ClipVolume.Clamp(db);
        var text = v.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);
        return (v > 0 ? "+" : "") + text + " dB";
    }

    private void VolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncingProps || _volumeClipId is null || _session is null) return;
        var db = ClipVolume.Clamp(e.NewValue);
        PropVolumeText.Text = FormatVolume(db);
        if (_volumeDragging)
        {
            _session.SetVolumeLive(_volumeClipId, db);
            return;
        }
        // 非拖动（键盘/点击）：让滑块停在 0.5 dB 的格子上
        if (Math.Abs(VolumeSlider.Value - db) > 1e-9)
        {
            _syncingProps = true;
            VolumeSlider.Value = db;
            _syncingProps = false;
        }
        _session.SetVolume(_volumeClipId, db);
    }

    // 鼠标滚轮：每格 0.5 dB（向上 = 增大），与键盘左右键同一套步进。
    private void VolumeSlider_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (_volumeClipId is null || _session is null) return;
        if (e.Delta != 0) StepVolume(e.Delta > 0 ? 1 : -1);
        e.Handled = true;
    }

    /// <summary>按 0.5 dB 步进调整当前选中剪辑的音量（键盘左右键 / 滚轮）。</summary>
    private void StepVolume(int steps)
    {
        if (_volumeClipId is null || _session is null) return;
        var db = ClipVolume.Step(VolumeSlider.Value, steps);
        _syncingProps = true;
        try { VolumeSlider.Value = db; }
        finally { _syncingProps = false; }
        _session.SetVolume(_volumeClipId, db);
        PropVolumeText.Text = FormatVolume(db);
        StatusText.Text = string.Format(Loc["status.volume"], FormatVolume(db));
    }

    private void VolumeSlider_DragStarted(object sender, DragStartedEventArgs e)
    {
        if (_volumeClipId is null) return;
        _volumeDragging = true;
        _volumeUndoBase = _session.CaptureState();
    }

    private void VolumeSlider_DragCompleted(object sender, DragCompletedEventArgs e)
    {
        _volumeDragging = false;
        if (VolumeSlider.Value != ClipVolume.Clamp(VolumeSlider.Value))
        {
            _syncingProps = true;
            VolumeSlider.Value = ClipVolume.Clamp(VolumeSlider.Value);
            _syncingProps = false;
        }
        if (_volumeUndoBase is null) return;
        _session.RecordUndoSnapshot(_volumeUndoBase);
        _volumeUndoBase = null;
        StatusText.Text = string.Format(Loc["status.volume"], PropVolumeText.Text);
    }

    private void PropMute_Click(object sender, RoutedEventArgs e)
    {
        if (_volumeClipId is null) return;
        _session.SetMuted(_volumeClipId, MuteCheck.IsChecked == true);
    }

    // ---------------- 变换与文字属性（v0.2.0） ----------------

    private static string Num(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);

    private static bool TryNum(string? text, out double value)
    {
        var s = (text ?? "").Trim();
        return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
               || double.TryParse(s, NumberStyles.Float, CultureInfo.CurrentCulture, out value);
    }

    private void BuildTextAlignCombo()
    {
        var was = _syncingProps;
        _syncingProps = true;
        try
        {
            PropTextAlign.Items.Clear();
            PropTextAlign.Items.Add(new ComboBoxItem { Content = Loc["text.align.left"], Tag = "left" });
            PropTextAlign.Items.Add(new ComboBoxItem { Content = Loc["text.align.center"], Tag = "center" });
            PropTextAlign.Items.Add(new ComboBoxItem { Content = Loc["text.align.right"], Tag = "right" });
            PropTextAlign.SelectedIndex = 1;
            PropFontFamily.Items.Clear();
            foreach (var f in new[] { "Microsoft YaHei UI", "Microsoft YaHei", "SimHei", "SimSun", "KaiTi", "FangSong", "Arial", "Segoe UI", "Consolas" })
                PropFontFamily.Items.Add(f);
        }
        finally
        {
            _syncingProps = was;
        }
    }

    private void FillTextProps(TextState st)
    {
        if (!PropTextContent.IsKeyboardFocusWithin) PropTextContent.Text = st.Content;
        if (!PropFontFamily.IsKeyboardFocusWithin)
        {
            if (!PropFontFamily.Items.Contains(st.FontFamily)) PropFontFamily.Items.Add(st.FontFamily);
            PropFontFamily.SelectedItem = st.FontFamily;
        }
        PropFontSize.Text = Num(st.FontSize);
        PropBold.IsChecked = st.Bold;
        PropItalic.IsChecked = st.Italic;
        PropLineSpacing.Text = Num(st.LineSpacing);
        for (var i = 0; i < PropTextAlign.Items.Count; i++)
        {
            if (PropTextAlign.Items[i] is ComboBoxItem { Tag: string tag } && tag == st.Alignment)
            {
                PropTextAlign.SelectedIndex = i;
                break;
            }
        }
        PropTextColor.Text = st.Color;
        PropStrokeEnabled.IsChecked = st.StrokeEnabled;
        PropStrokeColor.Text = st.StrokeColor;
        PropStrokeWidth.Text = Num(st.StrokeWidth);
        PropBackgroundEnabled.IsChecked = st.BackgroundEnabled;
        PropBackgroundColor.Text = st.BackgroundColor;
        PropShadowEnabled.IsChecked = st.ShadowEnabled;
        PropShadowColor.Text = st.ShadowColor;
        PropShadowDX.Text = Num(st.ShadowOffsetX);
        PropShadowDY.Text = Num(st.ShadowOffsetY);
        PropFillSwatch.Background = new SolidColorBrush(LayerGeometry.ParseColor(st.Color, Colors.White));
    }

    private (Clip Clip, TextState Text)? SelectedText()
    {
        if (_session is null || _propsClipId is null) return null;
        foreach (var (_, c) in _session.SelectedClips())
        {
            if (c.Id == _propsClipId && c.Kind == ClipKind.Text && c.Text is not null) return (c, c.Text);
        }
        return null;
    }

    private TransformState? SelectedTransform()
    {
        if (_session is null || _propsClipId is null) return null;
        foreach (var (_, c) in _session.SelectedClips())
        {
            if (c.Id != _propsClipId) continue;
            var seq = _session.Document.Sequence;
            var t = (c.Transform ?? TransformState.Center(seq.Width, seq.Height)).Clone();
            t.Clamp();
            return t;
        }
        return null;
    }

    private static bool SameTransform(TransformState a, TransformState b) =>
        Math.Abs(a.X - b.X) < 1e-6 && Math.Abs(a.Y - b.Y) < 1e-6 &&
        Math.Abs(a.ScaleX - b.ScaleX) < 1e-9 && Math.Abs(a.ScaleY - b.ScaleY) < 1e-9 &&
        Math.Abs(a.Rotation - b.Rotation) < 1e-9 && Math.Abs(a.Opacity - b.Opacity) < 1e-9 &&
        Math.Abs(a.AnchorX - b.AnchorX) < 1e-9 && Math.Abs(a.AnchorY - b.AnchorY) < 1e-9;

    private static bool SameText(TextState a, TextState b) =>
        a.Content == b.Content && a.FontFamily == b.FontFamily && Math.Abs(a.FontSize - b.FontSize) < 1e-9 &&
        a.Bold == b.Bold && a.Italic == b.Italic && a.Color == b.Color && a.Alignment == b.Alignment &&
        Math.Abs(a.LetterSpacing - b.LetterSpacing) < 1e-9 && Math.Abs(a.LineSpacing - b.LineSpacing) < 1e-9 &&
        a.StrokeEnabled == b.StrokeEnabled && a.StrokeColor == b.StrokeColor && Math.Abs(a.StrokeWidth - b.StrokeWidth) < 1e-9 &&
        a.BackgroundEnabled == b.BackgroundEnabled && a.BackgroundColor == b.BackgroundColor &&
        Math.Abs(a.BackgroundPadding - b.BackgroundPadding) < 1e-9 && a.ShadowEnabled == b.ShadowEnabled &&
        a.ShadowColor == b.ShadowColor && Math.Abs(a.ShadowOffsetX - b.ShadowOffsetX) < 1e-9 &&
        Math.Abs(a.ShadowOffsetY - b.ShadowOffsetY) < 1e-9;

    private void ApplyTransformInputs()
    {
        if (_syncingProps || _session is null || _propsClipId is null) return;
        var cur = SelectedTransform();
        if (cur is null) return;
        if (!TryNum(PropX.Text, out var x) || !TryNum(PropY.Text, out var y) ||
            !TryNum(PropScaleX.Text, out var sx) || !TryNum(PropScaleY.Text, out var sy) ||
            !TryNum(PropRotation.Text, out var rot) || !TryNum(PropOpacity.Text, out var op) ||
            !TryNum(PropAnchorX.Text, out var ax) || !TryNum(PropAnchorY.Text, out var ay))
        {
            UpdateProperties();
            return;
        }
        var next = new TransformState
        {
            X = x, Y = y, ScaleX = sx / 100.0, ScaleY = sy / 100.0, Rotation = rot,
            Opacity = op / 100.0, AnchorX = ax / 100.0, AnchorY = ay / 100.0
        };
        next.Clamp();
        if (SameTransform(cur, next))
        {
            UpdateProperties();
            return;
        }
        _session.SetTransform(_propsClipId, next);
        StatusText.Text = Loc["status.transform"];
        UpdateProperties();
        Timeline.InvalidateVisual();
    }

    private void TransformBox_LostFocus(object sender, RoutedEventArgs e) => ApplyTransformInputs();

    private void TransformBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            ApplyTransformInputs();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            UpdateProperties();
            e.Handled = true;
        }
    }

    private void ResetTransform_Click(object sender, RoutedEventArgs e)
    {
        if (_session is null || _propsClipId is null) return;
        var seq = _session.Document.Sequence;
        _session.SetTransform(_propsClipId, TransformState.Center(seq.Width, seq.Height));
        StatusText.Text = Loc["status.transform"];
        UpdateProperties();
        Timeline.InvalidateVisual();
    }

    private void ApplyTextInputs()
    {
        if (_syncingProps || _session is null || _propsClipId is null) return;
        var sel = SelectedText();
        if (sel is null) return;
        var cur = sel.Value.Text.Clone();
        cur.Clamp();
        var next = cur.Clone();
        if (!PropTextContent.IsKeyboardFocusWithin) next.Content = PropTextContent.Text ?? "";
        var font = PropFontFamily.Text?.Trim();
        if (!string.IsNullOrEmpty(font)) next.FontFamily = font;
        if (TryNum(PropFontSize.Text, out var fs)) next.FontSize = fs;
        next.Bold = PropBold.IsChecked == true;
        next.Italic = PropItalic.IsChecked == true;
        if (TryNum(PropLineSpacing.Text, out var ls)) next.LineSpacing = ls;
        if (PropTextAlign.SelectedItem is ComboBoxItem { Tag: string align }) next.Alignment = align;
        next.Color = PropTextColor.Text?.Trim() ?? cur.Color;
        next.StrokeEnabled = PropStrokeEnabled.IsChecked == true;
        next.StrokeColor = PropStrokeColor.Text?.Trim() ?? cur.StrokeColor;
        if (TryNum(PropStrokeWidth.Text, out var sw)) next.StrokeWidth = sw;
        next.BackgroundEnabled = PropBackgroundEnabled.IsChecked == true;
        next.BackgroundColor = PropBackgroundColor.Text?.Trim() ?? cur.BackgroundColor;
        next.ShadowEnabled = PropShadowEnabled.IsChecked == true;
        next.ShadowColor = PropShadowColor.Text?.Trim() ?? cur.ShadowColor;
        if (TryNum(PropShadowDX.Text, out var dx)) next.ShadowOffsetX = dx;
        if (TryNum(PropShadowDY.Text, out var dy)) next.ShadowOffsetY = dy;
        next.Clamp();
        if (SameText(cur, next))
        {
            UpdateProperties();
            return;
        }
        _session.SetText(_propsClipId, next);
        StatusText.Text = Loc["status.text"];
        UpdateProperties();
    }

    private void PropTextNumber_LostFocus(object sender, RoutedEventArgs e) => ApplyTextInputs();

    private void PropTextNumber_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            ApplyTextInputs();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            UpdateProperties();
            e.Handled = true;
        }
    }

    private void PropTextContent_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_syncingProps || _session is null || _propsClipId is null) return;
        var sel = SelectedText();
        if (sel is null) return;
        if (_textContentUndoBase is null) _textContentUndoBase = _session.CaptureState();
        _textContentDirty = true;
        var next = sel.Value.Text.Clone();
        next.Content = PropTextContent.Text ?? "";
        next.Clamp();
        _session.SetTextLive(_propsClipId, next);
    }

    private void PropTextContent_LostFocus(object sender, RoutedEventArgs e)
    {
        if (_session is null) return;
        if (_textContentDirty && _textContentUndoBase is not null)
        {
            _session.RecordUndoSnapshot(_textContentUndoBase);
            _textContentDirty = false;
            _textContentUndoBase = null;
            StatusText.Text = Loc["status.text"];
        }
        ApplyTextInputs();
    }

    private void PropFontFamily_SelectionChanged(object sender, SelectionChangedEventArgs e) => ApplyTextInputs();

    private void PropFontFamily_LostFocus(object sender, RoutedEventArgs e) => ApplyTextInputs();

    private void PropTextStyle_Click(object sender, RoutedEventArgs e) => ApplyTextInputs();

    private void PropTextAlign_SelectionChanged(object sender, SelectionChangedEventArgs e) => ApplyTextInputs();

    private void AddText_Click(object sender, RoutedEventArgs e) => AddTextAtPlayhead();

    private void AddTextAtPlayhead()
    {
        if (_session is null) return;
        var clip = _session.AddText(Timeline.PlayheadUs);
        StatusText.Text = Loc["status.textAdded"];
        _ = clip;
    }

    private void AddRow(AssetRow row)
    {
        _rows.Add(row);
        row.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(AssetRow.Thumbnail) && row.Thumbnail is not null)
                Timeline.SetThumbnail(row.Asset.Id, row.Thumbnail);
        };
        _ = row.Thumbnail; // 触发懒加载；加载完通过 PropertyChanged 推给时间轴
    }

    // ---------------- 素材箱拖到时间轴（v0.2 UI-1） ----------------

    private void AssetList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _binDragStart = e.GetPosition(AssetList);
        _binDragRow = (e.OriginalSource as DependencyObject) is { } src
            ? ItemsControl.ContainerFromElement(AssetList, src) is ListBoxItem item ? item.DataContext as AssetRow : null
            : null;
    }

    private void AssetList_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _binDragRow is null) return;
        var delta = e.GetPosition(AssetList) - _binDragStart;
        if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        var row = _binDragRow;
        _binDragRow = null;
        var data = new DataObject(Controls.TimelineControl.AssetDragFormat, row.Asset.Id);
        DragDrop.DoDragDrop(AssetList, data, DragDropEffects.Copy);
    }

    // ---------------- 预览来源：原画 / 代理预设（Alpha_v0.9.2，与 issue #2 一起） ----------------

    /// <summary>按偏好里的预设顺序重建下拉：第一项恒为「原画」，其后是设置页排好序的代理预设。</summary>
    private void UpdateSourceCombo()
    {
        if (SourceCombo is null) return;
        _syncingSource = true;
        try
        {
            SourceCombo.Items.Clear();
            AddSourceItem(Preferences.SourceOriginal, Loc["preview.source.original"]);
            foreach (var preset in App.Prefs.ProxyPresets) AddSourceItem(preset.Id, preset.Name);
            var active = App.Prefs.ActivePreset;
            SourceCombo.SelectedIndex = active is null ? 0 : Math.Max(0, FindSourceIndex(active.Id));
        }
        finally
        {
            _syncingSource = false;
        }
    }

    private void AddSourceItem(string id, string label)
    {
        SourceCombo.Items.Add(new ComboBoxItem { Content = label, Tag = id });
    }

    private int FindSourceIndex(string? id)
    {
        if (id is null) return -1;
        for (var i = 0; i < SourceCombo.Items.Count; i++)
            if (SourceCombo.Items[i] is ComboBoxItem { Tag: string tag } && string.Equals(tag, id, StringComparison.OrdinalIgnoreCase)) return i;
        return -1;
    }

    private void SourceCombo_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (SourceCombo.IsDropDownOpen) return;
        SourceCombo.IsDropDownOpen = true;
        SourceCombo.Focus();
        e.Handled = true;
    }

    private void SourceCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingSource || SourceCombo.SelectedItem is not ComboBoxItem { Tag: string id }) return;
        SetPreviewSource(id);
    }

    /// <summary>与设置页共用同一条保存路径：写偏好 → 触发 PreviewSettingsChanged → 主窗立即刷新。</summary>
    private void SetPreviewSource(string id)
    {
        var cur = App.Prefs.PreviewSource ?? Preferences.SourceOriginal;
        if (string.Equals(cur, id, StringComparison.OrdinalIgnoreCase)) return;
        App.Prefs.PreviewSource = id;
        App.Log.Info("preview-source", ("source", id));
        App.SavePreviewSettings();
    }

    private void OnPreviewSettingsChanged(object? sender, EventArgs e)
    {
        if (Dispatcher.CheckAccess()) ApplyPreviewSettingsChanged();
        else Dispatcher.BeginInvoke(new Action(ApplyPreviewSettingsChanged));
    }

    /// <summary>设置页或快捷栏改了预览设置之后：选择框、队列、当前画面立刻对齐。</summary>
    private void ApplyPreviewSettingsChanged()
    {
        _proxyNotice = null;
        UpdateSourceCombo();
        SyncProxyQueue();
        RefreshPreviewForSourceChange();
        UpdateProxyStatus();
    }

    private void RefreshPreviewForSourceChange()
    {
        if (_session is null) return;
        if (_playback.IsActive) EnsurePlaybackVideo();
        else RequestPreview(Timeline.PlayheadUs);
    }

    private void OnPlaybackPosition()
    {
        _syncingPlayhead = true;
        try
        {
            Timeline.PlayheadUs = _playback.PositionUs;
        }
        finally
        {
            _syncingPlayhead = false;
        }
        UpdatePlayheadText();
        if (_playback.IsActive) EnsurePlaybackVideo();
        else PreviewStatus.Text = "";
    }

    private void OnPlaybackState()
    {
        UpdatePlaybackUi();
        if (_playback.State == PlaybackState.Playing) EnsurePlaybackVideo();
        else StopPlaybackVideo();
        UpdateProxyQueuePause();
        UpdateProxyStatus();
        if (_playback.IsActive)
        {
            // M6 后台让路：播放中挂起波形构建（波形 ffmpeg 让出 CPU/IO），停播后由 Stopped 分支续跑。
            _preheatIdleTimer.Stop();
            _waveformCts?.Cancel();
        }
        if (_playback.State == PlaybackState.Stopped)
        {
            // M6：暂停后原生会话还在时保留最后一张场景合成帧（与播放同源，不闪回逐层静帧）；
            // 会话已释放（Stop / 回退）才由 RefreshPreviewAsync 抽帧重建。
            if (_playback.UseNativePreview && _playback.HasPausedScene && _playback.NativeImage is { } pausedScene)
            {
                PreviewSurface.SceneImage = pausedScene;
            }
            else
            {
                RequestPreview(_playback.PositionUs);
            }
            _ = EnsureWaveformsAsync();
        }
        if (_playback.State == PlaybackState.Ended)
        {
            _syncingPlayhead = true;
            try
            {
                Timeline.PlayheadUs = _session.Document.SequenceEndUs;
            }
            finally
            {
                _syncingPlayhead = false;
            }
            RequestPreview(Timeline.PlayheadUs);
            UpdatePlayheadText();
        }
    }

    private void TogglePlayback()
    {
        if (_session is null) return;
        if (_session.Document.Tracks.All(t => t.Clips.Count == 0)) return;
        _playback.Toggle(Timeline.PlayheadUs);
        if (_playback.IsActive)
        {
            _previewGeneration++; // 取消暂停态挂起的抽帧
            var plan = SequenceComposition.BuildAudioMix(_session.Document, Timeline.PlayheadUs);
            App.Log.Info("playback-start", ("fromUs", Timeline.PlayheadUs), ("audio", plan is null ? "none" : "mix"), ("started", _playback.AudioStarted), ("error", _playback.AudioError ?? ""), ("native", _playback.UseNativePreview), ("nativeErr", _playback.NativeError));
            if (!string.IsNullOrEmpty(_playback.AudioError))
                StatusText.Text = Loc["preview.audioError"];
        }
        else
        {
            App.Log.Info("playback-stop", ("atUs", Timeline.PlayheadUs), ("audioError", _playback.AudioError ?? ""), ("peak", Math.Round(_playback.AudioPeak, 4)), ("audioPosUs", _playback.AudioPositionUs), ("audioErr", _playback.AudioLastError.Length > 300 ? _playback.AudioLastError[^300..].Replace("\n", " | ") : _playback.AudioLastError.Replace("\n", " | ")), ("native", _playback.NativeSummary));
            QueuePreheat();
        }
    }

    /// <summary>
    /// 逐帧步进。必须「帧号 ± n 再换算」而不是「当前位置 + 一帧 × n」：
    /// 30fps 下一帧 = 33333µs（截断），连加 30 次只到 999990µs，
    /// 显示层 UsToFrame 会把 999990 判成第 29 帧，于是 00:00:01:00 永远按不到。
    /// </summary>
    private void StepFrames(int frames)
    {
        if (_session is null) return;
        if (_playback.IsActive) _playback.Pause();
        var fps = _session.Document.FrameRate;
        var endFrame = fps.UsToFrame(_session.Document.SequenceEndUs);
        // 用四舍五入到最近帧：第 1 帧的微秒是截断值 33333，UsToFrame 会判回第 0 帧 → 步进卡死在第 1 帧。
        var targetFrame = Math.Clamp(fps.UsToFrameRounded(Timeline.PlayheadUs) + frames, 0, Math.Max(0, endFrame));
        Timeline.PlayheadUs = fps.FrameToUs(targetFrame);
        Timeline.ScrollToPlayhead();
    }

    private void SeekTo(long us)
    {
        if (_session is null) return;
        if (_playback.IsActive) _playback.Pause();
        Timeline.PlayheadUs = Math.Clamp(us, 0, _session.Document.SequenceEndUs);
        Timeline.ScrollToPlayhead();
    }

    private void PlayPauseButton_Click(object sender, RoutedEventArgs e) => TogglePlayback();

    private void PrevFrameButton_Click(object sender, RoutedEventArgs e) => StepFrames(-1);

    private void NextFrameButton_Click(object sender, RoutedEventArgs e) => StepFrames(1);

    private void HomeButton_Click(object sender, RoutedEventArgs e) => SeekTo(0);

    private void EndButton_Click(object sender, RoutedEventArgs e)
    {
        if (_session is not null) SeekTo(_session.Document.SequenceEndUs);
    }

    private void RequestPreview(long us, bool allowPausedScene = false)
    {
        if (_session is null || PreviewSurface is null) return;
        PreviewSurface.TimeUs = us;
        if (_playback.IsActive) { EnsurePlaybackVideo(); return; }
        // M6 scrub 引擎化：播放头拖动/定位时，暂停态也优先走同一个原生会话出场景静帧（不回退旧抽帧）。
        if (allowPausedScene && _playback.SeekPausedStill(us))
        {
            _previewGeneration++; // 取消挂起的旧逐层静帧
            _previewLoadedMedia.Clear();
            if (_playback.NativeImage is { } scene) PreviewSurface.SceneImage = scene;
            PreviewHint.Visibility = Visibility.Collapsed;
            return;
        }
        _ = RefreshPreviewAsync(us);
    }

    /// <summary>
    /// M6 scrub 节流（≤15 fps）：暂停态拖动播放头/步进时，至多每 67 ms 向引擎发一次 seek；
    /// 间隔内的多次移动只记下最新位置，由定时器补一次（尾部那次即松手后的准确落定）。
    /// 首次移动立即发，单击定位不增加延迟。
    /// </summary>
    private void RequestScrubPreview(long us)
    {
        if (_session is null) return;
        long now = Environment.TickCount64;
        if (now - _lastScrubSeekMs >= ScrubIntervalMs)
        {
            _scrubTimer.Stop();
            _lastScrubSeekMs = now;
            RequestPreview(us, allowPausedScene: true);
            return;
        }
        if (!_scrubTimer.IsEnabled) _scrubTimer.Start();
    }

    private void OnScrubTimerTick(object? sender, EventArgs e)
    {
        _scrubTimer.Stop();
        if (_session is null || _playback.IsActive) return;
        _lastScrubSeekMs = Environment.TickCount64;
        RequestPreview(Timeline.PlayheadUs, allowPausedScene: true);
    }

    // 暂停态：按图层合成（v0.2.0）。底层视频抽帧 → Surface 按剪辑 ID 收帧；图片直接读文件；文字由 Surface 现画。
    private async Task RefreshPreviewAsync(long us)
    {
        if (_session is null) return;
        var document = _session.Document;
        var generation = ++_previewGeneration;
        ClearNativeMedia();
        if (document.Tracks.All(t => t.Clips.Count == 0))
        {
            ShowBlack(Loc["preview.noSequence"]);
            return;
        }
        var layers = SequenceComposition.VisualLayersAt(document, us);
        if (layers.Count == 0)
        {
            if (SequenceComposition.HasOfflineMediaAt(document, us)) ShowBlack(Loc["preview.offline"]);
            else ShowGapBlack();
            return;
        }
        PreviewHint.Visibility = Visibility.Collapsed;
        var ids = layers.Where(l => l.Clip.Kind != ClipKind.Text).Select(l => l.Clip.Id).ToHashSet();
        foreach (var key in _previewLoadedMedia.Where(k => !ids.Contains(k)).ToList())
        {
            _previewLoadedMedia.Remove(key);
            PreviewSurface.SetMedia(key, null);
        }
        foreach (var layer in layers)
        {
            var clip = layer.Clip;
            if (clip.Kind == ClipKind.Text) continue;
            var asset = layer.Asset;
            if (asset is null || asset.Status != AssetStatus.Online) continue;
            if (clip.Kind == ClipKind.Image || !asset.HasVideo)
            {
                if (_previewLoadedMedia.Add(clip.Id))
                {
                    var bmp = LoadBitmap(asset.Path);
                    if (bmp is not null) PreviewSurface.SetMedia(clip.Id, bmp);
                }
                continue;
            }
            try
            {
                var sourceUs = SequenceComposition.SourcePosition(layer, us);
                var resolution = PreviewSourceResolver.Resolve(asset, App.Prefs, _proxiesDir);
                var (width, height) = PausedPreviewSize(resolution, asset);
                var file = await _frames.ExtractAsync(resolution.Path, sourceUs, width, height, CancellationToken.None);
                if (generation != _previewGeneration || file is null) continue;
                var bmp = LoadBitmap(file);
                if (bmp is null) continue;
                _previewLoadedMedia.Add(clip.Id);
                PreviewSurface.SetMedia(clip.Id, bmp);
            }
            catch
            {
                // 单层抽帧失败不影响其它图层
            }
        }
    }

    /// <summary>原画（未生成代理时）最多解码到 1080p 画布：4K 源不直接抽 4K 帧，缓存放得下，观感仍是原画。</summary>
    private const int OriginalDecodeWidth = 1920;
    private const int OriginalDecodeHeight = 1080;

    /// <summary>某一层当前来源的帧画布：代理=其规格画布；原画=按素材比例适配到 1080p 上限（只缩不放）。</summary>
    private (int Width, int Height) PausedPreviewSize(PreviewResolution resolution, Asset asset)
    {
        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(this);
        var panelW = (PreviewSurface.ActualWidth > 8 ? PreviewSurface.ActualWidth : 1280) * dpi.DpiScaleX;
        var panelH = (PreviewSurface.ActualHeight > 8 ? PreviewSurface.ActualHeight : 720) * dpi.DpiScaleY;
        var (maxW, maxH) = SourceCanvasSize(resolution, asset);
        return (Math.Max(2, (int)Math.Clamp(panelW, 320, Math.Max(320, maxW)) & ~1),
                Math.Max(2, (int)Math.Clamp(panelH, 180, Math.Max(180, maxH)) & ~1));
    }

    /// <summary>来源画布尺寸：代理沿用代理文件的宽高；原画按素材比例适配 1080p 上限（与旧「高/自动」同口径）。</summary>
    private static (int Width, int Height) SourceCanvasSize(PreviewResolution resolution, Asset asset)
    {
        if (resolution.IsProxy)
            return (Math.Max(2, resolution.CanvasWidth & ~1), Math.Max(2, resolution.CanvasHeight & ~1));
        var (w, h) = VideoPumpPolicy.FitFrameSize(OriginalDecodeWidth, OriginalDecodeHeight, asset.Width ?? 0, asset.Height ?? 0);
        return (Math.Max(2, w), Math.Max(2, h));
    }

    private static BitmapImage? LoadBitmap(string path)
    {
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.UriSource = new Uri(path, UriKind.Absolute);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch
        {
            return null;
        }
    }

    // ---------------- 播放期的视频帧泵（v0.3 UI-1） ----------------

    private void EnsurePlaybackVideo()
    {
        if (_session is null) return;
        if (!_playback.IsActive) { StopPlaybackVideo(); return; }
        var document = _session.Document;
        var position = _playback.PositionUs;
        PreviewSurface.TimeUs = position; // 文字/图片图层随播放刷新
        var layers = SequenceComposition.VisualLayersAt(document, position);
        if (layers.Count == 0)
        {
            StopPlaybackVideo();
            if (SequenceComposition.HasOfflineMediaAt(document, position)) ShowBlack(Loc["preview.offline"]);
            else ShowGapBlack();
            return;
        }

        // M5（计划 §10）：原生引擎输出整幅场景合成画面（多视频层 + 图片 + 文字 + 变换/透明度），
        // Surface 只铺这一张 D3DImage（仍叠加选择手柄）；旧 FFmpeg 帧泵与逐层媒体加载都不启动。
        if (_playback.UseNativePreview && _playback.NativeImage is { } nativeImage)
        {
            if (_nativeMediaClipId is not null) ClearNativeMedia();
            _previewLoadedMedia.Clear();
            PreviewSurface.SceneImage = nativeImage;
            PreviewHint.Visibility = Visibility.Collapsed;
            return;
        }

        // 不再可见的媒体从 Surface 摘掉
        var visible = layers.Where(l => l.Clip.Kind != ClipKind.Text).Select(l => l.Clip.Id).ToHashSet();
        foreach (var key in _previewLoadedMedia.Where(k => !visible.Contains(k)).ToList())
        {
            _previewLoadedMedia.Remove(key);
            PreviewSurface.SetMedia(key, null);
        }
        FrameSource? video = null;
        foreach (var layer in layers)
        {
            var clip = layer.Clip;
            if (clip.Kind == ClipKind.Text) continue;
            var layerAsset = layer.Asset;
            if (layerAsset is null || layerAsset.Status != AssetStatus.Online) continue;
            if (clip.Kind == ClipKind.Image || !layerAsset.HasVideo)
            {
                // 播放期每 33ms 会走到这里：同一张图片已经显示就不要再重读文件（I-71）。
                if (_previewLoadedMedia.Add(clip.Id))
                {
                    var bmp = LoadBitmap(layerAsset.Path);
                    if (bmp is not null) PreviewSurface.SetMedia(clip.Id, bmp);
                }
                continue;
            }
            video ??= layer;
        }
        if (video is null)
        {
            StopPlaybackVideo();
            return;
        }
        // 来源由「预览来源」决定：原画 → 1080p 上限适配画布；代理 → 代理规格画布（I-121：不写死 16:9）。
        var asset = video.Asset!;
        var resolution = PreviewSourceResolver.Resolve(asset, App.Prefs, _proxiesDir);
        var (width, height) = SourceCanvasSize(resolution, asset);
        var sourceUs = SequenceComposition.SourcePosition(video, position);
        // 同一剪辑、同一尺寸、同一来源文件且源时间没跑偏（<300ms）才复用正在跑的泵（I-70：不要按时间重起）。
        if (_videoPump is not null && _videoPumpClipId == video.Clip.Id &&
            _videoPumpWidth == width && _videoPumpHeight == height &&
            string.Equals(_videoPumpPath, resolution.Path, StringComparison.OrdinalIgnoreCase))
        {
            var predicted = _videoPumpSourceUs + (position - _videoPumpPositionUs);
            if (Math.Abs(predicted - sourceUs) < 300_000) return;
        }
        StartPlaybackVideo(video, sourceUs, position, width, height, resolution.Path);
    }

    private void StartPlaybackVideo(LiteCut.Core.Media.FrameSource source, long sourceUs, long positionUs, int width, int height, string mediaPath)
    {
        var clipId = source.Clip.Id;
        // 换剪辑：旧泵的帧不能再落到新图层上
        if (_videoPumpClipId is not null && _videoPumpClipId != clipId)
        {
            PreviewSurface.SetMedia(_videoPumpClipId, null);
            _previewLoadedMedia.Remove(_videoPumpClipId);
        }
        StopPlaybackVideo();
        var pump = new PlaybackVideoPump();
        pump.FrameReady += frame => Dispatcher.BeginInvoke(new Action(() =>
        {
            PreviewSurface.SetMedia(clipId, frame);
            PreviewHint.Visibility = Visibility.Collapsed;
        }));
        pump.Failed += error => Dispatcher.BeginInvoke(new Action(() =>
        {
            App.Log.Warn("video-pump-failed", ("error", error));
            ShowBlack(Loc["preview.error"]);
            StatusText.Text = error;
        }));
        App.Log.Info("video-pump-start", ("clip", source.Clip.Id), ("sourceUs", sourceUs),
            ("positionUs", positionUs), ("width", width), ("height", height), ("media", mediaPath));
        pump.Start(_ffmpegPath, mediaPath, sourceUs, width, height, 30);
        _videoPump = pump;
        _videoPumpPath = mediaPath;
        _videoPumpClipId = source.Clip.Id;
        _videoPumpWidth = width;
        _videoPumpHeight = height;
        _videoPumpSourceUs = sourceUs;
        _videoPumpPositionUs = positionUs;
    }

    private void StopPlaybackVideo()
    {
        _videoPump?.Dispose();
        _videoPump = null;
        _videoPumpClipId = null;
        _videoPumpWidth = 0;
        _videoPumpHeight = 0;
        _videoPumpSourceUs = 0;
        _videoPumpPositionUs = 0;
        _videoPumpPath = null;
    }

    private void ShowBlack(string hint)
    {
        _previewLoadedMedia.Clear();
        _nativeMediaClipId = null;
        PreviewSurface.SceneImage = null;
        PreviewSurface.ClearMedia();
        PreviewHint.Text = hint;
        PreviewHint.Visibility = Visibility.Visible;
    }

    private void ShowGapBlack()
    {
        // 时间轴空隙就是纯黑（v0.2 UI-3）：不显示任何文字提示。
        _previewLoadedMedia.Clear();
        _nativeMediaClipId = null;
        PreviewSurface.SceneImage = null;
        PreviewSurface.ClearMedia();
        PreviewHint.Visibility = Visibility.Collapsed;
    }

    /// <summary>把原生引擎挂上去的 D3DImage 从 Surface 摘掉（回到暂停态静帧前调用）。</summary>
    private void ClearNativeMedia()
    {
        PreviewSurface.SceneImage = null;
        if (_nativeMediaClipId is null) return;
        var id = _nativeMediaClipId;
        _nativeMediaClipId = null;
        _previewLoadedMedia.Remove(id);
        PreviewSurface.SetMedia(id, null);
    }

    private void UpdatePlayheadText()
    {
        if (_session is null) return;
        PreviewTimecode.Text = Timecode.Format(Timeline.PlayheadUs, _session.Document.FrameRate);
    }

    private bool HasAudio(Clip clip)
    {
        var asset = _session.Document.Assets.FirstOrDefault(a => a.Id == clip.AssetId);
        return asset?.HasAudio == true;
    }

    private void DeleteSelection()
    {
        if (_session is null) return;
        if (_session.DeleteSelection() > 0) StatusText.Text = Loc["status.deleted"];
    }

    private void ToggleMuteSelection()
    {
        if (_session is null) return;
        var clips = _session.SelectedClips().ToList();
        if (clips.Count == 0) return;
        var mute = clips.Any(pair => !pair.Clip.Muted);
        foreach (var (_, clip) in clips) _session.SetMuted(clip.Id, mute);
        StatusText.Text = Loc["status.muteApplied"];
    }

    private void MenuUndo_Click(object sender, RoutedEventArgs e) => _session.Undo();

    private void MenuRedo_Click(object sender, RoutedEventArgs e) => _session.Redo();

    private void MenuDelete_Click(object sender, RoutedEventArgs e) => DeleteSelection();

    private void MenuSplit_Click(object sender, RoutedEventArgs e) => Timeline.SplitAtPlayhead();

    private void MenuMute_Click(object sender, RoutedEventArgs e) => ToggleMuteSelection();

    // ---------- 入点/出点（SPEC §2 剪辑菜单；D09 导出范围） ----------

    private void MenuSetIn_Click(object sender, RoutedEventArgs e)
    {
        if (_session is null) return;
        _session.SetInPoint(Timeline.PlayheadUs);
        StatusText.Text = Loc["status.setIn"];
        UpdateTimelineUi();
        Timeline.InvalidateVisual();
    }

    private void MenuSetOut_Click(object sender, RoutedEventArgs e)
    {
        if (_session is null) return;
        _session.SetOutPoint(Timeline.PlayheadUs);
        StatusText.Text = Loc["status.setOut"];
        UpdateTimelineUi();
        Timeline.InvalidateVisual();
    }

    private void MenuClearIn_Click(object sender, RoutedEventArgs e)
    {
        if (_session is null) return;
        _session.ClearInOut(clearIn: true, clearOut: false);
        StatusText.Text = Loc["status.clearIn"];
        UpdateTimelineUi();
        Timeline.InvalidateVisual();
    }

    private void MenuClearOut_Click(object sender, RoutedEventArgs e)
    {
        if (_session is null) return;
        _session.ClearInOut(clearIn: false, clearOut: true);
        StatusText.Text = Loc["status.clearOut"];
        UpdateTimelineUi();
        Timeline.InvalidateVisual();
    }

    private void MenuClearInOut_Click(object sender, RoutedEventArgs e)
    {
        if (_session is null) return;
        _session.ClearInOut();
        StatusText.Text = Loc["status.clearInOut"];
        UpdateTimelineUi();
        Timeline.InvalidateVisual();
    }

    private void MenuGapPrev_Click(object sender, RoutedEventArgs e) => JumpGap(-1);

    private void MenuGapNext_Click(object sender, RoutedEventArgs e) => JumpGap(1);

    // ---------- 剪贴板（SPEC §2 编辑菜单：剪切/复制/粘贴） ----------

    private void MenuCut_Click(object sender, RoutedEventArgs e) => CopyThenCut();

    private void MenuCopy_Click(object sender, RoutedEventArgs e) => CopySelection();

    private void MenuPaste_Click(object sender, RoutedEventArgs e) => PasteSelection();

    private void CopySelection()
    {
        var count = _session.CopySelection();
        StatusText.Text = count > 0
            ? string.Format(Loc["status.copied"], count)
            : Loc["status.clipboardEmpty"];
        UpdateTimelineUi(); // 复制改变粘贴可用性
    }

    private void CopyThenCut()
    {
        var count = _session.CutSelection();
        StatusText.Text = count > 0
            ? string.Format(Loc["status.cut"], count)
            : Loc["status.clipboardEmpty"];
    }

    private void PasteSelection(bool insert = false)
    {
        var count = _session.PasteAt(Timeline.PlayheadUs, insert);
        StatusText.Text = count > 0
            ? string.Format(Loc[insert ? "status.pastedInserted" : "status.pasted"], count)
            : Loc["status.clipboardEmpty"];
    }

    private void RippleDeleteSelection()
    {
        if (_session is null) return;
        var count = _session.RippleDeleteSelection();
        if (count > 0) StatusText.Text = string.Format(Loc["status.rippleDeleted"], count);
    }
    private void MenuDetachAudio_Click(object sender, RoutedEventArgs e)
    {
        var video = _session.SelectedClips().Select(pair => pair.Clip)
            .FirstOrDefault(c => c.Kind == ClipKind.Video && HasAudio(c) && !c.AudioDetached);
        if (video is null)
        {
            StatusText.Text = Loc["status.notYet"];
            return;
        }

        var created = _session.DetachAudio(video.Id);
        if (created is null)
        {
            StatusText.Text = Loc["status.notYet"];
            return;
        }

        App.Log.Info("detach-audio", ("clip", video.Id), ("audio", created.Id));
        StatusText.Text = Loc["status.detached"];
    }


    private void MenuMoveToTrack_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { Tag: string trackId }) return;
        var moves = new List<EditSession.ClipMove>();
        foreach (var (track, clip) in _session.SelectedClips().ToList())
        {
            var target = _session.Document.Tracks.FirstOrDefault(t => t.Id == trackId);
            if (target is null) continue;
            if (target.Kind != track.Kind)
            {
                StatusText.Text = Loc["status.trackKindMismatch"];
                return;
            }

            moves.Add(new EditSession.ClipMove(clip.Id, trackId, clip.StartUs));
        }

        if (moves.Count == 0) return;
        _session.MoveClips(moves);
        StatusText.Text = string.Format(Loc["status.moved"], moves.Count);
    }

    private void AssetList_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        // 未选中任何素材时不弹菜单
        if (AssetList.SelectedItems.Count == 0)
        {
            e.Handled = true;
            return;
        }

        if (AssetList.ContextMenu?.Items.Count > 0 && AssetList.ContextMenu.Items[0] is MenuItem insert)
            insert.IsEnabled = true;
    }

    // ---------- 工程 ----------

    private void MarkDirty()
    {
        if (_dirty) return;
        _dirty = true;
        UpdateTexts();
    }

    private void UpdateDirty()
    {
        if (_projectPath is not null) App.Prefs.AddRecent(_projectPath);
        UpdateTexts();
    }

    private bool ConfirmDiscard()
    {
        if (!_dirty) return true;
        var result = MessageBox.Show(
            string.Format(Loc["dlg.unsaved.body"], DisplayName),
            Loc["dlg.unsaved.title"], MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        return result switch
        {
            MessageBoxResult.Yes => SaveProject(saveAs: false),
            MessageBoxResult.No => true,
            _ => false
        };
    }

    private void NewProject()
    {
        if (!ConfirmDiscard()) return;
        _project = NewDocument();
        _projectPath = null;
        BindSession();
        _rows.Clear();
        foreach (var asset in _project.Assets) AddRow(new AssetRow(asset, App.Probe));
        _dirty = false;
        UpdateTexts();
        UpdateBin();
        StatusText.Text = Loc["status.noProject"];
        App.Log.Info("project-new");
    }

    private void OpenProject()
    {
        if (!ConfirmDiscard()) return;
        var all = Loc["dlg.filter.all"];
        var dlg = new OpenFileDialog
        {
            Title = Loc["menu.file.open"],
            Filter = $"{Loc["dlg.filter.project"]} (*.lcproj)|*.lcproj|{all}|*.*"
        };
        if (dlg.ShowDialog(this) != true) return;
        LoadProject(dlg.FileName);
    }

    /// <summary>命令行/文件关联入口（M2 起可用），也供 OpenProject 复用。</summary>
    /// <summary>资源管理器右键入口：把文件直接导入素材箱（SPEC M7）。</summary>
    public async void ImportFromShell(IEnumerable<string> paths)
    {
        var list = paths.Where(File.Exists).ToList();
        if (list.Count == 0) return;

        // 多个文件从资源管理器“打开”时先问一句：进素材箱，还是依次插入时间轴。（v0.3 UI-4）
        if (list.Count > 1)
        {
            var answer = MessageBox.Show(
                Loc.Format("shell.multiAsk", list.Count),
                Title, MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (answer == MessageBoxResult.Yes)
            {
                await ImportToTimelineAsync(list);
                return;
            }
        }

        await AddFilesAsync(list);
        MarkDirty();
        StatusText.Text = string.Format(Loc["bin.imported"], list.Count);
    }

    private async Task ImportToTimelineAsync(List<string> files)
    {
        if (_session is null) return;
        var assets = await ImportFilesAsync(files);
        if (assets.Count == 0) return;
        var cursor = Timeline.PlayheadUs;
        var added = 0;
        foreach (var asset in assets)
        {
            var kind = asset.Kind switch
            {
                AssetKind.Audio => ClipKind.Audio,
                AssetKind.Image => ClipKind.Image,
                _ => ClipKind.Video
            };
            var track = _session.Document.Tracks.LastOrDefault(t =>
                t.Kind == (kind == ClipKind.Audio ? TrackKind.Audio : TrackKind.Video));
            if (track is null)
            {
                try { track = _session.CreateTrack(kind == ClipKind.Audio ? TrackKind.Audio : TrackKind.Video); }
                catch (InvalidOperationException ex) { StatusText.Text = ex.Message; break; }
            }

            var duration = kind == ClipKind.Image ? 5_000_000 : asset.DurationUs > 0 ? asset.DurationUs : 5_000_000;
            _session.AddClip(track.Id, new Clip
            {
                AssetId = asset.Id,
                Kind = kind,
                Name = asset.Name,
                StartUs = cursor,
                DurationUs = duration,
                SourceInUs = 0
            });
            cursor += duration;
            added++;
        }

        if (added > 0)
        {
            MarkDirty();
            UpdateTimelineUi();
            StatusText.Text = string.Format(Loc["status.inserted"], added);
        }
    }
    public void OpenProjectFromPath(string path) => LoadProject(path);

    private void LoadProject(string path)
    {
        try
        {
            var result = ProjectStore.Load(path);
            _project = result.Document;
            _projectPath = path;
            BindSession();
            _rows.Clear();
            foreach (var asset in _project.Assets) AddRow(new AssetRow(asset, App.Probe));
            _dirty = false;
            App.Prefs.AddRecent(path);
            UpdateTexts();
            UpdateBin();
            StatusText.Text = Loc["status.saved"];
            App.Log.Info("project-open", ("path", path), ("warnings", result.Warnings.Count));
        }
        catch (Exception ex)
        {
            App.Log.Error("project-open-failed", ("path", path), ("exception", ex));
            MessageBox.Show(string.Format(Loc["err.open"], ex.Message), Loc["dlg.error.title"],
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private bool SaveProject(bool saveAs)
    {
        var path = _projectPath;
        if (saveAs || path is null)
        {
            var all = Loc["dlg.filter.all"];
            var dlg = new SaveFileDialog
            {
                Title = Loc["menu.file.save"],
                Filter = $"{Loc["dlg.filter.project"]} (*.lcproj)|*.lcproj|{all}|*.*",
                DefaultExt = ".lcproj",
                AddExtension = true,
                FileName = string.IsNullOrWhiteSpace(DisplayName) ? AppInfo.Name : DisplayName + ".lcproj"
            };
            if (dlg.ShowDialog(this) != true) return false;
            path = dlg.FileName;
        }

        try
        {
            ProjectStore.Save(_project, path);
            _projectPath = path;
            _dirty = false;
            App.Prefs.AddRecent(path);
            _session.MarkSavedWithoutEvent(path);
            UpdateTexts();
            StatusText.Text = Loc["status.saved"];
            App.Log.Info("project-save", ("path", path));
            return true;
        }
        catch (Exception ex)
        {
            App.Log.Error("project-save-failed", ("path", path), ("exception", ex));
            MessageBox.Show(string.Format(Loc["err.save"], ex.Message), Loc["dlg.error.title"],
                MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
    }

    // ---------- 菜单命令 ----------

    private void MenuNew_Click(object sender, RoutedEventArgs e) => NewProject();

    private void MenuOpen_Click(object sender, RoutedEventArgs e) => OpenProject();

    private void MenuSave_Click(object sender, RoutedEventArgs e) => SaveProject(saveAs: false);

    private void MenuSaveAs_Click(object sender, RoutedEventArgs e) => SaveProject(saveAs: true);

    private void MenuImport_Click(object sender, RoutedEventArgs e) => ImportDialog();

    private void MenuExport_Click(object sender, RoutedEventArgs e)
    {
        if (!_project.HasClips)
        {
            StatusText.Text = Loc["export.noSequence"];
            return;
        }

        if (_playback.State == PlaybackState.Playing) TogglePlayback();
        var seq = _project.Sequence;
        var hasInOut = seq.InPointUs.HasValue && seq.OutPointUs.HasValue && seq.OutPointUs > seq.InPointUs;
        var dialog = new ExportWindow(_project, _ffmpegPath, hasInOut) { Owner = this };
        dialog.ShowDialog();
        if (dialog.Exported && dialog.ExportedPath != null)
        {
            StatusText.Text = Loc.Format("status.exported", Path.GetFileName(dialog.ExportedPath));
            App.Log.Info("export-done", ("path", dialog.ExportedPath));
        }
        else
        {
            UpdateTimelineUi();
        }
    }

    private void MenuExit_Click(object sender, RoutedEventArgs e) => Close();

    private void TitleMin_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void TitleMax_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void TitleClose_Click(object sender, RoutedEventArgs e) => Close();


    // ---------------- 资源管理器拖入时间轴（v0.3 UI-2） ----------------

    private void OnTimelineFilesDropped(object? sender, TimelineControl.FilesDropEventArgs e) => _ = ImportDroppedFilesAsync(e.Files, e.Position);

    private async Task ImportDroppedFilesAsync(string[] files, Point position)
    {
        if (_session is null) return;
        var assets = await ImportFilesAsync(files);
        if (assets.Count == 0) return;

        var time = Math.Max(0, Timeline.TimeAtX(position.X));
        var cursor = time;
        var added = 0;
        var videoTrack = Timeline.TrackAtPoint(position) is { Kind: TrackKind.Video } vt ? vt : null;
        var audioTrack = Timeline.TrackAtPoint(position) is { Kind: TrackKind.Audio } at ? at : null;
        foreach (var asset in assets)
        {
            var kind = asset.Kind switch
            {
                AssetKind.Audio => ClipKind.Audio,
                AssetKind.Image => ClipKind.Image,
                _ => ClipKind.Video
            };
            var track = kind == ClipKind.Audio
                ? audioTrack ?? _session.Document.Tracks.LastOrDefault(t => t.Kind == TrackKind.Audio)
                : videoTrack ?? _session.Document.Tracks.LastOrDefault(t => t.Kind == TrackKind.Video);
            if (track is null)
            {
                try { track = _session.CreateTrack(kind == ClipKind.Audio ? TrackKind.Audio : TrackKind.Video); }
                catch (InvalidOperationException ex) { StatusText.Text = ex.Message; break; }
                if (kind == ClipKind.Audio) audioTrack = track; else videoTrack = track;
            }

            var duration = kind == ClipKind.Image ? 5_000_000 : asset.DurationUs > 0 ? asset.DurationUs : 5_000_000;
            var clip = new Clip
            {
                AssetId = asset.Id,
                Kind = kind,
                Name = asset.Name,
                StartUs = cursor,
                DurationUs = duration,
                SourceInUs = 0
            };
            _session.AddClip(track.Id, clip);
            cursor += duration;
            added++;
        }

        if (added > 0)
        {
            MarkDirty();
            UpdateTimelineUi();
            StatusText.Text = string.Format(Loc["status.inserted"], added);
        }
    }

    // ---------------- 时间轴：轨道/缩放/滚动（v0.3 UI-2） ----------------

    private bool _syncingScroll;

    private void AddVideoTrack_Click(object sender, RoutedEventArgs e) => AddTrack(TrackKind.Video);

    private void AddAudioTrack_Click(object sender, RoutedEventArgs e) => AddTrack(TrackKind.Audio);

    private void AddTrack(TrackKind kind)
    {
        if (_session is null) return;
        try
        {
            _session.CreateTrack(kind);
            StatusText.Text = Loc["status.trackAdded"];
            UpdateTimelineUi();
            UpdateScrollBar();
            Timeline.ScrollToPlayhead();
        }
        catch (InvalidOperationException ex)
        {
            StatusText.Text = ex.Message;
        }
    }

    private void ZoomIn_Click(object sender, RoutedEventArgs e)
    {
        Timeline.ZoomIn();
        UpdateScrollBar();
    }

    private void ZoomOut_Click(object sender, RoutedEventArgs e)
    {
        Timeline.ZoomOut();
        UpdateScrollBar();
    }

    private void TimelineScroll_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncingScroll || Timeline is null) return;
        Timeline.ScrollToPixels(e.NewValue);
    }

    private void UpdateScrollBar()
    {
        if (TimelineScroll is null || Timeline is null) return;
        var max = Math.Max(1, Timeline.TotalScrollWidthPx);
        _syncingScroll = true;
        try
        {
            TimelineScroll.Maximum = max;
            TimelineScroll.ViewportSize = Math.Max(1, Timeline.VisibleWidthPx);
            TimelineScroll.LargeChange = Math.Max(1, Timeline.VisibleWidthPx * 0.9);
            TimelineScroll.SmallChange = 20;
            TimelineScroll.Value = Math.Min(Timeline.ScrollOffsetPx, max);
        }
        finally
        {
            _syncingScroll = false;
        }
    }

    private void TimelineVScroll_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncingVScroll || Timeline is null) return;
        Timeline.VerticalOffset = e.NewValue;
    }

    private void UpdateVerticalScrollBar()
    {
        if (TimelineVScroll is null || Timeline is null) return;
        var max = Timeline.VerticalMaximum;
        _syncingVScroll = true;
        try
        {
            TimelineVScroll.Visibility = max > 0.5 ? Visibility.Visible : Visibility.Collapsed;
            TimelineVScroll.Maximum = Math.Max(1, max);
            TimelineVScroll.ViewportSize = Math.Max(1, Timeline.VerticalViewport);
            TimelineVScroll.LargeChange = Math.Max(1, Timeline.VerticalViewport * 0.9);
            TimelineVScroll.SmallChange = 24;
            TimelineVScroll.Value = Math.Min(Timeline.VerticalOffset, max);
        }
        finally
        {
            _syncingVScroll = false;
        }
    }

    private void MenuSettings_Click(object sender, RoutedEventArgs e) => OpenSettings(0);

    private void MenuSelfCheck_Click(object sender, RoutedEventArgs e) => OpenSettings(2);

    private void MenuAbout_Click(object sender, RoutedEventArgs e) => OpenSettings(3);

    private void OpenSettings(int category)
    {
        var window = new SettingsWindow(category) { Owner = this };
        window.ShowDialog();
        UpdateTexts();
        UpdateSelfCheckText();
    }

    private void MenuOpenLogs_Click(object sender, RoutedEventArgs e) => OpenLogs();

    private void OpenLogs()
    {
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{App.Log.LogFilePath}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            App.Log.Error("open-logs-failed", ("exception", ex));
        }
    }

    // ---------- 拖放 ----------

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void Window_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] files) return;
        var p = e.GetPosition(Timeline);
        if (_session is not null && p.X >= 0 && p.Y >= 0 && p.X <= Timeline.ActualWidth && p.Y <= Timeline.ActualHeight)
            _ = ImportDroppedFilesAsync(files, p);
        else
            _ = AddFilesAsync(files);
    }

    // ---------- 快捷键与关闭 ----------

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.OriginalSource is TextBoxBase) return;
        var ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        var shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        var alt = Keyboard.Modifiers.HasFlag(ModifierKeys.Alt);
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        // 音量滑块有焦点时：左右键按 0.5 dB 调音量（而不是逐帧移动），上下键不再改音量。
        if (!ctrl && VolumeSlider.IsKeyboardFocusWithin)
        {
            if (key is Key.Left or Key.Right)
            {
                StepVolume(key == Key.Left ? -1 : 1);
                e.Handled = true;
                return;
            }
            if (key is Key.Up or Key.Down)
            {
                e.Handled = true;
                return;
            }
        }
        var frame = _session.Document.FrameRate.FrameDurationUs;
        if (ctrl)
        {
            switch (key)
            {
                // ---- v0.9.0 阶段 B：PR 编辑快捷键 ----
                case Key.Left when alt && shift:
                    RippleTrimSelection(inPoint: true, -1);
                    e.Handled = true;
                    break;
                case Key.Right when alt && shift:
                    RippleTrimSelection(inPoint: true, 1);
                    e.Handled = true;
                    break;
                case Key.Left when alt:
                    SlipSelection(-1);
                    e.Handled = true;
                    break;
                case Key.Right when alt:
                    SlipSelection(1);
                    e.Handled = true;
                    break;
                case Key.Left:
                    RippleTrimSelection(inPoint: false, shift ? -5 : -1);
                    e.Handled = true;
                    break;
                case Key.Right:
                    RippleTrimSelection(inPoint: false, shift ? 5 : 1);
                    e.Handled = true;
                    break;
                case Key.D9:
                    CycleTargetTrack(TrackKind.Video);
                    e.Handled = true;
                    break;
                case Key.D0:
                    CycleTargetTrack(TrackKind.Audio);
                    e.Handled = true;
                    break;
                case Key.OemSemicolon when shift:
                    JumpGap(-1);
                    e.Handled = true;
                    break;
                case Key.I when shift:
                    MenuClearIn_Click(this, new RoutedEventArgs());
                    e.Handled = true;
                    break;
                case Key.O when shift:
                    MenuClearOut_Click(this, new RoutedEventArgs());
                    e.Handled = true;
                    break;
                case Key.N:
                    NewProject();
                    e.Handled = true;
                    break;
                case Key.O:
                    OpenProject();
                    e.Handled = true;
                    break;
                case Key.S:
                    SaveProject(shift);
                    e.Handled = true;
                    break;
                case Key.I:
                    ImportDialog();
                    e.Handled = true;
                    break;
                case Key.OemComma:
                    OpenSettings(0);
                    e.Handled = true;
                    break;
                case Key.Z:
                    if (shift) _session.Redo();
                    else _session.Undo();
                    e.Handled = true;
                    break;
                case Key.Y:
                    _session.Redo();
                    e.Handled = true;
                    break;
                case Key.K:
                    Timeline.SplitAtPlayhead();
                    e.Handled = true;
                    break;
                case Key.D when shift:
                    MenuDetachAudio_Click(this, new RoutedEventArgs());
                    e.Handled = true;
                    break;
                case Key.A:
                    _session.SelectAll();
                    e.Handled = true;
                    break;
                case Key.X when shift:
                    MenuClearInOut_Click(this, new RoutedEventArgs());
                    e.Handled = true;
                    break;
                case Key.X:
                    CopyThenCut();
                    e.Handled = true;
                    break;
                case Key.C:
                    CopySelection();
                    e.Handled = true;
                    break;
                case Key.V:
                    PasteSelection(shift);
                    e.Handled = true;
                    break;
            }

            return;
        }

        // v0.9.0 A4：Alt+←/→ 滑动（Slide，不带 Ctrl；Ctrl+Alt+←/→ 是滑移 Slip）。
        if (alt && key is Key.Left or Key.Right)
        {
            SlideSelection(shift ? (key == Key.Left ? -5 : 5) : (key == Key.Left ? -1 : 1));
            e.Handled = true;
            return;
        }

        switch (key)
        {
            case Key.Q:
                RippleTrimPrevToPlayhead();
                e.Handled = true;
                break;
            case Key.W:
                RippleTrimNextToPlayhead();
                e.Handled = true;
                break;
            case Key.E:
                ExtendSelectionToPlayhead();
                e.Handled = true;
                break;
            case Key.OemSemicolon when shift:
                JumpGap(1);
                e.Handled = true;
                break;
            case Key.Delete:
                if (shift) RippleDeleteSelection();
                else DeleteSelection();
                e.Handled = true;
                break;
            case Key.I:
                MenuSetIn_Click(this, new RoutedEventArgs());
                e.Handled = true;
                break;
            case Key.O:
                MenuSetOut_Click(this, new RoutedEventArgs());
                e.Handled = true;
                break;
            case Key.S:
                ToggleMuteSelection();
                e.Handled = true;
                break;
            case Key.T:
                AddTextAtPlayhead();
                e.Handled = true;
                break;
            case Key.Home:
                SeekTo(0);
                e.Handled = true;
                break;
            case Key.End:
                SeekTo(_session.Document.SequenceEndUs);
                e.Handled = true;
                break;
            case Key.Left:
                StepFrames(shift ? -5 : -1);
                e.Handled = true;
                break;
            case Key.Right:
                StepFrames(shift ? 5 : 1);
                e.Handled = true;
                break;
            case Key.OemPlus:
            case Key.Add:
                Timeline.ZoomIn();
                e.Handled = true;
                break;
            case Key.OemMinus:
            case Key.Subtract:
                Timeline.ZoomOut();
                e.Handled = true;
                break;
            case Key.OemComma:
                JumpEditPoint(-1);
                e.Handled = true;
                break;
            case Key.OemPeriod:
                JumpEditPoint(1);
                e.Handled = true;
                break;
            case Key.Space:
                TogglePlayback();
                e.Handled = true;
                break;
        }
    }

    private void JumpEditPoint(int direction)
    {
        if (_session is null) return;
        var target = direction < 0
            ? EditPoints.Previous(_session.Document, Timeline.PlayheadUs)
            : EditPoints.Next(_session.Document, Timeline.PlayheadUs);
        if (target is not null) SeekTo(target.Value);
    }

    // ---------------- v0.9.0 阶段 B：PR 编辑模型快捷键 ----------------

    /// <summary>Ctrl+←/→ = 选中剪辑出点逐帧波纹修剪（Shift ×5 帧）；Ctrl+Alt+Shift+←/→ = 入点逐帧波纹修剪。</summary>
    private void RippleTrimSelection(bool inPoint, int frames)
    {
        if (_session is null) return;
        var selected = _session.SelectedClips().FirstOrDefault();
        if (selected.Clip is null)
        {
            StatusText.Text = Loc["status.noSelection"];
            return;
        }
        if (_playback.IsActive) _playback.Pause();
        var deltaUs = _session.Document.FrameRate.FrameDurationUs * frames;
        var ok = inPoint
            ? _session.RippleTrimStart(selected.Clip.Id, deltaUs)
            : _session.RippleTrimEnd(selected.Clip.Id, deltaUs);
        StatusText.Text = ok
            ? string.Format(Loc[inPoint ? "status.trimIn" : "status.trimOut"], frames)
            : Loc["status.trimBlocked"];
    }

    /// <summary>Ctrl+Alt+←/→ = 滑移（Slip，只换素材内容，不动位置与时长）。</summary>
    private void SlipSelection(int frames)
    {
        if (_session is null) return;
        var selected = _session.SelectedClips().FirstOrDefault();
        if (selected.Clip is null)
        {
            StatusText.Text = Loc["status.noSelection"];
            return;
        }
        if (_playback.IsActive) _playback.Pause();
        var deltaUs = _session.Document.FrameRate.FrameDurationUs * frames;
        var ok = _session.Slip(selected.Clip.Id, deltaUs);
        StatusText.Text = ok ? string.Format(Loc["status.slip"], frames) : Loc["status.trimBlocked"];
    }

    /// <summary>Alt+←/→ = 滑动（Slide，需左右紧邻；Shift ×5 帧）。</summary>
    private void SlideSelection(int frames)
    {
        if (_session is null) return;
        var selected = _session.SelectedClips().FirstOrDefault();
        if (selected.Clip is null)
        {
            StatusText.Text = Loc["status.noSelection"];
            return;
        }
        if (_playback.IsActive) _playback.Pause();
        var deltaUs = _session.Document.FrameRate.FrameDurationUs * frames;
        var ok = _session.Slide(selected.Clip.Id, deltaUs);
        StatusText.Text = ok ? string.Format(Loc["status.slide"], frames) : Loc["status.slideBlocked"];
    }

    private void RippleTrimPrevToPlayhead()
    {
        if (_session is null) return;
        if (_playback.IsActive) _playback.Pause();
        var ok = _session.RippleTrimPrevEditToPlayhead();
        StatusText.Text = ok ? Loc["status.ripplePrev"] : Loc["status.rippleTrimBlocked"];
    }

    private void RippleTrimNextToPlayhead()
    {
        if (_session is null) return;
        if (_playback.IsActive) _playback.Pause();
        var ok = _session.RippleTrimNextEditToPlayhead();
        StatusText.Text = ok ? Loc["status.rippleNext"] : Loc["status.rippleTrimBlocked"];
    }

    private void ExtendSelectionToPlayhead()
    {
        if (_session is null) return;
        if (_playback.IsActive) _playback.Pause();
        var count = _session.ExtendSelectedToPlayhead();
        StatusText.Text = count > 0
            ? string.Format(Loc["status.extend"], count)
            : Loc["status.extendBlocked"];
    }

    /// <summary>Shift+; 下一个空隙、Ctrl+Shift+; 上一个空隙：跳到空隙起点（A9）。</summary>
    private void JumpGap(int direction)
    {
        if (_session is null) return;
        var at = Timeline.PlayheadUs;
        var target = direction > 0 ? _session.FindNextGap(at) : _session.FindPrevGap(at);
        if (target is null)
        {
            StatusText.Text = Loc["status.noGap"];
            return;
        }
        SeekTo(target.Value);
        StatusText.Text = Loc["status.gapJumped"];
    }

    /// <summary>Ctrl+9 / Ctrl+0：在同类轨道间循环切换目标轨（A7）。</summary>
    private void CycleTargetTrack(TrackKind kind)
    {
        if (_session is null) return;
        var tracks = _session.Document.Tracks.Where(t => t.Kind == kind).OrderBy(t => t.Index).ToList();
        if (tracks.Count == 0) return;
        var current = kind == TrackKind.Video ? _session.Document.Timeline.TargetVideo : _session.Document.Timeline.TargetAudio;
        var at = tracks.FindIndex(t => t.Index == current);
        var next = tracks[(at + 1) % tracks.Count];
        _session.SetTarget(kind, next.Index);
        StatusText.Text = string.Format(Loc["status.targetSet"], (kind == TrackKind.Video ? "V" : "A") + next.Index);
    }

    private void NudgePlayhead(long deltaUs)
    {
        Timeline.PlayheadUs = Math.Max(0, Timeline.PlayheadUs + deltaUs);
        Timeline.ScrollToPlayhead();
    }
    private void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e)
    {
        if (!ConfirmDiscard())
        {
            e.Cancel = true;
            return;
        }
        StopPlaybackVideo();
        if (_proxyQueue is not null)
        {
            _proxyQueue.Changed -= OnProxyQueueChanged;
            _proxyQueue.Finished -= OnProxyJobFinished;
            _proxyQueue.Dispose();
            _proxyQueue = null;
        }
        App.PreviewSettingsChanged -= OnPreviewSettingsChanged;
        _playback.Dispose();
        _frames.Clear();
    }
}
