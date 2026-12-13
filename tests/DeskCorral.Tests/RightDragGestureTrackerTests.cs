using System.Windows;
using DeskCorral.Services;

namespace DeskCorral.Tests;

public sealed class RightDragGestureTrackerTests
{
    private static RightDragGestureTracker NewTracker() => new(thresholdPx: 12);

    private static GestureAction Down(RightDragGestureTracker t, int x = 100, int y = 100, long now = 0,
        bool shell = true, bool mod = false, bool hidden = false, bool injected = false)
        => t.OnRightDown(new PointPx(x, y), shell, mod, hidden, injected, now);

    [Theory]
    [InlineData(false, false, false, false)] // 不在桌面壳层
    [InlineData(true, true, false, false)]   // 按着修饰键
    [InlineData(true, false, true, false)]   // 围栏处于 Quick-Hide
    [InlineData(true, false, false, true)]   // 注入事件
    public void RightDown_PassesThroughWhenNotEligible(bool shell, bool mod, bool hidden, bool injected)
    {
        var t = NewTracker();
        Assert.Equal(GestureAction.PassThrough, Down(t, shell: shell, mod: mod, hidden: hidden, injected: injected));
        Assert.False(t.IsActive);
    }

    [Fact]
    public void RightDown_OnBlankDesktop_IsSwallowedAndPending()
    {
        var t = NewTracker();
        Assert.Equal(GestureAction.Swallow, Down(t));
        Assert.True(t.IsActive);
        Assert.False(t.IsTracking);
    }

    [Fact]
    public void ClickWithoutDrag_ReplaysNativeClick()
    {
        var t = NewTracker();
        Down(t);
        Assert.Equal(GestureAction.PassThrough, t.OnMove(new PointPx(104, 103), 20));
        Assert.Equal(GestureAction.ReplayClick, t.OnRightUp(new PointPx(104, 103), injected: false, 60));
        Assert.False(t.IsActive);
    }

    [Fact]
    public void HitIcon_ReplaysDownAndReturnsToIdle()
    {
        var t = NewTracker();
        Down(t);
        Assert.Equal(GestureAction.ReplayDown, t.OnHitTestResult(hitIcon: true));
        Assert.False(t.IsActive);
        // 之后的真实抬起原样交给 Explorer
        Assert.Equal(GestureAction.PassThrough, t.OnRightUp(new PointPx(100, 100), false, 80));
    }

    [Fact]
    public void BlankConfirmed_DragBeyondThreshold_TracksAndCompletes()
    {
        var t = NewTracker();
        Down(t);
        t.OnHitTestResult(hitIcon: false);
        Assert.Equal(GestureAction.BeginTracking, t.OnMove(new PointPx(130, 100), 30));
        Assert.Equal(GestureAction.UpdateTracking, t.OnMove(new PointPx(300, 250), 40));
        Assert.Equal(GestureAction.Complete, t.OnRightUp(new PointPx(320, 260), false, 90));
        Assert.Equal(new PointPx(100, 100), t.Start);
        Assert.Equal(new PointPx(320, 260), t.Current);
        Assert.False(t.IsActive);
    }

    [Fact]
    public void UnknownHitResult_WaitsForGraceThenTreatsAsBlank()
    {
        var t = NewTracker();
        Down(t, now: 1000);
        Assert.Equal(GestureAction.PassThrough, t.OnMove(new PointPx(150, 100), 1000 + RightDragGestureTracker.HitTestGraceMs - 1));
        Assert.Equal(GestureAction.BeginTracking, t.OnMove(new PointPx(160, 100), 1000 + RightDragGestureTracker.HitTestGraceMs));
        // 迟到的命中结果被忽略
        Assert.Equal(GestureAction.PassThrough, t.OnHitTestResult(hitIcon: true));
        Assert.True(t.IsTracking);
    }

    [Fact]
    public void LeftDownWhileTracking_Cancels()
    {
        var t = NewTracker();
        Down(t);
        t.OnHitTestResult(false);
        t.OnMove(new PointPx(200, 200), 10);
        Assert.Equal(GestureAction.Cancel, t.OnCancelInput());
        Assert.False(t.IsActive);
        Assert.Equal(GestureAction.PassThrough, t.OnRightUp(new PointPx(200, 200), false, 50));
    }

    [Fact]
    public void Tick_ResetsStaleGesture()
    {
        var t = NewTracker();
        Down(t, now: 0);
        Assert.Equal(GestureAction.PassThrough, t.OnTick(RightDragGestureTracker.StaleTimeoutMs - 1));
        Assert.Equal(GestureAction.Cancel, t.OnTick(RightDragGestureTracker.StaleTimeoutMs));
        Assert.False(t.IsActive);
    }

    [Fact]
    public void SlowContinuousDrag_BeyondStaleTimeout_DoesNotCancel()
    {
        var t = NewTracker();
        Down(t, now: 0);
        t.OnHitTestResult(hitIcon: false);
        Assert.Equal(GestureAction.BeginTracking, t.OnMove(new PointPx(130, 100), 1000));
        Assert.Equal(GestureAction.UpdateTracking, t.OnMove(new PointPx(200, 180), 4000));
        Assert.Equal(GestureAction.UpdateTracking, t.OnMove(new PointPx(320, 260), 7000));
        Assert.Equal(GestureAction.PassThrough, t.OnTick(8000));
        Assert.Equal(GestureAction.Complete, t.OnRightUp(new PointPx(350, 280), injected: false, 8500));
        Assert.False(t.IsActive);
    }

    [Fact]
    public void InjectedRightUp_IsAlwaysPassedThrough()
    {
        var t = NewTracker();
        Down(t);
        Assert.Equal(GestureAction.PassThrough, t.OnRightUp(new PointPx(100, 100), injected: true, 10));
        Assert.True(t.IsActive);
    }

    [Theory]
    [InlineData(1, 12)]
    [InlineData(4, 12)]
    [InlineData(8, 16)]
    public void ComputeThreshold_UsesMaxOf12AndDoubleDragMetric(int sysDrag, int expected)
    {
        Assert.Equal(expected, RightDragGestureTracker.ComputeThreshold(sysDrag));
    }

    [Fact]
    public void Geometry_FromPoints_NormalizesReverseDrag()
    {
        Assert.Equal(new Rect(10, 20, 90, 80), RightDragGeometry.FromPoints(new Point(100, 100), new Point(10, 20)));
    }

    [Fact]
    public void Geometry_NormalizeCreateBounds_EnforcesMinimumAndClampsToWorkArea()
    {
        var work = new Rect(0, 0, 1920, 1040);

        var small = RightDragGeometry.NormalizeCreateBounds(new Rect(50, 60, 40, 30), work);
        Assert.Equal(new Rect(50, 60, RightDragGeometry.MinWidth, RightDragGeometry.MinHeight), small);

        var nearEdge = RightDragGeometry.NormalizeCreateBounds(new Rect(1850, 1000, 100, 100), work);
        Assert.Equal(work.Right, nearEdge.Right);
        Assert.Equal(work.Bottom, nearEdge.Bottom);

        var offLeft = RightDragGeometry.NormalizeCreateBounds(new Rect(-80, -30, 400, 300), work);
        Assert.Equal(new Rect(0, 0, 400, 300), offLeft);
    }
}
