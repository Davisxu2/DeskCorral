using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using DeskCorral.Models;
using DeskCorral.Native;
using DeskCorral.Services;

namespace DeskCorral.Views;

public readonly record struct DesktopCreateSelection(FenceKind Kind, bool IncludeEnclosedIcons, string Title);

/// <summary>
/// 右键画框松开后弹出的快速命名弹窗：
/// - 桌面模式：支持分段切换（围栏 / 传送门 / 备忘录）+ 显示拉框尺寸 + 名称输入框 + 可选收纳框内图标，回车即创建；
/// - 围栏内子围栏模式：显示拉框尺寸 + 名称输入框 + 可选收纳框内根图标，回车按拉框精确位置与大小创建自由画布子围栏。
/// 用独立 ToolWindow 避免后台无前台焦点时 ContextMenu 无法捕获鼠标而闪退；失焦、Esc 或点击外部即取消。
/// </summary>
public sealed class DesktopCreateMenuWindow : Window
{
    private static readonly Brush ShellBrush = FencePalette.FreezeBrush(Color.FromArgb(0xF5, 0x1E, 0x1F, 0x25));
    private static readonly Brush RimBrush = FencePalette.FreezeBrush(Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF));
    private static readonly Brush SegmentTrackBrush = FencePalette.FreezeBrush(Color.FromArgb(0x24, 0x00, 0x00, 0x00));
    private static readonly Brush SegmentActiveBrush = FencePalette.FreezeBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF));
    private static readonly Brush SegmentHoverBrush = FencePalette.FreezeBrush(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF));
    private static readonly Brush InputBgBrush = FencePalette.FreezeBrush(Color.FromArgb(0x36, 0x00, 0x00, 0x00));
    private static readonly Brush InputBorderBrush = FencePalette.FreezeBrush(Color.FromArgb(0x36, 0xFF, 0xFF, 0xFF));
    private static readonly Brush InputFocusBorderBrush = FencePalette.FreezeBrush(Color.FromRgb(0x2F, 0x8C, 0xFF));
    private static readonly Brush TextBrush = FencePalette.FreezeBrush(Color.FromRgb(0xF3, 0xF4, 0xF7));
    private static readonly Brush SecondaryTextBrush = FencePalette.FreezeBrush(Color.FromRgb(0x9E, 0xA0, 0xAB));
    private static readonly Brush SizePillBgBrush = FencePalette.FreezeBrush(Color.FromArgb(0x1C, 0xFF, 0xFF, 0xFF));
    private static readonly Brush PrimaryBtnBrush = FencePalette.FreezeBrush(Color.FromRgb(0x2F, 0x8C, 0xFF));
    private static readonly Brush PrimaryBtnHoverBrush = FencePalette.FreezeBrush(Color.FromRgb(0x47, 0x9B, 0xFF));
    private static readonly Brush CancelBtnBrush = FencePalette.FreezeBrush(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF));
    private static readonly Brush CancelBtnHoverBrush = FencePalette.FreezeBrush(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF));

    private readonly Win32Interop.POINT _anchor;
    private readonly bool _isSubFenceMode;
    private readonly int _enclosedCount;
    private readonly TextBox _titleBox;
    private readonly TextBlock _placeholderText;
    private readonly CheckBox? _includeCheck;
    private readonly Button _confirmButton;
    private readonly Button? _segCustomBtn;
    private readonly Button? _segPortalBtn;
    private readonly Button? _segMemoBtn;

    private FenceKind _selectedKind = FenceKind.Custom;
    private bool _titleTouchedByUser;
    private bool _suppressTextChanged;
    private IntPtr _hwnd;
    private bool _resolved;
    private bool _isClosing;

    /// <summary>用户确认或取消；取消时为 null。</summary>
    public event Action<DesktopCreateSelection?>? Resolved;

    public DesktopCreateMenuWindow(
        Win32Interop.POINT anchorPhysical,
        int enclosedIconCount = 0,
        int dipWidth = 0,
        int dipHeight = 0)
        : this(anchorPhysical, isSubFenceMode: false, enclosedIconCount, dipWidth, dipHeight, owner: null)
    {
    }

    private DesktopCreateMenuWindow(
        Win32Interop.POINT anchorPhysical,
        bool isSubFenceMode,
        int enclosedCount,
        int dipWidth,
        int dipHeight,
        Window? owner)
    {
        _anchor = anchorPhysical;
        _isSubFenceMode = isSubFenceMode;
        _enclosedCount = Math.Max(0, enclosedCount);

        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        SizeToContent = SizeToContent.WidthAndHeight;
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;
        FontSize = 13;
        Left = -32000;
        Top = -32000;
        if (Application.Current?.TryFindResource("AppFontFamily") is FontFamily font)
            FontFamily = font;
        if (owner != null && owner.IsLoaded && owner.IsVisible)
            Owner = owner;

        var rootStack = new StackPanel { Width = 264, Margin = new Thickness(12, 11, 12, 11) };

        // 顶部栏：左侧为分段切换（桌面）或标题（子围栏），右侧为实时拉框尺寸胶囊
        var topRow = new Grid { Margin = new Thickness(0, 0, 0, 9) };
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        if (_isSubFenceMode)
        {
            var titleLabel = new TextBlock
            {
                Text = "新建子围栏",
                Foreground = TextBrush,
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(titleLabel, 0);
            topRow.Children.Add(titleLabel);
        }
        else
        {
            var segPanel = new StackPanel { Orientation = Orientation.Horizontal };
            _segCustomBtn = CreateSegmentButton("围栏", FenceKind.Custom);
            _segPortalBtn = CreateSegmentButton("传送门", FenceKind.FolderPortal);
            _segMemoBtn = CreateSegmentButton("备忘录", FenceKind.Memo);
            segPanel.Children.Add(_segCustomBtn);
            segPanel.Children.Add(_segPortalBtn);
            segPanel.Children.Add(_segMemoBtn);

            var segTrack = new Border
            {
                Background = SegmentTrackBrush,
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(2),
                HorizontalAlignment = HorizontalAlignment.Left,
                Child = segPanel
            };
            Grid.SetColumn(segTrack, 0);
            topRow.Children.Add(segTrack);
        }

        if (dipWidth > 0 && dipHeight > 0)
        {
            var sizeLabel = new TextBlock
            {
                Text = $"{dipWidth} × {dipHeight}",
                FontSize = 11,
                Foreground = SecondaryTextBrush,
                Typography = { NumeralAlignment = FontNumeralAlignment.Tabular }
            };
            var sizePill = new Border
            {
                Background = SizePillBgBrush,
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(6, 2, 6, 2),
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = sizeLabel
            };
            Grid.SetColumn(sizePill, 1);
            topRow.Children.Add(sizePill);
        }

        rootStack.Children.Add(topRow);

        // 名称输入区
        var inputGrid = new Grid();
        _placeholderText = new TextBlock
        {
            Text = "输入围栏名称…",
            Foreground = SecondaryTextBrush,
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(9, 0, 9, 0),
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed
        };

        _titleBox = new TextBox
        {
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Foreground = TextBrush,
            CaretBrush = PrimaryBtnBrush,
            FontSize = 13,
            Padding = new Thickness(8, 6, 8, 6),
            VerticalContentAlignment = VerticalAlignment.Center,
            Text = _isSubFenceMode ? "新子围栏" : "新围栏"
        };
        _titleBox.TextChanged += OnTitleTextChanged;

        var inputBorder = new Border
        {
            Background = InputBgBrush,
            BorderBrush = InputFocusBorderBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(7),
            Child = inputGrid
        };
        _titleBox.GotKeyboardFocus += (_, _) => inputBorder.BorderBrush = InputFocusBorderBrush;
        _titleBox.LostKeyboardFocus += (_, _) => inputBorder.BorderBrush = InputBorderBrush;

        inputGrid.Children.Add(_placeholderText);
        inputGrid.Children.Add(_titleBox);
        rootStack.Children.Add(inputBorder);

        // 可选：收纳框内图标复选框
        if (_enclosedCount > 0)
        {
            string label = _isSubFenceMode
                ? $"收纳框内 {_enclosedCount} 个图标"
                : $"收纳框内 {_enclosedCount} 个图标（仅快捷引用）";
            _includeCheck = new CheckBox
            {
                Content = new TextBlock
                {
                    Text = label,
                    Foreground = SecondaryTextBrush,
                    FontSize = 11.5,
                    TextWrapping = TextWrapping.Wrap
                },
                IsChecked = true,
                Margin = new Thickness(2, 8, 0, 0),
                Cursor = Cursors.Hand
            };
            rootStack.Children.Add(_includeCheck);
        }

        // 底部操作按钮行
        var actionsPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 10, 0, 0)
        };

        var cancelBtn = CreateActionButton("取消", isPrimary: false);
        cancelBtn.Margin = new Thickness(0, 0, 6, 0);
        cancelBtn.Click += (_, _) => Resolve(null);

        _confirmButton = CreateActionButton("创建", isPrimary: true);
        _confirmButton.IsDefault = true;
        _confirmButton.Click += (_, _) => Submit();

        actionsPanel.Children.Add(cancelBtn);
        actionsPanel.Children.Add(_confirmButton);
        rootStack.Children.Add(actionsPanel);

        Content = new Border
        {
            Background = ShellBrush,
            BorderBrush = RimBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Child = rootStack
        };

        if (!_isSubFenceMode)
            UpdateSegmentVisuals();

        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            Win32Interop.ApplyToolWindowStyle(_hwnd);
        };
        ContentRendered += (_, _) => PlaceAtAnchor();
        Deactivated += (_, _) =>
        {
            if (!_isClosing)
                Resolve(null);
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                Resolve(null);
                e.Handled = true;
            }
            else if (e.Key == Key.Enter)
            {
                Submit();
                e.Handled = true;
            }
        };
    }

    /// <summary>创建围栏内自由画布子围栏的快速命名弹窗。</summary>
    public static DesktopCreateMenuWindow ForSubFence(
        Win32Interop.POINT anchorPhysical,
        int dipWidth,
        int dipHeight,
        int enclosedItemCount,
        Window? owner)
        => new(anchorPhysical, isSubFenceMode: true, enclosedItemCount, dipWidth, dipHeight, owner);

    private Button CreateSegmentButton(string text, FenceKind kind)
    {
        var borderFactory = new FrameworkElementFactory(typeof(Border), "SegBg");
        borderFactory.SetValue(Border.CornerRadiusProperty, new CornerRadius(5));
        borderFactory.SetValue(Border.PaddingProperty, new Thickness(8, 3, 8, 4));
        borderFactory.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        borderFactory.AppendChild(new FrameworkElementFactory(typeof(ContentPresenter)));

        var template = new ControlTemplate(typeof(Button)) { VisualTree = borderFactory };
        template.Triggers.Add(new Trigger
        {
            Property = IsMouseOverProperty,
            Value = true,
            Setters = { new Setter(Border.BackgroundProperty, SegmentHoverBrush, "SegBg") }
        });

        var btn = new Button
        {
            Content = new TextBlock { Text = text, FontSize = 11.5, HorizontalAlignment = HorizontalAlignment.Center },
            Template = template,
            Foreground = SecondaryTextBrush,
            Cursor = Cursors.Hand,
            Focusable = false,
            Tag = kind
        };
        btn.Click += (_, _) => SelectKind(kind);
        return btn;
    }

    private static Button CreateActionButton(string text, bool isPrimary)
    {
        var borderFactory = new FrameworkElementFactory(typeof(Border), "BtnBg");
        borderFactory.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
        borderFactory.SetValue(Border.PaddingProperty, new Thickness(12, 4, 12, 5));
        borderFactory.SetValue(Border.BackgroundProperty, isPrimary ? PrimaryBtnBrush : CancelBtnBrush);
        borderFactory.AppendChild(new FrameworkElementFactory(typeof(ContentPresenter)));

        var template = new ControlTemplate(typeof(Button)) { VisualTree = borderFactory };
        template.Triggers.Add(new Trigger
        {
            Property = IsMouseOverProperty,
            Value = true,
            Setters = { new Setter(Border.BackgroundProperty, isPrimary ? PrimaryBtnHoverBrush : CancelBtnHoverBrush, "BtnBg") }
        });

        return new Button
        {
            Content = new TextBlock
            {
                Text = text,
                FontSize = 12,
                FontWeight = isPrimary ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = isPrimary ? Brushes.White : TextBrush
            },
            Template = template,
            Cursor = Cursors.Hand,
            FocusVisualStyle = null
        };
    }

    private void SelectKind(FenceKind kind)
    {
        if (_selectedKind == kind) return;
        _selectedKind = kind;
        UpdateSegmentVisuals();

        if (_includeCheck != null)
            _includeCheck.Visibility = kind == FenceKind.Custom ? Visibility.Visible : Visibility.Collapsed;

        if (_confirmButton.Content is TextBlock tb)
            tb.Text = kind == FenceKind.FolderPortal ? "选择文件夹…" : "创建";

        if (!_titleTouchedByUser)
        {
            _suppressTextChanged = true;
            _titleBox.Text = kind switch
            {
                FenceKind.FolderPortal => string.Empty,
                FenceKind.Memo => "备忘录",
                _ => "新围栏"
            };
            _suppressTextChanged = false;
        }

        _placeholderText.Text = kind switch
        {
            FenceKind.FolderPortal => "留空则使用文件夹名",
            FenceKind.Memo => "输入备忘录名称…",
            _ => "输入围栏名称…"
        };
        UpdatePlaceholderVisibility();

        _titleBox.Focus();
        _titleBox.SelectAll();
    }

    private void UpdateSegmentVisuals()
    {
        ApplySeg(_segCustomBtn, _selectedKind == FenceKind.Custom);
        ApplySeg(_segPortalBtn, _selectedKind == FenceKind.FolderPortal);
        ApplySeg(_segMemoBtn, _selectedKind == FenceKind.Memo);

        static void ApplySeg(Button? btn, bool active)
        {
            if (btn == null) return;
            btn.Foreground = active ? TextBrush : SecondaryTextBrush;
            btn.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
            if (btn.Template?.FindName("SegBg", btn) is Border bg)
                bg.Background = active ? SegmentActiveBrush : Brushes.Transparent;
        }
    }

    private void OnTitleTextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_suppressTextChanged)
            _titleTouchedByUser = true;
        UpdatePlaceholderVisibility();
    }

    private void UpdatePlaceholderVisibility()
    {
        _placeholderText.Visibility = string.IsNullOrEmpty(_titleBox.Text) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Submit()
    {
        string title = _titleBox.Text.Trim();
        if (_selectedKind != FenceKind.FolderPortal && string.IsNullOrEmpty(title))
        {
            title = _isSubFenceMode
                ? "新子围栏"
                : (_selectedKind == FenceKind.Memo ? "备忘录" : "新围栏");
        }

        bool includeEnclosed = (_isSubFenceMode || _selectedKind == FenceKind.Custom) &&
                               _includeCheck?.IsChecked == true;
        Resolve(new DesktopCreateSelection(_selectedKind, includeEnclosed, title));
    }

    /// <summary>以物理像素把弹窗左上角放在锚点，越界时翻到另一侧并夹紧到该显示器工作区。</summary>
    private void PlaceAtAnchor()
    {
        if (_hwnd == IntPtr.Zero) return;
        if (!_isSubFenceMode)
            UpdateSegmentVisuals();

        var work = Win32Interop.GetMonitorWorkAreaPhysicalFromPoint(_anchor);
        double scale = Win32Interop.GetDpiScaleFromPoint(_anchor);
        int w = (int)Math.Ceiling(ActualWidth * scale);
        int h = (int)Math.Ceiling(ActualHeight * scale);

        int x = _anchor.X + 4;
        int y = _anchor.Y + 4;
        if (x + w > work.Right) x = _anchor.X - w - 4;
        if (y + h > work.Bottom) y = _anchor.Y - h - 4;
        x = Math.Clamp(x, work.Left, Math.Max(work.Left, work.Right - w));
        y = Math.Clamp(y, work.Top, Math.Max(work.Top, work.Bottom - h));

        Win32Interop.MoveWindowAtomic(_hwnd, x, y);
        Win32Interop.SetForegroundWindow(_hwnd);
        Activate();
        _titleBox.Focus();
        _titleBox.SelectAll();
    }

    /// <summary>钩子回报的全局按下（物理像素）：落在窗口外即取消。</summary>
    public void NotifyGlobalButtonDown(int x, int y)
    {
        if (_resolved || _hwnd == IntPtr.Zero) return;
        if (Win32Interop.GetWindowRect(_hwnd, out var rect) &&
            x >= rect.Left && x < rect.Right && y >= rect.Top && y < rect.Bottom)
            return;
        Resolve(null);
    }

    /// <summary>以“取消”结束弹窗。</summary>
    public void Dismiss() => Resolve(null);

    private void Resolve(DesktopCreateSelection? selection)
    {
        if (_resolved) return;
        _resolved = true;
        _isClosing = true;
        Resolved?.Invoke(selection);
        Close();
    }
}
