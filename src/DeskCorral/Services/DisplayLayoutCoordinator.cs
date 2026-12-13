using System.Windows;
using DeskCorral.Models;

namespace DeskCorral.Services;

/// <summary>
/// 显示拓扑切换时的布局记忆协调器（纯逻辑，便于单元测试）。
/// <para>
/// 核心原则：每个拓扑签名下记住的布局只在“拓扑稳定”时更新。
/// 分辨率切换（例如游戏 4:3 拉伸）期间，系统会在 <c>DisplaySettingsChanged</c> 防抖结束前就把超出新工作区的窗口挤小，
/// 这些被动尺寸变化绝不能写回旧拓扑的布局，否则切回原分辨率时围栏会“短一截 / 长一截”。
/// </para>
/// </summary>
public static class DisplayLayoutCoordinator
{
    /// <summary>
    /// 当前实际显示拓扑与程序正在跟踪的拓扑不一致，说明正处于切换过渡期（防抖尚未处理）。
    /// </summary>
    public static bool IsTransitionPending(string trackedSignature, string liveSignature) =>
        !string.Equals(trackedSignature, liveSignature, StringComparison.Ordinal);

    /// <summary>
    /// 仅在拓扑稳定时，把当前围栏坐标记为该拓扑的稳定布局。过渡期内返回 false 且不做任何修改。
    /// </summary>
    public static bool TryRecordStableLayout(
        IDictionary<string, List<FenceBoundsSnapshot>> layouts,
        string trackedSignature,
        string liveSignature,
        IReadOnlyCollection<FenceData> fences)
    {
        if (string.IsNullOrWhiteSpace(trackedSignature) || fences.Count == 0)
            return false;
        if (IsTransitionPending(trackedSignature, liveSignature))
            return false;

        layouts[trackedSignature] = DisplayTopologyHelper.CaptureSnapshots(fences);
        return true;
    }

    /// <summary>
    /// 处理一次拓扑切换：保留旧拓扑的稳定布局（不重新采样当前已被系统挤压的坐标），
    /// 然后恢复新拓扑的历史布局；新拓扑无历史时把围栏安全拉回可见区域并记录。
    /// 返回坐标或折叠状态被修改过的围栏 ID。
    /// </summary>
    public static HashSet<string> ApplyTopologyChange(
        IDictionary<string, List<FenceBoundsSnapshot>> layouts,
        string oldSignature,
        string newSignature,
        IReadOnlyList<Rect> monitorWorkAreas,
        IReadOnlyCollection<FenceData> fences)
    {
        var changed = new HashSet<string>(StringComparer.Ordinal);

        PreserveStableLayout(layouts, oldSignature, fences);

        if (layouts.TryGetValue(newSignature, out var target) && target.Count > 0)
        {
            foreach (var fence in fences)
            {
                var before = Capture(fence);
                if (!DisplayTopologyHelper.ApplySnapshots([fence], target, monitorWorkAreas).Contains(fence.Id))
                {
                    // 上次处于该拓扑之后才新建的围栏：没有历史坐标，只做越界保护
                    ClampFence(fence, monitorWorkAreas);
                }
                if (!SameBounds(before, Capture(fence)))
                    changed.Add(fence.Id);
            }
        }
        else
        {
            foreach (var fence in fences)
            {
                if (ClampFence(fence, monitorWorkAreas))
                    changed.Add(fence.Id);
            }
        }

        layouts[newSignature] = DisplayTopologyHelper.CaptureSnapshots(fences);
        return changed;
    }

    /// <summary>
    /// 旧拓扑已有稳定布局时原样保留，只为它补齐记录之后才新建的围栏；从未记录过时才采样当前坐标。
    /// </summary>
    private static void PreserveStableLayout(
        IDictionary<string, List<FenceBoundsSnapshot>> layouts,
        string signature,
        IReadOnlyCollection<FenceData> fences)
    {
        if (string.IsNullOrWhiteSpace(signature))
            return;

        if (!layouts.TryGetValue(signature, out var stable) || stable.Count == 0)
        {
            layouts[signature] = DisplayTopologyHelper.CaptureSnapshots(fences);
            return;
        }

        var known = new HashSet<string>(stable.Select(s => s.FenceId), StringComparer.Ordinal);
        var missing = fences.Where(f => !known.Contains(f.Id)).ToList();
        if (missing.Count > 0)
            stable.AddRange(DisplayTopologyHelper.CaptureSnapshots(missing));
    }

    private static bool ClampFence(FenceData fence, IReadOnlyList<Rect> monitorWorkAreas)
    {
        var before = new Rect(fence.Left, fence.Top, fence.Width, fence.Height);
        var clamped = DisplayTopologyHelper.ClampBoundsToMonitors(before, monitorWorkAreas);
        if (SameRect(before, clamped))
            return false;

        fence.Left = clamped.Left;
        fence.Top = clamped.Top;
        fence.Width = clamped.Width;
        fence.Height = clamped.Height;
        return true;
    }

    private static (Rect Bounds, bool RolledUp, bool RollUpUpward, FenceDockEdge DockEdge) Capture(FenceData f) =>
        (new Rect(f.Left, f.Top, f.Width, f.Height),
         f.IsRolledUp,
         f.Kind != FenceKind.Clock && f.RollUpUpward,
         f.Kind != FenceKind.Clock ? f.DockEdge : FenceDockEdge.None);

    private static bool SameBounds(
        (Rect Bounds, bool RolledUp, bool RollUpUpward, FenceDockEdge DockEdge) a,
        (Rect Bounds, bool RolledUp, bool RollUpUpward, FenceDockEdge DockEdge) b) =>
        a.RolledUp == b.RolledUp &&
        a.RollUpUpward == b.RollUpUpward &&
        a.DockEdge == b.DockEdge &&
        SameRect(a.Bounds, b.Bounds);

    private static bool SameRect(Rect a, Rect b) =>
        Math.Abs(a.Left - b.Left) <= 0.5 &&
        Math.Abs(a.Top - b.Top) <= 0.5 &&
        Math.Abs(a.Width - b.Width) <= 0.5 &&
        Math.Abs(a.Height - b.Height) <= 0.5;
}
