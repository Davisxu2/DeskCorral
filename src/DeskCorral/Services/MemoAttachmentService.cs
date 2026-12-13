using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DeskCorral.Models;

namespace DeskCorral.Services;

/// <summary>
/// 备忘录图片贴图服务：
/// 1. 无损复制拖入图片或保存剪贴板截图至 %AppData%\DeskCorral\memo-assets\&lt;FenceId&gt;\；
/// 2. 强制单轴解码缩略图（长边 &lt;= 240px）+ OnLoad + Freeze + 64 条 LRU 缓存，不锁死磁盘文件；
/// 3. 修复部分截图工具写入的假 32bpp 全零 Alpha 位图。
/// </summary>
public static class MemoAttachmentService
{
    public const int MaxImageBytes = 10 * 1024 * 1024; // 10 MB
    public const int MaxThumbnailLongEdge = 240;
    public const int MaxThumbnailCacheEntries = 64;

    private static readonly HashSet<string> SupportedImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".webp", ".bmp", ".gif"
    };

    private static readonly Lock CacheLock = new();
    private static readonly Dictionary<string, LinkedListNode<(string Key, BitmapSource Image)>> ThumbnailMap = new(StringComparer.OrdinalIgnoreCase);
    private static readonly LinkedList<(string Key, BitmapSource Image)> ThumbnailLru = new();

    public static bool IsSupportedImageFile(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            return false;
        string ext = Path.GetExtension(filePath);
        return !string.IsNullOrEmpty(ext) && SupportedImageExtensions.Contains(ext);
    }

    public static string GetFenceAssetsDirectory(string configDirectory, string fenceId)
    {
        string safeFenceId = SanitizePathSegment(fenceId);
        return Path.Combine(configDirectory, "memo-assets", safeFenceId);
    }

    public static string? GetAttachmentFullPath(string configDirectory, string fenceId, string? fileName)
    {
        if (string.IsNullOrWhiteSpace(configDirectory) || !MemoAttachment.IsValidFileName(fileName))
            return null;
        return Path.Combine(GetFenceAssetsDirectory(configDirectory, fenceId), fileName!.Trim());
    }

    /// <summary>
    /// 将本地图片文件只读复制到备忘录附件目录，返回成功创建的附件记录；绝不修改或移动用户原图。
    /// </summary>
    public static (List<MemoAttachment> Added, List<string> OversizedOrInvalid) SaveImageFiles(
        string configDirectory,
        string fenceId,
        IEnumerable<string> filePaths)
    {
        var added = new List<MemoAttachment>();
        var skipped = new List<string>();
        string dir = GetFenceAssetsDirectory(configDirectory, fenceId);

        foreach (string rawPath in filePaths)
        {
            if (string.IsNullOrWhiteSpace(rawPath) || !IsSupportedImageFile(rawPath) || !File.Exists(rawPath))
                continue;

            try
            {
                var info = new FileInfo(rawPath);
                if (info.Length <= 0 || info.Length > MaxImageBytes)
                {
                    skipped.Add(Path.GetFileName(rawPath));
                    continue;
                }

                Directory.CreateDirectory(dir);
                string ext = Path.GetExtension(rawPath).ToLowerInvariant();
                string fileName = BuildAttachmentFileName(ext);
                string destPath = Path.Combine(dir, fileName);

                using (var src = new FileStream(rawPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var dst = new FileStream(destPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    src.CopyTo(dst);
                }

                added.Add(new MemoAttachment
                {
                    FileName = fileName,
                    Caption = Path.GetFileName(rawPath)
                });
            }
            catch
            {
                skipped.Add(Path.GetFileName(rawPath));
            }
        }

        return (added, skipped);
    }

    /// <summary>
    /// 按 FileDrop → PNG 原始流 → BitmapSource 优先级从剪贴板提取图片并保存为独立副本。
    /// </summary>
    public static (List<MemoAttachment> Added, string? ErrorMessage) TrySaveFromClipboard(
        IDataObject? dataObject,
        string configDirectory,
        string fenceId)
    {
        if (dataObject == null)
            return ([], null);

        // 1. 剪贴板包含磁盘图片文件列表
        try
        {
            if (dataObject.GetDataPresent(DataFormats.FileDrop) &&
                dataObject.GetData(DataFormats.FileDrop) is string[] files)
            {
                var (added, skipped) = SaveImageFiles(configDirectory, fenceId, files);
                if (added.Count > 0 || skipped.Count > 0)
                {
                    string? err = added.Count == 0 && skipped.Count > 0
                        ? "部分图片超过 10 MB 限制或无法读取，未添加。"
                        : null;
                    return (added, err);
                }
            }
        }
        catch
        {
            // 继续尝试原始图片流
        }

        // 2. 优先读取 PNG 原始字节流（保真 Alpha 通道，零重编码分配）
        foreach (string format in new[] { "PNG", "image/png" })
        {
            try
            {
                if (!dataObject.GetDataPresent(format, autoConvert: false))
                    continue;

                object? raw = dataObject.GetData(format, autoConvert: false);
                byte[]? pngBytes = raw switch
                {
                    MemoryStream ms => ms.ToArray(),
                    Stream s => ReadStreamBounded(s, MaxImageBytes),
                    byte[] b => b,
                    _ => null
                };

                if (pngBytes == null || pngBytes.Length == 0)
                    continue;
                if (pngBytes.Length > MaxImageBytes)
                    return ([], "剪贴板图片超过 10 MB 限制。");

                if (!IsValidPngPayload(pngBytes))
                    continue;

                string dir = GetFenceAssetsDirectory(configDirectory, fenceId);
                Directory.CreateDirectory(dir);
                string fileName = BuildAttachmentFileName(".png");
                File.WriteAllBytes(Path.Combine(dir, fileName), pngBytes);
                return ([new MemoAttachment { FileName = fileName, Caption = "剪贴板截图" }], null);
            }
            catch
            {
                // 回退至 BitmapSource
            }
        }

        // 3. 回退 BitmapSource（兼容截图工具写入的 CF_DIB / Bitmap）
        try
        {
            BitmapSource? bmp = null;
            if (dataObject.GetDataPresent(DataFormats.Bitmap))
            {
                bmp = dataObject.GetData(DataFormats.Bitmap) as BitmapSource;
            }
            if (bmp == null && Clipboard.ContainsImage())
            {
                bmp = Clipboard.GetImage();
            }

            if (bmp != null && bmp.PixelWidth > 0 && bmp.PixelHeight > 0)
            {
                byte[] encoded = EncodeBitmapToPngBytes(bmp);
                if (encoded.Length > MaxImageBytes)
                    return ([], "剪贴板图片编码后超过 10 MB 限制。");

                string dir = GetFenceAssetsDirectory(configDirectory, fenceId);
                Directory.CreateDirectory(dir);
                string fileName = BuildAttachmentFileName(".png");
                File.WriteAllBytes(Path.Combine(dir, fileName), encoded);
                return ([new MemoAttachment { FileName = fileName, Caption = "剪贴板截图" }], null);
            }
        }
        catch
        {
            return ([], "剪贴板正忙或图片格式不支持，请重试。");
        }

        return ([], null);
    }

    /// <summary>
    /// 判断 DataObject 是否包含可直接粘贴的图片（不包含纯文本时优先视为纯图片粘贴）。
    /// </summary>
    public static bool ContainsPasteableImage(IDataObject? dataObject)
    {
        if (dataObject == null) return false;
        try
        {
            if (dataObject.GetDataPresent("PNG", autoConvert: false) ||
                dataObject.GetDataPresent("image/png", autoConvert: false) ||
                dataObject.GetDataPresent(DataFormats.Bitmap))
            {
                return true;
            }

            if (dataObject.GetDataPresent(DataFormats.FileDrop) &&
                dataObject.GetData(DataFormats.FileDrop) is string[] files)
            {
                return files.Any(IsSupportedImageFile);
            }
        }
        catch
        {
            // ignore clipboard inspect failure
        }
        return false;
    }

    /// <summary>
    /// 对 BitmapSource 进行假 Alpha 检测并编码为 PNG 字节数组（供单元测试与剪贴板兜底共用）。
    /// </summary>
    public static byte[] EncodeBitmapToPngBytes(BitmapSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        BitmapSource normalized = FixAllZeroAlphaIfNeeded(source);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(normalized));
        using var ms = new MemoryStream();
        encoder.Save(ms);
        return ms.ToArray();
    }

    internal static BitmapSource FixAllZeroAlphaIfNeeded(BitmapSource source)
    {
        if (source.Format != PixelFormats.Bgra32 && source.Format != PixelFormats.Pbgra32)
            return source;

        int w = source.PixelWidth;
        int h = source.PixelHeight;
        if (w <= 0 || h <= 0)
            return source;

        int stride = w * 4;
        // 仅抽样检测至多 16 行（覆盖顶部/中部/底部），避免 4K 图整帧复制
        byte[] rowBuf = new byte[stride];
        int step = Math.Max(1, h / 16);
        bool anyNonZeroAlpha = false;

        for (int y = 0; y < h; y += step)
        {
            source.CopyPixels(new Int32Rect(0, y, w, 1), rowBuf, stride, 0);
            for (int x = 3; x < stride; x += 4)
            {
                if (rowBuf[x] != 0)
                {
                    anyNonZeroAlpha = true;
                    break;
                }
            }
            if (anyNonZeroAlpha) break;
        }

        if (anyNonZeroAlpha)
            return source;

        // Alpha 全为 0 属于旧版工具写入的无 Alpha 假 32bpp 图，转为不透明 Bgr32
        var converted = new FormatConvertedBitmap(source, PixelFormats.Bgr32, null, 0);
        converted.Freeze();
        return converted;
    }

    /// <summary>
    /// 低内存冻结缩略图加载（单轴长边 &lt;= 240px + OnLoad + Freeze + 64 条有界 LRU）。
    /// 使用 FileShare.Delete 打开流后即关闭，绝不锁死磁盘文件。
    /// </summary>
    public static BitmapSource? LoadThumbnailSync(string fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath) || !File.Exists(fullPath))
            return null;

        lock (CacheLock)
        {
            if (ThumbnailMap.TryGetValue(fullPath, out var existing))
            {
                ThumbnailLru.Remove(existing);
                ThumbnailLru.AddFirst(existing);
                return existing.Value.Image;
            }
        }

        try
        {
            using var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var decoder = BitmapDecoder.Create(fs, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
            if (decoder.Frames.Count == 0)
                return null;

            int pw = decoder.Frames[0].PixelWidth;
            int ph = decoder.Frames[0].PixelHeight;
            if (pw <= 0 || ph <= 0)
                return null;

            fs.Position = 0;
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            if (pw >= ph)
            {
                if (pw > MaxThumbnailLongEdge)
                    bmp.DecodePixelWidth = MaxThumbnailLongEdge;
            }
            else
            {
                if (ph > MaxThumbnailLongEdge)
                    bmp.DecodePixelHeight = MaxThumbnailLongEdge;
            }
            bmp.StreamSource = fs;
            bmp.EndInit();
            bmp.Freeze();

            PutThumbnailCache(fullPath, bmp);
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    public static Task<BitmapSource?> LoadThumbnailAsync(string fullPath) =>
        Task.Run(() => LoadThumbnailSync(fullPath));

    public static bool DeleteAttachment(string configDirectory, string fenceId, string? fileName)
    {
        string? fullPath = GetAttachmentFullPath(configDirectory, fenceId, fileName);
        if (fullPath == null)
            return false;

        EvictThumbnailCache(fullPath);
        try
        {
            if (File.Exists(fullPath))
            {
                File.Delete(fullPath);
                return true;
            }
        }
        catch
        {
            // ignore delete failure
        }
        return false;
    }

    public static void DeleteFenceAssets(string configDirectory, string fenceId)
    {
        if (string.IsNullOrWhiteSpace(configDirectory))
            return;

        string dir = GetFenceAssetsDirectory(configDirectory, fenceId);
        try
        {
            if (!Directory.Exists(dir))
                return;

            foreach (string file in Directory.EnumerateFiles(dir))
            {
                EvictThumbnailCache(file);
            }
            Directory.Delete(dir, recursive: true);
        }
        catch
        {
            // ignore cleanup failure
        }
    }

    private static void PutThumbnailCache(string key, BitmapSource bmp)
    {
        lock (CacheLock)
        {
            if (ThumbnailMap.TryGetValue(key, out var existing))
            {
                ThumbnailLru.Remove(existing);
                existing.Value = (key, bmp);
                ThumbnailLru.AddFirst(existing);
                return;
            }

            var node = new LinkedListNode<(string Key, BitmapSource Image)>((key, bmp));
            ThumbnailLru.AddFirst(node);
            ThumbnailMap[key] = node;

            while (ThumbnailMap.Count > MaxThumbnailCacheEntries && ThumbnailLru.Last is { } oldest)
            {
                ThumbnailLru.RemoveLast();
                ThumbnailMap.Remove(oldest.Value.Key);
            }
        }
    }

    private static void EvictThumbnailCache(string key)
    {
        lock (CacheLock)
        {
            if (ThumbnailMap.TryGetValue(key, out var node))
            {
                ThumbnailLru.Remove(node);
                ThumbnailMap.Remove(key);
            }
        }
    }

    public static void ClearThumbnailCache()
    {
        lock (CacheLock)
        {
            ThumbnailLru.Clear();
            ThumbnailMap.Clear();
        }
    }

    private static bool IsValidPngPayload(byte[] bytes)
    {
        try
        {
            using var ms = new MemoryStream(bytes, writable: false);
            var dec = new PngBitmapDecoder(ms, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
            return dec.Frames.Count > 0 && dec.Frames[0].PixelWidth > 0 && dec.Frames[0].PixelHeight > 0;
        }
        catch
        {
            return false;
        }
    }

    private static byte[]? ReadStreamBounded(Stream stream, int maxBytes)
    {
        if (stream.CanSeek)
        {
            if (stream.Length > maxBytes)
                return new byte[maxBytes + 1];
            stream.Position = 0;
        }

        using var ms = new MemoryStream();
        byte[] buffer = new byte[16 * 1024];
        int total = 0;
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            total += read;
            if (total > maxBytes)
                return new byte[maxBytes + 1];
            ms.Write(buffer, 0, read);
        }
        return ms.ToArray();
    }

    private static string BuildAttachmentFileName(string ext) =>
        $"{DateTime.Now:yyyyMMdd_HHmmss}_{Guid.NewGuid().ToString("N")[..6]}{ext}";

    private static string SanitizePathSegment(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
            return "default";
        var sb = new System.Text.StringBuilder(id.Length);
        foreach (char c in id)
        {
            if (char.IsAsciiLetterOrDigit(c) || c == '-' || c == '_')
                sb.Append(c);
        }
        return sb.Length > 0 ? sb.ToString() : "default";
    }
}
