using System.IO;
using DeskCorral.Models;
using DeskCorral.Services;

namespace DeskCorral.Tests;

public sealed class AutoRuleEngineTests : IDisposable
{
    private readonly string _tempDir;

    public AutoRuleEngineTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "DeskCorralTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public void MatchRule_MatchesExtensionsCaseInsensitive_WithOrWithoutDot()
    {
        var rules = new[]
        {
            new AutoRule { Name = "Images", Extensions = "png, .JPG;webp", TargetFenceId = "f-img" },
            new AutoRule { Name = "Folders", Extensions = "folder", TargetFenceId = "f-dir" }
        };

        Assert.Equal("f-img", AutoRuleEngine.MatchRule(@"C:\Desktop\photo.PNG", false, rules)?.TargetFenceId);
        Assert.Equal("f-img", AutoRuleEngine.MatchRule(@"C:\Desktop\pic.jpg", false, rules)?.TargetFenceId);
        Assert.Equal("f-dir", AutoRuleEngine.MatchRule(@"C:\Desktop\MyProject", true, rules)?.TargetFenceId);
        Assert.Null(AutoRuleEngine.MatchRule(@"C:\Desktop\notes.txt", false, rules));
    }

    [Fact]
    public void MatchRule_RespectsDisabledRulesAndNameKeywords()
    {
        var rules = new[]
        {
            new AutoRule { Name = "Disabled", Extensions = ".pdf", IsEnabled = false, TargetFenceId = "f1" },
            new AutoRule { Name = "InvoicePdf", Extensions = ".pdf", NameContains = "发票,invoice", TargetFenceId = "f2" }
        };

        Assert.Null(AutoRuleEngine.MatchRule(@"C:\Desktop\report.pdf", false, rules));
        Assert.Equal("f2", AutoRuleEngine.MatchRule(@"C:\Desktop\2026-发票.pdf", false, rules)?.TargetFenceId);
    }

    [Fact]
    public void OrganizeDirectory_AddsMatchingItemsOnceAndDeduplicatesAcrossRuns()
    {
        string pdfFile = Path.Combine(_tempDir, "spec.pdf");
        string lnkFile = Path.Combine(_tempDir, "VSCode.lnk");
        string ignoredFile = Path.Combine(_tempDir, "desktop.ini");
        File.WriteAllText(pdfFile, "pdf");
        File.WriteAllText(lnkFile, "lnk");
        File.WriteAllText(ignoredFile, "ini");

        var docsFence = new FenceData { Id = "docs", Title = "Docs", Kind = FenceKind.Custom };
        var appsFence = new FenceData { Id = "apps", Title = "Apps", Kind = FenceKind.Custom };
        var settings = new AppSettings
        {
            Fences = [docsFence, appsFence],
            Rules =
            [
                new AutoRule { Name = "Docs", Extensions = ".pdf", TargetFenceId = "docs" },
                new AutoRule { Name = "Apps", Extensions = ".lnk", TargetFenceId = "apps" }
            ]
        };

        var firstRun = AutoRuleEngine.OrganizeDirectory(_tempDir, settings);
        Assert.Equal(2, firstRun.AddedCount);
        Assert.Single(docsFence.Items);
        Assert.Single(appsFence.Items);
        Assert.Equal("VSCode", appsFence.Items[0].DisplayName);

        // 第二次运行应完全去重，不重复添加
        var secondRun = AutoRuleEngine.OrganizeDirectory(_tempDir, settings);
        Assert.Equal(0, secondRun.AddedCount);
        Assert.Single(docsFence.Items);
    }

    [Fact]
    public void AutoRules_DeduplicateFilesAlreadyOrganizedInsideSubGroups()
    {
        string pdfFile = Path.Combine(_tempDir, "contract.pdf");
        File.WriteAllText(pdfFile, "pdf");

        var docsFence = new FenceData
        {
            Id = "docs",
            Title = "文档",
            Kind = FenceKind.Custom,
            Items =
            [
                new FenceItem
                {
                    Id = "grp-contracts",
                    Kind = FenceItemKind.Group,
                    DisplayName = "合同",
                    Children =
                    [
                        new FenceItem { Id = "c1", DisplayName = "contract.pdf", TargetPath = pdfFile }
                    ]
                }
            ]
        };

        var settings = new AppSettings
        {
            Fences = [docsFence],
            Rules = [new AutoRule { Name = "PDF", Extensions = ".pdf", TargetFenceId = "docs" }]
        };

        var batchResult = AutoRuleEngine.OrganizeDirectory(_tempDir, settings);
        Assert.Equal(0, batchResult.AddedCount);
        Assert.Single(docsFence.Items);

        Assert.Null(AutoRuleEngine.TryRouteSinglePath(pdfFile, settings));
    }

    [Fact]
    public void WatcherCandidates_UseSameDirectoryAndHiddenRulesAsManualScan()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_tempDir, "project"));
        string hidden = Path.Combine(_tempDir, "hidden.txt");
        File.WriteAllText(hidden, string.Empty);
        File.SetAttributes(hidden, FileAttributes.Hidden);
        var settings = new AppSettings
        {
            Fences = [new FenceData { Id = "target", Kind = FenceKind.Custom }],
            Rules = [new AutoRule { TargetFenceId = "target", Extensions = "folder,.txt" }]
        };
        Assert.Null(AutoRuleEngine.TryRouteSinglePath(hidden, settings));
        Assert.Equal("target", AutoRuleEngine.TryRouteSinglePath(folder.FullName, settings));
        Assert.Null(AutoRuleEngine.TryRouteSinglePath(folder.FullName, settings));
        Assert.True(Assert.Single(settings.Fences[0].Items).IsDirectory);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }
}
