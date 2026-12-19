using System.ComponentModel;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LiteCut.Core.I18n;

public sealed class LangIssue
{
    public required string File { get; init; }
    public required string Reason { get; init; }
}

public sealed class LanguagePack
{
    public required string Locale { get; init; }
    public required string NativeName { get; init; }
    public string Fallback { get; init; } = "en-US";
    public bool BuiltIn { get; init; }
    public string? SourcePath { get; init; }
    public Dictionary<string, string> Strings { get; init; } = new(StringComparer.Ordinal);

    public string DisplayName => BuiltIn ? NativeName : $"{NativeName} *";

    public override string ToString() => $"{NativeName} ({Locale})";
}

/// <summary>
/// 语言包服务：内置 zh-CN / en-US + lang 目录外部包；刷新即可增删；
/// 缺键回退 fallback（默认 en-US）并记录（SPEC 附录 D）。
/// </summary>
public sealed class LanguageService : INotifyPropertyChanged
{
    private static readonly Regex LocaleRegex = new("^[a-z]{2,3}(-[A-Z]{2})?$", RegexOptions.Compiled);
    private readonly List<LanguagePack> _builtins = new();
    private readonly List<string> _dirs = new();
    private readonly HashSet<string> _missingKeys = new(StringComparer.Ordinal);
    private readonly Dictionary<string, LanguagePack> _byLocale = new(StringComparer.Ordinal);

    public List<LanguagePack> Packs { get; private set; } = new();
    public List<LangIssue> Issues { get; private set; } = new();
    public LanguagePack Current { get; private set; } = null!;
    public IReadOnlyCollection<string> KnownKeys => _byLocale.TryGetValue("en-US", out var en)
        ? en.Strings.Keys
        : Array.Empty<string>();

    /// <summary>缺键首次出现时回调一次（由日志服务接管）。</summary>
    public Action<string>? MissingKeyHandler { get; set; }

    public event EventHandler? Changed;
    public event PropertyChangedEventHandler? PropertyChanged;

    public LanguageService(IEnumerable<string>? languageDirs = null)
    {
        LoadBuiltins();
        if (languageDirs is not null)
            foreach (var d in languageDirs)
                if (!string.IsNullOrWhiteSpace(d)) _dirs.Add(d);

        PackListFrom(_builtins);
        Current = Packs.First(p => p.Locale == "zh-CN");
        if (_dirs.Count > 0) Refresh();
    }

    private void LoadBuiltins()
    {
        // 简体/繁体相邻（Alpha_v0.2.1a 用户要求）；en-US 排最后。
        foreach (var locale in new[] { "zh-CN", "zh-TC", "en-US" })
        {
            var asm = typeof(LanguageService).Assembly;
            var name = asm.GetManifestResourceNames()
                           .FirstOrDefault(n => n.EndsWith($"Strings.{locale}.json", StringComparison.OrdinalIgnoreCase))
                       ?? throw new InvalidOperationException($"内置语言包未嵌入：{locale}");
            using var stream = asm.GetManifestResourceStream(name)!;
            using var reader = new StreamReader(stream, Encoding.UTF8);
            var pack = ParsePack(reader.ReadToEnd(), $"嵌入资源:{locale}", requireFileNameMatch: false, builtIn: true);
            _builtins.Add(pack);
        }
    }

    /// <summary>扫描 lang 目录并重建列表；返回问题列表，坏包不影响启动。</summary>
    public List<LangIssue> Refresh()
    {
        var issues = new List<LangIssue>();
        var external = new Dictionary<string, LanguagePack>(StringComparer.Ordinal);
        var seenFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var dir in _dirs)
        {
            if (!Directory.Exists(dir)) continue;
            foreach (var file in Directory.EnumerateFiles(dir, "*.json").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                if (!seenFiles.Add(Path.GetFullPath(file))) continue;
                try
                {
                    var bytes = File.ReadAllBytes(file);
                    if (bytes.Length > 2 * 1024 * 1024)
                        throw new FormatException("文件超过 2 MB");
                    if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
                        throw new FormatException("含 UTF-8 BOM");
                    var pack = ParsePack(Encoding.UTF8.GetString(bytes), file, requireFileNameMatch: true);
                    external[pack.Locale] = pack; // 后扫描到的外部包覆盖先前的（用户目录优先）
                }
                catch (Exception ex)
                {
                    issues.Add(new LangIssue { File = file, Reason = ex.Message });
                }
            }
        }

        // 安装目录 lang\<locale>.json 里的内置语言包与嵌入资源同名时覆盖内容，但仍算内置（不加 *、保持固定顺序）。
        var packs = _builtins
            .Select(b => external.TryGetValue(b.Locale, out var ext)
                ? new LanguagePack
                {
                    Locale = b.Locale, NativeName = ext.NativeName, Fallback = ext.Fallback,
                    BuiltIn = true, SourcePath = ext.SourcePath, Strings = ext.Strings
                }
                : b)
            .ToList();
        packs.AddRange(external.Values
            .Where(e => !_builtins.Any(b => b.Locale == e.Locale))
            .OrderBy(e => e.Locale, StringComparer.Ordinal));

        Packs = packs;
        Issues = issues;
        _byLocale.Clear();
        foreach (var p in packs) _byLocale[p.Locale] = p;
        if (!_byLocale.TryGetValue(Current.Locale, out var current))
        {
            current = _byLocale.GetValueOrDefault("zh-CN") ?? packs[0];
        }

        SetCurrentCore(current, raise: true);
        return issues;
    }

    public bool Set(string? locale)
    {
        if (string.IsNullOrWhiteSpace(locale)) return false;
        if (!_byLocale.TryGetValue(locale, out var pack)) return false;
        if (ReferenceEquals(pack, Current)) return true;
        SetCurrentCore(pack, raise: true);
        return true;
    }

    public string this[string key] => Get(key);

    public string Get(string key)
    {
        if (string.IsNullOrEmpty(key)) return key ?? string.Empty;
        if (Current.Strings.TryGetValue(key, out var value) && !string.IsNullOrEmpty(value)) return value;
        var fallbackLocale = string.IsNullOrWhiteSpace(Current.Fallback) ? "en-US" : Current.Fallback;
        if (_byLocale.TryGetValue(fallbackLocale, out var fb) &&
            fb.Strings.TryGetValue(key, out var fbValue) && !string.IsNullOrEmpty(fbValue))
        {
            LogMissing(key);
            return fbValue;
        }

        if (_byLocale.TryGetValue("en-US", out var en) && en.Strings.TryGetValue(key, out var enValue) &&
            !string.IsNullOrEmpty(enValue))
        {
            LogMissing(key);
            return enValue;
        }

        LogMissing(key);
        return key;
    }

    public string Format(string key, params object?[] args)
    {
        var template = Get(key);
        try { return string.Format(template, args); }
        catch (FormatException) { return template; }
    }

    private void LogMissing(string key)
    {
        if (!_missingKeys.Add(key)) return;
        MissingKeyHandler?.Invoke($"i18n 缺键：{key}（当前 {Current.Locale}）");
    }

    private void SetCurrentCore(LanguagePack pack, bool raise)
    {
        Current = pack;
        if (raise) RaiseChanged();
    }

    private void RaiseChanged()
    {
        Changed?.Invoke(this, EventArgs.Empty);
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Current)));
    }

    private void PackListFrom(IEnumerable<LanguagePack> packs)
    {
        Packs = packs.ToList();
        _byLocale.Clear();
        foreach (var p in Packs) _byLocale[p.Locale] = p;
    }

    private sealed class LangFileDto
    {
        public string? Schema { get; set; }
        public string? Locale { get; set; }
        public string? NativeName { get; set; }
        public string? Fallback { get; set; }
        public Dictionary<string, string>? Strings { get; set; }
    }

    private static readonly JsonSerializerOptions PackJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip
    };

    private LanguagePack ParsePack(string json, string source, bool requireFileNameMatch, bool builtIn = false)
    {
        LangFileDto? dto;
        try
        {
            dto = JsonSerializer.Deserialize<LangFileDto>(json, PackJsonOptions);
        }
        catch (JsonException ex)
        {
            throw new FormatException($"JSON 语法错误：{ex.Message}");
        }

        if (dto is null) throw new FormatException("内容为空");
        if (!string.IsNullOrEmpty(dto.Schema) && dto.Schema != AppInfo.LanguageSchema)
            throw new FormatException($"schema 不是 {AppInfo.LanguageSchema}");
        var locale = dto.Locale?.Trim();
        if (string.IsNullOrEmpty(locale) || !LocaleRegex.IsMatch(locale))
            throw new FormatException("locale 缺失或格式不对");
        if (requireFileNameMatch)
        {
            var id = Path.GetFileNameWithoutExtension(source);
            if (!string.Equals(id, locale, StringComparison.Ordinal))
                throw new FormatException($"locale {locale} 与文件名 {id} 不一致");
        }

        if (string.IsNullOrWhiteSpace(dto.NativeName))
            throw new FormatException("nativeName 缺失");
        if (dto.Strings is null || dto.Strings.Count == 0)
            throw new FormatException("strings 为空");

        var strings = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in dto.Strings)
        {
            if (string.IsNullOrEmpty(value)) continue;
            strings[key] = value;
        }

        return new LanguagePack
        {
            Locale = locale,
            NativeName = dto.NativeName.Trim(),
            Fallback = string.IsNullOrWhiteSpace(dto.Fallback) ? "en-US" : dto.Fallback.Trim(),
            BuiltIn = builtIn,
            SourcePath = builtIn ? null : source,
            Strings = strings
        };
    }
}
