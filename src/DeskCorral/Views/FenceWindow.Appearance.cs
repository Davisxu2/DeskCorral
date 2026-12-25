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
    /// <summary>
    /// 单个围栏的 VSync 垂直同步滑行动画（自动匹配 60/120/144/240/360/480Hz 真实显示器刷新率，单次原子 SetWindowPos）。
    /// </summary>
    public void AnimateToProgrammaticBounds(
        Rect targetBounds,
        int delayMs = 0,
        double durationMs = 350.0,
        bool useOvershoot = true,
        bool bounceOnFinish = true)
    {
        CancelActiveGeometryAnimations();

        bool isCollapsedRolledUp = Data.IsRolledUp && !IsCurrentlyExpanded;
        double targetLeft = Math.Round(targetBounds.Left);
        double targetTop = Math.Round(targetBounds.Top);
        double targetW = Math.Max(FenceLayoutEngine.DefaultMinWidth, Math.Round(targetBounds.Width));
        double targetH = isCollapsedRolledUp
            ? CollapsedHeight
            : Math.Max(FenceLayoutEngine.DefaultMinHeight, Math.Round(targetBounds.Height));

        if (!isCollapsedRolledUp)
        {
            Data.Height = targetH;
        }
        else if (targetBounds.Height >= FenceLayoutEngine.DefaultMinHeight)
        {
            Data.Height = Math.Round(targetBounds.Height);
        }

        double startLeft = Left;
        double startTop = Top;
        double startW = ActualWidth > 0 ? ActualWidth : Width;
        double startH = ActualHeight > 0 ? ActualHeight : Height;

        double clampedDuration = Math.Max(16.0, durationMs);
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

            double elapsed = sw.Elapsed.TotalMilliseconds - delayMs;
            if (elapsed < 0) return;

            double t = Math.Min(1.0, elapsed / clampedDuration);
            double ease = useOvershoot ? EaseOutSoftBack(t) : MotionPhysicsHelper.EaseOutCubic(t);

            double curL = t >= 1.0 ? targetLeft : startLeft + (targetLeft - startLeft) * ease;
            double curT = t >= 1.0 ? targetTop : startTop + (targetTop - startTop) * ease;
            double curW = t >= 1.0 ? targetW : Math.Max(FenceLayoutEngine.DefaultMinWidth, startW + (targetW - startW) * ease);
            double curH = t >= 1.0 ? targetH : Math.Max(CollapsedHeight, startH + (targetH - startH) * ease);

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
                if (ReferenceEquals(_boundsRenderHandler, handler))
                    _boundsRenderHandler = null;

                Data.Left = targetLeft;
                Data.Top = isCollapsedRolledUp && Data.RollUpUpward
                    ? Math.Round(EdgeDockHelper.ResolveExpandedTopAfterCollapsedDrag(
                        targetTop, Data.Height, isRolledUp: true, rollUpUpward: true, CollapsedHeight))
                    : targetTop;
                Data.Width = targetW;
                _lastKnownBounds = new Rect(targetLeft, targetTop, targetW, targetH);
                ApplyVisualStyle(animate: false);
                if (bounceOnFinish)
                {
                    PlayMicroBounce(1.014, 210);
                }
            }
        };

        _boundsRenderHandler = handler;
        ApplyVisualStyle(animate: false);
        CompositionTarget.Rendering += handler;
    }

    public static double EaseOutSoftBack(double t)
    {
        const double c1 = 0.62;
        const double c3 = c1 + 1.0;
        double u = t - 1.0;
        return 1.0 + c3 * u * u * u + c1 * u * u;
    }

    private static void AnimateDouble<T>(
        T target,
        DependencyProperty property,
        double to,
        TimeSpan duration,
        IEasingFunction? easing = null,
        EventHandler? completed = null,
        int desiredFrameRate = RenderPerformancePolicy.DefaultFrameRate)
        where T : DependencyObject, IAnimatable
    {
        double from = (double)target.GetValue(property);
        AnimateDouble(target, property, from, to, duration, easing, completed, desiredFrameRate);
    }

    private static void AnimateDouble<T>(
        T target,
        DependencyProperty property,
        double from,
        double to,
        TimeSpan duration,
        IEasingFunction? easing = null,
        EventHandler? completed = null,
        int desiredFrameRate = RenderPerformancePolicy.DefaultFrameRate)
        where T : DependencyObject, IAnimatable
    {
        // 先清理旧时钟并写入目标本地值，再使用 FillBehavior.Stop 播放过渡动画：
        // 动画结束后自动释放时钟，避免 HoldEnd 锁死属性和常驻内存开销。
        target.BeginAnimation(property, null);
        target.SetValue(property, to);

        // 性能模式 / 系统关闭动画：时长压为 0，立即到位（Completed 回调照常触发）
        duration = Motion.Scale(duration);
        var anim = new DoubleAnimation(from, to, duration)
        {
            EasingFunction = easing,
            FillBehavior = FillBehavior.Stop
        };
        if (desiredFrameRate > 0)
        {
            Timeline.SetDesiredFrameRate(anim, desiredFrameRate);
        }
        if (completed != null)
        {
            anim.Completed += completed;
        }
        target.BeginAnimation(property, anim);
    }

    private void PlayBadgeTwinkle()
    {
        if (KindBadgeScale == null || KindBadgeRotate == null || Motion.IsReduced) return;
        int fps = GetTargetAnimationFps();

        var pop = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
        pop.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        pop.KeyFrames.Add(new EasingDoubleKeyFrame(1.26, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(135)), SpringBouncy));
        pop.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(310)), EaseOutCubic));
        Timeline.SetDesiredFrameRate(pop, fps);
        KindBadgeScale.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
        KindBadgeScale.BeginAnimation(ScaleTransform.ScaleYProperty, pop);

        if (Data.Kind is FenceKind.FolderPortal or FenceKind.Memo)
        {
            var wiggle = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
            wiggle.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
            wiggle.KeyFrames.Add(new EasingDoubleKeyFrame(-13, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(95))));
            wiggle.KeyFrames.Add(new EasingDoubleKeyFrame(9, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(195))));
            wiggle.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(310)), EaseOutCubic));
            Timeline.SetDesiredFrameRate(wiggle, fps);
            KindBadgeRotate.BeginAnimation(RotateTransform.AngleProperty, wiggle);
        }
        else
        {
            var spin = new DoubleAnimation(0, 90, TimeSpan.FromMilliseconds(380))
            {
                EasingFunction = SpringMedium,
                FillBehavior = FillBehavior.Stop
            };
            Timeline.SetDesiredFrameRate(spin, fps);
            KindBadgeRotate.BeginAnimation(RotateTransform.AngleProperty, spin);
        }
    }

    private void PlayMicroBounce(double peakScale = 1.014, int durationMs = 210)
    {
        if (RootScale == null || Motion.IsReduced) return;
        int fps = GetTargetAnimationFps();

        var pulse = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
        pulse.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        pulse.KeyFrames.Add(new EasingDoubleKeyFrame(peakScale, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(durationMs * 0.42)), EaseOutCubic));
        pulse.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(durationMs)), SpringSoft));
        Timeline.SetDesiredFrameRate(pulse, fps);
        RootScale.BeginAnimation(ScaleTransform.ScaleXProperty, pulse);
        RootScale.BeginAnimation(ScaleTransform.ScaleYProperty, pulse);
    }

    private double GetWindowTargetOpacity() => 1.0;

    /// <summary>
    /// 围栏启动 / 新建时的弹性浮现入场动效。
    /// </summary>
    public async void PlayEntranceAnimation(int delayMs = 0)
    {
        if (_manager.Settings.AreFencesHidden || _allowClose) return;

        int version = ++_visibilityAnimVersion;
        _isVisibilityAnimating = true;
        double targetOpacity = GetWindowTargetOpacity();

        try
        {
            BeginAnimation(OpacityProperty, null);
            RootScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            RootScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            RootTranslate.BeginAnimation(TranslateTransform.YProperty, null);

            Opacity = 0;
            RootScale.ScaleX = 0.93;
            RootScale.ScaleY = 0.93;
            RootTranslate.Y = 14;

            if (delayMs > 0)
            {
                await Task.Delay(delayMs);
            }

            if (_allowClose || !IsLoaded || version != _visibilityAnimVersion || _manager.Settings.AreFencesHidden)
            {
                if (version == _visibilityAnimVersion)
                {
                    _isVisibilityAnimating = false;
                }
                return;
            }

            int fps = GetTargetAnimationFps();
            AnimateDouble(this, OpacityProperty, 0, targetOpacity, TimeSpan.FromMilliseconds(240), EaseOutCubic, (_, _) =>
            {
                if (version == _visibilityAnimVersion)
                {
                    _isVisibilityAnimating = false;
                }
            }, desiredFrameRate: fps);
            AnimateDouble(RootScale, ScaleTransform.ScaleXProperty, 0.93, 1.0, TimeSpan.FromMilliseconds(340), SpringSoft, desiredFrameRate: fps);
            AnimateDouble(RootScale, ScaleTransform.ScaleYProperty, 0.93, 1.0, TimeSpan.FromMilliseconds(340), SpringSoft, desiredFrameRate: fps);
            AnimateDouble(RootTranslate, TranslateTransform.YProperty, 14, 0, TimeSpan.FromMilliseconds(310), EaseOutCubic, desiredFrameRate: fps);
        }
        catch (Exception) when (_allowClose || !IsLoaded)
        {
            if (version == _visibilityAnimVersion)
            {
                _isVisibilityAnimating = false;
            }
        }
    }

    public Rect GetCurrentEffectiveBounds()
    {
        double w = ActualWidth > 0 ? ActualWidth : Width;
        double h = ActualHeight > 0 ? ActualHeight : (Data.IsRolledUp ? CollapsedHeight : Height);
        return new Rect(Left, Top, w, h);
    }

    private void OnWindowActivated(object? sender, EventArgs e)
    {
        _isFenceActivated = true;
        _manager.RefreshAllEdgeDockFullscreenSuppression();
        ApplyVisualStyle(animate: true);
    }

    private void OnWindowDeactivated(object? sender, EventArgs e)
    {
        _isFenceActivated = false;
        if (!_isContextMenuOpen)
        {
            ClearSelection();
        }
        ApplyVisualStyle(animate: true);
    }

    private bool HasSelectedTile => _selectedTile != null;

    private Color GetCachedTintColor()
    {
        string? hex = Data.TintColor;
        if (_cachedTintHex != null && string.Equals(_cachedTintHex, hex, StringComparison.Ordinal))
            return _cachedTintColor;

        _cachedTintColor = FencePalette.ParseHexColor(hex, Color.FromRgb(22, 26, 34));
        _cachedTintHex = hex ?? string.Empty;
        return _cachedTintColor;
    }

    private Color GetCachedHeaderColor()
    {
        string? hex = Data.HeaderColor;
        if (_cachedHeaderHex != null && string.Equals(_cachedHeaderHex, hex, StringComparison.Ordinal))
            return _cachedHeaderColor;

        _cachedHeaderColor = FencePalette.ParseHexColor(hex, Color.FromRgb(30, 36, 48));
        _cachedHeaderHex = hex ?? string.Empty;
        return _cachedHeaderColor;
    }

    public void ApplyVisualStyle(bool animate = false)
    {
        var mode = _manager.EffectiveBackdropMode;
        bool isRenaming = TitleEditBox != null && TitleEditBox.Visibility == Visibility.Visible;
        bool isSelectedOrFocused = _isFenceActivated || _isMemoInputFocused || HasSelectedTile || _isDragHovering || _isContextMenuOpen || isRenaming;
        bool isHovered = _isMouseOverFence;
        bool isPureBlackClock = Data.Kind == FenceKind.Clock && Data.ClockPureBlackCard;

        var tintColor = GetCachedTintColor();
        var headerColor = GetCachedHeaderColor();
        bool isLightTint = !isPureBlackClock && FencePalette.IsLightColor(tintColor);
        int renderTier = GetCurrentRenderTier();

        // 实时拖动、联动缩放、几何动画或软件渲染（Tier 0）期间自动采用轻量 DWM 高斯模糊；
        // 透明转模糊模式亦使用轻量 GaussianBlur，消除悬停瞬间的同步 DWM Acrylic 初始化卡顿
        bool isInMotion = _isDraggingMove || _isInResizeLoop || _isMotionBackdropFast || _rollUpRenderHandler != null || _boundsRenderHandler != null;
        var targetDwmBackdrop = RenderPerformancePolicy.ResolveVisualBackdrop(
            mode,
            isPureBlackClock,
            isHovered,
            isSelectedOrFocused,
            isInMotion,
            renderTier);

        uint acrylicBaseAbgr = FencePalette.MakeDwmAcrylicBaseAbgr(tintColor, isLightTint);
        bool backdropChanged = _currentDwmBackdrop != targetDwmBackdrop;
        bool lightChanged = _currentDwmIsLight != isLightTint;
        bool acrylicTintChanged = targetDwmBackdrop == Win32Interop.FenceVisualBackdrop.Acrylic && _currentDwmAcrylicAbgr != acrylicBaseAbgr;
        if (_hwnd != IntPtr.Zero && (backdropChanged || lightChanged || acrylicTintChanged))
        {
            _currentDwmBackdrop = targetDwmBackdrop;
            _currentDwmIsLight = isLightTint;
            _currentDwmAcrylicAbgr = acrylicBaseAbgr;
            // 围栏不让 DWM 铺渐变色（新版 Win11 会近乎不透明地铺满，导致“背景不透明度”失效），颜色浓度完全由 RootBorder 画刷控制
            Win32Interop.UpdateFenceBackdropAccent(
                _hwnd, targetDwmBackdrop, updateDarkMode: lightChanged, isLightTint, acrylicBaseAbgr, useDwmGradientTint: false);
        }

        // 常驻材质（始终亚克力/轻量磨砂/纯色）在悬停时保持正文与标题栏底色恒定，仅瞬时提亮 1px 边框，
        // 避免鼠标每次划过围栏都触发 4 个整窗 ColorAnimation 与 180ms 连续 DWM 重合成风暴
        bool animateHoverSurface = RenderPerformancePolicy.ShouldAnimateHoverSurfaceColor(mode, isPureBlackClock);

        // 结合材质与实际有效 Alpha 判断深/浅前景，确保透明静默态与极低不透明度纯色浅底在深壁纸下依然清晰可读
        var (computedBodyAlpha, computedHeaderAlpha) = FencePalette.ComputeSurfaceAlphas(
            targetDwmBackdrop, Data.BackgroundOpacity, isLightTint, isHovered: animateHoverSurface && isHovered);
        if (targetDwmBackdrop == Win32Interop.FenceVisualBackdrop.Solid &&
            _manager.IsPerformanceModeActive &&
            _manager.Settings.BackdropMode != FenceBackdropMode.SolidTranslucent)
        {
            // 性能模式代替用户的磨砂材质：用近乎不透明的主题底色呈现（合成最省），
            // 避免低透明度浅色主题叠在 DWM 深色底上变成发灰的脏色
            computedBodyAlpha = Math.Max(computedBodyAlpha, (byte)0xEB);
            computedHeaderAlpha = Math.Max(computedHeaderAlpha, (byte)0xF2);
        }
        bool isLightSurface = !isPureBlackClock &&
                              targetDwmBackdrop != Win32Interop.FenceVisualBackdrop.Transparent &&
                              FencePalette.ShouldUseDarkForeground(tintColor, computedBodyAlpha);
        ApplySurfaceContrastTheme(isLightSurface);

        Color targetBodyColor;
        Color targetHeaderColor;
        Color targetRootBorder;
        Color targetHeaderBorder;
        double targetActionsOpacity;
        double targetGlassSheenOpacity;

        if (isPureBlackClock)
        {
            targetBodyColor = Color.FromArgb(246, 6, 7, 10);
            targetHeaderColor = Color.FromArgb(246, 6, 7, 10);
            targetRootBorder = _isSnappedToGuide
                ? Color.FromArgb(0xCC, 0x0A, 0x84, 0xFF)
                : (isHovered ? Color.FromArgb(0x52, 255, 255, 255) : Color.FromArgb(0x22, 255, 255, 255));
            targetHeaderBorder = Color.FromArgb(0, 255, 255, 255);
            targetActionsOpacity = 0.0;
            targetGlassSheenOpacity = isHovered ? 0.55 : 0.0;
        }
        else if (targetDwmBackdrop == Win32Interop.FenceVisualBackdrop.Transparent)
        {
            // 「仅选中高斯模糊」在鼠标悬停但未选中时保持无模糊，仅浮现极轻透明描边与按钮提示可点击
            bool isSelectOnlyHoverHint = mode == FenceBackdropMode.TransparentToBlurOnSelect && isHovered && !isSelectedOrFocused;
            if (isSelectOnlyHoverHint)
            {
                targetBodyColor = Color.FromArgb(0x26, tintColor.R, tintColor.G, tintColor.B);
                targetHeaderColor = Color.FromArgb(0x36, headerColor.R, headerColor.G, headerColor.B);
                targetRootBorder = Color.FromArgb(0x48, 255, 255, 255);
                targetHeaderBorder = Color.FromArgb(0x1E, 255, 255, 255);
                targetActionsOpacity = 0.85;
                targetGlassSheenOpacity = 0.35;
            }
            else
            {
                // Alpha=1 保持肉眼完全透明，同时确保 WPF 空白区域依然能接收鼠标悬停与点击事件
                targetBodyColor = Color.FromArgb(1, 0, 0, 0);
                targetHeaderColor = Color.FromArgb(1, 0, 0, 0);
                targetRootBorder = Color.FromArgb(0, 255, 255, 255);
                targetHeaderBorder = Color.FromArgb(0, 255, 255, 255);
                targetActionsOpacity = 0.0;
                targetGlassSheenOpacity = 0.0;
            }
        }
        else if (targetDwmBackdrop == Win32Interop.FenceVisualBackdrop.Solid)
        {
            // 纯色半透明仅通过背景画刷 Alpha 控制通透度，保持窗口整体 Opacity=1.0 使文字与图标 100% 锐利
            targetBodyColor = Color.FromArgb(computedBodyAlpha, tintColor.R, tintColor.G, tintColor.B);
            targetHeaderColor = Color.FromArgb(computedHeaderAlpha, headerColor.R, headerColor.G, headerColor.B);
            targetRootBorder = _isSnappedToGuide
                ? Color.FromArgb(0xCC, 0x0A, 0x84, 0xFF)
                : isLightSurface
                    ? (isHovered ? Color.FromArgb(0x48, 0, 0, 0) : Color.FromArgb(0x26, 0, 0, 0))
                    : (isHovered ? Color.FromArgb(0x58, 255, 255, 255) : Color.FromArgb(0x2C, 255, 255, 255));
            targetHeaderBorder = isLightSurface
                ? Color.FromArgb(0x18, 0, 0, 0)
                : Color.FromArgb(0x1E, 255, 255, 255);
            targetActionsOpacity = (isHovered || isSelectedOrFocused) ? 1.0 : 0.0;
            targetGlassSheenOpacity = 0.0;
        }
        else // Acrylic / GaussianBlur：跨焦点常驻磨砂 + 静态光学晶体高光边，悬停仅瞬时提亮 1px 外框
        {
            targetBodyColor = Color.FromArgb(computedBodyAlpha, tintColor.R, tintColor.G, tintColor.B);
            targetHeaderColor = Color.FromArgb(computedHeaderAlpha, headerColor.R, headerColor.G, headerColor.B);
            bool isDynamicBlurFocus = mode is FenceBackdropMode.TransparentToBlurOnHover or FenceBackdropMode.TransparentToBlurOnSelect && isSelectedOrFocused;
            targetRootBorder = _isSnappedToGuide
                ? Color.FromArgb(0xCC, 0x2F, 0x8C, 0xFF)
                : isDynamicBlurFocus
                    ? (isLightSurface ? Color.FromArgb(0x99, 0x00, 0x7A, 0xFF) : Color.FromArgb(0x8C, 0x2F, 0x8C, 0xFF))
                    : isLightSurface
                        ? (isHovered ? Color.FromArgb(0xD8, 255, 255, 255) : Color.FromArgb(0xA6, 255, 255, 255))
                        : (isHovered ? Color.FromArgb(0x78, 255, 255, 255) : Color.FromArgb(0x46, 255, 255, 255));
            targetHeaderBorder = isLightSurface
                ? Color.FromArgb(animateHoverSurface && isHovered ? (byte)0x24 : (byte)0x16, 0, 0, 0)
                : Color.FromArgb(animateHoverSurface && isHovered ? (byte)0x2E : (byte)0x1C, 255, 255, 255);
            targetActionsOpacity = (isHovered || isSelectedOrFocused) ? 1.0 : 0.0;
            targetGlassSheenOpacity = animateHoverSurface
                ? (isHovered ? 0.94 : (isLightSurface ? 0.72 : 0.60))
                : (isLightSurface ? 0.72 : 0.60);
        }

        // 透明态自动加深文件名标签保护底，磨砂态则回归轻盈透底，兼顾可读性与通透美感
        bool needTransparentPill = targetDwmBackdrop == Win32Interop.FenceVisualBackdrop.Transparent;
        if (_isTransparentLabelPillApplied != needTransparentPill)
        {
            _isTransparentLabelPillApplied = needTransparentPill;
            Resources["TileLabelPillBrush"] = needTransparentPill
                ? TileLabelPillTransparentBrush
                : (isLightSurface ? TileLabelPillLightFrostedBrush : TileLabelPillDarkFrostedBrush);
        }

        bool shouldAnimate = animate && _isInitialized && RenderPerformancePolicy.ShouldAnimateHoverTransition(renderTier);
        int targetFps = shouldAnimate ? GetTargetAnimationFps(targetDwmBackdrop) : RenderPerformancePolicy.DefaultFrameRate;
        bool bodyChanged = _lastTargetBodyColor != targetBodyColor;

        if (bodyChanged)
        {
            _lastTargetBodyColor = targetBodyColor;
            TransitionBorderBrush(RootBorder, Border.BackgroundProperty, targetBodyColor, shouldAnimate, targetFps);
        }
        if (_lastTargetRootBorder != targetRootBorder)
        {
            _lastTargetRootBorder = targetRootBorder;
            // 常驻材质仅因悬停改变边框时直接切换预冻结画刷（零动画、零堆分配、单帧完成）；主题/透明度/透明转模糊切换仍保留渐变
            bool animateRootBorder = shouldAnimate && (animateHoverSurface || bodyChanged);
            TransitionBorderBrush(RootBorder, Border.BorderBrushProperty, targetRootBorder, animateRootBorder, targetFps);
        }
        if (_lastTargetHeaderColor != targetHeaderColor)
        {
            _lastTargetHeaderColor = targetHeaderColor;
            TransitionBorderBrush(HeaderBorder, Border.BackgroundProperty, targetHeaderColor, shouldAnimate, targetFps);
        }
        if (_lastTargetHeaderBorder != targetHeaderBorder)
        {
            _lastTargetHeaderBorder = targetHeaderBorder;
            bool animateHeaderBorder = shouldAnimate && (animateHoverSurface || bodyChanged);
            TransitionBorderBrush(HeaderBorder, Border.BorderBrushProperty, targetHeaderBorder, animateHeaderBorder, targetFps);
        }

        if (HoverGlassSheen != null && Math.Abs(_lastTargetGlassOpacity - targetGlassSheenOpacity) > 0.001)
        {
            _lastTargetGlassOpacity = targetGlassSheenOpacity;
            if (shouldAnimate)
            {
                AnimateDouble(HoverGlassSheen, OpacityProperty, targetGlassSheenOpacity, TimeSpan.FromMilliseconds(160), EaseOutCubic, desiredFrameRate: targetFps);
            }
            else
            {
                HoverGlassSheen.BeginAnimation(OpacityProperty, null);
                HoverGlassSheen.Opacity = targetGlassSheenOpacity;
            }
        }

        if (HeaderActionsPanel != null && Math.Abs(_lastTargetActionsOpacity - targetActionsOpacity) > 0.001)
        {
            _lastTargetActionsOpacity = targetActionsOpacity;
            HeaderActionsPanel.IsHitTestVisible = targetActionsOpacity > 0.05;
            if (shouldAnimate)
            {
                AnimateDouble(HeaderActionsPanel, OpacityProperty, targetActionsOpacity, TimeSpan.FromMilliseconds(150), EaseOutCubic, desiredFrameRate: targetFps);
            }
            else
            {
                HeaderActionsPanel.BeginAnimation(OpacityProperty, null);
                HeaderActionsPanel.Opacity = targetActionsOpacity;
            }
        }

        if (_clockView != null && Data.Kind == FenceKind.Clock)
        {
            _clockView.SetTransparentReadabilityShadow(targetDwmBackdrop == Win32Interop.FenceVisualBackdrop.Transparent && !isPureBlackClock);

            double targetClockActionsOpacity = (isHovered || _isContextMenuOpen) ? 1.0 : 0.0;
            if (Math.Abs(_lastTargetClockActionsOpacity - targetClockActionsOpacity) > 0.001)
            {
                _lastTargetClockActionsOpacity = targetClockActionsOpacity;
                _clockView.ClockFloatingActions.IsHitTestVisible = targetClockActionsOpacity > 0.05;
                if (shouldAnimate)
                {
                    AnimateDouble(_clockView.ClockFloatingActions, OpacityProperty, targetClockActionsOpacity, TimeSpan.FromMilliseconds(150), EaseOutCubic, desiredFrameRate: targetFps);
                }
                else
                {
                    _clockView.ClockFloatingActions.BeginAnimation(OpacityProperty, null);
                    _clockView.ClockFloatingActions.Opacity = targetClockActionsOpacity;
                }
            }
        }

        if (_memoView != null && Data.Kind == FenceKind.Memo)
        {
            _memoView.SetTransparentReadabilityVeil(targetDwmBackdrop == Win32Interop.FenceVisualBackdrop.Transparent);
        }
        _agendaView?.SetTransparentReadabilityVeil(targetDwmBackdrop == Win32Interop.FenceVisualBackdrop.Transparent);

        // 所有材质均通过背景画刷 Alpha 控制通透度，保持窗口整体 Opacity=1.0 使文字和图标 100% 锐利
        if ((!_manager.Settings.AreFencesHidden || _isPeekTopmost) && !_isVisibilityAnimating)
        {
            BeginAnimation(OpacityProperty, null);
            Opacity = GetWindowTargetOpacity();
        }

        RefreshPrivacyOverlay(animate: shouldAnimate);
    }

    private void ApplySurfaceContrastTheme(bool isLightSurface)
    {
        if (_isLightSurfaceApplied == isLightSurface)
            return;

        _isLightSurfaceApplied = isLightSurface;

        foreach (var (key, dark, light) in SurfaceResourcePairs)
        {
            Resources[key] = isLightSurface ? light : dark;
        }
        if (_isTransparentLabelPillApplied == true)
        {
            Resources["TileLabelPillBrush"] = TileLabelPillTransparentBrush;
        }

        if (TitleText != null)
        {
            TitleText.Foreground = isLightSurface ? TitleLightSurfaceBrush : TitleDarkSurfaceBrush;
        }
        if (TitleShadowText != null)
        {
            TitleShadowText.Opacity = isLightSurface ? 0.0 : 1.0;
        }
        if (TitleEditBox != null)
        {
            TitleEditBox.Background = isLightSurface ? EditBgLightBrush : EditBgDarkBrush;
            TitleEditBox.BorderBrush = isLightSurface ? EditBorderLightBrush : EditBorderDarkBrush;
            TitleEditBox.Foreground = isLightSurface ? TitleLightSurfaceBrush : TitleDarkSurfaceBrush;
        }
        if (HeaderLockIndicator != null)
        {
            HeaderLockIndicator.Stroke = isLightSurface ? LockLightSurfaceBrush : LockDarkSurfaceBrush;
        }
        if (KindBadgePath != null)
        {
            // 角标仅保留给传送门与备忘录，统一暖琥珀色（自定义围栏不显示角标）
            KindBadgePath.Stroke = isLightSurface ? BadgeAmberLightBrush : BadgeAmberBrush;
        }
        if (HeaderMetaText != null)
        {
            HeaderMetaText.Foreground = isLightSurface ? HeaderMetaLightSurfaceBrush : HeaderMetaDarkSurfaceBrush;
        }

        _itemsView?.SetLightSurfaceTheme(isLightSurface);
        RefreshPrivacyOverlay(animate: false);
        _memoView?.SetLightSurfaceTheme(isLightSurface);
        foreach (var row in _memoChecklistRows)
        {
            row.IsLightSurface = isLightSurface;
        }
        _clockView?.SetLightSurfaceTheme(isLightSurface);
        _agendaView?.SetLightSurfaceTheme(isLightSurface);
    }

    private static SolidColorBrush GetCachedFrozenBrush(Color color)
    {
        uint key = ((uint)color.A << 24) | ((uint)color.R << 16) | ((uint)color.G << 8) | color.B;
        if (FrozenSurfaceBrushCache.TryGetValue(key, out var cached))
            return cached;

        var brush = new SolidColorBrush(color);
        brush.Freeze();
        if (FrozenSurfaceBrushCache.Count < 128)
        {
            FrozenSurfaceBrushCache[key] = brush;
        }
        return brush;
    }

    private static void TransitionBorderBrush(
        Border border,
        DependencyProperty property,
        Color targetColor,
        bool animate,
        int desiredFrameRate = RenderPerformancePolicy.DefaultFrameRate)
    {
        if (!animate || Motion.IsReduced)
        {
            border.SetValue(property, GetCachedFrozenBrush(targetColor));
            return;
        }

        SolidColorBrush brush;
        if (border.GetValue(property) is SolidColorBrush existing && !existing.IsFrozen)
        {
            brush = existing;
        }
        else
        {
            var startColor = border.GetValue(property) is SolidColorBrush frozen
                ? frozen.Color
                : Color.FromArgb(0, targetColor.R, targetColor.G, targetColor.B);
            brush = new SolidColorBrush(startColor);
            border.SetValue(property, brush);
        }

        Color currentColor = brush.Color;
        brush.BeginAnimation(SolidColorBrush.ColorProperty, null);
        brush.Color = targetColor;

        var anim = new ColorAnimation(currentColor, targetColor, TimeSpan.FromMilliseconds(160))
        {
            EasingFunction = EaseOutCubic,
            FillBehavior = FillBehavior.Stop
        };
        if (desiredFrameRate > 0)
        {
            Timeline.SetDesiredFrameRate(anim, desiredFrameRate);
        }
        anim.Completed += (_, _) =>
        {
            // 过渡动画结束后自动切换回缓存的冻结画刷，消除静息围栏常驻可变 Freezable 监听开销
            if (ReferenceEquals(border.GetValue(property), brush) && brush.Color == targetColor)
            {
                border.SetValue(property, GetCachedFrozenBrush(targetColor));
            }
        };
        brush.BeginAnimation(SolidColorBrush.ColorProperty, anim);
    }

    public void RefreshInteractionState()
    {
        bool locked = Data.IsLocked || _manager.Settings.LockAllFences;
        bool expanded = IsCurrentlyExpanded;
        bool collapsedStrip = IsEdgeDocked && !expanded;
        ResizeMode = (locked || !expanded) ? ResizeMode.NoResize : ResizeMode.CanResize;
        HeaderBorder.Cursor = locked ? Cursors.Arrow : Cursors.SizeAll;

        if (Data.Kind == FenceKind.Clock)
        {
            MinWidth = FenceLayoutEngine.DefaultMinWidth;
            MinHeight = FenceLayoutEngine.DefaultMinHeight;
            HeaderLockIndicator.Visibility = Visibility.Collapsed;
            PinToggleButton.Visibility = Visibility.Collapsed;
            if (_clockView != null)
            {
                _clockView.ClockSurface.Cursor = locked ? Cursors.Arrow : Cursors.SizeAll;
                _clockView.ClockLockIndicator.Visibility = locked ? Visibility.Visible : Visibility.Collapsed;
            }
        }
        else
        {
            if (_rollUpRenderHandler == null)
            {
                MinWidth = collapsedStrip ? EdgeDockHelper.CollapsedStripThicknessDip : FenceLayoutEngine.DefaultMinWidth;
                MinHeight = collapsedStrip
                    ? EdgeDockHelper.CollapsedStripThicknessDip
                    : (expanded ? FenceLayoutEngine.DefaultMinHeight : CollapsedHeight);
            }
            HeaderLockIndicator.Visibility = locked ? Visibility.Visible : Visibility.Collapsed;

            bool showPin = IsEdgeDocked || (Data.IsRolledUp && expanded);
            PinToggleButton.Visibility = showPin ? Visibility.Visible : Visibility.Collapsed;
            if (showPin)
            {
                PinIconPath.Stroke = _isPinnedOpen ? PinActiveBrush : PinIdleBrush;
                PinIconRotate.Angle = _isPinnedOpen ? 0.0 : 35.0;
                PinToggleButton.ToolTip = _isPinnedOpen ? "取消钉住（移开自动收起）" : "临时钉住保持展开";
            }
        }

        if (_canvasSubFences.Count > 0)
        {
            foreach (var card in _canvasSubFences)
                card.CanEditLayout = !locked;
        }
    }

    public async void SetQuickHidden(bool hidden, bool animate, int staggerDelayMs = 0)
    {
        if (_allowClose) return;
        int version = ++_visibilityAnimVersion;
        double targetOpacity = GetWindowTargetOpacity();

        try
        {
            if (Data.Kind == FenceKind.Clock)
            {
                if (hidden)
                {
                    _clockTimer?.Stop();
                }
                else
                {
                    UpdateClockDisplay(force: true);
                    ScheduleNextClockTick();
                }
            }

            if (!animate)
            {
                _isVisibilityAnimating = false;
                BeginAnimation(OpacityProperty, null);
                Opacity = hidden ? 0 : targetOpacity;
                RootScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                RootScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                RootTranslate.BeginAnimation(TranslateTransform.YProperty, null);
                RootScale.ScaleX = 1.0;
                RootScale.ScaleY = 1.0;
                RootTranslate.Y = 0.0;
                Visibility = hidden ? Visibility.Hidden : Visibility.Visible;
                return;
            }

            _isVisibilityAnimating = true;
            if (staggerDelayMs > 0)
            {
                await Task.Delay(staggerDelayMs);
            }

            if (_allowClose || !IsLoaded || version != _visibilityAnimVersion)
            {
                if (version == _visibilityAnimVersion)
                {
                    _isVisibilityAnimating = false;
                }
                return;
            }

            if (hidden)
            {
                if (!_manager.Settings.AreFencesHidden)
                {
                    _isVisibilityAnimating = false;
                    return;
                }

                int fps = GetTargetAnimationFps();
                var dur = TimeSpan.FromMilliseconds(200);
                AnimateDouble(RootScale, ScaleTransform.ScaleXProperty, RootScale.ScaleX, 0.92, dur, EaseInCubic, desiredFrameRate: fps);
                AnimateDouble(RootScale, ScaleTransform.ScaleYProperty, RootScale.ScaleY, 0.92, dur, EaseInCubic, desiredFrameRate: fps);
                AnimateDouble(RootTranslate, TranslateTransform.YProperty, RootTranslate.Y, 12, dur, EaseInCubic, desiredFrameRate: fps);
                AnimateDouble(this, OpacityProperty, Opacity, 0, dur, EaseInCubic, (_, _) =>
                {
                    if (version != _visibilityAnimVersion) return;
                    _isVisibilityAnimating = false;
                    if (!_allowClose && _manager.Settings.AreFencesHidden)
                    {
                        Visibility = Visibility.Hidden;
                    }
                }, desiredFrameRate: fps);
            }
            else
            {
                if (_manager.Settings.AreFencesHidden)
                {
                    _isVisibilityAnimating = false;
                    return;
                }

                if (!_isSuppressedByFullscreen)
                {
                    Visibility = Visibility.Visible;
                }
                SyncDockAndPeekZOrder();

                int fps = GetTargetAnimationFps();
                var dur = TimeSpan.FromMilliseconds(300);
                AnimateDouble(this, OpacityProperty, 0, targetOpacity, TimeSpan.FromMilliseconds(220), EaseOutCubic, (_, _) =>
                {
                    if (version == _visibilityAnimVersion)
                    {
                        _isVisibilityAnimating = false;
                    }
                }, desiredFrameRate: fps);
                AnimateDouble(RootScale, ScaleTransform.ScaleXProperty, 0.92, 1.0, dur, SpringSoft, desiredFrameRate: fps);
                AnimateDouble(RootScale, ScaleTransform.ScaleYProperty, 0.92, 1.0, dur, SpringSoft, desiredFrameRate: fps);
                AnimateDouble(RootTranslate, TranslateTransform.YProperty, 16, 0, dur, EaseOutCubic, desiredFrameRate: fps);
            }
        }
        catch (Exception) when (_allowClose || !IsLoaded)
        {
            if (version == _visibilityAnimVersion)
            {
                _isVisibilityAnimating = false;
            }
        }
    }
}
