using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using DeskCorral.Services;

namespace DeskCorral.Views.Controls;

public partial class FenceClockView : UserControl
{
    private static readonly SolidColorBrush DarkTimeBrush = FencePalette.FreezeBrush("#F5F5F7");
    private static readonly SolidColorBrush LightTimeBrush = FencePalette.FreezeBrush("#1C1C1E");
    private static readonly SolidColorBrush DarkMeridiemBrush = FencePalette.FreezeBrush("#B4B4BC");
    private static readonly SolidColorBrush DarkSecondsBrush = FencePalette.FreezeBrush("#A4A5AF");
    private static readonly SolidColorBrush LightMeridiemBrush = FencePalette.FreezeBrush("#55555C");
    private static readonly SolidColorBrush DarkGregorianBrush = FencePalette.FreezeBrush("#D4D4D8");
    private static readonly SolidColorBrush LightGregorianBrush = FencePalette.FreezeBrush("#3A3A3C");
    private static readonly SolidColorBrush DarkLunarBrush = FencePalette.FreezeBrush("#AEAEB4");
    private static readonly SolidColorBrush LightLunarBrush = FencePalette.FreezeBrush("#636366");
    private static readonly SolidColorBrush DarkLockBrush = FencePalette.FreezeBrush("#A8FFFFFF");
    private static readonly SolidColorBrush LightLockBrush = FencePalette.FreezeBrush("#881C1C1E");

    public event MouseButtonEventHandler? SurfaceMouseLeftButtonDown;
    public event MouseEventHandler? SurfaceMouseMove;
    public event MouseButtonEventHandler? SurfaceMouseLeftButtonUp;
    public event MouseEventHandler? SurfaceLostMouseCapture;
    public event MouseButtonEventHandler? SurfaceMouseRightButtonUp;
    public event RoutedEventHandler? MenuButtonClick;

    public FenceClockView()
    {
        InitializeComponent();
    }

    public void SetTransparentReadabilityShadow(bool enabled)
    {
        Visibility vis = enabled ? Visibility.Visible : Visibility.Collapsed;
        ClockTimeShadowText.Visibility = vis;
        ClockGregorianShadowText.Visibility = vis;
        // 农历与 AM/PM 的投影跟随本体可见性绑定，这里只切透明度
        double shadowOpacity = enabled ? 1.0 : 0.0;
        ClockMeridiemShadowText.Opacity = shadowOpacity;
        ClockSecondsShadowText.Opacity = shadowOpacity;
        ClockLunarShadowText.Opacity = shadowOpacity;
    }

    public void SetLightSurfaceTheme(bool isLight)
    {
        ClockTimeText.Foreground = isLight ? LightTimeBrush : DarkTimeBrush;
        ClockMeridiemText.Foreground = isLight ? LightMeridiemBrush : DarkMeridiemBrush;
        ClockSecondsText.Foreground = isLight ? LightMeridiemBrush : DarkSecondsBrush;
        ClockGregorianText.Foreground = isLight ? LightGregorianBrush : DarkGregorianBrush;
        ClockLunarText.Foreground = isLight ? LightLunarBrush : DarkLunarBrush;
        ClockLockIndicator.Stroke = isLight ? LightLockBrush : DarkLockBrush;
    }

    private void OnSurfaceMouseLeftButtonDown(object sender, MouseButtonEventArgs e) =>
        SurfaceMouseLeftButtonDown?.Invoke(sender, e);

    private void OnSurfaceMouseMove(object sender, MouseEventArgs e) =>
        SurfaceMouseMove?.Invoke(sender, e);

    private void OnSurfaceMouseLeftButtonUp(object sender, MouseButtonEventArgs e) =>
        SurfaceMouseLeftButtonUp?.Invoke(sender, e);

    private void OnSurfaceLostMouseCapture(object sender, MouseEventArgs e) =>
        SurfaceLostMouseCapture?.Invoke(sender, e);

    private void OnSurfaceMouseRightButtonUp(object sender, MouseButtonEventArgs e) =>
        SurfaceMouseRightButtonUp?.Invoke(sender, e);

    private void OnMenuButtonClick(object sender, RoutedEventArgs e) =>
        MenuButtonClick?.Invoke(sender, e);
}
