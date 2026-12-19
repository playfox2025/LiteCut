using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using LiteCut.Core.Media;
using LiteCut.Core.Util;

namespace LiteCut.Core.Config;

/// <summary>%LOCALAPPDATA%\LiteCut\preferences.json：语言、皮肤、最近工程（SPEC §5.2）。</summary>
public sealed class Preferences
{
    public string Schema { get; set; } = AppInfo.PreferencesSchema;
    public int Version { get; set; } = 1;
    public string Language { get; set; } = "";
    public string Skin { get; set; } = "dark-pro";
    /// <summary>预览抽帧档位：auto / high / medium / low。</summary>
    public string PreviewQuality { get; set; } = "auto";
    /// <summary>预览代理生成参数：默认 1920×1080 @ 30 fps（用户 2026-12-15 需求）。</summary>
    public int ProxyWidth { get; set; } = 1920;
    public int ProxyHeight { get; set; } = 1080;
    public int ProxyFps { get; set; } = 30;
    /// <summary>预览代理预设列表（参考语言列表的“选择 + 可直接添加/修改”方式；用户 2026-12-19 需求）。</summary>
    public List<ProxyPreset> ProxyPresets { get; set; } = new();
    /// <summary>当前生效的代理预设 Id；导入媒体时按 ProxyWidth/Height/Fps（已同步为预设值）生成代理。</summary>
    public string ProxyPresetId { get; set; } = "";
    /// <summary>日志目录覆盖；空 = 程序目录\logs。</summary>
    public string LogDirectory { get; set; } = "";
    public List<string> RecentProjects { get; set; } = new();
    public string? LastProjectPath { get; set; }
    [JsonExtensionData] public Dictionary<string, JsonElement>? Extensions { get; set; }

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
        Language = string.IsNullOrWhiteSpace(Language) ? DefaultLanguage() : Language.Trim();
        // 繁体 locale 统一为 zh-TC（旧版偏好里存过 zh-TW 的自动迁移）。
        if (string.Equals(Language, "zh-TW", StringComparison.OrdinalIgnoreCase)) Language = "zh-TC";
        Skin = string.IsNullOrWhiteSpace(Skin) ? "dark-pro" : Skin.Trim();
        PreviewQuality = PreviewQuality is "high" or "medium" or "low" ? PreviewQuality : "auto";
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
        var active = presets.FirstOrDefault(p => string.Equals(p.Id, ProxyPresetId, StringComparison.OrdinalIgnoreCase));
        if (active is null)
        {
            active = presets.FirstOrDefault(p => p.Width == legacyW && p.Height == legacyH && p.Fps == legacyFps) ?? presets[0];
            ProxyPresetId = active.Id;
        }
        ProxyWidth = active.Width;
        ProxyHeight = active.Height;
        ProxyFps = active.Fps;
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
