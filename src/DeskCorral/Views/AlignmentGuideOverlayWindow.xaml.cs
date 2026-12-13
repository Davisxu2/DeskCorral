using System.Globalization;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using DeskCorral.Native;
using DeskCorral.Services;

namespace DeskCorral.Views;

/// <summary>
/// 轻量级自绘对齐参考线表面：仅重写 OnRender(DrawingContext)，120Hz 拖动期零 Visual Tree 重建、零控件分配。
/// </summary>
public sealed class AlignmentGuideSurface : FrameworkElement
{
    private static readonly SolidColorBrush GuideLineBrush = CreateFrozenBrush(Color.FromArgb(0xF5, 0x5C, 0xB8, 0xFF));
    private static readonly SolidColorBrush GuideHaloBrush = CreateFrozenBrush(Color.FromArgb(0x40, 0x2F, 0x8C, 0xFF));
    private static readonly SolidColorBrush GapLineBrush = CreateFrozenBrush(Color.FromArgb(0xFF, 0x4C, 0xE0, 0x82));
    private static readonly SolidColorBrush GapHaloBrush = CreateFrozenBrush(Color.FromArgb(0x40, 0x30, 0xD1, 0x58));
    private static readonly SolidColorBrush PillBgBrush = CreateFrozenBrush(Color.FromArgb(0xDC, 0x16, 0x18, 0x1F));
    private static readonly SolidColorBrush PillTextBrush = CreateFrozenBrush(Color.FromRgb(0xF5, 0xF6, 0xF8));

    private static readonly Pen GuideHaloPen = CreateFrozenPen(GuideHaloBrush, 5.0);
    private static readonly Pen GuideLinePen = CreateFrozenPen(GuideLineBrush, 1.5, [4, 3]);
    private static readonly Pen GuideTickPen = CreateFrozenPen(GuideLineBrush, 1.5);
    private static readonly Pen GapHaloPen = CreateFrozenPen(GapHaloBrush, 6.0);
    private static readonly Pen GapLinePen = CreateFrozenPen(GapLineBrush, 2.0);
    private static readonly Pen GapTickPen = CreateFrozenPen(GapLineBrush, 1.5);

    private static readonly Pen PillBorderGuidePen = CreateFrozenPen(GuideLineBrush, 1.1);
    private static readonly Pen PillHaloGuidePen = CreateFrozenPen(GuideHaloBrush, 2.5);
    private static readonly Pen PillBorderGapPen = CreateFrozenPen(GapLineBrush, 1.1);
    private static readonly Pen PillHaloGapPen = CreateFrozenPen(GapHaloBrush, 2.5);

    private static readonly Typeface BadgeTypeface = new(
        new FontFamily("Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI"),
        FontStyles.Normal,
        FontWeights.SemiBold,
        FontStretches.Normal);

    private readonly Dictionary<(string Text, int PpdMilli), FormattedText> _badgeTextCache = new();
    private IReadOnlyList<SnapGeometryHelper.AlignmentGuide> _guides = [];
    private double _coordScaleToPhysical = 1.0;
    private double _originXPx;
    private double _originYPx;

    public void Update(
        IReadOnlyList<SnapGeometryHelper.AlignmentGuide> guides,
        double coordScaleToPhysical,
        double originXPx,
        double originYPx)
    {
        _guides = guides;
        _coordScaleToPhysical = coordScaleToPhysical;
        _originXPx = originXPx;
        _originYPx = originYPx;
        InvalidateVisual();
    }

    public void Clear()
    {
        if (_guides.Count == 0) return;
        _guides = [];
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (_guides.Count == 0) return;

        var dpi = VisualTreeHelper.GetDpi(this);
        double invDpiX = dpi.DpiScaleX > 0 ? 1.0 / dpi.DpiScaleX : 1.0;
        double invDpiY = dpi.DpiScaleY > 0 ? 1.0 / dpi.DpiScaleY : 1.0;
        double ppd = dpi.PixelsPerDip > 0 ? dpi.PixelsPerDip : 1.0;

        foreach (var g in _guides)
        {
            double posX = (g.Position * _coordScaleToPhysical - _originXPx) * invDpiX;
            double posY = (g.Position * _coordScaleToPhysical - _originYPx) * invDpiY;
            double startX = (g.Start * _coordScaleToPhysical - _originXPx) * invDpiX;
            double startY = (g.Start * _coordScaleToPhysical - _originYPx) * invDpiY;
            double endX = (g.End * _coordScaleToPhysical - _originXPx) * invDpiX;
            double endY = (g.End * _coordScaleToPhysical - _originYPx) * invDpiY;

            double x1 = g.IsVertical ? posX : startX;
            double y1 = g.IsVertical ? startY : posY;
            double x2 = g.IsVertical ? posX : endX;
            double y2 = g.IsVertical ? endY : posY;

            if (g.IsGapIndicator)
            {
                dc.DrawLine(GapHaloPen, new Point(x1, y1), new Point(x2, y2));
                dc.DrawLine(GapLinePen, new Point(x1, y1), new Point(x2, y2));
                DrawEndTick(dc, g.IsVertical, x1, y1, GapTickPen);
                DrawEndTick(dc, g.IsVertical, x2, y2, GapTickPen);

                if (!string.IsNullOrEmpty(g.Label))
                {
                    double midX = (x1 + x2) * 0.5;
                    double midY = (y1 + y2) * 0.5;
                    double badgeX = g.IsVertical ? posX + 7 : midX - 18;
                    double badgeY = g.IsVertical ? midY - 10 : posY - 24;
                    DrawPillBadge(dc, g.Label, badgeX, badgeY, PillBorderGapPen, PillHaloGapPen, ppd);
                }
            }
            else
            {
                dc.DrawLine(GuideHaloPen, new Point(x1, y1), new Point(x2, y2));
                dc.DrawLine(GuideLinePen, new Point(x1, y1), new Point(x2, y2));
                DrawEndTick(dc, g.IsVertical, x1, y1, GuideTickPen);
                DrawEndTick(dc, g.IsVertical, x2, y2, GuideTickPen);

                if (!string.IsNullOrEmpty(g.Label))
                {
                    double midX = (x1 + x2) * 0.5;
                    double midY = (y1 + y2) * 0.5;
                    double badgeX = g.IsVertical ? posX + 7 : midX - 22;
                    double badgeY = g.IsVertical ? midY - 10 : posY - 22;
                    DrawPillBadge(dc, g.Label, badgeX, badgeY, PillBorderGuidePen, PillHaloGuidePen, ppd);
                }
            }
        }
    }

    private static void DrawEndTick(DrawingContext dc, bool isVerticalLine, double x, double y, Pen pen)
    {
        const double halfTick = 3.5;
        if (isVerticalLine)
        {
            dc.DrawLine(pen, new Point(x - halfTick, y), new Point(x + halfTick, y));
        }
        else
        {
            dc.DrawLine(pen, new Point(x, y - halfTick), new Point(x, y + halfTick));
        }
    }

    private void DrawPillBadge(
        DrawingContext dc,
        string text,
        double x,
        double y,
        Pen borderPen,
        Pen haloPen,
        double pixelsPerDip)
    {
        int ppdMilli = (int)Math.Round(pixelsPerDip * 1000.0);
        var key = (text, ppdMilli);
        if (!_badgeTextCache.TryGetValue(key, out var ft))
        {
            if (_badgeTextCache.Count >= 24)
            {
                _badgeTextCache.Clear();
            }
            ft = new FormattedText(
                text,
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                BadgeTypeface,
                10.5,
                PillTextBrush,
                pixelsPerDip);
            _badgeTextCache[key] = ft;
        }

        double padX = 6.0;
        double padY = 2.0;
        double w = ft.Width + padX * 2;
        double h = ft.Height + padY * 2;
        double left = Math.Max(4.0, x);
        double top = Math.Max(4.0, y);

        var outerRect = new Rect(left - 1.2, top - 1.2, w + 2.4, h + 2.4);
        var innerRect = new Rect(left, top, w, h);

        dc.DrawRoundedRectangle(null, haloPen, outerRect, 7.2, 7.2);
        dc.DrawRoundedRectangle(PillBgBrush, borderPen, innerRect, 6.0, 6.0);
        dc.DrawText(ft, new Point(left + padX, top + padY));
    }

    private static SolidColorBrush CreateFrozenBrush(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    private static Pen CreateFrozenPen(Brush brush, double thickness, double[]? dashes = null)
    {
        var pen = new Pen(brush, thickness)
        {
            StartLineCap = PenLineCap.Flat,
            EndLineCap = PenLineCap.Flat
        };
        if (dashes != null)
        {
            var style = new DashStyle(dashes, 0);
            style.Freeze();
            pen.DashStyle = style;
        }
        pen.Freeze();
        return pen;
    }
}

/// <summary>
/// 全屏透明穿透的智能对齐辅助线层（单控件 OnRender 纯绘制 + 物理像素跨多屏覆盖，隐藏时释放全屏后备表面）。
/// </summary>
public partial class AlignmentGuideOverlayWindow : Window
{
    private IntPtr _hwnd;
    private Win32Interop.RECT _lastVirtualPx;
    private List<SnapGeometryHelper.AlignmentGuide>? _lastRenderedGuides;
    private double _lastCoordScale = -1;

    public AlignmentGuideOverlayWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            Win32Interop.ApplyClickThroughOverlayStyle(_hwnd);
        };
    }

    /// <summary>
    /// 使用默认主屏参考比例显示参考线（兼容缩放会话等既有 DIP 调用方）。
    /// </summary>
    public void ShowGuides(IReadOnlyList<SnapGeometryHelper.AlignmentGuide> guides)
    {
        ShowGuidesScaled(guides, Win32Interop.GetPrimaryDpiScale(), Win32Interop.GetVirtualScreenPhysicalRect());
    }

    /// <summary>
    /// 按给定物理像素比例与虚拟屏幕物理范围绘制参考线，彻底消除混合 DPI 多屏偏移。
    /// 若提供 <paramref name="preferredMonitorPx"/> 且所有辅助线与标尺胶囊均位于该单屏内，
    /// 仅将分层表面限定到该活动显示器，避免多屏 4K 透明后备缓冲在高刷拖动/缩放时浪费带宽。
    /// </summary>
    public void ShowGuidesScaled(
        IReadOnlyList<SnapGeometryHelper.AlignmentGuide> guides,
        double coordScaleToPhysical,
        Win32Interop.RECT virtualScreenPx,
        Win32Interop.RECT? preferredMonitorPx = null)
    {
        if (guides.Count == 0)
        {
            HideGuides();
            return;
        }

        Win32Interop.RECT targetBoundsPx = virtualScreenPx;
        if (preferredMonitorPx is Win32Interop.RECT mon &&
            mon.Right > mon.Left &&
            mon.Bottom > mon.Top &&
            GuidesFitInsideBounds(guides, coordScaleToPhysical, mon))
        {
            targetBoundsPx = mon;
        }

        bool sameBounds = _lastVirtualPx.Left == targetBoundsPx.Left &&
                          _lastVirtualPx.Top == targetBoundsPx.Top &&
                          _lastVirtualPx.Right == targetBoundsPx.Right &&
                          _lastVirtualPx.Bottom == targetBoundsPx.Bottom;

        if (IsVisible &&
            sameBounds &&
            Math.Abs(_lastCoordScale - coordScaleToPhysical) < 0.001 &&
            AreGuidesUnchanged(guides))
        {
            return;
        }

        bool wasVisible = IsVisible;
        if (!wasVisible)
        {
            Show();
        }

        if (!wasVisible || !sameBounds)
        {
            EnsureCoversVirtualScreenPhysical(targetBoundsPx);
        }

        _lastRenderedGuides ??= new List<SnapGeometryHelper.AlignmentGuide>(guides.Count);
        _lastRenderedGuides.Clear();
        for (int i = 0; i < guides.Count; i++)
        {
            _lastRenderedGuides.Add(guides[i]);
        }
        _lastCoordScale = coordScaleToPhysical;
        _lastVirtualPx = targetBoundsPx;

        GuideSurface.Update(_lastRenderedGuides, coordScaleToPhysical, targetBoundsPx.Left, targetBoundsPx.Top);
    }

    private static bool GuidesFitInsideBounds(
        IReadOnlyList<SnapGeometryHelper.AlignmentGuide> guides,
        double scale,
        Win32Interop.RECT boundsPx)
    {
        // 预留 96 物理像素边缘空间给胶囊标签与柔光外环，避免靠边裁切
        const double badgeMarginPx = 96.0;
        double minX = boundsPx.Left + 2.0;
        double maxX = boundsPx.Right - badgeMarginPx;
        double minY = boundsPx.Top + 32.0;
        double maxY = boundsPx.Bottom - 24.0;
        if (maxX <= minX || maxY <= minY)
            return false;

        for (int i = 0; i < guides.Count; i++)
        {
            var g = guides[i];
            if (g.IsVertical)
            {
                double x = g.Position * scale;
                double y1 = g.Start * scale;
                double y2 = g.End * scale;
                if (x < minX || x > maxX || y1 < boundsPx.Top || y2 > boundsPx.Bottom)
                    return false;
            }
            else
            {
                double y = g.Position * scale;
                double x1 = g.Start * scale;
                double x2 = g.End * scale;
                if (y < minY || y > maxY || x1 < boundsPx.Left || x2 > boundsPx.Right)
                    return false;
            }
        }

        return true;
    }

    private bool AreGuidesUnchanged(IReadOnlyList<SnapGeometryHelper.AlignmentGuide> incoming)
    {
        if (_lastRenderedGuides == null || _lastRenderedGuides.Count != incoming.Count)
            return false;

        for (int i = 0; i < incoming.Count; i++)
        {
            var a = _lastRenderedGuides[i];
            var b = incoming[i];
            if (a.IsVertical != b.IsVertical ||
                a.IsGapIndicator != b.IsGapIndicator ||
                !string.Equals(a.Label, b.Label, StringComparison.Ordinal) ||
                Math.Abs(a.Position - b.Position) > 0.5 ||
                Math.Abs(a.Start - b.Start) > 0.5 ||
                Math.Abs(a.End - b.End) > 0.5)
            {
                return false;
            }
        }
        return true;
    }

    public void HideGuides()
    {
        _lastRenderedGuides = null;
        _lastCoordScale = -1;
        _lastVirtualPx = default;
        GuideSurface.Clear();

        if (IsVisible)
        {
            Hide();
        }

        // 隐藏时将透明分层窗口收缩到 1x1，避免 4K / 多屏透明表面常驻数十 MB 显存与内存
        if (_hwnd != IntPtr.Zero)
        {
            Win32Interop.ApplyWindowBoundsAtomic(_hwnd, 0, 0, 1, 1);
        }
        if (ActualWidth > 2 || ActualHeight > 2 || Width > 2 || Height > 2)
        {
            Width = 1;
            Height = 1;
        }
    }

    private void EnsureCoversVirtualScreenPhysical(Win32Interop.RECT virtualPx)
    {
        int w = Math.Max(1, virtualPx.Right - virtualPx.Left);
        int h = Math.Max(1, virtualPx.Bottom - virtualPx.Top);

        if (_hwnd != IntPtr.Zero)
        {
            Win32Interop.ApplyWindowBoundsAtomic(_hwnd, virtualPx.Left, virtualPx.Top, w, h);
        }
        else
        {
            Left = SystemParameters.VirtualScreenLeft;
            Top = SystemParameters.VirtualScreenTop;
            Width = SystemParameters.VirtualScreenWidth;
            Height = SystemParameters.VirtualScreenHeight;
        }
    }
}
