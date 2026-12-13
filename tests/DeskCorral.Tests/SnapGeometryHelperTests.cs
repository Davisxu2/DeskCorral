using System.Windows;
using DeskCorral.Services;

namespace DeskCorral.Tests;

public sealed class SnapGeometryHelperTests
{
    private static readonly Rect Screen = new(0, 0, 1920, 1040);

    [Fact]
    public void SnapPosition_SnapsToGridWhenNoNeighborsClose()
    {
        var moving = new Rect(103, 209, 300, 200);
        var snapped = SnapGeometryHelper.SnapPosition(moving, [], Screen, enableSnap: true, gridSize: 16);

        Assert.Equal(96, snapped.X);
        Assert.Equal(208, snapped.Y);
    }

    [Fact]
    public void SnapPosition_MagneticallyAlignsToNeighborEdgeWithGap()
    {
        var neighbor = new Rect(100, 100, 300, 200); // Right = 400
        // 拖到 400 + 12 (EdgeGap) = 412 附近（416 在 14px 阈值内）
        var moving = new Rect(416, 105, 300, 200);

        var snapped = SnapGeometryHelper.SnapPosition(moving, [neighbor], Screen, enableSnap: true, gridSize: 16);

        Assert.Equal(412, snapped.X);
        Assert.Equal(100, snapped.Y);
    }

    [Fact]
    public void SnapPosition_ClampsOffScreenTitleBarBackIntoWorkArea()
    {
        var moving = new Rect(2500, -50, 300, 200);
        var snapped = SnapGeometryHelper.SnapPosition(moving, [], Screen, enableSnap: false, gridSize: 16);

        Assert.Equal(1920 - 80, snapped.X);
        Assert.Equal(0, snapped.Y);
    }

    [Fact]
    public void SnapMoveWithGuides_EmitsAlignmentAndSpacingGuidesWhenSnappedToNeighbor()
    {
        var neighbor = new Rect(100, 100, 300, 200); // Right = 400
        var moving = new Rect(415, 103, 300, 200);

        var res = SnapGeometryHelper.SnapMoveWithGuides(
            moving, [neighbor], Screen, enableSnap: true, gridSize: 16, gap: 12, applyGridFallback: false);

        Assert.Equal(412, res.Position.X);
        Assert.Equal(100, res.Position.Y);
        Assert.True(res.SnappedToNeighborX);
        Assert.True(res.SnappedToNeighborY);
        Assert.Contains(res.Guides, g => g.IsGapIndicator && g.Label == "12px");
        Assert.Contains(res.Guides, g => !g.IsGapIndicator && !g.IsVertical);
    }

    [Fact]
    public void SnapResizeWithGuides_AlignsRightEdgeToOtherRowFence()
    {
        var lowerFence = new Rect(100, 420, 450, 200); // Right = 550
        var resizing = new Rect(100, 100, 444, 200);   // Right = 544，距离 550 仅 6px

        var res = SnapGeometryHelper.SnapResizeWithGuides(
            resizing,
            SnapGeometryHelper.ResizeEdges.Right,
            [lowerFence],
            enableSnap: true,
            gap: 12);

        Assert.Equal(550, res.Bounds.Right);
        Assert.Contains(res.Guides, g => g.IsVertical && !g.IsGapIndicator);
    }
}
