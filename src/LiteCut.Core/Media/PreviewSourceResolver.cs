using LiteCut.Core.Config;
using LiteCut.Core.Model;

namespace LiteCut.Core.Media;

/// <summary>一次预览取帧 / 帧泵的解析结果（纯数据，便于单测）。</summary>
public sealed class PreviewResolution
{
    /// <summary>实际要解码的文件：原画 = 素材原文件；代理就绪 = 代理文件；缺代理时先回退原文件。</summary>
    public required string Path { get; init; }
    public bool IsProxy { get; init; }
    /// <summary>原画：素材宽高（未知为 0）；代理：预设画布尺寸。</summary>
    public int CanvasWidth { get; init; }
    public int CanvasHeight { get; init; }
    /// <summary>选中了预设但该素材还没有对应规格的代理，需要后台生成（此时 Path 先回退原画）。</summary>
    public bool NeedsBuild { get; init; }
    /// <summary>命中的预设 Id（无预设或原画时为 null）。</summary>
    public string? PresetId { get; init; }
    /// <summary>选中预设但源素材本身已满足规格（H.264 8-bit、体积/帧率不超预设），直接用原素材，无需生成。</summary>
    public bool DirectOriginal { get; init; }
}

/// <summary>预览代理是否需要生成的纯策略（Alpha_v0.9.2）。</summary>
public static class ProxyPolicy
{
    private static readonly HashSet<string> EightBitFormats = new(StringComparer.OrdinalIgnoreCase)
    {
        "yuv420p", "yuvj420p", "yuv422p", "yuvj422p", "yuv444p", "yuvj444p", "yuv440p", "yuvj440p",
        "yuv411p", "yuv410p", "yuva420p", "yuva422p", "yuva444p", "nv12", "nv21", "nv16", "nv24",
        "rgb24", "bgr24", "rgba", "bgra", "argb", "abgr", "gbrp", "gbrap", "gray", "y8",
        "uyvy422", "yuyv422"
    };

    /// <summary>像素格式是否 8-bit（未知一律按“不是”，保守地生成代理）。</summary>
    public static bool IsEightBit(string? pixFmt) =>
        !string.IsNullOrWhiteSpace(pixFmt) && EightBitFormats.Contains(pixFmt.Trim());

    /// <summary>
    /// 是否需要为该素材生成预设规格的代理：
    /// 源本身是 H.264 8-bit、宽高不超预设（按比例缩小后）、帧率不高于预设 → 不需要（直接用原素材）。
    /// 非视频 / 离线 / HEVC / 10-bit / 更大 / 更高帧率 / 元数据未知 → 需要。
    /// </summary>
    public static bool NeedsProxy(Asset? asset, ProxyPreset? preset)
    {
        if (asset is null || preset is null) return false;
        if (asset.Kind != AssetKind.Video || !asset.HasVideo) return false;
        if (asset.Status != AssetStatus.Online) return false;
        var codec = (asset.VideoCodec ?? "").Trim().ToLowerInvariant();
        if (codec != "h264") return true;
        if (!IsEightBit(asset.VideoPixFmt)) return true;
        var fps = asset.FpsDen is > 0 && asset.FpsNum is > 0
            ? asset.FpsNum.Value / (double)asset.FpsDen.Value
            : 0;
        if (fps > preset.Fps + 0.01) return true;
        var w = asset.Width ?? 0;
        var h = asset.Height ?? 0;
        if (w <= 0 || h <= 0) return true;
        // 等比缩到预设框内：源本来就装得进框（不会被放大）→ 无需代理。
        return w > preset.Width || h > preset.Height;
    }
}

/// <summary>
/// 预览来源解析：Preferences.PreviewSource（原画 / 预设 Id）+ Asset.Proxies（预设 Id → 代理文件）
/// → 实际解码路径与是否需要后台生成。预览取帧、帧泵、设置状态都读同一个结果。
/// </summary>
public static class PreviewSourceResolver
{
    public static PreviewResolution Resolve(Asset asset, Preferences prefs, string proxiesDir)
    {
        var preset = prefs.ActivePreset;
        if (preset is null) return Original(asset, null, direct: false);

        var expected = Path.Combine(proxiesDir, ProxyService.ProxyFileName(asset.Id, preset));
        var stored = asset.Proxies is not null && asset.Proxies.TryGetValue(preset.Id, out var p) ? p : null;
        var ready = !string.IsNullOrEmpty(stored) && File.Exists(stored) &&
                    SamePath(stored, expected) && File.Exists(expected);
        if (ready)
        {
            var (cw, ch) = PresetCanvas(asset, preset);
            return new PreviewResolution
            {
                Path = expected,
                IsProxy = true,
                CanvasWidth = cw,
                CanvasHeight = ch,
                NeedsBuild = false,
                PresetId = preset.Id
            };
        }

        if (!ProxyPolicy.NeedsProxy(asset, preset))
            return Original(asset, preset.Id, direct: true);

        return new PreviewResolution
        {
            Path = asset.Path,
            IsProxy = false,
            CanvasWidth = Math.Max(0, asset.Width ?? 0),
            CanvasHeight = Math.Max(0, asset.Height ?? 0),
            NeedsBuild = true,
            PresetId = preset.Id
        };
    }

    private static PreviewResolution Original(Asset asset, string? presetId, bool direct) => new()
    {
        Path = asset.Path,
        IsProxy = false,
        CanvasWidth = Math.Max(0, asset.Width ?? 0),
        CanvasHeight = Math.Max(0, asset.Height ?? 0),
        NeedsBuild = false,
        PresetId = presetId,
        DirectOriginal = direct
    };

    private static (int Width, int Height) PresetCanvas(Asset asset, ProxyPreset preset)
    {
        var w = asset.Width ?? 0;
        var h = asset.Height ?? 0;
        if (w <= 0 || h <= 0) return (preset.Width, preset.Height);
        return VideoPumpPolicy.FitFrameSize(preset.Width, preset.Height, w, h);
    }

    private static bool SamePath(string a, string b)
    {
        try { return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase); }
        catch { return false; }
    }
}
