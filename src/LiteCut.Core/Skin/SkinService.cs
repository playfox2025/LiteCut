using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LiteCut.Core.Skin;

public enum SkinDensity { Compact, Normal }

public sealed class SkinTokens
{
    public string WindowBg { get; set; } = "#1e1e1e";
    public string PanelBg { get; set; } = "#252526";
    public string PanelBorder { get; set; } = "#3c3c3c";
    public string TextPrimary { get; set; } = "#e6e6e6";
    public string TextSecondary { get; set; } = "#a0a0a0";
    public string TextDisabled { get; set; } = "#6b6b6b";
    public string Accent { get; set; } = "#2d8cf0";
    public string AccentText { get; set; } = "#ffffff";
    public string HoverBg { get; set; } = "#2f2f30";
    public string SelectionBg { get; set; } = "#094771";
    public string FocusRing { get; set; } = "#2d8cf0";
    public string RulerBg { get; set; } = "#1b1b1b";
    public string TrackBg { get; set; } = "#232323";
    public string TrackHeaderBg { get; set; } = "#2a2a2a";
    public string ClipVideo { get; set; } = "#3a5f7d";
    public string ClipAudio { get; set; } = "#3f6b4a";
    public string ClipImage { get; set; } = "#6a5a2f";
    public string ClipSelected { get; set; } = "#e0a030";
    public string ClipOffline { get; set; } = "#7a3a3a";
    public string GapBg { get; set; } = "#000000";
    public string Playhead { get; set; } = "#ff4b4b";
    public string Waveform { get; set; } = "#8fd6a5";
    public string InOutMarker { get; set; } = "#c0c0c0";
    public string FontFamily { get; set; } = "Microsoft YaHei UI";
    public double FontSizeBase { get; set; } = 12;
    public SkinDensity Density { get; set; } = SkinDensity.Normal;
    public int CornerRadius { get; set; } = 3;

    public SkinTokens Clone() => (SkinTokens)MemberwiseClone();

    public double RowHeight => Density == SkinDensity.Compact ? 22 : 26;
    public double Pad => Density == SkinDensity.Compact ? 4 : 6;
}

public sealed class SkinDefinition
{
    public required string Id { get; init; }
    public required string NativeName { get; init; }
    /// <summary>英文界面下的显示名（I-103）；外部包用 nameEn / nativeNameEn 提供，缺省回退到 NativeName。</summary>
    public string? NativeNameEn { get; init; }
    public bool BuiltIn { get; init; }
    public string? SourcePath { get; init; }
    public string? Author { get; init; }
    public string? Description { get; init; }
    public required SkinTokens Tokens { get; init; }
    public List<string> Warnings { get; init; } = new();

    public string DisplayName(string? locale) =>
        locale is not null && locale.StartsWith("en", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(NativeNameEn)
            ? NativeNameEn!
            : NativeName;

    public override string ToString() => $"{NativeName} ({Id})";
}

public sealed class SkinIssue
{
    public required string File { get; init; }
    public required string Reason { get; init; }
}

/// <summary>
/// 皮肤服务：内置 dark-pro / light + 6 套参考配色 + skins 目录外部包；令牌合并、越界夹取、
/// WCAG 对比度警告；切换只换令牌（SPEC §1.6 / 附录 E）。
/// </summary>
public sealed class SkinService
{
    private static readonly Regex SkinIdRegex = new("^[a-z][a-z0-9-]*$", RegexOptions.Compiled);
    private static readonly Regex HexRegex = new("^#[0-9a-fA-F]{6}$", RegexOptions.Compiled);
    private readonly List<SkinDefinition> _builtins = new();
    private readonly List<string> _dirs = new();

    public List<SkinDefinition> Packs { get; private set; } = new();
    public List<SkinIssue> Issues { get; private set; } = new();
    public SkinDefinition Current { get; private set; } = null!;
    public event EventHandler? Changed;

    public SkinService(IEnumerable<string>? skinDirs = null)
    {
        BuildBuiltins();
        if (skinDirs is not null)
            foreach (var d in skinDirs)
                if (!string.IsNullOrWhiteSpace(d)) _dirs.Add(d);
        Packs = new List<SkinDefinition>(_builtins);
        Current = Packs.First(p => p.Id == "dark-pro");
        if (_dirs.Count > 0) Refresh();
    }

    public static SkinTokens DarkPro() => new();

    // 浅色：按用户 2026-12-19 反馈整体压暗一档（原来的纯白面板太亮），保持文字对比 ≥ 5.9:1。
    public static SkinTokens Light() => new()
    {
        WindowBg = "#e9eaec", PanelBg = "#f2f3f5", PanelBorder = "#c9cbd1",
        TextPrimary = "#1b1b1f", TextSecondary = "#55585f", TextDisabled = "#9599a1",
        Accent = "#0a66c2", AccentText = "#ffffff", HoverBg = "#e1e3e7", SelectionBg = "#c6dbf5",
        FocusRing = "#0a66c2", RulerBg = "#dfe1e5", TrackBg = "#edeef0", TrackHeaderBg = "#e3e5e9",
        ClipVideo = "#92b8d8", ClipAudio = "#9cc9a8", ClipImage = "#d8c78e", ClipSelected = "#c06500",
        ClipOffline = "#d9a0a0", GapBg = "#202020", Playhead = "#c62828", Waveform = "#2e7d32",
        InOutMarker = "#3f434a"
    };

    // ---------- 2026-12-19 参考素材\配色参考 六套（每套为「底色 + 强调色」） ----------

    /// <summary>STEEL SHADOW 机架灰 #2C2C34 + NEON CYAN 电光蓝 #00D4FF</summary>
    public static SkinTokens SteelShadow() => new()
    {
        WindowBg = "#2c2c34", PanelBg = "#33333d", PanelBorder = "#454552",
        TextPrimary = "#edf1f7", TextSecondary = "#a8b1be", TextDisabled = "#6c7480",
        Accent = "#00d4ff", AccentText = "#04222c", HoverBg = "#3d3e4a", SelectionBg = "#1e4f66",
        FocusRing = "#00d4ff", RulerBg = "#27272f", TrackBg = "#30303a", TrackHeaderBg = "#383844",
        ClipVideo = "#2d5e7c", ClipAudio = "#2e6a58", ClipImage = "#6d5b2f", ClipSelected = "#1f7f99",
        ClipOffline = "#7a3c48", GapBg = "#15151a", Playhead = "#ff5b5b", Waveform = "#7fe4f2",
        InOutMarker = "#c8d3e0"
    };

    /// <summary>LIME FLASH 青柠绿 #BFFF00 + CARBON BLACK 炭黑灰 #222222</summary>
    public static SkinTokens LimeFlash() => new()
    {
        WindowBg = "#222222", PanelBg = "#2a2a2a", PanelBorder = "#3b3b3b",
        TextPrimary = "#f0f4e6", TextSecondary = "#aeb6a0", TextDisabled = "#6e7566",
        Accent = "#bfff00", AccentText = "#1a2400", HoverBg = "#32352a", SelectionBg = "#35410f",
        FocusRing = "#bfff00", RulerBg = "#1c1c1c", TrackBg = "#262626", TrackHeaderBg = "#2e2e2e",
        ClipVideo = "#3e5a2f", ClipAudio = "#365b43", ClipImage = "#645a28", ClipSelected = "#5f7a1a",
        ClipOffline = "#7a3a3a", GapBg = "#101010", Playhead = "#ff5b5b", Waveform = "#d7f26a",
        InOutMarker = "#ccd6be"
    };

    /// <summary>LAVA ORANGE 烈焰橙 #FF4500 + MIDNIGHT BLACK 深夜黑 #121212</summary>
    public static SkinTokens LavaOrange() => new()
    {
        WindowBg = "#121212", PanelBg = "#1a1a1a", PanelBorder = "#2e2a28",
        TextPrimary = "#f3edea", TextSecondary = "#b0a49e", TextDisabled = "#6e635e",
        Accent = "#ff4500", AccentText = "#1b0b05", HoverBg = "#2a211d", SelectionBg = "#4a2414",
        FocusRing = "#ff4500", RulerBg = "#0d0d0d", TrackBg = "#181615", TrackHeaderBg = "#201c1a",
        ClipVideo = "#5a3a2e", ClipAudio = "#4c4030", ClipImage = "#5c4a26", ClipSelected = "#b8431c",
        ClipOffline = "#6e2f2f", GapBg = "#000000", Playhead = "#ff5b5b", Waveform = "#ffb07a",
        InOutMarker = "#d8c9c2"
    };

    /// <summary>SKY BREEZE 晴空蓝 #89C2FF + SNOW MIST 雪雾白 #E6F7FF</summary>
    public static SkinTokens SkyBreeze() => new()
    {
        WindowBg = "#e6f7ff", PanelBg = "#f4fbff", PanelBorder = "#bfddf0",
        TextPrimary = "#102430", TextSecondary = "#38566a", TextDisabled = "#8da6b4",
        Accent = "#89c2ff", AccentText = "#0a2338", HoverBg = "#d6edfb", SelectionBg = "#b8dcff",
        FocusRing = "#2c7bc0", RulerBg = "#d5ebf8", TrackBg = "#eaf6fd", TrackHeaderBg = "#ddeef9",
        ClipVideo = "#8fb8db", ClipAudio = "#98cdb4", ClipImage = "#d9c68c", ClipSelected = "#3a77b5",
        ClipOffline = "#d6a0a8", GapBg = "#1a2a33", Playhead = "#d32f2f", Waveform = "#1e7a55",
        InOutMarker = "#3a4e5c"
    };

    /// <summary>LILAC DREAM 丁香紫 #B19CD9 + MIST GRAY 晨雾灰 #D3D3D3</summary>
    public static SkinTokens LilacDream() => new()
    {
        WindowBg = "#d3d3d3", PanelBg = "#e2e0e4", PanelBorder = "#bdb7c6",
        TextPrimary = "#231e2a", TextSecondary = "#4d4658", TextDisabled = "#8a8394",
        Accent = "#b19cd9", AccentText = "#1d1428", HoverBg = "#cfc8dc", SelectionBg = "#c3b2e2",
        FocusRing = "#7a5fb0", RulerBg = "#ccc9d1", TrackBg = "#dcd9e0", TrackHeaderBg = "#d5d0dc",
        ClipVideo = "#8e93c4", ClipAudio = "#8fb6a4", ClipImage = "#cdbb8a", ClipSelected = "#6e5a9a",
        ClipOffline = "#c69098", GapBg = "#2a2630", Playhead = "#c62828", Waveform = "#3c6a4c",
        InOutMarker = "#2e2836"
    };

    /// <summary>OBSIDIAN BLACK 曜石黑 #000000 + PRESTIGE GOLD 荣耀金 #FFD700</summary>
    public static SkinTokens ObsidianGold() => new()
    {
        WindowBg = "#000000", PanelBg = "#0e0d0a", PanelBorder = "#2e2a18",
        TextPrimary = "#f5f1e4", TextSecondary = "#b8ae93", TextDisabled = "#6e6754",
        Accent = "#ffd700", AccentText = "#1c1600", HoverBg = "#1f1b10", SelectionBg = "#3d3410",
        FocusRing = "#ffd700", RulerBg = "#090909", TrackBg = "#0b0b0a", TrackHeaderBg = "#12110d",
        ClipVideo = "#3d3520", ClipAudio = "#333a20", ClipImage = "#5a4a1c", ClipSelected = "#8a6e00",
        ClipOffline = "#5e2a2a", GapBg = "#000000", Playhead = "#ff5b5b", Waveform = "#f2e08a",
        InOutMarker = "#cfc6ae"
    };

    public static SkinTokens Midnight() => new()
    {
        WindowBg = "#141b2d", PanelBg = "#1b2438", PanelBorder = "#2a3550",
        TextPrimary = "#e2e8f5", TextSecondary = "#9aa8c0", TextDisabled = "#5c6a85",
        Accent = "#7c6cf6", AccentText = "#ffffff", HoverBg = "#22304a", SelectionBg = "#2f2a6b",
        FocusRing = "#7c6cf6", RulerBg = "#101725", TrackBg = "#1a2233", TrackHeaderBg = "#212b40",
        ClipVideo = "#3b4f8a", ClipAudio = "#34624e", ClipImage = "#6b5a35", ClipSelected = "#f0b429",
        ClipOffline = "#7a3a4a", GapBg = "#000000", Playhead = "#ff5c7a", Waveform = "#9be3b4",
        InOutMarker = "#b9c4d8"
    };

    private void BuildBuiltins()
    {
        _builtins.Add(new SkinDefinition
        {
            Id = "dark-pro", NativeName = "深色", NativeNameEn = "Dark", BuiltIn = true,
            Description = "默认深灰，接近 Premiere 的暗色界面", Tokens = DarkPro()
        });
        _builtins.Add(new SkinDefinition
        {
            Id = "light", NativeName = "浅色", NativeNameEn = "Light", BuiltIn = true,
            Description = "白天/投屏更清晰", Tokens = Light()
        });
        _builtins.Add(new SkinDefinition
        {
            Id = "steel-shadow", NativeName = "机架灰 · 电光蓝", NativeNameEn = "Steel Shadow · Neon Cyan", BuiltIn = true,
            Description = "STEEL SHADOW 机架灰 #2C2C34 + NEON CYAN 电光蓝 #00D4FF", Tokens = SteelShadow()
        });
        _builtins.Add(new SkinDefinition
        {
            Id = "lime-flash", NativeName = "青柠绿 · 炭黑灰", NativeNameEn = "Lime Flash · Carbon Black", BuiltIn = true,
            Description = "LIME FLASH 青柠绿 #BFFF00 + CARBON BLACK 炭黑灰 #222222", Tokens = LimeFlash()
        });
        _builtins.Add(new SkinDefinition
        {
            Id = "lava-orange", NativeName = "烈焰橙 · 深夜黑", NativeNameEn = "Lava Orange · Midnight Black", BuiltIn = true,
            Description = "LAVA ORANGE 烈焰橙 #FF4500 + MIDNIGHT BLACK 深夜黑 #121212", Tokens = LavaOrange()
        });
        _builtins.Add(new SkinDefinition
        {
            Id = "sky-breeze", NativeName = "晴空蓝 · 雪雾白", NativeNameEn = "Sky Breeze · Snow Mist", BuiltIn = true,
            Description = "SKY BREEZE 晴空蓝 #89C2FF + SNOW MIST 雪雾白 #E6F7FF", Tokens = SkyBreeze()
        });
        _builtins.Add(new SkinDefinition
        {
            Id = "lilac-dream", NativeName = "丁香紫 · 晨雾灰", NativeNameEn = "Lilac Dream · Mist Gray", BuiltIn = true,
            Description = "LILAC DREAM 丁香紫 #B19CD9 + MIST GRAY 晨雾灰 #D3D3D3", Tokens = LilacDream()
        });
        _builtins.Add(new SkinDefinition
        {
            Id = "obsidian-gold", NativeName = "曜石黑 · 荣耀金", NativeNameEn = "Obsidian Black · Prestige Gold", BuiltIn = true,
            Description = "OBSIDIAN BLACK 曜石黑 #000000 + PRESTIGE GOLD 荣耀金 #FFD700", Tokens = ObsidianGold()
        });
    }

    public List<SkinIssue> Refresh()
    {
        var issues = new List<SkinIssue>();
        var external = new List<SkinDefinition>();
        var overrides = new Dictionary<string, SkinDefinition>(StringComparer.Ordinal);
        var seenFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var dir in _dirs)
        {
            if (!Directory.Exists(dir)) continue;
            foreach (var file in Directory.EnumerateFiles(dir, "*.json").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                if (!seenFiles.Add(Path.GetFullPath(file))) continue;
                try
                {
                    var pack = LoadExternal(file);
                    if (_builtins.Any(b => b.Id == pack.Id))
                    {
                        // 安装目录 skins\<id>.json 中的内置皮肤文件：覆盖同 id 内置项，但仍是内置（不加 *，保持列表顺序）。
                        var builtin = _builtins.First(b => b.Id == pack.Id);
                        overrides[pack.Id] = new SkinDefinition
                        {
                            Id = builtin.Id, NativeName = pack.NativeName, BuiltIn = true,
                            NativeNameEn = pack.NativeNameEn ?? builtin.NativeNameEn,
                            SourcePath = pack.SourcePath, Author = pack.Author, Description = pack.Description,
                            Tokens = pack.Tokens, Warnings = pack.Warnings
                        };
                        continue;
                    }
                    if (external.Any(e => e.Id == pack.Id))
                        throw new FormatException($"id {pack.Id} 与已有皮肤同名，已跳过");
                    external.Add(pack);
                }
                catch (Exception ex)
                {
                    issues.Add(new SkinIssue { File = file, Reason = ex.Message });
                }
            }
        }

        Packs = _builtins
            .Select(b => overrides.TryGetValue(b.Id, out var o) ? o : b)
            .ToList();
        Packs.AddRange(external.OrderBy(e => e.Id, StringComparer.Ordinal));
        Issues = issues;
        var current = Packs.FirstOrDefault(p => p.Id == Current?.Id) ?? Packs.First(p => p.Id == "dark-pro");
        SetCurrentCore(current, raise: true);
        return issues;
    }

    public bool Set(string? id)
    {
        var pack = Packs.FirstOrDefault(p => p.Id == id);
        if (pack is null) return false;
        if (ReferenceEquals(pack, Current)) return true;
        SetCurrentCore(pack, raise: true);
        return true;
    }

    private void SetCurrentCore(SkinDefinition pack, bool raise)
    {
        Current = pack;
        if (raise) Changed?.Invoke(this, EventArgs.Empty);
    }

    private SkinDefinition LoadExternal(string file)
    {
        var bytes = File.ReadAllBytes(file);
        if (bytes.Length > 256 * 1024) throw new FormatException("文件超过 256 KB");
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            throw new FormatException("含 UTF-8 BOM");
        using var doc = JsonDocument.Parse(Encoding.UTF8.GetString(bytes),
            new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new FormatException("根节点必须是对象");

        var schema = GetString(root, "schema");
        if (!string.IsNullOrEmpty(schema) && schema != AppInfo.SkinSchema)
            throw new FormatException($"schema 不是 {AppInfo.SkinSchema}");
        var id = GetString(root, "id");
        if (string.IsNullOrWhiteSpace(id) || !SkinIdRegex.IsMatch(id))
            throw new FormatException("id 缺失或格式不对");
        var fileName = Path.GetFileNameWithoutExtension(file);
        if (!string.Equals(fileName, id, StringComparison.Ordinal))
            throw new FormatException($"id {id} 与文件名 {fileName} 不一致");
        var nativeName = GetString(root, "nativeName");
        if (string.IsNullOrWhiteSpace(nativeName)) throw new FormatException("nativeName 缺失");

        var baseName = GetString(root, "base") ?? "dark";
        var warnings = new List<string>();
        var tokens = baseName switch
        {
            "light" => Light(),
            "dark" => DarkPro(),
            _ => DarkPro()
        };
        if (baseName is not ("light" or "dark"))
            warnings.Add($"base={baseName} 未知，按 dark 处理");

        if (root.TryGetProperty("tokens", out var t))
        {
            if (t.ValueKind != JsonValueKind.Object) throw new FormatException("tokens 必须是对象");
            ApplyOverrides(tokens, t, warnings);
        }

        var contrast = ColorUtil.ContrastRatio(tokens.TextPrimary, tokens.WindowBg);
        if (contrast < 4.5) warnings.Add($"正文对比度偏低：{contrast:0.0}:1（建议 ≥ 4.5:1）");
        var contrast2 = ColorUtil.ContrastRatio(tokens.TextSecondary, tokens.WindowBg);
        if (contrast2 < 3.0) warnings.Add($"次要文字对比度偏低：{contrast2:0.0}:1（建议 ≥ 3:1）");

        return new SkinDefinition
        {
            Id = id,
            NativeName = nativeName.Trim(),
            NativeNameEn = (GetString(root, "nameEn") ?? GetString(root, "nativeNameEn"))?.Trim(),
            BuiltIn = false,
            SourcePath = file,
            Author = GetString(root, "author"),
            Description = GetString(root, "description"),
            Tokens = tokens,
            Warnings = warnings
        };
    }

    private static string? GetString(JsonElement root, string name) =>
        root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static void ApplyOverrides(SkinTokens tokens, JsonElement obj, List<string> warnings)
    {
        foreach (var prop in obj.EnumerateObject())
        {
            var name = prop.Name;
            if (name is "fontFamily")
            {
                if (prop.Value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(prop.Value.GetString()))
                    tokens.FontFamily = prop.Value.GetString()!;
                continue;
            }

            if (name is "fontSizeBase")
            {
                if (prop.Value.ValueKind == JsonValueKind.Number && prop.Value.TryGetDouble(out var size))
                {
                    var clamped = Math.Clamp(size, 11, 16);
                    if (Math.Abs(clamped - size) > 0.001) warnings.Add($"fontSizeBase {size} 越界，夹取为 {clamped}");
                    tokens.FontSizeBase = clamped;
                }
                else warnings.Add("fontSizeBase 不是数字，已忽略");
                continue;
            }

            if (name is "density")
            {
                var text = prop.Value.ValueKind == JsonValueKind.String ? prop.Value.GetString() : null;
                tokens.Density = text?.ToLowerInvariant() switch
                {
                    "compact" => SkinDensity.Compact,
                    "normal" => SkinDensity.Normal,
                    _ => Warn(tokens.Density, "density")
                };
                continue;
            }

            if (name is "cornerRadius")
            {
                if (prop.Value.ValueKind == JsonValueKind.Number && prop.Value.TryGetDouble(out var r))
                {
                    var clamped = Math.Clamp((int)Math.Round(r), 0, 8);
                    if (clamped != (int)Math.Round(r)) warnings.Add($"cornerRadius {r} 越界，夹取为 {clamped}");
                    tokens.CornerRadius = clamped;
                }
                else warnings.Add("cornerRadius 不是数字，已忽略");
                continue;
            }

            var target = ColorProp(tokens, name);
            if (target is null)
            {
                warnings.Add($"未知令牌 {name}，已忽略");
                continue;
            }

            if (prop.Value.ValueKind != JsonValueKind.String)
            {
                warnings.Add($"{name} 不是字符串，已忽略");
                continue;
            }

            var value = prop.Value.GetString();
            if (value is null || !HexRegex.IsMatch(value))
            {
                warnings.Add($"{name} 不是 #RRGGBB，已忽略");
                continue;
            }

            target(value);
        }

        SkinDensity Warn(SkinDensity fallback, string name)
        {
            warnings.Add($"{name} 取值非法，已忽略");
            return fallback;
        }
    }

    private static Action<string>? ColorProp(SkinTokens t, string name) => name switch
    {
        "windowBg" => v => t.WindowBg = v,
        "panelBg" => v => t.PanelBg = v,
        "panelBorder" => v => t.PanelBorder = v,
        "textPrimary" => v => t.TextPrimary = v,
        "textSecondary" => v => t.TextSecondary = v,
        "textDisabled" => v => t.TextDisabled = v,
        "accent" => v => t.Accent = v,
        "accentText" => v => t.AccentText = v,
        "hoverBg" => v => t.HoverBg = v,
        "selectionBg" => v => t.SelectionBg = v,
        "focusRing" => v => t.FocusRing = v,
        "rulerBg" => v => t.RulerBg = v,
        "trackBg" => v => t.TrackBg = v,
        "trackHeaderBg" => v => t.TrackHeaderBg = v,
        "clipVideo" => v => t.ClipVideo = v,
        "clipAudio" => v => t.ClipAudio = v,
        "clipImage" => v => t.ClipImage = v,
        "clipSelected" => v => t.ClipSelected = v,
        "clipOffline" => v => t.ClipOffline = v,
        "gapBg" => v => t.GapBg = v,
        "playhead" => v => t.Playhead = v,
        "waveform" => v => t.Waveform = v,
        "inOutMarker" => v => t.InOutMarker = v,
        _ => null
    };
}

public static class ColorUtil
{
    public static (double R, double G, double B) Parse(string hex)
    {
        if (string.IsNullOrWhiteSpace(hex) || hex[0] != '#' || hex.Length != 7)
            throw new FormatException($"颜色格式错误：{hex}");
        var r = int.Parse(hex.AsSpan(1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) / 255.0;
        var g = int.Parse(hex.AsSpan(3, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) / 255.0;
        var b = int.Parse(hex.AsSpan(5, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) / 255.0;
        return (r, g, b);
    }

    public static double Luminance(string hex)
    {
        var (r, g, b) = Parse(hex);
        static double Lin(double c) => c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        return 0.2126 * Lin(r) + 0.7152 * Lin(g) + 0.0722 * Lin(b);
    }

    public static double ContrastRatio(string a, string b)
    {
        var la = Luminance(a);
        var lb = Luminance(b);
        var hi = Math.Max(la, lb);
        var lo = Math.Min(la, lb);
        return (hi + 0.05) / (lo + 0.05);
    }
}
