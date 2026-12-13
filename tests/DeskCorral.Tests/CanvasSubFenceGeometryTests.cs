using System.Windows;
using DeskCorral.Models;
using DeskCorral.Services;

namespace DeskCorral.Tests;

public sealed class CanvasSubFenceGeometryTests
{
    [Fact]
    public void FromPoints_NormalizesReverseDrag()
    {
        var rect = CanvasSubFenceGeometry.FromPoints(new Point(280, 220), new Point(40, 30));
        Assert.Equal(new Rect(40, 30, 240, 190), rect);
    }

    [Fact]
    public void NormalizeCreateBounds_PreservesUserSizeAboveMinimum_AndEnforcesMinSize()
    {
        var large = CanvasSubFenceGeometry.NormalizeCreateBounds(new Rect(24, 32, 260, 190), viewportWidth: 600);
        Assert.Equal(new Rect(24, 32, 260, 190), large);

        var tiny = CanvasSubFenceGeometry.NormalizeCreateBounds(new Rect(30, 40, 50, 40), viewportWidth: 600);
        Assert.Equal(new Rect(30, 40, CanvasSubFenceGeometry.MinWidth, CanvasSubFenceGeometry.MinHeight), tiny);
    }

    [Fact]
    public void NormalizeCreateBounds_ClampsHorizontalOverflow_AllowsVerticalExtension()
    {
        var nearRight = CanvasSubFenceGeometry.NormalizeCreateBounds(new Rect(380, 500, 200, 150), viewportWidth: 420);
        Assert.Equal(420 - CanvasSubFenceGeometry.EdgePadding, nearRight.Right);
        Assert.Equal(500, nearRight.Top);

        var offTopLeft = CanvasSubFenceGeometry.NormalizeCreateBounds(new Rect(-20, -10, 180, 140), viewportWidth: 420);
        Assert.Equal(CanvasSubFenceGeometry.EdgePadding, offTopLeft.Left);
        Assert.Equal(CanvasSubFenceGeometry.EdgePadding, offTopLeft.Top);
    }

    [Fact]
    public void ClampMove_ClampsEdges_AndSupportsOptionalGridSnap()
    {
        var current = new Rect(40, 50, 200, 150);

        var moved = CanvasSubFenceGeometry.ClampMove(current, 30, 40, viewportWidth: 500);
        Assert.Equal(new Rect(70, 90, 200, 150), moved);

        var clamped = CanvasSubFenceGeometry.ClampMove(current, 400, -100, viewportWidth: 400);
        Assert.Equal(400 - CanvasSubFenceGeometry.EdgePadding - 200, clamped.Left);
        Assert.Equal(CanvasSubFenceGeometry.EdgePadding, clamped.Top);

        var snapped = CanvasSubFenceGeometry.ClampMove(new Rect(18, 22, 200, 150), 17, 13, viewportWidth: 500, snapGridSize: 16);
        Assert.Equal(32, snapped.Left);
        Assert.Equal(32, snapped.Top);
    }

    [Theory]
    [InlineData(SubFenceResizeEdge.Right, 40, 0, 100, 80, 240, 150)]
    [InlineData(SubFenceResizeEdge.Bottom, 0, 50, 100, 80, 200, 200)]
    [InlineData(SubFenceResizeEdge.Left, -30, 0, 70, 80, 230, 150)]
    [InlineData(SubFenceResizeEdge.Top, 0, -25, 100, 55, 200, 175)]
    [InlineData(SubFenceResizeEdge.TopLeft, -20, -20, 80, 60, 220, 170)]
    [InlineData(SubFenceResizeEdge.TopRight, 30, -20, 100, 60, 230, 170)]
    [InlineData(SubFenceResizeEdge.BottomLeft, -20, 30, 80, 80, 220, 180)]
    [InlineData(SubFenceResizeEdge.BottomRight, 30, 30, 100, 80, 230, 180)]
    public void ComputeResize_AllEightDirections_KeepOppositeAnchorFixed(
        SubFenceResizeEdge edge, double dx, double dy,
        double expX, double expY, double expW, double expH)
    {
        var start = new Rect(100, 80, 200, 150);
        var actual = CanvasSubFenceGeometry.ComputeResize(start, edge, dx, dy, viewportWidth: 600);
        Assert.Equal(new Rect(expX, expY, expW, expH), actual);
    }

    [Fact]
    public void ComputeResize_EnforcesMinSizeWithoutMovingOppositeEdge()
    {
        var start = new Rect(100, 80, 200, 150);
        var actual = CanvasSubFenceGeometry.ComputeResize(start, SubFenceResizeEdge.TopLeft, 500, 500, viewportWidth: 600);
        Assert.Equal(start.Right, actual.Right);
        Assert.Equal(start.Bottom, actual.Bottom);
        Assert.Equal(CanvasSubFenceGeometry.MinWidth, actual.Width);
        Assert.Equal(CanvasSubFenceGeometry.MinHeight, actual.Height);
    }

    [Fact]
    public void ComputeRequiredHeight_UsesDeepestBottomPlusPadding()
    {
        Assert.Equal(0, CanvasSubFenceGeometry.ComputeRequiredHeight([]));
        double h = CanvasSubFenceGeometry.ComputeRequiredHeight([new Rect(10, 20, 160, 120), new Rect(200, 250, 180, 140)]);
        Assert.Equal(404, h);
    }

    [Fact]
    public void FenceItem_NormalizeAndClone_PreserveValidCanvasBounds_AndClearInvalid()
    {
        var validCanvas = new FenceItem
        {
            Id = "g1",
            Kind = FenceItemKind.Group,
            DisplayName = "画布子围栏",
            CanvasLeft = 16,
            CanvasTop = 24,
            CanvasWidth = 240,
            CanvasHeight = 180,
            Children = [new FenceItem { Id = "e1", DisplayName = "a", TargetPath = @"C:\a.txt" }]
        };
        var brokenCanvas = new FenceItem
        {
            Id = "g2",
            Kind = FenceItemKind.Group,
            DisplayName = "损坏宽高",
            CanvasLeft = 10,
            CanvasTop = 10,
            CanvasWidth = -5,
            CanvasHeight = 100
        };
        var entryWithCanvas = new FenceItem
        {
            Id = "e2",
            Kind = FenceItemKind.Entry,
            DisplayName = "b",
            TargetPath = @"C:\b.txt",
            CanvasLeft = 10,
            CanvasTop = 10,
            CanvasWidth = 100,
            CanvasHeight = 100
        };

        var items = new List<FenceItem> { validCanvas, brokenCanvas, entryWithCanvas };
        FenceItemHelper.NormalizeItems(items);

        Assert.True(validCanvas.HasCanvasBounds);
        Assert.False(brokenCanvas.HasCanvasBounds);
        Assert.Null(brokenCanvas.CanvasLeft);
        Assert.Null(brokenCanvas.CanvasWidth);
        Assert.Null(entryWithCanvas.CanvasLeft);
        Assert.Null(entryWithCanvas.CanvasWidth);

        var cloned = FenceItemHelper.CloneItem(validCanvas);
        Assert.True(cloned.HasCanvasBounds);
        Assert.Equal(240, cloned.CanvasWidth);
        Assert.Equal(180, cloned.CanvasHeight);
    }

    [Fact]
    public void FenceSectionLayout_ExcludeCanvasGroups_SkipsRootCanvasGroups_ExceptDuringSearch()
    {
        var canvasGroup = new FenceItem
        {
            Id = "cg",
            Kind = FenceItemKind.Group,
            DisplayName = "工具箱",
            CanvasLeft = 20,
            CanvasTop = 20,
            CanvasWidth = 220,
            CanvasHeight = 160,
            Children = [new FenceItem { Id = "c1", DisplayName = "VSCode", TargetPath = @"C:\code.exe" }]
        };
        var inlineGroup = new FenceItem
        {
            Id = "ig",
            Kind = FenceItemKind.Group,
            DisplayName = "文档",
            Children = [new FenceItem { Id = "i1", DisplayName = "笔记", TargetPath = @"C:\note.md" }]
        };
        var rootEntry = new FenceItem { Id = "r1", DisplayName = "计算器", TargetPath = @"C:\calc.exe" };
        var root = new List<FenceItem> { rootEntry, canvasGroup, inlineGroup };

        var normalRows = FenceSectionLayout.BuildStructure(root, excludeCanvasGroups: true);
        Assert.DoesNotContain(normalRows, r => r.Group?.Id == "cg");
        Assert.Contains(normalRows, r => r.Group?.Id == "ig");

        var searchRows = FenceSectionLayout.BuildStructure(root, filterQuery: "VSCode", excludeCanvasGroups: false);
        Assert.Contains(searchRows, r => r.Group?.Id == "cg");
    }

    [Fact]
    public void ComputeResize_NarrowedViewportAndSubPaddingStart_NeverThrowsClampException()
    {
        // 父围栏被缩窄后，偏右放置的子围栏向右拖动缩放不应触发 ArgumentException
        var rightOverflow = new Rect(320, 40, 160, 120);
        var resizedRight = CanvasSubFenceGeometry.ComputeResize(
            rightOverflow, SubFenceResizeEdge.Right, 30, 0, viewportWidth: 360);
        Assert.True(resizedRight.Width >= CanvasSubFenceGeometry.MinWidth);

        // 从 0 起点且最小尺寸的卡片向左/上缩小时，不应因 EdgePadding > right - minWidth 崩溃
        var atOrigin = new Rect(0, 0, CanvasSubFenceGeometry.MinWidth, CanvasSubFenceGeometry.MinHeight);
        var resizedTopLeft = CanvasSubFenceGeometry.ComputeResize(
            atOrigin, SubFenceResizeEdge.TopLeft, 20, 20, viewportWidth: 400);
        Assert.Equal(CanvasSubFenceGeometry.MinWidth, resizedTopLeft.Width);
        Assert.Equal(CanvasSubFenceGeometry.MinHeight, resizedTopLeft.Height);
    }

    [Fact]
    public void CanMoveIntoGroup_BlocksGroupIntoCanvasSubFence_AllowsEntry()
    {
        var canvasGroup = new FenceItem
        {
            Id = "cg",
            Kind = FenceItemKind.Group,
            DisplayName = "画布子围栏",
            CanvasLeft = 20,
            CanvasTop = 20,
            CanvasWidth = 220,
            CanvasHeight = 160,
            Children = []
        };
        var inlineGroup = new FenceItem
        {
            Id = "ig",
            Kind = FenceItemKind.Group,
            DisplayName = "普通子组",
            Children = []
        };
        var entry = new FenceItem { Id = "e1", DisplayName = "app", TargetPath = @"C:\app.exe" };
        var root = new List<FenceItem> { canvasGroup, inlineGroup, entry };

        Assert.False(FenceItemHelper.CanMoveIntoGroup(root, "ig", "cg"));
        Assert.True(FenceItemHelper.CanMoveIntoGroup(root, "e1", "cg"));
    }
}
