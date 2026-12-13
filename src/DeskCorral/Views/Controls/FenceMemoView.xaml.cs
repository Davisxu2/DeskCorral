using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using DeskCorral.Services;

namespace DeskCorral.Views.Controls;

public partial class FenceMemoView : UserControl
{
    public const string ChecklistDragFormat = "DeskCorral.MemoChecklistReorder";

    private static readonly SolidColorBrush DarkPlaceholderBrush = FencePalette.FreezeBrush("#6ED1D1D6");
    private static readonly SolidColorBrush LightPlaceholderBrush = FencePalette.FreezeBrush("#853C3C43");
    private static readonly SolidColorBrush DarkFooterBgBrush = FencePalette.FreezeBrush("#14000000");
    private static readonly SolidColorBrush LightFooterBgBrush = FencePalette.FreezeBrush("#22FFFFFF");
    private static readonly SolidColorBrush DarkFooterBorderBrush = FencePalette.FreezeBrush("#1CFFFFFF");
    private static readonly SolidColorBrush LightFooterBorderBrush = FencePalette.FreezeBrush("#22000000");
    private static readonly SolidColorBrush DarkProgressBgBrush = FencePalette.FreezeBrush("#18FFFFFF");
    private static readonly SolidColorBrush LightProgressBgBrush = FencePalette.FreezeBrush("#14000000");
    private static readonly SolidColorBrush DarkProgressBorderBrush = FencePalette.FreezeBrush("#24FFFFFF");
    private static readonly SolidColorBrush LightProgressBorderBrush = FencePalette.FreezeBrush("#20000000");
    private static readonly SolidColorBrush DarkInputBgBrush = FencePalette.FreezeBrush("#2C000000");
    private static readonly SolidColorBrush LightInputBgBrush = FencePalette.FreezeBrush("#72FFFFFF");
    private static readonly SolidColorBrush DarkInputBorderBrush = FencePalette.FreezeBrush("#2AFFFFFF");
    private static readonly SolidColorBrush LightInputBorderBrush = FencePalette.FreezeBrush("#2E000000");
    private static readonly SolidColorBrush DarkInputFgBrush = FencePalette.FreezeBrush("#F5F6F8");
    private static readonly SolidColorBrush LightInputFgBrush = FencePalette.FreezeBrush("#1C1C1E");
    private static readonly SolidColorBrush DarkSearchBgBrush = FencePalette.FreezeBrush("#28000000");
    private static readonly SolidColorBrush LightSearchBgBrush = FencePalette.FreezeBrush("#66FFFFFF");
    private static readonly SolidColorBrush DarkSearchBorderBrush = FencePalette.FreezeBrush("#24FFFFFF");
    private static readonly SolidColorBrush LightSearchBorderBrush = FencePalette.FreezeBrush("#28000000");
    private static readonly SolidColorBrush DarkSearchMetaBrush = FencePalette.FreezeBrush("#98FFFFFF");
    private static readonly SolidColorBrush LightSearchMetaBrush = FencePalette.FreezeBrush("#881C1C1E");
    private static readonly SolidColorBrush DarkDropBgBrush = FencePalette.FreezeBrush("#42121822");
    private static readonly SolidColorBrush LightDropBgBrush = FencePalette.FreezeBrush("#55FFFFFF");
    private static readonly SolidColorBrush CopySuccessBrush = FencePalette.FreezeBrush("#30D158");

    private static readonly Geometry CopyIconGeometry = Frozen.ParseGeometry("M 3.5,3.5 H 9.5 V 10.5 H 3.5 Z M 2,8 V 2 H 7.8");
    private static readonly Geometry CheckIconGeometry = Frozen.ParseGeometry("M 1.8,6.2 L 4.6,9 L 9.5,2.8");

    private Point _dragStartPoint;
    private MemoChecklistItemViewModel? _dragCandidate;
    private MemoChecklistItemViewModel? _dropTargetRow;
    private DispatcherTimer? _copyFeedbackTimer;

    public event TextChangedEventHandler? PlainTextChanged;
    public event MouseWheelEventHandler? MemoPreviewMouseWheel;
    public event KeyboardFocusChangedEventHandler? EditorFocusChanged;
    public event RoutedEventHandler? ChecklistItemToggled;
    public event TextChangedEventHandler? ChecklistItemTextChanged;
    public event KeyEventHandler? ChecklistItemKeyDown;
    public event RoutedEventHandler? DeleteChecklistItemClick;
    public event RoutedEventHandler? TogglePinChecklistItemClick;
    public event RoutedEventHandler? CyclePriorityClick;
    public event RoutedEventHandler? DueDatePillClick;
    public event KeyEventHandler? NewTodoInputKeyDown;
    public event RoutedEventHandler? ClearCompletedTodosClick;
    public event RoutedEventHandler? ToggleHideCompletedClick;
    public event RoutedEventHandler? InsertTimestampClick;
    public event RoutedEventHandler? CopyContentClick;
    public event Action<string>? MemoSearchQueryChanged;
    public event Action<int>? MemoSearchNavigateRequested;
    public event Action? MemoSearchClosed;
    public event Action<string, string>? ChecklistItemReordered;
    public event Action<MemoChecklistItemViewModel, FrameworkElement>? ChecklistRowContextMenuRequested;
    public event Action<string, MemoChecklistItemViewModel?>? MultilineTextPasted;
    public event Action? ClipboardImagePasteRequested;
    public event Action? PickAttachmentImageRequested;
    public event Action<object?>? AttachmentThumbnailClicked;
    public event Action<object?>? DeleteAttachmentClicked;

    public bool IsSearchBarVisible => MemoSearchBarBorder.Visibility == Visibility.Visible;

    public FenceMemoView()
    {
        InitializeComponent();
        DataObject.AddPastingHandler(NewTodoInputBox, OnNewTodoInputPasting);
        CommandManager.AddPreviewCanExecuteHandler(this, OnPreviewCommandCanExecute);
        CommandManager.AddPreviewExecutedHandler(this, OnPreviewCommandExecuted);
    }

    private void OnPreviewCommandCanExecute(object sender, CanExecuteRoutedEventArgs e)
    {
        if (e.Command != ApplicationCommands.Paste)
            return;

        try
        {
            var dataObj = Clipboard.GetDataObject();
            if (MemoAttachmentService.ContainsPasteableImage(dataObj))
            {
                e.CanExecute = true;
                e.Handled = true;
            }
        }
        catch
        {
            // 剪贴板短暂被占用时不阻断默认判断
        }
    }

    private void OnPreviewCommandExecuted(object sender, ExecutedRoutedEventArgs e)
    {
        if (e.Command != ApplicationCommands.Paste)
            return;

        try
        {
            var dataObj = Clipboard.GetDataObject();
            if (dataObj == null || !MemoAttachmentService.ContainsPasteableImage(dataObj))
                return;

            // 若同时存在纯文本且来源并非图片 FileDrop，则优先保留用户复制带格式文本的能力；否则按截图贴图处理
            bool hasPlainText = dataObj.GetDataPresent(DataFormats.UnicodeText) &&
                                !string.IsNullOrWhiteSpace(dataObj.GetData(DataFormats.UnicodeText) as string);
            bool isFileDrop = dataObj.GetDataPresent(DataFormats.FileDrop);
            if (hasPlainText && !isFileDrop)
                return;

            e.Handled = true;
            ClipboardImagePasteRequested?.Invoke();
        }
        catch
        {
            // ignore clipboard lock
        }
    }

    public void SetSearchBarVisible(bool visible, bool focus = false, bool showNavButtons = false)
    {
        MemoSearchBarBorder.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        MemoSearchPrevBtn.Visibility = showNavButtons ? Visibility.Visible : Visibility.Collapsed;
        MemoSearchNextBtn.Visibility = showNavButtons ? Visibility.Visible : Visibility.Collapsed;

        if (!visible)
        {
            if (!string.IsNullOrEmpty(MemoSearchInputBox.Text))
            {
                MemoSearchInputBox.Clear();
            }
            MemoSearchMatchText.Text = string.Empty;
        }
        else if (focus)
        {
            Dispatcher.BeginInvoke(() =>
            {
                MemoSearchInputBox.Focus();
                MemoSearchInputBox.SelectAll();
            }, DispatcherPriority.Input);
        }
    }

    public void UpdateSearchMeta(string matchText, bool showNavButtons)
    {
        MemoSearchMatchText.Text = matchText;
        MemoSearchPrevBtn.Visibility = showNavButtons ? Visibility.Visible : Visibility.Collapsed;
        MemoSearchNextBtn.Visibility = showNavButtons ? Visibility.Visible : Visibility.Collapsed;
    }

    public void ShowDropOverlay(bool visible, string? text = null)
    {
        if (visible && !string.IsNullOrWhiteSpace(text))
        {
            MemoDropOverlayText.Text = text;
        }
        MemoDropOverlay.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
    }

    public void FlashCopySuccess()
    {
        CopyPlainTextIconPath.Data = CheckIconGeometry;
        CopyPlainTextIconPath.Stroke = CopySuccessBrush;
        CopyChecklistIconPath.Data = CheckIconGeometry;
        CopyChecklistIconPath.Stroke = CopySuccessBrush;

        _copyFeedbackTimer?.Stop();
        _copyFeedbackTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1200) };
        _copyFeedbackTimer.Tick += (_, _) =>
        {
            _copyFeedbackTimer?.Stop();
            CopyPlainTextIconPath.Data = CopyIconGeometry;
            CopyPlainTextIconPath.ClearValue(System.Windows.Shapes.Shape.StrokeProperty);
            CopyChecklistIconPath.Data = CopyIconGeometry;
            CopyChecklistIconPath.ClearValue(System.Windows.Shapes.Shape.StrokeProperty);
        };
        _copyFeedbackTimer.Start();
    }

    public void ScrollChecklistToEnd()
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (MemoChecklistPanel.Template?.FindName("PART_ScrollViewer", MemoChecklistPanel) is ScrollViewer sv)
            {
                sv.ScrollToEnd();
            }
        }, DispatcherPriority.Loaded);
    }

    /// <summary>
    /// 滚动并聚焦到指定待办行的内联编辑框（兼容虚拟化回收面板）。
    /// </summary>
    public void FocusChecklistRow(MemoChecklistItemViewModel target, bool caretAtEnd = true)
    {
        Dispatcher.BeginInvoke(() =>
        {
            int index = MemoChecklistPanel.Items.IndexOf(target);
            if (index < 0) return;

            if (TryFindChecklistItemEditor(target) is { } existingTb)
            {
                FocusTextBox(existingTb, caretAtEnd);
                return;
            }

            // 若目标尚未实例化（虚拟化滚出视口），先滚动使其进入视口，再在下一帧聚焦
            if (MemoChecklistPanel.Template?.FindName("PART_ScrollViewer", MemoChecklistPanel) is ScrollViewer sv)
            {
                double ratio = MemoChecklistPanel.Items.Count > 1
                    ? (double)index / (MemoChecklistPanel.Items.Count - 1)
                    : 0;
                sv.ScrollToVerticalOffset(ratio * sv.ScrollableHeight);
            }

            Dispatcher.BeginInvoke(() =>
            {
                if (TryFindChecklistItemEditor(target) is { } tb)
                {
                    tb.BringIntoView();
                    FocusTextBox(tb, caretAtEnd);
                }
            }, DispatcherPriority.Loaded);
        }, DispatcherPriority.Input);
    }

    private TextBox? TryFindChecklistItemEditor(MemoChecklistItemViewModel target)
    {
        if (MemoChecklistPanel.ItemContainerGenerator.ContainerFromItem(target) is DependencyObject container)
        {
            return FindVisualChild<TextBox>(container);
        }
        return null;
    }

    private static void FocusTextBox(TextBox tb, bool caretAtEnd)
    {
        tb.Focus();
        Keyboard.Focus(tb);
        tb.CaretIndex = caretAtEnd ? (tb.Text?.Length ?? 0) : 0;
    }

    private static T? FindVisualChild<T>(DependencyObject root) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T typed) return typed;
            var nested = FindVisualChild<T>(child);
            if (nested != null) return nested;
        }
        return null;
    }

    public void SetTransparentReadabilityVeil(bool enabled)
    {
        TransparentReadVeil.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
    }

    public void SetLightSurfaceTheme(bool isLight)
    {
        MemoPlaceholderText.Foreground = isLight ? LightPlaceholderBrush : DarkPlaceholderBrush;
        MemoChecklistEmptyHint.Foreground = isLight ? LightPlaceholderBrush : DarkPlaceholderBrush;
        MemoSearchPlaceholderText.Foreground = isLight ? LightPlaceholderBrush : DarkPlaceholderBrush;

        MemoSearchBarBorder.Background = isLight ? LightSearchBgBrush : DarkSearchBgBrush;
        MemoSearchBarBorder.BorderBrush = isLight ? LightSearchBorderBrush : DarkSearchBorderBrush;
        MemoSearchIconPath.Stroke = isLight ? LightSearchMetaBrush : DarkSearchMetaBrush;
        MemoSearchMatchText.Foreground = isLight ? LightSearchMetaBrush : DarkSearchMetaBrush;

        PlainTextFooterBorder.Background = isLight ? LightFooterBgBrush : DarkFooterBgBrush;
        PlainTextFooterBorder.BorderBrush = isLight ? LightFooterBorderBrush : DarkFooterBorderBrush;

        ChecklistFooterBorder.Background = isLight ? LightFooterBgBrush : DarkFooterBgBrush;
        ChecklistFooterBorder.BorderBrush = isLight ? LightFooterBorderBrush : DarkFooterBorderBrush;
        ChecklistProgressButton.Background = isLight ? LightProgressBgBrush : DarkProgressBgBrush;
        ChecklistProgressButton.BorderBrush = isLight ? LightProgressBorderBrush : DarkProgressBorderBrush;
        NewTodoInputBox.Background = isLight ? LightInputBgBrush : DarkInputBgBrush;
        NewTodoInputBox.BorderBrush = isLight ? LightInputBorderBrush : DarkInputBorderBrush;
        NewTodoInputBox.Foreground = isLight ? LightInputFgBrush : DarkInputFgBrush;

        MemoDropOverlay.Background = isLight ? LightDropBgBrush : DarkDropBgBrush;
        MemoDropOverlayText.Foreground = isLight ? LightInputFgBrush : DarkInputFgBrush;
        MemoAttachmentsBorder.Background = isLight ? LightFooterBgBrush : DarkFooterBgBrush;
        MemoAttachmentsBorder.BorderBrush = isLight ? LightFooterBorderBrush : DarkFooterBorderBrush;
    }

    private void OnPlainTextChanged(object sender, TextChangedEventArgs e) =>
        PlainTextChanged?.Invoke(sender, e);

    private void OnMemoPreviewMouseWheel(object sender, MouseWheelEventArgs e) =>
        MemoPreviewMouseWheel?.Invoke(sender, e);

    private void OnEditorFocusChanged(object sender, KeyboardFocusChangedEventArgs e) =>
        EditorFocusChanged?.Invoke(sender, e);

    private void OnChecklistItemToggled(object sender, RoutedEventArgs e) =>
        ChecklistItemToggled?.Invoke(sender, e);

    private void OnChecklistTextBoxDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        // 容器回收复用时清空撤销栈，防止 Ctrl+Z 将旧待办文本误写回新绑定条目；同时确保挂接多行粘贴拦截
        if (sender is TextBox tb)
        {
            tb.IsUndoEnabled = false;
            tb.IsUndoEnabled = true;
            DataObject.RemovePastingHandler(tb, OnChecklistItemPasting);
            DataObject.AddPastingHandler(tb, OnChecklistItemPasting);
        }
    }

    private void OnChecklistItemPasting(object sender, DataObjectPastingEventArgs e)
    {
        if (sender is not TextBox tb || tb.DataContext is not MemoChecklistItemViewModel vm) return;
        if (!e.DataObject.GetDataPresent(DataFormats.UnicodeText)) return;
        string? text = e.DataObject.GetData(DataFormats.UnicodeText) as string;
        if (!MemoHelper.IsMultilineText(text)) return;

        e.CancelCommand();
        MultilineTextPasted?.Invoke(text!, vm);
    }

    private void OnNewTodoInputPasting(object sender, DataObjectPastingEventArgs e)
    {
        if (!e.DataObject.GetDataPresent(DataFormats.UnicodeText)) return;
        string? text = e.DataObject.GetData(DataFormats.UnicodeText) as string;
        if (!MemoHelper.IsMultilineText(text)) return;

        e.CancelCommand();
        MultilineTextPasted?.Invoke(text!, null);
    }

    private void OnChecklistItemTextChanged(object sender, TextChangedEventArgs e)
    {
        // 仅响应用户实际键入/粘贴/撤销编辑，屏蔽虚拟化滚动复用容器绑定切换引发的无效保存
        if (sender is TextBox { IsKeyboardFocused: true })
        {
            ChecklistItemTextChanged?.Invoke(sender, e);
        }
    }

    private void OnChecklistItemPreviewKeyDown(object sender, KeyEventArgs e) =>
        ChecklistItemKeyDown?.Invoke(sender, e);

    private void OnDeleteChecklistItemClick(object sender, RoutedEventArgs e) =>
        DeleteChecklistItemClick?.Invoke(sender, e);

    private void OnTogglePinChecklistItemClick(object sender, RoutedEventArgs e) =>
        TogglePinChecklistItemClick?.Invoke(sender, e);

    private void OnCyclePriorityClick(object sender, RoutedEventArgs e) =>
        CyclePriorityClick?.Invoke(sender, e);

    private void OnDueDatePillClick(object sender, RoutedEventArgs e) =>
        DueDatePillClick?.Invoke(sender, e);

    private void OnNewTodoInputKeyDown(object sender, KeyEventArgs e) =>
        NewTodoInputKeyDown?.Invoke(sender, e);

    private void OnClearCompletedTodosClick(object sender, RoutedEventArgs e) =>
        ClearCompletedTodosClick?.Invoke(sender, e);

    private void OnToggleHideCompletedClick(object sender, RoutedEventArgs e) =>
        ToggleHideCompletedClick?.Invoke(sender, e);

    private void OnInsertTimestampClick(object sender, RoutedEventArgs e) =>
        InsertTimestampClick?.Invoke(sender, e);

    private void OnCopyContentClick(object sender, RoutedEventArgs e) =>
        CopyContentClick?.Invoke(sender, e);

    private void OnPickAttachmentImageClick(object sender, RoutedEventArgs e) =>
        PickAttachmentImageRequested?.Invoke();

    private void OnAttachmentThumbnailClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe)
            AttachmentThumbnailClicked?.Invoke(fe.Tag);
    }

    private void OnDeleteAttachmentClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe)
            DeleteAttachmentClicked?.Invoke(fe.Tag);
    }

    private void OnAttachmentsPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is ScrollViewer sv && e.Delta != 0)
        {
            sv.ScrollToHorizontalOffset(sv.HorizontalOffset - e.Delta * 0.6);
            e.Handled = true;
        }
    }

    private void OnMemoSearchTextChanged(object sender, TextChangedEventArgs e)
    {
        string q = MemoSearchInputBox.Text ?? string.Empty;
        MemoSearchPlaceholderText.Visibility = string.IsNullOrEmpty(q) ? Visibility.Visible : Visibility.Collapsed;
        MemoSearchQueryChanged?.Invoke(q);
    }

    private void OnMemoSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            SetSearchBarVisible(false);
            MemoSearchClosed?.Invoke();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            int dir = (Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? -1 : 1;
            MemoSearchNavigateRequested?.Invoke(dir);
            e.Handled = true;
        }
        else if (e.Key == Key.Down)
        {
            MemoSearchNavigateRequested?.Invoke(1);
            e.Handled = true;
        }
        else if (e.Key == Key.Up)
        {
            MemoSearchNavigateRequested?.Invoke(-1);
            e.Handled = true;
        }
    }

    private void OnMemoSearchPrevClick(object sender, RoutedEventArgs e) =>
        MemoSearchNavigateRequested?.Invoke(-1);

    private void OnMemoSearchNextClick(object sender, RoutedEventArgs e) =>
        MemoSearchNavigateRequested?.Invoke(1);

    private void OnMemoSearchCloseClick(object sender, RoutedEventArgs e)
    {
        SetSearchBarVisible(false);
        MemoSearchClosed?.Invoke();
    }

    private void OnChecklistRowRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { Tag: MemoChecklistItemViewModel vm } fe)
        {
            e.Handled = true;
            ChecklistRowContextMenuRequested?.Invoke(vm, fe);
        }
    }

    private void OnChecklistDragHandleMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { Tag: MemoChecklistItemViewModel vm })
        {
            _dragCandidate = vm;
            _dragStartPoint = e.GetPosition(this);
            e.Handled = true;
        }
    }

    private void OnChecklistDragHandleMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragCandidate == null || e.LeftButton != MouseButtonState.Pressed)
            return;

        Point current = e.GetPosition(this);
        if (Math.Abs(current.X - _dragStartPoint.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(current.Y - _dragStartPoint.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        var candidate = _dragCandidate;
        _dragCandidate = null;
        var data = new DataObject(ChecklistDragFormat, candidate.Model.Id);
        try
        {
            DragDrop.DoDragDrop(this, data, DragDropEffects.Move);
        }
        finally
        {
            ClearRowDropHighlight();
        }
    }

    private void OnChecklistDragHandleMouseUp(object sender, MouseButtonEventArgs e)
    {
        _dragCandidate = null;
    }

    private void OnChecklistRowDragOver(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(ChecklistDragFormat))
            return;

        string? draggedId = e.Data.GetData(ChecklistDragFormat) as string;
        if (sender is FrameworkElement { Tag: MemoChecklistItemViewModel target } &&
            !string.IsNullOrEmpty(draggedId) &&
            !string.Equals(draggedId, target.Model.Id, StringComparison.Ordinal))
        {
            if (!ReferenceEquals(_dropTargetRow, target))
            {
                ClearRowDropHighlight();
                _dropTargetRow = target;
                _dropTargetRow.IsDropTarget = true;
            }
            e.Effects = DragDropEffects.Move;
        }
        else
        {
            ClearRowDropHighlight();
            e.Effects = DragDropEffects.None;
        }
        e.Handled = true;
    }

    private void OnChecklistRowDragLeave(object sender, DragEventArgs e)
    {
        if (sender is FrameworkElement { Tag: MemoChecklistItemViewModel target } &&
            ReferenceEquals(_dropTargetRow, target))
        {
            ClearRowDropHighlight();
        }
    }

    private void OnChecklistRowDrop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(ChecklistDragFormat))
            return;

        ClearRowDropHighlight();
        string? draggedId = e.Data.GetData(ChecklistDragFormat) as string;
        if (sender is FrameworkElement { Tag: MemoChecklistItemViewModel target } &&
            !string.IsNullOrEmpty(draggedId) &&
            !string.Equals(draggedId, target.Model.Id, StringComparison.Ordinal))
        {
            ChecklistItemReordered?.Invoke(draggedId, target.Model.Id);
        }
        e.Handled = true;
    }

    private void ClearRowDropHighlight()
    {
        if (_dropTargetRow != null)
        {
            _dropTargetRow.IsDropTarget = false;
            _dropTargetRow = null;
        }
    }
}
