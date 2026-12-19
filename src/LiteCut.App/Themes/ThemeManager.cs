using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace LiteCut.App.Themes;

/// <summary>把 SkinTokens 变成 WPF 资源（SPEC §1.6）：全部经 DynamicResource 引用，切换只换资源。</summary>
public static class ThemeManager
{
    private const string BrushDictMarker = "LiteCutSkin";

    public static void Apply(Core.Skin.SkinDefinition skin, ResourceDictionary appResources)
    {
        var t = skin.Tokens;
        var dict = new ResourceDictionary();
        dict[BrushDictMarker] = true;

        Brush B(string hex)
        {
            var c = (Color)ColorConverter.ConvertFromString(hex);
            var brush = new SolidColorBrush(c);
            brush.Freeze();
            return brush;
        }

        dict["Skin.WindowBg"] = B(t.WindowBg);
        dict["Skin.PanelBg"] = B(t.PanelBg);
        dict["Skin.PanelBorder"] = B(t.PanelBorder);
        dict["Skin.TextPrimary"] = B(t.TextPrimary);
        dict["Skin.TextSecondary"] = B(t.TextSecondary);
        dict["Skin.TextDisabled"] = B(t.TextDisabled);
        dict["Skin.Accent"] = B(t.Accent);
        dict["Skin.AccentText"] = B(t.AccentText);
        dict["Skin.HoverBg"] = B(t.HoverBg);
        dict["Skin.SelectionBg"] = B(t.SelectionBg);
        dict["Skin.FocusRing"] = B(t.FocusRing);
        dict["Skin.RulerBg"] = B(t.RulerBg);
        dict["Skin.TrackBg"] = B(t.TrackBg);
        dict["Skin.TrackHeaderBg"] = B(t.TrackHeaderBg);
        dict["Skin.ClipVideo"] = B(t.ClipVideo);
        dict["Skin.ClipAudio"] = B(t.ClipAudio);
        dict["Skin.ClipImage"] = B(t.ClipImage);
        dict["Skin.ClipSelected"] = B(t.ClipSelected);
        dict["Skin.ClipOffline"] = B(t.ClipOffline);
        dict["Skin.GapBg"] = B(t.GapBg);
        dict["Skin.Playhead"] = B(t.Playhead);
        dict["Skin.Waveform"] = B(t.Waveform);
        dict["Skin.InOutMarker"] = B(t.InOutMarker);
        dict["Skin.MenuBg"] = B(t.PanelBg);
        dict["Skin.FontFamily"] = new FontFamily(string.IsNullOrWhiteSpace(t.FontFamily) ? "Microsoft YaHei UI" : t.FontFamily);
        dict["Skin.FontSize"] = t.FontSizeBase > 6 && t.FontSizeBase < 48 ? t.FontSizeBase : 12d;
        dict["Skin.RowHeight"] = t.RowHeight;
        dict["Skin.Pad"] = t.Pad;
        dict["Skin.Radius"] = new CornerRadius(Math.Clamp(t.CornerRadius, 0, 24));

        // 皮肤字典固定在第 0 位；样式字典保留
        var merged = appResources.MergedDictionaries;
        for (var i = merged.Count - 1; i >= 0; i--)
        {
            if (merged[i].Contains(BrushDictMarker))
                merged.RemoveAt(i);
        }

        merged.Insert(0, dict);
    }
}
