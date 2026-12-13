using DeskCorral.Models;
using DeskCorral.Services;

namespace DeskCorral.Tests;

public sealed class FenceSectionLayoutTests
{
    private static FenceItem Entry(string id, string name) =>
        new() { Id = id, DisplayName = name, TargetPath = $@"C:\{name}.exe" };

    private static FenceItem Group(string id, string name, params FenceItem[] children) =>
        new() { Id = id, DisplayName = name, Kind = FenceItemKind.Group, Children = [.. children] };

    [Fact]
    public void BuildRows_RendersGroupsAsInlineSections_WithFrameEdges()
    {
        // 根: e1, e2, [报表: r1, [归档: z1]], e3
        var items = new List<FenceItem>
        {
            Entry("e1", "e1"), Entry("e2", "e2"),
            Group("g", "报表", Entry("r1", "r1"), Group("z", "归档", Entry("z1", "z1"))),
            Entry("e3", "e3")
        };

        var rows = FenceSectionLayout.BuildRows(items, _ => 10);

        var shape = rows.Select(r => $"{r.Kind}:{string.Join(",", r.Edges)}:{r.Group?.Id}:{string.Join(",", r.Items.Select(i => i.Id))}").ToArray();
        Assert.Equal(
        [
            "Tiles:::e1,e2",
            "SectionHeader:Top:g:",
            "Tiles:Middle:g:r1",
            "SectionHeader:Middle,Top:z:",
            "Tiles:Middle,Middle:z:z1",
            "SectionFooter:Middle,Bottom:z:",
            "SectionFooter:Bottom:g:",
            "Tiles:::e3"
        ], shape);

        Assert.Equal(2, rows[1].EntryCount);
    }

    [Fact]
    public void BuildRows_CollapsedSection_ShowsOnlyHeader_AndEmptySectionShowsPlaceholder()
    {
        var collapsed = Group("c", "折叠", Entry("c1", "c1"));
        collapsed.IsCollapsed = true;
        var items = new List<FenceItem> { collapsed, Group("empty", "空") };

        var rows = FenceSectionLayout.BuildRows(items, _ => 10);

        Assert.Equal(
            [FenceLayoutRowKind.SectionHeader, FenceLayoutRowKind.SectionHeader, FenceLayoutRowKind.SectionEmpty, FenceLayoutRowKind.SectionFooter],
            rows.Select(r => r.Kind).ToArray());
        Assert.True(rows[0].IsCollapsed);
        Assert.Equal([SectionFrameEdge.Single], rows[0].Edges);
        Assert.Equal(1, rows[0].EntryCount);
        Assert.Equal([SectionFrameEdge.Middle], rows[2].Edges);
    }

    [Fact]
    public void BuildRows_ChunksTilesByColumnsPerDepth()
    {
        var items = new List<FenceItem>
        {
            Entry("a", "a"), Entry("b", "b"), Entry("c", "c"),
            Group("g", "g", Entry("g1", "g1"), Entry("g2", "g2"), Entry("g3", "g3"))
        };

        // 根目录 3 列、第一层分区内只放得下 2 列
        var rows = FenceSectionLayout.BuildRows(items, depth => depth == 0 ? 3 : 2);
        var tileRows = rows.Where(r => r.Kind == FenceLayoutRowKind.Tiles).Select(r => string.Join(",", r.Items.Select(i => i.Id))).ToArray();

        Assert.Equal(["a,b,c", "g1,g2", "g3"], tileRows);
    }

    [Fact]
    public void BuildRows_Search_ShowsMatchesInsideCollapsedSections_AndHidesOthers()
    {
        var work = Group("w", "工作", Entry("w1", "报价单"), Entry("w2", "合同"));
        work.IsCollapsed = true;
        var items = new List<FenceItem>
        {
            Entry("r1", "报价模板"),
            work,
            Group("p", "照片", Entry("p1", "海边")),
            Group("q", "报价归档", Entry("q1", "旧文件"))
        };

        var rows = FenceSectionLayout.BuildRows(items, _ => 10, filterQuery: "报价");
        var shape = rows.Select(r => $"{r.Kind}:{r.Group?.Id}:{string.Join(",", r.Items.Select(i => i.Id))}").ToArray();

        Assert.Equal(
        [
            "Tiles::r1",
            "SectionHeader:w:",          // 搜索时强制展开，只显示命中项
            "Tiles:w:w1",
            "SectionFooter:w:",
            "SectionHeader:q:",          // 分区名命中：显示其全部内容
            "Tiles:q:q1",
            "SectionFooter:q:"
        ], shape);
        Assert.False(rows[1].IsCollapsed);
    }

    [Fact]
    public void BuildStructure_UsesProvidedDisplayOrder()
    {
        var g = Group("g", "g", Entry("g1", "g1"), Entry("g2", "g2"));
        var items = new List<FenceItem> { Entry("a", "a"), g };

        IReadOnlyList<FenceItem> Reversed(FenceItem? group) =>
            ((IEnumerable<FenceItem>)(group == null ? items : group.Children!)).Reverse().ToList();

        var rows = FenceSectionLayout.BuildStructure(items, Reversed);
        Assert.Equal("g", rows[0].Group?.Id);
        Assert.Equal(["g2", "g1"], rows[1].Items.Select(i => i.Id).ToArray());
        Assert.Equal(["a"], rows[^1].Items.Select(i => i.Id).ToArray());
    }

    [Fact]
    public void CloneItem_PreservesCollapsedState()
    {
        var g = Group("g", "g");
        g.IsCollapsed = true;
        Assert.True(FenceItemHelper.CloneItem(g).IsCollapsed);
    }
}
