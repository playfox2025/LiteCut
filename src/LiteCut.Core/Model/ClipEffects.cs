namespace LiteCut.Core.Model;

/// <summary>
/// 画面变换（v0.2.0，对应 PR「运动/变换」）。坐标以序列像素为单位，原点左上、X 向右、Y 向下。
/// X/Y 是锚点（AnchorX/AnchorY 为剪辑本地边界内的 0..1 比例）落在序列画面中的位置；
/// 默认 位置 = 画面中心、锚点 = 中心、缩放 1、旋转 0、不透明度 100%。
/// </summary>
public sealed class TransformState
{
    public double X { get; set; }
    public double Y { get; set; }
    public double ScaleX { get; set; } = 1;
    public double ScaleY { get; set; } = 1;
    public double Rotation { get; set; }
    public double AnchorX { get; set; } = 0.5;
    public double AnchorY { get; set; } = 0.5;
    /// <summary>0..1（界面显示 0..100%）。</summary>
    public double Opacity { get; set; } = 1;

    public TransformState Clone() => new()
    {
        X = X, Y = Y, ScaleX = ScaleX, ScaleY = ScaleY, Rotation = Rotation,
        AnchorX = AnchorX, AnchorY = AnchorY, Opacity = Opacity
    };

    public void Clamp()
    {
        if (double.IsNaN(X) || double.IsInfinity(X)) X = 0;
        if (double.IsNaN(Y) || double.IsInfinity(Y)) Y = 0;
        ScaleX = Math.Clamp(double.IsFinite(ScaleX) ? ScaleX : 1, 0.01, 20);
        ScaleY = Math.Clamp(double.IsFinite(ScaleY) ? ScaleY : 1, 0.01, 20);
        if (!double.IsFinite(Rotation)) Rotation = 0;
        AnchorX = Math.Clamp(double.IsFinite(AnchorX) ? AnchorX : 0.5, 0, 1);
        AnchorY = Math.Clamp(double.IsFinite(AnchorY) ? AnchorY : 0.5, 0, 1);
        Opacity = Math.Clamp(double.IsFinite(Opacity) ? Opacity : 1, 0, 1);
    }

    public static TransformState Center(int seqWidth, int seqHeight) => new() { X = seqWidth / 2.0, Y = seqHeight / 2.0 };
}

/// <summary>文字图层内容与样式（v0.2.0，对齐 PR 文字属性里可落地的一部分）。</summary>
public sealed class TextState
{
    public string Content { get; set; } = "文字";
    public string FontFamily { get; set; } = "Microsoft YaHei UI";
    /// <summary>字号：序列像素（1920×1080 基准）。</summary>
    public double FontSize { get; set; } = 72;
    public bool Bold { get; set; }
    public bool Italic { get; set; }
    /// <summary>#RRGGBB 或 #AARRGGBB。</summary>
    public string Color { get; set; } = "#FFFFFFFF";
    /// <summary>left / center / right</summary>
    public string Alignment { get; set; } = "center";
    public double LetterSpacing { get; set; }
    public double LineSpacing { get; set; } = 1.25;
    public bool StrokeEnabled { get; set; }
    public string StrokeColor { get; set; } = "#FF000000";
    public double StrokeWidth { get; set; } = 2;
    public bool BackgroundEnabled { get; set; }
    public string BackgroundColor { get; set; } = "#CC000000";
    public double BackgroundPadding { get; set; } = 10;
    public bool ShadowEnabled { get; set; }
    public string ShadowColor { get; set; } = "#99000000";
    public double ShadowOffsetX { get; set; } = 3;
    public double ShadowOffsetY { get; set; } = 3;

    public TextState Clone() => new()
    {
        Content = Content, FontFamily = FontFamily, FontSize = FontSize, Bold = Bold, Italic = Italic,
        Color = Color, Alignment = Alignment, LetterSpacing = LetterSpacing, LineSpacing = LineSpacing,
        StrokeEnabled = StrokeEnabled, StrokeColor = StrokeColor, StrokeWidth = StrokeWidth,
        BackgroundEnabled = BackgroundEnabled, BackgroundColor = BackgroundColor, BackgroundPadding = BackgroundPadding,
        ShadowEnabled = ShadowEnabled, ShadowColor = ShadowColor, ShadowOffsetX = ShadowOffsetX, ShadowOffsetY = ShadowOffsetY
    };

    public void Clamp()
    {
        Content ??= "";
        if (string.IsNullOrWhiteSpace(FontFamily)) FontFamily = "Microsoft YaHei UI";
        FontSize = Math.Clamp(double.IsFinite(FontSize) ? FontSize : 72, 6, 600);
        Color = NormalizeColor(Color, "#FFFFFFFF");
        StrokeColor = NormalizeColor(StrokeColor, "#FF000000");
        BackgroundColor = NormalizeColor(BackgroundColor, "#CC000000");
        ShadowColor = NormalizeColor(ShadowColor, "#99000000");
        Alignment = Alignment is "left" or "center" or "right" ? Alignment : "center";
        LetterSpacing = Math.Clamp(double.IsFinite(LetterSpacing) ? LetterSpacing : 0, -50, 200);
        LineSpacing = Math.Clamp(double.IsFinite(LineSpacing) ? LineSpacing : 1.25, 0.5, 5);
        StrokeWidth = Math.Clamp(double.IsFinite(StrokeWidth) ? StrokeWidth : 2, 0, 60);
        BackgroundPadding = Math.Clamp(double.IsFinite(BackgroundPadding) ? BackgroundPadding : 10, 0, 200);
        ShadowOffsetX = Math.Clamp(double.IsFinite(ShadowOffsetX) ? ShadowOffsetX : 3, -200, 200);
        ShadowOffsetY = Math.Clamp(double.IsFinite(ShadowOffsetY) ? ShadowOffsetY : 3, -200, 200);
    }

    private static string NormalizeColor(string? value, string fallback)
    {
        if (string.IsNullOrWhiteSpace(value)) return fallback;
        var s = value.Trim();
        if (!s.StartsWith('#')) s = "#" + s;
        var hex = s[1..];
        if ((hex.Length == 6 || hex.Length == 8) && hex.All(Uri.IsHexDigit)) return s.ToUpperInvariant();
        return fallback;
    }
}
