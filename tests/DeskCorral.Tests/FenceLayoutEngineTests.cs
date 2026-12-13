using System.Windows;
using DeskCorral.Services;
using Xunit;

namespace DeskCorral.Tests;

public sealed class FenceLayoutEngineTests
{
    private static readonly Rect StandardWorkArea = new(0, 0, 1920, 1040);

    [Fact]
    public void ComputeAutoTileLayout_FourFences_CreatesNonOverlappingTwoByTwoGrid()
    {
        var specs = new List<FenceLayoutEngine.TileFenceSpec>
        {
            new("f1", new Rect(100, 100, 300, 260), false),
            new("f2", new Rect(500, 110, 300, 260), false),
            new("f3", new Rect(120, 460, 300, 260), false),
            new("f4", new Rect(520, 470, 300, 260), false)
        };

        var layout = FenceLayoutEngine.ComputeAutoTileLayout(specs, StandardWorkArea, outerMargin: 18, gap: 12);

        Assert.Equal(4, layout.Count);

        var rects = layout.Values.ToList();
        foreach (var r in rects)
        {
            Assert.True(r.Left >= StandardWorkArea.Left + 18 - 1);
            Assert.True(r.Top >= StandardWorkArea.Top + 18 - 1);
            Assert.True(r.Right <= StandardWorkArea.Right - 18 + 1);
            Assert.True(r.Bottom <= StandardWorkArea.Bottom - 18 + 1);
        }

        // 任意两个围栏之间不得重叠
        for (int i = 0; i < rects.Count; i++)
        {
            for (int j = i + 1; j < rects.Count; j++)
            {
                Assert.False(rects[i].IntersectsWith(rects[j]));
            }
        }
    }

    [Fact]
    public void ComputeCooperativeResize_ExpandingRight_ShrinksRightNeighborAndPreservesGap()
    {
        var oldA = new Rect(18, 18, 600, 480);
        var newA = new Rect(18, 18, 740, 480); // 向右拉宽 140px
        var others = new Dictionary<string, Rect>
        {
            ["B"] = new Rect(630, 18, 600, 480), // 紧邻右侧（间距 12px）
            ["C"] = new Rect(18, 520, 600, 480)  // 位于下方，无垂直重叠，不应受影响
        };

        var adjusted = FenceLayoutEngine.ComputeCooperativeResize(
            "A", oldA, newA, others, rolledUpIds: null, StandardWorkArea, gap: 12);

        Assert.Single(adjusted);
        Assert.True(adjusted.ContainsKey("B"));
        var newB = adjusted["B"];
        Assert.Equal(770, newB.Left);   // 18 + 740 + 12 = 770
        Assert.Equal(1230, newB.Right); // 右锚点保持 630 + 600 = 1230
        Assert.Equal(460, newB.Width);  // 同步缩小 140px
    }

    [Fact]
    public void ComputeCooperativeResize_ShrinkingBack_PullsFlushNeighborAlong()
    {
        var oldA = new Rect(18, 18, 740, 480);
        var newA = new Rect(18, 18, 640, 480); // 向左收窄 100px
        var others = new Dictionary<string, Rect>
        {
            ["B"] = new Rect(770, 18, 460, 480) // 紧贴 12px 缝隙
        };

        var adjusted = FenceLayoutEngine.ComputeCooperativeResize(
            "A", oldA, newA, others, rolledUpIds: null, StandardWorkArea, gap: 12);

        Assert.Single(adjusted);
        var newB = adjusted["B"];
        Assert.Equal(670, newB.Left);   // 18 + 640 + 12 = 670
        Assert.Equal(560, newB.Width);  // 同步拉宽 100px 维持紧贴
    }

    [Fact]
    public void ComputeCooperativeResize_ExpandingDown_RespectsMinHeight()
    {
        var oldA = new Rect(18, 18, 500, 500);
        var newA = new Rect(18, 18, 500, 860);
        var others = new Dictionary<string, Rect>
        {
            ["Bottom"] = new Rect(18, 530, 500, 490) // Bottom = 1020
        };

        var adjusted = FenceLayoutEngine.ComputeCooperativeResize(
            "A", oldA, newA, others, rolledUpIds: null, StandardWorkArea, gap: 12, minHeight: 120);

        Assert.Single(adjusted);
        var newBottom = adjusted["Bottom"];
        Assert.True(newBottom.Height >= 120);
        Assert.Equal(890, newBottom.Top); // 18 + 860 + 12
    }

    [Fact]
    public void ComputeCooperativeResize_PureTranslationWithoutResize_ReturnsEmpty()
    {
        var oldA = new Rect(100, 100, 400, 300);
        var movedA = new Rect(220, 140, 400, 300);
        var others = new Dictionary<string, Rect>
        {
            ["B"] = new Rect(512, 100, 400, 300)
        };

        var adjusted = FenceLayoutEngine.ComputeCooperativeResize(
            "A", oldA, movedA, others, rolledUpIds: null, StandardWorkArea, gap: 12);

        Assert.Empty(adjusted);
    }

    [Fact]
    public void SolveCooperativeResizeFromSnapshot_DragForwardThenBack_RestoresExactSnapshotWithoutDrift()
    {
        var snapshot = new Dictionary<string, Rect>
        {
            ["A"] = new Rect(18, 18, 600, 480),
            ["B"] = new Rect(630, 18, 600, 480)
        };

        // 先大幅向右拉宽 220px
        var step1 = FenceLayoutEngine.SolveCooperativeResizeFromSnapshot(
            "A",
            SnapGeometryHelper.ResizeEdges.Right,
            new Rect(18, 18, 820, 480),
            snapshot,
            rolledUpIds: null,
            StandardWorkArea,
            gap: 12);

        Assert.Equal(820, step1.ClampedDraggedRect.Width);
        Assert.Equal(850, step1.NeighborUpdates["B"].Left);
        Assert.Equal(380, step1.NeighborUpdates["B"].Width);

        // 再拖回原始宽度 600px，B 必须完全复原到初始快照坐标，零漂移
        var step2 = FenceLayoutEngine.SolveCooperativeResizeFromSnapshot(
            "A",
            SnapGeometryHelper.ResizeEdges.Right,
            new Rect(18, 18, 600, 480),
            snapshot,
            rolledUpIds: null,
            StandardWorkArea,
            gap: 12);

        Assert.Equal(snapshot["A"], step2.ClampedDraggedRect);
        Assert.Equal(snapshot["B"], step2.NeighborUpdates["B"]);
    }

    [Fact]
    public void SolveCooperativeResizeFromSnapshot_ThreeFenceChain_PushesAllAndClampsWithoutOverlap()
    {
        var workArea = new Rect(0, 0, 1000, 600);
        var snapshot = new Dictionary<string, Rect>
        {
            ["A"] = new Rect(12, 12, 300, 400),
            ["B"] = new Rect(324, 12, 300, 400),
            ["C"] = new Rect(636, 12, 300, 400)
        };

        // 极端拉伸 A 至 950px 宽，链式压缩 B、C 至最小宽度 200px 并在屏幕右边界精准限位
        var result = FenceLayoutEngine.SolveCooperativeResizeFromSnapshot(
            "A",
            SnapGeometryHelper.ResizeEdges.Right,
            new Rect(12, 12, 950, 400),
            snapshot,
            rolledUpIds: null,
            workArea,
            gap: 12,
            minWidth: 200);

        var rectA = result.ClampedDraggedRect;
        var rectB = result.NeighborUpdates["B"];
        var rectC = result.NeighborUpdates["C"];

        Assert.True(rectB.Width >= 200);
        Assert.True(rectC.Width >= 200);
        Assert.True(rectC.Right <= workArea.Right + 0.5);
        Assert.Equal(rectA.Right + 12, rectB.Left, precision: 3);
        Assert.Equal(rectB.Right + 12, rectC.Left, precision: 3);
        Assert.False(rectA.IntersectsWith(rectB));
        Assert.False(rectB.IntersectsWith(rectC));
    }

    [Fact]
    public void SolveCooperativeResizeFromSnapshot_TwoStackedNeighborsOnRight_BothShrinkAndPullBackTogether()
    {
        // 左侧高围栏 A 紧贴右侧上下叠放的两个围栏 B1、B2
        var snapshot = new Dictionary<string, Rect>
        {
            ["A"] = new Rect(18, 18, 500, 900),
            ["B1"] = new Rect(530, 18, 500, 444),
            ["B2"] = new Rect(530, 474, 500, 444)
        };

        // 1) 向右拉宽 140px：B1 和 B2 必须同时向右同步缩小，不能只识别 B1
        var pushed = FenceLayoutEngine.SolveCooperativeResizeFromSnapshot(
            "A",
            SnapGeometryHelper.ResizeEdges.Right,
            new Rect(18, 18, 640, 900),
            snapshot,
            rolledUpIds: null,
            StandardWorkArea,
            gap: 12);

        Assert.Equal(670, pushed.NeighborUpdates["B1"].Left);
        Assert.Equal(360, pushed.NeighborUpdates["B1"].Width);
        Assert.Equal(670, pushed.NeighborUpdates["B2"].Left);
        Assert.Equal(360, pushed.NeighborUpdates["B2"].Width);

        // 2) 向左收窄 100px：B1 和 B2 必须同时向左平滑跟回
        var pulled = FenceLayoutEngine.SolveCooperativeResizeFromSnapshot(
            "A",
            SnapGeometryHelper.ResizeEdges.Right,
            new Rect(18, 18, 400, 900),
            snapshot,
            rolledUpIds: null,
            StandardWorkArea,
            gap: 12);

        Assert.Equal(430, pulled.NeighborUpdates["B1"].Left);
        Assert.Equal(600, pulled.NeighborUpdates["B1"].Width);
        Assert.Equal(430, pulled.NeighborUpdates["B2"].Left);
        Assert.Equal(600, pulled.NeighborUpdates["B2"].Width);
    }

    [Fact]
    public void SolveCooperativeResizeFromSnapshot_TwoByTwoGridCornerDrag_PushesDiagonalNeighborWithoutOverlap()
    {
        var workArea = new Rect(0, 0, 2048, 1104);
        var snapshot = new Dictionary<string, Rect>
        {
            ["TL"] = new Rect(18, 18, 1000, 528),
            ["TR"] = new Rect(1030, 18, 1000, 528),
            ["BL"] = new Rect(18, 558, 1000, 528),
            ["BR"] = new Rect(1030, 558, 1000, 528)
        };

        // 拉动左上角围栏的右下角，同时侵入 TR、BL 和斜对角 BR
        var result = FenceLayoutEngine.SolveCooperativeResizeFromSnapshot(
            "TL",
            SnapGeometryHelper.ResizeEdges.Right | SnapGeometryHelper.ResizeEdges.Bottom,
            new Rect(18, 18, 1200, 680),
            snapshot,
            rolledUpIds: null,
            workArea,
            gap: 12);

        var tl = result.ClampedDraggedRect;
        var tr = result.NeighborUpdates["TR"];
        var bl = result.NeighborUpdates["BL"];
        var br = result.NeighborUpdates["BR"];

        Assert.False(tl.IntersectsWith(tr));
        Assert.False(tl.IntersectsWith(bl));
        Assert.False(tl.IntersectsWith(br));
        Assert.Equal(tl.Right + 12, tr.Left);
        Assert.Equal(tl.Right + 12, br.Left);
        Assert.Equal(tl.Bottom + 12, bl.Top);
    }
}
