using System.Windows;

namespace DeskCorral.Services;

/// <summary>
/// 桌面围栏自动排布与联动缩放纯几何引擎（无 UI 依赖，便于单元测试与维护）。
/// </summary>
public static class FenceLayoutEngine
{
    public const double DefaultMinWidth = 200.0;
    public const double DefaultMinHeight = 120.0;
    private const double SeamTolerance = 16.0;
    private const double PerpendicularOverlapThreshold = 16.0;
    private const double OverlapRecoveryAllowance = 28.0;

    public sealed record TileFenceSpec(string Id, Rect CurrentBounds, bool IsRolledUp);

    /// <summary>
    /// 将所有围栏以苹果 Bento 风格等距网格整齐排布在工作区内，避免任何重叠。
    /// 保留用户大致的从上到下、从左到右阅读顺序。
    /// </summary>
    public static Dictionary<string, Rect> ComputeAutoTileLayout(
        IReadOnlyList<TileFenceSpec> fences,
        Rect workArea,
        double outerMargin = 18.0,
        double gap = 12.0,
        double minWidth = DefaultMinWidth,
        double minHeight = DefaultMinHeight)
    {
        var result = new Dictionary<string, Rect>(StringComparer.Ordinal);
        if (fences.Count == 0) return result;

        // 按大致行（Y 分桶 80px）再按 X 排序，保持原有视觉顺序
        var ordered = fences
            .OrderBy(f => Math.Round(f.CurrentBounds.Top / 80.0))
            .ThenBy(f => f.CurrentBounds.Left)
            .ToList();

        double usableWidth = Math.Max(minWidth, workArea.Width - outerMargin * 2);
        double usableHeight = Math.Max(minHeight, workArea.Height - outerMargin * 2);

        int count = ordered.Count;
        int cols = ChooseOptimalColumns(count, usableWidth, usableHeight, minWidth, gap);
        int rows = (int)Math.Ceiling(count / (double)cols);

        double cellHeight = Math.Max(minHeight, (usableHeight - gap * (rows - 1)) / rows);

        int idx = 0;
        for (int r = 0; r < rows; r++)
        {
            int itemsInRow = Math.Min(cols, count - idx);
            double cellWidth = Math.Max(minWidth, (usableWidth - gap * (itemsInRow - 1)) / itemsInRow);
            double y = Math.Round(workArea.Top + outerMargin + r * (cellHeight + gap));

            for (int c = 0; c < itemsInRow; c++)
            {
                var spec = ordered[idx++];
                double x = Math.Round(workArea.Left + outerMargin + c * (cellWidth + gap));

                // 末列/末行对齐精确右/下边距，消除浮点像素累计误差
                double w = (c == itemsInRow - 1)
                    ? Math.Max(minWidth, Math.Round(workArea.Right - outerMargin - x))
                    : Math.Round(cellWidth);
                double h = (r == rows - 1)
                    ? Math.Max(minHeight, Math.Round(workArea.Bottom - outerMargin - y))
                    : Math.Round(cellHeight);

                result[spec.Id] = new Rect(x, y, w, h);
            }
        }

        return result;
    }

    private static int ChooseOptimalColumns(int count, double usableWidth, double usableHeight, double minWidth, double gap)
    {
        if (count <= 1) return 1;
        if (count == 2) return usableWidth >= minWidth * 2 + gap ? 2 : 1;
        if (count == 3) return usableWidth >= minWidth * 3 + gap * 2 ? 3 : 2;
        if (count == 4) return 2;

        int maxCols = Math.Max(1, (int)Math.Floor((usableWidth + gap) / (minWidth + gap)));
        int idealCols = (int)Math.Ceiling(Math.Sqrt(count * (usableWidth / Math.Max(1.0, usableHeight))));
        return Math.Clamp(idealCols, 2, Math.Min(count, maxCols));
    }

    public sealed record CooperativeResizeSolution(
        Rect ClampedDraggedRect,
        IReadOnlyDictionary<string, Rect> NeighborUpdates);

    /// <summary>
    /// 基于「缩放开始瞬间快照」的弹性链式联动缩放求解器：
    /// - 全程从初始快照解算，彻底消除逐帧累计漂移，来回拖动 100% 可逆还原；
    /// - 朝相邻围栏扩张时，支持整行/整列弹性链式压缩，到达最小尺寸与工作区边界时反推限位，杜绝重叠错位；
    /// - 往回收缩时，紧贴共享缝隙的相邻围栏同步平滑跟回，保持等距整齐排布。
    /// </summary>
    public static CooperativeResizeSolution SolveCooperativeResizeFromSnapshot(
        string resizedId,
        SnapGeometryHelper.ResizeEdges activeEdges,
        Rect desiredRect,
        IReadOnlyDictionary<string, Rect> initialSnapshot,
        IReadOnlySet<string>? rolledUpIds,
        Rect workArea,
        double gap = 12.0,
        double minWidth = DefaultMinWidth,
        double minHeight = DefaultMinHeight)
    {
        var resultNeighbors = new Dictionary<string, Rect>(Math.Max(0, initialSnapshot.Count - 1), StringComparer.Ordinal);
        if (!initialSnapshot.TryGetValue(resizedId, out var initDragged))
        {
            return new CooperativeResizeSolution(desiredRect, resultNeighbors);
        }

        // 复用线程局部排序与边沿缓冲，消除 120Hz 联动缩放热路径上的每帧 LINQ 与字典堆分配
        var scratchIds = t_scratchOrderedIds ??= new List<string>(16);
        var scratchRequired = t_scratchRequiredEdges ??= new Dictionary<string, double>(16, StringComparer.Ordinal);
        scratchIds.Clear();

        // 先将其他围栏初始化为快照原位，确保来回拖拽时能干净回弹
        foreach (var (id, rect) in initialSnapshot)
        {
            if (id != resizedId)
            {
                resultNeighbors[id] = rect;
                scratchIds.Add(id);
            }
        }

        double left = desiredRect.Left;
        double right = Math.Max(left + minWidth, desiredRect.Right);
        double top = desiredRect.Top;
        double bottom = Math.Max(top + minHeight, desiredRect.Bottom);

        // 计算本次拖拽在垂直/水平方向覆盖的有效跨度（支持拖四角时同时识别斜对角围栏）
        double activeSpanTop = Math.Min(initDragged.Top, top);
        double activeSpanBottom = Math.Max(initDragged.Bottom, bottom);
        double activeSpanLeft = Math.Min(initDragged.Left, left);
        double activeSpanRight = Math.Max(initDragged.Right, right);

        // 1) 右边界拖动
        if (activeEdges.HasFlag(SnapGeometryHelper.ResizeEdges.Right))
        {
            right = SolveRight2D(
                initDragged, activeSpanTop, activeSpanBottom, right, resultNeighbors, scratchIds, scratchRequired, workArea, gap, minWidth);
            right = Math.Max(left + minWidth, right);
            activeSpanRight = Math.Max(initDragged.Right, right);
        }

        // 2) 左边界拖动
        if (activeEdges.HasFlag(SnapGeometryHelper.ResizeEdges.Left))
        {
            left = SolveLeft2D(
                initDragged, activeSpanTop, activeSpanBottom, left, resultNeighbors, scratchIds, scratchRequired, workArea, gap, minWidth);
            left = Math.Min(right - minWidth, left);
            activeSpanLeft = Math.Min(initDragged.Left, left);
        }

        // 3) 下边界拖动
        if (activeEdges.HasFlag(SnapGeometryHelper.ResizeEdges.Bottom))
        {
            bottom = SolveBottom2D(
                initDragged, activeSpanLeft, activeSpanRight, bottom, resultNeighbors, scratchIds, scratchRequired, rolledUpIds, workArea, gap, minHeight);
            bottom = Math.Max(top + minHeight, bottom);
        }

        // 4) 上边界拖动
        if (activeEdges.HasFlag(SnapGeometryHelper.ResizeEdges.Top))
        {
            top = SolveTop2D(
                initDragged, activeSpanLeft, activeSpanRight, top, resultNeighbors, scratchIds, scratchRequired, rolledUpIds, workArea, gap, minHeight);
            top = Math.Min(bottom - minHeight, top);
        }

        scratchIds.Clear();
        scratchRequired.Clear();

        var clamped = new Rect(
            Math.Round(left),
            Math.Round(top),
            Math.Max(minWidth, Math.Round(right - left)),
            Math.Max(minHeight, Math.Round(bottom - top)));

        return new CooperativeResizeSolution(clamped, resultNeighbors);
    }

    [ThreadStatic]
    private static List<string>? t_scratchOrderedIds;

    [ThreadStatic]
    private static Dictionary<string, double>? t_scratchRequiredEdges;

    private static bool IsRightNeighborOf(Rect source, Rect candidate, double minWidth)
    {
        double srcCenterX = (source.Left + source.Right) * 0.5;
        double candCenterX = (candidate.Left + candidate.Right) * 0.5;
        return candidate.Left >= source.Right - OverlapRecoveryAllowance ||
               (candCenterX > srcCenterX && candidate.Left >= source.Left + minWidth * 0.45);
    }

    private static bool IsLeftNeighborOf(Rect source, Rect candidate, double minWidth)
    {
        double srcCenterX = (source.Left + source.Right) * 0.5;
        double candCenterX = (candidate.Left + candidate.Right) * 0.5;
        return candidate.Right <= source.Left + OverlapRecoveryAllowance ||
               (candCenterX < srcCenterX && candidate.Right <= source.Right - minWidth * 0.45);
    }

    private static bool IsBottomNeighborOf(Rect source, Rect candidate, double minHeight)
    {
        double srcCenterY = (source.Top + source.Bottom) * 0.5;
        double candCenterY = (candidate.Top + candidate.Bottom) * 0.5;
        return candidate.Top >= source.Bottom - OverlapRecoveryAllowance ||
               (candCenterY > srcCenterY && candidate.Top >= source.Top + minHeight * 0.45);
    }

    private static bool IsTopNeighborOf(Rect source, Rect candidate, double minHeight)
    {
        double srcCenterY = (source.Top + source.Bottom) * 0.5;
        double candCenterY = (candidate.Top + candidate.Bottom) * 0.5;
        return candidate.Bottom <= source.Top + OverlapRecoveryAllowance ||
               (candCenterY < srcCenterY && candidate.Bottom <= source.Bottom - minHeight * 0.45);
    }

    private static double SolveRight2D(
        Rect initDragged,
        double activeSpanTop,
        double activeSpanBottom,
        double targetRight,
        Dictionary<string, Rect> neighbors,
        List<string> orderedIds,
        Dictionary<string, double> requiredLeft,
        Rect workArea,
        double gap,
        double minWidth)
    {
        double delta = targetRight - initDragged.Right;
        if (delta > 0.5)
        {
            orderedIds.Sort((a, b) =>
            {
                var ra = neighbors[a];
                var rb = neighbors[b];
                int cmp = ra.Left.CompareTo(rb.Left);
                return cmp != 0 ? cmp : ra.Top.CompareTo(rb.Top);
            });
            double overflow = SimulateRightPush2D(
                initDragged, activeSpanTop, activeSpanBottom, targetRight, neighbors, orderedIds, requiredLeft, gap, minWidth, workArea.Right, apply: false);
            double clampedRight = Math.Max(initDragged.Right, targetRight - overflow);
            _ = SimulateRightPush2D(
                initDragged, activeSpanTop, activeSpanBottom, clampedRight, neighbors, orderedIds, requiredLeft, gap, minWidth, workArea.Right, apply: true);
            return clampedRight;
        }

        if (delta < -0.5)
        {
            // 往回收缩时，同步跟回所有与原右边缘共缝的相邻围栏（不仅限于第一个）
            for (int i = 0; i < orderedIds.Count; i++)
            {
                string id = orderedIds[i];
                var r = neighbors[id];
                if (VerticalOverlap(initDragged.Top, initDragged.Bottom, r.Top, r.Bottom) < PerpendicularOverlapThreshold)
                    continue;
                if (Math.Abs(r.Left - (initDragged.Right + gap)) <= SeamTolerance)
                {
                    double newLeft = Math.Round(targetRight + gap);
                    double newWidth = Math.Max(minWidth, Math.Round(r.Right - newLeft));
                    neighbors[id] = new Rect(newLeft, r.Top, newWidth, r.Height);
                }
            }
        }

        return Math.Min(targetRight, workArea.Right);
    }

    private static double SimulateRightPush2D(
        Rect initDragged,
        double activeSpanTop,
        double activeSpanBottom,
        double targetRight,
        Dictionary<string, Rect> neighbors,
        List<string> orderedIds,
        Dictionary<string, double> requiredLeft,
        double gap,
        double minWidth,
        double maxRightBound,
        bool apply)
    {
        double pushEdge = Math.Round(targetRight + gap);
        double maxOverflow = Math.Max(0, targetRight - maxRightBound);

        requiredLeft.Clear();
        for (int i = 0; i < orderedIds.Count; i++)
        {
            string id = orderedIds[i];
            var r = neighbors[id];
            requiredLeft[id] = r.Left;

            if (VerticalOverlap(activeSpanTop, activeSpanBottom, r.Top, r.Bottom) >= PerpendicularOverlapThreshold &&
                IsRightNeighborOf(initDragged, r, minWidth) &&
                pushEdge > r.Left)
            {
                requiredLeft[id] = pushEdge;
            }
        }

        for (int i = 0; i < orderedIds.Count; i++)
        {
            string id = orderedIds[i];
            var r = neighbors[id];
            double reqLeft = requiredLeft[id];
            if (reqLeft <= r.Left + 0.01) continue;

            double newLeft = Math.Round(reqLeft);
            double remainingWidth = r.Right - newLeft;
            double newWidth;
            double newRight;

            if (remainingWidth >= minWidth)
            {
                newWidth = Math.Round(remainingWidth);
                newRight = newLeft + newWidth;
            }
            else
            {
                newWidth = minWidth;
                newRight = newLeft + minWidth;
                maxOverflow = Math.Max(maxOverflow, newRight - maxRightBound);

                // 已经压缩到最小宽度，向右侧所有垂直重叠的下游围栏继续传导推力
                double cascadeEdge = Math.Round(newRight + gap);
                for (int j = 0; j < orderedIds.Count; j++)
                {
                    string otherId = orderedIds[j];
                    if (otherId == id) continue;
                    var other = neighbors[otherId];
                    if (other.Left < r.Left - 0.5) continue;
                    if (VerticalOverlap(r.Top, r.Bottom, other.Top, other.Bottom) < PerpendicularOverlapThreshold) continue;
                    if (!IsRightNeighborOf(r, other, minWidth)) continue;

                    if (cascadeEdge > requiredLeft[otherId])
                    {
                        requiredLeft[otherId] = cascadeEdge;
                    }
                }
            }

            if (apply)
            {
                neighbors[id] = new Rect(newLeft, r.Top, newWidth, r.Height);
            }
        }

        return maxOverflow;
    }

    private static double SolveLeft2D(
        Rect initDragged,
        double activeSpanTop,
        double activeSpanBottom,
        double targetLeft,
        Dictionary<string, Rect> neighbors,
        List<string> orderedIds,
        Dictionary<string, double> requiredRight,
        Rect workArea,
        double gap,
        double minWidth)
    {
        double delta = targetLeft - initDragged.Left;
        if (delta < -0.5)
        {
            orderedIds.Sort((a, b) =>
            {
                var ra = neighbors[a];
                var rb = neighbors[b];
                int cmp = rb.Right.CompareTo(ra.Right);
                return cmp != 0 ? cmp : ra.Top.CompareTo(rb.Top);
            });
            double overflow = SimulateLeftPush2D(
                initDragged, activeSpanTop, activeSpanBottom, targetLeft, neighbors, orderedIds, requiredRight, gap, minWidth, workArea.Left, apply: false);
            double clampedLeft = Math.Min(initDragged.Left, targetLeft + overflow);
            _ = SimulateLeftPush2D(
                initDragged, activeSpanTop, activeSpanBottom, clampedLeft, neighbors, orderedIds, requiredRight, gap, minWidth, workArea.Left, apply: true);
            return clampedLeft;
        }

        if (delta > 0.5)
        {
            for (int i = 0; i < orderedIds.Count; i++)
            {
                string id = orderedIds[i];
                var r = neighbors[id];
                if (VerticalOverlap(initDragged.Top, initDragged.Bottom, r.Top, r.Bottom) < PerpendicularOverlapThreshold)
                    continue;
                if (Math.Abs((r.Right + gap) - initDragged.Left) <= SeamTolerance)
                {
                    double newRight = Math.Round(targetLeft - gap);
                    double newWidth = Math.Max(minWidth, Math.Round(newRight - r.Left));
                    neighbors[id] = new Rect(r.Left, r.Top, newWidth, r.Height);
                }
            }
        }

        return Math.Max(targetLeft, workArea.Left);
    }

    private static double SimulateLeftPush2D(
        Rect initDragged,
        double activeSpanTop,
        double activeSpanBottom,
        double targetLeft,
        Dictionary<string, Rect> neighbors,
        List<string> orderedIds,
        Dictionary<string, double> requiredRight,
        double gap,
        double minWidth,
        double minLeftBound,
        bool apply)
    {
        double pushEdge = Math.Round(targetLeft - gap);
        double maxOverflow = Math.Max(0, minLeftBound - targetLeft);

        requiredRight.Clear();
        for (int i = 0; i < orderedIds.Count; i++)
        {
            string id = orderedIds[i];
            var r = neighbors[id];
            requiredRight[id] = r.Right;

            if (VerticalOverlap(activeSpanTop, activeSpanBottom, r.Top, r.Bottom) >= PerpendicularOverlapThreshold &&
                IsLeftNeighborOf(initDragged, r, minWidth) &&
                pushEdge < r.Right)
            {
                requiredRight[id] = pushEdge;
            }
        }

        for (int i = 0; i < orderedIds.Count; i++)
        {
            string id = orderedIds[i];
            var r = neighbors[id];
            double reqRight = requiredRight[id];
            if (reqRight >= r.Right - 0.01) continue;

            double newRight = Math.Round(reqRight);
            double remainingWidth = newRight - r.Left;
            double newLeft;
            double newWidth;

            if (remainingWidth >= minWidth)
            {
                newWidth = Math.Round(remainingWidth);
                newLeft = r.Left;
            }
            else
            {
                newWidth = minWidth;
                newLeft = newRight - minWidth;
                maxOverflow = Math.Max(maxOverflow, minLeftBound - newLeft);

                double cascadeEdge = Math.Round(newLeft - gap);
                for (int j = 0; j < orderedIds.Count; j++)
                {
                    string otherId = orderedIds[j];
                    if (otherId == id) continue;
                    var other = neighbors[otherId];
                    if (other.Right > r.Right + 0.5) continue;
                    if (VerticalOverlap(r.Top, r.Bottom, other.Top, other.Bottom) < PerpendicularOverlapThreshold) continue;
                    if (!IsLeftNeighborOf(r, other, minWidth)) continue;

                    if (cascadeEdge < requiredRight[otherId])
                    {
                        requiredRight[otherId] = cascadeEdge;
                    }
                }
            }

            if (apply)
            {
                neighbors[id] = new Rect(newLeft, r.Top, newWidth, r.Height);
            }
        }

        return maxOverflow;
    }

    private static double SolveBottom2D(
        Rect initDragged,
        double activeSpanLeft,
        double activeSpanRight,
        double targetBottom,
        Dictionary<string, Rect> neighbors,
        List<string> orderedIds,
        Dictionary<string, double> requiredTop,
        IReadOnlySet<string>? rolledUpIds,
        Rect workArea,
        double gap,
        double minHeight)
    {
        double delta = targetBottom - initDragged.Bottom;
        if (delta > 0.5)
        {
            orderedIds.Sort((a, b) =>
            {
                var ra = neighbors[a];
                var rb = neighbors[b];
                int cmp = ra.Top.CompareTo(rb.Top);
                return cmp != 0 ? cmp : ra.Left.CompareTo(rb.Left);
            });
            double overflow = SimulateBottomPush2D(
                initDragged, activeSpanLeft, activeSpanRight, targetBottom, neighbors, orderedIds, requiredTop, rolledUpIds, gap, minHeight, workArea.Bottom, apply: false);
            double clampedBottom = Math.Max(initDragged.Bottom, targetBottom - overflow);
            _ = SimulateBottomPush2D(
                initDragged, activeSpanLeft, activeSpanRight, clampedBottom, neighbors, orderedIds, requiredTop, rolledUpIds, gap, minHeight, workArea.Bottom, apply: true);
            return clampedBottom;
        }

        if (delta < -0.5)
        {
            for (int i = 0; i < orderedIds.Count; i++)
            {
                string id = orderedIds[i];
                var r = neighbors[id];
                if (HorizontalOverlap(initDragged.Left, initDragged.Right, r.Left, r.Right) < PerpendicularOverlapThreshold)
                    continue;
                if (Math.Abs(r.Top - (initDragged.Bottom + gap)) <= SeamTolerance)
                {
                    double newTop = Math.Round(targetBottom + gap);
                    if (rolledUpIds != null && rolledUpIds.Contains(id))
                    {
                        neighbors[id] = new Rect(r.Left, newTop, r.Width, r.Height);
                    }
                    else
                    {
                        double newHeight = Math.Max(minHeight, Math.Round(r.Bottom - newTop));
                        neighbors[id] = new Rect(r.Left, newTop, r.Width, newHeight);
                    }
                }
            }
        }

        return Math.Min(targetBottom, workArea.Bottom);
    }

    private static double SimulateBottomPush2D(
        Rect initDragged,
        double activeSpanLeft,
        double activeSpanRight,
        double targetBottom,
        Dictionary<string, Rect> neighbors,
        List<string> orderedIds,
        Dictionary<string, double> requiredTop,
        IReadOnlySet<string>? rolledUpIds,
        double gap,
        double minHeight,
        double maxBottomBound,
        bool apply)
    {
        double pushEdge = Math.Round(targetBottom + gap);
        double maxOverflow = Math.Max(0, targetBottom - maxBottomBound);

        requiredTop.Clear();
        for (int i = 0; i < orderedIds.Count; i++)
        {
            string id = orderedIds[i];
            var r = neighbors[id];
            requiredTop[id] = r.Top;

            if (HorizontalOverlap(activeSpanLeft, activeSpanRight, r.Left, r.Right) >= PerpendicularOverlapThreshold &&
                IsBottomNeighborOf(initDragged, r, minHeight) &&
                pushEdge > r.Top)
            {
                requiredTop[id] = pushEdge;
            }
        }

        for (int i = 0; i < orderedIds.Count; i++)
        {
            string id = orderedIds[i];
            var r = neighbors[id];
            double reqTop = requiredTop[id];
            if (reqTop <= r.Top + 0.01) continue;

            bool isRolledUp = rolledUpIds != null && rolledUpIds.Contains(id);
            double newTop = Math.Round(reqTop);
            double newHeight;
            double newBottom;

            if (!isRolledUp && r.Bottom - newTop >= minHeight)
            {
                newHeight = Math.Round(r.Bottom - newTop);
                newBottom = newTop + newHeight;
            }
            else
            {
                newHeight = isRolledUp ? r.Height : minHeight;
                newBottom = newTop + newHeight;
                maxOverflow = Math.Max(maxOverflow, newBottom - maxBottomBound);

                double cascadeEdge = Math.Round(newBottom + gap);
                for (int j = 0; j < orderedIds.Count; j++)
                {
                    string otherId = orderedIds[j];
                    if (otherId == id) continue;
                    var other = neighbors[otherId];
                    if (other.Top < r.Top - 0.5) continue;
                    if (HorizontalOverlap(r.Left, r.Right, other.Left, other.Right) < PerpendicularOverlapThreshold) continue;
                    if (!IsBottomNeighborOf(r, other, minHeight)) continue;

                    if (cascadeEdge > requiredTop[otherId])
                    {
                        requiredTop[otherId] = cascadeEdge;
                    }
                }
            }

            if (apply)
            {
                neighbors[id] = new Rect(r.Left, newTop, r.Width, newHeight);
            }
        }

        return maxOverflow;
    }

    private static double SolveTop2D(
        Rect initDragged,
        double activeSpanLeft,
        double activeSpanRight,
        double targetTop,
        Dictionary<string, Rect> neighbors,
        List<string> orderedIds,
        Dictionary<string, double> requiredBottom,
        IReadOnlySet<string>? rolledUpIds,
        Rect workArea,
        double gap,
        double minHeight)
    {
        double delta = targetTop - initDragged.Top;
        if (delta < -0.5)
        {
            orderedIds.Sort((a, b) =>
            {
                var ra = neighbors[a];
                var rb = neighbors[b];
                int cmp = rb.Bottom.CompareTo(ra.Bottom);
                return cmp != 0 ? cmp : ra.Left.CompareTo(rb.Left);
            });
            double overflow = SimulateTopPush2D(
                initDragged, activeSpanLeft, activeSpanRight, targetTop, neighbors, orderedIds, requiredBottom, rolledUpIds, gap, minHeight, workArea.Top, apply: false);
            double clampedTop = Math.Min(initDragged.Top, targetTop + overflow);
            _ = SimulateTopPush2D(
                initDragged, activeSpanLeft, activeSpanRight, clampedTop, neighbors, orderedIds, requiredBottom, rolledUpIds, gap, minHeight, workArea.Top, apply: true);
            return clampedTop;
        }

        if (delta > 0.5)
        {
            for (int i = 0; i < orderedIds.Count; i++)
            {
                string id = orderedIds[i];
                var r = neighbors[id];
                if (HorizontalOverlap(initDragged.Left, initDragged.Right, r.Left, r.Right) < PerpendicularOverlapThreshold)
                    continue;
                if (Math.Abs((r.Bottom + gap) - initDragged.Top) <= SeamTolerance)
                {
                    double newBottom = Math.Round(targetTop - gap);
                    if (rolledUpIds != null && rolledUpIds.Contains(id))
                    {
                        neighbors[id] = new Rect(r.Left, newBottom - r.Height, r.Width, r.Height);
                    }
                    else
                    {
                        double newHeight = Math.Max(minHeight, Math.Round(newBottom - r.Top));
                        neighbors[id] = new Rect(r.Left, r.Top, r.Width, newHeight);
                    }
                }
            }
        }

        return Math.Max(targetTop, workArea.Top);
    }

    private static double SimulateTopPush2D(
        Rect initDragged,
        double activeSpanLeft,
        double activeSpanRight,
        double targetTop,
        Dictionary<string, Rect> neighbors,
        List<string> orderedIds,
        Dictionary<string, double> requiredBottom,
        IReadOnlySet<string>? rolledUpIds,
        double gap,
        double minHeight,
        double minTopBound,
        bool apply)
    {
        double pushEdge = Math.Round(targetTop - gap);
        double maxOverflow = Math.Max(0, minTopBound - targetTop);

        requiredBottom.Clear();
        for (int i = 0; i < orderedIds.Count; i++)
        {
            string id = orderedIds[i];
            var r = neighbors[id];
            requiredBottom[id] = r.Bottom;

            if (HorizontalOverlap(activeSpanLeft, activeSpanRight, r.Left, r.Right) >= PerpendicularOverlapThreshold &&
                IsTopNeighborOf(initDragged, r, minHeight) &&
                pushEdge < r.Bottom)
            {
                requiredBottom[id] = pushEdge;
            }
        }

        for (int i = 0; i < orderedIds.Count; i++)
        {
            string id = orderedIds[i];
            var r = neighbors[id];
            double reqBottom = requiredBottom[id];
            if (reqBottom >= r.Bottom - 0.01) continue;

            bool isRolledUp = rolledUpIds != null && rolledUpIds.Contains(id);
            double newBottom = Math.Round(reqBottom);
            double newTop;
            double newHeight;

            if (!isRolledUp && newBottom - r.Top >= minHeight)
            {
                newHeight = Math.Round(newBottom - r.Top);
                newTop = r.Top;
            }
            else
            {
                newHeight = isRolledUp ? r.Height : minHeight;
                newTop = newBottom - newHeight;
                maxOverflow = Math.Max(maxOverflow, minTopBound - newTop);

                double cascadeEdge = Math.Round(newTop - gap);
                for (int j = 0; j < orderedIds.Count; j++)
                {
                    string otherId = orderedIds[j];
                    if (otherId == id) continue;
                    var other = neighbors[otherId];
                    if (other.Bottom > r.Bottom + 0.5) continue;
                    if (HorizontalOverlap(r.Left, r.Right, other.Left, other.Right) < PerpendicularOverlapThreshold) continue;
                    if (!IsTopNeighborOf(r, other, minHeight)) continue;

                    if (cascadeEdge < requiredBottom[otherId])
                    {
                        requiredBottom[otherId] = cascadeEdge;
                    }
                }
            }

            if (apply)
            {
                neighbors[id] = new Rect(r.Left, newTop, r.Width, newHeight);
            }
        }

        return maxOverflow;
    }

    private static double VerticalOverlap(double aTop, double aBottom, double bTop, double bBottom) =>
        Math.Min(aBottom, bBottom) - Math.Max(aTop, bTop);

    private static double HorizontalOverlap(double aLeft, double aRight, double bLeft, double bRight) =>
        Math.Min(aRight, bRight) - Math.Max(aLeft, bLeft);

    /// <summary>
    /// 兼容旧签名的单步联动缩放入口（内部委托给快照求解器）。
    /// </summary>
    public static Dictionary<string, Rect> ComputeCooperativeResize(
        string resizedId,
        Rect oldRect,
        Rect newRect,
        IReadOnlyDictionary<string, Rect> otherFences,
        IReadOnlySet<string>? rolledUpIds,
        Rect workArea,
        double gap = 12.0,
        double minWidth = DefaultMinWidth,
        double minHeight = DefaultMinHeight)
    {
        var updated = new Dictionary<string, Rect>(StringComparer.Ordinal);
        if (otherFences.Count == 0) return updated;

        bool widthChanged = Math.Abs(newRect.Width - oldRect.Width) > 0.5;
        bool heightChanged = Math.Abs(newRect.Height - oldRect.Height) > 0.5;
        if (!widthChanged && !heightChanged)
            return updated;

        var edges = SnapGeometryHelper.ResizeEdges.None;
        if (widthChanged && Math.Abs(newRect.Right - oldRect.Right) > 0.5) edges |= SnapGeometryHelper.ResizeEdges.Right;
        if (widthChanged && Math.Abs(newRect.Left - oldRect.Left) > 0.5) edges |= SnapGeometryHelper.ResizeEdges.Left;
        if (heightChanged && Math.Abs(newRect.Bottom - oldRect.Bottom) > 0.5) edges |= SnapGeometryHelper.ResizeEdges.Bottom;
        if (heightChanged && Math.Abs(newRect.Top - oldRect.Top) > 0.5) edges |= SnapGeometryHelper.ResizeEdges.Top;
        if (edges == SnapGeometryHelper.ResizeEdges.None) return updated;

        var snapshot = new Dictionary<string, Rect>(otherFences, StringComparer.Ordinal)
        {
            [resizedId] = oldRect
        };

        var solution = SolveCooperativeResizeFromSnapshot(
            resizedId, edges, newRect, snapshot, rolledUpIds, workArea, gap, minWidth, minHeight);

        foreach (var (id, rect) in solution.NeighborUpdates)
        {
            if (otherFences.TryGetValue(id, out var orig) &&
                (Math.Abs(rect.Left - orig.Left) > 0.5 ||
                 Math.Abs(rect.Top - orig.Top) > 0.5 ||
                 Math.Abs(rect.Width - orig.Width) > 0.5 ||
                 Math.Abs(rect.Height - orig.Height) > 0.5))
            {
                updated[id] = rect;
            }
        }

        return updated;
    }
}
