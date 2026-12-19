namespace LiteCut.Core.Paths;

/// <summary>
/// 程序目录 / 用户目录 / 会话临时目录的唯一定义处。
/// Alpha_v0.2.1a：配置、日志、缓存、代理、临时文件默认都在 &lt;程序目录&gt;\Config 下（不再放 C 盘）；
/// 程序目录不可写时依次回退到 %LOCALAPPDATA%\LiteCut、&lt;程序目录&gt;\userdata（SPEC §5.6）。
/// 语言包和皮肤固定放 &lt;程序目录&gt;\lang、&lt;程序目录&gt;\skins。
/// </summary>
public sealed class AppPaths
{
    public string BaseDir { get; }
    public string UserDir { get; }
    public string LogsDir { get; }
    public string TempRoot => Path.Combine(UserDir, "temp");
    public string SessionTempDir { get; }
    public string CacheDir => Path.Combine(UserDir, "cache");
    public string LanguageDir { get; }
    public string SkinDir { get; }
    public IReadOnlyList<string> LanguageDirs { get; }
    public IReadOnlyList<string> SkinDirs { get; }
    public string PreferencesFile => Path.Combine(UserDir, "preferences.json");
    public string FfmpegDir => Path.Combine(BaseDir, "tools", "ffmpeg");
    /// <summary>本次启动是否从旧位置（%LOCALAPPDATA%\LiteCut / 根目录 logs、userdata）复制了数据。</summary>
    public bool MigratedLegacy { get; private set; }

    public AppPaths(string? baseDir = null, string? userDir = null, string? sessionId = null, string? logDir = null)
    {
        BaseDir = Path.GetFullPath(baseDir ?? AppContext.BaseDirectory);
        var legacy = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LiteCut");
        var preferred = userDir ?? Path.Combine(BaseDir, "Config");
        string chosen;
        if (EnsureWritable(preferred)) chosen = preferred;
        else if (userDir is null && EnsureWritable(legacy)) chosen = legacy;
        else if (EnsureWritable(Path.Combine(BaseDir, "userdata"))) chosen = Path.Combine(BaseDir, "userdata");
        else chosen = preferred;
        UserDir = chosen;
        Directory.CreateDirectory(UserDir);

        var logRoot = Path.GetFullPath(logDir ?? Path.Combine(UserDir, "logs"));
        LogsDir = EnsureWritable(logRoot) ? logRoot : Path.Combine(UserDir, "logs");
        Directory.CreateDirectory(LogsDir);
        Directory.CreateDirectory(CacheDir);
        Directory.CreateDirectory(TempRoot);
        SessionTempDir = Path.Combine(TempRoot, sessionId ?? Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(SessionTempDir);

        LanguageDir = Path.Combine(BaseDir, "lang");
        SkinDir = Path.Combine(BaseDir, "skins");
        Directory.CreateDirectory(LanguageDir);
        Directory.CreateDirectory(SkinDir);
        LanguageDirs = new[] { LanguageDir };
        SkinDirs = new[] { SkinDir };

        if (userDir is null) MigrateLegacy(legacy, logDir is not null);
    }

    /// <summary>
    /// 旧版本把 preferences/logs/cache/proxies 放在 %LOCALAPPDATA%\LiteCut，log 还在程序目录\logs。
    /// 这里只“复制缺失的文件”，不删除、不覆盖旧目录，旧版本仍可照常使用；仅默认路径（未显式指定 userDir）时执行。
    /// </summary>
    private void MigrateLegacy(string legacyLocal, bool customLogDir)
    {
        try
        {
            if (!string.Equals(Path.GetFullPath(legacyLocal), Path.GetFullPath(UserDir), StringComparison.OrdinalIgnoreCase) &&
                Directory.Exists(legacyLocal))
            {
                CopyMissing(legacyLocal, UserDir, skipTopDirs: new[] { "temp" });
                CopyMissingDirectory(Path.Combine(legacyLocal, "lang"), LanguageDir);
                CopyMissingDirectory(Path.Combine(legacyLocal, "skins"), SkinDir);
            }

            // 旧布局：日志默认在 <程序目录>\logs
            var oldLogs = Path.Combine(BaseDir, "logs");
            if (string.Equals(Path.GetFullPath(oldLogs), Path.GetFullPath(LogsDir), StringComparison.OrdinalIgnoreCase) || customLogDir)
            {
                // 用户自选了日志目录时不迁移
            }
            else CopyMissingDirectory(oldLogs, LogsDir);

            // 早先的不可写回退目录 <程序目录>\userdata
            var oldFallback = Path.Combine(BaseDir, "userdata");
            if (!string.Equals(Path.GetFullPath(oldFallback), Path.GetFullPath(UserDir), StringComparison.OrdinalIgnoreCase))
                CopyMissing(oldFallback, UserDir);

            // 旧根目录如果还有散落的 cache / proxies 目录，也收进 Config
            foreach (var name in new[] { "cache", "proxies" })
            {
                var old = Path.Combine(BaseDir, name);
                var target = Path.Combine(UserDir, name);
                if (!string.Equals(Path.GetFullPath(old), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase))
                    CopyMissingDirectory(old, target);
            }
        }
        catch { /* 迁移失败不影响启动；旧目录保持原样 */ }
    }

    private void CopyMissingDirectory(string src, string dst)
    {
        if (!Directory.Exists(src)) return;
        if (string.Equals(Path.GetFullPath(src), Path.GetFullPath(dst), StringComparison.OrdinalIgnoreCase)) return;
        var copied = CopyMissing(src, dst);
        if (copied > 0) MigratedLegacy = true;
    }

    private int CopyMissing(string srcDir, string dstDir, string[]? skipTopDirs = null)
    {
        var copied = 0;
        if (!Directory.Exists(srcDir)) return 0;
        dstDir = Path.Combine(Path.GetFullPath(dstDir), string.Empty);
        Directory.CreateDirectory(dstDir);
        foreach (var file in Directory.EnumerateFiles(srcDir, "*", SearchOption.AllDirectories))
        {
            try
            {
                var rel = Path.GetRelativePath(srcDir, file);
                if (skipTopDirs is not null)
                {
                    var first = rel.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)[0];
                    if (skipTopDirs.Any(s => string.Equals(s, first, StringComparison.OrdinalIgnoreCase))) continue;
                }

                var dst = Path.Combine(dstDir, rel);
                if (File.Exists(dst)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
                File.Copy(file, dst);
                copied++;
                MigratedLegacy = true;
            }
            catch { /* 单个文件失败忽略 */ }
        }

        return copied;
    }

    public void CleanupOldTemp(TimeSpan maxAge)
    {
        try
        {
            if (!Directory.Exists(TempRoot)) return;
            var cutoff = DateTime.UtcNow - maxAge;
            foreach (var dir in Directory.GetDirectories(TempRoot))
            {
                try
                {
                    if (Directory.GetLastWriteTimeUtc(dir) >= cutoff) continue;
                    if (string.Equals(Path.GetFullPath(dir), Path.GetFullPath(SessionTempDir),
                            StringComparison.OrdinalIgnoreCase)) continue;
                    Directory.Delete(dir, recursive: true);
                }
                catch { /* 清理失败不影响启动 */ }
            }
        }
        catch { /* ignore */ }
    }

    private static bool EnsureWritable(string dir)
    {
        try
        {
            Directory.CreateDirectory(dir);
            var probe = Path.Combine(dir, ".write-test");
            File.WriteAllText(probe, "1");
            File.Delete(probe);
            return true;
        }
        catch { return false; }
    }
}
