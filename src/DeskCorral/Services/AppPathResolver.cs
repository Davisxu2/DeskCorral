using System.IO;

namespace DeskCorral.Services;

/// <summary>
/// 应用存储路径解析器（纯 BCL 零 WPF 依赖，支持标准模式与便携模式切换）。
/// 当可执行文件同级目录存在 portable.flag、DeskCorral.portable 或 DeskCorral_Data 目录时，
/// 自动进入便携模式，将配置、备忘录贴图、桌宠皮肤与滚动备份收敛到软件同级 DeskCorral_Data 目录。
/// </summary>
public static class AppPathResolver
{
    public const string PortableDataFolderName = "DeskCorral_Data";

    /// <summary>改名前的便携数据目录：新目录不存在时继续沿用，不复制也不改名。</summary>
    private const string LegacyPortableDataFolderName = "OpenFences_Data";

    private static readonly string[] PortableMarkerFiles =
    [
        "portable.flag",
        "DeskCorral.portable",
        "OpenFences.portable"
    ];

    public static string GetExecutableDirectory(string? baseDirOverride = null)
    {
        if (!string.IsNullOrWhiteSpace(baseDirOverride))
            return Path.GetFullPath(baseDirOverride.Trim());

        string? procPath = Environment.ProcessPath;
        string? procDir = !string.IsNullOrWhiteSpace(procPath) ? Path.GetDirectoryName(procPath) : null;
        return !string.IsNullOrWhiteSpace(procDir) ? procDir : AppContext.BaseDirectory;
    }

    public static bool IsPortableMode(string? baseDirOverride = null)
    {
        string baseDir = GetExecutableDirectory(baseDirOverride);
        for (int i = 0; i < PortableMarkerFiles.Length; i++)
        {
            if (File.Exists(Path.Combine(baseDir, PortableMarkerFiles[i])))
                return true;
        }
        return Directory.Exists(Path.Combine(baseDir, PortableDataFolderName))
            || Directory.Exists(Path.Combine(baseDir, LegacyPortableDataFolderName));
    }

    private static string GetPortableDataDirectory(string? baseDirOverride)
    {
        string baseDir = GetExecutableDirectory(baseDirOverride);
        string current = Path.Combine(baseDir, PortableDataFolderName);
        string legacy = Path.Combine(baseDir, LegacyPortableDataFolderName);
        return !Directory.Exists(current) && Directory.Exists(legacy) ? legacy : current;
    }

    public static string GetStandardConfigDirectory()
    {
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        return Path.Combine(appData, "DeskCorral");
    }

    public static string GetDefaultConfigDirectory(string? baseDirOverride = null)
    {
        if (IsPortableMode(baseDirOverride))
        {
            return GetPortableDataDirectory(baseDirOverride);
        }
        return GetStandardConfigDirectory();
    }

    public static string GetDefaultConfigPath(string? baseDirOverride = null) =>
        Path.Combine(GetDefaultConfigDirectory(baseDirOverride), "config.json");

    /// <summary>
    /// 获取自动滚动备份目录：
    /// - 便携模式：&lt;ExeDir&gt;\DeskCorral_Data\Backups
    /// - 测试隔离目录（传入非标准 configDirectory 时）：&lt;configDirectory&gt;\Backups
    /// - 标准桌面模式：Windows「我的文档」\DeskCorral\Backups
    /// </summary>
    public static string GetAutoBackupDirectory(string? configDirectory = null, string? baseDirOverride = null)
    {
        if (IsPortableMode(baseDirOverride))
        {
            return Path.Combine(GetPortableDataDirectory(baseDirOverride), "Backups");
        }

        if (!string.IsNullOrWhiteSpace(configDirectory))
        {
            string normConfig = Path.GetFullPath(configDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string normStd = Path.GetFullPath(GetStandardConfigDirectory()).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (!string.Equals(normConfig, normStd, StringComparison.OrdinalIgnoreCase))
            {
                return Path.Combine(normConfig, "Backups");
            }
        }

        string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        return Path.Combine(docs, "DeskCorral", "Backups");
    }
}
