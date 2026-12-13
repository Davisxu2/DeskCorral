using System.IO;
using DeskCorral.Models;
using DeskCorral.Services;

namespace DeskCorral.Tests;

public sealed class FenceSearchServiceTests : IDisposable
{
    private readonly string _tempPortalDir;

    public FenceSearchServiceTests()
    {
        _tempPortalDir = Path.Combine(Path.GetTempPath(), "DeskCorralSearchTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempPortalDir);
        File.WriteAllText(Path.Combine(_tempPortalDir, "QuarterlyReport.pdf"), "pdf");
        File.WriteAllText(Path.Combine(_tempPortalDir, "Budget2026.xlsx"), "xlsx");
    }

    [Fact]
    public void Search_RanksExactAndPrefixMatchesAboveFuzzy_AcrossCustomPortalMemoAndFences()
    {
        var fences = new List<FenceData>
        {
            new()
            {
                Id = "custom-1",
                Title = "开发工具",
                Kind = FenceKind.Custom,
                Items =
                [
                    new FenceItem { Id = "i1", DisplayName = "Visual Studio Code", TargetPath = @"C:\Apps\Code.exe" },
                    new FenceItem { Id = "i2", DisplayName = "VS", TargetPath = @"C:\Apps\vs.lnk" },
                    new FenceItem { Id = "i3", DisplayName = "Vortex Simulator", TargetPath = @"C:\Apps\vortex.exe" }
                ]
            },
            new()
            {
                Id = "portal-1",
                Title = "财务资料",
                Kind = FenceKind.FolderPortal,
                PortalPath = _tempPortalDir
            },
            new()
            {
                Id = "memo-1",
                Title = "今日待办",
                Kind = FenceKind.Memo,
                MemoMode = MemoMode.Checklist,
                MemoChecklist =
                [
                    new MemoChecklistItem { Text = "整理 VSCode 插件清单", IsCompleted = false },
                    new MemoChecklistItem { Text = "提交季度报告 Quarterly", IsCompleted = true }
                ]
            }
        };

        var vsResults = FenceSearchService.Search(fences, "vs", maxResults: 10);
        Assert.NotEmpty(vsResults);
        Assert.Equal("VS", vsResults[0].PrimaryText);
        Assert.Contains(vsResults, r => r.PrimaryText == "Visual Studio Code");
        Assert.Contains(vsResults, r => r.Kind == FenceSearchResultKind.MemoItem && r.PrimaryText.Contains("VSCode"));

        var portalResults = FenceSearchService.Search(fences, "quarterly pdf", maxResults: 10);
        var topPortal = Assert.Single(portalResults, r => r.Kind == FenceSearchResultKind.FileItem);
        Assert.Equal("QuarterlyReport.pdf", topPortal.PrimaryText);
        Assert.Equal("portal-1", topPortal.FenceId);
    }

    [Fact]
    public void Search_EmptyQuery_ReturnsBoundedOverview_AndIgnoresMissingPortalFolder()
    {
        var fences = new List<FenceData>
        {
            new()
            {
                Id = "f1",
                Title = "常用工具",
                Kind = FenceKind.Custom,
                Items =
                [
                    new FenceItem { Id = "a", DisplayName = "Terminal", TargetPath = @"C:\wt.exe" },
                    new FenceItem { Id = "b", DisplayName = "Notepad", TargetPath = @"C:\notepad.exe" }
                ]
            },
            new()
            {
                Id = "broken-portal",
                Title = "离线硬盘",
                Kind = FenceKind.FolderPortal,
                PortalPath = Path.Combine(_tempPortalDir, "does-not-exist")
            },
            new()
            {
                Id = "memo-plain",
                Title = "速记",
                Kind = FenceKind.Memo,
                MemoMode = MemoMode.PlainText,
                MemoText = "第一行会议纪要\n第二行需求列表"
            }
        };

        var results = FenceSearchService.Search(fences, "", maxResults: 4);
        Assert.Equal(4, results.Count);
        Assert.Equal(FenceSearchResultKind.FileItem, results[0].Kind);

        var memoMatch = FenceSearchService.Search(fences, "会议纪要", maxResults: 10);
        Assert.Contains(memoMatch, r => r.Kind == FenceSearchResultKind.MemoItem && r.FenceId == "memo-plain");
    }

    [Fact]
    public void Search_MultiTokenAllMustMatch_ReturnsEmptyWhenOneTokenMissing()
    {
        var fences = new List<FenceData>
        {
            new()
            {
                Id = "f1",
                Title = "项目文档",
                Kind = FenceKind.Custom,
                Items = [new FenceItem { Id = "1", DisplayName = "Architecture Spec", TargetPath = @"C:\spec.md" }]
            }
        };

        Assert.NotEmpty(FenceSearchService.Search(fences, "arch spec"));
        Assert.Empty(FenceSearchService.Search(fences, "arch nonexistenttoken"));
    }

    [Fact]
    public void Search_IndexesSubGroupsAndNestedItemsWithBreadcrumbPathIds()
    {
        var fences = new List<FenceData>
        {
            new()
            {
                Id = "custom-nested",
                Title = "软件集合",
                Kind = FenceKind.Custom,
                Items =
                [
                    new FenceItem
                    {
                        Id = "grp-dev",
                        Kind = FenceItemKind.Group,
                        DisplayName = "开发工具",
                        Children =
                        [
                            new FenceItem
                            {
                                Id = "grp-ide",
                                Kind = FenceItemKind.Group,
                                DisplayName = "编辑器",
                                Children =
                                [
                                    new FenceItem { Id = "item-rider", DisplayName = "JetBrains Rider", TargetPath = @"C:\Apps\rider64.exe" }
                                ]
                            }
                        ]
                    }
                ]
            }
        };

        var groupHits = FenceSearchService.Search(fences, "编辑器", maxResults: 10);
        var subGroupHit = Assert.Single(groupHits, r => r.Kind == FenceSearchResultKind.SubGroup);
        Assert.Equal("custom-nested", subGroupHit.FenceId);
        Assert.Equal(["grp-dev", "grp-ide"], subGroupHit.GroupPathIds);

        var itemHits = FenceSearchService.Search(fences, "rider", maxResults: 10);
        var nestedItemHit = Assert.Single(itemHits, r => r.Kind == FenceSearchResultKind.FileItem);
        Assert.Equal("JetBrains Rider", nestedItemHit.PrimaryText);
        Assert.Contains("开发工具", nestedItemHit.SecondaryText);
        Assert.Contains("编辑器", nestedItemHit.SecondaryText);
        Assert.Equal(["grp-dev", "grp-ide"], nestedItemHit.GroupPathIds);
    }

    [Fact]
    public void CreateCachedPortalItemLoader_ScansEachPortalConfigurationOnlyOnceAcrossQueries()
    {
        int scanCalls = 0;
        var cachedLoader = FenceSearchService.CreateCachedPortalItemLoader(fence =>
        {
            Interlocked.Increment(ref scanCalls);
            return FolderPortalService.ScanDirectory(
                fence.PortalPath!,
                fence.SortMode,
                fence.SortDescending,
                fence.PortalShowHiddenFiles);
        });

        var portal = new FenceData
        {
            Id = "portal-cache",
            Title = "财务资料",
            Kind = FenceKind.FolderPortal,
            PortalPath = _tempPortalDir,
            PortalShowHiddenFiles = false
        };

        var r1 = FenceSearchService.Search([portal], "quarterly", maxResults: 10, cachedLoader);
        var r2 = FenceSearchService.Search([portal], "budget xlsx", maxResults: 10, cachedLoader);
        var r3 = FenceSearchService.Search([portal], "财务 pdf", maxResults: 10, cachedLoader);

        Assert.Equal(1, scanCalls);
        Assert.Contains(r1, r => r.PrimaryText == "QuarterlyReport.pdf");
        Assert.Contains(r2, r => r.PrimaryText == "Budget2026.xlsx");
        Assert.Contains(r3, r => r.PrimaryText == "QuarterlyReport.pdf");

        // 切换隐藏文件配置应命中独立缓存键
        portal.PortalShowHiddenFiles = true;
        _ = FenceSearchService.Search([portal], "quarterly", maxResults: 10, cachedLoader);
        Assert.Equal(2, scanCalls);
    }

    [Fact]
    public void Search_MemoResultsIncludeTargetItemIdAndMatchedHighlightText()
    {
        var fences = new List<FenceData>
        {
            new()
            {
                Id = "memo-todo",
                Title = "项目待办",
                Kind = FenceKind.Memo,
                MemoMode = MemoMode.Checklist,
                MemoChecklist =
                [
                    new MemoChecklistItem
                    {
                        Id = "item-pin-1",
                        Text = "确认发布清单",
                        IsCompleted = false,
                        IsPinned = true,
                        Priority = MemoPriority.High,
                        DueDate = "2020-01-01"
                    }
                ]
            },
            new()
            {
                Id = "memo-note",
                Title = "开发笔记",
                Kind = FenceKind.Memo,
                MemoMode = MemoMode.PlainText,
                MemoText = "第一行普通内容\n第二行关键接口 Token 设计"
            }
        };

        var todoHits = FenceSearchService.Search(fences, "逾期 发布", maxResults: 10);
        var todoMatch = Assert.Single(todoHits, r => r.Kind == FenceSearchResultKind.MemoItem);
        Assert.Equal("item-pin-1", todoMatch.MemoItemId);
        Assert.Equal("逾期", todoMatch.BadgeText);

        var noteHits = FenceSearchService.Search(fences, "Token", maxResults: 10);
        var noteMatch = Assert.Single(noteHits, r => r.Kind == FenceSearchResultKind.MemoItem);
        Assert.Equal("Token", noteMatch.MemoMatchedText);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempPortalDir))
            Directory.Delete(_tempPortalDir, recursive: true);
    }
}
