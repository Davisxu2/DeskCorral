using Microsoft.Win32;

namespace DeskCorral.Services;

/// <summary>
/// 管理 Windows 桌面空白处右键菜单中的“配置 DeskCorral”入口。
/// 写入桌面专属路径 HKCU\Software\Classes\DesktopBackground\Shell\DeskCorral（不污染普通资源管理器文件夹），无需管理员权限。
/// </summary>
public static class DesktopContextMenuService
{
    private const string ShellMenuKeyPath = @"Software\Classes\DesktopBackground\Shell\DeskCorral";
    private const string NewFenceKeyPath = @"Software\Classes\DesktopBackground\Shell\DeskCorralNewFence";

    /// <summary>改名前（OpenFences）写入的键，包括更早写在 Directory\Background 下的一处。</summary>
    private static readonly string[] LegacyKeyPaths =
    [
        @"Software\Classes\DesktopBackground\Shell\OpenFences",
        @"Software\Classes\DesktopBackground\Shell\OpenFencesNewFence",
        @"Software\Classes\Directory\Background\shell\OpenFences"
    ];

    private const string MenuLabel = "配置 DeskCorral";

    public static bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(ShellMenuKeyPath, writable: false);
            using var newFenceKey = Registry.CurrentUser.OpenSubKey(NewFenceKeyPath);
            return key != null && newFenceKey != null;
        }
        catch
        {
            return false;
        }
    }

    public static bool SetEnabled(bool enable, string? customExePath = null)
    {
        try
        {
            // 始终清理旧版写入的键，避免右键菜单出现重复入口
            foreach (string legacyPath in LegacyKeyPaths)
                Registry.CurrentUser.DeleteSubKeyTree(legacyPath, throwOnMissingSubKey: false);

            if (enable)
            {
                string? exePath = customExePath ?? Environment.ProcessPath;
                if (string.IsNullOrWhiteSpace(exePath)) return false;

                RegisterMenu(ShellMenuKeyPath, MenuLabel, exePath, "--settings");
                RegisterMenu(NewFenceKeyPath, "在此新建围栏", exePath, "--new-fence");
            }
            else
            {
                Registry.CurrentUser.DeleteSubKeyTree(ShellMenuKeyPath, throwOnMissingSubKey: false);
                Registry.CurrentUser.DeleteSubKeyTree(NewFenceKeyPath, throwOnMissingSubKey: false);
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void RegisterMenu(string path, string label, string exePath, string argument)
    {
        using var key = Registry.CurrentUser.CreateSubKey(path);
        if (key == null) return;
        key.SetValue(null, label);
        key.SetValue("Icon", $"\"{exePath}\",0");
        using var command = key.CreateSubKey("command");
        command?.SetValue(null, $"\"{exePath}\" {argument}");
    }
}
