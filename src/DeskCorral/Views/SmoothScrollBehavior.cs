using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using DeskCorral.Services;

namespace DeskCorral.Views;

/// <summary>
/// 高刷 VSync 驱动的平滑滚动附加行为（零第三方依赖、帧率无关指数阻尼）。
/// - 驱动于 <see cref="CompositionTarget.Rendering"/> 并按 RenderingTime 去重，自动贴合 60/120/144/165/240/360/480Hz 显示器刷新率；
/// - 保留 Ctrl+滚轮（如备忘录字号缩放）、边界冒泡、滚动条拖拽即时接管与键盘导航；
/// - 静止时彻底退订 Rendering 事件，零后台 CPU 占用。
/// </summary>
public static class SmoothScrollBehavior
{
    public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
        "IsEnabled",
        typeof(bool),
        typeof(SmoothScrollBehavior),
        new PropertyMetadata(false, OnIsEnabledChanged));

    private static readonly DependencyProperty ControllerProperty = DependencyProperty.RegisterAttached(
        "Controller",
        typeof(SmoothScrollController),
        typeof(SmoothScrollBehavior),
        new PropertyMetadata(null));

    public static bool GetIsEnabled(DependencyObject obj) => (bool)obj.GetValue(IsEnabledProperty);
    public static void SetIsEnabled(DependencyObject obj, bool value) => obj.SetValue(IsEnabledProperty, value);

    private static void OnIsEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement element)
            return;

        if ((bool)e.NewValue)
        {
            if (element.GetValue(ControllerProperty) is null)
            {
                var controller = new SmoothScrollController(element);
                element.SetValue(ControllerProperty, controller);
                controller.Attach();
            }
        }
        else if (element.GetValue(ControllerProperty) is SmoothScrollController existing)
        {
            existing.Detach();
            element.ClearValue(ControllerProperty);
        }
    }

    private sealed class SmoothScrollController
    {
        private readonly FrameworkElement _host;
        private ScrollViewer? _scrollViewer;
        private double _currentOffset;
        private double _targetOffset;
        private double _dampingLambda = MotionPhysicsHelper.WheelDampingLambda;
        private bool _isAnimating;
        private bool _isProgrammaticScroll;
        // ScrollToVerticalOffset 只是排队，ScrollChanged 要到随后的布局阶段才触发（届时 _isProgrammaticScroll 已复位），
        // 因此以“最后一次自身下发的偏移”识别自己的滚动，避免把每一帧误判为用户拖拽而中断动画
        private double _lastProgrammaticOffset = double.NaN;
        private long _lastFrameTicks;
        private TimeSpan _lastRenderTime = TimeSpan.MinValue;

        public SmoothScrollController(FrameworkElement host)
        {
            _host = host;
        }

        public void Attach()
        {
            _host.PreviewMouseWheel += OnPreviewMouseWheel;
            _host.Unloaded += OnHostUnloaded;
            _host.Loaded += OnHostLoaded;
            EnsureScrollViewerBound();
        }

        public void Detach()
        {
            StopAnimation();
            _host.PreviewMouseWheel -= OnPreviewMouseWheel;
            _host.Unloaded -= OnHostUnloaded;
            _host.Loaded -= OnHostLoaded;
            UnbindScrollViewer();
        }

        private void OnHostLoaded(object sender, RoutedEventArgs e)
        {
            EnsureScrollViewerBound();
        }

        private void OnHostUnloaded(object sender, RoutedEventArgs e)
        {
            StopAnimation();
        }

        private ScrollViewer? EnsureScrollViewerBound()
        {
            if (_scrollViewer is not null && PresentationSource.FromVisual(_scrollViewer) is not null)
                return _scrollViewer;

            var found = FindScrollViewer(_host);
            if (ReferenceEquals(found, _scrollViewer))
                return _scrollViewer;

            UnbindScrollViewer();
            _scrollViewer = found;
            if (_scrollViewer is not null)
            {
                _scrollViewer.ScrollChanged += OnScrollChanged;
            }
            return _scrollViewer;
        }

        private void UnbindScrollViewer()
        {
            if (_scrollViewer is not null)
            {
                _scrollViewer.ScrollChanged -= OnScrollChanged;
                _scrollViewer = null;
            }
        }

        private void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (e.Handled || e.Delta == 0)
                return;

            // 放行 Ctrl+滚轮等修饰键快捷操作（例如备忘录字体缩放）
            if ((Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift | ModifierKeys.Alt)) != ModifierKeys.None)
                return;

            // Tier 0 软件渲染下回退原生离散滚动以节省 CPU
            if (Motion.EffectiveRenderTier <= 0)
                return;

            var sv = EnsureScrollViewerBound();
            if (sv is null || sv.ScrollableHeight <= 0.5)
                return;

            double current = _isAnimating ? _currentOffset : sv.VerticalOffset;
            double baseTarget = MotionPhysicsHelper.ResolveScrollBaseOffset(current, _targetOffset, e.Delta, _isAnimating);
            double nextTarget = MotionPhysicsHelper.ComputeNextScrollTarget(
                baseTarget,
                e.Delta,
                sv.ScrollableHeight,
                SystemParameters.WheelScrollLines);

            // 已在边界且继续朝边界方向滚动时放行事件，允许外层容器冒泡
            if (!_isAnimating && Math.Abs(nextTarget - current) <= 0.05)
                return;

            _currentOffset = current;
            _targetOffset = nextTarget;
            _dampingLambda = MotionPhysicsHelper.SelectScrollDampingLambda(e.Delta);
            e.Handled = true;

            StartAnimation();
        }

        private void OnScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            if (_isProgrammaticScroll || !_isAnimating || _scrollViewer is null)
                return;

            if (Math.Abs(e.VerticalChange) <= 0.01)
                return;

            // 落在自身最近一次下发的偏移上 → 是动画自己的帧，继续
            if (!double.IsNaN(_lastProgrammaticOffset) &&
                Math.Abs(e.VerticalOffset - _lastProgrammaticOffset) <= 0.5)
                return;

            // 用户拖拽滚动条滑块、使用键盘翻页或 ScrollIntoView 时立即让位，防止目标偏移回拉
            StopAnimation();
            _currentOffset = _scrollViewer.VerticalOffset;
            _targetOffset = _currentOffset;
        }

        private void StartAnimation()
        {
            if (_isAnimating)
                return;

            _isAnimating = true;
            _lastFrameTicks = Stopwatch.GetTimestamp();
            _lastRenderTime = TimeSpan.MinValue;
            CompositionTarget.Rendering += OnRendering;
        }

        private void StopAnimation()
        {
            if (!_isAnimating)
                return;

            _isAnimating = false;
            _lastProgrammaticOffset = double.NaN;
            CompositionTarget.Rendering -= OnRendering;
        }

        private void OnRendering(object? sender, EventArgs e)
        {
            if (!_isAnimating || _scrollViewer is null || !_host.IsLoaded)
            {
                StopAnimation();
                return;
            }

            if (e is RenderingEventArgs rea)
            {
                if (rea.RenderingTime == _lastRenderTime)
                    return;
                _lastRenderTime = rea.RenderingTime;
            }

            long nowTicks = Stopwatch.GetTimestamp();
            double dt = Math.Clamp((double)(nowTicks - _lastFrameTicks) / Stopwatch.Frequency, 0.0005, 0.05);
            _lastFrameTicks = nowTicks;

            double maxScroll = _scrollViewer.ScrollableHeight;
            if (maxScroll <= 0.5)
            {
                StopAnimation();
                return;
            }

            _targetOffset = Math.Clamp(_targetOffset, 0.0, maxScroll);
            _currentOffset = Math.Clamp(_currentOffset, 0.0, maxScroll);

            double next = MotionPhysicsHelper.Damp(_currentOffset, _targetOffset, _dampingLambda, dt);
            bool settled = Math.Abs(_targetOffset - next) <= MotionPhysicsHelper.ScrollSettleThresholdDip;
            if (settled)
            {
                next = _targetOffset;
            }

            _currentOffset = next;
            _lastProgrammaticOffset = next;
            _isProgrammaticScroll = true;
            try
            {
                _scrollViewer.ScrollToVerticalOffset(next);
            }
            finally
            {
                _isProgrammaticScroll = false;
            }

            if (settled)
            {
                StopAnimation();
            }
        }

        private static ScrollViewer? FindScrollViewer(DependencyObject root)
        {
            if (root is ScrollViewer direct)
                return direct;

            if (root is Control control && control.Template is not null)
            {
                if (control.Template.FindName("PART_ScrollViewer", control) is ScrollViewer partSv)
                    return partSv;
                if (control.Template.FindName("PART_ContentHost", control) is ScrollViewer contentHost)
                    return contentHost;
            }

            int childCount = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < childCount; i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is ScrollViewer sv)
                    return sv;

                var nested = FindScrollViewer(child);
                if (nested is not null)
                    return nested;
            }

            return null;
        }
    }
}
