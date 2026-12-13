using System.IO;
using DeskCorral.Models;
using DeskCorral.Services;

namespace DeskCorral.Tests;

public sealed class FenceItemHelperTests : IDisposable
{
    private readonly string _tempDir;

    public FenceItemHelperTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "DeskCorralItemHelperTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public void RemoveMissingItems_KeepsExistingFilesDirectoriesAndWebUrls_WithoutDeletingDiskFiles()
    {
        string existingFile = Path.Combine(_tempDir, "keep.txt");
        string existingDir = Path.Combine(_tempDir, "SubDir");
        File.WriteAllText(existingFile, "safe");
        Directory.CreateDirectory(existingDir);

        var items = new List<FenceItem>
        {
            new() { Id = "1", DisplayName = "KeepFile", TargetPath = existingFile },
            new() { Id = "2", DisplayName = "KeepDir", TargetPath = existingDir, IsDirectory = true },
            new() { Id = "3", DisplayName = "GitHub", TargetPath = "https://github.com" },
            new() { Id = "4", DisplayName = "DeadLink", TargetPath = Path.Combine(_tempDir, "gone.exe") },
            new() { Id = "5", DisplayName = "EmptyPath", TargetPath = "" }
        };

        int removed = FenceItemHelper.RemoveMissingItems(items);

        Assert.Equal(2, removed);
        Assert.Equal(3, items.Count);
        Assert.True(File.Exists(existingFile));
        Assert.True(Directory.Exists(existingDir));
    }

    [Fact]
    public void FilterItems_MatchesDisplayNameFilenameAndUrlCaseInsensitively()
    {
        var items = new List<FenceItem>
        {
            new() { Id = "1", DisplayName = "项目计划", TargetPath = @"C:\Docs\roadmap_2026.pdf" },
            new() { Id = "2", DisplayName = "代码仓库", TargetPath = "https://github.com/Davisxu2/DeskCorral" },
            new() { Id = "3", DisplayName = "播放器", TargetPath = @"C:\Apps\vlc.exe" }
        };

        Assert.Single(FenceItemHelper.FilterItems(items, "ROADMAP"));
        Assert.Single(FenceItemHelper.FilterItems(items, "deskcorral"));
        Assert.Single(FenceItemHelper.FilterItems(items, "播放"));
        Assert.Equal(3, FenceItemHelper.FilterItems(items, "   ").Count);
    }

    [Fact]
    public void SortCustomItems_PreservesManualOrder_AndOrdersFoldersFirstForSortedModes()
    {
        string smallFile = Path.Combine(_tempDir, "b.txt");
        string bigFile = Path.Combine(_tempDir, "a.zip");
        File.WriteAllText(smallFile, "x");
        File.WriteAllText(bigFile, new string('z', 2048));

        var items = new List<FenceItem>
        {
            new() { Id = "1", DisplayName = "Small", TargetPath = smallFile, IsDirectory = false },
            new() { Id = "2", DisplayName = "Folder", TargetPath = _tempDir, IsDirectory = true },
            new() { Id = "3", DisplayName = "Big", TargetPath = bigFile, IsDirectory = false }
        };

        var manual = FenceItemHelper.SortCustomItems(items, FenceSortMode.Manual, descending: true);
        Assert.Equal(["1", "2", "3"], manual.Select(i => i.Id).ToArray());

        var bySizeDesc = FenceItemHelper.SortCustomItems(items, FenceSortMode.Size, descending: true);
        Assert.Equal(["2", "3", "1"], bySizeDesc.Select(i => i.Id).ToArray());

        var byExtAsc = FenceItemHelper.SortCustomItems(items, FenceSortMode.Extension, descending: false);
        Assert.Equal(["2", "1", "3"], byExtAsc.Select(i => i.Id).ToArray());
    }

    [Fact]
    public void ReorderItem_MovesCorrectly_AndHandlesInvalidOrNoOpCases()
    {
        var items = new List<FenceItem>
        {
            new() { Id = "a", DisplayName = "A" },
            new() { Id = "b", DisplayName = "B" },
            new() { Id = "c", DisplayName = "C" }
        };

        Assert.True(FenceItemHelper.ReorderItem(items, "a", 2));
        Assert.Equal(["b", "c", "a"], items.Select(i => i.Id).ToArray());

        Assert.False(FenceItemHelper.ReorderItem(items, "a", 99)); // clamped to 2 == current index
        Assert.False(FenceItemHelper.ReorderItem(items, "missing", 0));
    }

    [Fact]
    public void CreateGroupFromItems_InsertsAtFirstSelected_AndKeepsListOrder()
    {
        var items = new List<FenceItem>
        {
            new() { Id = "a", DisplayName = "A", TargetPath = @"C:\a.exe" },
            new() { Id = "b", DisplayName = "B", TargetPath = @"C:\b.exe" },
            new() { Id = "c", DisplayName = "C", TargetPath = @"C:\c.exe" },
            new() { Id = "d", DisplayName = "D", TargetPath = @"C:\d.exe" }
        };

        // 选择顺序打乱、含未知 Id，结果仍按列表原顺序收纳
        var (group, moved, skipped) = FenceItemHelper.CreateGroupFromItems(items, ["d", "b", "missing"], "  工具  ");

        Assert.NotNull(group);
        Assert.Equal(2, moved);
        Assert.Equal(0, skipped);
        Assert.Equal("工具", group!.DisplayName);
        Assert.True(group.IsGroup);
        Assert.Equal(["a", group.Id, "c"], items.Select(i => i.Id).ToArray());
        Assert.Equal(["b", "d"], group.Children!.Select(i => i.Id).ToArray());
    }

    [Fact]
    public void CreateGroupFromItems_EmptySelection_CreatesEmptyGroupInRequestedSection()
    {
        var section = new FenceItem { Id = "s", DisplayName = "S", Kind = FenceItemKind.Group, Children = [] };
        var items = new List<FenceItem> { new() { Id = "a", DisplayName = "A" }, section };

        var (rootGroup, moved, _) = FenceItemHelper.CreateGroupFromItems(items, [], "空组");
        Assert.NotNull(rootGroup);
        Assert.Equal(0, moved);
        Assert.Empty(rootGroup!.Children!);
        Assert.Equal(["a", "s", rootGroup.Id], items.Select(i => i.Id).ToArray());

        var (nested, _, _) = FenceItemHelper.CreateGroupFromItems(items, [], "内层", emptyTargetGroupId: "s");
        Assert.Same(nested, Assert.Single(section.Children!));
    }

    [Fact]
    public void CreateGroupFromItems_AcrossSections_UsesCommonLevel()
    {
        // 根: x, A[a1, a2], y   — 框选 a2 与 y：公共层级为根，新子围栏插在 A 的位置之前
        var sectionA = new FenceItem
        {
            Id = "A", DisplayName = "A", Kind = FenceItemKind.Group,
            Children = [new FenceItem { Id = "a1", DisplayName = "a1" }, new FenceItem { Id = "a2", DisplayName = "a2" }]
        };
        var items = new List<FenceItem>
        {
            new() { Id = "x", DisplayName = "x" },
            sectionA,
            new() { Id = "y", DisplayName = "y" }
        };

        var (group, moved, _) = FenceItemHelper.CreateGroupFromItems(items, ["y", "a2"], "G");

        Assert.Equal(2, moved);
        Assert.Equal(["x", group!.Id, "A"], items.Select(i => i.Id).ToArray());
        Assert.Equal(["a2", "y"], group.Children!.Select(i => i.Id).ToArray());
        Assert.Equal(["a1"], sectionA.Children!.Select(i => i.Id).ToArray());

        // 只框选同一分区内的条目：新子围栏建在该分区内
        var (inner, _, _) = FenceItemHelper.CreateGroupFromItems(items, ["a1"], "inner");
        Assert.Equal([inner!.Id], sectionA.Children!.Select(i => i.Id).ToArray());
    }

    [Fact]
    public void CreateGroupFromItems_RespectsDepthLimit()
    {
        // 根 → g1 → g2 → [x, deep → inner]
        var deep = new FenceItem
        {
            Id = "deep", DisplayName = "Deep", Kind = FenceItemKind.Group,
            Children = [new FenceItem { Id = "inner", DisplayName = "Inner", Kind = FenceItemKind.Group, Children = [] }]
        };
        var g2 = new FenceItem
        {
            Id = "g2", DisplayName = "g2", Kind = FenceItemKind.Group,
            Children = [new FenceItem { Id = "x", DisplayName = "X", TargetPath = @"C:\x.exe" }, deep]
        };
        var items = new List<FenceItem>
        {
            new() { Id = "g1", DisplayName = "g1", Kind = FenceItemKind.Group, Children = [g2] }
        };

        // 公共层级为第 2 层，新子围栏在第 3 层，上限 4：deep(子树深 2) 收纳后会到 5 层 → 原位保留
        var (group, moved, skipped) = FenceItemHelper.CreateGroupFromItems(items, ["x", "deep"], "G", maxDepth: 4);
        Assert.NotNull(group);
        Assert.Equal(1, moved);
        Assert.Equal(1, skipped);
        Assert.Contains(g2.Children!, i => i.Id == "deep");
        Assert.Equal(["x"], group!.Children!.Select(i => i.Id).ToArray());

        // 公共层级已达上限：不新建、不修改
        var snapshot = g2.Children!.Select(i => i.Id).ToArray();
        var (none, _, _) = FenceItemHelper.CreateGroupFromItems(items, ["deep"], "G2", maxDepth: 2);
        Assert.Null(none);
        Assert.Equal(snapshot, g2.Children!.Select(i => i.Id).ToArray());
    }

    [Fact]
    public void MoveItemToPositionOf_MovesAcrossSections_AndRejectsCycles()
    {
        var sectionA = new FenceItem
        {
            Id = "A", DisplayName = "A", Kind = FenceItemKind.Group,
            Children = [new FenceItem { Id = "a1", DisplayName = "a1", TargetPath = @"C:\a1.exe" }]
        };
        var items = new List<FenceItem>
        {
            new() { Id = "x", DisplayName = "x", TargetPath = @"C:\x.exe" },
            sectionA
        };

        Assert.True(FenceItemHelper.MoveItemToPositionOf(items, "x", "a1"));
        Assert.Equal(["A"], items.Select(i => i.Id).ToArray());
        Assert.Equal(["x", "a1"], sectionA.Children!.Select(i => i.Id).ToArray());

        // 同列表内等价于重排
        Assert.True(FenceItemHelper.MoveItemToPositionOf(items, "a1", "x"));
        Assert.Equal(["a1", "x"], sectionA.Children!.Select(i => i.Id).ToArray());

        // 不能把分区放进它自己的内部
        Assert.False(FenceItemHelper.MoveItemToPositionOf(items, "A", "a1"));
    }
    [Fact]
    public void SubGroupLifecycle_MoveIntoGroup_MoveOut_Ungroup_AndDepthGuards()
    {
        var items = new List<FenceItem>
        {
            new() { Id = "e1", DisplayName = "App1", TargetPath = @"C:\a.exe" },
            new() { Id = "e2", DisplayName = "App2", TargetPath = @"C:\b.exe" }
        };

        var g1 = FenceItemHelper.CreateGroup(items, "工具组");
        var g2 = FenceItemHelper.CreateGroup(items, "子工具");

        Assert.True(g1.IsGroup);
        Assert.True(FenceItemHelper.MoveItemIntoGroup(items, "e1", g1.Id));
        Assert.True(FenceItemHelper.MoveItemIntoGroup(items, g2.Id, g1.Id));
        Assert.True(FenceItemHelper.MoveItemIntoGroup(items, "e2", g2.Id));

        // 禁止将子组移入自身或后代子组
        Assert.False(FenceItemHelper.CanMoveIntoGroup(items, g1.Id, g1.Id));
        Assert.False(FenceItemHelper.CanMoveIntoGroup(items, g1.Id, g2.Id));
        Assert.False(FenceItemHelper.MoveItemIntoGroup(items, g1.Id, g2.Id));

        Assert.Equal(2, FenceItemHelper.CountDescendantEntries(g1));
        Assert.Equal((2, 2), FenceItemHelper.CountEntriesAndGroups(items));

        // 验证预览图标优先返回直接子项，再补充嵌套子组条目
        var preview = FenceItemHelper.GetPreviewEntries(g1, 4);
        Assert.Equal(["e1", "e2"], preview.Select(i => i.Id).ToArray());

        // 移出到根目录
        Assert.True(FenceItemHelper.MoveItemToTargetLevel(items, "e2", null));
        Assert.Contains(items, i => i.Id == "e2");
        Assert.Equal(1, FenceItemHelper.CountDescendantEntries(g1));

        // 解散 g1，g1 内剩余条目与嵌套子组 g2 回到根层
        Assert.True(FenceItemHelper.Ungroup(items, g1.Id));
        Assert.DoesNotContain(items, i => i.Id == g1.Id);
        Assert.Contains(items, i => i.Id == "e1");
        Assert.Contains(items, i => i.Id == g2.Id);
    }

    [Fact]
    public void NormalizeItems_ClampsOverDeepNestingLosslessly_AndBreaksCycles()
    {
        // 构造超过 MaxGroupDepth (4) 的 6 层嵌套 + 1 个深层文件条目
        var deepLeaf = new FenceItem { Id = "leaf", DisplayName = "DeepFile", TargetPath = @"C:\deep.txt" };
        var current = new FenceItem { Id = "g6", Kind = FenceItemKind.Group, DisplayName = "G6", Children = [deepLeaf] };
        for (int depth = 5; depth >= 1; depth--)
        {
            current = new FenceItem
            {
                Id = $"g{depth}",
                Kind = FenceItemKind.Group,
                DisplayName = $"G{depth}",
                Children = [current]
            };
        }

        // 人为制造循环引用（最外层指向自身）
        current.Children!.Add(current);

        var root = new List<FenceItem> { current };
        FenceItemHelper.NormalizeItems(root, maxDepth: FenceItemHelper.MaxGroupDepth);

        Assert.True(FenceItemHelper.GetSubtreeGroupDepth(root[0]) <= FenceItemHelper.MaxGroupDepth);
        // 深层条目必须无损保留
        var allEntries = FenceItemHelper.EnumerateAllEntries(root).ToList();
        Assert.Single(allEntries);
        Assert.Equal("leaf", allEntries[0].Id);
    }

    [Fact]
    public void RemoveMissingItems_Sort_AndFilter_WorkRecursivelyWithSubGroups()
    {
        string existingFile = Path.Combine(_tempDir, "alive.txt");
        File.WriteAllText(existingFile, "ok");

        var items = new List<FenceItem>
        {
            new() { Id = "f1", DisplayName = "Zeta", TargetPath = existingFile },
            new()
            {
                Id = "g1",
                Kind = FenceItemKind.Group,
                DisplayName = "办公组",
                Children =
                [
                    new FenceItem { Id = "nested-alive", DisplayName = "季度预算", TargetPath = existingFile },
                    new FenceItem { Id = "nested-dead", DisplayName = "已删文件", TargetPath = Path.Combine(_tempDir, "missing.docx") }
                ]
            },
            new()
            {
                Id = "g-empty",
                Kind = FenceItemKind.Group,
                DisplayName = "空分组",
                Children = []
            }
        };

        // 递归清理失效条目，同时保留空子组与磁盘文件
        int removed = FenceItemHelper.RemoveMissingItems(items);
        Assert.Equal(1, removed);
        Assert.Contains(items, i => i.Id == "g-empty");
        Assert.Single(items.First(i => i.Id == "g1").Children!);
        Assert.True(File.Exists(existingFile));

        // 排序模式下子组始终排在普通文件之前
        var sortedByName = FenceItemHelper.SortCustomItems(items, FenceSortMode.Name, descending: false);
        Assert.True(sortedByName[0].IsGroup);
        Assert.True(sortedByName[1].IsGroup);
        Assert.False(sortedByName[2].IsGroup);

        // 过滤支持递归命中嵌套子组内条目与子组名本身
        var hitNested = FenceItemHelper.FilterItems(items, "预算");
        Assert.Single(hitNested);
        Assert.Equal("nested-alive", hitNested[0].Id);

        var hitGroup = FenceItemHelper.FilterItems(items, "办公");
        Assert.Single(hitGroup);
        Assert.Equal("g1", hitGroup[0].Id);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }
}
