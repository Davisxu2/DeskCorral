using System.Windows;
using DeskCorral.Models;
using DeskCorral.Services;

namespace DeskCorral.Tests;

public sealed class DisplayTopologyHelperTests
{
    [Fact]
    public void BuildSignature_IsDeterministicRegardlessOfMonitorEnumerationOrder()
    {
        var primary = new Rect(0, 0, 1920, 1040);
        var secondary = new Rect(1920, 0, 2560, 1400);

        string sigA = DisplayTopologyHelper.BuildSignature([primary, secondary]);
        string sigB = DisplayTopologyHelper.BuildSignature([secondary, primary]);

        Assert.Equal(sigA, sigB);
        Assert.Equal("1920x1040@0,0|2560x1400@1920,0", sigA);
        Assert.Equal("default", DisplayTopologyHelper.BuildSignature([]));
    }

    [Fact]
    public void ClampBoundsToMonitors_RescuesDisconnectedMonitorFence_AndKeepsVisibleFenceIntact()
    {
        IReadOnlyList<Rect> singleLaptop = [new Rect(0, 0, 1440, 860)];

        var visible = new Rect(120, 80, 360, 240);
        Assert.Equal(visible, DisplayTopologyHelper.ClampBoundsToMonitors(visible, singleLaptop));

        // 模拟副屏断开后遗留在右侧不可见坐标的围栏
        var offScreen = new Rect(2400, 150, 360, 240);
        var rescued = DisplayTopologyHelper.ClampBoundsToMonitors(offScreen, singleLaptop);
        Assert.True(rescued.Left >= 0 && rescued.Right <= 1440);
        Assert.True(rescued.Top >= 0 && rescued.Bottom <= 860);

        // 超出屏幕尺寸的围栏应自动收缩至工作区内
        var huge = new Rect(-500, -200, 2200, 1400);
        var shrunk = DisplayTopologyHelper.ClampBoundsToMonitors(huge, singleLaptop);
        Assert.True(shrunk.Width <= 1440);
        Assert.True(shrunk.Height <= 860);
        Assert.True(shrunk.Left >= 0 && shrunk.Top >= 0);
    }

    [Fact]
    public void CaptureAndApplySnapshots_PreservesRollUpForRegularFences_NeverRollsUpClock_AndClampsOffScreen()
    {
        var fences = new List<FenceData>
        {
            new() { Id = "f1", Kind = FenceKind.Custom, Left = 2000, Top = 120, Width = 360, Height = 260, IsRolledUp = true },
            new() { Id = "c1", Kind = FenceKind.Clock, Left = 40, Top = 40, Width = 336, Height = 160, IsRolledUp = true }
        };

        var snaps = DisplayTopologyHelper.CaptureSnapshots(fences);
        Assert.True(snaps.Single(s => s.FenceId == "f1").IsRolledUp);
        Assert.False(snaps.Single(s => s.FenceId == "c1").IsRolledUp);

        // 强制注入 Clock 的 IsRolledUp=true，验证应用快照时仍然拒绝折叠时钟并拉回单屏
        snaps.Single(s => s.FenceId == "c1").IsRolledUp = true;
        fences[0].Left = 10;
        fences[0].IsRolledUp = false;

        IReadOnlyList<Rect> singleMonitor = [new Rect(0, 0, 1920, 1040)];
        var updated = DisplayTopologyHelper.ApplySnapshots(fences, snaps, singleMonitor);

        Assert.Contains("f1", updated);
        Assert.Contains("c1", updated);
        Assert.True(fences[0].IsRolledUp);
        Assert.True(fences[0].Left + fences[0].Width <= 1920);
        Assert.False(fences[1].IsRolledUp);
    }
}
