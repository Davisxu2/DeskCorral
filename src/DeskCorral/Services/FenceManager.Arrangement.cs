using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using DeskCorral.Models;
using DeskCorral.Native;
using DeskCorral.Views;
using Application = System.Windows.Application;

namespace DeskCorral.Services;

public sealed partial class FenceManager
{
    public IEnumerable<Rect> GetOtherFenceRects(string excludeFenceId)
    {
        foreach (var (id, window) in _windows)
        {
            if (id == excludeFenceId || !window.IsVisible || window.IsEdgeDocked) continue;
            yield return new Rect(window.Left, window.Top, window.ActualWidth, window.ActualHeight);
        }
    }

    private sealed class AutoArrangeTrack
    {
        public required FenceWindow Window { get; init; }
        public required Rect Start { get; init; }
        public required Rect Target { get; init; }
        public required double TargetExpandedHeight { get; init; }
        public required double DelayMs { get; init; }
        public bool Finished { get; set; }
        public bool HasLastOp { get; set; }
        public Win32Interop.WindowBoundsOp LastOp { get; set; }
    }

    private void CancelAutoArrangeAnimation()
    {
        if (_autoArrangeRenderHandler != null)
        {
            CompositionTarget.Rendering -= _autoArrangeRenderHandler;
            _autoArrangeRenderHandler = null;
            foreach (var win in _windows.Values)
            {
                win.SetFastBackdropDuringMotion(false);
            }
        }
    }

    /// <summary>
    /// 一键将当前所有围栏整齐排布在桌面工作区网格中：
    /// 单一 VSync (CompositionTarget.Rendering) 驱动 + BeginDeferWindowPos 整批原子提交，60/120/144Hz 满帧丝滑。
    /// </summary>
    public void AutoArrangeFences()
    {
        if (_windows.Count == 0) return;

        CancelAutoArrangeAnimation();

        var specs = _windows.Values
            .Where(w => !w.IsEdgeDocked)
            .Select(w => new FenceLayoutEngine.TileFenceSpec(w.Data.Id, w.GetCurrentEffectiveBounds(), w.Data.IsRolledUp))
            .ToList();
        if (specs.Count == 0) return;

        var workArea = SystemParameters.WorkArea;
        int gap = Math.Clamp(Settings.LayoutGap, 4, 32);
        var layout = FenceLayoutEngine.ComputeAutoTileLayout(specs, workArea, outerMargin: 18, gap: gap);

        if (Settings.AreFencesHidden)
        {
            ToggleQuickHide();
        }

        var tracks = new List<AutoArrangeTrack>(layout.Count);
        int idx = 0;
        foreach (var (id, bounds) in layout)
        {
            if (!_windows.TryGetValue(id, out var win)) continue;
            win.CancelActiveGeometryAnimations();

            double targetLeft = Math.Round(bounds.Left);
            double targetTop = Math.Round(bounds.Top);
            double targetW = Math.Max(FenceLayoutEngine.DefaultMinWidth, Math.Round(bounds.Width));
            double targetExpandedH = Math.Max(FenceLayoutEngine.DefaultMinHeight, Math.Round(bounds.Height));
            double targetH = win.Data.IsRolledUp ? 36.0 : targetExpandedH;

            tracks.Add(new AutoArrangeTrack
            {
                Window = win,
                Start = win.GetCurrentEffectiveBounds(),
                Target = new Rect(targetLeft, targetTop, targetW, targetH),
                TargetExpandedHeight = targetExpandedH,
                DelayMs = idx++ * 36.0
            });
        }

        if (tracks.Count == 0) return;

        foreach (var tr in tracks)
        {
            tr.Window.SetFastBackdropDuringMotion(true);
        }

        const double durationMs = 340.0;
        var sw = Stopwatch.StartNew();
        TimeSpan lastRenderTime = TimeSpan.MinValue;
        var batchOps = new List<Win32Interop.WindowBoundsOp>(tracks.Count);
        var activeFrameWindows = new List<(FenceWindow Window, Rect Rect, bool Persist)>(tracks.Count);

        EventHandler? handler = null;
        handler = (_, args) =>
        {
            if (_disposed)
            {
                CancelAutoArrangeAnimation();
                return;
            }

            if (args is RenderingEventArgs rea)
            {
                if (rea.RenderingTime == lastRenderTime) return;
                lastRenderTime = rea.RenderingTime;
            }

            double nowMs = sw.Elapsed.TotalMilliseconds;
            batchOps.Clear();
            activeFrameWindows.Clear();
            bool allFinished = true;

            foreach (var tr in tracks)
            {
                if (tr.Finished) continue;

                double elapsed = nowMs - tr.DelayMs;
                if (elapsed < 0)
                {
                    allFinished = false;
                    continue;
                }

                double t = Math.Min(1.0, elapsed / durationMs);
                double ease = FenceWindow.EaseOutSoftBack(t);
                bool done = t >= 1.0;

                Rect stepRect = done
                    ? tr.Target
                    : new Rect(
                        tr.Start.Left + (tr.Target.Left - tr.Start.Left) * ease,
                        tr.Start.Top + (tr.Target.Top - tr.Start.Top) * ease,
                        Math.Max(FenceLayoutEngine.DefaultMinWidth, tr.Start.Width + (tr.Target.Width - tr.Start.Width) * ease),
                        Math.Max(36.0, tr.Start.Height + (tr.Target.Height - tr.Start.Height) * ease));

                if (tr.Window.NativeHandle != IntPtr.Zero)
                {
                    var op = tr.Window.ComputeDeviceBoundsOp(stepRect);
                    bool changed = !tr.HasLastOp ||
                                   done ||
                                   op.X != tr.LastOp.X ||
                                   op.Y != tr.LastOp.Y ||
                                   op.Width != tr.LastOp.Width ||
                                   op.Height != tr.LastOp.Height;
                    if (changed)
                    {
                        tr.HasLastOp = true;
                        tr.LastOp = op;
                        tr.Window.BeginExternalBoundsUpdate();
                        batchOps.Add(op);
                        activeFrameWindows.Add((tr.Window, done ? new Rect(tr.Target.Left, tr.Target.Top, tr.Target.Width, tr.TargetExpandedHeight) : stepRect, done));
                    }
                }
                else
                {
                    tr.Window.ApplyProgrammaticBounds(stepRect);
                }

                if (done)
                {
                    tr.Finished = true;
                }
                else
                {
                    allFinished = false;
                }
            }

            if (batchOps.Count > 0)
            {
                Win32Interop.ApplyWindowBoundsBatch(CollectionsMarshal.AsSpan(batchOps));
                foreach (var (win, rect, persist) in activeFrameWindows)
                {
                    win.EndExternalBoundsUpdate(rect, persistToData: persist);
                    if (persist)
                    {
                        win.PlaySnapSettleBounce();
                    }
                }
            }

            if (allFinished)
            {
                CancelAutoArrangeAnimation();
                SaveLayout();
                FencesCollectionChanged?.Invoke();
            }
        };

        _autoArrangeRenderHandler = handler;
        CompositionTarget.Rendering += handler;
    }

    private AlignmentGuideOverlayWindow EnsureGuideOverlay()
    {
        _guideOverlay ??= new AlignmentGuideOverlayWindow();
        return _guideOverlay;
    }

    public void HideAlignmentGuides()
    {
        _guideOverlay?.HideGuides();
    }

    /// <summary>
    /// 拍摄拖动会话开始时其他静止围栏的参考矩形快照，避免 120Hz 拖动期每帧重复 GetWindowRect 与 List 分配。
    /// </summary>
    public List<Rect> CaptureOtherFenceRectsInReferenceDip(string excludeFenceId, double refScale)
    {
        double invScale = refScale > 0 ? 1.0 / refScale : 1.0;
        var list = new List<Rect>(Math.Max(0, _windows.Count - 1));
        foreach (var rect in GetOtherFenceRectsInReferenceDip(excludeFenceId, invScale))
        {
            list.Add(rect);
        }
        return list;
    }

    /// <summary>
    /// 实时拖动磁吸对齐（物理像素统一换算至单一参考 DPI，彻底消除多屏混合 DPI 拖动跳变与参考线偏移）。
    /// </summary>
    public SnapGeometryHelper.SnapMoveResult ResolveLiveDragPhysical(
        string movingFenceId,
        Rect rawRectRefDip,
        double refScale,
        Win32Interop.RECT virtualScreenPx,
        bool applyGridFallback,
        IReadOnlyList<Rect>? cachedOthersRefDip = null,
        Win32Interop.RECT? preferredMonitorPx = null)
    {
        double invScale = refScale > 0 ? 1.0 / refScale : 1.0;
        var others = cachedOthersRefDip ?? CaptureOtherFenceRectsInReferenceDip(movingFenceId, refScale);
        var virtualWorkArea = new Rect(
            virtualScreenPx.Left * invScale,
            virtualScreenPx.Top * invScale,
            Math.Max(1, virtualScreenPx.Right - virtualScreenPx.Left) * invScale,
            Math.Max(1, virtualScreenPx.Bottom - virtualScreenPx.Top) * invScale);

        int gap = Math.Clamp(Settings.LayoutGap, 4, 32);
        var result = SnapGeometryHelper.SnapMoveWithGuides(
            rawRectRefDip,
            others,
            virtualWorkArea,
            Settings.EnableSnapToGrid,
            Settings.GridSize,
            gap: gap,
            applyGridFallback: applyGridFallback);

        if (!applyGridFallback && Settings.EnableSnapToGrid && result.Guides.Count > 0)
        {
            EnsureGuideOverlay().ShowGuidesScaled(result.Guides, refScale, virtualScreenPx, preferredMonitorPx);
        }
        else
        {
            HideAlignmentGuides();
        }

        return result;
    }

    private IEnumerable<Rect> GetOtherFenceRectsInReferenceDip(string excludeFenceId, double invRefScale)
    {
        foreach (var (id, window) in _windows)
        {
            if (id == excludeFenceId || !window.IsVisible || window.IsEdgeDocked) continue;
            if (window.NativeHandle != IntPtr.Zero && Win32Interop.GetWindowRect(window.NativeHandle, out var px))
            {
                yield return new Rect(
                    px.Left * invRefScale,
                    px.Top * invRefScale,
                    Math.Max(1, px.Right - px.Left) * invRefScale,
                    Math.Max(1, px.Bottom - px.Top) * invRefScale);
            }
            else
            {
                yield return new Rect(window.Left, window.Top, window.ActualWidth, window.ActualHeight);
            }
        }
    }

    /// <summary>
    /// 缩放会话开始（WM_ENTERSIZEMOVE）：拍摄所有围栏的初始几何快照与显示参数，保证全程可逆、零累计漂移、零逐帧堆分配。
    /// </summary>
    public void BeginResizeSession(string resizedFenceId)
    {
        CancelAutoArrangeAnimation();
        StopResizeFlushLoop();
        var snapshot = new Dictionary<string, Rect>(StringComparer.Ordinal);
        var rolledUp = new HashSet<string>(StringComparer.Ordinal);

        foreach (var (id, win) in _windows)
        {
            if (!win.IsVisible || win.IsEdgeDocked) continue;
            if (id != resizedFenceId && (win.Data.IsLocked || Settings.LockAllFences)) continue;

            snapshot[id] = win.GetCurrentEffectiveBounds();
            if (win.Data.IsRolledUp)
            {
                rolledUp.Add(id);
            }
            if (id != resizedFenceId && Settings.EnableCooperativeResize)
            {
                win.SetFastBackdropDuringMotion(true);
            }
        }

        _resizeSnapshot = snapshot;
        _resizeRolledUpIds = rolledUp;
        _resizeEdgesBrokenFree = SnapGeometryHelper.ResizeEdges.None;
        _resizePendingNeighborBounds.Clear();
        _resizePendingGuides.Clear();
        _resizeHasPendingCommit = false;
        _resizePendingGuidesDirty = false;
        _resizeLastCommitTicks = 0;

        IntPtr targetHwnd = _windows.TryGetValue(resizedFenceId, out var resizedWin) ? resizedWin.NativeHandle : IntPtr.Zero;
        int displayHz = Win32Interop.GetDisplayRefreshRateHz(targetHwnd);
        _resizeMinCommitIntervalMs = RenderPerformancePolicy.ComputeMinFrameIntervalMs(displayHz);
        _resizeVirtualScreenPx = Win32Interop.GetVirtualScreenPhysicalRect();
        _resizeMonitorPx = Win32Interop.GetMonitorPhysicalRect(targetHwnd);
        _resizeRefScale = resizedWin != null
            ? VisualTreeHelper.GetDpi(resizedWin).DpiScaleX
            : Win32Interop.GetPrimaryDpiScale();
        if (_resizeRefScale <= 0) _resizeRefScale = 1.0;

        if (snapshot.TryGetValue(resizedFenceId, out var initSelf))
        {
            _resizeWorkArea = GetWorkAreaForRect(initSelf);
        }
        else
        {
            _resizeWorkArea = SystemParameters.WorkArea;
        }

        StartResizeFlushLoop();
    }

    private void StartResizeFlushLoop()
    {
        StopResizeFlushLoop();
        _resizeLastFlushRenderTime = TimeSpan.MinValue;
        _resizeFlushRenderHandler = OnResizeFlushRendering;
        CompositionTarget.Rendering += _resizeFlushRenderHandler;
    }

    private void StopResizeFlushLoop()
    {
        if (_resizeFlushRenderHandler != null)
        {
            CompositionTarget.Rendering -= _resizeFlushRenderHandler;
            _resizeFlushRenderHandler = null;
        }
        _resizeLastFlushRenderTime = TimeSpan.MinValue;
    }

    private void OnResizeFlushRendering(object? sender, EventArgs e)
    {
        if (!_resizeHasPendingCommit || _disposed) return;

        if (e is RenderingEventArgs rea)
        {
            if (rea.RenderingTime == _resizeLastFlushRenderTime) return;
            _resizeLastFlushRenderTime = rea.RenderingTime;
        }

        FlushPendingResizeCommit(Stopwatch.GetTimestamp(), updateGuides: true);
    }

    private void FlushPendingResizeCommit(long nowTicks, bool updateGuides)
    {
        _resizeLastCommitTicks = nowTicks;
        _resizeHasPendingCommit = false;

        if (_resizePendingNeighborBounds.Count > 0)
        {
            _resizeBatchOps.Clear();
            _resizeUpdatedNeighbors.Clear();

            foreach (var (id, targetBounds) in _resizePendingNeighborBounds)
            {
                if (!_windows.TryGetValue(id, out var win)) continue;
                var cur = win.GetCurrentEffectiveBounds();
                if (Math.Abs(cur.Left - targetBounds.Left) <= 0.5 &&
                    Math.Abs(cur.Top - targetBounds.Top) <= 0.5 &&
                    Math.Abs(cur.Width - targetBounds.Width) <= 0.5 &&
                    Math.Abs(cur.Height - targetBounds.Height) <= 0.5)
                {
                    continue;
                }

                double l = Math.Round(targetBounds.Left);
                double t = Math.Round(targetBounds.Top);
                double w = Math.Max(FenceLayoutEngine.DefaultMinWidth, Math.Round(targetBounds.Width));
                double expandedH = Math.Max(FenceLayoutEngine.DefaultMinHeight, Math.Round(targetBounds.Height));
                double actualH = win.Data.IsRolledUp ? 36.0 : expandedH;

                if (win.NativeHandle != IntPtr.Zero)
                {
                    win.BeginExternalBoundsUpdate();
                    _resizeBatchOps.Add(win.ComputeDeviceBoundsOp(new Rect(l, t, w, actualH)));
                    _resizeUpdatedNeighbors.Add((win, new Rect(l, t, w, expandedH)));
                }
                else
                {
                    win.ApplyProgrammaticBounds(targetBounds);
                }
            }

            _resizePendingNeighborBounds.Clear();

            if (_resizeBatchOps.Count > 0)
            {
                Win32Interop.ApplyWindowBoundsBatch(CollectionsMarshal.AsSpan(_resizeBatchOps));
                for (int i = 0; i < _resizeUpdatedNeighbors.Count; i++)
                {
                    var (win, b) = _resizeUpdatedNeighbors[i];
                    win.EndExternalBoundsUpdate(b, persistToData: true);
                }
            }
        }

        if (updateGuides && _resizePendingGuidesDirty)
        {
            _resizePendingGuidesDirty = false;
            if (Settings.EnableSnapToGrid && _resizePendingGuides.Count > 0)
            {
                EnsureGuideOverlay().ShowGuidesScaled(_resizePendingGuides, _resizeRefScale, _resizeVirtualScreenPx, _resizeMonitorPx);
            }
            else
            {
                HideAlignmentGuides();
            }
        }
    }

    /// <summary>
    /// 缩放会话中逐帧求解（WM_SIZING）：
    /// 1) 同步返回主拖动围栏的精确磁吸与限位矩形，保证鼠标跟手零延迟；
    /// 2) 复用预分配缓冲并将相邻围栏 BeginDeferWindowPos 批提交与参考线更新严格按显示器 Hz 节流 + VSync 尾帧冲刷，
    ///    防止 500–1000Hz 高回报率鼠标超额轰炸 DWM 导致掉帧。
    /// </summary>
    public Rect ResolveLiveResize(string resizedFenceId, SnapGeometryHelper.ResizeEdges activeEdges, Rect rawRect)
    {
        if (_resizeSnapshot == null || !_resizeSnapshot.ContainsKey(resizedFenceId))
        {
            BeginResizeSession(resizedFenceId);
        }

        var snapshot = _resizeSnapshot!;
        var initSelf = snapshot[resizedFenceId];
        int gap = Math.Clamp(Settings.LayoutGap, 4, 32);

        // 记录哪些拖动边已经脱离起始位置 > 吸附阈值（脱离后再拖回来才会柔和磁吸，起步不卡手）
        const double breakFreeDist = SnapGeometryHelper.LiveSnapThreshold + 2.0;
        if (activeEdges.HasFlag(SnapGeometryHelper.ResizeEdges.Right) && Math.Abs(rawRect.Right - initSelf.Right) > breakFreeDist)
            _resizeEdgesBrokenFree |= SnapGeometryHelper.ResizeEdges.Right;
        if (activeEdges.HasFlag(SnapGeometryHelper.ResizeEdges.Left) && Math.Abs(rawRect.Left - initSelf.Left) > breakFreeDist)
            _resizeEdgesBrokenFree |= SnapGeometryHelper.ResizeEdges.Left;
        if (activeEdges.HasFlag(SnapGeometryHelper.ResizeEdges.Bottom) && Math.Abs(rawRect.Bottom - initSelf.Bottom) > breakFreeDist)
            _resizeEdgesBrokenFree |= SnapGeometryHelper.ResizeEdges.Bottom;
        if (activeEdges.HasFlag(SnapGeometryHelper.ResizeEdges.Top) && Math.Abs(rawRect.Top - initSelf.Top) > breakFreeDist)
            _resizeEdgesBrokenFree |= SnapGeometryHelper.ResizeEdges.Top;

        // 1) 对齐磁吸候选：复用缓冲，零逐帧列表分配
        _resizeAlignTargets.Clear();
        foreach (var (id, rect) in snapshot)
        {
            if (id == resizedFenceId) continue;
            if (Settings.EnableCooperativeResize && IsCoupledAlongActiveEdges(initSelf, rawRect, rect, activeEdges))
                continue;
            _resizeAlignTargets.Add(rect);
        }

        Rect candidateRect = rawRect;
        if (Settings.EnableSnapToGrid && _resizeAlignTargets.Count > 0)
        {
            var snapRes = SnapGeometryHelper.SnapResizeWithGuides(
                rawRect, activeEdges, _resizeAlignTargets, enableSnap: true, gap: gap);
            double cLeft = snapRes.Bounds.Left;
            double cRight = snapRes.Bounds.Right;
            double cTop = snapRes.Bounds.Top;
            double cBottom = snapRes.Bounds.Bottom;

            // 起步阶段如果某条边被磁吸拉回起始原位，则放行原始拖动位置，彻底消除起步粘滞感
            if (activeEdges.HasFlag(SnapGeometryHelper.ResizeEdges.Right) &&
                !_resizeEdgesBrokenFree.HasFlag(SnapGeometryHelper.ResizeEdges.Right) &&
                Math.Abs(cRight - initSelf.Right) <= 1.5)
                cRight = rawRect.Right;

            if (activeEdges.HasFlag(SnapGeometryHelper.ResizeEdges.Left) &&
                !_resizeEdgesBrokenFree.HasFlag(SnapGeometryHelper.ResizeEdges.Left) &&
                Math.Abs(cLeft - initSelf.Left) <= 1.5)
                cLeft = rawRect.Left;

            if (activeEdges.HasFlag(SnapGeometryHelper.ResizeEdges.Bottom) &&
                !_resizeEdgesBrokenFree.HasFlag(SnapGeometryHelper.ResizeEdges.Bottom) &&
                Math.Abs(cBottom - initSelf.Bottom) <= 1.5)
                cBottom = rawRect.Bottom;

            if (activeEdges.HasFlag(SnapGeometryHelper.ResizeEdges.Top) &&
                !_resizeEdgesBrokenFree.HasFlag(SnapGeometryHelper.ResizeEdges.Top) &&
                Math.Abs(cTop - initSelf.Top) <= 1.5)
                cTop = rawRect.Top;

            candidateRect = new Rect(
                cLeft,
                cTop,
                Math.Max(FenceLayoutEngine.DefaultMinWidth, cRight - cLeft),
                Math.Max(FenceLayoutEngine.DefaultMinHeight, cBottom - cTop));
        }

        // 2) 2D 快照弹性联动缩放：写入待提交队列
        Rect finalRect = candidateRect;
        if (Settings.EnableCooperativeResize && snapshot.Count > 1)
        {
            var solution = FenceLayoutEngine.SolveCooperativeResizeFromSnapshot(
                resizedFenceId,
                activeEdges,
                candidateRect,
                snapshot,
                _resizeRolledUpIds,
                _resizeWorkArea,
                gap: gap);

            finalRect = solution.ClampedDraggedRect;

            if (solution.NeighborUpdates.Count > 0)
            {
                foreach (var (id, targetBounds) in solution.NeighborUpdates)
                {
                    _resizePendingNeighborBounds[id] = targetBounds;
                }
                _resizeHasPendingCommit = true;
            }
        }

        // 3) 按最新目标几何汇总对齐参考线（复用列表），并按显示器 Hz 节奏批提交至 DWM
        if (Settings.EnableSnapToGrid)
        {
            _resizeLiveOthers.Clear();
            foreach (var (id, window) in _windows)
            {
                if (id == resizedFenceId || !window.IsVisible) continue;
                if (_resizePendingNeighborBounds.TryGetValue(id, out var pending))
                {
                    double h = window.Data.IsRolledUp ? 36.0 : pending.Height;
                    _resizeLiveOthers.Add(new Rect(pending.Left, pending.Top, pending.Width, h));
                }
                else
                {
                    _resizeLiveOthers.Add(window.GetCurrentEffectiveBounds());
                }
            }

            var guides = SnapGeometryHelper.CollectGuidesForRect(finalRect, _resizeLiveOthers, gap: gap, filterEdges: activeEdges);
            _resizePendingGuides.Clear();
            for (int i = 0; i < guides.Count; i++)
            {
                _resizePendingGuides.Add(guides[i]);
            }
            _resizePendingGuidesDirty = true;
            _resizeHasPendingCommit = true;
        }

        if (_resizeHasPendingCommit)
        {
            long nowTicks = Stopwatch.GetTimestamp();
            double elapsedMs = _resizeLastCommitTicks == 0
                ? double.MaxValue
                : (nowTicks - _resizeLastCommitTicks) * 1000.0 / Stopwatch.Frequency;
            if (elapsedMs >= _resizeMinCommitIntervalMs)
            {
                FlushPendingResizeCommit(nowTicks, updateGuides: true);
            }
        }

        return finalRect;
    }

    private static Rect GetWorkAreaForRect(Rect rect)
    {
        var primary = SystemParameters.WorkArea;
        var center = new Point(rect.Left + rect.Width * 0.5, rect.Top + rect.Height * 0.5);
        if (primary.Contains(center))
            return primary;

        return new Rect(
            SystemParameters.VirtualScreenLeft,
            SystemParameters.VirtualScreenTop,
            SystemParameters.VirtualScreenWidth,
            SystemParameters.VirtualScreenHeight);
    }

    private static bool IsCoupledAlongActiveEdges(Rect initSelf, Rect rawRect, Rect other, SnapGeometryHelper.ResizeEdges activeEdges)
    {
        double spanTop = Math.Min(initSelf.Top, rawRect.Top);
        double spanBottom = Math.Max(initSelf.Bottom, rawRect.Bottom);
        double spanLeft = Math.Min(initSelf.Left, rawRect.Left);
        double spanRight = Math.Max(initSelf.Right, rawRect.Right);

        double vOverlap = Math.Min(spanBottom, other.Bottom) - Math.Max(spanTop, other.Top);
        double hOverlap = Math.Min(spanRight, other.Right) - Math.Max(spanLeft, other.Left);

        if (vOverlap >= 16)
        {
            if (activeEdges.HasFlag(SnapGeometryHelper.ResizeEdges.Right) && other.Left >= initSelf.Right - 28)
                return true;
            if (activeEdges.HasFlag(SnapGeometryHelper.ResizeEdges.Left) && other.Right <= initSelf.Left + 28)
                return true;
        }

        if (hOverlap >= 16)
        {
            if (activeEdges.HasFlag(SnapGeometryHelper.ResizeEdges.Bottom) && other.Top >= initSelf.Bottom - 28)
                return true;
            if (activeEdges.HasFlag(SnapGeometryHelper.ResizeEdges.Top) && other.Bottom <= initSelf.Top + 28)
                return true;
        }

        return false;
    }

    /// <summary>
    /// 缩放会话结束（WM_EXITSIZEMOVE）：冲刷尾部相邻更新、清理快照、隐藏参考线并落盘配置。
    /// </summary>
    public void EndResizeSession()
    {
        if (_resizeHasPendingCommit)
        {
            FlushPendingResizeCommit(Stopwatch.GetTimestamp(), updateGuides: false);
        }

        StopResizeFlushLoop();
        _resizePendingNeighborBounds.Clear();
        _resizePendingGuides.Clear();
        _resizeAlignTargets.Clear();
        _resizeBatchOps.Clear();
        _resizeUpdatedNeighbors.Clear();
        _resizeLiveOthers.Clear();
        _resizePendingGuidesDirty = false;
        _resizeHasPendingCommit = false;
        _resizeSnapshot = null;
        _resizeRolledUpIds = null;
        _resizeEdgesBrokenFree = SnapGeometryHelper.ResizeEdges.None;
        foreach (var win in _windows.Values)
        {
            win.SetFastBackdropDuringMotion(false);
        }
        HideAlignmentGuides();
        SaveLayout();
        FencesCollectionChanged?.Invoke();
    }
}
