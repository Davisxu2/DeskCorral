using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DeskCorral.Native;

/// <summary>
/// 两段式图标加载（M4）：
/// - 类型车道：独立后台 STA 线程，仅凭扩展名（SHGFI_USEFILEATTRIBUTES，零磁盘/网络访问）给出类型图标，按扩展名 LRU 缓存；
/// - 真实车道：既有后台 STA 队列提取真实图标或本地缩略图（IShellItemImageFactory），慢网络根路径 5 分钟黑名单。
/// </summary>
public static partial class ShellIconHelper
{
    private const int MaxTypeIndexEntries = 256;
    private const int MaxThumbnailEntries = 96;
    private const int ThumbnailPixels = 96;

    private const uint SIIGBF_BIGGERSIZEOK = 0x00000001;
    private const uint SIIGBF_THUMBNAILONLY = 0x00000008;

    private static readonly ConcurrentDictionary<string, CachedPathEntry> TypeKeyToSysIndex = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, CachedThumbnailEntry> ThumbnailByPath = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<char, DriveType> DriveTypeCache = new();
    private static readonly NetworkPathBlacklist NetworkBlacklist = new();
    private static readonly ConcurrentDictionary<string, byte> NoThumbnailPaths = new(StringComparer.OrdinalIgnoreCase);
    private const int MaxNoThumbnailEntries = 1024;

    private sealed class CachedThumbnailEntry(ImageSource image, long stamp)
    {
        public ImageSource Image { get; } = image;
        public long LastUsedStamp = stamp;
    }

    private readonly record struct TypeIconRequest(
        string Path,
        bool IsDirectory,
        int RequestedPixels,
        CancellationToken CancellationToken,
        TaskCompletionSource<ImageSource?> Completion);

    private static readonly BlockingCollection<TypeIconRequest> TypeQueue = new();
    private static readonly Lazy<Thread> TypeWorker = new(() =>
    {
        var thread = new Thread(RunTypeWorkerLoop)
        {
            Name = "DeskCorral.ShellTypeIconSTA",
            IsBackground = true
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return thread;
    });

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeSize
    {
        public int cx;
        public int cy;
    }

    [ComImport]
    [Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig]
        int GetImage(NativeSize size, uint flags, out IntPtr phbm);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    private static extern int SHCreateItemFromParsingName(
        string pszPath, IntPtr pbc, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory ppv);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr hObject);

    [DllImport("gdi32.dll", EntryPoint = "GetObjectW")]
    private static extern int GetObject(IntPtr hgdiobj, int cbBuffer, out DIBSECTION lpvObject);

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAP
    {
        public int bmType;
        public int bmWidth;
        public int bmHeight;
        public int bmWidthBytes;
        public ushort bmPlanes;
        public ushort bmBitsPixel;
        public IntPtr bmBits;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DIBSECTION
    {
        public BITMAP dsBm;
        public BITMAPINFOHEADER dsBmih;
        public uint dsBitfields0;
        public uint dsBitfields1;
        public uint dsBitfields2;
        public IntPtr dshSection;
        public uint dsOffset;
    }

    // ───────────────────────────── 类型车道 ─────────────────────────────

    /// <summary>O(1) 查询扩展名类型图标缓存（零 COM / 零磁盘）。</summary>
    public static bool TryGetCachedTypeIcon(string path, bool isDirectory, int requestedPixels, out ImageSource? icon)
    {
        icon = null;
        if (string.IsNullOrWhiteSpace(path)) return false;

        string typeKey = IconLanePolicy.GetTypeKey(path, isDirectory);
        if (TypeKeyToSysIndex.TryGetValue(typeKey, out var typeEntry) &&
            IconBySysIndex.TryGetValue(new IconCacheKey(typeEntry.SysIndex, requestedPixels > 48), out var iconEntry))
        {
            long stamp = Interlocked.Increment(ref _accessClock);
            Volatile.Write(ref typeEntry.LastUsedStamp, stamp);
            Volatile.Write(ref iconEntry.LastUsedStamp, stamp);
            icon = iconEntry.Icon;
            return true;
        }
        return false;
    }

    /// <summary>在类型车道（独立 STA 线程）仅凭扩展名解析类型图标，通常数毫秒内完成。</summary>
    public static Task<ImageSource?> GetTypeIconAsync(
        string path,
        bool isDirectory,
        int requestedPixels,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(path))
            return Task.FromResult<ImageSource?>(null);
        if (TryGetCachedTypeIcon(path, isDirectory, requestedPixels, out var cached))
            return Task.FromResult(cached);
        if (cancellationToken.IsCancellationRequested)
            return Task.FromCanceled<ImageSource?>(cancellationToken);

        _ = TypeWorker.Value;
        var tcs = new TaskCompletionSource<ImageSource?>(TaskCreationOptions.RunContinuationsAsynchronously);
        TypeQueue.Add(new TypeIconRequest(path, isDirectory, requestedPixels, cancellationToken, tcs));
        return tcs.Task;
    }

    private static void RunTypeWorkerLoop()
    {
        foreach (var req in TypeQueue.GetConsumingEnumerable())
        {
            if (req.CancellationToken.IsCancellationRequested)
            {
                req.Completion.TrySetCanceled(req.CancellationToken);
                continue;
            }

            try
            {
                req.Completion.TrySetResult(GetTypeIconCore(req.Path, req.IsDirectory, req.RequestedPixels));
            }
            catch
            {
                req.Completion.TrySetResult(null);
            }
        }
    }

    private static ImageSource? GetTypeIconCore(string path, bool isDirectory, int requestedPixels)
    {
        if (TryGetCachedTypeIcon(path, isDirectory, requestedPixels, out var cached))
            return cached;

        string typeKey = IconLanePolicy.GetTypeKey(path, isDirectory);
        // 仅传入“伪文件名 + 属性”，Shell 不会触碰磁盘或网络
        string probeName = isDirectory ? "folder" : "file" + (typeKey.StartsWith('<') ? string.Empty : typeKey);
        uint attrs = isDirectory ? FILE_ATTRIBUTE_DIRECTORY : FILE_ATTRIBUTE_NORMAL;
        IntPtr handle = SHGetFileInfo(probeName, attrs, out var shfi, (uint)Marshal.SizeOf<SHFILEINFO>(),
            SHGFI_SYSICONINDEX | SHGFI_USEFILEATTRIBUTES);
        if (handle == IntPtr.Zero) return null;

        var icon = ResolveIconBySysIndex(shfi.iIcon, requestedPixels > 48, reuseThreadImageList: true);
        if (icon != null)
        {
            if (TypeKeyToSysIndex.Count >= MaxTypeIndexEntries)
                EvictOldest(TypeKeyToSysIndex, MaxTypeIndexEntries / 4, e => Volatile.Read(ref e.LastUsedStamp));
            TypeKeyToSysIndex[typeKey] = new CachedPathEntry(shfi.iIcon, Interlocked.Increment(ref _accessClock));
        }
        return icon;
    }

    // ───────────────────────────── 真实车道 ─────────────────────────────

    /// <summary>路径是否位于网络位置（UNC 或映射的网络驱动器）。</summary>
    public static bool IsNetworkPath(string path)
    {
        if (IconLanePolicy.IsUncPath(path)) return true;
        return TryGetDriveType(path, out var type) && type == DriveType.Network;
    }

    private static bool IsLocalFixedPath(string path)
        => !IconLanePolicy.IsUncPath(path) && TryGetDriveType(path, out var type) && type == DriveType.Fixed;

    private static bool TryGetDriveType(string path, out DriveType type)
    {
        type = DriveType.Unknown;
        if (path.Length < 2 || path[1] != ':' || !char.IsAsciiLetter(path[0])) return false;
        char letter = char.ToUpperInvariant(path[0]);
        type = DriveTypeCache.GetOrAdd(letter, static l =>
        {
            try { return new DriveInfo(l.ToString()).DriveType; }
            catch { return DriveType.Unknown; }
        });
        return true;
    }

    /// <summary>本机固定磁盘上的图片/视频/PDF，且此前未确认“无缩略图”。</summary>
    public static bool IsThumbnailEligible(string path, bool isDirectory)
        => IconLanePolicy.IsThumbnailCandidate(path, isDirectory) &&
           !NoThumbnailPaths.ContainsKey(path) &&
           IsLocalFixedPath(path);

    /// <summary>缩略图缓存查询（仅内存）。</summary>
    public static bool TryGetCachedThumbnail(string path, out ImageSource? image)
    {
        image = null;
        if (string.IsNullOrWhiteSpace(path)) return false;
        if (ThumbnailByPath.TryGetValue(path, out var entry))
        {
            Volatile.Write(ref entry.LastUsedStamp, Interlocked.Increment(ref _accessClock));
            image = entry.Image;
            return true;
        }
        return false;
    }

    /// <summary>
    /// 真实车道单条处理：网络根路径在黑名单内直接放弃（保留类型图标）；耗时超阈值自动拉黑；本地图片/视频/PDF 优先缩略图。
    /// </summary>
    private static ImageSource? LoadRealIconOnLane(IconLoadRequest req)
    {
        string? networkRoot = IsNetworkPath(req.Path) ? IconLanePolicy.GetNetworkRootKey(req.Path) : null;
        long nowMs = Environment.TickCount64;
        if (networkRoot != null && NetworkBlacklist.IsBlocked(networkRoot, nowMs))
            return null;

        var sw = Stopwatch.StartNew();
        try
        {
            if (req.AllowThumbnail && networkRoot == null && IsThumbnailEligible(req.Path, req.IsDirectory))
            {
                if (TryGetCachedThumbnail(req.Path, out var cachedThumb))
                    return cachedThumb;
                var thumb = TryCreateThumbnail(req.Path);
                if (thumb != null)
                {
                    if (ThumbnailByPath.Count >= MaxThumbnailEntries)
                        EvictOldest(ThumbnailByPath, MaxThumbnailEntries / 4, e => Volatile.Read(ref e.LastUsedStamp));
                    ThumbnailByPath[req.Path] = new CachedThumbnailEntry(thumb, Interlocked.Increment(ref _accessClock));
                    return thumb;
                }

                // 记住“无缩略图”，后续刷新直接走图标缓存
                if (NoThumbnailPaths.Count >= MaxNoThumbnailEntries) NoThumbnailPaths.Clear();
                NoThumbnailPaths[req.Path] = 0;
            }

            return GetIconCore(req.Path, req.IsDirectory, req.RequestedPixels, reuseThreadImageList: true);
        }
        finally
        {
            if (networkRoot != null)
            {
                NetworkBlacklist.ReportDuration(networkRoot, sw.ElapsedMilliseconds, Environment.TickCount64);
            }
        }
    }

    /// <summary>
    /// 仅取系统缩略图缓存/提供程序生成的缩略图（SIIGBF_THUMBNAILONLY），没有缩略图时返回 null 由图标兜底。
    /// </summary>
    private static BitmapSource? TryCreateThumbnail(string path)
    {
        IShellItemImageFactory? factory = null;
        IntPtr hbmp = IntPtr.Zero;
        try
        {
            var iid = typeof(IShellItemImageFactory).GUID;
            if (SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out factory) != 0 || factory == null)
                return null;

            var size = new NativeSize { cx = ThumbnailPixels, cy = ThumbnailPixels };
            if (factory.GetImage(size, SIIGBF_THUMBNAILONLY | SIIGBF_BIGGERSIZEOK, out hbmp) != 0 || hbmp == IntPtr.Zero)
                return null;

            var bmp = ConvertDibSection(hbmp);
            return bmp == null ? null : DownscaleAndFreeze(bmp, ThumbnailPixels);
        }
        catch
        {
            return null;
        }
        finally
        {
            if (hbmp != IntPtr.Zero) DeleteObject(hbmp);
            if (factory != null) Marshal.ReleaseComObject(factory);
        }
    }

    /// <summary>
    /// 将 32bpp DIB Section 转为 WPF 位图：处理自下而上行序；Alpha 全 0（如 JPEG）时按不透明处理，避免整张透明。
    /// </summary>
    private static BitmapSource? ConvertDibSection(IntPtr hbmp)
    {
        if (GetObject(hbmp, Marshal.SizeOf<DIBSECTION>(), out var dib) == 0)
            return null;

        var bm = dib.dsBm;
        if (bm.bmBits == IntPtr.Zero || bm.bmBitsPixel != 32 || bm.bmWidth <= 0 || bm.bmHeight == 0)
            return null;

        int width = bm.bmWidth;
        int height = Math.Abs(bm.bmHeight);
        int stride = width * 4;
        bool bottomUp = dib.dsBmih.biHeight > 0;

        var pixels = new byte[stride * height];
        for (int y = 0; y < height; y++)
        {
            int srcRow = bottomUp ? height - 1 - y : y;
            Marshal.Copy(bm.bmBits + srcRow * bm.bmWidthBytes, pixels, y * stride, stride);
        }

        bool hasAlpha = false;
        for (int i = 3; i < pixels.Length; i += 4)
        {
            if (pixels[i] != 0) { hasAlpha = true; break; }
        }

        var format = hasAlpha ? PixelFormats.Pbgra32 : PixelFormats.Bgr32;
        var source = BitmapSource.Create(width, height, 96, 96, format, null, pixels, stride);
        source.Freeze();
        return source;
    }

    private static void EvictOldest<TValue>(
        ConcurrentDictionary<string, TValue> map,
        int removeCount,
        Func<TValue, long> stampOf)
    {
        var raw = map.ToArray();
        var snapshot = new (string Key, long Stamp)[raw.Length];
        for (int i = 0; i < raw.Length; i++)
        {
            snapshot[i] = (raw[i].Key, stampOf(raw[i].Value));
        }
        Array.Sort(snapshot, static (a, b) => a.Stamp.CompareTo(b.Stamp));
        int limit = Math.Min(removeCount, snapshot.Length);
        for (int i = 0; i < limit; i++)
        {
            map.TryRemove(snapshot[i].Key, out _);
        }
    }
}
