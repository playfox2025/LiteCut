using LiteCut.Core.Diagnostics;
using Microsoft.Win32;

namespace LiteCut.App.Integration;

/// <summary>
/// 资源管理器右键菜单（SPEC M7 / 硬约束 4）：HKCU 下注册，绿色包不写机器级注册表。
/// </summary>
public static class ShellIntegration
{
    private const string ShellKeyPath = @"Software\Classes\*\shell\LiteCut";

    public static bool IsRegistered()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(ShellKeyPath);
            return key is not null;
        }
        catch
        {
            return false;
        }
    }

    public static string CommandFor(string exePath, string fileArgument) => ShellCommand.BuildOpenCommand(exePath, fileArgument);

    public static bool Register(string exePath, string label, out string? error)
    {
        error = null;
        try
        {
            using var shell = Registry.CurrentUser.CreateSubKey(ShellKeyPath);
            shell.SetValue(null, label, RegistryValueKind.String);
            shell.SetValue("Icon", $"\"{exePath}\",0", RegistryValueKind.String);
            shell.SetValue("MultiSelectModel", "Single", RegistryValueKind.String);
            using var command = shell.CreateSubKey("command");
            command.SetValue(null, CommandFor(exePath, "%1"), RegistryValueKind.String);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    public static bool Unregister(out string? error)
    {
        error = null;
        try
        {
            using var classes = Registry.CurrentUser.OpenSubKey(@"Software\Classes\*\shell", writable: true);
            classes?.DeleteSubKeyTree("LiteCut", throwOnMissingSubKey: false);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }
}
