using DeskCorral.Models;

namespace DeskCorral.Services;

/// <summary>某一行在某个嵌套分区边框上所处的位置。</summary>
public enum SectionFrameEdge
{
    /// <summary>分区中段：只画左右边。</summary>
    Middle,
    /// <summary>分区顶部（标题行）：上边 + 左右边，上方圆角。</summary>
    Top,
    /// <summary>分区底部（收尾行）：下边 + 左右边，下方圆角。</summary>
    Bottom,
    /// <summary>折叠后的分区：完整四边圆角框。</summary>
    Single
}

public enum FenceLayoutRowKind
{
    /// <summary>一行图标。</summary>
    Tiles,
    /// <summary>嵌套分区（子组）的标题栏。</summary>
    SectionHeader,
    /// <summary>展开但没有内容的分区占位提示。</summary>
    SectionEmpty,
    /// <summary>分区底边收尾。</summary>
    SectionFooter,
    /// <summary>自由画布子围栏延伸滚动区域的透明占位行。</summary>
    CanvasSpacer
}

/// <summary>
/// 围栏内“嵌套分区”布局中的一行。Edges[i] 表示该行在第 i+1 层分区边框上的位置，Edges.Count 即行所处嵌套深度。
/// </summary>
public sealed class FenceLayoutRow
{
    public FenceLayoutRowKind Kind { get; init; }
    public IReadOnlyList<SectionFrameEdge> Edges { get; init; } = [];
    public int Depth => Edges.Count;

    /// <summary>Tiles 行的条目（按显示顺序）。</summary>
    public IReadOnlyList<FenceItem> Items { get; init; } = [];

    /// <summary>
    /// 标题/占位/收尾行：所属分区子组；图标行：直接包含这些图标的子组（根目录为 null）。
    /// </summary>
    public FenceItem? Group { get; init; }

    /// <summary>标题行：该分区当前是否以折叠形态显示。</summary>
    public bool IsCollapsed { get; init; }

    /// <summary>标题行：分区内（含嵌套）普通条目总数。</summary>
    public int EntryCount { get; init; }

    /// <summary>CanvasSpacer 行：撑开虚拟化滚动面板所需的高度（DIP）。</summary>
    public double SpacerHeight { get; init; }
}

/// <summary>
/// 把自定义围栏的条目树展开为“图标行 + 嵌套分区”的扁平行序列（纯逻辑，可单测）。
/// 子组不再是需要点进去的文件夹，而是父围栏中占满整行宽度、带标题与细边框的内嵌小围栏。
/// </summary>
public static class FenceSectionLayout
{
    /// <summary>
    /// 生成与列数无关的结构行：每段连续图标合并为一个 Tiles 行，之后用 <see cref="Rechunk"/> 按列数切分。
    /// </summary>
    /// <param name="childrenOf">返回某子组（null 为根目录）的显示顺序子项；为空时直接使用模型顺序。</param>
    /// <param name="filterQuery">非空时只显示命中的条目及包含命中的分区（分区名命中则显示其全部内容），并强制展开。</param>
    /// <param name="excludeCanvasGroups">为 true 时跳过根目录下的自由画布子围栏（由独立画布层渲染）。</param>
    public static List<FenceLayoutRow> BuildStructure(
        IReadOnlyList<FenceItem> rootItems,
        Func<FenceItem?, IReadOnlyList<FenceItem>>? childrenOf = null,
        string? filterQuery = null,
        bool excludeCanvasGroups = false)
    {
        childrenOf ??= g => g == null ? rootItems : (IReadOnlyList<FenceItem>?)g.Children ?? [];
        string? query = string.IsNullOrWhiteSpace(filterQuery) ? null : filterQuery.Trim();
        var rows = new List<FenceLayoutRow>();
        var visiting = new HashSet<FenceItem>(ReferenceEqualityComparer.Instance);
        EmitLevel(childrenOf(null), depth: 0, owner: null, showAll: query == null, query, childrenOf, rows, visiting, excludeCanvasGroups);
        return rows;
    }

    /// <summary>按每层可容纳的列数把结构行中的图标段切成实际显示行。</summary>
    public static List<FenceLayoutRow> Rechunk(IReadOnlyList<FenceLayoutRow> structure, Func<int, int> columnsForDepth)
    {
        var result = new List<FenceLayoutRow>(structure.Count + 4);
        foreach (var row in structure)
        {
            if (row.Kind != FenceLayoutRowKind.Tiles)
            {
                result.Add(row);
                continue;
            }

            int cols = Math.Max(1, columnsForDepth(row.Depth));
            if (row.Items.Count <= cols)
            {
                result.Add(row);
                continue;
            }

            for (int i = 0; i < row.Items.Count; i += cols)
            {
                result.Add(new FenceLayoutRow
                {
                    Kind = FenceLayoutRowKind.Tiles,
                    Edges = row.Edges,
                    Group = row.Group,
                    Items = row.Items.Skip(i).Take(cols).ToList()
                });
            }
        }
        return result;
    }

    public static List<FenceLayoutRow> BuildRows(
        IReadOnlyList<FenceItem> rootItems,
        Func<int, int> columnsForDepth,
        Func<FenceItem?, IReadOnlyList<FenceItem>>? childrenOf = null,
        string? filterQuery = null) =>
        Rechunk(BuildStructure(rootItems, childrenOf, filterQuery), columnsForDepth);

    private static void EmitLevel(
        IReadOnlyList<FenceItem> items,
        int depth,
        FenceItem? owner,
        bool showAll,
        string? query,
        Func<FenceItem?, IReadOnlyList<FenceItem>> childrenOf,
        List<FenceLayoutRow> rows,
        HashSet<FenceItem> visiting,
        bool excludeCanvasGroups = false)
    {
        var run = new List<FenceItem>();
        foreach (var item in items)
        {
            if (item == null) continue;
            if (!item.IsGroup)
            {
                if (showAll || FenceItemHelper.MatchesQuery(item, query!))
                    run.Add(item);
                continue;
            }

            if (excludeCanvasGroups && depth == 0 && item.HasCanvasBounds)
                continue;

            bool groupShowAll = showAll || FenceItemHelper.MatchesQuery(item, query!);
            if (!groupShowAll && !HasMatchingDescendant(item, query!, visiting))
                continue;

            FlushRun(run, depth, owner, rows);
            EmitSection(item, depth, groupShowAll, query, childrenOf, rows, visiting);
        }
        FlushRun(run, depth, owner, rows);
    }

    private static void EmitSection(
        FenceItem group,
        int parentDepth,
        bool showAll,
        string? query,
        Func<FenceItem?, IReadOnlyList<FenceItem>> childrenOf,
        List<FenceLayoutRow> rows,
        HashSet<FenceItem> visiting)
    {
        if (!visiting.Add(group)) return; // 防御异常配置中的环引用

        bool collapsed = group.IsCollapsed && query == null;
        rows.Add(new FenceLayoutRow
        {
            Kind = FenceLayoutRowKind.SectionHeader,
            Edges = MakeEdges(parentDepth, collapsed ? SectionFrameEdge.Single : SectionFrameEdge.Top),
            Group = group,
            IsCollapsed = collapsed,
            EntryCount = FenceItemHelper.CountDescendantEntries(group)
        });

        if (!collapsed)
        {
            int before = rows.Count;
            EmitLevel(childrenOf(group), parentDepth + 1, group, showAll, query, childrenOf, rows, visiting);
            if (rows.Count == before)
            {
                rows.Add(new FenceLayoutRow
                {
                    Kind = FenceLayoutRowKind.SectionEmpty,
                    Edges = MakeEdges(parentDepth + 1, null),
                    Group = group
                });
            }

            rows.Add(new FenceLayoutRow
            {
                Kind = FenceLayoutRowKind.SectionFooter,
                Edges = MakeEdges(parentDepth, SectionFrameEdge.Bottom),
                Group = group
            });
        }

        visiting.Remove(group);
    }

    private static void FlushRun(List<FenceItem> run, int depth, FenceItem? owner, List<FenceLayoutRow> rows)
    {
        if (run.Count == 0) return;
        rows.Add(new FenceLayoutRow
        {
            Kind = FenceLayoutRowKind.Tiles,
            Edges = MakeEdges(depth, null),
            Group = owner,
            Items = run.ToList()
        });
        run.Clear();
    }

    /// <summary>前 middleCount 层为 Middle；ownEdge 非空时再追加一层自身边框位置。</summary>
    private static SectionFrameEdge[] MakeEdges(int middleCount, SectionFrameEdge? ownEdge)
    {
        var edges = new SectionFrameEdge[middleCount + (ownEdge.HasValue ? 1 : 0)];
        for (int i = 0; i < middleCount; i++) edges[i] = SectionFrameEdge.Middle;
        if (ownEdge.HasValue) edges[^1] = ownEdge.Value;
        return edges;
    }

    private static bool HasMatchingDescendant(FenceItem group, string query, HashSet<FenceItem> visiting)
    {
        if (group.Children == null || !visiting.Add(group)) return false;
        try
        {
            foreach (var child in group.Children)
            {
                if (child == null) continue;
                if (FenceItemHelper.MatchesQuery(child, query)) return true;
                if (child.IsGroup && HasMatchingDescendant(child, query, visiting)) return true;
            }
            return false;
        }
        finally
        {
            visiting.Remove(group);
        }
    }
}
