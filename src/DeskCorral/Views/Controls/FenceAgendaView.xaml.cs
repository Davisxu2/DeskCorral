using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using DeskCorral.Services;

namespace DeskCorral.Views.Controls;

public sealed class AgendaDayHeaderRow
{
    public required string Label { get; init; }
    public Thickness Margin { get; init; }
}

public sealed class AgendaEventRow
{
    public required AgendaEvent Event { get; init; }
    public required string Title { get; init; }
    public required string DetailText { get; init; }
    public required string ToolTipText { get; init; }
    public required SolidColorBrush AccentBrush { get; init; }
    public SolidColorBrush? NowBadgeBrush { get; init; }
    public Visibility NowBadgeVisibility { get; init; } = Visibility.Collapsed;
    public double RowOpacity { get; init; } = 1.0;
}

/// <summary>
/// 日程围栏内容视图：按天分组的日程列表 + 空状态 + 底部自然语言快速新建。
/// 纯展示控件，数据与网络逻辑全部由 FenceWindow / FenceManager 驱动。
/// </summary>
public partial class FenceAgendaView : UserControl
{
    private static readonly SolidColorBrush DarkFooterBgBrush = FencePalette.FreezeBrush("#14000000");
    private static readonly SolidColorBrush LightFooterBgBrush = FencePalette.FreezeBrush("#22FFFFFF");
    private static readonly SolidColorBrush DarkFooterBorderBrush = FencePalette.FreezeBrush("#1CFFFFFF");
    private static readonly SolidColorBrush LightFooterBorderBrush = FencePalette.FreezeBrush("#22000000");
    private static readonly SolidColorBrush DarkInputBgBrush = FencePalette.FreezeBrush("#2C000000");
    private static readonly SolidColorBrush LightInputBgBrush = FencePalette.FreezeBrush("#72FFFFFF");
    private static readonly SolidColorBrush DarkInputBorderBrush = FencePalette.FreezeBrush("#2AFFFFFF");
    private static readonly SolidColorBrush LightInputBorderBrush = FencePalette.FreezeBrush("#2E000000");
    private static readonly SolidColorBrush DarkInputFgBrush = FencePalette.FreezeBrush("#F5F6F8");
    private static readonly SolidColorBrush LightInputFgBrush = FencePalette.FreezeBrush("#1C1C1E");
    private static readonly SolidColorBrush ErrorPreviewBrush = FencePalette.FreezeBrush("#FF8A80");

    // 日历色画刷按色值共享冻结实例，避免每次刷新都分配
    private static readonly Dictionary<string, (SolidColorBrush Accent, SolidColorBrush Badge)> AccentCache = new(StringComparer.Ordinal);


    public event Action<AgendaEvent>? EventActivated;
    public event Action<AgendaEvent>? EventContextMenuRequested;
    public event Action? EmptyActionClicked;
    public event Action<string>? QuickAddTextChanged;
    public event Action<string>? QuickAddSubmitted;
    public event KeyboardFocusChangedEventHandler? InputFocusChanged;

    public FenceAgendaView()
    {
        InitializeComponent();
    }

    public string QuickAddText => QuickAddInputBox.Text;

    public void ShowDays(IReadOnlyList<AgendaDay> days)
    {
        var rows = new List<object>(days.Sum(d => d.Entries.Count + 1));
        for (int i = 0; i < days.Count; i++)
        {
            var day = days[i];
            rows.Add(new AgendaDayHeaderRow
            {
                Label = day.Label,
                Margin = new Thickness(8, i == 0 ? 4 : 12, 8, 3)
            });
            foreach (var entry in day.Entries)
                rows.Add(BuildEventRow(entry));
        }

        AgendaItemsControl.ItemsSource = rows;
        AgendaScrollViewer.Visibility = Visibility.Visible;
        EmptyStatePanel.Visibility = Visibility.Collapsed;
    }

    public void ShowEmptyState(string title, string detail, string? actionText)
    {
        AgendaItemsControl.ItemsSource = null;
        AgendaScrollViewer.Visibility = Visibility.Collapsed;
        EmptyStatePanel.Visibility = Visibility.Visible;
        EmptyTitleText.Text = title;
        EmptyDetailText.Text = detail;
        EmptyDetailText.Visibility = string.IsNullOrEmpty(detail) ? Visibility.Collapsed : Visibility.Visible;
        EmptyActionButton.Content = actionText;
        EmptyActionButton.Visibility = string.IsNullOrEmpty(actionText) ? Visibility.Collapsed : Visibility.Visible;
    }

    public void SetQuickAddVisible(bool visible)
    {
        QuickAddFooter.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        if (!visible)
            SetQuickAddPreview(null, isError: false);
    }

    public void SetQuickAddPreview(string? text, bool isError)
    {
        QuickAddPreviewText.Text = text ?? string.Empty;
        QuickAddPreviewText.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
        if (isError)
            QuickAddPreviewText.Foreground = ErrorPreviewBrush;
        else
            QuickAddPreviewText.SetResourceReference(TextBlock.ForegroundProperty, "SectionHeaderSubtleBrush");
    }

    public void SetQuickAddBusy(bool busy)
    {
        QuickAddInputBox.IsReadOnly = busy;
        QuickAddInputBox.Opacity = busy ? 0.6 : 1.0;
    }

    public void ClearQuickAdd()
    {
        QuickAddInputBox.Clear();
        SetQuickAddPreview(null, isError: false);
    }

    public void FocusQuickAdd()
    {
        if (QuickAddFooter.Visibility == Visibility.Visible)
            QuickAddInputBox.Focus();
    }

    public void SetTransparentReadabilityVeil(bool enabled)
    {
        TransparentReadVeil.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
    }

    public void SetLightSurfaceTheme(bool isLight)
    {
        QuickAddFooter.Background = isLight ? LightFooterBgBrush : DarkFooterBgBrush;
        QuickAddFooter.BorderBrush = isLight ? LightFooterBorderBrush : DarkFooterBorderBrush;
        QuickAddInputBox.Background = isLight ? LightInputBgBrush : DarkInputBgBrush;
        QuickAddInputBox.BorderBrush = isLight ? LightInputBorderBrush : DarkInputBorderBrush;
        QuickAddInputBox.Foreground = isLight ? LightInputFgBrush : DarkInputFgBrush;
    }

    private AgendaEventRow BuildEventRow(AgendaEntry entry)
    {
        var e = entry.Event;
        var (accent, badge) = GetAccentBrushes(e.ColorHex);
        string detail = string.IsNullOrEmpty(e.Location) ? entry.TimeLabel : $"{entry.TimeLabel} · {e.Location}";
        string tip = e.IsTentative ? $"{e.Title}\n{detail}\n（待定 / 未回复）" : $"{e.Title}\n{detail}";
        return new AgendaEventRow
        {
            Event = e,
            Title = e.Title,
            DetailText = detail,
            ToolTipText = tip,
            AccentBrush = accent,
            NowBadgeBrush = badge,
            NowBadgeVisibility = entry.IsHappeningNow ? Visibility.Visible : Visibility.Collapsed,
            RowOpacity = e.IsTentative ? 0.62 : 1.0
        };
    }

    private static (SolidColorBrush Accent, SolidColorBrush Badge) GetAccentBrushes(string hex)
    {
        if (AccentCache.TryGetValue(hex, out var cached))
            return cached;

        Color color;
        try
        {
            color = (Color)ColorConverter.ConvertFromString(hex);
        }
        catch (FormatException)
        {
            color = Color.FromRgb(0x42, 0x85, 0xF4);
        }
        var pair = (FencePalette.FreezeBrush(color), FencePalette.FreezeBrush(Color.FromArgb(0x66, color.R, color.G, color.B)));
        if (AccentCache.Count < 64)
            AccentCache[hex] = pair;
        return pair;
    }

    private void OnEventRowMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: AgendaEventRow row })
        {
            e.Handled = true;
            EventActivated?.Invoke(row.Event);
        }
    }

    private void OnEventRowMouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: AgendaEventRow row })
        {
            e.Handled = true;
            EventContextMenuRequested?.Invoke(row.Event);
        }
    }

    private void OnEmptyActionClick(object sender, RoutedEventArgs e) => EmptyActionClicked?.Invoke();

    private void OnQuickAddTextChanged(object sender, TextChangedEventArgs e) =>
        QuickAddTextChanged?.Invoke(QuickAddInputBox.Text);

    private void OnQuickAddKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && !QuickAddInputBox.IsReadOnly)
        {
            e.Handled = true;
            string text = QuickAddInputBox.Text.Trim();
            if (text.Length > 0)
                QuickAddSubmitted?.Invoke(text);
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            ClearQuickAdd();
            Keyboard.ClearFocus();
        }
    }

    private void OnInputFocusChanged(object sender, KeyboardFocusChangedEventArgs e) =>
        InputFocusChanged?.Invoke(sender, e);
}
