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
    private void ToggleRollUp()
    {
        if (Data.Kind == FenceKind.Clock) return;

        if (IsEdgeDocked)
        {
            // 贴边态下点卷帘箭头：只解除贴边、以展开态回到桌面原位，不同时折叠（贴边时 IsRolledUp 恒为 false）
            SetDockEdgeFromMenu(FenceDockEdge.None, resetPinned: true);
            return;
        }

        Data.IsRolledUp = !Data.IsRolledUp;
        _isPeeking = false;
        _isPinnedOpen = false;
        _outsidePollCount = 0;
        _peekExpandTimer.Stop();
        _peekCollapsePollTimer.Stop();

        ApplyCollapseOrDockVisualState(isExpanded: !Data.IsRolledUp, animate: true);
        RefreshInteractionState();
        _manager.SaveLayout();
    }

    private void OnPinToggleClick(object sender, RoutedEventArgs e)
    {
        if (Data.Kind == FenceKind.Clock) return;
        _isPinnedOpen = !_isPinnedOpen;
        if (_isPinnedOpen)
        {
            _isPeeking = true;
            _outsidePollCount = 0;
            _peekCollapsePollTimer.Stop();
        }
        else if (!IsCursorInsideWindow())
        {
            _isPeeking = false;
            ApplyCollapseOrDockVisualState(isExpanded: false, animate: true);
        }
        else if (IsEdgeDocked || Data.IsRolledUp)
        {
            _outsidePollCount = 0;
            _peekCollapsePollTimer.Start();
        }
        RefreshInteractionState();
    }

    private void ExpandForProgrammaticAction()
    {
        if (Data.Kind == FenceKind.Clock) return;
        if (IsEdgeDocked)
        {
            _isPeeking = true;
            _outsidePollCount = 0;
            ApplyCollapseOrDockVisualState(isExpanded: true, animate: true);
            RefreshInteractionState();
            _peekCollapsePollTimer.Start();
        }
        else if (Data.IsRolledUp)
        {
            ToggleRollUp();
        }
    }

    private Rect GetCanonicalBounds() =>
        new(Data.Left,
            Data.Top,
            Math.Max(FenceLayoutEngine.DefaultMinWidth, Data.Width),
            Math.Max(FenceLayoutEngine.DefaultMinHeight, Data.Height));

    private Rect GetTargetWorkAreaForFence()
    {
        var monitors = Win32Interop.GetAllMonitorWorkAreasDip();
        if (_hwnd != IntPtr.Zero)
        {
            var monPx = Win32Interop.GetMonitorWorkAreaPhysical(_hwnd);
            var monDip = DeviceRectToDip(monPx);
            if (monDip.Width >= 120 && monDip.Height >= 120)
                return monDip;
        }
        return DisplayTopologyHelper.GetWorkAreaForRect(GetCanonicalBounds(), monitors);
    }

    private Rect ComputeDesiredWindowBounds(bool expanded)
    {
        Rect canonical = GetCanonicalBounds();
        if (IsEdgeDocked)
        {
            Rect workArea = GetTargetWorkAreaForFence();
            return expanded
                ? EdgeDockHelper.ComputeDockedExpandedBounds(canonical, Data.DockEdge, workArea)
                : EdgeDockHelper.ComputeDockedCollapsedBounds(canonical, Data.DockEdge, workArea);
        }

        if (!expanded && Data.IsRolledUp && Data.Kind != FenceKind.Clock)
        {
            return EdgeDockHelper.ComputeRollUpCollapsedBounds(canonical, Data.RollUpUpward, CollapsedHeight);
        }

        return canonical;
    }

    private void ApplyEdgeStripOverlayVisuals(bool showStrip)
    {
        if (EdgeDockStripOverlay == null) return;
        if (!showStrip)
        {
            EdgeDockStripOverlay.Visibility = Visibility.Collapsed;
            HeaderBorder.Visibility = Data.Kind == FenceKind.Clock ? Visibility.Collapsed : Visibility.Visible;
            return;
        }

        HeaderBorder.Visibility = Visibility.Collapsed;
        ContentArea.Visibility = Visibility.Collapsed;
        EdgeDockStripOverlay.Visibility = Visibility.Visible;
        if (Data.DockEdge == FenceDockEdge.Top)
        {
            EdgeDockPillHandle.Width = 44;
            EdgeDockPillHandle.Height = 3;
        }
        else
        {
            EdgeDockPillHandle.Width = 3;
            EdgeDockPillHandle.Height = 36;
        }
    }

    private void ApplyCollapseOrDockVisualState(bool isExpanded, bool animate = true)
    {
        double targetAngle = isExpanded ? (Data.IsRolledUp ? 180.0 : 0.0) : -90.0;
        if (RollUpChevronRotate != null)
        {
            if (animate && _isInitialized)
            {
                AnimateDouble(RollUpChevronRotate, RotateTransform.AngleProperty, targetAngle, TimeSpan.FromMilliseconds(240), SpringMedium, desiredFrameRate: GetTargetAnimationFps());
            }
            else
            {
                RollUpChevronRotate.BeginAnimation(RotateTransform.AngleProperty, null);
                RollUpChevronRotate.Angle = targetAngle;
            }
        }

        Rect targetRect = ComputeDesiredWindowBounds(isExpanded);
        bool collapsedStrip = IsEdgeDocked && !isExpanded;

        if (!animate || !_isInitialized)
        {
            MinWidth = collapsedStrip ? EdgeDockHelper.CollapsedStripThicknessDip : FenceLayoutEngine.DefaultMinWidth;
            MinHeight = collapsedStrip
                ? EdgeDockHelper.CollapsedStripThicknessDip
                : (isExpanded ? FenceLayoutEngine.DefaultMinHeight : CollapsedHeight);
            ApplyEdgeStripOverlayVisuals(collapsedStrip);
            if (!collapsedStrip)
            {
                HeaderBorder.CornerRadius = isExpanded ? new CornerRadius(7, 7, 0, 0) : new CornerRadius(7);
                HeaderBorder.BorderThickness = isExpanded ? new Thickness(0, 0, 0, 1) : new Thickness(0);
            }
            ContentArea.BeginAnimation(OpacityProperty, null);
            ContentArea.Visibility = isExpanded ? Visibility.Visible : Visibility.Collapsed;
            ContentArea.Opacity = isExpanded ? 1.0 : 0.0;

            _isApplyingProgrammaticBounds = true;
            try
            {
                ApplyWindowRectNativeOrWpf(targetRect);
                _lastKnownBounds = targetRect;
            }
            finally
            {
                _isApplyingProgrammaticBounds = false;
            }
            return;
        }

        // 过渡动画期间先放开 MinWidth/MinHeight，避免首帧被 WM_GETMINMAXINFO 瞬间钳制
        double curW = ActualWidth > 0 ? ActualWidth : Width;
        double curH = ActualHeight > 0 ? ActualHeight : Height;
        MinWidth = Math.Min(EdgeDockHelper.CollapsedStripThicknessDip, Math.Min(curW, targetRect.Width));
        MinHeight = Math.Min(EdgeDockHelper.CollapsedStripThicknessDip, Math.Min(curH, targetRect.Height));
        if (isExpanded)
        {
            ApplyEdgeStripOverlayVisuals(showStrip: false);
            HeaderBorder.CornerRadius = new CornerRadius(7, 7, 0, 0);
            HeaderBorder.BorderThickness = new Thickness(0, 0, 0, 1);
        }

        AnimateRollUpOrDockBounds(targetRect, isExpanded, collapsedStrip);
    }

    private void AnimateRollUpOrDockBounds(Rect targetRect, bool isExpanded, bool collapsedStrip)
    {
        if (_rollUpRenderHandler != null)
        {
            CompositionTarget.Rendering -= _rollUpRenderHandler;
            _rollUpRenderHandler = null;
        }

        var startRect = new Rect(
            Left,
            Top,
            ActualWidth > 0 ? ActualWidth : Width,
            ActualHeight > 0 ? ActualHeight : Height);
        bool switchedCollapsedCorners = false;
        int fps = GetTargetAnimationFps();

        if (isExpanded)
        {
            ContentArea.Visibility = Visibility.Visible;
            AnimateDouble(ContentArea, OpacityProperty, 0.0, 1.0, TimeSpan.FromMilliseconds(200), EaseOutCubic, desiredFrameRate: fps);
        }
        else
        {
            AnimateDouble(ContentArea, OpacityProperty, ContentArea.Opacity, 0.0, TimeSpan.FromMilliseconds(120), desiredFrameRate: fps);
        }

        double durationMs = Motion.IsReduced ? 1.0 : 210.0;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        TimeSpan lastRenderTime = TimeSpan.MinValue;
        bool hasLastOp = false;
        Win32Interop.WindowBoundsOp lastOp = default;

        EventHandler? handler = null;
        handler = (_, args) =>
        {
            if (args is RenderingEventArgs rea)
            {
                if (rea.RenderingTime == lastRenderTime) return;
                lastRenderTime = rea.RenderingTime;
            }

            double t = Math.Min(1.0, sw.Elapsed.TotalMilliseconds / durationMs);
            double ease = isExpanded ? EaseOutSoftBack(t) : MotionPhysicsHelper.EaseOutCubic(t);
            double curL = t >= 1.0 ? targetRect.Left : startRect.Left + (targetRect.Left - startRect.Left) * ease;
            double curT = t >= 1.0 ? targetRect.Top : startRect.Top + (targetRect.Top - startRect.Top) * ease;
            double curW = t >= 1.0 ? targetRect.Width : Math.Max(EdgeDockHelper.CollapsedStripThicknessDip, startRect.Width + (targetRect.Width - startRect.Width) * ease);
            double curH = t >= 1.0 ? targetRect.Height : Math.Max(EdgeDockHelper.CollapsedStripThicknessDip, startRect.Height + (targetRect.Height - startRect.Height) * ease);

            if (!isExpanded && !collapsedStrip && !switchedCollapsedCorners && curH <= CollapsedHeight + 8.0)
            {
                switchedCollapsedCorners = true;
                HeaderBorder.CornerRadius = new CornerRadius(7);
                HeaderBorder.BorderThickness = new Thickness(0);
            }

            var stepRect = new Rect(curL, curT, curW, curH);
            if (_hwnd != IntPtr.Zero)
            {
                var op = ComputeDeviceBoundsOp(stepRect);
                if (!hasLastOp ||
                    t >= 1.0 ||
                    op.X != lastOp.X ||
                    op.Y != lastOp.Y ||
                    op.Width != lastOp.Width ||
                    op.Height != lastOp.Height)
                {
                    hasLastOp = true;
                    lastOp = op;
                    _isApplyingProgrammaticBounds = true;
                    try
                    {
                        Win32Interop.ApplyWindowBoundsAtomic(_hwnd, op.X, op.Y, op.Width, op.Height);
                    }
                    finally
                    {
                        _isApplyingProgrammaticBounds = false;
                    }
                }
            }
            else
            {
                _isApplyingProgrammaticBounds = true;
                try
                {
                    ApplyWindowRectNativeOrWpf(stepRect);
                }
                finally
                {
                    _isApplyingProgrammaticBounds = false;
                }
            }

            if (t >= 1.0)
            {
                CompositionTarget.Rendering -= handler;
                if (ReferenceEquals(_rollUpRenderHandler, handler))
                    _rollUpRenderHandler = null;

                MinWidth = collapsedStrip ? EdgeDockHelper.CollapsedStripThicknessDip : FenceLayoutEngine.DefaultMinWidth;
                MinHeight = collapsedStrip
                    ? EdgeDockHelper.CollapsedStripThicknessDip
                    : (isExpanded ? FenceLayoutEngine.DefaultMinHeight : CollapsedHeight);
                if (!isExpanded)
                {
                    ContentArea.Visibility = Visibility.Collapsed;
                    if (collapsedStrip)
                    {
                        ApplyEdgeStripOverlayVisuals(showStrip: true);
                    }
                    else
                    {
                        HeaderBorder.CornerRadius = new CornerRadius(7);
                        HeaderBorder.BorderThickness = new Thickness(0);
                    }
                }
                _lastKnownBounds = targetRect;
                ApplyVisualStyle(animate: false);

                if (isExpanded)
                {
                    PlayBadgeTwinkle();
                }
            }
        };

        _rollUpRenderHandler = handler;
        ApplyVisualStyle(animate: false);
        CompositionTarget.Rendering += handler;
    }

    private void OnWindowMouseEnter(object sender, MouseEventArgs e)
    {
        _isMouseOverFence = true;
        _outsidePollCount = 0;
        ApplyVisualStyle(animate: true);

        if (!_isSuppressedByFullscreen &&
            !IsCurrentlyExpanded &&
            (IsEdgeDocked || Data.IsRolledUp))
        {
            _peekExpandTimer.Interval = TimeSpan.FromMilliseconds(IsEdgeDocked ? 160 : 130);
            _peekExpandTimer.Start();
        }
    }

    private void OnWindowMouseLeave(object sender, MouseEventArgs e)
    {
        _peekExpandTimer.Stop();
        _isMouseOverFence = false;
        ApplyVisualStyle(animate: true);
    }

    private void OnPeekExpandTimerTick(object? sender, EventArgs e)
    {
        _peekExpandTimer.Stop();
        if (_isSuppressedByFullscreen || _isDraggingMove || IsCurrentlyExpanded || !IsCursorInsideWindow())
            return;
        if (!IsEdgeDocked && !Data.IsRolledUp)
            return;

        _isPeeking = true;
        _outsidePollCount = 0;
        ApplyCollapseOrDockVisualState(isExpanded: true, animate: true);
        RefreshInteractionState();
        _peekCollapsePollTimer.Start();
    }

    private void OnPeekCollapsePollTick(object? sender, EventArgs e)
    {
        if (!_isPeeking || _isPinnedOpen || (!IsEdgeDocked && !Data.IsRolledUp))
        {
            _peekCollapsePollTimer.Stop();
            return;
        }

        if (_isContextMenuOpen ||
            _isMemoInputFocused ||
            _isDraggingMove ||
            _isInResizeLoop ||
            _isDragHovering ||
            _isDraggingOutItem ||
            _itemsView?.IsSubFenceInteracting == true ||
            _activeSubFenceCreatePopover != null ||
            TitleEditBox.Visibility == Visibility.Visible ||
            IsCursorInsideWindow())
        {
            _outsidePollCount = 0;
            return;
        }

        // 双次轮询确认（约 440ms 防微颤缓冲）再平滑缩回，避免鼠标边缘轻微滑出瞬间闪退
        _outsidePollCount++;
        if (_outsidePollCount < 2)
            return;

        _peekCollapsePollTimer.Stop();
        _isPeeking = false;
        _outsidePollCount = 0;
        ApplyCollapseOrDockVisualState(isExpanded: false, animate: true);
        RefreshInteractionState();
    }

    private bool IsCursorInsideWindow()
    {
        if (_hwnd == IntPtr.Zero) return false;
        if (!Win32Interop.GetCursorPos(out var pt)) return false;
        if (!Win32Interop.GetWindowRect(_hwnd, out var rect)) return false;

        return pt.X >= rect.Left - 4 && pt.X <= rect.Right + 4 &&
               pt.Y >= rect.Top - 4 && pt.Y <= rect.Bottom + 4;
    }
}
