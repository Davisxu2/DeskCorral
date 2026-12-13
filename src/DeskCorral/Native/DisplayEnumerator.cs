using System.Runtime.InteropServices;
using System.Windows;

namespace DeskCorral.Native;

/// <summary>
/// 一块显示器：物理分辨率、缩放、整屏与可用工作区（DIP，与围栏坐标同一坐标系）。
/// </summary>
public sealed record DisplayInfo(
    int Index,
    bool IsPrimary,
    int PixelWidth,
    int PixelHeight,
    int ScalePercent,
    Rect Bounds,
    Rect WorkArea);

/// <summary>
/// 枚举显示器（零 WinForms 依赖）。坐标沿用全局约定：物理像素 ÷ 主屏缩放，
/// 与 <see cref="Win32Interop.GetAllMonitorWorkAreasDip"/> 及 FenceData.Left/Top 一致。
/// 编号：主屏为 1，其余按从左到右、从上到下。
/// </summary>
public static class DisplayEnumerator
{
    private const uint MONITORINFOF_PRIMARY = 0x1;
    private const int MDT_EFFECTIVE_DPI = 0;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public uint cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdc, IntPtr lprcMonitor, IntPtr data);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);

    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

    public static List<DisplayInfo> GetDisplays()
    {
        double primaryScale = Math.Max(0.5, Win32Interop.GetPrimaryDpiScale());
        var raw = new List<(MONITORINFO Info, int Scale)>();
        try
        {
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (hMonitor, _, _, _) =>
            {
                var info = new MONITORINFO { cbSize = (uint)Marshal.SizeOf<MONITORINFO>() };
                if (GetMonitorInfo(hMonitor, ref info))
                {
                    int scale = (int)Math.Round(primaryScale * 100);
                    try
                    {
                        if (GetDpiForMonitor(hMonitor, MDT_EFFECTIVE_DPI, out uint dpiX, out _) == 0 && dpiX > 0)
                            scale = (int)Math.Round(dpiX / 96.0 * 100);
                    }
                    catch
                    {
                        // shcore 不可用时用主屏缩放
                    }
                    raw.Add((info, scale));
                }
                return true;
            }, IntPtr.Zero);
        }
        catch
        {
            // 枚举失败返回空列表，由调用方提示
        }

        Rect ToDip(RECT r) => new(
            Math.Round(r.Left / primaryScale),
            Math.Round(r.Top / primaryScale),
            Math.Round(Math.Max(1, r.Right - r.Left) / primaryScale),
            Math.Round(Math.Max(1, r.Bottom - r.Top) / primaryScale));

        return raw
            .OrderByDescending(m => (m.Info.dwFlags & MONITORINFOF_PRIMARY) != 0)
            .ThenBy(m => m.Info.rcMonitor.Left)
            .ThenBy(m => m.Info.rcMonitor.Top)
            .Select((m, i) => new DisplayInfo(
                Index: i + 1,
                IsPrimary: (m.Info.dwFlags & MONITORINFOF_PRIMARY) != 0,
                PixelWidth: m.Info.rcMonitor.Right - m.Info.rcMonitor.Left,
                PixelHeight: m.Info.rcMonitor.Bottom - m.Info.rcMonitor.Top,
                ScalePercent: m.Scale,
                Bounds: ToDip(m.Info.rcMonitor),
                WorkArea: ToDip(m.Info.rcWork)))
            .ToList();
    }
}
