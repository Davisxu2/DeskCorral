using System.Windows;

namespace DeskCorral.Services;

/// <summary>自由画布子围栏的缩放边缘。</summary>
public enum SubFenceResizeEdge
{
    Left,
    Right,
    Top,
    Bottom,
    TopLeft,
    TopRight,
    BottomLeft,
    BottomRight
}

/// <summary>
/// 父围栏内自由画布子围栏的几何换算（纯逻辑，零 UI 依赖，可单测）。
/// </summary>
public static class CanvasSubFenceGeometry
{
    public const double MinWidth = 140.0;
    public const double MinHeight = 104.0;
    public const double CollapsedHeight = 28.0;
    public const double EdgePadding = 6.0;

    /// <summary>由任意方向拉框的起点和终点得到规范化矩形。</summary>
    public static Rect FromPoints(Point a, Point b) =>
        new(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y));

    /// <summary>
    /// 规范化画布新建尺寸：不足最小尺寸时补足，横向夹紧到父围栏可视宽度，纵向允许向下延伸滚动画布。
    /// </summary>
    public static Rect NormalizeCreateBounds(
        Rect raw,
        double viewportWidth,
        double minWidth = MinWidth,
        double minHeight = MinHeight)
    {
        double safeMinW = Math.Max(40, minWidth);
        double safeMinH = Math.Max(CollapsedHeight, minHeight);
        double maxUsableW = viewportWidth > safeMinW + EdgePadding * 2
            ? viewportWidth - EdgePadding * 2
            : safeMinW;

        double width = Math.Clamp(raw.Width, safeMinW, Math.Max(safeMinW, maxUsableW));
        double height = Math.Max(raw.Height, safeMinH);

        double maxLeft = Math.Max(EdgePadding, viewportWidth - EdgePadding - width);
        double left = Math.Clamp(raw.X, EdgePadding, maxLeft);
        double top = Math.Max(EdgePadding, raw.Y);

        return new Rect(Math.Round(left), Math.Round(top), Math.Round(width), Math.Round(height));
    }

    /// <summary>
    /// 拖动子围栏：可选网格吸附，并夹紧左/上/右边界（纵向允许往下拖动）。
    /// </summary>
    public static Rect ClampMove(
        Rect current,
        double deltaX,
        double deltaY,
        double viewportWidth,
        int snapGridSize = 0)
    {
        double width = Math.Max(40, current.Width);
        double height = Math.Max(CollapsedHeight, current.Height);
        double nextLeft = current.X + deltaX;
        double nextTop = current.Y + deltaY;

        if (snapGridSize > 1)
        {
            nextLeft = Math.Round(nextLeft / snapGridSize) * snapGridSize;
            nextTop = Math.Round(nextTop / snapGridSize) * snapGridSize;
        }

        double maxLeft = Math.Max(EdgePadding, viewportWidth - EdgePadding - width);
        nextLeft = Math.Clamp(nextLeft, EdgePadding, maxLeft);
        nextTop = Math.Max(EdgePadding, nextTop);

        return new Rect(Math.Round(nextLeft), Math.Round(nextTop), Math.Round(width), Math.Round(height));
    }

    /// <summary>
    /// 8 方向缩放子围栏：保持对边锚点不动，强制最小尺寸，横向不超过父围栏可视边界。
    /// </summary>
    public static Rect ComputeResize(
        Rect start,
        SubFenceResizeEdge edge,
        double deltaX,
        double deltaY,
        double viewportWidth,
        double minWidth = MinWidth,
        double minHeight = MinHeight)
    {
        double safeMinW = Math.Max(40, minWidth);
        double safeMinH = Math.Max(CollapsedHeight, minHeight);

        double left = start.Left;
        double top = start.Top;
        double right = start.Right;
        double bottom = start.Bottom;

        double maxRight = Math.Max(EdgePadding + safeMinW, viewportWidth - EdgePadding);

        bool resizeLeft = edge is SubFenceResizeEdge.Left or SubFenceResizeEdge.TopLeft or SubFenceResizeEdge.BottomLeft;
        bool resizeRight = edge is SubFenceResizeEdge.Right or SubFenceResizeEdge.TopRight or SubFenceResizeEdge.BottomRight;
        bool resizeTop = edge is SubFenceResizeEdge.Top or SubFenceResizeEdge.TopLeft or SubFenceResizeEdge.TopRight;
        bool resizeBottom = edge is SubFenceResizeEdge.Bottom or SubFenceResizeEdge.BottomLeft or SubFenceResizeEdge.BottomRight;

        if (resizeLeft)
        {
            double minLeft = Math.Min(EdgePadding, start.Left);
            double maxLeft = Math.Max(minLeft, right - safeMinW);
            left = Math.Clamp(start.Left + deltaX, minLeft, maxLeft);
        }
        else if (resizeRight)
        {
            double minRight = left + safeMinW;
            double clampedMaxRight = Math.Max(minRight, maxRight);
            right = Math.Clamp(start.Right + deltaX, minRight, clampedMaxRight);
        }

        if (resizeTop)
        {
            double minTop = Math.Min(EdgePadding, start.Top);
            double maxTop = Math.Max(minTop, bottom - safeMinH);
            top = Math.Clamp(start.Top + deltaY, minTop, maxTop);
        }
        else if (resizeBottom)
        {
            bottom = Math.Max(top + safeMinH, start.Bottom + deltaY);
        }

        return new Rect(
            Math.Round(left),
            Math.Round(top),
            Math.Round(Math.Max(safeMinW, right - left)),
            Math.Round(Math.Max(safeMinH, bottom - top)));
    }

    /// <summary>计算包含全部自由画布子围栏所需的滚动高度。</summary>
    public static double ComputeRequiredHeight(IEnumerable<Rect> subFenceRects, double baseHeight = 0)
    {
        double maxBottom = 0;
        foreach (var rect in subFenceRects)
        {
            if (rect.Bottom > maxBottom)
                maxBottom = rect.Bottom;
        }
        return maxBottom > 0 ? Math.Max(baseHeight, Math.Ceiling(maxBottom + 14.0)) : baseHeight;
    }
}
