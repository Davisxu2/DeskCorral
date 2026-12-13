using System.IO;
using System.Text;
using DeskCorral.Models;
using DeskCorral.Services;

namespace DeskCorral.Tests;

public sealed class MemoHelperTests : IDisposable
{
    private readonly string _tempDir;

    public MemoHelperTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "DeskCorral_MemoTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public void BuildVisibleChecklist_OrdersPendingAndPinnedFirst_AndSupportsHideAndSearch()
    {
        var items = new List<MemoChecklistItem>
        {
            new() { Id = "1", Text = "已完成普通", IsCompleted = true },
            new() { Id = "2", Text = "普通待办A", IsCompleted = false },
            new() { Id = "3", Text = "置顶待办", IsCompleted = false, IsPinned = true, Priority = MemoPriority.High },
            new() { Id = "4", Text = "普通待办B", IsCompleted = false, DueDate = "2026-11-28" }
        };

        var today = new DateOnly(2026, 12, 1);

        var sorted = MemoHelper.BuildVisibleChecklist(items, autoSortCompletedToBottom: true, hideCompleted: false, today: today);
        Assert.Equal(["3", "2", "4", "1"], sorted.Select(i => i.Id).ToArray());

        var hiddenDone = MemoHelper.BuildVisibleChecklist(items, autoSortCompletedToBottom: true, hideCompleted: true, today: today);
        Assert.Equal(["3", "2", "4"], hiddenDone.Select(i => i.Id).ToArray());

        // 搜索时即使隐藏已完成，仍应能检索到匹配项（且支持逾期/优先级元信息检索）
        var overdueSearch = MemoHelper.BuildVisibleChecklist(items, autoSortCompletedToBottom: true, hideCompleted: true, searchQuery: "逾期", today: today);
        Assert.Single(overdueSearch);
        Assert.Equal("4", overdueSearch[0].Id);

        var doneSearch = MemoHelper.BuildVisibleChecklist(items, autoSortCompletedToBottom: true, hideCompleted: true, searchQuery: "已完成普通", today: today);
        Assert.Single(doneSearch);
        Assert.Equal("1", doneSearch[0].Id);
    }

    [Fact]
    public void ReorderAndMoveRelative_RespectsVisualOrderAcrossPinnedPartition()
    {
        // 物理顺序 A(未置顶), B(置顶)，视觉顺序为 [B, A]
        var list = new List<MemoChecklistItem>
        {
            new() { Id = "A", Text = "普通项", IsPinned = false, IsCompleted = false },
            new() { Id = "B", Text = "置顶项", IsPinned = true, IsCompleted = false }
        };

        var visibleBefore = MemoHelper.BuildVisibleChecklist(list, autoSortCompletedToBottom: true, hideCompleted: false);
        Assert.Equal(["B", "A"], visibleBefore.Select(i => i.Id).ToArray());

        // 将 B 向下移一位到 A 后方：应解除 B 的置顶并真正排在 A 后面
        bool moved = MemoHelper.MoveChecklistItemRelative(list, visibleBefore, "B", +1, autoSortCompletedToBottom: true);
        Assert.True(moved);

        var visibleAfter = MemoHelper.BuildVisibleChecklist(list, autoSortCompletedToBottom: true, hideCompleted: false);
        Assert.Equal(["A", "B"], visibleAfter.Select(i => i.Id).ToArray());
        Assert.False(visibleAfter[1].IsPinned);
    }

    [Fact]
    public void ReorderChecklistItem_CrossesCompletedPartitionCleanly()
    {
        var list = new List<MemoChecklistItem>
        {
            new() { Id = "1", Text = "待办1", IsCompleted = false },
            new() { Id = "2", Text = "待办2", IsCompleted = false },
            new() { Id = "3", Text = "已办1", IsCompleted = true }
        };

        bool reordered = MemoHelper.ReorderChecklistItem(list, "3", "1", autoSortCompletedToBottom: true);
        Assert.True(reordered);

        var visible = MemoHelper.BuildVisibleChecklist(list, autoSortCompletedToBottom: true, hideCompleted: false);
        Assert.Equal(["3", "1", "2"], visible.Select(i => i.Id).ToArray());
        Assert.False(visible[0].IsCompleted);
    }

    [Fact]
    public void EvaluateDueDate_AndTryParseUserDateInput_HandleAllStates()
    {
        var today = new DateOnly(2026, 12, 1);

        Assert.Equal(MemoDueState.Overdue, MemoHelper.EvaluateDueDate("2026-11-30", today).State);
        Assert.Equal("昨天", MemoHelper.EvaluateDueDate("2026-11-30", today).DisplayText);
        Assert.Equal("逾期3天", MemoHelper.EvaluateDueDate("2026-11-28", today).DisplayText);

        Assert.Equal(MemoDueState.Today, MemoHelper.EvaluateDueDate("2026-12-01", today).State);
        Assert.Equal("今天", MemoHelper.EvaluateDueDate("2026-12-01", today).DisplayText);

        Assert.Equal(MemoDueState.Tomorrow, MemoHelper.EvaluateDueDate("2026-12-02", today).State);
        Assert.Equal("明天", MemoHelper.EvaluateDueDate("2026-12-02", today).DisplayText);

        var upcomingSameYear = MemoHelper.EvaluateDueDate("2026-12-15", today);
        Assert.Equal(MemoDueState.Upcoming, upcomingSameYear.State);
        Assert.Equal("12/15", upcomingSameYear.DisplayText);

        var upcomingNextYear = MemoHelper.EvaluateDueDate("2027-01-05", today);
        Assert.Equal("27/1/5", upcomingNextYear.DisplayText);

        Assert.True(MemoHelper.TryParseUserDateInput("今天", today, out string todayIso));
        Assert.Equal("2026-12-01", todayIso);

        Assert.True(MemoHelper.TryParseUserDateInput("明天", today, out string tomorrowIso));
        Assert.Equal("2026-12-02", tomorrowIso);

        Assert.True(MemoHelper.TryParseUserDateInput("12/5", today, out string shortIso));
        Assert.Equal("2026-12-05", shortIso);

        Assert.False(MemoHelper.TryParseUserDateInput("not-a-date", today, out _));
    }

    [Fact]
    public void FindAllTextMatches_AndStats_AndExportFormatters_WorkAccurately()
    {
        string text = "DeskCorral 备忘录\r\n测试 deskcorral 搜索\n第三行";
        var matches = MemoHelper.FindAllTextMatches(text, "deskcorral");
        Assert.Equal(2, matches.Count);
        Assert.Equal(0, matches[0].StartIndex);
        Assert.Equal(10, matches[0].Length);

        var stats = MemoHelper.GetPlainTextStats(text);
        Assert.Equal(3, stats.LineCount);
        Assert.True(stats.NonWhitespaceChars > 0 && stats.NonWhitespaceChars < stats.TotalChars);

        var fence = new FenceData
        {
            Title = "产品规划",
            Kind = FenceKind.Memo,
            MemoMode = MemoMode.Checklist,
            MemoAutoSortCompletedToBottom = true,
            MemoChecklist =
            [
                new MemoChecklistItem { Text = "已发布版本", IsCompleted = true },
                new MemoChecklistItem { Text = "设计评审", IsCompleted = false, IsPinned = true, Priority = MemoPriority.High, DueDate = "2026-12-03" }
            ]
        };

        string md = MemoHelper.FormatAsMarkdown(fence);
        Assert.Contains("# 产品规划", md);
        Assert.Contains("- [ ] ★ **[高]** 设计评审 `2026-12-03`", md);
        Assert.Contains("- [x] 已发布版本", md);

        string plain = MemoHelper.FormatAsPlainText(fence);
        Assert.StartsWith("[ ] ★ [高] 设计评审 (2026-12-03)", plain);
    }

    [Fact]
    public void ReadDroppedTextFiles_ReadsSupportedTextFilesOnly_AndNeverModifiesOriginals()
    {
        string mdFile = Path.Combine(_tempDir, "notes.md");
        string exeFile = Path.Combine(_tempDir, "tool.exe");
        File.WriteAllText(mdFile, "- [ ] 拖入任务一\n- [x] 拖入任务二", Encoding.UTF8);
        File.WriteAllBytes(exeFile, [0x4D, 0x5A, 0x00, 0x01]);

        Assert.True(MemoHelper.IsSupportedTextFile(mdFile));
        Assert.False(MemoHelper.IsSupportedTextFile(exeFile));

        string imported = MemoHelper.ReadDroppedTextFiles([exeFile, mdFile]);
        Assert.Contains("拖入任务一", imported);
        Assert.Contains("拖入任务二", imported);
        Assert.True(File.Exists(mdFile));
        Assert.True(File.Exists(exeFile));
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }
}
