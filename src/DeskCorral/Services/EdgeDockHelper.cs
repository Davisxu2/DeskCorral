using System.Windows;
using DeskCorral.Models;

namespace DeskCorral.Services;

/// <summary>
/// 屏幕边缘贴边停靠（Edge-Dock）与底部锚定向上卷帘（RollUpUpward）的纯几何与状态策略（可完整单元测试）。
/// 遵循多显示器防串屏铁律：收起态始终缩为 10 DIP 窄胶囊条留在当前显示器工作区内，绝不向负坐标越屏隐藏。
/// </summary>
public static class EdgeDockHelper
{
    public const double CollapsedStripThicknessDip = 10.0;
    public const double CursorDockMarginDip = 8.0;
    public const double WindowOverhangDockDip = 10.0;
    public const double UndockDragDistanceDip = 26.0;
    public const double DefaultRolledUpHeightDip = 36.0;

    /// <summary>
    /// 拖动松手时判定是否命中当前显示器左/右/上边缘贴边条件（避开底部任务栏）。
    /// </summary>
    public static FenceDockEdge DetectDockEdgeOnDrop(
        Rect windowDip,
        Point cursorDip,
        Rect monitorWorkAreaDip,
        bool enableEdgeDocking)
    {
        if (!enableEdgeDocking || monitorWorkAreaDip.Width < 120 || monitorWorkAreaDip.Height < 120)
            return FenceDockEdge.None;

        bool nearLeft = cursorDip.X <= monitorWorkAreaDip.Left + CursorDockMarginDip ||
                        windowDip.Left <= monitorWorkAreaDip.Left - WindowOverhangDockDip;
        bool nearRight = cursorDip.X >= monitorWorkAreaDip.Right - CursorDockMarginDip ||
                         windowDip.Right >= monitorWorkAreaDip.Right + WindowOverhangDockDip;
        bool nearTop = cursorDip.Y <= monitorWorkAreaDip.Top + CursorDockMarginDip ||
                       windowDip.Top <= monitorWorkAreaDip.Top - WindowOverhangDockDip;

        if (!nearLeft && !nearRight && !nearTop)
            return FenceDockEdge.None;

        double distLeft = Math.Abs(windowDip.Left - monitorWorkAreaDip.Left);
        double distRight = Math.Abs(monitorWorkAreaDip.Right - windowDip.Right);
        double distTop = Math.Abs(windowDip.Top - monitorWorkAreaDip.Top);

        if (nearLeft && (!nearTop || distLeft <= distTop))
            return FenceDockEdge.Left;
        if (nearRight && (!nearTop || distRight <= distTop))
            return FenceDockEdge.Right;
        return nearTop ? FenceDockEdge.Top : FenceDockEdge.None;
    }

    /// <summary>
    /// 判断已贴边展开的围栏拖动松手后是否已拖离边缘足够距离从而解除贴边恢复普通桌面围栏。
    /// </summary>
    public static bool ShouldUndockAfterDrag(Rect draggedBoundsDip, FenceDockEdge currentEdge, Rect monitorWorkAreaDip)
    {
        return currentEdge switch
        {
            FenceDockEdge.Left => draggedBoundsDip.Left > monitorWorkAreaDip.Left + UndockDragDistanceDip,
            FenceDockEdge.Right => draggedBoundsDip.Right < monitorWorkAreaDip.Right - UndockDragDistanceDip,
            FenceDockEdge.Top => draggedBoundsDip.Top > monitorWorkAreaDip.Top + UndockDragDistanceDip,
            _ => false
        };
    }

    /// <summary>
    /// 根据规范展开尺寸与停靠方位，计算滑出展开时紧贴工作区边缘的完整矩形（全量限制在当前屏幕工作区内）。
    /// </summary>
    public static Rect ComputeDockedExpandedBounds(Rect canonicalBounds, FenceDockEdge edge, Rect workArea)
    {
        double w = Math.Clamp(canonicalBounds.Width, 200.0, Math.Max(200.0, workArea.Width));
        double h = Math.Clamp(canonicalBounds.Height, 120.0, Math.Max(120.0, workArea.Height));
        double maxLeft = Math.Max(workArea.Left, workArea.Right - w);
        double maxTop = Math.Max(workArea.Top, workArea.Bottom - h);

        return edge switch
        {
            FenceDockEdge.Left => new Rect(
                Math.Round(workArea.Left),
                Math.Round(Math.Clamp(canonicalBounds.Top, workArea.Top, maxTop)),
                Math.Round(w),
                Math.Round(h)),

            FenceDockEdge.Right => new Rect(
                Math.Round(workArea.Right - w),
                Math.Round(Math.Clamp(canonicalBounds.Top, workArea.Top, maxTop)),
                Math.Round(w),
                Math.Round(h)),

            FenceDockEdge.Top => new Rect(
                Math.Round(Math.Clamp(canonicalBounds.Left, workArea.Left, maxLeft)),
                Math.Round(workArea.Top),
                Math.Round(w),
                Math.Round(h)),

            _ => new Rect(
                Math.Round(Math.Clamp(canonicalBounds.Left, workArea.Left, maxLeft)),
                Math.Round(Math.Clamp(canonicalBounds.Top, workArea.Top, maxTop)),
                Math.Round(w),
                Math.Round(h))
        };
    }

    /// <summary>
    /// 计算贴边收起态（10 DIP 窄胶囊条）矩形，保证严格留在目标显示器工作区内（多屏不串屏）。
    /// </summary>
    public static Rect ComputeDockedCollapsedBounds(Rect canonicalBounds, FenceDockEdge edge, Rect workArea)
    {
        Rect expanded = ComputeDockedExpandedBounds(canonicalBounds, edge, workArea);
        return edge switch
        {
            FenceDockEdge.Left => new Rect(
                workArea.Left,
                expanded.Top,
                CollapsedStripThicknessDip,
                expanded.Height),

            FenceDockEdge.Right => new Rect(
                workArea.Right - CollapsedStripThicknessDip,
                expanded.Top,
                CollapsedStripThicknessDip,
                expanded.Height),

            FenceDockEdge.Top => new Rect(
                expanded.Left,
                workArea.Top,
                expanded.Width,
                CollapsedStripThicknessDip),

            _ => expanded
        };
    }

    /// <summary>
    /// 计算卷帘折叠矩形：默认固定顶边向下展开；启用 rollUpUpward 时固定底边向上收起/展开。
    /// </summary>
    public static Rect ComputeRollUpCollapsedBounds(
        Rect canonicalBounds,
        bool rollUpUpward,
        double collapsedHeight = DefaultRolledUpHeightDip)
    {
        double expandedH = Math.Max(120.0, canonicalBounds.Height);
        double w = Math.Max(200.0, canonicalBounds.Width);
        double top = rollUpUpward
            ? canonicalBounds.Top + expandedH - collapsedHeight
            : canonicalBounds.Top;
        return new Rect(canonicalBounds.Left, top, w, collapsedHeight);
    }

    /// <summary>
    /// 拖动“固定底边向上折叠”状态下的标题条后，根据新顶边坐标反算规范展开态 Data.Top。
    /// </summary>
    public static double ResolveExpandedTopAfterCollapsedDrag(
        double draggedCollapsedTop,
        double canonicalExpandedHeight,
        bool isRolledUp,
        bool rollUpUpward,
        double collapsedHeight = DefaultRolledUpHeightDip)
    {
        if (!isRolledUp || !rollUpUpward)
            return draggedCollapsedTop;

        double expandedH = Math.Max(120.0, canonicalExpandedHeight);
        return draggedCollapsedTop - (expandedH - collapsedHeight);
    }
}
