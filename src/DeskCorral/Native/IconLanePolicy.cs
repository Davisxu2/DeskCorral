using System.Collections.Concurrent;
using System.IO;

namespace DeskCorral.Native;

/// <summary>
/// 两段式图标加载策略（纯逻辑，可单测）：
/// 1) 类型车道：仅凭扩展名（SHGFI_USEFILEATTRIBUTES，零磁盘访问）立即给出类型图标；
/// 2) 真实车道：后台 STA 提取真实图标 / 缩略图，网络路径排在最后，慢路径进入短期黑名单。
/// </summary>
public static class IconLanePolicy
{
    /// <summary>真实图标提取耗时超过该阈值（毫秒）的网络根路径会被拉黑。</summary>
    public const int SlowNetworkThresholdMs = 1500;

    /// <summary>网络根路径黑名单时长（毫秒）。</summary>
    public const long NetworkBlacklistDurationMs = 5 * 60 * 1000;

    private static readonly HashSet<string> RealIconOnlyExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".lnk", ".ico", ".url", ".appref-ms", ".cpl", ".msc", ".scr"
    };

    private static readonly HashSet<string> ThumbnailExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".webp", ".heic", ".heif", ".tif", ".tiff",
        ".mp4", ".mov", ".mkv", ".avi", ".wmv", ".m4v", ".webm",
        ".pdf"
    };

    /// <summary>类型图标缓存键：目录统一为 "&lt;dir&gt;"，无扩展名为 "&lt;none&gt;"，其余为小写扩展名。</summary>
    public static string GetTypeKey(string path, bool isDirectory)
    {
        if (isDirectory) return "<dir>";
        string ext = Path.GetExtension(path);
        return string.IsNullOrEmpty(ext) ? "<none>" : ext.ToLowerInvariant();
    }

    /// <summary>
    /// 这类文件的“类型图标”没有意义（每个 exe / 快捷方式图标都不同），必须走真实车道且不得因网络黑名单跳过本地文件。
    /// </summary>
    public static bool RequiresRealIcon(string path, bool isDirectory)
        => !isDirectory && RealIconOnlyExtensions.Contains(Path.GetExtension(path));

    /// <summary>扩展名是否可能有缩略图（图片 / 视频 / PDF）。</summary>
    public static bool IsThumbnailCandidate(string path, bool isDirectory)
        => !isDirectory && ThumbnailExtensions.Contains(Path.GetExtension(path));

    /// <summary>UNC 路径（\\server\share 或 //server/share）。映射网络驱动器需结合驱动器类型判断。</summary>
    public static bool IsUncPath(string path)
        => path.Length >= 2 &&
           (path[0] == '\\' || path[0] == '/') &&
           (path[1] == '\\' || path[1] == '/');

    /// <summary>
    /// 网络黑名单的分组根：UNC 取 "\\server\share"，盘符路径取 "Z:"（统一小写）。
    /// </summary>
    public static string? GetNetworkRootKey(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;

        if (IsUncPath(path))
        {
            var parts = path.Replace('/', '\\').TrimStart('\\').Split('\\', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) return null;
            string root = parts.Length >= 2 ? $@"\\{parts[0]}\{parts[1]}" : $@"\\{parts[0]}";
            return root.ToLowerInvariant();
        }

        if (path.Length >= 2 && path[1] == ':' && char.IsAsciiLetter(path[0]))
            return char.ToLowerInvariant(path[0]) + ":";

        return null;
    }

    /// <summary>
    /// 真实车道优先级（越小越先）：必须真实图标的本地 exe/lnk 等 → 其他本地文件 → 网络路径最后。
    /// </summary>
    public static int GetRealLanePriority(string path, bool isDirectory, bool isNetwork)
    {
        if (isNetwork) return 2;
        return RequiresRealIcon(path, isDirectory) ? 0 : 1;
    }
}

/// <summary>
/// 慢网络根路径短期黑名单（线程安全，可注入时钟）。
/// </summary>
public sealed class NetworkPathBlacklist(
    int slowThresholdMs = IconLanePolicy.SlowNetworkThresholdMs,
    long blacklistDurationMs = IconLanePolicy.NetworkBlacklistDurationMs)
{
    private readonly ConcurrentDictionary<string, long> _blockedUntil = new(StringComparer.OrdinalIgnoreCase);

    public bool IsBlocked(string rootKey, long nowMs)
    {
        if (!_blockedUntil.TryGetValue(rootKey, out long until)) return false;
        if (nowMs < until) return true;
        _blockedUntil.TryRemove(rootKey, out _);
        return false;
    }

    /// <summary>上报一次真实提取耗时；超过阈值则拉黑该根路径。返回是否被拉黑。</summary>
    public bool ReportDuration(string rootKey, long elapsedMs, long nowMs)
    {
        if (elapsedMs <= slowThresholdMs) return false;
        _blockedUntil[rootKey] = nowMs + blacklistDurationMs;
        return true;
    }
}
