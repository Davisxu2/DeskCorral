using System.Windows;
using DeskCorral.Models;
using DeskCorral.Services;

namespace DeskCorral.Tests;

public sealed class DisplayLayoutCoordinatorTests
{
    private static readonly IReadOnlyList<Rect> Wide = [new Rect(0, 0, 1920, 1040)];
    private static readonly IReadOnlyList<Rect> Stretched = [new Rect(0, 0, 1440, 1040)];

    private static readonly string WideSig = DisplayTopologyHelper.BuildSignature(Wide);
    private static readonly string StretchedSig = DisplayTopologyHelper.BuildSignature(Stretched);

    private static List<FenceData> CreateFences() =>
    [
        new FenceData { Id = "left", Left = 40, Top = 40, Width = 420, Height = 300 },
        new FenceData { Id = "right", Left = 1500, Top = 60, Width = 380, Height = 520 },
        new FenceData { Id = "wide", Left = 200, Top = 600, Width = 1600, Height = 360 }
    ];

    private static List<(double L, double T, double W, double H)> BoundsOf(IEnumerable<FenceData> fences) =>
        fences.Select(f => (f.Left, f.Top, f.Width, f.Height)).ToList();

    /// <summary>
    /// 模拟系统在防抖结束前把超出新工作区的窗口挤压进屏幕（被动变化直接改写了围栏数据）。
    /// </summary>
    private static void SimulateOsSqueeze(IEnumerable<FenceData> fences, IReadOnlyList<Rect> monitors)
    {
        foreach (var f in fences)
        {
            var r = DisplayTopologyHelper.ClampBoundsToMonitors(new Rect(f.Left, f.Top, f.Width, f.Height), monitors);
            f.Left = r.Left - 7;
            f.Top = r.Top;
            f.Width = r.Width - 13;
            f.Height = r.Height;
        }
    }

    [Fact]
    public void RoundTrip_StretchedResolutionTenTimes_RestoresOriginalLayoutExactly()
    {
        var fences = CreateFences();
        var expected = BoundsOf(fences);
        var layouts = new Dictionary<string, List<FenceBoundsSnapshot>>();
        Assert.True(DisplayLayoutCoordinator.TryRecordStableLayout(layouts, WideSig, WideSig, fences));

        for (int i = 0; i < 10; i++)
        {
            // 进入 4:3 拉伸：防抖前系统先挤压窗口，且过渡期内的保存请求被拒绝
            SimulateOsSqueeze(fences, Stretched);
            Assert.False(DisplayLayoutCoordinator.TryRecordStableLayout(layouts, WideSig, StretchedSig, fences));
            DisplayLayoutCoordinator.ApplyTopologyChange(layouts, WideSig, StretchedSig, Stretched, fences);

            foreach (var f in fences)
            {
                // 越界保护规则：已有足够可见面积的围栏保持原位，否则拉回；结果必须已是“安全”状态
                var bounds = new Rect(f.Left, f.Top, f.Width, f.Height);
                Assert.Equal(bounds, DisplayTopologyHelper.ClampBoundsToMonitors(bounds, Stretched));
            }

            // 退出游戏切回原分辨率
            DisplayLayoutCoordinator.ApplyTopologyChange(layouts, StretchedSig, WideSig, Wide, fences);
            Assert.Equal(expected, BoundsOf(fences));
        }
    }

    [Fact]
    public void ApplyTopologyChange_DoesNotOverwriteStableLayoutOfOldTopology()
    {
        var fences = CreateFences();
        var layouts = new Dictionary<string, List<FenceBoundsSnapshot>>();
        DisplayLayoutCoordinator.TryRecordStableLayout(layouts, WideSig, WideSig, fences);
        var stableBefore = layouts[WideSig].Select(s => (s.FenceId, s.Left, s.Top, s.Width, s.Height)).ToList();

        SimulateOsSqueeze(fences, Stretched);
        DisplayLayoutCoordinator.ApplyTopologyChange(layouts, WideSig, StretchedSig, Stretched, fences);

        var stableAfter = layouts[WideSig].Select(s => (s.FenceId, s.Left, s.Top, s.Width, s.Height)).ToList();
        Assert.Equal(stableBefore, stableAfter);
        Assert.True(layouts.ContainsKey(StretchedSig));
    }

    [Fact]
    public void ApplyTopologyChange_RestoresUserEditsMadeWhileInOtherTopology()
    {
        var fences = CreateFences();
        var layouts = new Dictionary<string, List<FenceBoundsSnapshot>>();
        DisplayLayoutCoordinator.TryRecordStableLayout(layouts, WideSig, WideSig, fences);

        DisplayLayoutCoordinator.ApplyTopologyChange(layouts, WideSig, StretchedSig, Stretched, fences);
        // 用户在拉伸分辨率下手动挪动了围栏（拓扑稳定，正常记录）
        fences[0].Left = 300;
        Assert.True(DisplayLayoutCoordinator.TryRecordStableLayout(layouts, StretchedSig, StretchedSig, fences));

        DisplayLayoutCoordinator.ApplyTopologyChange(layouts, StretchedSig, WideSig, Wide, fences);
        Assert.Equal(40, fences[0].Left);

        DisplayLayoutCoordinator.ApplyTopologyChange(layouts, WideSig, StretchedSig, Stretched, fences);
        Assert.Equal(300, fences[0].Left);
    }

    [Fact]
    public void ApplyTopologyChange_FenceCreatedAfterLastRecord_IsKeptAndClamped()
    {
        var fences = CreateFences();
        var layouts = new Dictionary<string, List<FenceBoundsSnapshot>>();
        DisplayLayoutCoordinator.TryRecordStableLayout(layouts, WideSig, WideSig, fences);
        DisplayLayoutCoordinator.ApplyTopologyChange(layouts, WideSig, StretchedSig, Stretched, fences);
        DisplayLayoutCoordinator.ApplyTopologyChange(layouts, StretchedSig, WideSig, Wide, fences);

        // 在宽屏下新建了一个靠右的围栏，但还没来得及记录稳定布局
        var late = new FenceData { Id = "late", Left = 1600, Top = 100, Width = 300, Height = 200 };
        fences.Add(late);

        DisplayLayoutCoordinator.ApplyTopologyChange(layouts, WideSig, StretchedSig, Stretched, fences);
        var lateBounds = new Rect(late.Left, late.Top, late.Width, late.Height);
        Assert.Equal(lateBounds, DisplayTopologyHelper.ClampBoundsToMonitors(lateBounds, Stretched));
        Assert.Contains(layouts[WideSig], s => s.FenceId == "late" && s.Left == 1600);

        DisplayLayoutCoordinator.ApplyTopologyChange(layouts, StretchedSig, WideSig, Wide, fences);
        Assert.Equal(1600, late.Left);
    }

    [Fact]
    public void TryRecordStableLayout_RejectsDuringTransitionAndEmptyInput()
    {
        var layouts = new Dictionary<string, List<FenceBoundsSnapshot>>();
        Assert.False(DisplayLayoutCoordinator.TryRecordStableLayout(layouts, WideSig, StretchedSig, CreateFences()));
        Assert.False(DisplayLayoutCoordinator.TryRecordStableLayout(layouts, WideSig, WideSig, []));
        Assert.False(DisplayLayoutCoordinator.TryRecordStableLayout(layouts, "", "", CreateFences()));
        Assert.Empty(layouts);

        Assert.True(DisplayLayoutCoordinator.IsTransitionPending(WideSig, StretchedSig));
        Assert.False(DisplayLayoutCoordinator.IsTransitionPending(WideSig, WideSig));
    }

    [Fact]
    public void ApplyTopologyChange_ReportsChangedWhenOnlyDockEdgeOrRollUpUpwardDiffers()
    {
        var fences = new List<FenceData>
        {
            new()
            {
                Id = "edge-fence",
                Left = 20,
                Top = 100,
                Width = 320,
                Height = 240,
                DockEdge = FenceDockEdge.Left,
                RollUpUpward = true
            }
        };
        var layouts = new Dictionary<string, List<FenceBoundsSnapshot>>();
        Assert.True(DisplayLayoutCoordinator.TryRecordStableLayout(layouts, WideSig, WideSig, fences));

        // 切至 Stretched 拓扑后，用户在内存改了 DockEdge 与 RollUpUpward 但保持坐标与高度不变
        DisplayLayoutCoordinator.ApplyTopologyChange(layouts, WideSig, StretchedSig, Stretched, fences);
        fences[0].DockEdge = FenceDockEdge.None;
        fences[0].RollUpUpward = false;
        DisplayLayoutCoordinator.TryRecordStableLayout(layouts, StretchedSig, StretchedSig, fences);

        // 切回 Wide 时，即使坐标一致，仅因 DockEdge/RollUpUpward 还原也必须计入 changed
        var changed = DisplayLayoutCoordinator.ApplyTopologyChange(layouts, StretchedSig, WideSig, Wide, fences);
        Assert.Contains("edge-fence", changed);
        Assert.Equal(FenceDockEdge.Left, fences[0].DockEdge);
        Assert.True(fences[0].RollUpUpward);
    }
}
