using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using DeskCorral.Native;
using DeskCorral.Services;

namespace DeskCorral.Views;

/// <summary>
/// 右键拖动新建围栏时的选框浮层：鼠标完全穿透、不抢焦点；直接以物理像素定位，跨 DPI 显示器无需换算。
/// 右下角显示将要创建的围栏尺寸（DIP）。零着色器、零动画。
/// </summary>
public sealed class DesktopMarqueeOverlayWindow : Window
{
    private static readonly Brush FillBrush = FencePalette.FreezeBrush(Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF));
    private static readonly Brush RimBrush = FencePalette.FreezeBrush(Color.FromArgb(0xA6, 0xFF, 0xFF, 0xFF));
    private static readonly Brush LabelBgBrush = FencePalette.FreezeBrush(Color.FromArgb(0xCC, 0x16, 0x17, 0x1C));
    private static readonly Brush LabelFgBrush = FencePalette.FreezeBrush(Color.FromRgb(0xE8, 0xE8, 0xEC));

    private readonly TextBlock _sizeLabel;
    private IntPtr _hwnd;

    public DesktopMarqueeOverlayWindow()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Focusable = false;
        IsHitTestVisible = false;
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;
        Width = 1;
        Height = 1;
        Left = -32000;
        Top = -32000;

        _sizeLabel = new TextBlock
        {
            FontSize = 11,
            Foreground = LabelFgBrush,
            Typography = { NumeralAlignment = FontNumeralAlignment.Tabular }
        };

        var label = new Border
        {
            Background = LabelBgBrush,
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(6, 2, 6, 3),
            Margin = new Thickness(0, 0, 6, 6),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Child = _sizeLabel
        };

        Content = new Grid
        {
            Children =
            {
                new Border
                {
                    Background = FillBrush,
                    BorderBrush = RimBrush,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(8)
                },
                label
            }
        };

        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            Win32Interop.ApplyClickThroughOverlayStyle(_hwnd);
        };
    }

    /// <summary>按起点/当前点（物理像素）更新选框。</summary>
    public void UpdateRect(PointPx start, PointPx current)
    {
        if (!IsVisible) Show();
        if (_hwnd == IntPtr.Zero) return;

        int x = Math.Min(start.X, current.X);
        int y = Math.Min(start.Y, current.Y);
        int w = Math.Max(2, Math.Abs(start.X - current.X));
        int h = Math.Max(2, Math.Abs(start.Y - current.Y));
        Win32Interop.ApplyWindowBoundsAtomic(_hwnd, x, y, w, h);

        double scale = Win32Interop.GetDpiScaleFromPoint(new Win32Interop.POINT { X = start.X, Y = start.Y });
        int dipW = (int)Math.Round(Math.Max(w / scale, RightDragGeometry.MinWidth));
        int dipH = (int)Math.Round(Math.Max(h / scale, RightDragGeometry.MinHeight));
        _sizeLabel.Text = $"{dipW} × {dipH}";
        _sizeLabel.Parent.SetValue(VisibilityProperty, w > 90 && h > 40 ? Visibility.Visible : Visibility.Collapsed);
    }
}
