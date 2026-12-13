using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DeskCorral.Models;
using DeskCorral.Services;

namespace DeskCorral.Tests;

public sealed class MemoAttachmentServiceTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _configDir;

    public MemoAttachmentServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "DeskCorralAttachTests_" + Guid.NewGuid().ToString("N"));
        _configDir = Path.Combine(_tempDir, "config");
        Directory.CreateDirectory(_tempDir);
        Directory.CreateDirectory(_configDir);
    }

    [Theory]
    [InlineData("../secret.png", false)]
    [InlineData(@"..\..\a.png", false)]
    [InlineData(@"C:\temp\a.png", false)]
    [InlineData("", false)]
    [InlineData("20261202_120000_ab12cd.png", true)]
    public void IsValidFileName_BlocksTraversal(string fileName, bool expected)
    {
        Assert.Equal(expected, MemoAttachment.IsValidFileName(fileName));
        if (!expected)
        {
            Assert.Null(MemoAttachmentService.GetAttachmentFullPath(_configDir, "fence1", fileName));
        }
    }

    [Fact]
    public void SaveAndDeleteAttachment_CopiesWithoutTouchingOriginalAndProducesFrozenThumbnail()
    {
        string sourceImg = Path.Combine(_tempDir, "source-pic.png");
        // 创建 800x400 有效 PNG
        var wb = new WriteableBitmap(800, 400, 96, 96, PixelFormats.Bgra32, null);
        byte[] pixels = new byte[800 * 400 * 4];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = 40;
            pixels[i + 1] = 120;
            pixels[i + 2] = 220;
            pixels[i + 3] = 255;
        }
        wb.WritePixels(new Int32Rect(0, 0, 800, 400), pixels, 800 * 4, 0);
        File.WriteAllBytes(sourceImg, MemoAttachmentService.EncodeBitmapToPngBytes(wb));

        var (added, skipped) = MemoAttachmentService.SaveImageFiles(_configDir, "memo-1", [sourceImg]);
        Assert.Empty(skipped);
        var att = Assert.Single(added);

        string? copiedPath = MemoAttachmentService.GetAttachmentFullPath(_configDir, "memo-1", att.FileName);
        Assert.NotNull(copiedPath);
        Assert.True(File.Exists(copiedPath));

        var thumb = MemoAttachmentService.LoadThumbnailSync(copiedPath!);
        Assert.NotNull(thumb);
        Assert.True(thumb!.IsFrozen);
        Assert.Equal(MemoAttachmentService.MaxThumbnailLongEdge, thumb.PixelWidth);
        Assert.Equal(120, thumb.PixelHeight); // 800x400 等比缩放至 240x120

        // 验证 LoadThumbnailSync 不会锁住文件：删除副本应成功且原图完好无损
        Assert.True(MemoAttachmentService.DeleteAttachment(_configDir, "memo-1", att.FileName));
        Assert.False(File.Exists(copiedPath));
        Assert.True(File.Exists(sourceImg));
    }

    [Fact]
    public void SaveImageFiles_SkipsOversizedFilesAbove10Mb()
    {
        string bigFile = Path.Combine(_tempDir, "too-big.png");
        using (var fs = new FileStream(bigFile, FileMode.Create, FileAccess.Write))
        {
            fs.SetLength(MemoAttachmentService.MaxImageBytes + 1024);
        }

        var (added, skipped) = MemoAttachmentService.SaveImageFiles(_configDir, "memo-1", [bigFile]);
        Assert.Empty(added);
        Assert.Single(skipped);
    }

    [Fact]
    public void EncodeBitmapToPngBytes_FixesFakeAllZeroAlphaBgra32()
    {
        // 构造 Alpha 全 0 但 RGB 有颜色的假 32bpp 图
        var wb = new WriteableBitmap(16, 16, 96, 96, PixelFormats.Bgra32, null);
        byte[] pixels = new byte[16 * 16 * 4];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = 255;     // B
            pixels[i + 1] = 100; // G
            pixels[i + 2] = 50;  // R
            pixels[i + 3] = 0;   // Fake 0 alpha
        }
        wb.WritePixels(new Int32Rect(0, 0, 16, 16), pixels, 16 * 4, 0);

        byte[] png = MemoAttachmentService.EncodeBitmapToPngBytes(wb);
        using var ms = new MemoryStream(png);
        var dec = new PngBitmapDecoder(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        var frame = dec.Frames[0];
        byte[] decoded = new byte[16 * 16 * 4];
        frame.CopyPixels(decoded, 16 * 4, 0);
        // 转成 Bgr32 或不透明编码后 Alpha 不应导致全透明丢失
        Assert.True(frame.Format == PixelFormats.Bgr32 || decoded[3] == 255);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }
}
