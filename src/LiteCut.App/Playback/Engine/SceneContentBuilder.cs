using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LiteCut.App.Preview;
using LiteCut.Core.Playback;

namespace LiteCut.App.Playback.Engine;

/// <summary>M5：非视频图层（文字/图片）在 UI 线程预渲染成的 BGRA8 像素内容，交给 SceneCompositor 做成纹理。</summary>
public sealed class SceneContent
{
    public required string ClipId { get; init; }
    public required byte[] Bgra { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
    /// <summary>图层本地边界的宽（文字层=文本框宽；图片层=图片像素宽）。</summary>
    public double ContentWidth { get; init; }
    public double ContentHeight { get; init; }
    public bool IsText { get; init; }
}

public static class SceneContentBuilder
{
    /// <summary>收集 [fromUs, toUs) 内可见的文字/图片层并光栅化成 BGRA（premultiplied）。</summary>
    public static List<SceneContent> Build(PlaybackSnapshot snapshot, long fromUs, long toUs)
    {
        var list = new List<SceneContent>();
        foreach (var track in snapshot.VideoTracks)
        {
            foreach (var clip in track.Clips)
            {
                if (!clip.IsText && !clip.IsImage) continue;
                if (clip.EndUs <= fromUs || clip.StartUs >= toUs) continue;
                try
                {
                    var c = clip.IsText ? BuildText(clip) : BuildImage(clip);
                    if (c != null) list.Add(c);
                }
                catch
                {
                    // 坏图层（缺文件/坏图）忽略这一层，不拖垮整条预览。
                }
            }
        }
        return list;
    }

    private static SceneContent? BuildText(PlaybackClip clip)
    {
        var st = TextLayerRenderer.Normalized(clip.Text);
        var (w, h, _) = TextLayerRenderer.Measure(st, 1.0);
        if (w <= 0 || h <= 0) return null;
        int pw = Math.Max(1, (int)Math.Ceiling(w));
        int ph = Math.Max(1, (int)Math.Ceiling(h));
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            TextLayerRenderer.Draw(dc, st, 1.0);
        }
        var rtb = new RenderTargetBitmap(pw, ph, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(visual);
        var buf = new byte[pw * ph * 4];
        rtb.CopyPixels(buf, pw * 4, 0);
        return new SceneContent
        {
            ClipId = clip.ClipId, Bgra = buf, Width = pw, Height = ph,
            ContentWidth = w, ContentHeight = h, IsText = true,
        };
    }

    private static SceneContent? BuildImage(PlaybackClip clip)
    {
        if (string.IsNullOrEmpty(clip.AssetPath) || !File.Exists(clip.AssetPath)) return null;
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.UriSource = new Uri(clip.AssetPath, UriKind.Absolute);
        bmp.EndInit();
        bmp.Freeze();
        BitmapSource src = bmp;
        if (src.Format != PixelFormats.Pbgra32)
            src = new FormatConvertedBitmap(src, PixelFormats.Pbgra32, null, 0);
        int w = src.PixelWidth, h = src.PixelHeight;
        if (w <= 0 || h <= 0) return null;
        var buf = new byte[(long)w * h * 4 <= int.MaxValue ? w * h * 4 : 0];
        if (buf.Length == 0) return null;
        src.CopyPixels(buf, w * 4, 0);
        return new SceneContent
        {
            ClipId = clip.ClipId, Bgra = buf, Width = w, Height = h,
            ContentWidth = clip.Width > 0 ? clip.Width : w,
            ContentHeight = clip.Height > 0 ? clip.Height : h,
            IsText = false,
        };
    }
}
