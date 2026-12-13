using System.Windows;

namespace DeskCorral.Services;

/// <summary>
/// 围栏拖动/缩放时的智能对齐、磁吸吸附、实时参考线计算以及屏幕边界保护算法（纯函数，易于测试）。
/// </summary>
public static class SnapGeometryHelper
{
    public const double EdgeSnapThreshold = 14.0;
    public const double LiveSnapThreshold = 11.0;
    public const double EdgeGap = 12.0;

    [Flags]
    public enum ResizeEdges
    {
        None = 0,
        Left = 1,
        Right = 2,
        Top = 4,
        Bottom = 8
    }

    /// <summary>
    /// 单条对齐辅助线（或等距间隔指示器）。
    /// </summary>
    public sealed record AlignmentGuide(
        bool IsVertical,
        double Position,
        double Start,
        double End,
        string? Label = null,
        bool IsGapIndicator = false);

    public sealed record SnapMoveResult(
        Point Position,
        bool SnappedToNeighborX,
        bool SnappedToNeighborY,
        IReadOnlyList<AlignmentGuide> Guides);

    public sealed record SnapResizeResult(
        Rect Bounds,
        bool SnappedX,
        bool SnappedY,
        IReadOnlyList<AlignmentGuide> Guides);

    /// <summary>
    /// 计算吸附后的目标位置（优先磁吸其他围栏边缘，否则按网格步长对齐，最后约束在工作区内）。
    /// </summary>
    public static Point SnapPosition(
        Rect movingRect,
        IEnumerable<Rect> otherFences,
        Rect workArea,
        bool enableSnap,
        int gridSize)
    {
        var result = SnapMoveWithGuides(
            movingRect,
            otherFences as IReadOnlyList<Rect> ?? otherFences.ToList(),
            workArea,
            enableSnap,
            gridSize,
            gap: EdgeGap,
            applyGridFallback: true,
            snapThreshold: EdgeSnapThreshold);
        return result.Position;
    }

    /// <summary>
    /// 实时拖动智能对齐：择优磁吸其他围栏的边线、中轴线及等距间隔，并返回全部命中的对齐参考线。
    /// 拖动过程中可将 applyGridFallback 设为 false 以获得无卡顿的顺滑手感与清晰磁吸停顿感。
    /// </summary>
    public static SnapMoveResult SnapMoveWithGuides(
        Rect movingRect,
        IReadOnlyList<Rect> otherFences,
        Rect workArea,
        bool enableSnap,
        int gridSize,
        double gap = EdgeGap,
        bool applyGridFallback = false,
        double snapThreshold = LiveSnapThreshold)
    {
        double left = movingRect.Left;
        double top = movingRect.Top;
        bool snappedX = false;
        bool snappedY = false;

        if (enableSnap && otherFences.Count > 0)
        {
            double bestDx = double.MaxValue;
            double? bestLeft = null;

            double bestDy = double.MaxValue;
            double? bestTop = null;

            double movingCenterX = left + movingRect.Width / 2.0;
            double movingCenterY = top + movingRect.Height / 2.0;

            foreach (var other in otherFences)
            {
                // X 方向候选：左对齐、右对齐、中轴对齐、右侧等距、左侧等距、贴边
                ReadOnlySpan<double> candidateLefts =
                [
                    other.Left,
                    other.Right - movingRect.Width,
                    other.Left + (other.Width - movingRect.Width) / 2.0,
                    other.Right + gap,
                    other.Left - gap - movingRect.Width
                ];

                foreach (double candLeft in candidateLefts)
                {
                    double dist = Math.Abs(left - candLeft);
                    if (dist <= snapThreshold && dist < bestDx)
                    {
                        bestDx = dist;
                        bestLeft = candLeft;
                    }
                }

                // Y 方向候选：顶对齐、底对齐、水平中轴对齐、下方等距、上方等距
                ReadOnlySpan<double> candidateTops =
                [
                    other.Top,
                    other.Bottom - movingRect.Height,
                    other.Top + (other.Height - movingRect.Height) / 2.0,
                    other.Bottom + gap,
                    other.Top - gap - movingRect.Height
                ];

                foreach (double candTop in candidateTops)
                {
                    double dist = Math.Abs(top - candTop);
                    if (dist <= snapThreshold && dist < bestDy)
                    {
                        bestDy = dist;
                        bestTop = candTop;
                    }
                }
            }

            if (bestLeft.HasValue)
            {
                left = Math.Round(bestLeft.Value);
                snappedX = true;
            }
            if (bestTop.HasValue)
            {
                top = Math.Round(bestTop.Value);
                snappedY = true;
            }
        }

        if (enableSnap && applyGridFallback)
        {
            int step = Math.Max(4, gridSize);
            if (!snappedX)
                left = Math.Round(left / step) * step;
            if (!snappedY)
                top = Math.Round(top / step) * step;
        }

        // 边界保护：确保标题栏始终留在可见屏幕范围内，防止拖丢
        double minLeft = workArea.Left - movingRect.Width + 80;
        double maxLeft = workArea.Right - 80;
        double minTop = workArea.Top;
        double maxTop = workArea.Bottom - 36;

        left = Math.Clamp(left, minLeft, maxLeft);
        top = Math.Clamp(top, minTop, maxTop);

        var finalRect = new Rect(left, top, movingRect.Width, movingRect.Height);
        var guides = enableSnap
            ? CollectGuidesForRect(finalRect, otherFences, gap)
            : Array.Empty<AlignmentGuide>();

        return new SnapMoveResult(new Point(left, top), snappedX, snappedY, guides);
    }

    /// <summary>
    /// 实时缩放边缘智能对齐：将正在拖动的边线磁吸到其他围栏的对齐边/等距边，并返回参考线。
    /// </summary>
    public static SnapResizeResult SnapResizeWithGuides(
        Rect rawRect,
        ResizeEdges activeEdges,
        IReadOnlyList<Rect> otherFences,
        bool enableSnap,
        double gap = EdgeGap,
        double minWidth = FenceLayoutEngine.DefaultMinWidth,
        double minHeight = FenceLayoutEngine.DefaultMinHeight,
        double snapThreshold = LiveSnapThreshold)
    {
        double left = rawRect.Left;
        double top = rawRect.Top;
        double right = rawRect.Right;
        double bottom = rawRect.Bottom;
        bool snappedX = false;
        bool snappedY = false;

        if (enableSnap && otherFences.Count > 0)
        {
            if (activeEdges.HasFlag(ResizeEdges.Right))
            {
                double bestDist = double.MaxValue;
                double? bestRight = null;
                foreach (var other in otherFences)
                {
                    ReadOnlySpan<double> targets = [other.Right, other.Left, other.Left - gap];
                    foreach (double t in targets)
                    {
                        if (t - left < minWidth) continue;
                        double d = Math.Abs(right - t);
                        if (d <= snapThreshold && d < bestDist)
                        {
                            bestDist = d;
                            bestRight = t;
                        }
                    }
                }
                if (bestRight.HasValue)
                {
                    right = Math.Round(bestRight.Value);
                    snappedX = true;
                }
            }
            else if (activeEdges.HasFlag(ResizeEdges.Left))
            {
                double bestDist = double.MaxValue;
                double? bestLeft = null;
                foreach (var other in otherFences)
                {
                    ReadOnlySpan<double> targets = [other.Left, other.Right, other.Right + gap];
                    foreach (double t in targets)
                    {
                        if (right - t < minWidth) continue;
                        double d = Math.Abs(left - t);
                        if (d <= snapThreshold && d < bestDist)
                        {
                            bestDist = d;
                            bestLeft = t;
                        }
                    }
                }
                if (bestLeft.HasValue)
                {
                    left = Math.Round(bestLeft.Value);
                    snappedX = true;
                }
            }

            if (activeEdges.HasFlag(ResizeEdges.Bottom))
            {
                double bestDist = double.MaxValue;
                double? bestBottom = null;
                foreach (var other in otherFences)
                {
                    ReadOnlySpan<double> targets = [other.Bottom, other.Top, other.Top - gap];
                    foreach (double t in targets)
                    {
                        if (t - top < minHeight) continue;
                        double d = Math.Abs(bottom - t);
                        if (d <= snapThreshold && d < bestDist)
                        {
                            bestDist = d;
                            bestBottom = t;
                        }
                    }
                }
                if (bestBottom.HasValue)
                {
                    bottom = Math.Round(bestBottom.Value);
                    snappedY = true;
                }
            }
            else if (activeEdges.HasFlag(ResizeEdges.Top))
            {
                double bestDist = double.MaxValue;
                double? bestTop = null;
                foreach (var other in otherFences)
                {
                    ReadOnlySpan<double> targets = [other.Top, other.Bottom, other.Bottom + gap];
                    foreach (double t in targets)
                    {
                        if (bottom - t < minHeight) continue;
                        double d = Math.Abs(top - t);
                        if (d <= snapThreshold && d < bestDist)
                        {
                            bestDist = d;
                            bestTop = t;
                        }
                    }
                }
                if (bestTop.HasValue)
                {
                    top = Math.Round(bestTop.Value);
                    snappedY = true;
                }
            }
        }

        var snappedRect = new Rect(left, top, Math.Max(minWidth, right - left), Math.Max(minHeight, bottom - top));
        var guides = enableSnap
            ? CollectGuidesForRect(snappedRect, otherFences, gap, activeEdges)
            : Array.Empty<AlignmentGuide>();

        return new SnapResizeResult(snappedRect, snappedX, snappedY, guides);
    }

    /// <summary>
    /// 收集当前位置与所有其他围栏精确对齐（误差 <= 1.5px）的参考线与等距标签。
    /// </summary>
    public static IReadOnlyList<AlignmentGuide> CollectGuidesForRect(
        Rect rect,
        IReadOnlyList<Rect> otherFences,
        double gap = EdgeGap,
        ResizeEdges? filterEdges = null)
    {
        const double eps = 1.5;
        var guides = new List<AlignmentGuide>();
        double cx = rect.Left + rect.Width / 2.0;
        double cy = rect.Top + rect.Height / 2.0;

        bool checkLeft = !filterEdges.HasValue || filterEdges.Value.HasFlag(ResizeEdges.Left);
        bool checkRight = !filterEdges.HasValue || filterEdges.Value.HasFlag(ResizeEdges.Right);
        bool checkTop = !filterEdges.HasValue || filterEdges.Value.HasFlag(ResizeEdges.Top);
        bool checkBottom = !filterEdges.HasValue || filterEdges.Value.HasFlag(ResizeEdges.Bottom);
        bool checkCenter = !filterEdges.HasValue;

        foreach (var other in otherFences)
        {
            double ocx = other.Left + other.Width / 2.0;
            double ocy = other.Top + other.Height / 2.0;

            double vStart = Math.Min(rect.Top, other.Top) - 10;
            double vEnd = Math.Max(rect.Bottom, other.Bottom) + 10;
            double hStart = Math.Min(rect.Left, other.Left) - 10;
            double hEnd = Math.Max(rect.Right, other.Right) + 10;

            // 垂直对齐线（X 对齐）
            if (checkLeft && Math.Abs(rect.Left - other.Left) <= eps)
                guides.Add(new AlignmentGuide(true, other.Left, vStart, vEnd, "左对齐"));
            if (checkRight && Math.Abs(rect.Right - other.Right) <= eps)
                guides.Add(new AlignmentGuide(true, other.Right, vStart, vEnd, "右对齐"));
            if (checkLeft && Math.Abs(rect.Left - other.Right) <= eps)
                guides.Add(new AlignmentGuide(true, other.Right, vStart, vEnd));
            if (checkRight && Math.Abs(rect.Right - other.Left) <= eps)
                guides.Add(new AlignmentGuide(true, other.Left, vStart, vEnd));
            if (checkCenter && Math.Abs(cx - ocx) <= eps)
                guides.Add(new AlignmentGuide(true, ocx, vStart, vEnd, "居中"));

            // 水平对齐线（Y 对齐）
            if (checkTop && Math.Abs(rect.Top - other.Top) <= eps)
                guides.Add(new AlignmentGuide(false, other.Top, hStart, hEnd, "顶对齐"));
            if (checkBottom && Math.Abs(rect.Bottom - other.Bottom) <= eps)
                guides.Add(new AlignmentGuide(false, other.Bottom, hStart, hEnd, "底对齐"));
            if (checkTop && Math.Abs(rect.Top - other.Bottom) <= eps)
                guides.Add(new AlignmentGuide(false, other.Bottom, hStart, hEnd));
            if (checkBottom && Math.Abs(rect.Bottom - other.Top) <= eps)
                guides.Add(new AlignmentGuide(false, other.Top, hStart, hEnd));
            if (checkCenter && Math.Abs(cy - ocy) <= eps)
                guides.Add(new AlignmentGuide(false, ocy, hStart, hEnd, "居中"));

            // 等距间隔指示器（水平 12px 缝隙）
            double vOverlapStart = Math.Max(rect.Top, other.Top);
            double vOverlapEnd = Math.Min(rect.Bottom, other.Bottom);
            if (vOverlapEnd - vOverlapStart >= 16)
            {
                double midY = (vOverlapStart + vOverlapEnd) / 2.0;
                if (checkLeft && Math.Abs(rect.Left - (other.Right + gap)) <= eps)
                    guides.Add(new AlignmentGuide(false, midY, other.Right, rect.Left, $"{gap:0}px", IsGapIndicator: true));
                else if (checkRight && Math.Abs((other.Left - gap) - rect.Right) <= eps)
                    guides.Add(new AlignmentGuide(false, midY, rect.Right, other.Left, $"{gap:0}px", IsGapIndicator: true));
            }

            // 等距间隔指示器（垂直 12px 缝隙）
            double hOverlapStart = Math.Max(rect.Left, other.Left);
            double hOverlapEnd = Math.Min(rect.Right, other.Right);
            if (hOverlapEnd - hOverlapStart >= 16)
            {
                double midX = (hOverlapStart + hOverlapEnd) / 2.0;
                if (checkTop && Math.Abs(rect.Top - (other.Bottom + gap)) <= eps)
                    guides.Add(new AlignmentGuide(true, midX, other.Bottom, rect.Top, $"{gap:0}px", IsGapIndicator: true));
                else if (checkBottom && Math.Abs((other.Top - gap) - rect.Bottom) <= eps)
                    guides.Add(new AlignmentGuide(true, midX, rect.Bottom, other.Top, $"{gap:0}px", IsGapIndicator: true));
            }
        }

        // 合并同位置重复参考线，保持视觉极简干净
        return MergeDuplicateGuides(guides);
    }

    private static List<AlignmentGuide> MergeDuplicateGuides(List<AlignmentGuide> guides)
    {
        var merged = new List<AlignmentGuide>();
        foreach (var g in guides)
        {
            int idx = merged.FindIndex(m =>
                m.IsVertical == g.IsVertical &&
                m.IsGapIndicator == g.IsGapIndicator &&
                Math.Abs(m.Position - g.Position) <= 1.5);

            if (idx >= 0 && !g.IsGapIndicator)
            {
                var existing = merged[idx];
                merged[idx] = existing with
                {
                    Start = Math.Min(existing.Start, g.Start),
                    End = Math.Max(existing.End, g.End),
                    Label = existing.Label ?? g.Label
                };
            }
            else if (idx < 0)
            {
                merged.Add(g);
            }
        }
        return merged;
    }
}
