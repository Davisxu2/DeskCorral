using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using DeskCorral.Native;
using DeskCorral.Services;

namespace DeskCorral.Views;

/// <summary>
/// 零依赖 macOS 玻璃拟态确认 / 提示弹窗，替代亮色 Win32 MessageBox。
/// </summary>
public partial class ConfirmDialog : Window
{
    private static readonly SolidColorBrush InfoBgBrush = FencePalette.FreezeBrush(Color.FromArgb(0x2B, 0x2F, 0x8C, 0xFF));
    private static readonly SolidColorBrush InfoStrokeBrush = FencePalette.FreezeBrush(Color.FromRgb(0x7C, 0xC4, 0xFF));
    private static readonly SolidColorBrush DangerBgBrush = FencePalette.FreezeBrush(Color.FromArgb(0x2B, 0xFF, 0x45, 0x3A));
    private static readonly SolidColorBrush DangerStrokeBrush = FencePalette.FreezeBrush(Color.FromRgb(0xFF, 0x7A, 0x73));

    private static readonly Geometry InfoGeometry = Frozen.ParseGeometry("M 8,1.5 A 6.5,6.5 0 1 1 7.99,1.5 Z M 8,7 L 8,11.2 M 8,4.6 L 8,4.8");
    private static readonly Geometry AlertGeometry = Frozen.ParseGeometry("M 8,1.8 L 14.5,13.2 L 1.5,13.2 Z M 8,6.2 L 8,9.6 M 8,11.4 L 8,11.6");
    private static readonly Geometry QuestionGeometry = Frozen.ParseGeometry("M 8,1.5 A 6.5,6.5 0 1 1 7.99,1.5 Z M 6.2,6.2 C 6.2,5.1 7.0,4.5 8.1,4.5 C 9.1,4.5 9.8,5.1 9.8,6.0 C 9.8,7.0 8.5,7.4 8.0,8.3 L 8.0,9.1 M 8.0,11.2 L 8.0,11.4");

    private ConfirmDialog(
        string message,
        string title,
        bool showCancel,
        string confirmText,
        string cancelText,
        bool isDestructive,
        bool isError,
        Window? owner)
    {
        InitializeComponent();

        Title = title;
        TitleText.Text = title;
        MessageText.Text = message;
        ConfirmButton.Content = confirmText;
        CancelButton.Content = cancelText;
        CancelButton.Visibility = showCancel ? Visibility.Visible : Visibility.Collapsed;
        if (!showCancel)
        {
            ConfirmButton.IsCancel = true;
        }

        if (isDestructive || isError)
        {
            IconBadge.Background = DangerBgBrush;
            IconPath.Stroke = DangerStrokeBrush;
            IconPath.Data = AlertGeometry;
        }
        else if (showCancel)
        {
            IconBadge.Background = InfoBgBrush;
            IconPath.Stroke = InfoStrokeBrush;
            IconPath.Data = QuestionGeometry;
        }
        else
        {
            IconBadge.Background = InfoBgBrush;
            IconPath.Stroke = InfoStrokeBrush;
            IconPath.Data = InfoGeometry;
        }

        if (isDestructive)
        {
            if (TryFindResource("DangerButtonStyle") is Style dangerStyle)
            {
                ConfirmButton.Style = dangerStyle;
            }
            // 破坏性操作：回车默认落在「取消」，必须显式点击/Tab 到危险按钮才会执行
            ConfirmButton.IsDefault = false;
            CancelButton.IsDefault = true;
            Loaded += (_, _) => CancelButton.Focus();
        }

        if (owner != null && owner.IsLoaded && owner.IsVisible)
        {
            Owner = owner;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        else
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Topmost = true;
        }

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (HwndSource.FromHwnd(hwnd)?.CompositionTarget is { } target)
            {
                target.BackgroundColor = Colors.Transparent;
            }
            bool useAcrylic = Motion.EffectiveRenderTier >= 2;
            Win32Interop.ApplyGlassWindowChrome(
                hwnd,
                useAcrylic: useAcrylic,
                acrylicTintAbgr: Win32Interop.MakeAbgrColor(0x0E, 0x16, 0x18, 0x1E),
                isLightTheme: false);
        };
    }

    private void OnHeaderMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed)
        {
            DragMove();
        }
    }

    private void OnCloseChromeClick(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    public static bool Confirm(
        string message,
        string title = "确认",
        Window? owner = null,
        string confirmText = "确定",
        string cancelText = "取消",
        bool isDestructive = false,
        TimeSpan? autoCancelAfter = null)
    {
        var dialog = new ConfirmDialog(
            message,
            title,
            showCancel: true,
            confirmText: confirmText,
            cancelText: cancelText,
            isDestructive: isDestructive,
            isError: false,
            owner: owner);

        // 无人响应时按“取消”处理（例如 AI 发起的确认不能无限期挂起调用方）
        System.Windows.Threading.DispatcherTimer? timer = null;
        if (autoCancelAfter is { } delay)
        {
            timer = new System.Windows.Threading.DispatcherTimer { Interval = delay };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                if (dialog.IsVisible) dialog.DialogResult = false;
            };
            dialog.Loaded += (_, _) => timer.Start();
            dialog.Closed += (_, _) => timer.Stop();
        }

        return dialog.ShowDialog() == true;
    }

    public static void ShowAlert(
        string message,
        string title = "DeskCorral",
        Window? owner = null,
        bool isError = false)
    {
        var dialog = new ConfirmDialog(
            message,
            title,
            showCancel: false,
            confirmText: "确定",
            cancelText: string.Empty,
            isDestructive: false,
            isError: isError,
            owner: owner);
        dialog.ShowDialog();
    }

    private void OnConfirmClick(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
        Close();
    }
}
