using System.IO;
using DeskCorral.Models;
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

    [Fact]
    public void DisplayLimitDoesNotTruncateSearchPreviewOrOrganization()
    {
        for (int i = 401; i > 0; i--)
            File.WriteAllText(Path.Combine(_tempDir, $"report{i:D3}.pdf"), string.Empty);

        var displayed = FolderPortalService.ScanDirectory(_tempDir);
        Assert.Equal(400, displayed.Count);
        Assert.Equal("report400.pdf", displayed[^1].DisplayName);
        var reverse = FolderPortalService.ScanDirectory(_tempDir, FenceSortMode.Name, descending: true);
        Assert.Equal("report401.pdf", reverse[0].DisplayName);
        Assert.Equal("report002.pdf", reverse[^1].DisplayName);

        var portal = new FenceData { Kind = FenceKind.FolderPortal, PortalPath = _tempDir };
        var session = new FenceSearchService.SearchSession();
        foreach (int index in new[] { 240, 241, 400, 401 })
        {
            string name = $"report{index:D3}.pdf";
            Assert.Equal(name, Assert.Single(session.Search([portal], name, 1, CancellationToken.None)).PrimaryText);
            Assert.Equal(name, Assert.Single(FenceSearchService.Search([portal], name, 1)).PrimaryText);
        }
        Assert.Equal(24, session.Search([portal], "report", 24, CancellationToken.None).Count);
        var settings = new AppSettings();
        var docs = AutoRuleEngine.OnboardingCategories.Single(c => c.Key == "docs");
        Assert.Equal(401, AutoRuleEngine.PreviewOnboardingMatches([_tempDir], settings, [docs])["docs"]);
        var first = AutoRuleEngine.ApplyOnboardingCategories(settings, [_tempDir], [docs], false);
        Assert.Equal(401, first.AddedCount);
        Assert.Single(first.AffectedFenceIds);
        Assert.Equal(0, AutoRuleEngine.OrganizeDirectory(_tempDir, settings).AddedCount);
        Assert.Equal(401, Directory.GetFiles(_tempDir).Length);
    }

    [Fact]
    public void SearchSession_RetriesUnavailableDirectoryWhenItReturns()
    {
        string path = Path.Combine(_tempDir, "portal");
        var portal = new FenceData { Kind = FenceKind.FolderPortal, PortalPath = path };
        var session = new FenceSearchService.SearchSession();
        Assert.Empty(session.Search([portal], "restored.txt", 1, CancellationToken.None));

        Directory.CreateDirectory(path);
        File.WriteAllText(Path.Combine(path, "restored.txt"), "found");
        var result = Assert.Single(session.Search([portal], "restored.txt", 1, CancellationToken.None));
        Assert.Equal("restored.txt", result.PrimaryText);
    }

    [Fact]
    public void CancellationStopsEnumerationAndDoesNotPoisonTheNextQuery()
    {
        using var source = new CancellationTokenSource();
        var portal = new FenceData { Kind = FenceKind.FolderPortal, PortalPath = _tempDir };
        File.WriteAllText(Path.Combine(_tempDir, "fresh.txt"), "fresh");
        Assert.Throws<OperationCanceledException>(() =>
            FenceSearchService.Search([portal], "fresh", 1, _ =>
            {
                source.Cancel();
                return [new FenceItem { DisplayName = "fresh.txt", TargetPath = "fresh.txt" }];
            }, source.Token));
        Assert.Throws<OperationCanceledException>(() =>
            FolderPortalService.ScanDirectory(_tempDir, FenceSortMode.Name, false, false, source.Token));
        var session = new FenceSearchService.SearchSession();
        Assert.Throws<OperationCanceledException>(() => session.Search([portal], "fresh", 1, source.Token));
        Assert.Equal("fresh.txt", Assert.Single(session.Search([portal], "fresh", 1, CancellationToken.None)).PrimaryText);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }
}
