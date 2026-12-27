using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using DeskCorral.Models;
using DeskCorral.Native;

namespace DeskCorral.Services;

/// <summary>
/// 文件夹传送门服务：枚举目标目录文件并通过 FileSystemWatcher 实时同步变更。
/// </summary>
public static class FolderPortalService
{
    private const int MaxPortalItems = 400;

    private static readonly HashSet<string> IgnoredFileNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "desktop.ini",
        "thumbs.db"
    };

    /// <summary>
    /// 扫描指定本地目录，返回过滤隐藏/系统文件后的条目列表（文件夹优先，按名称排序，上限 400 项防超大目录撑爆内存）。
    /// </summary>
    public static List<FenceItem> ScanDirectory(string? directoryPath) =>
        ScanDirectory(directoryPath, FenceSortMode.Name, descending: false, showHiddenFiles: false);

    private readonly struct PortalScanEntry(
        string name,
        string fullName,
        bool isDirectory,
        string extension,
        DateTime lastWriteUtc,
        long length)
    {
        public readonly string Name = name;
        public readonly string FullName = fullName;
        public readonly bool IsDirectory = isDirectory;
        public readonly string Extension = extension;
        public readonly DateTime LastWriteUtc = lastWriteUtc;
        public readonly long Length = length;
    }

    /// <summary>
    /// 判断指定排序模式是否依赖文件写入时间或大小；仅在需要时监听 FileSystemWatcher 的 LastWrite/Size 事件，
    /// 避免在按名称/后缀排序时被浏览器下载或构建写入的高频 Changed 事件反复触发全目录扫描。
    /// </summary>
    public static bool ShouldWatchMetadataChanges(FenceSortMode sortMode) =>
        sortMode is FenceSortMode.ModifiedDate or FenceSortMode.Size;

    /// <summary>
    /// 按指定排序维度与隐藏文件选项扫描本地目录（上限 400 项）。
    /// </summary>
    public static List<FenceItem> ScanDirectory(
        string? directoryPath,
        FenceSortMode sortMode,
        bool descending,
        bool showHiddenFiles = false) =>
        ScanDirectory(directoryPath, sortMode, descending, showHiddenFiles, CancellationToken.None);

    internal static IEnumerable<FileSystemInfo> EnumerateEntries(
        string? directoryPath, bool showHiddenFiles, CancellationToken token = default, Action? onError = null)
    {
        token.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(directoryPath)) yield break;

        IEnumerator<FileSystemInfo> iterator;
        try
        {
            iterator = new DirectoryInfo(directoryPath).EnumerateFileSystemInfos().GetEnumerator();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            System.Diagnostics.Trace.TraceWarning("目录无法打开：{0}", ex.Message);
            onError?.Invoke();
            yield break;
        }

        using (iterator)
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    if (!iterator.MoveNext()) break;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    System.Diagnostics.Trace.TraceWarning("目录枚举中断：{0}", ex.Message);
                    onError?.Invoke();
                    break;
                }
                var info = iterator.Current;
                try
                {
                    if (ShouldIgnore(info, showHiddenFiles)) continue;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    System.Diagnostics.Trace.TraceWarning("无法读取目录项属性：{0}", ex.Message);
                    onError?.Invoke();
                    continue;
                }
                yield return info;
            }
        }
    }

    public static List<FenceItem> ScanDirectory(
        string? directoryPath, FenceSortMode sortMode, bool descending, bool showHiddenFiles, CancellationToken token)
    {
        var effectiveMode = sortMode == FenceSortMode.Manual ? FenceSortMode.Name : sortMode;
        bool needModified = effectiveMode == FenceSortMode.ModifiedDate;
        bool needExtension = effectiveMode == FenceSortMode.Extension;
        bool needSize = effectiveMode == FenceSortMode.Size;

        // 堆顶始终是显示顺序中最靠后的候选；降序也不能直接截断文件系统的枚举顺序。
        var compare = CreateComparison(effectiveMode, descending);
        var entries = new PriorityQueue<byte, PortalScanEntry>(
            Comparer<PortalScanEntry>.Create((a, b) => compare(b, a)));
        foreach (var info in EnumerateEntries(directoryPath, showHiddenFiles, token))
        {
            bool isDir = info is DirectoryInfo;
            var entry = new PortalScanEntry(
                info.Name, info.FullName, isDir,
                needExtension && !isDir ? info.Extension : string.Empty,
                needModified ? SafeLastWriteUtc(info) : default,
                needSize ? SafeFileLength(info) : 0);
            if (entries.Count < MaxPortalItems)
                entries.Enqueue(0, entry);
            else
                entries.EnqueueDequeue(0, entry);
        }

        var result = new List<FenceItem>(entries.Count);
        while (entries.TryDequeue(out _, out var entry))
        {
            token.ThrowIfCancellationRequested();
            result.Add(new FenceItem
            {
                Id = entry.FullName,
                DisplayName = GetFriendlyDisplayName(entry.Name, entry.IsDirectory),
                TargetPath = entry.FullName,
                IsDirectory = entry.IsDirectory
            });
        }

        result.Reverse();
        return result;
    }

    private static Comparison<PortalScanEntry> CreateComparison(
        FenceSortMode effectiveMode,
        bool descending)
    {
        var nameComparer = StringComparer.CurrentCultureIgnoreCase;
        var extComparer = StringComparer.OrdinalIgnoreCase;

        return (a, b) =>
        {
            // 始终文件夹优先分组，组内按选定维度排序
            if (a.IsDirectory != b.IsDirectory)
                return a.IsDirectory ? -1 : 1;

            int cmp;
            switch (effectiveMode)
            {
                case FenceSortMode.ModifiedDate:
                    cmp = descending
                        ? b.LastWriteUtc.CompareTo(a.LastWriteUtc)
                        : a.LastWriteUtc.CompareTo(b.LastWriteUtc);
                    return cmp != 0 ? cmp : nameComparer.Compare(a.Name, b.Name);

                case FenceSortMode.Extension:
                    cmp = descending
                        ? extComparer.Compare(b.Extension, a.Extension)
                        : extComparer.Compare(a.Extension, b.Extension);
                    if (cmp != 0) return cmp;
                    return descending
                        ? nameComparer.Compare(b.Name, a.Name)
                        : nameComparer.Compare(a.Name, b.Name);

                case FenceSortMode.Size:
                    cmp = descending
                        ? b.Length.CompareTo(a.Length)
                        : a.Length.CompareTo(b.Length);
                    return cmp != 0 ? cmp : nameComparer.Compare(a.Name, b.Name);

                default:
                    return descending
                        ? nameComparer.Compare(b.Name, a.Name)
                        : nameComparer.Compare(a.Name, b.Name);
            }
        };
    }

    private static DateTime SafeLastWriteUtc(FileSystemInfo info)
    {
        try { return info.LastWriteTimeUtc; }
        catch { return DateTime.MinValue; }
    }

    private static long SafeFileLength(FileSystemInfo info)
    {
        if (info is not FileInfo fi) return 0;
        try { return fi.Length; }
        catch { return 0; }
    }

    public static string GetFriendlyDisplayName(string fileName, bool isDirectory)
    {
        if (isDirectory) return fileName;
        string ext = Path.GetExtension(fileName);
        // 快捷方式(.lnk / .url)隐藏后缀，符合 Windows 桌面习惯
        if (ext.Equals(".lnk", StringComparison.OrdinalIgnoreCase) ||
            ext.Equals(".url", StringComparison.OrdinalIgnoreCase))
        {
            return Path.GetFileNameWithoutExtension(fileName);
        }
        return fileName;
    }

    internal static bool ShouldIgnore(FileSystemInfo info, bool showHiddenFiles)
    {
        if (IgnoredFileNames.Contains(info.Name)) return true;
        var attrs = info.Attributes;
        if ((attrs & FileAttributes.System) != 0)
            return true;
        if (!showHiddenFiles && (attrs & FileAttributes.Hidden) != 0)
            return true;
        return false;
    }

    /// <summary>
    /// 尝试解析 .lnk 快捷方式指向的本地文件夹路径（非交互只读，不触发 Windows 搜索/弹窗；远程 UNC 路径安全跳过以免卡顿）。
    /// </summary>
    public static bool TryResolveDirectoryShortcut(string? filePath, out string resolvedDirectory)
    {
        resolvedDirectory = string.Empty;
        if (string.IsNullOrWhiteSpace(filePath) ||
            !filePath.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ||
            IconLanePolicy.IsUncPath(filePath) ||
            !File.Exists(filePath))
        {
            return false;
        }

        object? linkObj = null;
        try
        {
            linkObj = Activator.CreateInstance(Type.GetTypeFromCLSID(ClsidShellLink)!);
            if (linkObj is not IShellLinkW link || linkObj is not IPersistFile persistFile)
                return false;

            const int stgmRead = 0;
            persistFile.Load(filePath, stgmRead);

            var sb = new StringBuilder(1024);
            const uint slgpRawPath = 0x4;
            link.GetPath(sb, sb.Capacity, IntPtr.Zero, slgpRawPath);
            string rawTarget = sb.ToString().Trim();
            if (string.IsNullOrEmpty(rawTarget))
            {
                link.GetPath(sb, sb.Capacity, IntPtr.Zero, 0);
                rawTarget = sb.ToString().Trim();
            }

            if (string.IsNullOrEmpty(rawTarget))
                return false;

            string expanded = Environment.ExpandEnvironmentVariables(rawTarget);
            if (IconLanePolicy.IsUncPath(expanded))
                return false;

            if (Directory.Exists(expanded))
            {
                resolvedDirectory = expanded;
                return true;
            }
        }
        catch
        {
            // 非法/损坏 .lnk 静默回退走系统 Shell 打开
        }
        finally
        {
            if (linkObj != null && Marshal.IsComObject(linkObj))
            {
                try { Marshal.FinalReleaseComObject(linkObj); } catch { /* ignore */ }
            }
        }

        return false;
    }

    private static readonly Guid ClsidShellLink = new("00021401-0000-0000-C000-000000000046");

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cch, IntPtr pfd, uint fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cch);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cch);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cch);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out short pwHotkey);
        void SetHotkey(short wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cch, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
        void Resolve(IntPtr hwnd, uint fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }

    /// <summary>
    /// 创建一个带防抖(250ms)的目录监听器。
    /// 当 watchMetadataChanges 为 false 时仅监听文件名/目录名增删重命名，避免高频内容写入引发多余重扫。
    /// </summary>
    public static IDisposable? WatchDirectory(string? directoryPath, Action onChanged, bool watchMetadataChanges = true)
    {
        if (string.IsNullOrWhiteSpace(directoryPath) || !Directory.Exists(directoryPath))
            return null;

        try
        {
            return new DebouncedDirectoryWatcher(directoryPath, onChanged, watchMetadataChanges);
        }
        catch
        {
            return null;
        }
    }

    private sealed class DebouncedDirectoryWatcher : IDisposable
    {
        private readonly FileSystemWatcher _watcher;
        private readonly System.Threading.Timer _timer;
        private readonly Action _onChanged;
        private bool _disposed;

        public DebouncedDirectoryWatcher(string path, Action onChanged, bool watchMetadataChanges)
        {
            _onChanged = onChanged;
            _timer = new System.Threading.Timer(_ =>
            {
                if (!_disposed) _onChanged();
            }, null, Timeout.Infinite, Timeout.Infinite);

            var filter = NotifyFilters.FileName | NotifyFilters.DirectoryName;
            if (watchMetadataChanges)
            {
                filter |= NotifyFilters.LastWrite | NotifyFilters.Size;
            }

            _watcher = new FileSystemWatcher(path)
            {
                IncludeSubdirectories = false,
                NotifyFilter = filter,
                EnableRaisingEvents = true
            };

            _watcher.Created += Trigger;
            _watcher.Deleted += Trigger;
            _watcher.Renamed += Trigger;
            if (watchMetadataChanges)
            {
                _watcher.Changed += Trigger;
            }
        }

        private void Trigger(object sender, FileSystemEventArgs e)
        {
            if (_disposed) return;
            _timer.Change(250, Timeout.Infinite);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _watcher.EnableRaisingEvents = false;
            _watcher.Dispose();
            _timer.Dispose();
        }
    }
}
