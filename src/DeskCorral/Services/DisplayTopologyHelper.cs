using System.Windows;
using DeskCorral.Models;

namespace DeskCorral.Services;

/// <summary>
/// 多显示器拓扑签名、越界保护与布局快照计算辅助类（纯几何逻辑，便于完整单元测试）。
/// </summary>
public static class DisplayTopologyHelper
{
    private const double MinVisibleOverlapWidth = 48.0;
    private const double MinVisibleOverlapHeight = 36.0;

    /// <summary>
    /// 基于当前各显示器工作区生成确定性的拓扑签名（按坐标排序，避免枚举顺序波动）。
    /// </summary>
    public static string BuildSignature(IReadOnlyList<Rect> monitorWorkAreas)
    {
        if (monitorWorkAreas.Count == 0)
            return "default";

        var normalized = monitorWorkAreas
            .Select(r => (
                L: (int)Math.Round(r.Left),
                T: (int)Math.Round(r.Top),
                W: Math.Max(1, (int)Math.Round(r.Width)),
                H: Math.Max(1, (int)Math.Round(r.Height))))
            .OrderBy(m => m.L)
            .ThenBy(m => m.T)
            .ThenBy(m => m.W)
            .ThenBy(m => m.H);

        return string.Join("|", normalized.Select(m => $"{m.W}x{m.H}@{m.L},{m.T}"));
    }

    /// <summary>
    /// 为目标围栏选择最匹配的显示器工作区：优先最大相交面积，其次最近中心点。
    /// </summary>
    public static Rect GetWorkAreaForRect(Rect rect, IReadOnlyList<Rect> monitorWorkAreas)
    {
        if (monitorWorkAreas.Count == 0)
            return new Rect(0, 0, 1920, 1040);

        if (monitorWorkAreas.Count == 1)
            return monitorWorkAreas[0];

        double bestOverlapArea = -1;
        Rect bestMonitor = monitorWorkAreas[0];

        for (int i = 0; i < monitorWorkAreas.Count; i++)
        {
            var m = monitorWorkAreas[i];
            var inter = Rect.Intersect(rect, m);
            if (!inter.IsEmpty && inter.Width > 0 && inter.Height > 0)
            {
                double area = inter.Width * inter.Height;
                if (area > bestOverlapArea)
                {
                    bestOverlapArea = area;
                    bestMonitor = m;
                }
            }
        }

        if (bestOverlapArea > 0)
            return bestMonitor;

        // 完全在所有屏幕外时，选取中心距离最近的显示器
        double cx = rect.Left + rect.Width * 0.5;
        double cy = rect.Top + rect.Height * 0.5;
        double bestDistSq = double.MaxValue;

        for (int i = 0; i < monitorWorkAreas.Count; i++)
        {
            var m = monitorWorkAreas[i];
            double mcx = m.Left + m.Width * 0.5;
            double mcy = m.Top + m.Height * 0.5;
            double dx = cx - mcx;
            double dy = cy - mcy;
            double distSq = dx * dx + dy * dy;
            if (distSq < bestDistSq)
            {
                bestDistSq = distSq;
                bestMonitor = m;
            }
        }

        return bestMonitor;
    }

    /// <summary>
    /// 判断围栏是否已经在某块显示器上有足够可见操作面积；若已漂移到屏外，则平滑拉回最近显示器工作区内。
    /// </summary>
    public static Rect ClampBoundsToMonitors(
        Rect bounds,
        IReadOnlyList<Rect> monitorWorkAreas,
        double minWidth = 200,
        double minHeight = 140)
    {
        if (monitorWorkAreas.Count == 0)
            return bounds;

        double w = Math.Max(minWidth, bounds.Width);
        double h = Math.Max(minHeight, bounds.Height);
        var normalized = new Rect(bounds.Left, bounds.Top, w, h);

        // 只要标题栏区域与主体在任一显示器上可见面积充足，就保持原位不动
        for (int i = 0; i < monitorWorkAreas.Count; i++)
        {
            var m = monitorWorkAreas[i];
            var inter = Rect.Intersect(normalized, m);
            if (!inter.IsEmpty &&
                inter.Width >= Math.Min(MinVisibleOverlapWidth, w) &&
                inter.Height >= Math.Min(MinVisibleOverlapHeight, h) &&
                normalized.Top >= m.Top - 4 &&
                normalized.Top <= m.Bottom - 28)
            {
                return normalized;
            }
        }

        var target = GetWorkAreaForRect(normalized, monitorWorkAreas);
        double clampedW = Math.Min(w, Math.Max(minWidth, target.Width - 16));
        double clampedH = Math.Min(h, Math.Max(minHeight, target.Height - 16));
        double maxLeft = Math.Max(target.Left, target.Right - clampedW);
        double maxTop = Math.Max(target.Top, target.Bottom - clampedH);

        double clampedLeft = Math.Clamp(normalized.Left, target.Left, maxLeft);
        double clampedTop = Math.Clamp(normalized.Top, target.Top, maxTop);

        return new Rect(
            Math.Round(clampedLeft),
            Math.Round(clampedTop),
            Math.Round(clampedW),
            Math.Round(clampedH));
    }

    /// <summary>
    /// 捕获当前所有围栏的布局快照。
    /// </summary>
    public static List<FenceBoundsSnapshot> CaptureSnapshots(IEnumerable<FenceData> fences)
    {
        return fences.Select(f => new FenceBoundsSnapshot
        {
            FenceId = f.Id,
            Left = f.Left,
            Top = f.Top,
            Width = f.Width,
            Height = f.Height,
            IsRolledUp = f.Kind != FenceKind.Clock && f.IsRolledUp,
            RollUpUpward = f.Kind != FenceKind.Clock && f.RollUpUpward,
            DockEdge = f.Kind != FenceKind.Clock ? f.DockEdge : FenceDockEdge.None
        }).ToList();
    }

    /// <summary>
    /// 将指定快照应用到对应围栏（自动按当前显示器工作区进行越界保护），返回被更新的围栏 ID 集合。
    /// </summary>
    public static HashSet<string> ApplySnapshots(
        IEnumerable<FenceData> fences,
        IReadOnlyList<FenceBoundsSnapshot> snapshots,
        IReadOnlyList<Rect> monitorWorkAreas)
    {
        var updated = new HashSet<string>(StringComparer.Ordinal);
        if (snapshots.Count == 0) return updated;

        var map = snapshots
            .Where(s => !string.IsNullOrWhiteSpace(s.FenceId))
            .GroupBy(s => s.FenceId, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        foreach (var fence in fences)
        {
            if (!map.TryGetValue(fence.Id, out var snap))
                continue;

            var clamped = ClampBoundsToMonitors(
                new Rect(snap.Left, snap.Top, snap.Width, snap.Height),
                monitorWorkAreas);

            fence.Left = clamped.Left;
            fence.Top = clamped.Top;
            fence.Width = clamped.Width;
            fence.Height = clamped.Height;
            fence.IsRolledUp = fence.Kind != FenceKind.Clock && snap.IsRolledUp;
            fence.RollUpUpward = fence.Kind != FenceKind.Clock && snap.RollUpUpward;
            fence.DockEdge = fence.Kind != FenceKind.Clock && Enum.IsDefined(snap.DockEdge)
                ? snap.DockEdge
                : FenceDockEdge.None;
            updated.Add(fence.Id);
        }

        return updated;
    }
}
