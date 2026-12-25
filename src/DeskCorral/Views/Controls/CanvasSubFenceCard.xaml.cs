using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using DeskCorral.Services;

namespace DeskCorral.Views.Controls;

public partial class CanvasSubFenceCard : UserControl
{
    public static readonly DependencyProperty TileTemplateSelectorProperty =
        DependencyProperty.Register(
            nameof(TileTemplateSelector),
            typeof(DataTemplateSelector),
            typeof(CanvasSubFenceCard),
            new PropertyMetadata(null));

    public DataTemplateSelector? TileTemplateSelector
    {
        get => (DataTemplateSelector?)GetValue(TileTemplateSelectorProperty);
        set => SetValue(TileTemplateSelectorProperty, value);
    }

    public event Action<CanvasSubFenceViewModel>? Activated;
    public event Action<CanvasSubFenceViewModel>? LayoutCommitted;
    public event Action<CanvasSubFenceViewModel, string>? Renamed;
    public event Action<CanvasSubFenceViewModel>? CollapseToggled;
    public event Action<CanvasSubFenceViewModel>? ContextMenuRequested;
    public event Action<bool>? InteractionStateChanged;
    public event Action<MouseWheelEventArgs>? ScrollWheelPassthroughRequested;

    private bool _isDragPending;
    private bool _isDragging;
    private Point _dragStartWinPt;
    private Rect _dragStartBounds;

    private bool _isResizing;
    private SubFenceResizeEdge _resizeEdge;
    private Point _resizeStartWinPt;
    private Rect _resizeStartBounds;

    public CanvasSubFenceCard()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => RebuildRows();
        Loaded += (_, _) => RebuildRows();
    }

    private CanvasSubFenceViewModel? ViewModel => DataContext as CanvasSubFenceViewModel;
    private IReadOnlyList<FenceItemTileViewModel>? _rowSource;
    private int _columns;

    private void OnCardViewportChanged(object sender, SizeChangedEventArgs e) => RebuildRows();

    private void RebuildRows()
    {
        var tiles = ViewModel?.Tiles;
        int columns = tiles is { Count: > 0 }
            ? Math.Max(1, (int)((SubItemsControl.ActualWidth - 8 - SystemParameters.VerticalScrollBarWidth)
                / (tiles[0].TileWidth + 6)))
            : 1;
        if (ReferenceEquals(_rowSource, tiles) && _columns == columns) return;
        _columns = columns;
        _rowSource = tiles;
        SubItemsControl.ItemsSource = tiles?.Chunk(columns).ToList();
    }

    public void BeginInlineRename(bool deferFocus = false)
    {
        if (ViewModel is not { } vm) return;
        if (deferFocus)
        {
            Dispatcher.BeginInvoke(() => BeginInlineRename(deferFocus: false), DispatcherPriority.ContextIdle);
            return;
        }
        if (!IsLoaded) return;
        if (TitleEditBox.Visibility == Visibility.Visible)
        {
            TitleEditBox.Focus();
            TitleEditBox.SelectAll();
            return;
        }
        TitleText.Visibility = Visibility.Collapsed;
        TitleEditBox.Text = vm.Title;
        TitleEditBox.Visibility = Visibility.Visible;
        InteractionStateChanged?.Invoke(true);
        TitleEditBox.Focus();
        TitleEditBox.SelectAll();
    }

    private void OnCardScrollPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is not ScrollViewer scroll) return;
        bool atBoundary = scroll.ScrollableHeight <= 0 ||
                          (e.Delta > 0 && scroll.VerticalOffset <= 0.5) ||
                          (e.Delta < 0 && scroll.VerticalOffset >= scroll.ScrollableHeight - 0.5);
        if (!atBoundary) return;

        e.Handled = true;
        ScrollWheelPassthroughRequested?.Invoke(e);
    }

    private void CommitInlineRename()
    {
        if (TitleEditBox.Visibility != Visibility.Visible) return;
        string trimmed = TitleEditBox.Text.Trim();
        TitleEditBox.Visibility = Visibility.Collapsed;
        TitleText.Visibility = Visibility.Visible;
        InteractionStateChanged?.Invoke(false);

        if (ViewModel is { } vm && !string.IsNullOrEmpty(trimmed) &&
            !string.Equals(vm.Title, trimmed, StringComparison.Ordinal))
        {
            Renamed?.Invoke(vm, trimmed);
        }
    }

    private void CancelInlineRename()
    {
        if (TitleEditBox.Visibility != Visibility.Visible) return;
        TitleEditBox.Visibility = Visibility.Collapsed;
        TitleText.Visibility = Visibility.Visible;
        InteractionStateChanged?.Invoke(false);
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
            CancelInlineRename();
            e.Handled = true;
        }
    }

    private void OnTitleEditLostFocus(object sender, RoutedEventArgs e) => CommitInlineRename();

    private void OnCardPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (ViewModel is { } vm)
            Activated?.Invoke(vm);
    }

    private void OnHeaderButtonPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        // 阻止点击折叠/菜单按钮时落入 HeaderBorder 拖动逻辑
        e.Handled = false;
    }

    private void OnCollapseClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (ViewModel is { } vm)
            CollapseToggled?.Invoke(vm);
    }

    private void OnMenuButtonClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (ViewModel is { } vm)
            ContextMenuRequested?.Invoke(vm);
    }

    private void OnHeaderMouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (ViewModel is { } vm)
            ContextMenuRequested?.Invoke(vm);
    }

    private void OnCardMouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (e.Handled) return;
        e.Handled = true;
        if (ViewModel is { } vm)
            ContextMenuRequested?.Invoke(vm);
    }

    private void OnHeaderMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (TitleEditBox.Visibility == Visibility.Visible) return;
        if (e.OriginalSource is DependencyObject src && IsInsideButton(src)) return;
        if (ViewModel is not { } vm) return;

        e.Handled = true;
        Activated?.Invoke(vm);

        if (e.ClickCount == 2)
        {
            BeginInlineRename();
            return;
        }

        if (!vm.CanEditLayout) return;

        var host = Window.GetWindow(this) ?? (IInputElement)this;
        _dragStartWinPt = e.GetPosition(host);
        _dragStartBounds = vm.GetBoundsRect();
        _isDragPending = true;
        _isDragging = false;
        HeaderBorder.CaptureMouse();
    }

    private void OnHeaderMouseMove(object sender, MouseEventArgs e)
    {
        if ((!_isDragPending && !_isDragging) || ViewModel is not { } vm) return;
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            FinishHeaderDrag(commit: _isDragging);
            return;
        }

        var host = Window.GetWindow(this) ?? (IInputElement)this;
        Point cur = e.GetPosition(host);
        double dx = cur.X - _dragStartWinPt.X;
        double dy = cur.Y - _dragStartWinPt.Y;

        if (!_isDragging)
        {
            if (Math.Abs(dx) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(dy) < SystemParameters.MinimumVerticalDragDistance)
                return;

            _isDragPending = false;
            _isDragging = true;
            InteractionStateChanged?.Invoke(true);
        }

        var next = CanvasSubFenceGeometry.ClampMove(_dragStartBounds, dx, dy, vm.ViewportWidth, vm.SnapGridSize);
        vm.Left = next.X;
        vm.Top = next.Y;
        e.Handled = true;
    }

    private void OnHeaderMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDragPending && !_isDragging) return;
        e.Handled = true;
        FinishHeaderDrag(commit: _isDragging);
    }

    private void OnHeaderLostMouseCapture(object sender, MouseEventArgs e)
    {
        if (_isDragPending || _isDragging)
            FinishHeaderDrag(commit: _isDragging);
    }

    private void FinishHeaderDrag(bool commit)
    {
        bool wasDragging = _isDragging;
        _isDragPending = false;
        _isDragging = false;
        if (HeaderBorder.IsMouseCaptured)
            HeaderBorder.ReleaseMouseCapture();
        if (wasDragging)
            InteractionStateChanged?.Invoke(false);
        if (commit && ViewModel is { } vm)
            LayoutCommitted?.Invoke(vm);
    }

    private void OnResizeMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: SubFenceResizeEdge edge } fe) return;
        if (ViewModel is not { CanEditLayout: true } vm) return;

        e.Handled = true;
        Activated?.Invoke(vm);
        var host = Window.GetWindow(this) ?? (IInputElement)this;
        _resizeEdge = edge;
        _resizeStartWinPt = e.GetPosition(host);
        _resizeStartBounds = vm.GetBoundsRect();
        _isResizing = true;
        vm.IsResizing = true;
        InteractionStateChanged?.Invoke(true);
        fe.CaptureMouse();
    }

    private void OnResizeMouseMove(object sender, MouseEventArgs e)
    {
        if (!_isResizing || ViewModel is not { } vm) return;
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            FinishResize(sender as FrameworkElement, commit: true);
            return;
        }

        var host = Window.GetWindow(this) ?? (IInputElement)this;
        Point cur = e.GetPosition(host);
        double dx = cur.X - _resizeStartWinPt.X;
        double dy = cur.Y - _resizeStartWinPt.Y;

        var next = CanvasSubFenceGeometry.ComputeResize(_resizeStartBounds, _resizeEdge, dx, dy, vm.ViewportWidth);
        vm.ApplyBoundsRect(next);
        e.Handled = true;
    }

    private void OnResizeMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isResizing) return;
        e.Handled = true;
        FinishResize(sender as FrameworkElement, commit: true);
    }

    private void OnResizeLostMouseCapture(object sender, MouseEventArgs e)
    {
        if (_isResizing)
            FinishResize(sender as FrameworkElement, commit: true);
    }

    private static bool IsInsideButton(DependencyObject? node)
    {
        while (node != null)
        {
            if (node is System.Windows.Controls.Primitives.ButtonBase) return true;
            if (node is CanvasSubFenceCard) return false;
            node = System.Windows.Media.VisualTreeHelper.GetParent(node);
        }
        return false;
    }

    private void FinishResize(FrameworkElement? handle, bool commit)
    {
        _isResizing = false;
        if (handle != null && handle.IsMouseCaptured)
            handle.ReleaseMouseCapture();
        if (ViewModel is { } vm)
        {
            vm.IsResizing = false;
            if (commit)
                LayoutCommitted?.Invoke(vm);
        }
        InteractionStateChanged?.Invoke(false);
    }
}
