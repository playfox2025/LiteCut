using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LiteCut.App.I18n;
using LiteCut.Core.Editing;
using LiteCut.Core.Media;
using LiteCut.Core.Model;

namespace LiteCut.App.Preview;

/// <summary>
/// 预览画布（v0.2.0）：按序列坐标绘制所有可见图层（媒体 + 文字）并叠加变换；
/// 选中单个图层后可鼠标拖动移动、拖角/边手柄缩放、拖顶部圆点旋转，松开生成一条撤销记录。
/// 绘制与命中都用同一套 <see cref="LayerGeometry"/>，保证所见即所得。
/// </summary>
public sealed class PreviewSurface : FrameworkElement
{
    private EditSession? _session;
    private long _timeUs;
    private readonly Dictionary<string, ImageSource> _media = new();
    private ImageSource? _sceneImage;

    private enum DragKind
    {
        None,
        Move,
        Scale,
        Rotate
    }

    private DragKind _drag;
    private string? _dragClipId;
    private Track? _dragTrack;
    private int _handle = -1;
    private Rect _dragBounds;
    private TransformState? _dragStart;
    private string? _undoBase;
    private Point _downSeq;
    private Point _dragAnchorSeq;
    private double _startDist;
    private double _startAngle;
    private bool _moved;

    // 8 个缩放手柄在本地边界内的比例位置：左上、上、右上、右、右下、下、左下、左
    private static readonly (double FX, double FY)[] HandleFactors =
    {
        (0, 0), (0.5, 0), (1, 0), (1, 0.5), (1, 1), (0.5, 1), (0, 1), (0, 0.5)
    };

    private const double HandleHalfPx = 4.0;
    private const double RotateArmPx = 24.0;
    private const double SnapPx = 8.0;
    private double? _snapGuideX;
    private double? _snapGuideY;

    public PreviewSurface()
    {
        Focusable = false;
        ClipToBounds = true;
    }

    public EditSession? Session
    {
        get => _session;
        set
        {
            _session = value;
            _media.Clear();
            _sceneImage = null;
            ResetDrag();
            InvalidateVisual();
        }
    }

    public long TimeUs
    {
        get => _timeUs;
        set
        {
            var v = Math.Max(0, value);
            if (v == _timeUs) return;
            _timeUs = v;
            InvalidateVisual();
        }
    }

    /// <summary>素材帧到达（视频帧/图片缩略缓存/原生引擎的 D3DImage）。按 clip id 存放。</summary>
    public void SetMedia(string clipId, ImageSource? frame)
    {
        if (frame is null) _media.Remove(clipId);
        else _media[clipId] = frame;
        InvalidateVisual();
    }

    /// <summary>M5：原生场景合成器输出的整幅画面（已包含全部可见图层与变换）。
    /// 非 null 时 OnRender 直接铺这张图（只保留选择框等叠加层）；null 回到逐层绘制（暂停/拖动、旧路径与回退）。</summary>
    public ImageSource? SceneImage
    {
        get => _sceneImage;
        set
        {
            if (ReferenceEquals(_sceneImage, value)) return;
            _sceneImage = value;
            InvalidateVisual();
        }
    }

    /// <summary>取图像的像素尺寸（位图源或 D3DImage）。</summary>
    public static bool TryMediaSize(ImageSource? image, out int width, out int height)
    {
        switch (image)
        {
            case BitmapSource b:
                width = b.PixelWidth; height = b.PixelHeight;
                return width > 0 && height > 0;
            case D3DImage d:
                width = d.PixelWidth; height = d.PixelHeight;
                return width > 0 && height > 0;
            default:
                width = height = 0;
                return false;
        }
    }

    public void ClearMedia()
    {
        if (_media.Count == 0) return;
        _media.Clear();
        InvalidateVisual();
    }

    public void Refresh() => InvalidateVisual();

    /// <summary>一次变换手势提交（已写入撤销栈）。</summary>
    public event EventHandler? TransformCommitted;

    // ---------------- 几何 ----------------

    private Rect StageRect(double viewW, double viewH, double seqW, double seqH) => LayerGeometry.Fit(viewW, viewH, seqW, seqH);

    private Point ToDevice(Point seqPt, Rect stage, double seqW, double seqH) => new(
        stage.X + seqPt.X * stage.Width / seqW,
        stage.Y + seqPt.Y * stage.Height / seqH);

    private Point ToSequence(Point devicePt, Rect stage, double seqW, double seqH) => new(
        (devicePt.X - stage.X) * seqW / stage.Width,
        (devicePt.Y - stage.Y) * seqH / stage.Height);

    /// <summary>取图层本地边界与矩阵（本地→序列坐标）；拿不到（视频帧未到、文字等）返回 false。</summary>
    private bool TryGetLayerGeometry(Clip clip, double pixelsPerDip, double seqW, double seqH, out Rect bounds, out Matrix matrix)
    {
        bounds = Rect.Empty;
        matrix = Matrix.Identity;
        if (clip.Kind == ClipKind.Text)
        {
            if (clip.Text is null) return false;
            var (w, h, _) = TextLayerRenderer.Measure(clip.Text, pixelsPerDip);
            bounds = new Rect(0, 0, w, h);
            matrix = LayerGeometry.LayerMatrix(bounds, clip.Transform ?? TransformState.Center((int)seqW, (int)seqH), seqW, seqH);
            return true;
        }

        if (clip.Kind == ClipKind.Audio) return false;
        if (!_media.TryGetValue(clip.Id, out var img) || !TryMediaSize(img, out var mediaW, out var mediaH))
        {
            // 视频帧还没到：用素材比例兜底做命中与手柄（画面到达后同一位置）。
            var asset = _session?.Document.Assets.FirstOrDefault(a => a.Id == clip.AssetId);
            if (asset is null || (asset.Width ?? 0) <= 0 || (asset.Height ?? 0) <= 0) return false;
            bounds = LayerGeometry.Fit(seqW, seqH, asset.Width ?? 0, asset.Height ?? 0);
        }
        else
        {
            bounds = LayerGeometry.Fit(seqW, seqH, mediaW, mediaH);
        }

        matrix = LayerGeometry.LayerMatrix(bounds, clip.Transform ?? TransformState.Center((int)seqW, (int)seqH), seqW, seqH);
        return true;
    }

    // ---------------- 渲染 ----------------

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        var viewW = ActualWidth;
        var viewH = ActualHeight;
        if (viewW < 8 || viewH < 8) return;
        // 非有效区域（舞台外）用当前皮肤的 PanelBg，和素材箱 / 属性面板一致；只有舞台本身是黑的。
        var outer = (Brush?)TryFindResource("Skin.PanelBg") ?? new SolidColorBrush(Color.FromRgb(0x1B, 0x1D, 0x22));
        dc.DrawRectangle(outer, null, new Rect(0, 0, viewW, viewH));
        var doc = _session?.Document;
        if (doc is null) return;
        var seq = doc.Sequence;
        if (seq.Width <= 0 || seq.Height <= 0) return;
        var stage = StageRect(viewW, viewH, seq.Width, seq.Height);
        dc.DrawRectangle(Brushes.Black, null, stage);
        var ppd = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        dc.PushClip(new RectangleGeometry(stage));
        dc.PushTransform(new MatrixTransform(Matrix.Identity * MakeStage(stage, seq)));
        var layers = SequenceComposition.VisualLayersAt(doc, _timeUs);
        if (_sceneImage is not null)
        {
            // 原生场景合成（M5）：整幅画面已是所有可见图层的合成结果，直接铺满序列画布。
            dc.DrawImage(_sceneImage, new Rect(0, 0, seq.Width, seq.Height));
        }
        else
        {
            // 顶层在前：倒着画，先画底层
            for (var i = layers.Count - 1; i >= 0; i--)
            {
                var clip = layers[i].Clip;
                var t = clip.Transform ?? TransformState.Center(seq.Width, seq.Height);
                var op = Math.Clamp(t.Opacity * clip.Opacity, 0, 1);
                if (op <= 0.001) continue;
                if (clip.Kind == ClipKind.Text && clip.Text is not null)
                {
                    var (w, h, _) = TextLayerRenderer.Measure(clip.Text, ppd);
                    if (w < 0.5 || h < 0.5) continue;
                    var bounds = new Rect(0, 0, w, h);
                    var m = LayerGeometry.LayerMatrix(bounds, t, seq.Width, seq.Height);
                    dc.PushOpacity(op);
                    dc.PushTransform(new MatrixTransform(m));
                    TextLayerRenderer.Draw(dc, clip.Text, ppd);
                    dc.Pop();
                    dc.Pop();
                }
                else if (_media.TryGetValue(clip.Id, out var img) && TryMediaSize(img, out var mediaW, out var mediaH))
                {
                    var bounds = LayerGeometry.Fit(seq.Width, seq.Height, mediaW, mediaH);
                    var m = LayerGeometry.LayerMatrix(bounds, t, seq.Width, seq.Height);
                    dc.PushOpacity(op);
                    dc.PushTransform(new MatrixTransform(m));
                    dc.DrawImage(img, bounds);
                    dc.Pop();
                    dc.Pop();
                }
            }
        }

        dc.Pop(); // stage matrix
        dc.Pop(); // clip

        if (_snapGuideX is { } gx || _snapGuideY is { } gy)
        {
            var accent = (Brush?)TryFindResource("Skin.Accent") ?? new SolidColorBrush(Color.FromRgb(0x2D, 0x8C, 0xF0));
            var guide = new Pen(accent, 1.2) { DashStyle = new DashStyle(new double[] { 4, 3 }, 0) };
            if (_snapGuideX is { } sx)
            {
                var dx = ToDevice(new Point(sx, 0), stage, seq.Width, seq.Height).X;
                dc.DrawLine(guide, new Point(dx, stage.Top), new Point(dx, stage.Bottom));
            }
            if (_snapGuideY is { } sy)
            {
                var dy = ToDevice(new Point(0, sy), stage, seq.Width, seq.Height).Y;
                dc.DrawLine(guide, new Point(stage.Left, dy), new Point(stage.Right, dy));
            }
        }

        DrawSelection(dc, doc, layers, stage, ppd);
    }

    private static Matrix MakeStage(Rect stage, SequenceSettings seq)
    {
        var m = Matrix.Identity;
        m.Scale(stage.Width / seq.Width, stage.Height / seq.Height);
        m.Translate(stage.X, stage.Y);
        return m;
    }
    private void DrawSelection(DrawingContext dc, ProjectDocument doc, IReadOnlyList<FrameSource> layers, Rect stage, double ppd)
    {
        if (_session is null) return;
        var selected = _session.SelectedClips().ToList();
        if (selected.Count != 1) return;
        var (track, clip) = selected[0];
        // 只有当前时间可见的图层才画手柄（否则会画在看不见的东西上）
        if (!layers.Any(l => l.Clip.Id == clip.Id)) return;
        if (!TryGetLayerGeometry(clip, ppd, doc.Sequence.Width, doc.Sequence.Height, out var bounds, out var m)) return;
        var corners = LayerGeometry.Corners(m, bounds);
        var accent = (Brush?)TryFindResource("Skin.Accent") ?? new SolidColorBrush(Color.FromRgb(45, 140, 240));
        var pen = new Pen(accent, 1.5);
        var dev = corners.Select(c => ToDevice(c, stage, doc.Sequence.Width, doc.Sequence.Height)).ToArray();
        var poly = new StreamGeometry();
        using (var g = poly.Open())
        {
            g.BeginFigure(dev[0], false, true);
            g.PolyLineTo(dev.Skip(1).ToArray(), true, true);
        }
        poly.Freeze();
        dc.DrawGeometry(null, pen, poly);

        Point HandlePoint(int i)
        {
            var p = new Point(bounds.X + HandleFactors[i].FX * bounds.Width, bounds.Y + HandleFactors[i].FY * bounds.Height);
            return ToDevice(m.Transform(p), stage, doc.Sequence.Width, doc.Sequence.Height);
        }

        // 旋转手柄：上边中点向上 24px
        var topMid = HandlePoint(1);
        var bottomMid = HandlePoint(5);
        var up = new Vector(topMid.X - bottomMid.X, topMid.Y - bottomMid.Y);
        if (up.Length > 0.01) up.Normalize(); else up = new Vector(0, -1);
        var rotPt = new Point(topMid.X + up.X * RotateArmPx, topMid.Y + up.Y * RotateArmPx);
        dc.DrawLine(new Pen(accent, 1), topMid, rotPt);
        dc.DrawEllipse(Brushes.White, new Pen(accent, 1.5), rotPt, 4.5, 4.5);

        for (var i = 0; i < 8; i++)
        {
            var hp = HandlePoint(i);
            dc.DrawRectangle(Brushes.White, new Pen(accent, 1.5), new Rect(hp.X - HandleHalfPx, hp.Y - HandleHalfPx, HandleHalfPx * 2, HandleHalfPx * 2));
        }
    }

    // ---------------- 鼠标 ----------------

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (_session is null) return;
        var doc = _session.Document;
        var seq = doc.Sequence;
        var viewW = ActualWidth;
        var viewH = ActualHeight;
        if (viewW < 8 || viewH < 8) return;
        var stage = StageRect(viewW, viewH, seq.Width, seq.Height);
        var device = e.GetPosition(this);
        var seqPt = ToSequence(device, stage, seq.Width, seq.Height);
        var ppd = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var layers = SequenceComposition.VisualLayersAt(doc, _timeUs);

        // 1) 已有单选且可见：先测手柄
        var selected = _session.SelectedClips().ToList();
        if (selected.Count == 1)
        {
            var (track, clip) = selected[0];
            if (layers.Any(l => l.Clip.Id == clip.Id)
                && TryGetLayerGeometry(clip, ppd, seq.Width, seq.Height, out var bounds, out var m))
            {
                var handle = HitHandle(device, bounds, m, stage, seq);
                if (handle == 8)
                {
                    BeginDrag(DragKind.Rotate, track, clip, bounds, handle, seqPt);
                    e.Handled = true;
                    return;
                }

                if (handle >= 0)
                {
                    BeginDrag(DragKind.Scale, track, clip, bounds, handle, seqPt);
                    e.Handled = true;
                    return;
                }
            }
        }

        // 2) 命中可见图层（顶层优先）：选中并准备移动
        for (var i = 0; i < layers.Count; i++)
        {
            var clip = layers[i].Clip;
            var track = layers[i].Track;
            if (!TryGetLayerGeometry(clip, ppd, seq.Width, seq.Height, out var bounds, out var m)) continue;
            if (!m.HasInverse) continue;
            var inv = m;
            inv.Invert();
            var local = inv.Transform(seqPt);
            if (!bounds.Contains(local)) continue;
            var reference = new ClipRef(clip.Id, track.Id);
            if (!_session.Selected.Contains(reference) || _session.Selected.Count != 1)
            {
                _session.SelectOnly(reference);
            }

            BeginDrag(DragKind.Move, track, clip, bounds, -1, seqPt);
            e.Handled = true;
            return;
        }
    }

    private void BeginDrag(DragKind kind, Track track, Clip clip, Rect bounds, int handle, Point seqPt)
    {
        if (_session is null) return;
        var t = (clip.Transform ?? TransformState.Center(_session.Document.Sequence.Width, _session.Document.Sequence.Height)).Clone();
        t.Clamp();
        _drag = kind;
        _dragTrack = track;
        _dragClipId = clip.Id;
        _dragBounds = bounds;
        _handle = handle;
        _dragStart = t;
        _undoBase = _session.CaptureState();
        _downSeq = seqPt;
        _dragAnchorSeq = new Point(t.X, t.Y);
        _startDist = Math.Max(1e-6, (seqPt - _dragAnchorSeq).Length);
        _startAngle = Math.Atan2(seqPt.Y - _dragAnchorSeq.Y, seqPt.X - _dragAnchorSeq.X);
        _moved = false;
        CaptureMouse();
        Cursor = kind switch
        {
            DragKind.Move => Cursors.SizeAll,
            DragKind.Scale => Cursors.SizeNWSE,
            DragKind.Rotate => Cursors.Hand,
            _ => Cursors.Arrow
        };
    }

    private int HitHandle(Point device, Rect bounds, Matrix m, Rect stage, SequenceSettings seq)
    {
        Point DevAt(int i)
        {
            var p = new Point(bounds.X + HandleFactors[i].FX * bounds.Width, bounds.Y + HandleFactors[i].FY * bounds.Height);
            return ToDevice(m.Transform(p), stage, seq.Width, seq.Height);
        }

        if ((device - DevAt(1)).Length <= 9) { /* 上边中点可能同时是缩放手柄；旋转圆点在更远处 */ }
        var topMid = DevAt(1);
        var bottomMid = DevAt(5);
        var up = new Vector(topMid.X - bottomMid.X, topMid.Y - bottomMid.Y);
        if (up.Length > 0.01) up.Normalize(); else up = new Vector(0, -1);
        var rot = new Point(topMid.X + up.X * RotateArmPx, topMid.Y + up.Y * RotateArmPx);
        if ((device - rot).Length <= 8) return 8;
        for (var i = 0; i < 8; i++)
        {
            if ((device - DevAt(i)).Length <= 7) return i;
        }

        return -1;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_drag == DragKind.None || _session is null || _dragStart is null || _dragClipId is null) return;
        if (e.LeftButton != MouseButtonState.Pressed) return;
        var doc = _session.Document;
        var seq = doc.Sequence;
        var stage = StageRect(ActualWidth, ActualHeight, seq.Width, seq.Height);
        var seqPt = ToSequence(e.GetPosition(this), stage, seq.Width, seq.Height);
        if (Math.Abs(seqPt.X - _downSeq.X) > 0.2 || Math.Abs(seqPt.Y - _downSeq.Y) > 0.2) _moved = true;
        var live = _dragStart.Clone();
        var anchor = _dragAnchorSeq;
        switch (_drag)
        {
            case DragKind.Move:
                live.X = _dragStart.X + (seqPt.X - _downSeq.X);
                live.Y = _dragStart.Y + (seqPt.Y - _downSeq.Y);
                ApplyMoveSnap(live, stage, seq, _dragBounds);
                break;
            case DragKind.Scale:
                ApplyScale(live, seqPt, anchor);
                _snapGuideX = null;
                _snapGuideY = null;
                break;
            case DragKind.Rotate:
                var ang = Math.Atan2(seqPt.Y - anchor.Y, seqPt.X - anchor.X);
                var delta = (ang - _startAngle) * 180.0 / Math.PI;
                live.Rotation = NormalizeAngle(_dragStart.Rotation + delta);
                _snapGuideX = null;
                _snapGuideY = null;
                break;
        }

        live.Clamp();
        _session.SetTransformLive(_dragClipId, live);
        e.Handled = true;
    }

    /// <summary>拖动移动图层时把图层外框的左/中/右（上/中/下）吸附到舞台边缘与中线，阈值 8 屏幕像素。</summary>
    private void ApplyMoveSnap(TransformState live, Rect stage, SequenceSettings seq, Rect bounds)
    {
        _snapGuideX = null;
        _snapGuideY = null;
        if (stage.Width <= 0.5 || stage.Height <= 0.5 || seq.Width <= 0 || seq.Height <= 0) return;
        var m = LayerGeometry.LayerMatrix(bounds, live, seq.Width, seq.Height);
        var pts = LayerGeometry.Corners(m, bounds);
        var minX = pts.Min(p => p.X);
        var maxX = pts.Max(p => p.X);
        var minY = pts.Min(p => p.Y);
        var maxY = pts.Max(p => p.Y);
        var thX = SnapPx * seq.Width / stage.Width;
        var thY = SnapPx * seq.Height / stage.Height;
        double best = thX + 1;
        double shift = 0;
        double guide = 0;
        foreach (var edge in new[] { minX, (minX + maxX) / 2.0, maxX })
        {
            foreach (var line in new[] { 0.0, seq.Width / 2.0, seq.Width })
            {
                var d = line - edge;
                if (Math.Abs(d) <= thX && Math.Abs(d) < Math.Abs(best))
                {
                    best = Math.Abs(d);
                    shift = d;
                    guide = line;
                }
            }
        }
        if (best <= thX)
        {
            live.X += shift;
            _snapGuideX = guide;
        }

        best = thY + 1;
        shift = 0;
        guide = 0;
        foreach (var edge in new[] { minY, (minY + maxY) / 2.0, maxY })
        {
            foreach (var line in new[] { 0.0, seq.Height / 2.0, seq.Height })
            {
                var d = line - edge;
                if (Math.Abs(d) <= thY && Math.Abs(d) < Math.Abs(best))
                {
                    best = Math.Abs(d);
                    shift = d;
                    guide = line;
                }
            }
        }
        if (best <= thY)
        {
            live.Y += shift;
            _snapGuideY = guide;
        }
    }

    private void ApplyScale(TransformState live, Point seqPt, Point anchor)
    {
        if (_dragStart is null) return;
        var delta = seqPt - anchor;
        var isCorner = _handle is 0 or 2 or 4 or 6;
        if (isCorner || _handle < 0)
        {
            var factor = delta.Length / _startDist;
            live.ScaleX = _dragStart.ScaleX * factor;
            live.ScaleY = _dragStart.ScaleY * factor;
            return;
        }

        // 边手柄：只缩放一个轴，用本地轴方向上的投影比，避免侧滑误改另一轴。
        var rot = _dragStart.Rotation * Math.PI / 180.0;
        var isVertical = _handle is 1 or 5;
        var ex = isVertical ? -Math.Sin(rot) : Math.Cos(rot);
        var ey = isVertical ? Math.Cos(rot) : Math.Sin(rot);
        // 起始手柄相对锚点的向量（世界坐标）
        var fx = isVertical ? _dragStart.AnchorX : (_handle == 3 ? 1.0 : 0.0);
        var fy = isVertical ? (_handle == 5 ? 1.0 : 0.0) : _dragStart.AnchorY;
        var bx = _dragBounds.X + fx * _dragBounds.Width;
        var by = _dragBounds.Y + fy * _dragBounds.Height;
        // 用起始矩阵计算手柄在序列坐标里的位置
        var seq = _session!.Document.Sequence;
        var m0 = LayerGeometry.LayerMatrix(_dragBounds, _dragStart, seq.Width, seq.Height);
        var startHandle = m0.Transform(new Point(bx, by));
        var v0 = startHandle - anchor;
        var v1 = new Vector(delta.X, delta.Y);
        var proj0 = v0.X * ex + v0.Y * ey;
        var proj1 = v1.X * ex + v1.Y * ey;
        if (Math.Abs(proj0) < 1e-6) return;
        var f = proj1 / proj0;
        if (isVertical) live.ScaleY = _dragStart.ScaleY * f;
        else live.ScaleX = _dragStart.ScaleX * f;
    }

    private static double NormalizeAngle(double deg)
    {
        while (deg > 180) deg -= 360;
        while (deg < -180) deg += 360;
        return deg;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        FinishDrag();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (_drag != DragKind.None) FinishDrag();
    }

    private void FinishDrag()
    {
        if (_drag == DragKind.None) return;
        var moved = _moved;
        var clipId = _dragClipId;
        var undoBase = _undoBase;
        ResetDrag();
        if (moved && _session is not null && clipId is not null && undoBase is not null)
        {
            _session.RecordUndoSnapshot(undoBase);
            TransformCommitted?.Invoke(this, EventArgs.Empty);
        }
    }

    private void ResetDrag()
    {
        if (IsMouseCaptured) ReleaseMouseCapture();
        _drag = DragKind.None;
        _dragClipId = null;
        _dragTrack = null;
        _handle = -1;
        _dragStart = null;
        _undoBase = null;
        _moved = false;
        _snapGuideX = null;
        _snapGuideY = null;
        Cursor = Cursors.Arrow;
    }
}
