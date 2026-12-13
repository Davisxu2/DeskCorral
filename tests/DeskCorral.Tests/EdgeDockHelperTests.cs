using System.Windows;
using DeskCorral.Models;
using DeskCorral.Services;

namespace DeskCorral.Tests;

public sealed class EdgeDockHelperTests
{
    [Fact]
    public void DetectDockEdgeOnDrop_DetectsLeftRightTopAndIgnoresBottomTaskbar()
    {
        var workArea = new Rect(0, 0, 1920, 1032);
        Assert.Equal(FenceDockEdge.Left,
            EdgeDockHelper.DetectDockEdgeOnDrop(new Rect(2, 120, 320, 400), new Point(3, 200), workArea, true));

        Assert.Equal(FenceDockEdge.Right,
            EdgeDockHelper.DetectDockEdgeOnDrop(new Rect(1615, 120, 320, 400), new Point(1918, 220), workArea, true));

        Assert.Equal(FenceDockEdge.Top,
            EdgeDockHelper.DetectDockEdgeOnDrop(new Rect(500, 1, 320, 400), new Point(620, 4), workArea, true));

        // 靠近底边任务栏不进入贴边，桌面中心更不进入
        Assert.Equal(FenceDockEdge.None,
            EdgeDockHelper.DetectDockEdgeOnDrop(new Rect(500, 700, 320, 400), new Point(620, 1030), workArea, true));
        Assert.Equal(FenceDockEdge.None,
            EdgeDockHelper.DetectDockEdgeOnDrop(new Rect(500, 200, 320, 400), new Point(620, 220), workArea, true));
        Assert.Equal(FenceDockEdge.None,
            EdgeDockHelper.DetectDockEdgeOnDrop(new Rect(0, 120, 320, 400), new Point(0, 200), workArea, false));
    }

    [Fact]
    public void ComputeDockedCollapsedBounds_StaysInsideCurrentMonitorAcrossNegativeMultiMonitorCoords()
    {
        // 主屏在右 (0,0,1920,1040)，副屏在左 (-1920,0,1920,1040)
        var mainWork = new Rect(0, 0, 1920, 1040);
        var leftMonWork = new Rect(-1920, 0, 1920, 1040);
        var canonicalOnMainLeft = new Rect(10, 140, 360, 420);

        Rect stripOnMainLeft = EdgeDockHelper.ComputeDockedCollapsedBounds(canonicalOnMainLeft, FenceDockEdge.Left, mainWork);
        // 收起态必须严格留在 mainWork.Left (0.0) 之内，绝不变成负坐标串进左侧副屏！
        Assert.Equal(0.0, stripOnMainLeft.Left);
        Assert.Equal(EdgeDockHelper.CollapsedStripThicknessDip, stripOnMainLeft.Width);
        Assert.True(stripOnMainLeft.Left >= mainWork.Left);

        Rect stripOnLeftMonRight = EdgeDockHelper.ComputeDockedCollapsedBounds(new Rect(-380, 100, 360, 300), FenceDockEdge.Right, leftMonWork);
        Assert.Equal(-EdgeDockHelper.CollapsedStripThicknessDip, stripOnLeftMonRight.Left);
        Assert.Equal(0.0, stripOnLeftMonRight.Right);

        Assert.True(EdgeDockHelper.ShouldUndockAfterDrag(new Rect(40, 140, 360, 420), FenceDockEdge.Left, mainWork));
        Assert.False(EdgeDockHelper.ShouldUndockAfterDrag(new Rect(8, 140, 360, 420), FenceDockEdge.Left, mainWork));
    }

    [Fact]
    public void ComputeRollUpCollapsedBounds_And_ResolveExpandedTop_AnchorBottomEdge()
    {
        var canonical = new Rect(120, 500, 360, 260); // Bottom = 760
        var upwardCollapsed = EdgeDockHelper.ComputeRollUpCollapsedBounds(canonical, rollUpUpward: true, collapsedHeight: 36);
        Assert.Equal(724, upwardCollapsed.Top);
        Assert.Equal(760, upwardCollapsed.Bottom);
        Assert.Equal(36, upwardCollapsed.Height);

        double resolvedExpandedTop = EdgeDockHelper.ResolveExpandedTopAfterCollapsedDrag(
            draggedCollapsedTop: 624,
            canonicalExpandedHeight: 260,
            isRolledUp: true,
            rollUpUpward: true,
            collapsedHeight: 36);
        Assert.Equal(400, resolvedExpandedTop);
    }
}
