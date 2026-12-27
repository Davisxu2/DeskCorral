using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text.Json;
using DeskCorral.Models;

namespace DeskCorral.Services;

public sealed record BackupArchiveEntryInfo(
    string FileName,
    string FullPath,
    DateTime LastWriteLocal,
    long SizeBytes);

public readonly record struct BackupMemoAssetRef(string SafeFenceId, string FileName);

/// <summary>
/// 完整备份打包与恢复服务（纯 BCL System.IO.Compression，零外部 NuGet 依赖）：
/// 1. 导出 .ofbackup（标准 ZIP）：包含 config.json 与备忘录贴图附件 memo-assets/*；
/// 2. 导入自动识别 .ofbackup / .zip 或旧版纯 .json，先校验 config.json 并防御 Zip-Slip 与 Zip-Bomb；
/// 3. 每日自动向「文档\DeskCorral\Backups」（或便携目录 Backups）写入滚动备份并保留最新 7 份。
/// </summary>
public static class BackupArchiveService
{
    public const string BackupExtension = ".ofbackup";
    public const string AutoBackupPrefix = "auto-backup-";
    public const int MaxRollingBackups = 7;
    public const int MaxArchiveEntries = 512;
    public const int MaxConfigJsonBytes = 8 * 1024 * 1024;
    public const int MaxAttachmentBytes = 10 * 1024 * 1024;
    public const long MaxTotalExtractedBytes = 150L * 1024 * 1024;

    private static readonly ReadOnlyMemory<byte> ZipMagic = new byte[] { 0x50, 0x4B, 0x03, 0x04 };

    /// <summary>
    /// 在 UI / 调用线程同步采集待备份附件的不可变只读清单，避免后台线程与 UI 编辑发生集合修改竞态。
    /// </summary>
    public static IReadOnlyList<BackupMemoAssetRef> CaptureMemoAssetRefs(AppSettings settings)
    {
        if (settings?.Fences == null || settings.Fences.Count == 0)
            return [];

        var refs = new List<BackupMemoAssetRef>();
        var seen = new HashSet<(string, string)>();
        foreach (var fence in settings.Fences)
        {
            if (fence.Kind != FenceKind.Memo || fence.MemoAttachments == null || fence.MemoAttachments.Count == 0)
                continue;

            string safeFenceId = SanitizeSegment(fence.Id);
            if (string.IsNullOrEmpty(safeFenceId))
                continue;

            foreach (var att in fence.MemoAttachments)
            {
                if (!MemoAttachment.IsValidFileName(att.FileName))
                    continue;
                string fileName = att.FileName.Trim();
                if (seen.Add((safeFenceId, fileName)))
                {
                    refs.Add(new BackupMemoAssetRef(safeFenceId, fileName));
                }
            }
        }
        return refs;
    }

    /// <summary>
    /// 导出当前配置与备忘录贴图：当目标扩展名为 .json 时写纯 JSON，否则写完整 .ofbackup ZIP 包。
    /// </summary>
    public static void ExportArchive(string destinationPath, AppSettings settings, string sourceConfigDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);
        ArgumentNullException.ThrowIfNull(settings);

        byte[] jsonBytes = ConfigFileStore.SerializeToUtf8Bytes(settings);
        IReadOnlyList<BackupMemoAssetRef> assetRefs = CaptureMemoAssetRefs(settings);
        ExportArchiveFromSnapshot(destinationPath, jsonBytes, assetRefs, sourceConfigDirectory);
    }

    /// <summary>
    /// 基于不可变 JSON 字节与附件清单导出 .ofbackup 或 .json（线程安全，可安全在后台线程执行）。
    /// </summary>
    public static void ExportArchiveFromSnapshot(
        string destinationPath,
        ReadOnlySpan<byte> configJsonUtf8,
        IReadOnlyList<BackupMemoAssetRef> assetRefs,
        string sourceConfigDirectory,
        bool requireRestorable = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);

        string? dir = Path.GetDirectoryName(destinationPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        if (destinationPath.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
        {
            string tmpJson = destinationPath + ".tmp";
            using (var fs = new FileStream(tmpJson, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                fs.Write(configJsonUtf8);
            }
            File.Move(tmpJson, destinationPath, overwrite: true);
            return;
        }

        string tempZipPath = destinationPath + $".{Guid.NewGuid():N}.tmp";
        try
        {
            using (var fs = new FileStream(tempZipPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var archive = new ZipArchive(fs, ZipArchiveMode.Create, leaveOpen: false))
            {
                var configEntry = archive.CreateEntry("config.json", CompressionLevel.Optimal);
                using (var entryStream = configEntry.Open())
                {
                    entryStream.Write(configJsonUtf8);
                }

                WriteMemoAssetsToArchive(archive, assetRefs, sourceConfigDirectory, requireRestorable);
            }

            if (requireRestorable)
            {
                using var archive = ZipFile.OpenRead(tempZipPath);
                if (ReadSettings(archive) == null || archive.Entries.Count != assetRefs.Count + 1 ||
                    archive.Entries.Skip(1).Any(entry => entry.Length is <= 0 or > MaxAttachmentBytes) ||
                    archive.Entries.Skip(1).Sum(entry => entry.Length) > MaxTotalExtractedBytes)
                    throw new IOException("同步前备份无法完整恢复，请检查配置大小、贴图数量及可读性。尚未加入同步。");
            }
            File.Move(tempZipPath, destinationPath, overwrite: true);
        }
        catch
        {
            TryDeleteQuietly(tempZipPath);
            throw;
        }
    }

    private static void WriteMemoAssetsToArchive(
        ZipArchive archive,
        IReadOnlyList<BackupMemoAssetRef> assetRefs,
        string sourceConfigDirectory,
        bool requireRestorable)
    {
        if (string.IsNullOrWhiteSpace(sourceConfigDirectory) || assetRefs == null || assetRefs.Count == 0)
            return;

        for (int i = 0; i < assetRefs.Count; i++)
        {
            var item = assetRefs[i];
            if (!IsSafeAsciiSegment(item.SafeFenceId) || !MemoAttachment.IsValidFileName(item.FileName))
                continue;

            string srcPath = Path.Combine(sourceConfigDirectory, "memo-assets", item.SafeFenceId, item.FileName);
            if (!File.Exists(srcPath))
                continue;

            try
            {
                var fi = new FileInfo(srcPath);
                if (fi.Length <= 0 || fi.Length > MaxAttachmentBytes)
                    continue;

                string entryName = $"memo-assets/{item.SafeFenceId}/{item.FileName}";
                var entry = archive.CreateEntry(entryName, CompressionLevel.NoCompression);
                using var srcStream = new FileStream(srcPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var dstStream = entry.Open();
                srcStream.CopyTo(dstStream);
            }
            catch when (!requireRestorable)
            {
                // 单个附件读取失败不中断整体备份导出
            }
        }
    }

    /// <summary>
    /// 导入 .ofbackup / .zip 完整包或旧版 .json 配置；先校验 config.json 后再解包贴图附件。
    /// </summary>
    public static AppSettings? ImportArchiveOrJson(string sourcePath, string targetConfigDirectory)
    {
        if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
            return null;

        if (!IsZipFile(sourcePath))
        {
            return new ConfigFileStore(Path.Combine(targetConfigDirectory, "config.json")).ImportFrom(sourcePath);
        }

        try
        {
            using var fs = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var archive = new ZipArchive(fs, ZipArchiveMode.Read, leaveOpen: false);

            var settings = ReadSettings(archive);
            if (settings == null)
                return null;

            ExtractMemoAssetsFromArchive(archive, targetConfigDirectory);
            return settings;
        }
        catch
        {
            return null;
        }
    }

    private static AppSettings? ReadSettings(ZipArchive archive)
    {
        if (archive.Entries.Count is 0 or > MaxArchiveEntries) return null;
        var entry = archive.GetEntry("config.json") ?? archive.Entries.FirstOrDefault(e =>
            string.Equals(e.FullName.Replace('\\', '/'), "config.json", StringComparison.OrdinalIgnoreCase));
        if (entry == null) return null;
        var bytes = ReadEntryBounded(entry, MaxConfigJsonBytes);
        return bytes is { Length: > 0 } ? ConfigFileStore.TryDeserializeUtf8(bytes) : null;
    }

    private static void ExtractMemoAssetsFromArchive(ZipArchive archive, string targetConfigDirectory)
    {
        if (string.IsNullOrWhiteSpace(targetConfigDirectory))
            return;

        string targetAssetsRoot = Path.GetFullPath(Path.Combine(targetConfigDirectory, "memo-assets"));
        long totalExtracted = 0;

        foreach (var entry in archive.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name))
                continue; // 跳过目录项

            if (!TryParseSafeAssetEntryPath(entry.FullName, out string safeFenceId, out string safeFileName))
                continue;

            byte[]? payload = ReadEntryBounded(entry, MaxAttachmentBytes);
            if (payload == null || payload.Length == 0)
                continue;

            totalExtracted += payload.Length;
            if (totalExtracted > MaxTotalExtractedBytes)
                break;

            string destDir = Path.Combine(targetAssetsRoot, safeFenceId);
            string destPath = Path.GetFullPath(Path.Combine(destDir, safeFileName));
            if (!destPath.StartsWith(targetAssetsRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                continue;

            Directory.CreateDirectory(destDir);
            string tmpPath = destPath + ".tmp";
            File.WriteAllBytes(tmpPath, payload);
            File.Move(tmpPath, destPath, overwrite: true);
        }
    }

    public static bool TryParseSafeAssetEntryPath(string? rawEntryPath, out string fenceId, out string fileName)
    {
        fenceId = string.Empty;
        fileName = string.Empty;
        if (string.IsNullOrWhiteSpace(rawEntryPath))
            return false;

        string normalized = rawEntryPath.Replace('\\', '/').TrimStart('/');
        string[] parts = normalized.Split('/', StringSplitOptions.None);
        if (parts.Length != 3)
            return false;

        if (!string.Equals(parts[0], "memo-assets", StringComparison.OrdinalIgnoreCase))
            return false;

        string candidateFenceId = parts[1];
        string candidateFile = parts[2];
        if (!IsSafeAsciiSegment(candidateFenceId) || !MemoAttachment.IsValidFileName(candidateFile))
            return false;

        fenceId = candidateFenceId;
        fileName = candidateFile.Trim();
        return true;
    }

    /// <summary>
    /// 每日首次保存配置时自动后台写入滚动备份包（保留最新 MaxRollingBackups 份）。
    /// </summary>
    public static bool TryWriteDailyAutoBackup(
        AppSettings settings,
        string sourceConfigDirectory,
        string? backupDirOverride = null,
        DateTime? nowOverride = null)
    {
        if (settings == null || !settings.EnableAutoBackup)
            return false;

        byte[] configUtf8 = ConfigFileStore.SerializeToUtf8Bytes(settings);
        IReadOnlyList<BackupMemoAssetRef> assetRefs = CaptureMemoAssetRefs(settings);
        return TryEnsureDailyAutoBackupFromSnapshot(
            configUtf8, assetRefs, settings.EnableAutoBackup, sourceConfigDirectory, backupDirOverride, nowOverride, out bool createdNew)
            && createdNew;
    }

    /// <summary>
    /// 基于不可变快照确保当日滚动备份存在；当且仅当当日备份已存在或本次成功写入时返回 true，失败或禁用返回 false。
    /// </summary>
    public static bool TryEnsureDailyAutoBackupFromSnapshot(
        ReadOnlySpan<byte> configJsonUtf8,
        IReadOnlyList<BackupMemoAssetRef> assetRefs,
        bool enableAutoBackup,
        string sourceConfigDirectory,
        string? backupDirOverride,
        DateTime? nowOverride,
        out bool createdNew)
    {
        createdNew = false;
        if (!enableAutoBackup)
            return false;

        try
        {
            string backupDir = string.IsNullOrWhiteSpace(backupDirOverride)
                ? AppPathResolver.GetAutoBackupDirectory(sourceConfigDirectory)
                : backupDirOverride;

            Directory.CreateDirectory(backupDir);
            DateTime now = nowOverride ?? DateTime.Now;
            string fileName = $"{AutoBackupPrefix}{now:yyyy-MM-dd}{BackupExtension}";
            string targetPath = Path.Combine(backupDir, fileName);
            if (File.Exists(targetPath))
                return true;

            ExportArchiveFromSnapshot(targetPath, configJsonUtf8, assetRefs, sourceConfigDirectory);
            PruneOldAutoBackups(backupDir, MaxRollingBackups);
            createdNew = true;
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static void PruneOldAutoBackups(string backupDirectory, int keepCount = MaxRollingBackups)
    {
        if (!Directory.Exists(backupDirectory) || keepCount < 1)
            return;

        try
        {
            var autoFiles = Directory
                .EnumerateFiles(backupDirectory, $"{AutoBackupPrefix}*{BackupExtension}", SearchOption.TopDirectoryOnly)
                .Select(path => new FileInfo(path))
                .OrderByDescending(fi => fi.Name, StringComparer.OrdinalIgnoreCase)
                .ThenByDescending(fi => fi.LastWriteTimeUtc)
                .ToList();

            for (int i = keepCount; i < autoFiles.Count; i++)
            {
                TryDeleteQuietly(autoFiles[i].FullName);
            }
        }
        catch
        {
            // 清理旧备份失败不影响正常使用
        }
    }

    public static List<BackupArchiveEntryInfo> ListAutoBackups(string backupDirectory)
    {
        var result = new List<BackupArchiveEntryInfo>();
        if (string.IsNullOrWhiteSpace(backupDirectory) || !Directory.Exists(backupDirectory))
            return result;

        try
        {
            foreach (string path in Directory.EnumerateFiles(backupDirectory, $"*{BackupExtension}", SearchOption.TopDirectoryOnly))
            {
                var fi = new FileInfo(path);
                result.Add(new BackupArchiveEntryInfo(
                    fi.Name,
                    fi.FullName,
                    fi.LastWriteTime,
                    fi.Length));
            }

            result.Sort((a, b) => string.Compare(b.FileName, a.FileName, StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            // ignore enumeration errors
        }

        return result;
    }

    private static bool IsZipFile(string path)
    {
        try
        {
            Span<byte> header = stackalloc byte[4];
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            int read = fs.Read(header);
            return read == 4 && header.SequenceEqual(ZipMagic.Span);
        }
        catch
        {
            return path.EndsWith(BackupExtension, StringComparison.OrdinalIgnoreCase) ||
                   path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);
        }
    }

    private static byte[]? ReadEntryBounded(ZipArchiveEntry entry, int maxBytes)
    {
        if (entry.Length > maxBytes)
            return null;

        using var stream = entry.Open();
        using var ms = new MemoryStream();
        byte[] buffer = new byte[16 * 1024];
        int total = 0;
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            total += read;
            if (total > maxBytes)
                return null;
            ms.Write(buffer, 0, read);
        }
        return ms.ToArray();
    }

    private static bool IsSafeAsciiSegment(string segment)
    {
        if (string.IsNullOrWhiteSpace(segment) || segment.Length > 64)
            return false;
        foreach (char c in segment)
        {
            if (!char.IsAsciiLetterOrDigit(c) && c != '-' && c != '_')
                return false;
        }
        return true;
    }

    private static string SanitizeSegment(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
            return string.Empty;
        var sb = new System.Text.StringBuilder(id.Length);
        foreach (char c in id)
        {
            if (char.IsAsciiLetterOrDigit(c) || c == '-' || c == '_')
                sb.Append(c);
        }
        return sb.Length > 64 ? sb.ToString(0, 64) : sb.ToString();
    }

    private static void TryDeleteQuietly(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
            // ignore
        }
    }
}
