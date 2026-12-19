using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using LiteCut.App.I18n;
using LiteCut.Core.Editing;
using LiteCut.Core.Media;
using LiteCut.Core.Model;
using LiteCut.Core.Time;
using PlacementMode = System.Windows.Controls.Primitives.PlacementMode;
using Track = LiteCut.Core.Model.Track;

namespace LiteCut.App.Controls;

/// <summary>
/// 时间轴控件（M3）：V2/V1/A1/A2 四轨、标尺、播放头、剪辑块、选中/框选、
/// 拖动（含跨轨）、左右边缘修剪、右键菜单、缩放与横向滚动。
/// 只通过 <see cref="EditSession"/> 改数据；本控件不直接改模型。
/// </summary>
public sealed class TimelineControl : FrameworkElement
{
    private const double HeaderWidth = 96;
    private const double RulerHeight = 24;
    private const double RowHeight = 56;
    private const double TrackGap = 2;
    private const double EdgeGrip = 10;
    private const double DragThreshold = 4;
    private const double SnapTolerancePx = 12;
    private const double MinClipPx = 3;
    private const double FontSize = 11;

    private EditSession? _session;
    private long _playheadUs;
    private double _pxPerSecond = 24;
    private long _scrollUs;
    private bool _snapEnabled = true;
    private double _vOffset;

    private readonly Dictionary<string, Brush> _brushes = new();
    private readonly Dictionary<string, float[]> _waveforms = new();
    private readonly Dictionary<string, ImageSource> _thumbnails = new();
    private Typeface? _typeface;
    private double _pixelsPerDip = 1;

    private DragMode _mode = DragMode.None;
    private Point _pressPoint;
    private long _pressUs;
    private Hit? _hit;
    private List<Ghost> _ghosts = new();
    private List<(Clip Clip, Track Track, long StartUs)> _moveOrigin = new();
    private Rect _marquee;
    private Track? _pointerTrack;
    private bool _additive;
    private bool _rejectedMove;
    private string? _hoverTrackId;
    private int _hoverHeaderButton; // 0 无，1 显示/静音按钮，2 删除按钮
    // v0.9.0 A3：交界处 Alt+拖动 = 滚动修剪（Roll）。记录交界轨道/编辑点/按下位置。
    private string? _rollTrackId;
    private long _rollEditUs;
    private long _rollPressUs;

    private static readonly Brush ToggleHoverFill = Frozen(Color.FromArgb(64, 120, 230, 150));
    private static readonly Brush ToggleHoverBorder = Frozen(Color.FromArgb(210, 120, 230, 150));
    private static readonly Brush DeleteHoverFill = Frozen(Color.FromArgb(64, 255, 110, 110));
    private static readonly Brush DeleteHoverBorder = Frozen(Color.FromArgb(210, 255, 110, 110));

    private static Brush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private enum DragMode
    {
        None,
        PendingEmpty,
        PendingClip,
        Scrub,
        Marquee,
        Move,
        TrimStart,
        TrimEnd,
        Roll
    }

    private sealed record Hit(Track Track, Clip Clip, bool NearStart, bool NearEnd);

    private sealed record Ghost(Clip Clip, Track Track, long StartUs, long DurationUs, bool IsTrim);

    public TimelineControl()
    {
        Focusable = true;
        ClipToBounds = true;
        AllowDrop = true;
        Cursor = Cursors.Arrow;
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;
    }

    // ---------------- 公共接口 ----------------

    /// <summary>是否绘制波形（序列 → 显示波形，默认开）。</summary>
    public bool ShowWaveforms { get; set; } = true;

    /// <summary>波形缓存生成完成后注入（按素材 ID）。</summary>
    public void SetWaveform(string assetId, float[]? peaks)
    {
        if (string.IsNullOrEmpty(assetId) || peaks is null || peaks.Length == 0) return;
        _waveforms[assetId] = peaks;
        if (Dispatcher.CheckAccess()) InvalidateVisual();
        else Dispatcher.InvokeAsync(InvalidateVisual);
    }

    /// <summary>素材缩略图（素材箱缩略图加载完成后注入，按素材 ID）。</summary>
    public void SetThumbnail(string assetId, ImageSource? image)
    {
        if (string.IsNullOrEmpty(assetId) || image is null) return;
        _thumbnails[assetId] = image;
        InvalidateVisual();
    }

    public EditSession? Session
    {
        get => _session;
        set
        {
            if (ReferenceEquals(_session, value)) return;
            if (_session is not null)
            {
                _session.Changed -= OnSessionChanged;
                _session.SelectionChanged -= OnSessionChanged;
                _session.UndoStateChanged -= OnSessionChanged;
            }

            _session = value;
            if (_session is not null)
            {
                _session.Changed += OnSessionChanged;
                _session.SelectionChanged += OnSessionChanged;
                _session.UndoStateChanged += OnSessionChanged;
                _playheadUs = Math.Max(0, _session.Document.Timeline.PlayheadUs);
                _pxPerSecond = Math.Clamp(_session.Document.Timeline.ZoomPxPerSec, 4, 400);
                _scrollUs = Math.Max(0, _session.Document.Timeline.ScrollUs);
                _snapEnabled = _session.Document.Timeline.SnapEnabled;
            }

            InvalidateVisual();
        }
    }

    public long PlayheadUs
    {
        get => _playheadUs;
        set
        {
            var clamped = Math.Clamp(value, 0, MaxScrollUs + 86_400_000_000L);
            if (clamped == _playheadUs) return;
            _playheadUs = clamped;
            if (_session is not null) _session.Document.Timeline.PlayheadUs = clamped;
            PlayheadChanged?.Invoke(this, EventArgs.Empty);
            InvalidateVisual();
        }
    }

    public double PixelsPerSecond
    {
        get => _pxPerSecond;
        set
        {
            var clamped = Math.Clamp(value, 4, 400);
            if (Math.Abs(clamped - _pxPerSecond) < 0.01) return;
            _pxPerSecond = clamped;
            if (_session is not null) _session.Document.Timeline.ZoomPxPerSec = clamped;
            InvalidateVisual();
            ScrollMetricsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public bool SnapEnabled
    {
        get => _snapEnabled;
        set
        {
            _snapEnabled = value;
            if (_session is not null) _session.Document.Timeline.SnapEnabled = value;
        }
    }

    public event EventHandler? PlayheadChanged;
    public event EventHandler<string>? StatusMessage;

    public void ZoomIn() => ZoomAt(PlayheadUs, 1.25);

    public void ZoomOut() => ZoomAt(PlayheadUs, 1 / 1.25);

    public void ZoomToFit()
    {
        if (_session is null) return;
        var end = _session.Document.SequenceEndUs;
        var seconds = Math.Max(10, end / 1_000_000.0);
        var width = Math.Max(200, ActualWidth - HeaderWidth - 24);
        PixelsPerSecond = width / seconds;
        _scrollUs = 0;
        InvalidateVisual();
    }

    public void ScrollByPixels(double dx)
    {
        var deltaUs = (long)(dx / _pxPerSecond * 1_000_000);
        _scrollUs = Math.Clamp(_scrollUs + deltaUs, 0, MaxScrollUs);
        if (_session is not null) _session.Document.Timeline.ScrollUs = _scrollUs;
        InvalidateVisual();
        ScrollMetricsChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ScrollToPlayhead() => EnsureVisible(PlayheadUs);

    public long MaxScrollUsPublic => MaxScrollUs;

    public long ScrollOffsetUs
    {
        get => _scrollUs;
        set
        {
            var clamped = Math.Clamp(value, 0, MaxScrollUs);
            if (clamped == _scrollUs) return;
            _scrollUs = clamped;
            if (_session is not null) _session.Document.Timeline.ScrollUs = clamped;
            InvalidateVisual();
            ScrollMetricsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public event EventHandler? ScrollMetricsChanged;

    // ---------------- 纵向滚动（v0.2.0） ----------------

    /// <summary>轨道区纵向滚动偏移（像素）；只影响轨道行/轨道头，标尺固定在顶部。</summary>
    public double VerticalOffset
    {
        get => _vOffset;
        set
        {
            var max = VerticalMaximum;
            var clamped = Math.Clamp(value, 0, max);
            if (Math.Abs(clamped - _vOffset) < 0.01) return;
            _vOffset = clamped;
            InvalidateVisual();
            VerticalMetricsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public double VerticalViewport => Math.Max(1, ActualHeight - RulerHeight);

    public double VerticalContentHeight => (_session?.Document.Tracks.Count ?? 4) * (RowHeight + TrackGap) + 2;

    public double VerticalMaximum => Math.Max(0, VerticalContentHeight - VerticalViewport);

    public event EventHandler? VerticalMetricsChanged;

    /// <summary>横向：可视内容宽（像素，不含轨道头）与可滚动总宽（像素）。滚动条以像素为单位，长度随缩放变化。</summary>
    public double VisibleWidthPx => Math.Max(1, ActualWidth - HeaderWidth);
    public double TotalScrollWidthPx => MaxScrollUs / 1_000_000.0 * _pxPerSecond;
    public double ScrollOffsetPx => _scrollUs / 1_000_000.0 * _pxPerSecond;
    public double ScrollMaximumPx => Math.Max(0, TotalScrollWidthPx - VisibleWidthPx);

    public void ScrollToPixels(double px)
    {
        var us = (long)(Math.Max(0, px) / _pxPerSecond * 1_000_000);
        if (us == _scrollUs) return;
        _scrollUs = Math.Clamp(us, 0, MaxScrollUs);
        if (_session is not null) _session.Document.Timeline.ScrollUs = _scrollUs;
        InvalidateVisual();
        ScrollMetricsChanged?.Invoke(this, EventArgs.Empty);
    }

    public sealed class FilesDropEventArgs : EventArgs
    {
        public FilesDropEventArgs(string[] files, System.Windows.Point position)
        {
            Files = files;
            Position = position;
        }

        public string[] Files { get; }
        public System.Windows.Point Position { get; }
    }

    public event EventHandler<FilesDropEventArgs>? FilesDropped;

    public long TimeAtX(double x) => XToTime(x);

    public Track? TrackAtPoint(System.Windows.Point p) => TrackAt(p, out var track) >= 0 ? track : null;

    public void Refresh() => InvalidateVisual();

    // ---------------- 布局与绘制 ----------------

    protected override Size MeasureOverride(Size availableSize)
    {
        var tracks = _session?.Document.Tracks.Count ?? 4;
        var height = RulerHeight + tracks * (RowHeight + TrackGap) + 2;
        var width = double.IsInfinity(availableSize.Width) ? 640 : availableSize.Width;
        // 控件铺满可用高度：轨道下方留白才能接住“拖出轨道→新建轨道”。
        // 有限高度时不能把内容高度当 DesiredSize 报上去：轨道数超过视口后它比父行高，
        // 会把时间轴所在行“顶大”（并把纵向滚动条又挤到 Collapsed，形成 视口变大→max=0 的死循环）。
        var useHeight = double.IsInfinity(availableSize.Height) ? height : availableSize.Height;
        return new Size(Math.Max(HeaderWidth + 200, width), useHeight);
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        _pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        _typeface ??= new Typeface(new FontFamily("Microsoft YaHei UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

        var width = ActualWidth;
        var tracks = _session?.Document.Tracks ?? new List<Track>();
        var tracksHeight = tracks.Count * (RowHeight + TrackGap);
        var totalHeight = RulerHeight + tracksHeight + 2;
        // 轨道变少/窗口变高后把偏移夹回合法范围（不改事件，避免在渲染中回调）。
        var maxV = Math.Max(0, tracksHeight + 2 - Math.Max(1, ActualHeight - RulerHeight));
        if (_vOffset > maxV) _vOffset = maxV;

        // 剪辑只画在控件自己的矩形里，避免盖住其它面板（v0.2 UI-12）
        dc.PushClip(new RectangleGeometry(new Rect(0, 0, width, ActualHeight)));
        dc.DrawRectangle(Brush("Skin.PanelBg", "#252526"), null, new Rect(0, 0, width, ActualHeight));
        DrawRuler(dc, width);

        // 标尺固定在顶部；轨道区（轨道头 + 剪辑 + 播放头线）在标尺下方被裁剪并按 _vOffset 上移。
        dc.PushClip(new RectangleGeometry(new Rect(0, RulerHeight, width, Math.Max(0, ActualHeight - RulerHeight))));
        DrawTracks(dc, tracks, width);
        DrawHeader(dc, tracks);
        DrawClips(dc, tracks, width);
        DrawGhosts(dc, width);
        DrawInOut(dc, tracks, totalHeight);
        DrawPlayhead(dc, Math.Max(ActualHeight + _vOffset, RulerHeight + 1));
        dc.Pop();

        // 固定在标尺上的播放头三角、入出点标签
        DrawPlayheadHead(dc);
        DrawInOutTags(dc);
        if (_mode == DragMode.Marquee)
        {
            var accent = Brush("Skin.Accent", "#2d8cf0");
            dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(40, 45, 140, 240)), new Pen(accent, 1), _marquee);
        }

        dc.Pop();
    }

    private double TrackTop(int index) => RulerHeight + index * (RowHeight + TrackGap) - _vOffset;

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        var maxV = VerticalMaximum;
        if (_vOffset > maxV) _vOffset = maxV;
        VerticalMetricsChanged?.Invoke(this, EventArgs.Empty);
        ScrollMetricsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void DrawRuler(DrawingContext dc, double width)
    {
        dc.DrawRectangle(Brush("Skin.RulerBg", "#1b1b1b"), null, new Rect(0, 0, width, RulerHeight));
        var secondary = Brush("Skin.TextSecondary", "#a0a0a0");
        var step = ChooseTickStep();
        var startUs = _scrollUs - _scrollUs % (step * 1_000_000);
        var endUs = XToTime(width);
        for (var us = startUs; us <= endUs + step * 1_000_000; us += step * 1_000_000)
        {
            var x = TimeToX(us);
            if (x < HeaderWidth - 1) continue;
            dc.DrawLine(new Pen(secondary, 1), new Point(x, RulerHeight - 8), new Point(x, RulerHeight));
            var label = FormatRuler(us);
            var text = Text(label, FontSize - 1, secondary);
            dc.DrawText(text, new Point(x + 3, 3));
            var minor = step / 5.0;
            if (minor * _pxPerSecond >= 12)
            {
                for (var k = 1; k < 5; k++)
                {
                    var mx = TimeToX(us + (long)(minor * k * 1_000_000));
                    if (mx < HeaderWidth || mx > width) continue;
                    dc.DrawLine(new Pen(secondary, 1), new Point(mx, RulerHeight - 4), new Point(mx, RulerHeight));
                }
            }
        }
    }

    private int ChooseTickStep()
    {
        var candidates = new[] { 1, 2, 5, 10, 15, 30, 60, 120, 300, 600, 1800, 3600 };
        foreach (var c in candidates)
        {
            if (c * _pxPerSecond >= 76) return c;
        }

        return 3600;
    }

    private static string FormatRuler(long us)
    {
        var seconds = Math.Max(0, us / 1_000_000);
        var h = seconds / 3600;
        var m = seconds % 3600 / 60;
        var s = seconds % 60;
        return h > 0 ? $"{h}:{m:00}:{s:00}" : $"{m}:{s:00}";
    }

    private void DrawTracks(DrawingContext dc, IReadOnlyList<Track> tracks, double width)
    {
        var trackBg = Brush("Skin.TrackBg", "#232323");
        var gapBg = Brush("Skin.GapBg", "#000000");
        for (var i = 0; i < tracks.Count; i++)
        {
            var top = TrackTop(i);
            dc.DrawRectangle(i % 2 == 0 ? trackBg : Brush("Skin.TrackHeaderBg", "#2a2a2a"), null,
                new Rect(HeaderWidth, top, width - HeaderWidth, RowHeight));
            dc.DrawRectangle(gapBg, null, new Rect(HeaderWidth, top + RowHeight, width - HeaderWidth, TrackGap));
            dc.DrawLine(new Pen(Brush("Skin.PanelBorder", "#3c3c3c"), 0.5),
                new Point(HeaderWidth, top), new Point(width, top));
        }

        var minor = new Pen(Brush("Skin.PanelBorder", "#3c3c3c"), 0.4);
        for (var us = _scrollUs; us <= XToTime(width); us += 1_000_000)
        {
            var x = TimeToX(us);
            if (x < HeaderWidth) continue;
            dc.DrawLine(minor, new Point(x, RulerHeight), new Point(x, RulerHeight + tracks.Count * (RowHeight + TrackGap)));
        }

        if (tracks.Count == 0)
        {
            var text = Text(LocalizationSource.Current["track.empty"], FontSize, Brush("Skin.TextSecondary", "#a0a0a0"));
            dc.DrawText(text, new Point(HeaderWidth + 16, RulerHeight + 16));
        }
    }

    private void DrawHeader(DrawingContext dc, IReadOnlyList<Track> tracks)
    {
        dc.DrawRectangle(Brush("Skin.TrackHeaderBg", "#2a2a2a"), null, new Rect(0, 0, HeaderWidth, RulerHeight));
        dc.DrawLine(new Pen(Brush("Skin.PanelBorder", "#3c3c3c"), 1), new Point(HeaderWidth, 0), new Point(HeaderWidth, ActualHeight));
        for (var i = 0; i < tracks.Count; i++)
        {
            var track = tracks[i];
            var top = TrackTop(i);
            var hoverToggle = _hoverHeaderButton == 1 && track.Id == _hoverTrackId;
            var hoverDelete = _hoverHeaderButton == 2 && track.Id == _hoverTrackId;
            dc.DrawRectangle(Brush("Skin.TrackHeaderBg", "#2a2a2a"), null, new Rect(0, top, HeaderWidth, RowHeight));
            var name = Text(track.Kind == TrackKind.Video ? $"V{track.Index}" : $"A{track.Index}", FontSize + 1,
                Brush("Skin.TextPrimary", "#e6e6e6"));
            dc.DrawText(name, new Point(8, top + 6));
            var kind = Text(track.Kind == TrackKind.Video ? LocalizationSource.Current["track.video"] : LocalizationSource.Current["track.audio"],
                FontSize - 2, Brush("Skin.TextSecondary", "#a0a0a0"));
            dc.DrawText(kind, new Point(8, top + 24));
            // v0.9.0 A7：目标轨（粘贴插入落点）左边一条 Accent 色指示条，编号也用 Accent 色。
            var isTarget = _session is not null &&
                (track.Kind == TrackKind.Video ? _session.Document.Timeline.TargetVideo : _session.Document.Timeline.TargetAudio) == track.Index;
            if (isTarget)
            {
                dc.DrawRectangle(Brush("Skin.Accent", "#2d8cf0"), null, new Rect(0, top + 2, 3, RowHeight - 4));
                var hot = Text(track.Kind == TrackKind.Video ? $"V{track.Index}" : $"A{track.Index}", FontSize + 1,
                    Brush("Skin.Accent", "#2d8cf0"));
                dc.DrawText(hot, new Point(8, top + 6));
            }

            // V（视频轨）/ M（音频轨）开关：悬停淡绿
            var rect = MuteRect(top);
            var muted = track.Muted;
            var glyphText = track.Kind == TrackKind.Audio ? "M" : "V";
            dc.DrawRoundedRectangle(hoverToggle ? ToggleHoverFill : muted ? Brush("Skin.ClipOffline", "#7a3a3a") : Brush("Skin.Field", "#1b1b1b"),
                new Pen(hoverToggle ? ToggleHoverBorder : Brush("Skin.PanelBorder", "#3c3c3c"), hoverToggle ? 1.2 : 1), rect, 3, 3);
            var glyph = Text(glyphText, FontSize - 1, hoverToggle ? Brush("Skin.TextPrimary", "#fff") : muted ? Brush("Skin.TextPrimary", "#fff") : Brush("Skin.TextSecondary", "#a0a0a0"));
            dc.DrawText(glyph, new Point(rect.X + 4, rect.Y + 1));

            // 删除轨道按钮：照 PR 的垃圾桶画（盖 + 提手 + 梯形桶身 + 三条竖槽），悬停淡红
            var del = DeleteRect(top);
            dc.DrawRoundedRectangle(hoverDelete ? DeleteHoverFill : Brush("Skin.Field", "#1b1b1b"),
                new Pen(hoverDelete ? DeleteHoverBorder : Brush("Skin.PanelBorder", "#3c3c3c"), hoverDelete ? 1.2 : 1), del, 3, 3);
            DrawTrashIcon(dc, del, hoverDelete ? Brush("Skin.TextPrimary", "#fff") : Brush("Skin.TextSecondary", "#a0a0a0"));

            dc.DrawLine(new Pen(Brush("Skin.PanelBorder", "#3c3c3c"), 0.5),
                new Point(0, top + RowHeight), new Point(HeaderWidth, top + RowHeight));
        }
    }

    private Rect MuteRect(double top) => new(HeaderWidth - 46, top + 6, 18, 16);
    private Rect DeleteRect(double top) => new(HeaderWidth - 24, top + 6, 18, 16);

    /// <summary>垃圾桶图标（18×16 的按钮内居中）。</summary>
    private static void DrawTrashIcon(DrawingContext dc, Rect r, Brush brush)
    {
        var pen = new Pen(brush, 1.3) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        var cx = r.X + r.Width / 2;
        // 盖子上的提手
        dc.DrawLine(pen, new Point(cx - 2.6, r.Y + 3.4), new Point(cx + 2.6, r.Y + 3.4));
        // 盖子横线
        dc.DrawLine(pen, new Point(r.X + 2.2, r.Y + 5.3), new Point(r.Right - 2.2, r.Y + 5.3));
        // 桶身：上宽下窄的梯形
        var body = new StreamGeometry();
        using (var g = body.Open())
        {
            g.BeginFigure(new Point(r.X + 4.0, r.Y + 7.2), false, false);
            g.LineTo(new Point(r.X + 5.2, r.Bottom - 2.2), true, false);
            g.LineTo(new Point(r.Right - 5.2, r.Bottom - 2.2), true, false);
            g.LineTo(new Point(r.Right - 4.0, r.Y + 7.2), true, false);
        }
        body.Freeze();
        dc.DrawGeometry(null, pen, body);
        // 三条竖槽
        dc.DrawLine(pen, new Point(cx - 2.4, r.Y + 9.2), new Point(cx - 2.4, r.Bottom - 4.2));
        dc.DrawLine(pen, new Point(cx, r.Y + 9.2), new Point(cx, r.Bottom - 4.2));
        dc.DrawLine(pen, new Point(cx + 2.4, r.Y + 9.2), new Point(cx + 2.4, r.Bottom - 4.2));
    }

    private void DrawClips(DrawingContext dc, IReadOnlyList<Track> tracks, double width)
    {
        var selected = new HashSet<string>(_session?.Selected.Select(s => s.ClipId) ?? Enumerable.Empty<string>());
        for (var i = 0; i < tracks.Count; i++)
        {
            var track = tracks[i];
            var top = TrackTop(i);
            foreach (var clip in track.Clips)
            {
                if ((_mode is DragMode.Move or DragMode.TrimStart or DragMode.TrimEnd or DragMode.Roll) && _hit is not null && clip.Id == _hit.Clip.Id)
                    continue;
                var rect = ClipRect(clip, top, width);
                if (rect.Width <= 0) continue;
                // 每个剪辑只在自己的轨道行里画，绝不越过上下边界（v0.3 UI-8）。
                dc.PushClip(new RectangleGeometry(new Rect(HeaderWidth, top, Math.Max(0, width - HeaderWidth), RowHeight + TrackGap)));
                DrawClip(dc, clip, track, rect, selected.Contains(clip.Id));
                dc.Pop();
            }
        }
    }

    private Rect ClipRect(Clip clip, double top, double width)
    {
        var x = TimeToX(clip.StartUs);
        var w = Math.Max(MinClipPx, clip.DurationUs / 1_000_000.0 * _pxPerSecond);
        return new Rect(x, top + 3, w, RowHeight - 8);
    }

    private void DrawClip(DrawingContext dc, Clip clip, Track track, Rect rect, bool isSelected)
    {
        var body = track.Kind == TrackKind.Audio
            ? Brush("Skin.ClipAudio", "#3f6b4a")
            : clip.Kind == ClipKind.Image ? Brush("Skin.ClipImage", "#6a5a2f") : Brush("Skin.ClipVideo", "#3a5f7d");
        var fill = isSelected ? Brush("Skin.ClipSelected", "#e0a030") : body;
        dc.DrawRoundedRectangle(fill, new Pen(isSelected ? Brush("Skin.Accent", "#2d8cf0") : Brush("Skin.PanelBorder", "#3c3c3c"), isSelected ? 2 : 1), rect, 3, 3);

        var left = Math.Max(rect.X, HeaderWidth + 2);
        var right = Math.Min(rect.Right, ActualWidth);
        if (right - left < 8) return;

        if (track.Kind == TrackKind.Audio)
        {
            DrawWaveform(dc, clip, rect, left, right);
        }

        dc.PushClip(new RectangleGeometry(new Rect(left, rect.Y, Math.Max(0, right - left), rect.Height)));
        var label = clip.Name;
        var text = Text(label, FontSize, new SolidColorBrush(Color.FromArgb(235, 255, 255, 255)));
        dc.DrawText(text, new Point(left + 6, rect.Y + 4));
        var meta = Text(Timecode.FormatDuration(clip.DurationUs), FontSize - 2, new SolidColorBrush(Color.FromArgb(190, 255, 255, 255)));
        // 名字下方放缩略图（v0.2 UI-13）；没有缩略图时退回只显示时长。
        var thumbAsset = _session?.Document.Assets.FirstOrDefault(a => a.Id == clip.AssetId);
        if (clip.Kind != ClipKind.Audio && thumbAsset is not null
            && _thumbnails.TryGetValue(thumbAsset.Id, out var thumb) && right - left > 84)
        {
            var thumbHeight = Math.Min(30, Math.Max(16, rect.Height - 26));
            var thumbWidth = Math.Min(64, Math.Max(24, right - left - 12));
            dc.DrawImage(thumb, new Rect(left + 6, rect.Y + 19, thumbWidth, thumbHeight));
            dc.DrawText(meta, new Point(left + thumbWidth + 12, rect.Y + 24));
        }
        else
        {
            dc.DrawText(meta, new Point(left + 6, rect.Y + 22));
        }
        if (clip.Muted)
        {
            var mute = Text(LocalizationSource.Current["clip.muted"], FontSize - 2, new SolidColorBrush(Color.FromArgb(220, 255, 255, 255)));
            dc.DrawText(mute, new Point(left + 6, rect.Bottom - 14));
        }

        dc.Pop();
    }

    private void DrawWaveform(DrawingContext dc, Clip clip, Rect rect, double left, double right)
    {
        if (!ShowWaveforms) return;
        var pen = new Pen(Brush("Skin.Waveform", "#8fd6a5"), 1);
        var maxH = Math.Max(6, rect.Height - 30);
        var mid = rect.Bottom - 16 - maxH / 2;
        var asset = _session?.Document.Assets.FirstOrDefault(a => a.Id == clip.AssetId);
        var peaks = asset is not null && _waveforms.TryGetValue(asset.Id, out var cached) ? cached : null;
        dc.PushClip(new RectangleGeometry(new Rect(left, rect.Y, Math.Max(0, right - left), rect.Height - 16)));
        if (peaks is null || peaks.Length == 0 || clip.DurationUs <= 0)
        {
            dc.DrawLine(new Pen(Brush("Skin.Waveform", "#8fd6a5"), 1), new Point(left + 2, mid), new Point(Math.Max(left + 2, right - 2), mid));
            dc.Pop();
            return;
        }

        const long bucketUs = WaveformCache.BucketMs * 1000L;
        var peak = 0f;
        foreach (var value in peaks) if (value > peak) peak = value;
        var scale = peak > 0.001f ? 1f / peak : 1f;
        var width = Math.Max(1, right - left);
        var x0 = left + 2;
        var x1 = right - 2;
        for (var x = x0; x <= x1; x += 2)
        {
            var t = (x - left) / width;
            var srcUs = clip.SourceInUs + (long)(t * clip.DurationUs);
            var index = (int)(srcUs / bucketUs);
            if (index < 0 || index >= peaks.Length) continue;
            var h = Math.Max(1, peaks[index] * scale * maxH / 2);
            dc.DrawLine(pen, new Point(x, mid - h), new Point(x, mid + h));
        }

        dc.Pop();
    }

    private void DrawGhosts(DrawingContext dc, double width)
    {
        var accent = Brush("Skin.Accent", "#2d8cf0");
        foreach (var ghost in _ghosts)
        {
            var index = _session?.Document.Tracks.IndexOf(ghost.Track) ?? -1;
            if (index < 0) continue;
            var top = TrackTop(index);
            var rect = ClipRect(new Clip { StartUs = ghost.StartUs, DurationUs = ghost.DurationUs }, top, width);
            var fill = new SolidColorBrush(Color.FromArgb(ghost.IsTrim ? (byte)40 : (byte)80, 45, 140, 240));
            dc.DrawRoundedRectangle(fill, new Pen(accent, 1.5) { DashStyle = DashStyles.Dash }, rect, 3, 3);
        }

        if ((_mode is DragMode.Move or DragMode.TrimStart or DragMode.TrimEnd) && _pointerTrack is not null && !_rejectedMove)
        {
            var index = _session?.Document.Tracks.IndexOf(_pointerTrack) ?? -1;
            if (index >= 0)
            {
                dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(24, 45, 140, 240)), null,
                    new Rect(HeaderWidth, TrackTop(index), Math.Max(0, width - HeaderWidth), RowHeight));
            }
        }
    }

    /// <summary>序列入/出点标记（SPEC §3.5：入点青色、出点浅灰；线贯穿轨道区）。</summary>
    private void DrawInOut(DrawingContext dc, IReadOnlyList<Track> tracks, double totalHeight)
    {
        if (_session is null) return;
        var seq = _session.Document.Sequence;
        var brush = Brush("Skin.InOutMarker", "#c0c0c0");
        var pen = new Pen(brush, 1) { DashStyle = DashStyles.Dash };

        void Mark(long? us, bool isIn)
        {
            if (us is not { } value) return;
            var x = TimeToX(value);
            if (x < HeaderWidth || x > ActualWidth) return;
            dc.DrawLine(pen, new Point(x, RulerHeight), new Point(x, Math.Max(RulerHeight, totalHeight - 2)));
        }

        Mark(seq.InPointUs, true);
        Mark(seq.OutPointUs, false);

        // 入出点之间用淡色块提示“将参与导出”的范围
        if (seq.InPointUs is { } inUs && seq.OutPointUs is { } outUs && outUs > inUs)
        {
            var x1 = Math.Max(HeaderWidth, TimeToX(inUs));
            var x2 = Math.Min(ActualWidth, TimeToX(outUs));
            if (x2 > x1 && brush is SolidColorBrush solid)
            {
                var tint = new SolidColorBrush(solid.Color) { Opacity = 0.06 };
                dc.DrawRectangle(tint, null, new Rect(x1, RulerHeight, x2 - x1, Math.Max(0, totalHeight - RulerHeight - 2)));
            }
        }
    }

    /// <summary>入/出点标签固定在标尺上（不随纵向滚动移动）。</summary>
    private void DrawInOutTags(DrawingContext dc)
    {
        if (_session is null) return;
        var seq = _session.Document.Sequence;
        var brush = Brush("Skin.InOutMarker", "#c0c0c0");
        foreach (var (us, isIn) in new[] { (seq.InPointUs, true), (seq.OutPointUs, false) })
        {
            if (us is not { } value) continue;
            var x = TimeToX(value);
            if (x < HeaderWidth || x > ActualWidth) continue;
            var tag = Text(isIn ? "I" : "O", 9, brush);
            dc.DrawText(tag, new Point(x + 2, RulerHeight - 12));
        }
    }

    private void DrawPlayhead(DrawingContext dc, double totalHeight)
    {
        var x = TimeToX(_playheadUs);
        if (x < HeaderWidth || x > ActualWidth) return;
        var pen = new Pen(Brush("Skin.Playhead", "#ff4b4b"), 1.5);
        dc.DrawLine(pen, new Point(x, RulerHeight - 2), new Point(x, totalHeight));
    }

    private void DrawPlayheadHead(DrawingContext dc)
    {
        var x = TimeToX(_playheadUs);
        if (x < HeaderWidth || x > ActualWidth) return;
        var head = new StreamGeometry();
        using (var ctx = head.Open())
        {
            ctx.BeginFigure(new Point(x - 6, RulerHeight - 10), true, true);
            ctx.LineTo(new Point(x + 6, RulerHeight - 10), true, false);
            ctx.LineTo(new Point(x, RulerHeight - 1), true, false);
        }

        head.Freeze();
        dc.DrawGeometry(Brush("Skin.Playhead", "#ff4b4b"), null, head);
    }

    // ---------------- 坐标换算 ----------------

    private double TimeToX(long us) => HeaderWidth + (us - _scrollUs) / 1_000_000.0 * _pxPerSecond;

    private long XToTime(double x) => _scrollUs + (long)(Math.Max(0, x - HeaderWidth) / _pxPerSecond * 1_000_000);

    private long MaxScrollUs
    {
        get
        {
            var end = _session?.Document.SequenceEndUs ?? 0;
            return Math.Max(0, end + 60_000_000);
        }
    }

    private void EnsureVisible(long us)
    {
        var x = TimeToX(us);
        if (x > HeaderWidth && x < ActualWidth - 8) return;
        var target = Math.Max(0, us - (long)((ActualWidth - HeaderWidth) * 0.5 / _pxPerSecond * 1_000_000));
        _scrollUs = Math.Clamp(target, 0, MaxScrollUs);
        if (_session is not null) _session.Document.Timeline.ScrollUs = _scrollUs;
        InvalidateVisual();
    }

    private int TrackAt(Point p, out Track? track)
    {
        track = null;
        var tracks = _session?.Document.Tracks;
        if (tracks is null) return -1;
        for (var i = 0; i < tracks.Count; i++)
        {
            var top = TrackTop(i);
            if (p.Y >= top && p.Y < top + RowHeight + TrackGap)
            {
                track = tracks[i];
                return i;
            }
        }

        return -1;
    }

    private Hit? HitTest(Point p, out int trackIndex)
    {
        trackIndex = -1;
        var index = TrackAt(p, out var track);
        if (track is null) return null;
        trackIndex = index;
        foreach (var clip in track.Clips)
        {
            var top = TrackTop(index);
            var rect = ClipRect(clip, top, ActualWidth);
            if (!rect.Contains(p)) continue;
            var nearStart = p.X - rect.X <= EdgeGrip;
            var nearEnd = rect.Right - p.X <= EdgeGrip;
            return new Hit(track, clip, nearStart, nearEnd);
        }

        return null;
    }

    // ---------------- 鼠标 ----------------

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (_session is null) return;
        Focus();
        var p = e.GetPosition(this);
        _pressPoint = p;
        _pressUs = XToTime(p.X);
        _additive = Keyboard.Modifiers.HasFlag(ModifierKeys.Control) || Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        _rejectedMove = false;
        _ghosts = new List<Ghost>();

        if (p.X < HeaderWidth)
        {
            var headerHit = HeaderHit(p);
            if (headerHit is { Button: 1 })
            {
                var headerTrack = headerHit.Value.Track;
                headerTrack.Muted = !headerTrack.Muted;
                _session.RaiseChanged();
                StatusMessage?.Invoke(this, string.Format(LocalizationSource.Current["status.trackMute"],
                    headerTrack.Muted ? LocalizationSource.Current["common.on"] : LocalizationSource.Current["common.off"]));
            }
            else if (headerHit is { Button: 2 })
            {
                var headerTrack = headerHit.Value.Track;
                var label = (headerTrack.Kind == TrackKind.Video ? "V" : "A") + headerTrack.Index;
                try
                {
                    _session.DeleteTrack(headerTrack.Id);
                    ClearHeaderHover();
                    StatusMessage?.Invoke(this, string.Format(LocalizationSource.Current["status.trackDeleted"], label));
                }
                catch (InvalidOperationException ex)
                {
                    StatusMessage?.Invoke(this, ex.Message);
                }
            }
            else if (headerHit is { Button: 0 })
            {
                // v0.9.0 A7：点轨道头空白处 = 把该轨设为类型对应的目标轨（粘贴插入落点）。
                var headerTrack = headerHit.Value.Track;
                var changed = _session.SetTarget(headerTrack.Kind, headerTrack.Index);
                if (changed)
                {
                    var label = (headerTrack.Kind == TrackKind.Video ? "V" : "A") + headerTrack.Index;
                    StatusMessage?.Invoke(this, string.Format(LocalizationSource.Current["status.targetSet"], label));
                }
            }

            return;
        }

        if (p.Y < RulerHeight)
        {
            _mode = DragMode.Scrub;
            CaptureMouse();
            PlayheadUs = SnapPlayhead(XToTime(p.X));
            return;
        }

        var hit = HitTest(p, out var hitIndex);
        if (hit is null)
        {
            _mode = DragMode.PendingEmpty;
            CaptureMouse();
            return;
        }

        // v0.9.0 A3：按住 Alt 在相邻剪辑的交界边缘拖动 = 滚动修剪（Roll）；普通拖动仍是单边修剪。
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Alt) && (hit.NearStart || hit.NearEnd))
        {
            var editUs = hit.NearStart ? hit.Clip.StartUs : hit.Clip.End;
            var a = hit.Track.Clips.FirstOrDefault(c => c.End == editUs);
            var b = hit.Track.Clips.FirstOrDefault(c => c.StartUs == editUs);
            if (a is not null && b is not null && a.Id != b.Id)
            {
                _session.SelectOnly(new ClipRef(a.Id, hit.Track.Id));
                _hit = hit;
                _rollTrackId = hit.Track.Id;
                _rollEditUs = editUs;
                _rollPressUs = XToTime(p.X);
                _mode = DragMode.Roll;
                CaptureMouse();
                InvalidateVisual();
                return;
            }
        }

        var reference = new ClipRef(hit.Clip.Id, hit.Track.Id);
        if (_additive)
        {
            _session.ToggleSelection(reference);
        }
        else if (!_session.Selected.Contains(reference))
        {
            _session.SelectOnly(reference);
        }

        _hit = hit;
        if (hit.NearStart)
        {
            _mode = DragMode.TrimStart;
        }
        else if (hit.NearEnd)
        {
            _mode = DragMode.TrimEnd;
        }
        else
        {
            _mode = DragMode.PendingClip;
            _moveOrigin = _session.SelectedClips().Select(pair => (pair.Clip, pair.Track, pair.Clip.StartUs)).ToList();
        }

        CaptureMouse();
        InvalidateVisual();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_session is null) return;
        var p = e.GetPosition(this);

        if (_mode == DragMode.None)
        {
            UpdateHeaderHover(p);
            return;
        }
        ClearHeaderHover();

        if (_mode == DragMode.Scrub)
        {
            PlayheadUs = SnapPlayhead(XToTime(p.X));
            return;
        }

        if (_mode == DragMode.PendingEmpty && Distance(p, _pressPoint) > DragThreshold)
        {
            _mode = DragMode.Marquee;
            _marquee = new Rect(_pressPoint, p);
            InvalidateVisual();
            return;
        }

        if (_mode == DragMode.PendingClip && Distance(p, _pressPoint) > DragThreshold)
        {
            _mode = DragMode.Move;
        }

        TrackAt(p, out var pointerTrack);
        _pointerTrack = pointerTrack;

        if (_mode is DragMode.Marquee)
        {
            _marquee = new Rect(_pressPoint, p);
            InvalidateVisual();
            return;
        }

        if (_mode == DragMode.Move)
        {
            var deltaUs = (long)((p.X - _pressPoint.X) / _pxPerSecond * 1_000_000);
            deltaUs = ClampMoveDelta(deltaUs);
            _ghosts = BuildMoveGhosts(deltaUs, p);
            AutoScroll(p);
            InvalidateVisual();
            return;
        }

        if (_mode is DragMode.TrimStart or DragMode.TrimEnd)
        {
            _ghosts = new List<Ghost> { BuildTrimGhost(p) };
            AutoScroll(p);
            InvalidateVisual();
            return;
        }

        if (_mode == DragMode.Roll)
        {
            _ghosts = BuildRollGhosts(p);
            AutoScroll(p);
            InvalidateVisual();
        }
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        if (_mode == DragMode.None) ClearHeaderHover();
    }

    /// <summary>轨道头里按位置判定：返回命中的轨道、下标与按钮（1 = V/M 开关，2 = 删除，0 = 其它）。</summary>
    private (Track Track, int Index, int Button)? HeaderHit(Point p)
    {
        if (p.X >= HeaderWidth) return null;
        var index = TrackAt(p, out var track);
        if (track is null) return null;
        var top = TrackTop(index);
        if (MuteRect(top).Contains(p)) return (track, index, 1);
        if (DeleteRect(top).Contains(p)) return (track, index, 2);
        return (track, index, 0);
    }

    private void UpdateHeaderHover(Point p)
    {
        var hit = HeaderHit(p);
        var button = hit?.Button ?? 0;
        var trackId = hit?.Track.Id;
        if (button == _hoverHeaderButton && trackId == _hoverTrackId) return;
        _hoverHeaderButton = button;
        _hoverTrackId = trackId;
        if (hit is null)
        {
            ToolTipService.SetToolTip(this, null);
            Cursor = Cursors.Arrow;
        }
        else
        {
            var track = hit!.Value.Track;
            var key = button == 2
                ? "track.deleteTip"
                : button == 1
                    ? (track.Kind == TrackKind.Video ? "track.visibilityTip" : "track.muteTip")
                    : "track.targetTip";
            ToolTipService.SetToolTip(this, LocalizationSource.Current[key]);
            Cursor = Cursors.Hand;
        }
        InvalidateVisual();
    }

    private void ClearHeaderHover()
    {
        if (_hoverHeaderButton == 0 && _hoverTrackId is null) return;
        _hoverHeaderButton = 0;
        _hoverTrackId = null;
        ToolTipService.SetToolTip(this, null);
        Cursor = Cursors.Arrow;
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (_session is null)
        {
            ResetDrag();
            return;
        }

        var p = e.GetPosition(this);
        switch (_mode)
        {
            case DragMode.PendingEmpty:
                _session.ClearSelection();
                PlayheadUs = SnapPlayhead(XToTime(p.X));
                break;
            case DragMode.Marquee:
                SelectInMarquee();
                break;
            case DragMode.Move:
                CommitMove(p);
                break;
            case DragMode.TrimStart:
                CommitTrim(p, start: true);
                break;
            case DragMode.TrimEnd:
                CommitTrim(p, start: false);
                break;
            case DragMode.Roll:
                CommitRoll(p);
                break;
        }

        ResetDrag();
        InvalidateVisual();
    }

    protected override void OnMouseRightButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonDown(e);
        if (_session is null) return;
        var p = e.GetPosition(this);
        var hit = HitTest(p, out _);
        if (hit is not null)
        {
            var reference = new ClipRef(hit.Clip.Id, hit.Track.Id);
            if (!_session.Selected.Contains(reference)) _session.SelectOnly(reference);
        }

        ShowContextMenu(p);
        e.Handled = true;
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            var anchor = XToTime(e.GetPosition(this).X);
            ZoomAt(anchor, e.Delta > 0 ? 1.2 : 1 / 1.2);
        }
        else if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
        {
            ScrollByPixels(-e.Delta * 0.6);
        }
        else if (VerticalMaximum > 0.5)
        {
            // 轨道超出可视高度时，滚轮上下查看轨道（PR 习惯）；无需滚动时退回横向滚动。
            VerticalOffset += -e.Delta / 120.0 * (RowHeight + TrackGap);
        }
        else
        {
            ScrollByPixels(-e.Delta * 0.6);
        }

        e.Handled = true;
    }

    // ---------------- 素材箱拖入（v0.2 UI-1） ----------------

    public const string AssetDragFormat = "LiteCut.AssetId";

    protected override void OnDragOver(DragEventArgs e)
    {
        base.OnDragOver(e);
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
            return;
        }

        if (_session is null || !e.Data.GetDataPresent(AssetDragFormat)) return;
        e.Effects = DragDropEffects.Copy;
        e.Handled = true;
    }

    protected override void OnDrop(DragEventArgs e)
    {
        base.OnDrop(e);
        if (e.Data.GetDataPresent(DataFormats.FileDrop) && e.Data.GetData(DataFormats.FileDrop) is string[] files)
        {
            FilesDropped?.Invoke(this, new FilesDropEventArgs(files, e.GetPosition(this)));
            e.Handled = true;
            return;
        }

        if (_session is null || e.Data.GetData(AssetDragFormat) is not string assetId) return;
        var asset = _session.Document.Assets.FirstOrDefault(a => a.Id == assetId);
        if (asset is null) return;
        var p = e.GetPosition(this);
        var wantKind = asset.Kind == AssetKind.Audio ? TrackKind.Audio : TrackKind.Video;
        var tracks = _session.Document.Tracks;
        var lastBottom = tracks.Count == 0 ? RulerHeight : TrackTop(tracks.Count - 1) + RowHeight + TrackGap;
        var belowAll = p.Y > lastBottom;
        var track = belowAll
            ? null
            : TrackAt(p, out var hitTrack) >= 0 && hitTrack?.Kind == wantKind
                ? hitTrack
                : tracks.LastOrDefault(t => t.Kind == wantKind);
        if (track is null)
        {
            try { track = _session.CreateTrack(wantKind); }
            catch (InvalidOperationException ex)
            {
                StatusMessage?.Invoke(this, ex.Message);
                return;
            }
        }

        var kind = asset.Kind switch
        {
            AssetKind.Audio => ClipKind.Audio,
            AssetKind.Image => ClipKind.Image,
            _ => ClipKind.Video
        };
        var duration = kind == ClipKind.Image ? 5_000_000 : asset.DurationUs > 0 ? asset.DurationUs : 5_000_000;
        var start = SnapPlayhead(XToTime(p.X));
        var clip = new Clip
        {
            AssetId = asset.Id,
            Kind = kind,
            Name = asset.Name,
            StartUs = start,
            DurationUs = duration,
            SourceInUs = 0
        };
        _session.AddClip(track.Id, clip);
        StatusMessage?.Invoke(this, string.Format(LocalizationSource.Current["status.inserted"], 1));
        e.Handled = true;
    }

    private void ZoomAt(long anchorUs, double factor)
    {
        var before = TimeToX(anchorUs);
        PixelsPerSecond *= factor;
        var after = TimeToX(anchorUs);
        var shiftPx = after - before;
        _scrollUs = Math.Clamp(_scrollUs + (long)(shiftPx / _pxPerSecond * 1_000_000), 0, MaxScrollUs);
        if (_session is not null) _session.Document.Timeline.ScrollUs = _scrollUs;
        InvalidateVisual();
        ScrollMetricsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void AutoScroll(Point p)
    {
        if (p.X > ActualWidth - 24) ScrollByPixels(12);
        else if (p.X < HeaderWidth + 24) ScrollByPixels(-12);
    }

    private void ResetDrag()
    {
        _mode = DragMode.None;
        _hit = null;
        _ghosts = new List<Ghost>();
        _moveOrigin = new List<(Clip, Track, long)>();
        _pointerTrack = null;
        _rejectedMove = false;
        if (IsMouseCaptured) ReleaseMouseCapture();
        Cursor = Cursors.Arrow;
    }

    private static double Distance(Point a, Point b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    // ---------------- 拖动提交 ----------------

    private long ClampMoveDelta(long deltaUs)
    {
        if (_session is null || _moveOrigin.Count == 0) return deltaUs;
        var minStart = _moveOrigin.Min(o => o.StartUs);
        return Math.Max(deltaUs, -minStart);
    }

    private List<Ghost> BuildMoveGhosts(long deltaUs, Point pointer)
    {
        var ghosts = new List<Ghost>();
        if (_session is null || _hit is null) return ghosts;
        var target = _pointerTrack;
        var clickedId = _hit.Clip.Id;
        foreach (var origin in _moveOrigin)
        {
            var track = origin.Track;
            if (origin.Clip.Id == clickedId && target is not null && target.Kind == origin.Track.Kind) track = target;
            var start = SnapMove(origin.Clip, origin.StartUs + deltaUs, out _);
            ghosts.Add(new Ghost(origin.Clip, track, start, origin.Clip.DurationUs, false));
        }

        var droppedWrongKind = _pointerTrack is not null && _pointerTrack.Kind != _hit.Track.Kind;
        var collision = ghosts.GroupBy(g => g.Track.Id).Any(g =>
        {
            var ordered = g.OrderBy(x => x.StartUs).ToList();
            for (var i = 1; i < ordered.Count; i++)
            {
                if (ordered[i].StartUs < ordered[i - 1].StartUs + ordered[i - 1].DurationUs) return true;
            }

            return false;
        });
        _rejectedMove = droppedWrongKind || collision;
        Cursor = _rejectedMove ? Cursors.No : Cursors.SizeAll;
        return ghosts;
    }

    private void CommitMove(Point p)
    {
        if (_session is null || _moveOrigin.Count == 0) return;
        var deltaUs = (long)((p.X - _pressPoint.X) / _pxPerSecond * 1_000_000);
        deltaUs = ClampMoveDelta(deltaUs);
        var moves = new List<EditSession.ClipMove>();
        var clickedId = _hit?.Clip.Id;
        var targetTrack = _pointerTrack;
        var tracks = _session.Document.Tracks;
        var lastBottom = tracks.Count == 0 ? RulerHeight : TrackTop(tracks.Count - 1) + RowHeight + TrackGap;
        if (targetTrack is null && _hit is not null && p.Y > lastBottom && p.Y <= ActualHeight)
        {
            try
            {
                targetTrack = _session.CreateTrack(_hit.Track.Kind);
                StatusMessage?.Invoke(this, LocalizationSource.Current["status.trackAdded"]);
            }
            catch (InvalidOperationException ex)
            {
                StatusMessage?.Invoke(this, ex.Message);
                return;
            }
        }
        foreach (var origin in _moveOrigin)
        {
            var track = origin.Track;
            if (origin.Clip.Id == clickedId && targetTrack is not null) track = targetTrack;
            if (track.Kind != origin.Track.Kind)
            {
                StatusMessage?.Invoke(this, LocalizationSource.Current["status.trackKindMismatch"]);
                return;
            }

            var start = SnapMove(origin.Clip, origin.StartUs + deltaUs, out _);
            moves.Add(new EditSession.ClipMove(origin.Clip.Id, track.Id, start));
        }

        try
        {
            _session.MoveClips(moves);
        }
        catch (InvalidOperationException ex)
        {
            StatusMessage?.Invoke(this, ex.Message);
        }
    }

    private Ghost BuildTrimGhost(Point p)
    {
        var hit = _hit!;
        var clip = hit.Clip;
        var start = clip.StartUs;
        var duration = clip.DurationUs;
        if (_session is not null)
        {
            var frame = _session.Document.FrameRate.FrameDurationUs;
            if (_mode == DragMode.TrimStart)
            {
                var min = clip.Kind == ClipKind.Image ? 0 : Math.Max(0, clip.StartUs - clip.SourceInUs);
                var max = clip.End - frame;
                var proposed = Math.Clamp(XToTime(p.X), min, Math.Max(min, max));
                proposed = SnapTrimEdge(clip, proposed, true);
                proposed = Math.Clamp(proposed, min, Math.Max(min, max));
                duration = clip.End - proposed;
                start = proposed;
            }
            else
            {
                var min = clip.StartUs + frame;
                var max = long.MaxValue;
                var asset = _session.Document.Assets.FirstOrDefault(a => a.Id == clip.AssetId);
                if (clip.Kind != ClipKind.Image && asset is { DurationUs: > 0 })
                    max = clip.StartUs + Math.Max(frame, asset.DurationUs - clip.SourceInUs);
                var proposed = Math.Clamp(XToTime(p.X), min, Math.Max(min, max));
                proposed = SnapTrimEdge(clip, proposed, false);
                proposed = Math.Clamp(proposed, min, Math.Max(min, max));
                duration = proposed - clip.StartUs;
            }
        }

        return new Ghost(clip, hit.Track, start, duration, true);
    }

    private void CommitTrim(Point p, bool start)
    {
        if (_session is null || _hit is null) return;
        var ghost = BuildTrimGhost(p);
        try
        {
            if (start) _session.TrimStart(_hit.Clip.Id, ghost.StartUs);
            else _session.TrimEnd(_hit.Clip.Id, ghost.StartUs + ghost.DurationUs);
        }
        catch (InvalidOperationException ex)
        {
            StatusMessage?.Invoke(this, ex.Message);
        }
    }

    // ---------------- v0.9.0 A3：滚动修剪（Roll） ----------------

    private (Clip? A, Clip? B, long DeltaUs) PlanRoll(Point p)
    {
        if (_session is null || _rollTrackId is null) return (null, null, 0);
        var track = _session.Document.Tracks.FirstOrDefault(t => t.Id == _rollTrackId);
        if (track is null) return (null, null, 0);
        var a = track.Clips.FirstOrDefault(c => c.End == _rollEditUs);
        var b = track.Clips.FirstOrDefault(c => c.StartUs == _rollEditUs);
        if (a is null || b is null || a.Id == b.Id) return (null, null, 0);
        var frame = _session.Document.FrameRate.FrameDurationUs;
        var minDelta = frame - a.DurationUs;
        var maxDelta = b.DurationUs - frame;
        var assetA = _session.Document.Assets.FirstOrDefault(x => x.Id == a.AssetId);
        if (a.Kind is ClipKind.Video or ClipKind.Audio && assetA is { DurationUs: > 0 })
        {
            var speedA = a.Speed > 0.01 ? a.Speed : 1;
            var maxEnd = a.StartUs + (long)Math.Floor((assetA.DurationUs - a.SourceInUs) / speedA);
            maxDelta = Math.Min(maxDelta, maxEnd - a.End);
        }
        if (b.Kind is ClipKind.Video or ClipKind.Audio)
        {
            var speedB = b.Speed > 0.01 ? b.Speed : 1;
            minDelta = Math.Max(minDelta, -(long)Math.Floor(b.SourceInUs / speedB));
        }
        if (maxDelta < minDelta) return (a, b, 0);
        var raw = XToTime(p.X) - _rollPressUs;
        var delta = (long)Math.Round((double)raw / frame) * frame;
        delta = Math.Clamp(delta, minDelta, maxDelta);
        return (a, b, delta);
    }

    private List<Ghost> BuildRollGhosts(Point p)
    {
        var (a, b, delta) = PlanRoll(p);
        if (a is null || b is null || _session is null) return new List<Ghost>();
        var track = _session.Document.Tracks.FirstOrDefault(t => t.Id == _rollTrackId);
        if (track is null) return new List<Ghost>();
        return new List<Ghost>
        {
            new(a, track, a.StartUs, a.DurationUs + delta, true),
            new(b, track, _rollEditUs + delta, b.DurationUs - delta, true)
        };
    }

    private void CommitRoll(Point p)
    {
        if (_session is null || _rollTrackId is null) return;
        var (_, _, delta) = PlanRoll(p);
        var ok = _session.RollAt(_rollTrackId, _rollEditUs, delta);
        if (!ok)
            StatusMessage?.Invoke(this, LocalizationSource.Current["status.rollBlocked"]);
    }

    // ---------------- 吸附 ----------------

    private long SnapPlayhead(long us)
    {
        var frame = _session?.Document.FrameRate.FrameDurationUs ?? 33_333;
        return Math.Max(0, (long)Math.Round((double)us / frame) * frame);
    }

    private IEnumerable<long> SnapCandidates(string? excludeClipId)
    {
        yield return 0;
        yield return _playheadUs;
        if (_session is null) yield break;
        yield return _session.Document.SequenceEndUs;
        foreach (var track in _session.Document.Tracks)
        foreach (var clip in track.Clips)
        {
            if (clip.Id == excludeClipId) continue;
            yield return clip.StartUs;
            yield return clip.End;
        }
    }

    private bool TrySnap(long value, string? excludeClipId, out long snapped)
    {
        snapped = value;
        if (!_snapEnabled || Keyboard.Modifiers.HasFlag(ModifierKeys.Alt)) return false;
        var toleranceUs = (long)(SnapTolerancePx / _pxPerSecond * 1_000_000);
        var best = long.MaxValue;
        foreach (var candidate in SnapCandidates(excludeClipId))
        {
            var distance = Math.Abs(candidate - value);
            if (distance <= toleranceUs && distance < best)
            {
                best = distance;
                snapped = candidate;
            }
        }

        return best != long.MaxValue;
    }

    private long SnapMove(Clip clip, long start, out bool snapped)
    {
        var end = start + clip.DurationUs;
        if (TrySnap(start, clip.Id, out var snappedStart))
        {
            snapped = true;
            return snappedStart;
        }

        if (TrySnap(end, clip.Id, out var snappedEnd))
        {
            snapped = true;
            return Math.Max(0, snappedEnd - clip.DurationUs);
        }

        snapped = false;
        return Math.Max(0, start);
    }

    private long SnapTrimEdge(Clip clip, long value, bool start)
    {
        return TrySnap(value, clip.Id, out var snapped) ? snapped : value;
    }

    // ---------------- 选中 ----------------

    private void SelectInMarquee()
    {
        if (_session is null) return;
        var hits = new List<ClipRef>();
        var rect = _marquee;
        var tracks = _session.Document.Tracks;
        for (var i = 0; i < tracks.Count; i++)
        {
            var top = TrackTop(i);
            foreach (var clip in tracks[i].Clips)
            {
                var clipRect = ClipRect(clip, top, ActualWidth);
                if (rect.IntersectsWith(clipRect)) hits.Add(new ClipRef(clip.Id, tracks[i].Id));
            }
        }

        if (_additive)
        {
            foreach (var hit in hits)
            {
                if (!_session.Selected.Contains(hit)) _session.AddToSelection(hit);
            }
        }
        else
        {
            _session.SetSelection(hits);
        }

        StatusMessage?.Invoke(this, string.Format(LocalizationSource.Current["status.selected"], hits.Count));
    }

    // ---------------- 右键菜单 ----------------

    private void ShowContextMenu(Point p)
    {
        if (_session is null) return;
        var menu = new ContextMenu();
        var loc = LocalizationSource.Current;
        var hasClip = _session.HasSelection;
        var playheadInClip = _session.SelectedClips().Any(pair => _playheadUs > pair.Clip.StartUs && _playheadUs < pair.Clip.End);

        var split = new MenuItem { Header = loc["menu.clip.split"], IsEnabled = playheadInClip };
        split.Click += (_, _) => SplitAtPlayhead();
        menu.Items.Add(split);

        var delete = new MenuItem { Header = loc["menu.edit.delete"], IsEnabled = hasClip };
        delete.Click += (_, _) =>
        {
            if (_session.DeleteSelection() > 0) StatusMessage?.Invoke(this, loc["status.deleted"]);
        };
        menu.Items.Add(delete);

        var rippleDelete = new MenuItem { Header = loc["menu.clip.rippleDelete"], IsEnabled = hasClip };
        rippleDelete.Click += (_, _) =>
        {
            var count = _session!.RippleDeleteSelection();
            if (count > 0) StatusMessage?.Invoke(this, string.Format(loc["status.rippleDeleted"], count));
        };
        menu.Items.Add(rippleDelete);

        var detach = new MenuItem { Header = loc["menu.clip.detachAudio"], IsEnabled = hasClip && _session.SelectedClips().Any(pair => pair.Clip.Kind == ClipKind.Video && HasAudio(pair.Clip)) };
        detach.Click += (_, _) =>
        {
            var video = _session.SelectedClips().Select(pair => pair.Clip)
                .FirstOrDefault(c => c.Kind == ClipKind.Video && HasAudio(c) && !c.AudioDetached);
            if (video is null) return;
            var created = _session.DetachAudio(video.Id);
            StatusMessage?.Invoke(this, created is null ? loc["status.notYet"] : loc["status.detached"]);
        };
        menu.Items.Add(detach);

        var mute = new MenuItem { Header = loc["menu.clip.mute"], IsEnabled = hasClip };
        mute.Click += (_, _) =>
        {
            foreach (var (_, clip) in _session.SelectedClips().ToList()) _session.SetMuted(clip.Id, !clip.Muted);
        };
        menu.Items.Add(mute);

        var moveTo = new MenuItem { Header = loc["menu.clip.moveToTrack"], IsEnabled = hasClip };
        foreach (var track in _session.Document.Tracks)
        {
            var id = track.Id;
            var item = new MenuItem { Header = track.Kind == TrackKind.Video ? $"V{track.Index}" : $"A{track.Index}" };
            item.Click += (_, _) => MoveSelectionToTrack(id);
            moveTo.Items.Add(item);
        }

        menu.Items.Add(moveTo);
        menu.PlacementTarget = this;
        menu.Placement = PlacementMode.MousePoint;
        menu.IsOpen = true;
    }

    private bool HasAudio(Clip clip)
    {
        var asset = _session?.Document.Assets.FirstOrDefault(a => a.Id == clip.AssetId);
        return asset?.HasAudio == true;
    }

    private void MoveSelectionToTrack(string trackId)
    {
        if (_session is null) return;
        var moves = new List<EditSession.ClipMove>();
        foreach (var (track, clip) in _session.SelectedClips().ToList())
        {
            var target = _session.Document.Tracks.FirstOrDefault(t => t.Id == trackId);
            if (target is null) continue;
            if (target.Kind != track.Kind)
            {
                StatusMessage?.Invoke(this, LocalizationSource.Current["status.trackKindMismatch"]);
                return;
            }

            moves.Add(new EditSession.ClipMove(clip.Id, trackId, clip.StartUs));
        }

        if (moves.Count == 0) return;
        try { _session.MoveClips(moves); }
        catch (InvalidOperationException ex) { StatusMessage?.Invoke(this, ex.Message); }
    }

    public void SplitAtPlayhead()
    {
        if (_session is null) return;
        var count = _session.SplitSelection(_playheadUs);
        StatusMessage?.Invoke(this, count > 0
            ? string.Format(LocalizationSource.Current["status.split"], count)
            : LocalizationSource.Current["status.splitNoop"]);
    }

    // ---------------- 视觉工具 ----------------

    private void OnSessionChanged(object? sender, EventArgs e)
    {
        var maxV = VerticalMaximum;
        if (_vOffset > maxV) _vOffset = maxV;
        InvalidateVisual();
        VerticalMetricsChanged?.Invoke(this, EventArgs.Empty);
        ScrollMetricsChanged?.Invoke(this, EventArgs.Empty);
    }

    private Brush Brush(string key, string fallback)
    {
        // 皮肤会在运行时换资源字典，所以每次都重新取；只有兜底色才缓存。
        if (TryFindResource(key) is Brush found) return found;
        if (_brushes.TryGetValue(key, out var cached)) return cached;
        var hex = ColorConverter.ConvertFromString(fallback ?? "#888888");
        var brush = new SolidColorBrush(hex is Color color ? color : Colors.Gray);
        brush.Freeze();
        _brushes[key] = brush;
        return brush;
    }

    private FormattedText Text(string text, double size, Brush brush)
    {
        return new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            _typeface ?? new Typeface("Microsoft YaHei UI"), size, brush, _pixelsPerDip);
    }
}
