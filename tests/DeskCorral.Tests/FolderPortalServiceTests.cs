using System.IO;
using DeskCorral.Services;

namespace DeskCorral.Tests;

public sealed class FolderPortalServiceTests : IDisposable
{
    private readonly string _tempDir;

    public FolderPortalServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "DeskCorralPortalTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public void ScanDirectory_OrdersDirectoriesFirst_StripsLnkExtension_AndSkipsHiddenFiles()
    {
        Directory.CreateDirectory(Path.Combine(_tempDir, "ZFolder"));
        File.WriteAllText(Path.Combine(_tempDir, "Alpha.txt"), "a");
        File.WriteAllText(Path.Combine(_tempDir, "Chrome.lnk"), "shortcut");
        File.WriteAllText(Path.Combine(_tempDir, "desktop.ini"), "ignored");

        string hiddenFile = Path.Combine(_tempDir, "secret.tmp");
        File.WriteAllText(hiddenFile, "hidden");
        File.SetAttributes(hiddenFile, FileAttributes.Hidden);

        var items = FolderPortalService.ScanDirectory(_tempDir);

        Assert.Equal(3, items.Count);
        Assert.True(items[0].IsDirectory);
        Assert.Equal("ZFolder", items[0].DisplayName);
        Assert.Equal("Alpha.txt", items[1].DisplayName);
        Assert.Equal("Chrome", items[2].DisplayName);
    }

    [Fact]
    public void ScanDirectory_SupportsHiddenFileToggleAndCustomSortModes()
    {
        string small = Path.Combine(_tempDir, "small.txt");
        string large = Path.Combine(_tempDir, "large.zip");
        string hidden = Path.Combine(_tempDir, ".env");
        File.WriteAllText(small, "1");
        File.WriteAllText(large, new string('a', 1024));
        File.WriteAllText(hidden, "SECRET=1");
        File.SetAttributes(hidden, FileAttributes.Hidden);
        File.WriteAllText(Path.Combine(_tempDir, "thumbs.db"), "ignored");

        var withHiddenBySizeDesc = FolderPortalService.ScanDirectory(
            _tempDir,
            Models.FenceSortMode.Size,
            descending: true,
            showHiddenFiles: true);

        Assert.Equal(3, withHiddenBySizeDesc.Count);
        Assert.Equal("large.zip", withHiddenBySizeDesc[0].DisplayName);
        Assert.Contains(withHiddenBySizeDesc, i => i.DisplayName == ".env");
        Assert.DoesNotContain(withHiddenBySizeDesc, i => i.DisplayName.Equals("thumbs.db", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData(Models.FenceSortMode.Manual, false)]
    [InlineData(Models.FenceSortMode.Name, false)]
    [InlineData(Models.FenceSortMode.Extension, false)]
    [InlineData(Models.FenceSortMode.ModifiedDate, true)]
    [InlineData(Models.FenceSortMode.Size, true)]
    public void ShouldWatchMetadataChanges_OnlyEnabledForMetadataDependentSortModes(
        Models.FenceSortMode sortMode,
        bool expected)
    {
        Assert.Equal(expected, FolderPortalService.ShouldWatchMetadataChanges(sortMode));
    }

    [Fact]
    public void ScanDirectory_SinglePassSort_SupportsModifiedDateAndExtensionWithDirectoriesFirst()
    {
        string subDir = Path.Combine(_tempDir, "DirA");
        Directory.CreateDirectory(subDir);

        string olderZip = Path.Combine(_tempDir, "beta.zip");
        string newerDoc = Path.Combine(_tempDir, "alpha.doc");
        File.WriteAllText(olderZip, "zip");
        File.WriteAllText(newerDoc, "doc");
        File.SetLastWriteTimeUtc(olderZip, new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        File.SetLastWriteTimeUtc(newerDoc, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));

        var byDateDesc = FolderPortalService.ScanDirectory(_tempDir, Models.FenceSortMode.ModifiedDate, descending: true);
        Assert.Equal(["DirA", "alpha.doc", "beta.zip"], byDateDesc.Select(i => i.DisplayName).ToArray());

        var byDateAsc = FolderPortalService.ScanDirectory(_tempDir, Models.FenceSortMode.ModifiedDate, descending: false);
        Assert.Equal(["DirA", "beta.zip", "alpha.doc"], byDateAsc.Select(i => i.DisplayName).ToArray());

        var byExtDesc = FolderPortalService.ScanDirectory(_tempDir, Models.FenceSortMode.Extension, descending: true);
        Assert.Equal(["DirA", "beta.zip", "alpha.doc"], byExtDesc.Select(i => i.DisplayName).ToArray());
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }
}
