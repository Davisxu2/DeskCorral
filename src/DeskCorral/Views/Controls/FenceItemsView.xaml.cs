using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using DeskCorral.Services;

namespace DeskCorral.Views.Controls;

public readonly record struct ItemsMarqueeResult(
    Rect CanvasRect,
    Point ReleaseScreenPhysical,
    IReadOnlyList<FenceItemTileViewModel> EnclosedRootTiles);

public partial class FenceItemsView : UserControl
{
    private static readonly SolidColorBrush DarkEmptyHintBrush = FencePalette.FreezeBrush("#8CD1D1D6");
    private static readonly SolidColorBrush LightEmptyHintBrush = FencePalette.FreezeBrush("#9E3C3C43");
    private static readonly SolidColorBrush DarkEmptyBadgeBgBrush = FencePalette.FreezeBrush("#14FFFFFF");
    private static readonly SolidColorBrush LightEmptyBadgeBgBrush = FencePalette.FreezeBrush("#12000000");
    private static readonly SolidColorBrush DarkEmptyBadgeBorderBrush = FencePalette.FreezeBrush("#22FFFFFF");
    private static readonly SolidColorBrush LightEmptyBadgeBorderBrush = FencePalette.FreezeBrush("#20000000");
    private static readonly SolidColorBrush DarkSearchBgBrush = FencePalette.FreezeBrush("#30000000");
    private static readonly SolidColorBrush LightSearchBgBrush = FencePalette.FreezeBrush("#78FFFFFF");
    private static readonly SolidColorBrush DarkSearchBorderBrush = FencePalette.FreezeBrush("#2EFFFFFF");
    private static readonly SolidColorBrush LightSearchBorderBrush = FencePalette.FreezeBrush("#2E000000");
    private static readonly SolidColorBrush DarkSearchTextBrush = FencePalette.FreezeBrush("#F5F6F8");
    private static readonly SolidColorBrush LightSearchTextBrush = FencePalette.FreezeBrush("#1C1C1E");
    private static readonly SolidColorBrush DarkSearchHintBrush = FencePalette.FreezeBrush("#82FFFFFF");
    private static readonly SolidColorBrush LightSearchHintBrush = FencePalette.FreezeBrush("#853C3C43");
    private static readonly SolidColorBrush DarkBreadcrumbBgBrush = FencePalette.FreezeBrush("#26000000");
    private static readonly SolidColorBrush LightBreadcrumbBgBrush = FencePalette.FreezeBrush("#66FFFFFF");
    private static readonly SolidColorBrush DarkBreadcrumbBorderBrush = FencePalette.FreezeBrush("#22FFFFFF");
    private static readonly SolidColorBrush LightBreadcrumbBorderBrush = FencePalette.FreezeBrush("#24000000");
    private static readonly SolidColorBrush BreadcrumbDropBgBrush = FencePalette.FreezeBrush("#482F8CFF");
    private static readonly SolidColorBrush BreadcrumbDropBorderBrush = FencePalette.FreezeBrush("#CC68B8FF");
    private static readonly SolidColorBrush DarkBreadcrumbLinkBrush = FencePalette.FreezeBrush("#B0E4E8F0");
    private static readonly SolidColorBrush LightBreadcrumbLinkBrush = FencePalette.FreezeBrush("#9E1C1C1E");
    private static readonly SolidColorBrush DarkBreadcrumbCurrentBrush = FencePalette.FreezeBrush("#F5F6F8");
    private static readonly SolidColorBrush LightBreadcrumbCurrentBrush = FencePalette.FreezeBrush("#111113");
    private static readonly SolidColorBrush DarkBreadcrumbSepBrush = FencePalette.FreezeBrush("#58FFFFFF");
    private static readonly SolidColorBrush LightBreadcrumbSepBrush = FencePalette.FreezeBrush("#55000000");

    private bool _isLightTheme;
    private bool _isBreadcrumbDropHighlighted;

    public event SizeChangedEventHandler? ViewportSizeChanged;
    public event MouseEventHandler? TileMouseEnter;
    public event MouseButtonEventHandler? TileMouseLeftButtonDown;
    public event MouseButtonEventHandler? TileMouseLeftButtonUp;
    public event MouseEventHandler? TileMouseLeave;
    public event MouseEventHandler? TileMouseMove;
    public event MouseButtonEventHandler? TileMouseRightButtonUp;
    public event Action<string>? SearchQueryChanged;
    public event KeyEventHandler? SearchInputKeyDown;
    public event Action? SearchClosed;
    public event Action? BreadcrumbBackRequested;
    public event Action<int>? BreadcrumbLevelSelected;
    public event Action? NewSubGroupRequested;
    public event DragEventHandler? BreadcrumbDragOver;
    public event DragEventHandler? BreadcrumbDragLeave;
    public event DragEventHandler? BreadcrumbDrop;

    /// <summary>右键拖出选框超过阈值、进入框选状态时触发（宿主可借此清掉单选高亮）。</summary>
    public event Action? MarqueeStarted;
    /// <summary>右键松开结束框选：返回画布矩形、松手物理屏幕坐标以及被框中的根级条目。</summary>
    public event Action<ItemsMarqueeResult>? MarqueeCompleted;
    /// <summary>框选被左键、失去捕获等中途打断时触发，框选高亮已自动清除。</summary>
    public event Action? MarqueeCanceled;

    public event Action<CanvasSubFenceViewModel>? SubFenceActivated;
    public event Action<CanvasSubFenceViewModel>? SubFenceLayoutCommitted;
    public event Action<CanvasSubFenceViewModel, string>? SubFenceRenamed;
    public event Action<CanvasSubFenceViewModel>? SubFenceCollapseToggled;
    public event Action<CanvasSubFenceViewModel>? SubFenceContextMenuRequested;
    public event Action? ViewportScrolled;
    public event Action? ViewportWidthChanged;
    internal event Action<HashSet<FenceItemTileViewModel>>? VisibleTilesChanged;
    private readonly HashSet<FrameworkElement> _realizedTiles = [];
    private bool _visibilityQueued;

    /// <summary>宿主决定当前是否允许右键画框（例如仅自定义围栏、无搜索过滤、无隐私遮罩时）。</summary>
    public Func<bool>? CanStartMarquee { get; set; }

    private const double MarqueeStartThreshold = 8.0;
    private bool _marqueePending;
    private bool _marqueeTracking;
    private bool _marqueeEnding;
    private Point _marqueeStart;
    private readonly List<FenceItemTileViewModel> _marqueeSelected = [];
    private ScrollViewer? _hookedScrollViewer;
    private double _lastCanvasViewportWidth;
    private int _activeSubFenceInteractions;

    public bool IsMarqueeActive => _marqueeTracking;
    public bool IsSubFenceInteracting => _activeSubFenceInteractions > 0;
    public double VerticalScrollOffset => _hookedScrollViewer?.VerticalOffset ?? 0.0;
    public double ScrollExtentHeight => _hookedScrollViewer?.ExtentHeight ?? 0.0;
    public double CanvasViewportWidth => _hookedScrollViewer is { ViewportWidth: > 20 }
        ? _hookedScrollViewer.ViewportWidth
        : ItemsViewportHost.ActualWidth;

    public bool IsSearchBarVisible => SearchBarBorder.Visibility == Visibility.Visible;
    public bool IsBreadcrumbBarVisible => BreadcrumbBarBorder.Visibility == Visibility.Visible;
    public string SearchQuery => SearchInputBox.Text ?? string.Empty;

    public FenceItemsView()
    {
        InitializeComponent();
        ItemsPanel.Loaded += (_, _) => EnsureScrollViewerHooked();
        ItemsViewportHost.AddHandler(ScrollViewer.ScrollChangedEvent,
            new ScrollChangedEventHandler((_, _) => QueueVisibleTiles()), true);
        ItemsViewportHost.SizeChanged += (_, _) => QueueVisibleTiles();
    }

    private void OnTileLoaded(object sender, RoutedEventArgs e)
    {
        _realizedTiles.Add((FrameworkElement)sender);
        QueueVisibleTiles();
    }

    private void OnTileUnloaded(object sender, RoutedEventArgs e)
    {
        _realizedTiles.Remove((FrameworkElement)sender);
        QueueVisibleTiles();
    }

    private void OnTileVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e) => QueueVisibleTiles();

    internal void QueueVisibleTiles()
    {
        if (_visibilityQueued || VisibleTilesChanged == null) return;
        _visibilityQueued = true;
        Dispatcher.BeginInvoke(() =>
        {
            _visibilityQueued = false;
            if (!ItemsViewportHost.IsVisible) return; // 围栏隐藏时保留已加载的图标，重新显示时不闪空白。
            var visible = new HashSet<FenceItemTileViewModel>();
            var viewport = new Rect(ItemsViewportHost.RenderSize);
            viewport.Inflate(0, 90); // 提前加载紧邻视口的一行，避免滚动时闪白。
            foreach (var tile in _realizedTiles)
            {
                if (!tile.IsVisible || tile.DataContext is not FenceItemTileViewModel vm ||
                    !ItemsViewportHost.IsAncestorOf(tile)) continue;
                var bounds = tile.TransformToAncestor(ItemsViewportHost).TransformBounds(new Rect(tile.RenderSize));
                if (viewport.IntersectsWith(bounds)) visible.Add(vm);
            }
            VisibleTilesChanged?.Invoke(visible);
        }, DispatcherPriority.Loaded);
    }

    public void UpdateBreadcrumbs(
        string rootTitle,
        IReadOnlyList<string> groupTitles,
        int itemCount,
        bool canCreateNestedGroup)
    {
        if (groupTitles.Count == 0)
        {
            BreadcrumbBarBorder.Visibility = Visibility.Collapsed;
            BreadcrumbItemsPanel.Children.Clear();
            SetBreadcrumbDropHighlight(false);
            return;
        }

        BreadcrumbBarBorder.Visibility = Visibility.Visible;
        BreadcrumbCountText.Text = $"{itemCount} 项";
        NewSubGroupButton.Visibility = canCreateNestedGroup ? Visibility.Visible : Visibility.Collapsed;

        BreadcrumbItemsPanel.Children.Clear();
        AddBreadcrumbNode(string.IsNullOrWhiteSpace(rootTitle) ? "根目录" : rootTitle, level: 0, isCurrent: false);
        for (int i = 0; i < groupTitles.Count; i++)
        {
            AddBreadcrumbSeparator();
            bool isLast = i == groupTitles.Count - 1;
            string name = string.IsNullOrWhiteSpace(groupTitles[i]) ? "未命名子组" : groupTitles[i];
            AddBreadcrumbNode(name, level: i + 1, isCurrent: isLast);
        }

        ApplyBreadcrumbTheme();
        Dispatcher.BeginInvoke(() => BreadcrumbScrollViewer.ScrollToRightEnd(), DispatcherPriority.Loaded);
    }

    public void SetBreadcrumbDropHighlight(bool active)
    {
        if (_isBreadcrumbDropHighlighted == active) return;
        _isBreadcrumbDropHighlighted = active;
        ApplyBreadcrumbTheme();
    }

    private void AddBreadcrumbNode(string text, int level, bool isCurrent)
    {
        if (isCurrent)
        {
            BreadcrumbItemsPanel.Children.Add(new TextBlock
            {
                Text = text,
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 140,
                ToolTip = text,
                Tag = "current"
            });
            return;
        }

        var btn = new Button
        {
            Content = new TextBlock
            {
                Text = text,
                FontSize = 11.5,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 110
            },
            Padding = new Thickness(4, 1, 4, 1),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Cursor = Cursors.Hand,
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = $"跳转到「{text}」（也可将图标拖到此处移回）",
            Tag = level,
            AllowDrop = true
        };
        btn.Style = TryFindResource("FenceHeaderButtonStyle") as Style;
        btn.Click += (_, _) => BreadcrumbLevelSelected?.Invoke(level);
        btn.DragOver += (s, e) => BreadcrumbDragOver?.Invoke(s, e);
        btn.Drop += (s, e) => BreadcrumbDrop?.Invoke(s, e);
        BreadcrumbItemsPanel.Children.Add(btn);
    }

    private void AddBreadcrumbSeparator()
    {
        BreadcrumbItemsPanel.Children.Add(new TextBlock
        {
            Text = "›",
            FontSize = 12,
            Margin = new Thickness(2, -1, 2, 0),
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
            Tag = "sep"
        });
    }

    private void ApplyBreadcrumbTheme()
    {
        if (_isBreadcrumbDropHighlighted)
        {
            BreadcrumbBarBorder.Background = BreadcrumbDropBgBrush;
            BreadcrumbBarBorder.BorderBrush = BreadcrumbDropBorderBrush;
        }
        else
        {
            BreadcrumbBarBorder.Background = _isLightTheme ? LightBreadcrumbBgBrush : DarkBreadcrumbBgBrush;
            BreadcrumbBarBorder.BorderBrush = _isLightTheme ? LightBreadcrumbBorderBrush : DarkBreadcrumbBorderBrush;
        }

        BreadcrumbCountText.Foreground = _isLightTheme ? LightSearchHintBrush : DarkSearchHintBrush;
        foreach (var child in BreadcrumbItemsPanel.Children)
        {
            if (child is TextBlock tb)
            {
                if (Equals(tb.Tag, "current"))
                    tb.Foreground = _isLightTheme ? LightBreadcrumbCurrentBrush : DarkBreadcrumbCurrentBrush;
                else if (Equals(tb.Tag, "sep"))
                    tb.Foreground = _isLightTheme ? LightBreadcrumbSepBrush : DarkBreadcrumbSepBrush;
            }
            else if (child is Button btn && btn.Content is TextBlock linkTb)
            {
                linkTb.Foreground = _isLightTheme ? LightBreadcrumbLinkBrush : DarkBreadcrumbLinkBrush;
            }
        }
    }

    public void SetSearchBarVisible(bool visible, bool focus = true)
    {
        SearchBarBorder.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        if (!visible)
        {
            if (!string.IsNullOrEmpty(SearchInputBox.Text))
            {
                SearchInputBox.Text = string.Empty;
            }
            return;
        }

        if (focus)
        {
            Dispatcher.BeginInvoke(() =>
            {
                SearchInputBox.Focus();
                SearchInputBox.SelectAll();
            }, DispatcherPriority.Input);
        }
    }

    public void SetLightSurfaceTheme(bool isLight)
    {
        _isLightTheme = isLight;
        EmptyHintText.Foreground = isLight ? LightEmptyHintBrush : DarkEmptyHintBrush;
        EmptyStateIconPath.Stroke = isLight ? LightEmptyHintBrush : DarkEmptyHintBrush;
        EmptyStateIconBadge.Background = isLight ? LightEmptyBadgeBgBrush : DarkEmptyBadgeBgBrush;
        EmptyStateIconBadge.BorderBrush = isLight ? LightEmptyBadgeBorderBrush : DarkEmptyBadgeBorderBrush;
        SearchBarBorder.Background = isLight ? LightSearchBgBrush : DarkSearchBgBrush;
        SearchBarBorder.BorderBrush = isLight ? LightSearchBorderBrush : DarkSearchBorderBrush;
        SearchInputBox.Foreground = isLight ? LightSearchTextBrush : DarkSearchTextBrush;
        SearchPlaceholderText.Foreground = isLight ? LightSearchHintBrush : DarkSearchHintBrush;
        SearchIconPath.Stroke = isLight ? LightSearchHintBrush : DarkSearchHintBrush;
        ApplyBreadcrumbTheme();
    }

    public void ScrollRowIntoView(int rowIndex)
    {
        if (rowIndex < 0 || rowIndex >= ItemsPanel.Items.Count) return;

        Dispatcher.BeginInvoke(() =>
        {
            if (rowIndex < 0 || rowIndex >= ItemsPanel.Items.Count) return;
            if (ItemsPanel.ItemContainerGenerator.ContainerFromIndex(rowIndex) is FrameworkElement container)
            {
                container.BringIntoView();
                return;
            }

            if (ItemsPanel.Template?.FindName("PART_ScrollViewer", ItemsPanel) is ScrollViewer sv &&
                ItemsPanel.Items.Count > 0 &&
                sv.ExtentHeight > 0)
            {
                double approxRowHeight = sv.ExtentHeight / ItemsPanel.Items.Count;
                sv.ScrollToVerticalOffset(Math.Max(0, rowIndex * approxRowHeight - approxRowHeight * 0.5));
            }
        }, DispatcherPriority.Loaded);
    }

    private void OnItemsViewportSizeChanged(object sender, SizeChangedEventArgs e) =>
        ViewportSizeChanged?.Invoke(sender, e);

    private void OnTileDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        QueueVisibleTiles();
        // 行容器回收复用时重置悬停/弹跳动画，避免残留位移或缩放
        if (sender is FrameworkElement fe && fe.RenderTransform is TransformGroup group)
        {
            foreach (var child in group.Children)
            {
                if (child is ScaleTransform st)
                {
                    st.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                    st.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                    st.ScaleX = 1.0;
                    st.ScaleY = 1.0;
                }
                else if (child is TranslateTransform tt)
                {
                    tt.BeginAnimation(TranslateTransform.YProperty, null);
                    tt.Y = 0.0;
                }
            }
        }
    }

    private void OnTileMouseEnter(object sender, MouseEventArgs e) =>
        TileMouseEnter?.Invoke(sender, e);

    private void OnTileMouseLeftButtonDown(object sender, MouseButtonEventArgs e) =>
        TileMouseLeftButtonDown?.Invoke(sender, e);

    private void OnTileMouseLeftButtonUp(object sender, MouseButtonEventArgs e) =>
        TileMouseLeftButtonUp?.Invoke(sender, e);

    private void OnTileMouseLeave(object sender, MouseEventArgs e) =>
        TileMouseLeave?.Invoke(sender, e);

    private void OnTileMouseMove(object sender, MouseEventArgs e) =>
        TileMouseMove?.Invoke(sender, e);

    private void OnTileMouseRightButtonUp(object sender, MouseButtonEventArgs e) =>
        TileMouseRightButtonUp?.Invoke(sender, e);

    // 嵌套分区标题栏：sender 的 DataContext 为 FenceRowViewModel
    public event MouseButtonEventHandler? SectionHeaderMouseLeftButtonDown;
    public event MouseButtonEventHandler? SectionHeaderMouseLeftButtonUp;
    public event MouseEventHandler? SectionHeaderMouseMove;
    public event MouseButtonEventHandler? SectionHeaderMouseRightButtonUp;

    private void OnSectionHeaderMouseLeftButtonDown(object sender, MouseButtonEventArgs e) =>
        SectionHeaderMouseLeftButtonDown?.Invoke(sender, e);

    private void OnSectionHeaderMouseLeftButtonUp(object sender, MouseButtonEventArgs e) =>
        SectionHeaderMouseLeftButtonUp?.Invoke(sender, e);

    private void OnSectionHeaderMouseMove(object sender, MouseEventArgs e) =>
        SectionHeaderMouseMove?.Invoke(sender, e);

    private void OnSectionHeaderMouseRightButtonUp(object sender, MouseButtonEventArgs e) =>
        SectionHeaderMouseRightButtonUp?.Invoke(sender, e);

    public void SetCanvasSubFences(IReadOnlyList<CanvasSubFenceViewModel>? subFences)
    {
        _activeSubFenceInteractions = 0;
        SubFencesCanvasControl.ItemsSource = subFences;
        SubFencesLayer.Visibility = subFences is { Count: > 0 } ? Visibility.Visible : Visibility.Collapsed;
        EnsureScrollViewerHooked();
    }

    public bool BeginSubFenceInlineRename(string groupId, bool deferFocus = false)
    {
        if (string.IsNullOrWhiteSpace(groupId)) return false;
        SubFencesCanvasControl.UpdateLayout();
        var stack = new Stack<DependencyObject>();
        stack.Push(SubFencesCanvasControl);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            if (node is CanvasSubFenceCard card && card.DataContext is CanvasSubFenceViewModel vm &&
                string.Equals(vm.Id, groupId, StringComparison.Ordinal))
            {
                card.BeginInlineRename(deferFocus);
                return true;
            }
            int count = VisualTreeHelper.GetChildrenCount(node);
            for (int i = count - 1; i >= 0; i--)
                stack.Push(VisualTreeHelper.GetChild(node, i));
        }
        return false;
    }

    private void EnsureScrollViewerHooked()
    {
        if (_hookedScrollViewer == null &&
            ItemsPanel.Template?.FindName("PART_ScrollViewer", ItemsPanel) is ScrollViewer sv)
        {
            _hookedScrollViewer = sv;
            sv.ScrollChanged += OnItemsScrollChanged;
            sv.SizeChanged += OnItemsScrollViewerSizeChanged;
        }
        SyncScrollViewportGeometry();
    }

    private void OnItemsScrollViewerSizeChanged(object sender, SizeChangedEventArgs e) =>
        SyncScrollViewportGeometry();

    private void OnItemsScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        SyncScrollViewportGeometry();
        ViewportScrolled?.Invoke();
    }

    private void SyncScrollViewportGeometry()
    {
        if (_hookedScrollViewer != null)
            SubFencesScrollTransform.Y = -_hookedScrollViewer.VerticalOffset;

        double w = CanvasViewportWidth;
        if (w > 20)
            SubFencesLayer.Width = w;
        else
            SubFencesLayer.ClearValue(WidthProperty);

        if (Math.Abs(w - _lastCanvasViewportWidth) >= 1.0)
        {
            _lastCanvasViewportWidth = w;
            ViewportWidthChanged?.Invoke();
        }
    }

    private void OnSubFenceCardWheelPassthrough(MouseWheelEventArgs e)
    {
        EnsureScrollViewerHooked();
        if (_hookedScrollViewer == null) return;

        var preview = new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta)
        {
            RoutedEvent = PreviewMouseWheelEvent,
            Source = _hookedScrollViewer
        };
        _hookedScrollViewer.RaiseEvent(preview);
        if (!preview.Handled)
        {
            var bubble = new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta)
            {
                RoutedEvent = MouseWheelEvent,
                Source = _hookedScrollViewer
            };
            _hookedScrollViewer.RaiseEvent(bubble);
        }
    }

    private void OnSubFenceCardActivated(CanvasSubFenceViewModel vm) => SubFenceActivated?.Invoke(vm);
    private void OnSubFenceCardLayoutCommitted(CanvasSubFenceViewModel vm) => SubFenceLayoutCommitted?.Invoke(vm);
    private void OnSubFenceCardRenamed(CanvasSubFenceViewModel vm, string newName) => SubFenceRenamed?.Invoke(vm, newName);
    private void OnSubFenceCardCollapseToggled(CanvasSubFenceViewModel vm) => SubFenceCollapseToggled?.Invoke(vm);
    private void OnSubFenceCardContextMenuRequested(CanvasSubFenceViewModel vm) => SubFenceContextMenuRequested?.Invoke(vm);

    private void OnSubFenceCardInteractionChanged(bool active)
    {
        _activeSubFenceInteractions = active
            ? _activeSubFenceInteractions + 1
            : Math.Max(0, _activeSubFenceInteractions - 1);
    }

    // ───────────── 右键画框：框选区域 → 松开后按拉框大小直接命名新建子围栏 ─────────────
    // 右键按下只记录起点不吞事件；移动超过阈值才进入框选并捕获鼠标，
    // 此时松开右键会被标记 Handled，从而不再弹出条目/围栏右键菜单。普通右键单击行为完全不变。

    private void OnViewportPreviewRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_marqueeTracking || IsSubFenceInteracting) return;
        if (MarqueeRect.Visibility == Visibility.Visible)
            ClearMarqueeVisual();

        if (IsBlockedMarqueeSource(e.OriginalSource as DependencyObject))
        {
            _marqueePending = false;
            return;
        }

        _marqueePending = CanStartMarquee?.Invoke() == true;
        if (_marqueePending)
            _marqueeStart = e.GetPosition(ItemsViewportHost);
    }

    private bool IsBlockedMarqueeSource(DependencyObject? node)
    {
        while (node != null && !ReferenceEquals(node, ItemsViewportHost))
        {
            if (node is CanvasSubFenceCard or System.Windows.Controls.Primitives.ScrollBar or TextBox or System.Windows.Controls.Primitives.ButtonBase)
                return true;
            node = VisualTreeHelper.GetParent(node);
        }
        return false;
    }

    private void OnViewportPreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (!_marqueePending && !_marqueeTracking) return;

        if (e.RightButton != MouseButtonState.Pressed)
        {
            // 按下后在别处松开或被系统吞掉 up 事件：安全复位
            if (_marqueeTracking) CancelMarquee();
            _marqueePending = false;
            return;
        }

        Point current = e.GetPosition(ItemsViewportHost);
        if (!_marqueeTracking)
        {
            if (Math.Abs(current.X - _marqueeStart.X) < MarqueeStartThreshold &&
                Math.Abs(current.Y - _marqueeStart.Y) < MarqueeStartThreshold)
                return;

            _marqueePending = false;
            _marqueeTracking = true;
            MarqueeStarted?.Invoke();
            ItemsViewportHost.CaptureMouse();
            MarqueeRect.Visibility = Visibility.Visible;
        }

        UpdateMarquee(current);
        e.Handled = true;
    }

    private void OnViewportPreviewRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        _marqueePending = false;
        if (!_marqueeTracking) return;

        e.Handled = true;
        Point releasePt = e.GetPosition(ItemsViewportHost);
        var marquee = UpdateMarquee(releasePt);
        EndMarqueeCaptureOnly();
        var selected = _marqueeSelected.ToList();
        var canvasRect = new Rect(marquee.X, marquee.Y + VerticalScrollOffset, marquee.Width, marquee.Height);
        Point screenPx = ItemsViewportHost.PointToScreen(releasePt);
        MarqueeCompleted?.Invoke(new ItemsMarqueeResult(canvasRect, screenPx, selected));
    }

    private void OnViewportPreviewLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _marqueePending = false;
        if (!_marqueeTracking) return;
        e.Handled = true;
        CancelMarquee();
    }

    private void OnViewportLostMouseCapture(object sender, MouseEventArgs e)
    {
        if (_marqueeTracking && !_marqueeEnding)
            CancelMarquee();
    }

    /// <summary>从外部中止进行中的框选（例如 Esc、窗口失活或内容刷新）。</summary>
    public void CancelMarquee()
    {
        _marqueePending = false;
        if (!_marqueeTracking && MarqueeRect.Visibility != Visibility.Visible) return;
        EndMarqueeCaptureOnly();
        ClearMarqueeVisual();
        MarqueeCanceled?.Invoke();
    }

    /// <summary>清理选框视觉与临时框选高亮（在松手命名弹窗关闭后调用）。</summary>
    public void ClearMarqueeVisual()
    {
        MarqueeRect.Visibility = Visibility.Collapsed;
        MarqueeSizeBadge.Visibility = Visibility.Collapsed;
        foreach (var vm in _marqueeSelected) vm.IsSelected = false;
        _marqueeSelected.Clear();
    }

    private void EndMarqueeCaptureOnly()
    {
        _marqueeTracking = false;
        if (ItemsViewportHost.IsMouseCaptured)
        {
            _marqueeEnding = true;
            try { ItemsViewportHost.ReleaseMouseCapture(); }
            finally { _marqueeEnding = false; }
        }
    }

    private Rect UpdateMarquee(Point current)
    {
        var hostBounds = new Rect(ItemsViewportHost.RenderSize);
        var marquee = new Rect(_marqueeStart, current);
        marquee.Intersect(hostBounds);
        if (marquee.IsEmpty) marquee = new Rect(_marqueeStart, new Size(0, 0));

        Canvas.SetLeft(MarqueeRect, marquee.X);
        Canvas.SetTop(MarqueeRect, marquee.Y);
        MarqueeRect.Width = marquee.Width;
        MarqueeRect.Height = marquee.Height;

        int showW = (int)Math.Round(Math.Max(marquee.Width, CanvasSubFenceGeometry.MinWidth));
        int showH = (int)Math.Round(Math.Max(marquee.Height, CanvasSubFenceGeometry.MinHeight));
        MarqueeSizeText.Text = $"{showW} × {showH}";
        MarqueeSizeBadge.Visibility = marquee.Width > 72 && marquee.Height > 36 ? Visibility.Visible : Visibility.Collapsed;

        // 每次移动按当前滚动位置重新取已实现的根级条目（含滚轮滚动后新出现的行）
        var hits = new List<FenceItemTileViewModel>();
        foreach (var (tile, vm) in EnumerateRealizedTiles())
        {
            Rect bounds;
            try
            {
                bounds = tile.TransformToAncestor(ItemsViewportHost)
                    .TransformBounds(new Rect(tile.RenderSize));
            }
            catch (InvalidOperationException)
            {
                continue; // 回收中的容器暂时脱离视觉树
            }

            if (bounds.IntersectsWith(marquee) && !hits.Contains(vm))
                hits.Add(vm);
        }

        foreach (var vm in _marqueeSelected)
        {
            if (!hits.Contains(vm)) vm.IsSelected = false;
        }
        foreach (var vm in hits)
        {
            vm.IsSelected = true;
        }
        _marqueeSelected.Clear();
        _marqueeSelected.AddRange(hits);
        return marquee;
    }

    private IEnumerable<(Border Tile, FenceItemTileViewModel Vm)> EnumerateRealizedTiles()
    {
        var tileStyle = Resources["FenceTileBorderStyle"] as Style;
        var stack = new Stack<DependencyObject>();
        stack.Push(ItemsPanel);
        var ordered = new List<(Border, FenceItemTileViewModel)>();
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            if (node is FrameworkElement fe && fe.DataContext is FenceRowViewModel row &&
                (row.Kind != FenceLayoutRowKind.Tiles || row.Depth > 0))
            {
                continue; // 仅框选根级非分组条目，避免高亮无法收纳的深层分组条目
            }

            if (node is Border b && ReferenceEquals(b.Style, tileStyle) &&
                b.DataContext is FenceItemTileViewModel vm)
            {
                if (b.IsVisible && !vm.IsGroup) ordered.Add((b, vm));
                continue; // 条目内部不会再嵌套条目
            }

            int count = VisualTreeHelper.GetChildrenCount(node);
            for (int i = count - 1; i >= 0; i--)
                stack.Push(VisualTreeHelper.GetChild(node, i));
        }
        return ordered;
    }

    private void OnSearchTextChanged(object sender, TextChangedEventArgs e)
    {
        string text = SearchInputBox.Text ?? string.Empty;
        SearchPlaceholderText.Visibility = string.IsNullOrEmpty(text) ? Visibility.Visible : Visibility.Collapsed;
        SearchQueryChanged?.Invoke(text);
    }

    private void OnSearchPreviewKeyDown(object sender, KeyEventArgs e) =>
        SearchInputKeyDown?.Invoke(sender, e);

    private void OnSearchCloseClick(object sender, RoutedEventArgs e)
    {
        SetSearchBarVisible(false, focus: false);
        SearchClosed?.Invoke();
    }

    private void OnBackButtonClick(object sender, RoutedEventArgs e) =>
        BreadcrumbBackRequested?.Invoke();

    private void OnNewSubGroupButtonClick(object sender, RoutedEventArgs e) =>
        NewSubGroupRequested?.Invoke();

    private void OnBreadcrumbBarDragOver(object sender, DragEventArgs e) =>
        BreadcrumbDragOver?.Invoke(sender, e);

    private void OnBreadcrumbBarDragLeave(object sender, DragEventArgs e) =>
        BreadcrumbDragLeave?.Invoke(sender, e);

    private void OnBreadcrumbBarDrop(object sender, DragEventArgs e) =>
        BreadcrumbDrop?.Invoke(sender, e);
}

/// <summary>
/// 按条目类型分离普通图标与虚拟子组（2x2 缩略卡片）DataTemplate：
/// 普通文件/文件夹/传送门条目不再实例化未显示的九宫格与徽标视觉子树，显著降低大目录内存占用与滚动虚拟化开销。
/// </summary>
public sealed class FenceTileTemplateSelector : DataTemplateSelector
{
    public DataTemplate? EntryTemplate { get; set; }
    public DataTemplate? SubGroupTemplate { get; set; }

    public override DataTemplate? SelectTemplate(object item, DependencyObject container) =>
        item is FenceItemTileViewModel { IsGroup: true } ? SubGroupTemplate : EntryTemplate;
}

/// <summary>按行类型选择图标行 / 嵌套分区标题 / 空占位 / 收尾 / 画布延伸占位模板。</summary>
public sealed class FenceRowTemplateSelector : DataTemplateSelector
{
    public DataTemplate? TilesTemplate { get; set; }
    public DataTemplate? HeaderTemplate { get; set; }
    public DataTemplate? EmptyTemplate { get; set; }
    public DataTemplate? FooterTemplate { get; set; }
    public DataTemplate? SpacerTemplate { get; set; }

    public override DataTemplate? SelectTemplate(object item, DependencyObject container) =>
        (item as FenceRowViewModel)?.Kind switch
        {
            DeskCorral.Services.FenceLayoutRowKind.SectionHeader => HeaderTemplate,
            DeskCorral.Services.FenceLayoutRowKind.SectionEmpty => EmptyTemplate,
            DeskCorral.Services.FenceLayoutRowKind.SectionFooter => FooterTemplate,
            DeskCorral.Services.FenceLayoutRowKind.CanvasSpacer => SpacerTemplate,
            _ => TilesTemplate
        };
}
