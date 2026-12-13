using Microsoft.Win32;

namespace DeskCorral.Services;

/// <summary>
/// 管理当前用户的 Windows 开机自启动（写入 HKCU\...\Run，无需管理员权限）。
/// </summary>
public static class AutoStartService
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string AppValueName = "DeskCorral";

    public static bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            return key?.GetValue(AppValueName) is string value && !string.IsNullOrWhiteSpace(value);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>旧名 OpenFences 的自启项指向旧程序：换成指向当前程序的新项，避免下次登录又启动旧版。</summary>
    public static void MigrateLegacyEntry()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            if (key?.GetValue(LegacyMigration.LegacyName) is not string)
                return;
        }
        catch
        {
            return;
        }
        SetEnabled(true);
    }

    public static bool SetEnabled(bool enable)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true)
                            ?? Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);
            if (key == null) return false;

            if (enable)
            {
                string? exePath = Environment.ProcessPath;
                if (string.IsNullOrWhiteSpace(exePath)) return false;
                key.SetValue(AppValueName, $"\"{exePath}\"");
            }
            else
            {
                key.DeleteValue(AppValueName, throwOnMissingValue: false);
            }
            key.DeleteValue(LegacyMigration.LegacyName, throwOnMissingValue: false);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
