using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace DeskCorral.Services;

/// <summary>
/// 桌面上的一个文件或文件夹（只读快照；FullPath 仅在本机内部使用，绝不直接返回给 AI）。
/// </summary>
public sealed record DesktopEntry(
    string FullPath,
    string Name,
    string Extension,
    bool IsDirectory,
    long SizeBytes,
    DateTime LastWriteUtc,
    string Location);

/// <summary>
/// 扫描当前用户桌面与公用桌面（只读枚举，不修改任何文件；带 5 秒结果缓存，避免 AI 连续调用反复扫盘）。
/// </summary>
public sealed class SystemDesktopInventory
{
    public const int MaxEntriesPerDirectory = 2000;
    private static readonly TimeSpan CacheTtl = TimeSpan.FromSeconds(5);

    public static SystemDesktopInventory Shared { get; } = new();

    private readonly object _gate = new();
    private IReadOnlyList<DesktopEntry>? _cached;
    private long _cachedAtTicks;

    public IReadOnlyList<DesktopEntry> Scan()
    {
        lock (_gate)
        {
            long now = Environment.TickCount64;
            if (_cached != null && now - _cachedAtTicks < (long)CacheTtl.TotalMilliseconds)
                return _cached;

            string userDesktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            string publicDesktop = Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory);

            var result = new List<DesktopEntry>();
            result.AddRange(ScanDirectory(userDesktop, "user", MaxEntriesPerDirectory));
            if (!string.IsNullOrWhiteSpace(publicDesktop) &&
                !publicDesktop.Equals(userDesktop, StringComparison.OrdinalIgnoreCase))
            {
                result.AddRange(ScanDirectory(publicDesktop, "public", MaxEntriesPerDirectory));
            }

            _cached = result;
            _cachedAtTicks = now;
            return result;
        }
    }

    /// <summary>
    /// 枚举单个目录的顶层条目（跳过隐藏/系统文件与 desktop.ini、thumbs.db），按名称排序，保证分页顺序稳定。
    /// </summary>
    public static List<DesktopEntry> ScanDirectory(string? directoryPath, string location, int maxEntries)
    {
        var entries = new List<DesktopEntry>();
        if (string.IsNullOrWhiteSpace(directoryPath) || !Directory.Exists(directoryPath))
            return entries;

        try
        {
            foreach (var info in new DirectoryInfo(directoryPath).EnumerateFileSystemInfos())
            {
                if (entries.Count >= maxEntries)
                    break;

                try
                {
                    if (FolderPortalService.ShouldIgnore(info, showHiddenFiles: false))
                        continue;

                    bool isDir = info is DirectoryInfo;
                    entries.Add(new DesktopEntry(
                        FullPath: info.FullName,
                        Name: FolderPortalService.GetFriendlyDisplayName(info.Name, isDir),
                        Extension: isDir ? string.Empty : info.Extension.ToLowerInvariant(),
                        IsDirectory: isDir,
                        SizeBytes: info is FileInfo fi ? fi.Length : 0,
                        LastWriteUtc: info.LastWriteTimeUtc,
                        Location: location));
                }
                catch
                {
                    // 单个条目无权访问或在枚举期间被删除：跳过
                }
            }
        }
        catch
        {
            // 目录暂不可访问：返回已读取部分
        }

        entries.Sort((a, b) => StringComparer.CurrentCultureIgnoreCase.Compare(a.Name, b.Name));
        return entries;
    }
}

/// <summary>
/// 桌面条目的不透明引用：d: + 小写完整路径 SHA-256 的前 16 位十六进制。
/// 同一路径始终得到同一引用，但无法从引用反推路径或用户名。
/// </summary>
public static class DesktopRef
{
    public const string Prefix = "d:";

    public static string For(string fullPath)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(fullPath.ToLowerInvariant()));
        return Prefix + Convert.ToHexStringLower(hash)[..16];
    }
}
