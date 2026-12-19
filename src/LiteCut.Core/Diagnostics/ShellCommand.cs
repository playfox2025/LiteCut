namespace LiteCut.Core.Diagnostics;

/// <summary>右键菜单命令行的纯函数部分，便于单测（路径含空格时必须加引号）。</summary>
public static class ShellCommand
{
    public static string Quote(string value) => "\"" + value.Replace("\"", "\\\"") + "\"";

    public static string BuildOpenCommand(string exePath, string fileArgument) =>
        Quote(exePath) + " " + Quote(fileArgument);
}
