using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using LiteCut.Core.Media;
using LiteCut.Core.Util;

namespace LiteCut.Core.Config;

/// <summary>%LOCALAPPDATA%\LiteCut\preferences.json：语言、皮肤、最近工程（SPEC §5.2）。</summary>
public sealed class Preferences
{
    /// <summary>预览来源的特殊值：原画（直接解码原素材）。其余值都是某个代理预设的 Id。</summary>
    public const string SourceOriginal = "original";

    public string Schema { get; set; } = AppInfo.PreferencesSchema;
    public int Version { get; set; } = 1;
    public string Language { get; set; } = "";
    public string Skin { get; set; } = "dark-pro";
    /// <summary>
    /// 预览来源：<see cref="SourceOriginal"/>（原画）或某个代理预设的 Id。默认原画。
    /// 与 ProxyPresets 的列表顺序一起构成「设置列表 / 预览快捷选择器 / 实际取帧」的唯一事实源。
    /// </summary>
    public string PreviewSource { get; set; } = "";
    /// <summary>旧版预览抽帧档位：auto / high / medium / low。只读迁移，不再写回。</summary>
    public string? PreviewQuality { get; set; }
    /// <summary>兼容旧文件的派生字段：当前选中预设的宽/高/帧率（选中原画时为首个预设的值）。</summary>
    public int ProxyWidth { get; set; } = 1920;
    public int ProxyHeight { get; set; } = 1080;
    public int ProxyFps { get; set; } = 30;
    /// <summary>预览代理预设列表；列表顺序即显示顺序（设置列表与快捷选择器一致）。</summary>
    public List<ProxyPreset> ProxyPresets { get; set; } = new();
    /// <summary>兼容旧文件：由 PreviewSource 派生（选中预设时为该 Id，原画时为空）。</summary>
    public string ProxyPresetId { get; set; } = "";
    /// <summary>日志目录覆盖；空 = 程序目录\logs。</summary>
    public string LogDirectory { get; set; } = "";
    public List<string> RecentProjects { get; set; } = new();
    public string? LastProjectPath { get; set; }
    /// <summary>导出默认视频编码器：auto / h264_nvenc / hevc_nvenc / h264_qsv / hevc_qsv / h264_amf / hevc_amf / libx264 / libx265。</summary>
    public string ExportEncoder { get; set; } = "auto";
    /// <summary>导出时优先硬件解码（ffmpeg -hwaccel auto）。</summary>
    public bool ExportHardwareDecode { get; set; } = true;
    [JsonExtensionData] public Dictionary<string, JsonElement>? Extensions { get; set; }

    /// <summary>当前选中的代理预设；预览来源为原画（或 Id 失效）时为 null。</summary>
    [JsonIgnore]
    public ProxyPreset? ActivePreset =>
        string.Equals(PreviewSource, SourceOriginal, StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(PreviewSource)
            ? null
            : ProxyPresets.FirstOrDefault(p => string.Equals(p.Id, PreviewSource, StringComparison.OrdinalIgnoreCase));

    [JsonIgnore] public bool IsOriginalSource => ActivePreset is null;

    /// <summary>把预设列表中的一个预设移动到新的最终下标；越界夹取，原位/无效返回 false。</summary>
    public static bool MovePreset(List<ProxyPreset> list, int from, int to)
    {
        if (list is null || from < 0 || from >= list.Count) return false;
        to = Math.Clamp(to, 0, list.Count - 1);
        if (from == to) return false;
        var item = list[from];
        list.RemoveAt(from);
        list.Insert(to, item);
        return true;
    }

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip
    };

    public static string DefaultLanguage()
    {
        var ui = CultureInfo.CurrentUICulture.Name;
        if (ui.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
            return ui.Contains("TW", StringComparison.OrdinalIgnoreCase) || ui.Contains("Hant", StringComparison.OrdinalIgnoreCase)
                ? "zh-TC"
                : "zh-CN";
        return "en-US";
    }

    public static Preferences Load(string path, out bool recovered, out string? error)
    {
        recovered = false;
        error = null;
        var defaults = new Preferences { Language = DefaultLanguage() };
        try
        {
            if (!File.Exists(path)) return defaults;
            var json = File.ReadAllText(path);
            var prefs = JsonSerializer.Deserialize<Preferences>(json, Options);
            if (prefs is null) throw new JsonException("内容为空");
            if (!string.Equals(prefs.Schema, AppInfo.PreferencesSchema, StringComparison.Ordinal))
                throw new JsonException($"schema 不是 {AppInfo.PreferencesSchema}");
            // v1 曾把旧「预览画质」自动迁成 720p/1080p 代理档位，用户没选过也会悄悄起 CPU 代理。
            // 升级到 v2 时一次性退回原画；此后用户亲手选的来源（Version=2）不再被重置。
            if (prefs.Version < 2) prefs.PreviewSource = SourceOriginal;
            prefs.Normalize();
            return prefs;
        }
        catch (Exception ex)
        {
            recovered = true;
            error = ex.Message;
            try
            {
                if (File.Exists(path))
                    File.Copy(path, path + ".bad", overwrite: true);
            }
            catch { /* 备份失败不阻塞 */ }
            return defaults;
        }
    }

    public void Normalize()
    {
        Schema = AppInfo.PreferencesSchema;
        if (Version <= 0) Version = 1;
        if (Version < 2) Version = 2;
        Language = string.IsNullOrWhiteSpace(Language) ? DefaultLanguage() : Language.Trim();
        // 繁体 locale 统一为 zh-TC（旧版偏好里存过 zh-TW 的自动迁移）。
        if (string.Equals(Language, "zh-TW", StringComparison.OrdinalIgnoreCase)) Language = "zh-TC";
        Skin = string.IsNullOrWhiteSpace(Skin) ? "dark-pro" : Skin.Trim();
        var legacyQuality = (PreviewQuality ?? "").Trim().ToLowerInvariant();
        var legacySource = (PreviewSource ?? "").Trim();
        var legacyPresetId = (ProxyPresetId ?? "").Trim();
        var legacyW = ProxyService.NormalizeDimension(ProxyWidth, ProxyService.DefaultWidth, ProxyService.MinWidth, ProxyService.MaxWidth);
        var legacyH = ProxyService.NormalizeDimension(ProxyHeight, ProxyService.DefaultHeight, ProxyService.MinHeight, ProxyService.MaxHeight);
        var legacyFps = ProxyService.NormalizeFps(ProxyFps);
        var presetSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var presets = new List<ProxyPreset>();
        foreach (var p in ProxyPresets ?? new List<ProxyPreset>())
        {
            if (p is null) continue;
            var id = (p.Id ?? "").Trim();
            if (id.Length == 0) id = "proxy-" + (presets.Count + 1);
            if (!presetSeen.Add(id)) continue;
            var w = ProxyService.NormalizeDimension(p.Width, ProxyService.DefaultWidth, ProxyService.MinWidth, ProxyService.MaxWidth);
            var h = ProxyService.NormalizeDimension(p.Height, ProxyService.DefaultHeight, ProxyService.MinHeight, ProxyService.MaxHeight);
            var f = ProxyService.NormalizeFps(p.Fps);
            var name = string.IsNullOrWhiteSpace(p.Name) ? $"{h}p" : p.Name.Trim();
            presets.Add(new ProxyPreset { Id = id, Name = name, Width = w, Height = h, Fps = f });
            if (presets.Count >= 12) break;
        }
        if (presets.Count == 0)
        {
            // 首次升级：内置三档，并把旧版 preferences 里手填的数值保留为“自定义”预设。
            presets.Add(new ProxyPreset { Id = "1080p", Name = "1080p", Width = 1920, Height = 1080, Fps = 30 });
            presets.Add(new ProxyPreset { Id = "720p", Name = "720p", Width = 1280, Height = 720, Fps = 30 });
            presets.Add(new ProxyPreset { Id = "540p", Name = "540p", Width = 854, Height = 480, Fps = 30 });
            if (!presets.Any(p => p.Width == legacyW && p.Height == legacyH && p.Fps == legacyFps))
                presets.Add(new ProxyPreset { Id = "custom", Name = "自定义", Width = legacyW, Height = legacyH, Fps = legacyFps });
        }
        ProxyPresets = presets;

        // PreviewSource 是唯一事实源；旧文件（没有该字段）按旧预览画质 / 旧预设 Id 迁移一次。
        string source;
        if (legacySource.Length > 0)
        {
            if (string.Equals(legacySource, SourceOriginal, StringComparison.OrdinalIgnoreCase))
                source = SourceOriginal;
            else
                source = presets.FirstOrDefault(p => string.Equals(p.Id, legacySource, StringComparison.OrdinalIgnoreCase))?.Id ?? SourceOriginal;
        }
        else if (legacyQuality is "high" or "medium" or "low")
        {
            // 旧 PreviewQuality 是预览抽帧画质（高/中/低），不是代理档位；它会让 4K 原片被降采样、
            // 被误配成 720p libx264 代理。一律迁回原画，需要的用户可再手动选代理预设。
            source = SourceOriginal;
        }
        else if (PreviewQuality is null && legacyPresetId.Length > 0)
        {
            // 更早的旧文件只有 ProxyPresetId、没有 PreviewQuality：认它选中的预设。
            source = presets.FirstOrDefault(p => string.Equals(p.Id, legacyPresetId, StringComparison.OrdinalIgnoreCase))?.Id ?? SourceOriginal;
        }
        else
        {
            // auto / 空 / 未知 → 原画（不再有「自动」档位）。
            source = SourceOriginal;
        }
        PreviewSource = source;
        var active = presets.FirstOrDefault(p => string.Equals(p.Id, source, StringComparison.OrdinalIgnoreCase));
        ProxyPresetId = active?.Id ?? "";
        var derived = active ?? presets[0];
        ProxyWidth = derived.Width;
        ProxyHeight = derived.Height;
        ProxyFps = derived.Fps;
        PreviewQuality = null;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<string>();
        foreach (var p in RecentProjects ?? new List<string>())
        {
            if (string.IsNullOrWhiteSpace(p)) continue;
            var full = SafeFullPath(p);
            if (full is null || !seen.Add(full)) continue;
            list.Add(full);
            if (list.Count >= 10) break;
        }

        RecentProjects = list;
        if (!string.IsNullOrWhiteSpace(LastProjectPath))
            LastProjectPath = SafeFullPath(LastProjectPath) ?? LastProjectPath;
        ExportEncoder = (ExportEncoder ?? "").Trim();
        if (ExportEncoder is not ("auto" or "h264_nvenc" or "hevc_nvenc" or "h264_qsv" or "hevc_qsv" or "h264_amf" or "hevc_amf" or "libx264" or "libx265"))
            ExportEncoder = "auto";
    }

    private static string? SafeFullPath(string path)
    {
        try { return Path.GetFullPath(path); }
        catch { return null; }
    }

    public void AddRecent(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        var full = SafeFullPath(path);
        if (full is null) return;
        RecentProjects.RemoveAll(p => string.Equals(p, full, StringComparison.OrdinalIgnoreCase));
        RecentProjects.Insert(0, full);
        if (RecentProjects.Count > 10) RecentProjects.RemoveRange(10, RecentProjects.Count - 10);
        LastProjectPath = full;
    }

    public void Save(string path)
    {
        Normalize();
        AtomicFile.WriteAtomic(path, JsonSerializer.Serialize(this, Options));
    }
}

/// <summary>一条预览代理预设（设置里可直接选择、修改属性或新增）。</summary>
public sealed class ProxyPreset
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public int Width { get; set; } = 1920;
    public int Height { get; set; } = 1080;
    public int Fps { get; set; } = 30;

    public ProxyPreset Clone() => new() { Id = Id, Name = Name, Width = Width, Height = Height, Fps = Fps };
}
