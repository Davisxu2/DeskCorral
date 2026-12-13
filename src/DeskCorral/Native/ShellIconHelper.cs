using System.Buffers;
using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DeskCorral.Native;

/// <summary>
/// 提取高清 Windows 系统文件/文件夹图标（支持 48x48 SHIL_EXTRALARGE 与高分屏 256x256 SHIL_JUMBO）。
/// 按系统图像列表索引 (shfi.iIcon, isJumbo) 去重共享，提供专用后台 STA 线程异步加载以避免阻塞 UI 线程，
/// 并使用局部 LRU 淘汰与 ArrayPool 缓冲区复用降低常驻内存与 GC 压力。
/// </summary>
public static partial class ShellIconHelper
{
    private const uint SHGFI_ICON = 0x000000100;
    private const uint SHGFI_LARGEICON = 0x000000000;
    private const uint SHGFI_SYSICONINDEX = 0x000004000;
    private const uint SHGFI_USEFILEATTRIBUTES = 0x000000010;
    private const uint FILE_ATTRIBUTE_DIRECTORY = 0x00000010;
    private const uint FILE_ATTRIBUTE_NORMAL = 0x00000080;

    private const int SHIL_EXTRALARGE = 0x2; // 48x48 高清图标
    private const int SHIL_JUMBO = 0x4;      // 256x256 超清图标（适配高分屏大图标）
    private const int ILD_TRANSPARENT = 0x00000001;
    private const int MaxJumboCachedPixels = 128; // 缩放到 128x128 后冻结缓存（单张 ~64KB，内存直降 75%）
    private const int MaxIconCacheEntries = 192;
    private const int MaxPathIndexEntries = 1024;

    private static readonly Guid IID_IImageList = new("46EB5926-582E-4017-9FDF-E8998DAA0950");

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEINFO
    {
        public IntPtr hIcon;
        public int iIcon;
        public uint dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
        public string szTypeName;
    }

    [ComImport]
    [Guid("46EB5926-582E-4017-9FDF-E8998DAA0950")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IImageList
    {
        int Add(IntPtr hbmImage, IntPtr hbmMask, ref int pi);
        int ReplaceIcon(int i, IntPtr hicon, ref int pi);
        int SetOverlayImage(int iImage, int iOverlay);
        int Replace(int i, IntPtr hbmImage, IntPtr hbmMask);
        int AddMasked(IntPtr hbmImage, int crMask, ref int pi);
        int Draw(IntPtr pimldp);
        int Remove(int i);
        int GetIcon(int i, int flags, ref IntPtr picon);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SHGetFileInfo(
        string pszPath, uint dwFileAttributes, out SHFILEINFO psfi, uint cbFileInfo, uint uFlags);

    [DllImport("shell32.dll", EntryPoint = "#727")]
    private static extern int SHGetImageList(int iImageList, ref Guid riid, out IImageList ppv);

    private readonly record struct IconCacheKey(int SysIndex, bool UseJumbo);

    private sealed class CachedIconEntry(ImageSource icon, long stamp)
    {
        public ImageSource Icon { get; } = icon;
        public long LastUsedStamp = stamp;
    }

    private sealed class CachedPathEntry(int sysIndex, long stamp)
    {
        public int SysIndex { get; } = sysIndex;
        public long LastUsedStamp = stamp;
    }

    private readonly record struct IconLoadRequest(
        string Path,
        bool IsDirectory,
        int RequestedPixels,
        bool AllowThumbnail,
        CancellationToken CancellationToken,
        TaskCompletionSource<ImageSource?> Completion);

    // 按 (系统图标索引, 是否超清) 共享冻结位图
    private static readonly ConcurrentDictionary<IconCacheKey, CachedIconEntry> IconBySysIndex = new();
    private static readonly ConcurrentDictionary<string, CachedPathEntry> PathToSysIndex = new(StringComparer.OrdinalIgnoreCase);
    private static long _accessClock;

    // 线程局部复用 IImageList COM 句柄，仅在 STA 线程上缓存以避免重复 COM 查询与释放
    [ThreadStatic]
    private static IImageList? t_xlImageList;
    [ThreadStatic]
    private static IImageList? t_jumboImageList;

    // 专用后台 STA 线程队列（Shell 扩展与 .lnk 图标提取要求 STA 套间）
    private static readonly BlockingCollection<IconLoadRequest> StaQueue = new();
    private static readonly Lazy<Thread> StaWorker = new(() =>
    {
        var thread = new Thread(RunStaWorkerLoop)
        {
            Name = "DeskCorral.ShellIconSTA",
            IsBackground = true
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return thread;
    });

    private static void RunStaWorkerLoop()
    {
        foreach (var req in StaQueue.GetConsumingEnumerable())
        {
            if (req.CancellationToken.IsCancellationRequested)
            {
                req.Completion.TrySetCanceled(req.CancellationToken);
                continue;
            }

            try
            {
                req.Completion.TrySetResult(LoadRealIconOnLane(req));
            }
            catch
            {
                req.Completion.TrySetResult(null);
            }
        }
    }

    /// <summary>
    /// O(1) 纯内存缓存查询（零磁盘 IO / 零 COM 调用），命中时 UI 线程可直接首帧无闪烁渲染。
    /// </summary>
    public static bool TryGetCachedIcon(string path, bool isDirectory, int requestedPixels, out ImageSource? icon)
    {
        icon = null;
        if (string.IsNullOrWhiteSpace(path)) return false;

        bool preferJumbo = requestedPixels > 48;
        string pathKey = BuildPathKey(path, isDirectory);

        if (PathToSysIndex.TryGetValue(pathKey, out var pathEntry) &&
            IconBySysIndex.TryGetValue(new IconCacheKey(pathEntry.SysIndex, preferJumbo), out var iconEntry))
        {
            long stamp = Interlocked.Increment(ref _accessClock);
            Volatile.Write(ref pathEntry.LastUsedStamp, stamp);
            Volatile.Write(ref iconEntry.LastUsedStamp, stamp);
            icon = iconEntry.Icon;
            return true;
        }

        return false;
    }

    /// <summary>
    /// 异步提取系统图标：命中缓存时直接同步返回已完成任务；未命中则交由专用后台 STA 线程提取并冻结，不阻塞 UI 线程。
    /// </summary>
    public static Task<ImageSource?> GetIconAsync(
        string path,
        bool isDirectory,
        int requestedPixels,
        CancellationToken cancellationToken = default,
        bool allowThumbnail = false)
    {
        if (string.IsNullOrWhiteSpace(path))
            return Task.FromResult<ImageSource?>(null);

        if (allowThumbnail && TryGetCachedThumbnail(path, out var cachedThumb))
            return Task.FromResult<ImageSource?>(cachedThumb);

        if (TryGetCachedIcon(path, isDirectory, requestedPixels, out var cached) &&
            !(allowThumbnail && IsThumbnailEligible(path, isDirectory)))
            return Task.FromResult(cached);

        if (cancellationToken.IsCancellationRequested)
            return Task.FromCanceled<ImageSource?>(cancellationToken);

        _ = StaWorker.Value;
        var tcs = new TaskCompletionSource<ImageSource?>(TaskCreationOptions.RunContinuationsAsynchronously);
        StaQueue.Add(new IconLoadRequest(path, isDirectory, requestedPixels, allowThumbnail, cancellationToken, tcs));
        return tcs.Task;
    }

    /// <summary>
    /// 获取目标路径对应的高清 WPF ImageSource 图标（默认 48px 档位）。
    /// </summary>
    public static ImageSource? GetIcon(string path, bool isDirectory) =>
        GetIcon(path, isDirectory, requestedPixels: 48);

    /// <summary>
    /// 获取目标路径对应的高清 WPF ImageSource 图标：物理需求 > 48px 时自动启用 SHIL_JUMBO（并校验防旧程序左上角缩略空洞）。
    /// </summary>
    public static ImageSource? GetIcon(string path, bool isDirectory, int requestedPixels) =>
        GetIconCore(path, isDirectory, requestedPixels, reuseThreadImageList: Thread.CurrentThread.GetApartmentState() == ApartmentState.STA);

    private static ImageSource? GetIconCore(string path, bool isDirectory, int requestedPixels, bool reuseThreadImageList)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;

        if (TryGetCachedIcon(path, isDirectory, requestedPixels, out var cached))
            return cached;

        bool preferJumbo = requestedPixels > 48;
        string pathKey = BuildPathKey(path, isDirectory);

        bool exists = isDirectory ? Directory.Exists(path) : File.Exists(path);
        uint attrs = isDirectory ? FILE_ATTRIBUTE_DIRECTORY : FILE_ATTRIBUTE_NORMAL;

        uint indexFlags = SHGFI_SYSICONINDEX;
        if (!exists) indexFlags |= SHGFI_USEFILEATTRIBUTES;

        IntPtr sysListHandle = SHGetFileInfo(path, attrs, out var shfi, (uint)Marshal.SizeOf<SHFILEINFO>(), indexFlags);
        if (sysListHandle != IntPtr.Zero)
        {
            int sysIndex = shfi.iIcon;
            var resolved = ResolveIconBySysIndex(sysIndex, preferJumbo, reuseThreadImageList);
            if (resolved != null)
            {
                CachePathIndex(pathKey, sysIndex);
                return resolved;
            }
        }

        // 降级使用 SHGFI_ICON | SHGFI_LARGEICON (32x32)
        uint fallbackFlags = SHGFI_ICON | SHGFI_LARGEICON;
        if (!exists) fallbackFlags |= SHGFI_USEFILEATTRIBUTES;
        SHGetFileInfo(path, attrs, out var fallbackInfo, (uint)Marshal.SizeOf<SHFILEINFO>(), fallbackFlags);
        if (fallbackInfo.hIcon == IntPtr.Zero) return null;

        var fallbackSource = ConvertAndDestroyHIcon(fallbackInfo.hIcon);
        if (fallbackSource != null && fallbackInfo.iIcon != 0)
        {
            CacheIconByIndex(new IconCacheKey(fallbackInfo.iIcon, preferJumbo), fallbackSource);
            CachePathIndex(pathKey, fallbackInfo.iIcon);
        }
        return fallbackSource;
    }

    /// <summary>
    /// 按系统图像列表索引取共享冻结位图（Jumbo 校验空洞后回退 48px），命中缓存直接返回。
    /// </summary>
    private static ImageSource? ResolveIconBySysIndex(int sysIndex, bool preferJumbo, bool reuseThreadImageList)
    {
        var key = new IconCacheKey(sysIndex, preferJumbo);
        if (IconBySysIndex.TryGetValue(key, out var existingEntry))
        {
            Volatile.Write(ref existingEntry.LastUsedStamp, Interlocked.Increment(ref _accessClock));
            return existingEntry.Icon;
        }

        BitmapSource? resolved = null;
        if (preferJumbo)
        {
            IntPtr jumboHIcon = TryGetIconByImageList(SHIL_JUMBO, sysIndex, reuseThreadImageList);
            if (jumboHIcon != IntPtr.Zero)
            {
                var jumboBmp = ConvertAndDestroyHIcon(jumboHIcon);
                if (jumboBmp != null && HasRealJumboContent(jumboBmp))
                {
                    resolved = DownscaleAndFreeze(jumboBmp, MaxJumboCachedPixels);
                }
            }
        }

        if (resolved == null)
        {
            IntPtr xlHIcon = TryGetIconByImageList(SHIL_EXTRALARGE, sysIndex, reuseThreadImageList);
            if (xlHIcon != IntPtr.Zero)
            {
                resolved = ConvertAndDestroyHIcon(xlHIcon);
            }
        }

        if (resolved != null)
        {
            CacheIconByIndex(key, resolved);
        }
        return resolved;
    }

    private static string BuildPathKey(string path, bool isDirectory) =>
        isDirectory ? "D:" + path : "F:" + path;

    private static void CachePathIndex(string pathKey, int sysIndex)
    {
        if (PathToSysIndex.Count >= MaxPathIndexEntries)
        {
            EvictOldestPathEntries(MaxPathIndexEntries / 4);
        }
        long stamp = Interlocked.Increment(ref _accessClock);
        PathToSysIndex[pathKey] = new CachedPathEntry(sysIndex, stamp);
    }

    private static void CacheIconByIndex(IconCacheKey key, ImageSource icon)
    {
        if (IconBySysIndex.Count >= MaxIconCacheEntries)
        {
            EvictOldestIconEntries(MaxIconCacheEntries / 4);
        }
        long stamp = Interlocked.Increment(ref _accessClock);
        IconBySysIndex.TryAdd(key, new CachedIconEntry(icon, stamp));
    }

    private static void EvictOldestPathEntries(int removeCount)
    {
        var raw = PathToSysIndex.ToArray();
        if (raw.Length < MaxPathIndexEntries) return;

        // 排序前先将时间戳定格为不可变快照，确保并发写入不会破坏 IntroSort 严格弱序
        var snapshot = new (string Key, long Stamp)[raw.Length];
        for (int i = 0; i < raw.Length; i++)
        {
            snapshot[i] = (raw[i].Key, Volatile.Read(ref raw[i].Value.LastUsedStamp));
        }

        Array.Sort(snapshot, static (a, b) => a.Stamp.CompareTo(b.Stamp));
        int limit = Math.Min(removeCount, snapshot.Length);
        for (int i = 0; i < limit; i++)
        {
            PathToSysIndex.TryRemove(snapshot[i].Key, out _);
        }
    }

    private static void EvictOldestIconEntries(int removeCount)
    {
        var raw = IconBySysIndex.ToArray();
        if (raw.Length < MaxIconCacheEntries) return;

        var snapshot = new (IconCacheKey Key, long Stamp)[raw.Length];
        for (int i = 0; i < raw.Length; i++)
        {
            snapshot[i] = (raw[i].Key, Volatile.Read(ref raw[i].Value.LastUsedStamp));
        }

        Array.Sort(snapshot, static (a, b) => a.Stamp.CompareTo(b.Stamp));
        int limit = Math.Min(removeCount, snapshot.Length);
        for (int i = 0; i < limit; i++)
        {
            IconBySysIndex.TryRemove(snapshot[i].Key, out _);
        }
    }

    private static BitmapSource DownscaleAndFreeze(BitmapSource source, int maxSidePixels)
    {
        int maxDim = Math.Max(source.PixelWidth, source.PixelHeight);
        if (maxDim <= maxSidePixels) return source;

        double scale = (double)maxSidePixels / maxDim;
        var scaled = new TransformedBitmap(source, new ScaleTransform(scale, scale));
        var materialized = new WriteableBitmap(scaled);
        materialized.Freeze();
        return materialized;
    }

    private static BitmapSource? ConvertAndDestroyHIcon(IntPtr hIcon)
    {
        try
        {
            var bmpSource = Imaging.CreateBitmapSourceFromHIcon(
                hIcon,
                Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());
            bmpSource.Freeze();
            return bmpSource;
        }
        finally
        {
            Win32Interop.DestroyIcon(hIcon);
        }
    }

    /// <summary>
    /// 检测 256x256 SHIL_JUMBO 位图是否为真正的高清图标：
    /// 旧程序在 Jumbo 列表中常被绘制在左上角 48x48 区域、其余 80% 透明留白，检测到则回退至 48x48 避免图标缩成一团。
    /// 直接矩形拷贝至 ArrayPool 缓冲，避免 CroppedBitmap 与 64KB 堆数组分配。
    /// </summary>
    private static bool HasRealJumboContent(BitmapSource bmp)
    {
        byte[]? rented = null;
        try
        {
            int w = bmp.PixelWidth;
            int h = bmp.PixelHeight;
            if (w < 96 || h < 96) return true;

            int sampleX = w / 2;
            int sampleY = h / 2;
            int sampleW = w - sampleX;
            int sampleH = h - sampleY;
            var sampleRect = new Int32Rect(sampleX, sampleY, sampleW, sampleH);

            int stride = sampleW * 4;
            int requiredBytes = stride * sampleH;
            rented = ArrayPool<byte>.Shared.Rent(requiredBytes);

            if (bmp.Format == PixelFormats.Bgra32 || bmp.Format == PixelFormats.Pbgra32)
            {
                bmp.CopyPixels(sampleRect, rented, stride, 0);
            }
            else
            {
                var cropped = new CroppedBitmap(bmp, sampleRect);
                var bgra = new FormatConvertedBitmap(cropped, PixelFormats.Bgra32, null, 0);
                bgra.CopyPixels(rented, stride, 0);
            }

            // 步进采样右下象限的 Alpha 通道，只要存在可见像素即判定为真高清图标
            for (int y = 0; y < sampleH; y += 4)
            {
                int rowOffset = y * stride;
                for (int x = 0; x < sampleW; x += 4)
                {
                    if (rented[rowOffset + x * 4 + 3] > 20)
                    {
                        return true;
                    }
                }
            }

            return false;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (rented != null)
            {
                ArrayPool<byte>.Shared.Return(rented);
            }
        }
    }

    private static IntPtr TryGetIconByImageList(int shilFlag, int iconIndex, bool reuseThreadImageList)
    {
        if (reuseThreadImageList)
        {
            IImageList? cachedList = shilFlag == SHIL_JUMBO ? t_jumboImageList : t_xlImageList;
            if (cachedList != null)
            {
                try
                {
                    IntPtr cachedHIcon = IntPtr.Zero;
                    int cachedHr = cachedList.GetIcon(iconIndex, ILD_TRANSPARENT, ref cachedHIcon);
                    // 系统图像列表有效时直接返回结果（即使目标索引无图标也不重复查询并泄漏旧 RCW）
                    return cachedHr == 0 ? cachedHIcon : IntPtr.Zero;
                }
                catch
                {
                    ReleaseThreadCachedImageList(shilFlag);
                }
            }
        }

        IImageList? imageList = null;
        bool keptInThreadCache = false;
        try
        {
            Guid iid = IID_IImageList;
            if (SHGetImageList(shilFlag, ref iid, out imageList) != 0 || imageList == null)
                return IntPtr.Zero;

            if (reuseThreadImageList)
            {
                ReleaseThreadCachedImageList(shilFlag);
                if (shilFlag == SHIL_JUMBO) t_jumboImageList = imageList;
                else t_xlImageList = imageList;
                keptInThreadCache = true;
            }

            IntPtr hIcon = IntPtr.Zero;
            int hr = imageList.GetIcon(iconIndex, ILD_TRANSPARENT, ref hIcon);
            return hr == 0 ? hIcon : IntPtr.Zero;
        }
        catch
        {
            if (keptInThreadCache)
            {
                ReleaseThreadCachedImageList(shilFlag);
            }
            return IntPtr.Zero;
        }
        finally
        {
            if (imageList != null && !keptInThreadCache)
            {
                Marshal.ReleaseComObject(imageList);
            }
        }
    }

    private static void ReleaseThreadCachedImageList(int shilFlag)
    {
        IImageList? old = shilFlag == SHIL_JUMBO ? t_jumboImageList : t_xlImageList;
        if (shilFlag == SHIL_JUMBO) t_jumboImageList = null;
        else t_xlImageList = null;

        if (old != null)
        {
            try
            {
                Marshal.ReleaseComObject(old);
            }
            catch
            {
                // 忽略已失效 COM 释放异常
            }
        }
    }
}
