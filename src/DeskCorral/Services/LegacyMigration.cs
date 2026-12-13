using System.IO;

namespace DeskCorral.Services;

/// <summary>
/// 从旧名 OpenFences 平滑升级：把旧配置目录与自动备份复制到新目录。
/// 只复制、不移动也不删除，旧目录原样保留，随时可以退回旧版本。
/// </summary>
public static class LegacyMigration
{
    public const string LegacyName = "OpenFences";
    private const string LegacySingleInstanceMutexName = @"Local\OpenFences_SingleInstance_Mutex";
    private const string ConfigFileName = "config.json";

    /// <summary>旧版主程序是否还在运行。两个版本同时运行会各画一套围栏，且旧版之后的改动不会带过来。</summary>
    public static bool IsLegacyInstanceRunning()
    {
        try
        {
            if (!Mutex.TryOpenExisting(LegacySingleInstanceMutexName, out var existing))
                return false;
            existing.Dispose();
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return true;
        }
    }

    /// <summary>
    /// 标准模式下迁移当前用户的数据；便携模式由 <see cref="AppPathResolver"/> 直接沿用旧数据目录，无需复制。
    /// 复制配置失败会抛出异常：调用方必须中止启动，否则会以默认布局写出新配置，旧布局就再也不会被迁移。
    /// </summary>
    public static bool MigrateUserData()
    {
        if (AppPathResolver.IsPortableMode())
            return false;

        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        bool migrated = MigrateConfigDirectory(
            Path.Combine(appData, LegacyName),
            AppPathResolver.GetStandardConfigDirectory());

        if (migrated)
        {
            string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            TryCopyBackups(Path.Combine(docs, LegacyName, "Backups"), AppPathResolver.GetAutoBackupDirectory());
        }
        return migrated;
    }

    /// <summary>
    /// 新目录还没有 config.json 时，从旧目录复制全部内容。config.json 最后落盘，
    /// 因此中途失败时下次会重新迁移，不会留下“有配置但缺贴图”的半成品。
    /// </summary>
    public static bool MigrateConfigDirectory(string legacyDirectory, string targetDirectory)
    {
        string legacyConfig = Path.Combine(legacyDirectory, ConfigFileName);
        string targetConfig = Path.Combine(targetDirectory, ConfigFileName);
        if (File.Exists(targetConfig) || !File.Exists(legacyConfig))
            return false;

        Directory.CreateDirectory(targetDirectory);
        foreach (string source in Directory.EnumerateFiles(legacyDirectory, "*", SearchOption.AllDirectories))
        {
            if (string.Equals(source, legacyConfig, StringComparison.OrdinalIgnoreCase))
                continue;

            string destination = Path.Combine(targetDirectory, Path.GetRelativePath(legacyDirectory, source));
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(source, destination, overwrite: true);
        }

        string temp = targetConfig + ".migrating";
        File.Copy(legacyConfig, temp, overwrite: true);
        File.Move(temp, targetConfig);
        return true;
    }

    private static void TryCopyBackups(string legacyDirectory, string targetDirectory)
    {
        try
        {
            if (!Directory.Exists(legacyDirectory))
                return;
            Directory.CreateDirectory(targetDirectory);
            foreach (string source in Directory.EnumerateFiles(legacyDirectory, "*.ofbackup"))
            {
                string destination = Path.Combine(targetDirectory, Path.GetFileName(source));
                if (!File.Exists(destination))
                    File.Copy(source, destination);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 历史备份只是锦上添花，且原件仍在旧目录，不因此阻止启动
        }
    }
}
