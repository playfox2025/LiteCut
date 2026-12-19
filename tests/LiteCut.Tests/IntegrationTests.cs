using System.Text.RegularExpressions;
using LiteCut.Core.Diagnostics;
using LiteCut.Core.Paths;
using LiteCut.Core.Time;

namespace LiteCut.Tests;

internal static class IntegrationTests
{
    public static void Register()
    {
        TestRunner.Add("shell：带空格路径的命令行构造", ShellCommandQuotesPaths);
        TestRunner.Add("shell：引号内双引号被转义", ShellCommandEscapesQuote);
        TestRunner.Add("界面：XAML 无中文硬编码", XamlHasNoCjkLiterals);
        TestRunner.Add("界面：XAML 无硬编码颜色（预览黑底除外）", XamlHasNoHardcodedColors);
        TestRunner.Add("临时目录：清理过期会话、保留当前", TempCleanupRemovesOnlyOld);
        TestRunner.Add("路径：配置/日志/临时在 Config，语言皮肤在安装目录", PathsDefaultLayout);
    }

    private static void ShellCommandQuotesPaths()
    {
        var cmd = ShellCommand.BuildOpenCommand(@"C:\Program Files\LiteCut\LiteCut.exe", @"C:\videos\a b.mp4");
        Check.Equal("\"C:\\Program Files\\LiteCut\\LiteCut.exe\" \"C:\\videos\\a b.mp4\"", cmd, "可执行文件与参数都要加引号");
    }

    private static void ShellCommandEscapesQuote()
    {
        var cmd = ShellCommand.BuildOpenCommand(@"C:\x\LiteCut.exe", "a\"b.mp4");
        Check.Contains(cmd, "\\\"", "参数里的双引号需转义，避免命令被截断");
    }

    private static void XamlHasNoCjkLiterals()
    {
        var offenders = new List<string>();
        foreach (var file in XamlFiles())
        {
            var lineNo = 0;
            foreach (var raw in File.ReadAllLines(file))
            {
                lineNo++;
                var line = StripComments(raw);
                if (Regex.IsMatch(line, "[\u4e00-\u9fff]"))
                    offenders.Add($"{Path.GetFileName(file)}:{lineNo}");
            }
        }

        Check.Equal(0, offenders.Count, "XAML 文案必须走 lang/*.json：" + string.Join(", ", offenders));
    }

    private static void XamlHasNoHardcodedColors()
    {
        var offenders = new List<string>();
        foreach (var file in XamlFiles())
        {
            var lineNo = 0;
            foreach (var raw in File.ReadAllLines(file))
            {
                lineNo++;
                var line = StripComments(raw);
                if (!Regex.IsMatch(line, "#[0-9a-fA-F]{6}\\b")) continue;
                // 唯一例外：预览画布必须是纯黑（SPEC D06）。
                if (Path.GetFileName(file).Equals("MainWindow.xaml", StringComparison.OrdinalIgnoreCase)
                    && line.Contains("x:Name=\"PreviewFrame\"", StringComparison.Ordinal))
                    continue;
                offenders.Add($"{Path.GetFileName(file)}:{lineNo}");
            }
        }

        Check.Equal(0, offenders.Count, "颜色必须来自 Skin 资源：" + string.Join(", ", offenders));
    }

    private static void TempCleanupRemovesOnlyOld()
    {
        var root = Path.Combine(TestPaths.TempRoot, "paths-" + Guid.NewGuid().ToString("N")[..6]);
        var user = Path.Combine(root, "user");
        var paths = new AppPaths(TestPaths.Root, user, "current");
        var old = Path.Combine(paths.TempRoot, "old-session");
        Directory.CreateDirectory(old);
        Directory.SetLastWriteTime(old, DateTime.Now - TimeSpan.FromDays(3));
        var fresh = Path.Combine(paths.TempRoot, "fresh-session");
        Directory.CreateDirectory(fresh);

        paths.CleanupOldTemp(TimeSpan.FromDays(1));

        Check.False(Directory.Exists(old), "超过 1 天的会话临时目录应被删除");
        Check.True(Directory.Exists(fresh), "新会话临时目录必须保留");
        Check.True(Directory.Exists(paths.SessionTempDir), "当前会话目录必须保留");
        Directory.Delete(root, recursive: true);
    }

    private static void PathsDefaultLayout()
    {
        var root = Path.Combine(TestPaths.TempRoot, "paths-layout-" + Guid.NewGuid().ToString("N")[..6]);
        var user = Path.Combine(root, "Config");
        try
        {
            var paths = new AppPaths(root, user, "layout");
            Check.Equal(Path.Combine(user), paths.UserDir, "UserDir = Config");
            Check.Equal(Path.Combine(user, "logs"), paths.LogsDir, "LogsDir 在 Config 内");
            Check.Equal(Path.Combine(root, "lang"), paths.LanguageDir, "lang 在安装目录");
            Check.Equal(Path.Combine(root, "skins"), paths.SkinDir, "skins 在安装目录");
            Check.Equal(1, paths.LanguageDirs.Count, "语言目录只有安装目录的 lang");
            Check.Equal(Path.Combine(user, "temp"), paths.TempRoot, "TempRoot 在 Config 内");
            Check.Equal(Path.Combine(user, "preferences.json"), paths.PreferencesFile, "Preferences 在 Config 内");
            Check.True(Directory.Exists(paths.LanguageDir), "lang 目录已建");
            Check.True(Directory.Exists(paths.SkinDir), "skins 目录已建");
            Check.False(paths.MigratedLegacy, "显式 userDir 不迁移");
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); }
    }

    private static IEnumerable<string> XamlFiles() =>
        Directory.EnumerateFiles(Path.Combine(TestPaths.Root, "src", "LiteCut.App"), "*.xaml", SearchOption.AllDirectories);

    private static string StripComments(string line)
    {
        var start = line.IndexOf("<!--", StringComparison.Ordinal);
        if (start < 0) return line;
        var end = line.IndexOf("-->", start, StringComparison.Ordinal);
        return end < 0 ? line[..start] : line.Remove(start, end - start + 3);
    }
}
