using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using LiteCut.Core.Model;

namespace LiteCut.App.Preview;

/// <summary>
/// 图层几何的唯一约定（预览命中/手柄、导出滤镜参数、文字 PNG 预渲染共用）：
/// - 图层本地空间：媒体层是“适配进序列画布后的矩形”（Fit，居中）；文字层是 (0,0,W,H) 的文本框。
/// - Transform.X/Y 是锚点在序列像素坐标里的位置（原点左上）；Anchor 是本地边界内的 0..1 比例；
///   变换顺序：以锚点为中心 → 缩放 → 旋转 → 平移。
/// </summary>
public static class LayerGeometry
{
    public static Rect Fit(double outerW, double outerH, double contentW, double contentH)
    {
        if (contentW <= 0 || contentH <= 0 || outerW <= 0 || outerH <= 0) return new Rect(0, 0, outerW, outerH);
        var k = Math.Min(outerW / contentW, outerH / contentH);
        var w = contentW * k;
        var h = contentH * k;
        return new Rect((outerW - w) / 2, (outerH - h) / 2, w, h);
    }

    public static Matrix LayerMatrix(Rect bounds, TransformState raw, double seqW, double seqH, double outW = -1, double outH = -1)
    {
        var t = raw.Clone();
        t.Clamp();
        var ax = bounds.X + t.AnchorX * bounds.Width;
        var ay = bounds.Y + t.AnchorY * bounds.Height;
        var m = Matrix.Identity;
        m.Translate(-ax, -ay);
        m.Scale(t.ScaleX, t.ScaleY);
        m.Rotate(t.Rotation);
        m.Translate(t.X, t.Y);
        if (outW > 0 && outH > 0 && (Math.Abs(outW - seqW) > 0.01 || Math.Abs(outH - seqH) > 0.01))
            m.Scale(outW / seqW, outH / seqH);
        return m;
    }

    /// <summary>本地矩形四角（顺时针：左上、右上、右下、左下）变换到输出坐标。</summary>
    public static Point[] Corners(Matrix m, Rect r) => new[]
    {
        m.Transform(new Point(r.Left, r.Top)),
        m.Transform(new Point(r.Right, r.Top)),
        m.Transform(new Point(r.Right, r.Bottom)),
        m.Transform(new Point(r.Left, r.Bottom))
    };

    public static Color ParseColor(string? hex, Color fallback)
    {
        if (string.IsNullOrWhiteSpace(hex)) return fallback;
        try
        {
            var obj = ColorConverter.ConvertFromString(hex.Trim());
            if (obj is Color c) return c;
        }
        catch
        {
            // 非法颜色回退默认
        }

        return fallback;
    }

    public static SolidColorBrush BrushOf(string? hex, Color fallback)
    {
        var b = new SolidColorBrush(ParseColor(hex, fallback));
        b.Freeze();
        return b;
    }
}

public static class TextLayerRenderer
{
    public static TextState Normalized(TextState? state)
    {
        var st = (state ?? new TextState()).Clone();
        st.Clamp();
        if (string.IsNullOrEmpty(st.FontFamily)) st.FontFamily = "Microsoft YaHei UI";
        return st;
    }

    public static double LineAdvance(TextState st) => Math.Max(1, st.FontSize * Math.Max(0.5, st.LineSpacing));

    public static (double Width, double Height, double Pad) Measure(TextState? raw, double pixelsPerDip = 1.0)
    {
        var st = Normalized(raw);
        var (widths, heights) = LineMetrics(st, pixelsPerDip);
        var maxW = widths.Count == 0 ? 0 : widths.Max();
        var advance = LineAdvance(st);
        var textH = heights.Count == 0 ? advance : (heights.Count - 1) * advance + heights.Max();
        var pad = st.BackgroundEnabled ? Math.Max(0, st.BackgroundPadding) : 0;
        return (maxW + pad * 2, textH + pad * 2, pad);
    }

    private static (List<double> Widths, List<double> Heights) LineMetrics(TextState st, double pixelsPerDip)
    {
        var typeface = TypefaceOf(st);
        var lines = SplitLines(st.Content);
        var widths = new List<double>(lines.Count);
        var heights = new List<double>(lines.Count);
        foreach (var (line, ft) in BuildLines(st, lines, typeface, pixelsPerDip))
        {
            widths.Add(string.IsNullOrEmpty(line) ? 0 : ft.WidthIncludingTrailingWhitespace);
            heights.Add(ft.Height);
        }

        return (widths, heights);
    }

    private static Typeface TypefaceOf(TextState st) => new(
        new FontFamily(string.IsNullOrWhiteSpace(st.FontFamily) ? "Microsoft YaHei UI" : st.FontFamily),
        st.Italic ? FontStyles.Italic : FontStyles.Normal,
        st.Bold ? FontWeights.Bold : FontWeights.Normal,
        FontStretches.Normal);

    private static List<string> SplitLines(string? content)
    {
        var text = (content ?? "").Replace("\r\n", "\n").Replace('\r', '\n');
        var lines = text.Split('\n').ToList();
        if (lines.Count == 0) lines.Add("");
        return lines;
    }

    private static List<(string Line, FormattedText Text)> BuildLines(TextState st, List<string> lines, Typeface typeface, double pixelsPerDip)
    {
        var result = new List<(string, FormattedText)>(lines.Count);
        foreach (var line in lines)
        {
            var ft = new FormattedText(
                line.Length == 0 ? " " : line,
                CultureInfo.CurrentCulture,
                FlowDirection.LeftToRight,
                typeface,
                Math.Max(1, st.FontSize),
                Brushes.White,
                pixelsPerDip);
            result.Add((line, ft));
        }

        return result;
    }

    /// <summary>在本地坐标 (0,0)-(Width,Height) 画出整个文字层（含背景、阴影、描边、填充）。</summary>
    public static void Draw(DrawingContext dc, TextState? raw, double pixelsPerDip)
    {
        var st = Normalized(raw);
        var typeface = TypefaceOf(st);
        var lines = SplitLines(st.Content);
        var built = BuildLines(st, lines, typeface, pixelsPerDip);
        var advance = LineAdvance(st);
        var widths = built.Select(b => b.Line.Length == 0 ? 0 : b.Text.WidthIncludingTrailingWhitespace).ToList();
        var maxW = widths.Count == 0 ? 0 : widths.Max();
        var textH = built.Count == 0 ? advance : (built.Count - 1) * advance + built.Max(b => b.Text.Height);
        var pad = st.BackgroundEnabled ? Math.Max(0, st.BackgroundPadding) : 0;
        var boxW = maxW + pad * 2;
        var boxH = textH + pad * 2;

        if (st.BackgroundEnabled)
        {
            var bg = LayerGeometry.BrushOf(st.BackgroundColor, Color.FromArgb(0xCC, 0, 0, 0));
            dc.DrawRoundedRectangle(bg, null, new Rect(0, 0, boxW, boxH), 4, 4);
        }

        var fill = LayerGeometry.BrushOf(st.Color, Colors.White);
        var shadow = st.ShadowEnabled ? LayerGeometry.BrushOf(st.ShadowColor, Color.FromArgb(0x99, 0, 0, 0)) : null;
        Pen? strokePen = null;
        if (st.StrokeEnabled && st.StrokeWidth > 0)
        {
            strokePen = new Pen(LayerGeometry.BrushOf(st.StrokeColor, Colors.Black), st.StrokeWidth * 2)
            {
                LineJoin = PenLineJoin.Round,
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round
            };
            strokePen.Freeze();
        }

        for (var i = 0; i < built.Count; i++)
        {
            var (line, ft) = built[i];
            if (line.Length == 0) continue;
            var w = ft.WidthIncludingTrailingWhitespace;
            var x = pad + st.Alignment switch
            {
                "left" => 0,
                "right" => maxW - w,
                _ => (maxW - w) / 2
            };
            var y = pad + i * advance;
            var geometry = ft.BuildGeometry(new Point(x, y));
            if (shadow is not null)
            {
                dc.PushTransform(new TranslateTransform(st.ShadowOffsetX, st.ShadowOffsetY));
                dc.DrawGeometry(shadow, null, geometry);
                dc.Pop();
            }

            if (strokePen is not null) dc.DrawGeometry(null, strokePen, geometry);
            dc.DrawGeometry(fill, null, geometry);
        }
    }

    /// <summary>把文字层按序列分辨率预渲染成整幅 PNG（透明底），导出时作为一层叠加。</summary>
    public static byte[] RenderPng(Clip clip, SequenceSettings seq, int outW, int outH)
    {
        outW = Math.Max(2, outW);
        outH = Math.Max(2, outH);
        var st = Normalized(clip.Text);
        var (w, h, _) = Measure(st, 1.0);
        var bounds = new Rect(0, 0, w, h);
        var t = clip.Transform ?? TransformState.Center(seq.Width, seq.Height);
        var m = LayerGeometry.LayerMatrix(bounds, t, seq.Width, seq.Height, outW, outH);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.PushOpacity(Math.Clamp(t.Opacity, 0, 1));
            dc.PushTransform(new MatrixTransform(m));
            Draw(dc, st, 1.0);
            dc.Pop();
            dc.Pop();
        }

        var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(outW, outH, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(visual);
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
        using var ms = new MemoryStream();
        encoder.Save(ms);
        return ms.ToArray();
    }
}
