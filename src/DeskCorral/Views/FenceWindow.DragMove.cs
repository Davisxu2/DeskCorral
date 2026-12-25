using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Win32;
using DeskCorral.Models;
using DeskCorral.Native;
using DeskCorral.Services;
using DeskCorral.Views.Controls;

namespace DeskCorral.Views;

public partial class FenceWindow
{
    private Point GetCursorPositionInDip()
    {
        if (!Win32Interop.GetCursorPos(out var pt))
            return new Point(Left, Top);

        var source = PresentationSource.FromVisual(this);
        if (source?.CompositionTarget != null)
        {
            return source.CompositionTarget.TransformFromDevice.Transform(new Point(pt.X, pt.Y));
        }
        return new Point(pt.X, pt.Y);
    }

    private Rect DeviceRectToDip(Win32Interop.RECT px)
    {
        var source = PresentationSource.FromVisual(this);
        if (source?.CompositionTarget != null)
        {
            var m = source.CompositionTarget.TransformFromDevice;
            var tl = m.Transform(new Point(px.Left, px.Top));
            var br = m.Transform(new Point(px.Right, px.Bottom));
            return new Rect(tl.X, tl.Y, Math.Max(1, br.X - tl.X), Math.Max(1, br.Y - tl.Y));
        }
        return new Rect(px.Left, px.Top, Math.Max(1, px.Right - px.Left), Math.Max(1, px.Bottom - px.Top));
    }

    private Win32Interop.RECT DipRectToDevice(Rect dip)
    {
        var source = PresentationSource.FromVisual(this);
        if (source?.CompositionTarget != null)
        {
            var m = source.CompositionTarget.TransformToDevice;
            var tl = m.Transform(new Point(dip.Left, dip.Top));
            var br = m.Transform(new Point(dip.Right, dip.Bottom));
            return new Win32Interop.RECT
            {
                Left = (int)Math.Round(tl.X),
                Top = (int)Math.Round(tl.Y),
                Right = (int)Math.Round(br.X),
                Bottom = (int)Math.Round(br.Y)
            };
        }
        return new Win32Interop.RECT
        {
            Left = (int)Math.Round(dip.Left),
            Top = (int)Math.Round(dip.Top),
            Right = (int)Math.Round(dip.Right),
            Bottom = (int)Math.Round(dip.Bottom)
        };
    }

    private static SnapGeometryHelper.ResizeEdges MapWmszToResizeEdges(int wmsz) => wmsz switch
    {
        Win32Interop.WMSZ_LEFT => SnapGeometryHelper.ResizeEdges.Left,
        Win32Interop.WMSZ_RIGHT => SnapGeometryHelper.ResizeEdges.Right,
        Win32Interop.WMSZ_TOP => SnapGeometryHelper.ResizeEdges.Top,
        Win32Interop.WMSZ_TOPLEFT => SnapGeometryHelper.ResizeEdges.Top | SnapGeometryHelper.ResizeEdges.Left,
        Win32Interop.WMSZ_TOPRIGHT => SnapGeometryHelper.ResizeEdges.Top | SnapGeometryHelper.ResizeEdges.Right,
        Win32Interop.WMSZ_BOTTOM => SnapGeometryHelper.ResizeEdges.Bottom,
        Win32Interop.WMSZ_BOTTOMLEFT => SnapGeometryHelper.ResizeEdges.Bottom | SnapGeometryHelper.ResizeEdges.Left,
        Win32Interop.WMSZ_BOTTOMRIGHT => SnapGeometryHelper.ResizeEdges.Bottom | SnapGeometryHelper.ResizeEdges.Right,
        _ => SnapGeometryHelper.ResizeEdges.None
    };

    private void OnHeaderMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        // 点击标题栏按钮或正在重命名时不触发拖动
        if (TitleEditBox.Visibility == Visibility.Visible) return;

        if (e.ClickCount == 2)
        {
            ToggleRollUp();
            e.Handled = true;
            return;
        }

        if (TryBeginWindowDrag(HeaderBorder, e))
        {
            e.Handled = true;
        }
    }

    private void OnClockSurfaceMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_clockView != null && TryBeginWindowDrag(_clockView.ClockSurface, e))
        {
            e.Handled = true;
        }
    }

    private void OnClockSurfaceMouseMove(object sender, MouseEventArgs e) => OnHeaderMouseMove(sender, e);

    private void OnClockSurfaceMouseLeftButtonUp(object sender, MouseButtonEventArgs e) => OnHeaderMouseLeftButtonUp(sender, e);

    private void OnClockSurfaceLostMouseCapture(object sender, MouseEventArgs e) => OnHeaderLostMouseCapture(sender, e);

    private bool TryBeginWindowDrag(UIElement captureElement, MouseButtonEventArgs e)
    {
        bool locked = Data.IsLocked || _manager.Settings.LockAllFences;
        if (locked || e.ButtonState != MouseButtonState.Pressed) return false;
        if (!captureElement.CaptureMouse()) return false;

        _isDraggingMove = true;
        _hasPendingDragMove = false;
        _dragCaptureElement = captureElement;
        CancelActiveGeometryAnimations();
        ApplyVisualStyle(animate: false);
        _lastDragSnappedToNeighbor = false;

        _dragRefScale = Win32Interop.GetPrimaryDpiScale();
        _dragVirtualScreenPx = Win32Interop.GetVirtualScreenPhysicalRect();
        _dragMonitorPx = Win32Interop.GetMonitorPhysicalRect(_hwnd);
        _dragCachedOthersRefDip = _manager.CaptureOtherFenceRectsInReferenceDip(Data.Id, _dragRefScale);
        Win32Interop.GetCursorPos(out _dragStartCursorPx);
        _lastDragSampledCursorPx = _dragStartCursorPx;
        if (_hwnd != IntPtr.Zero && Win32Interop.GetWindowRect(_hwnd, out var winPx))
        {
            _dragStartWindowRectPx = winPx;
        }
        else
        {
            _dragStartWindowRectPx = DipRectToDevice(new Rect(Left, Top, ActualWidth > 0 ? ActualWidth : Width, ActualHeight > 0 ? ActualHeight : Height));
        }

        _dragWindowWidthPx = Math.Max(1, _dragStartWindowRectPx.Right - _dragStartWindowRectPx.Left);
        _dragWindowHeightPx = Math.Max(1, _dragStartWindowRectPx.Bottom - _dragStartWindowRectPx.Top);
        _lastDragCommittedPxX = _dragStartWindowRectPx.Left;
        _lastDragCommittedPxY = _dragStartWindowRectPx.Top;
        _lastDragRenderTime = TimeSpan.MinValue;

        StartDragMoveVSyncLoop();
        return true;
    }

    private void StartDragMoveVSyncLoop()
    {
        StopDragMoveVSyncLoop();
        _dragMoveRenderHandler = OnDragMoveVSyncTick;
        CompositionTarget.Rendering += _dragMoveRenderHandler;
    }

    private void StopDragMoveVSyncLoop()
    {
        _hasPendingDragMove = false;
        _lastDragRenderTime = TimeSpan.MinValue;
        if (_dragMoveRenderHandler != null)
        {
            CompositionTarget.Rendering -= _dragMoveRenderHandler;
            _dragMoveRenderHandler = null;
        }
    }

    private void OnHeaderMouseMove(object sender, MouseEventArgs e)
    {
        if (!_isDraggingMove || e.LeftButton != MouseButtonState.Pressed) return;
        // 将 500–1000Hz 高回报率鼠标事件合并到显示器 VSync 帧周期，消除 DWM 拖动掉帧
        _hasPendingDragMove = true;
    }

    private void OnDragMoveVSyncTick(object? sender, EventArgs e)
    {
        if (!_isDraggingMove) return;

        bool isForceFlush = ReferenceEquals(sender, this);
        if (!isForceFlush && e is RenderingEventArgs rea)
        {
            if (rea.RenderingTime == _lastDragRenderTime) return;
            _lastDragRenderTime = rea.RenderingTime;
        }

        if (!Win32Interop.GetCursorPos(out var curPx)) return;
        bool cursorMoved = curPx.X != _lastDragSampledCursorPx.X || curPx.Y != _lastDragSampledCursorPx.Y;
        if (!_hasPendingDragMove && !cursorMoved) return;

        _hasPendingDragMove = false;
        _lastDragSampledCursorPx = curPx;

        // 仅在光标越出当前显示器边界时刷新活动屏物理范围，同屏拖动零 Win32 查询
        if (curPx.X < _dragMonitorPx.Left || curPx.X >= _dragMonitorPx.Right ||
            curPx.Y < _dragMonitorPx.Top || curPx.Y >= _dragMonitorPx.Bottom)
        {
            _dragMonitorPx = Win32Interop.GetMonitorPhysicalRectFromPoint(curPx);
        }

        int rawLeftPx = _dragStartWindowRectPx.Left + (curPx.X - _dragStartCursorPx.X);
        int rawTopPx = _dragStartWindowRectPx.Top + (curPx.Y - _dragStartCursorPx.Y);
        int winW = _dragWindowWidthPx > 0 ? _dragWindowWidthPx : Math.Max(1, _dragStartWindowRectPx.Right - _dragStartWindowRectPx.Left);
        int winH = _dragWindowHeightPx > 0 ? _dragWindowHeightPx : Math.Max(1, _dragStartWindowRectPx.Bottom - _dragStartWindowRectPx.Top);

        double refScale = _dragRefScale > 0 ? _dragRefScale : 1.0;
        double invScale = 1.0 / refScale;
        var virtualPx = _dragVirtualScreenPx;
        var rawRectRefDip = new Rect(rawLeftPx * invScale, rawTopPx * invScale, winW * invScale, winH * invScale);

        var snap = _manager.ResolveLiveDragPhysical(
            Data.Id,
            rawRectRefDip,
            refScale,
            virtualPx,
            applyGridFallback: false,
            cachedOthersRefDip: _dragCachedOthersRefDip,
            preferredMonitorPx: _dragMonitorPx);
        int targetPxX = (int)Math.Round(snap.Position.X * refScale);
        int targetPxY = (int)Math.Round(snap.Position.Y * refScale);

        if (targetPxX != _lastDragCommittedPxX || targetPxY != _lastDragCommittedPxY)
        {
            _lastDragCommittedPxX = targetPxX;
            _lastDragCommittedPxY = targetPxY;

            _isApplyingProgrammaticBounds = true;
            try
            {
                if (_hwnd != IntPtr.Zero)
                {
                    Win32Interop.MoveWindowAtomic(_hwnd, targetPxX, targetPxY);
                }
                else
                {
                    Left = snap.Position.X;
                    Top = snap.Position.Y;
                }
            }
            finally
            {
                _isApplyingProgrammaticBounds = false;
            }
        }

        _lastDragSnappedToNeighbor = snap.SnappedToNeighborX || snap.SnappedToNeighborY;
        bool nowSnapped = snap.Guides.Count > 0;
        if (nowSnapped != _isSnappedToGuide)
        {
            _isSnappedToGuide = nowSnapped;
            ApplyVisualStyle(animate: false);
        }
    }

    private void OnHeaderMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDraggingMove) return;
        (_dragCaptureElement ?? HeaderBorder).ReleaseMouseCapture();
        _dragCaptureElement = null;
        FinishHeaderDrag();
    }

    private void OnHeaderLostMouseCapture(object sender, MouseEventArgs e)
    {
        if (!_isDraggingMove) return;
        _dragCaptureElement = null;
        FinishHeaderDrag();
    }

    private void FinishHeaderDrag()
    {
        if (!_isDraggingMove) return;

        // 松手前先冲刷最后一次光标采样，确保终点精确对齐鼠标释放位置
        OnDragMoveVSyncTick(this, EventArgs.Empty);
        StopDragMoveVSyncLoop();

        bool wasSnapped = _isSnappedToGuide;
        _isSnappedToGuide = false;
        _cachedDisplayRefreshHz = 0; // 跨显示器拖动结束后重新探测所在屏幕刷新率

        var draggedDip = new Rect(
            Left,
            Top,
            ActualWidth > 0 ? ActualWidth : Width,
            ActualHeight > 0 ? ActualHeight : Height);
        var cursorDip = GetCursorPositionInDip();
        var monitorWorkAreaDip = GetTargetWorkAreaForFence();

        // 1. 已处于贴边模式时：拖离边缘足够距离即解除贴边恢复普通桌面围栏，否则继续吸附回边缘
        if (IsEdgeDocked)
        {
            _isDraggingMove = false;
            _dragCachedOthersRefDip = null;
            _manager.HideAlignmentGuides();

            Data.Left = Math.Round(draggedDip.Left);
            Data.Top = Math.Round(draggedDip.Top);

            if (EdgeDockHelper.ShouldUndockAfterDrag(draggedDip, Data.DockEdge, monitorWorkAreaDip))
            {
                Data.DockEdge = FenceDockEdge.None;
                _isPinnedOpen = false;
                _isPeeking = false;
                SyncDockAndPeekZOrder();
                ApplyCollapseOrDockVisualState(isExpanded: !Data.IsRolledUp, animate: false);
                RefreshInteractionState();
                _manager.SyncEdgeDockFullscreenTimer();
                PlayMicroBounce(1.01, 170);
            }
            else
            {
                var dockedExpanded = EdgeDockHelper.ComputeDockedExpandedBounds(GetCanonicalBounds(), Data.DockEdge, monitorWorkAreaDip);
                Data.Left = dockedExpanded.Left;
                Data.Top = dockedExpanded.Top;
                _lastKnownBounds = dockedExpanded;
                AnimateToProgrammaticBounds(dockedExpanded, delayMs: 0, durationMs: 140.0, useOvershoot: false, bounceOnFinish: false);
                if (!_isPinnedOpen)
                {
                    _isPeeking = true;
                    _outsidePollCount = 0;
                    _peekCollapsePollTimer.Start();
                }
            }

            _manager.SaveLayout();
            return;
        }

        // 2. 普通展开围栏拖至当前屏幕左/右/上边缘松手时自动进入贴边抽屉模式
        if (_manager.Settings.EnableEdgeDocking &&
            Data.Kind != FenceKind.Clock &&
            !Data.IsRolledUp)
        {
            var detectedEdge = EdgeDockHelper.DetectDockEdgeOnDrop(draggedDip, cursorDip, monitorWorkAreaDip, true);
            if (detectedEdge != FenceDockEdge.None)
            {
                _isDraggingMove = false;
                _dragCachedOthersRefDip = null;
                _manager.HideAlignmentGuides();

                Data.Left = Math.Round(draggedDip.Left);
                Data.Top = Math.Round(draggedDip.Top);
                Data.DockEdge = detectedEdge;
                Data.IsRolledUp = false;
                _isPeeking = false;
                _isPinnedOpen = false;
                _outsidePollCount = 0;

                SyncDockAndPeekZOrder();
                ApplyCollapseOrDockVisualState(isExpanded: false, animate: true);
                RefreshInteractionState();
                _manager.SyncEdgeDockFullscreenTimer();
                _manager.SaveLayout();
                return;
            }
        }

        bool startedSmoothGridSettle = false;

        // 若未磁吸到相邻围栏，则在松手时（仍在轻量运动材质下）平滑归位到网格步长，避免先恢复 Acrylic 造成收尾卡顿
        if (!_lastDragSnappedToNeighbor && _manager.Settings.EnableSnapToGrid)
        {
            double refScale = _dragRefScale > 0 ? _dragRefScale : Win32Interop.GetPrimaryDpiScale();
            double invScale = 1.0 / refScale;
            var virtualPx = _dragVirtualScreenPx;
            if (_hwnd == IntPtr.Zero || !Win32Interop.GetWindowRect(_hwnd, out var curPx))
            {
                curPx = DipRectToDevice(draggedDip);
            }

            int winW = Math.Max(1, curPx.Right - curPx.Left);
            int winH = Math.Max(1, curPx.Bottom - curPx.Top);
            Rect currentRefRect = new(curPx.Left * invScale, curPx.Top * invScale, winW * invScale, winH * invScale);

            var finalSnap = _manager.ResolveLiveDragPhysical(
                Data.Id,
                currentRefRect,
                refScale,
                virtualPx,
                applyGridFallback: true,
                cachedOthersRefDip: _dragCachedOthersRefDip,
                preferredMonitorPx: _dragMonitorPx);
            int targetPxX = (int)Math.Round(finalSnap.Position.X * refScale);
            int targetPxY = (int)Math.Round(finalSnap.Position.Y * refScale);

            int deltaPx = Math.Abs(targetPxX - curPx.Left) + Math.Abs(targetPxY - curPx.Top);
            if (deltaPx >= 3 && Motion.EffectiveRenderTier > 0)
            {
                var settledDip = DeviceRectToDip(new Win32Interop.RECT
                {
                    Left = targetPxX,
                    Top = targetPxY,
                    Right = targetPxX + winW,
                    Bottom = targetPxY + winH
                });
                _isDraggingMove = false;
                bool isCollapsedRolledUp = Data.IsRolledUp && !IsCurrentlyExpanded;
                Data.Left = Math.Round(settledDip.Left);
                Data.Top = Math.Round(EdgeDockHelper.ResolveExpandedTopAfterCollapsedDrag(
                    settledDip.Top, Data.Height, isCollapsedRolledUp, Data.RollUpUpward, CollapsedHeight));
                _lastKnownBounds = new Rect(settledDip.Left, settledDip.Top, draggedDip.Width, draggedDip.Height);
                AnimateToProgrammaticBounds(
                    new Rect(settledDip.Left, settledDip.Top, draggedDip.Width, draggedDip.Height),
                    delayMs: 0,
                    durationMs: 115.0,
                    useOvershoot: false,
                    bounceOnFinish: false);
                startedSmoothGridSettle = true;
            }
            else if (deltaPx > 0)
            {
                _isApplyingProgrammaticBounds = true;
                try
                {
                    if (_hwnd != IntPtr.Zero)
                    {
                        Win32Interop.MoveWindowAtomic(_hwnd, targetPxX, targetPxY);
                    }
                    else
                    {
                        Left = finalSnap.Position.X;
                        Top = finalSnap.Position.Y;
                    }
                }
                finally
                {
                    _isApplyingProgrammaticBounds = false;
                }
            }
        }
        else
        {
            _manager.HideAlignmentGuides();
        }

        if (!startedSmoothGridSettle)
        {
            _isDraggingMove = false;
            bool isCollapsedRolledUp = Data.IsRolledUp && !IsCurrentlyExpanded;
            Data.Left = Math.Round(Left);
            Data.Top = Math.Round(EdgeDockHelper.ResolveExpandedTopAfterCollapsedDrag(
                Top, Data.Height, isCollapsedRolledUp, Data.RollUpUpward, CollapsedHeight));
            _lastKnownBounds = GetCurrentEffectiveBounds();
            ApplyVisualStyle(animate: wasSnapped);
            if (wasSnapped)
            {
                PlayMicroBounce(1.008, 170);
            }
        }

        _dragCachedOthersRefDip = null;
        _manager.SaveLayout();
    }

    private void OnWindowSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!_isInitialized || _isApplyingProgrammaticBounds || _isDraggingMove || _isInResizeLoop || _rollUpRenderHandler != null) return;
        // 卷帘折叠、贴边收起或临时悬停预览态不覆盖用户保存的展开尺寸
        if (!IsCurrentlyExpanded || _isPeeking) return;
        // 分辨率切换过渡期内由系统挤压造成的尺寸变化不回写，等待拓扑自适应统一下发坐标
        if (_manager.IsDisplayTransitionPending) return;

        var newBounds = new Rect(Left, Top, Math.Max(200, ActualWidth), Math.Max(120, ActualHeight));
        Data.Left = newBounds.Left;
        Data.Top = newBounds.Top;
        Data.Width = newBounds.Width;
        Data.Height = newBounds.Height;
        _lastKnownBounds = newBounds;
        _manager.SaveLayout();
    }

    private void OnSearchToggleClick(object sender, RoutedEventArgs e)
    {
        if (Data.Kind == FenceKind.Memo)
        {
            ToggleMemoSearchBar();
            return;
        }
        ToggleSearchBar();
    }

    private void ToggleSearchBar(bool? forceVisible = null)
    {
        if (Data.Kind == FenceKind.Memo)
        {
            ToggleMemoSearchBar(forceVisible);
            return;
        }

        if (_itemsView == null || Data.Kind == FenceKind.Clock)
            return;

        if (!IsCurrentlyExpanded && forceVisible != false)
        {
            ExpandForProgrammaticAction();
        }

        bool next = forceVisible ?? !_itemsView.IsSearchBarVisible;
        _itemsView.SetSearchBarVisible(next, focus: next);
        if (!next)
        {
            _activeSearchQuery = string.Empty;
            ApplyFilteredItems(_refreshItemsVersion);
        }
    }

    private void OnSearchQueryChanged(string query)
    {
        _activeSearchQuery = query ?? string.Empty;
        ApplyFilteredItems(_refreshItemsVersion);
    }

    private void OnSearchInputKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            ToggleSearchBar(false);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && _tiles.Count > 0)
        {
            var first = _tiles[0];
            TriggerLaunchFeedback(first, null);
            LaunchItem(first.Model);
            e.Handled = true;
        }
        else if (e.Key == Key.Down && _tiles.Count > 0)
        {
            SelectTile(_tiles[0]);
            Focus();
            e.Handled = true;
        }
    }

    private void OnSearchClosed()
    {
        _activeSearchQuery = string.Empty;
        ApplyFilteredItems(_refreshItemsVersion);
    }

    private void OnRollUpButtonClick(object sender, RoutedEventArgs e) => ToggleRollUp();

    private void OnOpenPortalFolderClick(object sender, RoutedEventArgs e)
    {
        string targetDir = CurrentPortalDirectory;
        if (!string.IsNullOrWhiteSpace(targetDir) && Directory.Exists(targetDir))
        {
            Win32Interop.OpenWithShell(targetDir);
        }
    }

    private void OnMenuButtonClick(object sender, RoutedEventArgs e) => ShowFenceContextMenu();

    private void OnFenceContextMenuTrigger(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        ShowFenceContextMenu();
    }

    /// <summary>
    /// 新建（如右键画框）后直接进入标题编辑：等入场布局完成再激活窗口并聚焦标题输入框。
    /// </summary>
    public void BeginRenameAfterCreate()
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (_allowClose || !IsLoaded) return;
            Activate();
            BeginInlineRename();
        }, DispatcherPriority.ContextIdle);
    }

    private void BeginInlineRename()
    {
        TitleText.Visibility = Visibility.Collapsed;
        TitleEditBox.Text = Data.Title;
        TitleEditBox.Visibility = Visibility.Visible;
        ApplyVisualStyle(animate: true);
        TitleEditBox.Focus();
        TitleEditBox.SelectAll();
    }

    private void CommitInlineRename()
    {
        if (TitleEditBox.Visibility != Visibility.Visible) return;
        string trimmed = TitleEditBox.Text.Trim();
        if (!string.IsNullOrEmpty(trimmed))
        {
            Data.Title = trimmed;
            TitleText.Text = trimmed;
            TitleText.ToolTip = trimmed;
            if (Data.Kind == FenceKind.Custom && _currentGroupPathIds.Count > 0)
            {
                var (currentList, chain) = ResolveCurrentCustomLevel();
                SyncBreadcrumbUi(chain, currentList.Count);
            }
            else if (Data.Kind == FenceKind.FolderPortal && _portalNav.IsInSubfolder)
            {
                SyncPortalBreadcrumbUi(_unfilteredItems.Count);
            }
            _manager.SaveLayout();
        }
        TitleEditBox.Visibility = Visibility.Collapsed;
        TitleText.Visibility = Visibility.Visible;
        ApplyVisualStyle(animate: true);
    }

    private void OnTitleEditKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            CommitInlineRename();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            TitleEditBox.Visibility = Visibility.Collapsed;
            TitleText.Visibility = Visibility.Visible;
            ApplyVisualStyle(animate: true);
            e.Handled = true;
        }
    }

    private void OnTitleEditLostFocus(object sender, RoutedEventArgs e) => CommitInlineRename();
}
