using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace DeskCorral.Native;

/// <summary>
/// 集中封装 Win32 P/Invoke：桌面层级固定、防 Win+D 最小化、Win11 亚克力/圆角、Shell 属性框等。
/// 所有底层 Windows API 都在此文件集中维护。
/// </summary>
public static class Win32Interop
{
    public const int GWL_STYLE = -16;
    public const int GWL_EXSTYLE = -20;
    public const int WS_CAPTION = 0x00C00000;
    public const int WS_EX_TRANSPARENT = 0x00000020;
    public const int WS_EX_TOOLWINDOW = 0x00000080;
    public const int WS_EX_APPWINDOW = 0x00040000;
    public const int WS_EX_NOACTIVATE = 0x08000000;

    public const int WM_WINDOWPOSCHANGING = 0x0046;
    public const int WM_SYSCOMMAND = 0x0112;
    public const int WM_SIZING = 0x0214;
    public const int WM_ENTERSIZEMOVE = 0x0231;
    public const int WM_EXITSIZEMOVE = 0x0232;
    public const int WM_DPICHANGED = 0x02E0;
    public const int SC_MINIMIZE = 0xF020;
    public const int SC_MAXIMIZE = 0xF030;

    public const int WMSZ_LEFT = 1;
    public const int WMSZ_RIGHT = 2;
    public const int WMSZ_TOP = 3;
    public const int WMSZ_TOPLEFT = 4;
    public const int WMSZ_TOPRIGHT = 5;
    public const int WMSZ_BOTTOM = 6;
    public const int WMSZ_BOTTOMLEFT = 7;
    public const int WMSZ_BOTTOMRIGHT = 8;

    public const uint SWP_NOSIZE = 0x0001;
    public const uint SWP_NOMOVE = 0x0002;
    public const uint SWP_NOZORDER = 0x0004;
    public const uint SWP_NOACTIVATE = 0x0010;
    public const uint SWP_FRAMECHANGED = 0x0020;
    public const uint SWP_NOOWNERZORDER = 0x0200;

    public static readonly IntPtr HWND_TOP = IntPtr.Zero;
    public static readonly IntPtr HWND_BOTTOM = new(1);
    public static readonly IntPtr HWND_TOPMOST = new(-1);
    public static readonly IntPtr HWND_NOTOPMOST = new(-2);

    // DWM 常量 (Windows 11)
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWA_BORDER_COLOR = 34;
    private const int DWMWA_SYSTEMBACKDROP_TYPE = 38;

    private const int DWMWCP_ROUND = 2;
    private const int DWMSBT_NONE = 1;
    private const int DWMSBT_TRANSIENTWINDOW = 3; // Acrylic 亚克力磨砂
    private const int DWMWA_COLOR_NONE = unchecked((int)0xFFFFFFFE);

    // SetWindowCompositionAttribute (用于跨焦点稳定的 DWM 高斯模糊 / 亚克力毛玻璃)
    private const int WCA_ACCENT_POLICY = 19;
    private const int ACCENT_DISABLED = 0;
    private const int ACCENT_ENABLE_BLURBEHIND = 3;
    private const int ACCENT_ENABLE_ACRYLICBLURBEHIND = 4;
    private const int ACCENT_FLAG_ALLOW_GRADIENT = 2;

    public static uint MakeAbgrColor(byte alpha, byte r, byte g, byte b) =>
        ((uint)alpha << 24) | ((uint)b << 16) | ((uint)g << 8) | r;

    public enum FenceVisualBackdrop
    {
        Transparent,
        Acrylic,
        GaussianBlur,
        Solid
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WINDOWCOMPOSITIONATTRIBDATA
    {
        public int Attribute;
        public IntPtr Data;
        public int SizeOfData;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct WINDOWPOS
    {
        public IntPtr hwnd;
        public IntPtr hwndInsertAfter;
        public int x;
        public int y;
        public int cx;
        public int cy;
        public uint flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFO
    {
        public uint cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFOEX
    {
        public uint cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szDevice;
    }

    [StructLayout(LayoutKind.Explicit, Size = 220, CharSet = CharSet.Unicode)]
    private struct DEVMODEW
    {
        [FieldOffset(68)]
        public ushort dmSize;
        [FieldOffset(184)]
        public uint dmDisplayFrequency;
    }

    private const uint MONITOR_DEFAULTTONEAREST = 0x00000002;
    private const int ENUM_CURRENT_SETTINGS = -1;

    private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdcMonitor, ref RECT lprcMonitor, IntPtr dwData);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetMonitorInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfoEx(IntPtr hMonitor, ref MONITORINFOEX lpmi);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplaySettings(string? lpszDeviceName, int iModeNum, ref DEVMODEW lpDevMode);

    [DllImport("user32.dll")]
    internal static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool ScreenToClient(IntPtr hWnd, ref POINT lpPoint);

    [StructLayout(LayoutKind.Sequential)]
    private struct MARGINS
    {
        public int Left;
        public int Right;
        public int Top;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHELLEXECUTEINFO
    {
        public int cbSize;
        public uint fMask;
        public IntPtr hwnd;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpVerb;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpFile;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpParameters;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpDirectory;
        public int nShow;
        public IntPtr hInstApp;
        public IntPtr lpIDList;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpClass;
        public IntPtr hkeyClass;
        public uint dwHotKey;
        public IntPtr hIcon;
        public IntPtr hProcess;
    }

    private const uint SEE_MASK_INVOKEIDLIST = 0x0000000C;
    private const int SW_SHOW = 5;

    [DllImport("user32.dll", SetLastError = true)]
    public static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsZoomed(IntPtr hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetWindowPos(
        IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr BeginDeferWindowPos(int nNumWindows);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr DeferWindowPos(
        IntPtr hWinPosInfo, IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EndDeferWindowPos(IntPtr hWinPosInfo);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern uint RegisterWindowMessage(string lpString);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint ExtractIconEx(
        string lpszFile, int nIconIndex, IntPtr[]? phiconLarge, IntPtr[]? phiconSmall, uint nIcons);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProcessWorkingSetSizeEx(
        IntPtr hProcess, IntPtr dwMinimumWorkingSetSize, IntPtr dwMaximumWorkingSetSize, uint flags);

    public readonly record struct WindowBoundsOp(IntPtr Hwnd, int X, int Y, int Width, int Height);

    [DllImport("user32.dll")]
    public static extern IntPtr WindowFromPoint(POINT point);

    [DllImport("user32.dll")]
    public static extern IntPtr GetParent(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, [Out] char[] lpClassName, int nMaxCount);

    [ThreadStatic]
    private static char[]? t_classNameBuffer;

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    public static extern uint GetDoubleClickTime();

    [DllImport("user32.dll")]
    public static extern int GetSystemMetrics(int nIndex);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForSystem();

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(IntPtr hWnd, ref MARGINS pMarInset);

    [DllImport("user32.dll")]
    private static extern int SetWindowCompositionAttribute(IntPtr hwnd, ref WINDOWCOMPOSITIONATTRIBDATA data);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShellExecuteEx(ref SHELLEXECUTEINFO lpExecInfo);

    public const int SM_CXDOUBLECLK = 36;
    public const int SM_CYDOUBLECLK = 37;
    public const int SM_XVIRTUALSCREEN = 76;
    public const int SM_YVIRTUALSCREEN = 77;
    public const int SM_CXVIRTUALSCREEN = 78;
    public const int SM_CYVIRTUALSCREEN = 79;

    public static RECT GetVirtualScreenPhysicalRect()
    {
        int x = GetSystemMetrics(SM_XVIRTUALSCREEN);
        int y = GetSystemMetrics(SM_YVIRTUALSCREEN);
        int w = Math.Max(1, GetSystemMetrics(SM_CXVIRTUALSCREEN));
        int h = Math.Max(1, GetSystemMetrics(SM_CYVIRTUALSCREEN));
        return new RECT { Left = x, Top = y, Right = x + w, Bottom = y + h };
    }

    public static double GetPrimaryDpiScale()
    {
        try
        {
            uint dpi = GetDpiForSystem();
            return dpi > 0 ? dpi / 96.0 : 1.0;
        }
        catch
        {
            return 1.0;
        }
    }

    /// <summary>
    /// 设置工具窗口样式：从任务栏和 Alt+Tab 列表中隐藏。
    /// </summary>
    public static void ApplyToolWindowStyle(IntPtr hwnd)
    {
        int exStyle = GetWindowLong(hwnd, GWL_EXSTYLE);
        exStyle = (exStyle | WS_EX_TOOLWINDOW) & ~WS_EX_APPWINDOW;
        SetWindowLong(hwnd, GWL_EXSTYLE, exStyle);
        SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0,
            SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
    }

    /// <summary>
    /// 设置全屏参考线覆盖层样式：鼠标完全穿透、不抢占焦点、不显示在任务栏和 Alt+Tab。
    /// </summary>
    public static void ApplyClickThroughOverlayStyle(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        int exStyle = GetWindowLong(hwnd, GWL_EXSTYLE);
        exStyle = (exStyle | WS_EX_TOOLWINDOW | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE) & ~WS_EX_APPWINDOW;
        SetWindowLong(hwnd, GWL_EXSTYLE, exStyle);
        SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0,
            SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
    }

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll")]
    private static extern short GetKeyState(int nVirtKey);

    /// <summary>
    /// 查询指定虚拟键当前是否处于物理按下状态（用于桌面小猫长按键防误释放与卡键自愈）。
    /// </summary>
    public static bool IsVirtualKeyPressed(ushort vKey) => (GetAsyncKeyState(vKey) & 0x8000) != 0;

    /// <summary>
    /// 查询指定切换键（如 Caps Lock）当前是否处于锁定开启状态。
    /// </summary>
    public static bool IsKeyToggled(ushort vKey) => (GetKeyState(vKey) & 0x0001) != 0;

    /// <summary>
    /// 设置桌面小猫悬浮窗样式：不进任务栏/Alt+Tab、不抢占焦点，并按需开关鼠标穿透。
    /// </summary>
    public static void ApplyPetWindowStyle(IntPtr hwnd, bool clickThrough)
    {
        if (hwnd == IntPtr.Zero) return;
        int exStyle = GetWindowLong(hwnd, GWL_EXSTYLE);
        exStyle = (exStyle | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE) & ~WS_EX_APPWINDOW;
        if (clickThrough)
            exStyle |= WS_EX_TRANSPARENT;
        else
            exStyle &= ~WS_EX_TRANSPARENT;

        SetWindowLong(hwnd, GWL_EXSTYLE, exStyle);
        SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0,
            SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
    }

    /// <summary>
    /// 切换桌面小猫窗口层级：置顶悬浮 或 贴附桌面层。
    /// </summary>
    public static void ApplyPetZOrder(IntPtr hwnd, bool alwaysOnTop)
    {
        if (hwnd == IntPtr.Zero) return;
        if (alwaysOnTop)
        {
            SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        }
        else
        {
            SetWindowPos(hwnd, HWND_NOTOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
            SetWindowPos(hwnd, HWND_BOTTOM, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        }
    }

    /// <summary>
    /// 当用户按下 Win+D 或点击桌面时，桌面壳层(WorkerW/Progman)会被提到前台；
    /// 将围栏重新浮到桌面壳层之上（同时位于非置顶层，任何普通窗口打开都会自然盖住围栏）。
    /// </summary>
    public static void RaiseAboveDesktopShell(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        SetWindowPos(hwnd, HWND_TOP, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
    }

    /// <summary>
    /// 为桌面围栏精确切换底层视觉材质：纯透明、Win11 亚克力毛玻璃、DWM 高斯模糊或纯色半透明。
    /// </summary>
    public static void ApplyFenceBackdrop(IntPtr hwnd, FenceVisualBackdrop backdrop)
    {
        ApplyFenceBackdrop(hwnd, backdrop, isLightTheme: false, acrylicTintAbgr: MakeAbgrColor(0x04, 0x16, 0x1A, 0x22));
    }

    /// <summary>
    /// 一次性初始化围栏窗口的静态 DWM 外框属性（圆角、去双层描边、扩展玻璃帧、关闭焦点敏感 SystemBackdrop）。
    /// 后续材质/主题切换只需调用 <see cref="UpdateFenceBackdropAccent"/>，避免重复触发 DWM 框架重建。
    /// </summary>
    public static void InitializeFenceDwmFrame(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;

        try
        {
            int corner = DWMWCP_ROUND;
            DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));

            // 统一隐藏 DWM 原生外框描边，完全交由 WPF RootBorder 绘制单层 1px 高光描边，避免双层描边与圆角叠影
            int borderColor = DWMWA_COLOR_NONE;
            DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, ref borderColor, sizeof(int));

            // 扩展玻璃帧以支持透明与 DWM 实时背景模糊
            var margins = new MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
            DwmExtendFrameIntoClientArea(hwnd, ref margins);

            // 关闭焦点敏感的 Win11 SystemBackdrop，统一交由 WCA AccentPolicy 驱动跨焦点常驻模糊
            int dwmBackdrop = DWMSBT_NONE;
            DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref dwmBackdrop, sizeof(int));
        }
        catch
        {
            // 低版本 Windows 静默忽略 DWM 扩展属性
        }
    }

    /// <summary>
    /// 增量更新围栏窗口的 DWM 模糊策略（仅在浅/深模式实际变更时更新 ImmersiveDarkMode，避免冗余 DWM 同步调用）。
    /// </summary>
    /// <param name="useDwmGradientTint">
    /// true：带 ACCENT_FLAG_ALLOW_GRADIENT，由 DWM 叠加 <paramref name="acrylicTintAbgr"/>。
    /// 实测新版 Win11 会忽略其 Alpha、近乎不透明地铺满该色（浅色主题 ≈ 85% 白），只适合设置窗/弹窗这类实底面板。
    /// false：不带该标志，DWM 只给模糊 + 极轻雾面，颜色与浓度全部交给 WPF 背景画刷（围栏的“背景不透明度”才真正生效）。
    /// </param>
    public static void UpdateFenceBackdropAccent(
        IntPtr hwnd,
        FenceVisualBackdrop backdrop,
        bool updateDarkMode,
        bool isLightTheme,
        uint acrylicTintAbgr,
        bool useDwmGradientTint = true)
    {
        if (hwnd == IntPtr.Zero) return;

        try
        {
            if (updateDarkMode)
            {
                int dark = isLightTheme ? 0 : 1;
                DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
            }

            switch (backdrop)
            {
                case FenceVisualBackdrop.Acrylic:
                {
                    uint safeTint = (acrylicTintAbgr & 0xFF000000u) == 0
                        ? (acrylicTintAbgr | 0x04000000u)
                        : acrylicTintAbgr;
                    SetAccentPolicy(
                        hwnd,
                        ACCENT_ENABLE_ACRYLICBLURBEHIND,
                        useDwmGradientTint ? ACCENT_FLAG_ALLOW_GRADIENT : 0,
                        unchecked((int)safeTint));
                    break;
                }
                case FenceVisualBackdrop.GaussianBlur:
                {
                    SetAccentPolicy(hwnd, ACCENT_ENABLE_BLURBEHIND, accentFlags: 0, gradientColor: 0);
                    break;
                }
                default: // Transparent / Solid
                {
                    SetAccentPolicy(hwnd, ACCENT_DISABLED, accentFlags: 0, gradientColor: 0);
                    break;
                }
            }
        }
        catch
        {
            // 低版本 Windows 静默忽略 DWM 扩展属性
        }
    }

    /// <summary>
    /// 为桌面围栏精确切换底层视觉材质并同步浅/深主题属性（一次性完成帧初始化与模糊策略应用）。
    /// Acrylic 模式采用 ACCENT_ENABLE_ACRYLICBLURBEHIND，解决 Win11 SystemBackdrop 失焦后退化为纯色块、毛玻璃消失的问题。
    /// </summary>
    public static void ApplyFenceBackdrop(IntPtr hwnd, FenceVisualBackdrop backdrop, bool isLightTheme, uint acrylicTintAbgr)
    {
        if (hwnd == IntPtr.Zero) return;
        InitializeFenceDwmFrame(hwnd);
        UpdateFenceBackdropAccent(hwnd, backdrop, updateDarkMode: true, isLightTheme, acrylicTintAbgr);
    }

    public static readonly int WindowPosInsertAfterOffset =
        (int)Marshal.OffsetOf<WINDOWPOS>(nameof(WINDOWPOS.hwndInsertAfter));
    public static readonly int WindowPosFlagsOffset =
        (int)Marshal.OffsetOf<WINDOWPOS>(nameof(WINDOWPOS.flags));

    public static RECT ReadRect(IntPtr ptr) => new()
    {
        Left = Marshal.ReadInt32(ptr, 0),
        Top = Marshal.ReadInt32(ptr, 4),
        Right = Marshal.ReadInt32(ptr, 8),
        Bottom = Marshal.ReadInt32(ptr, 12)
    };

    public static void WriteRect(IntPtr ptr, in RECT rect)
    {
        Marshal.WriteInt32(ptr, 0, rect.Left);
        Marshal.WriteInt32(ptr, 4, rect.Top);
        Marshal.WriteInt32(ptr, 8, rect.Right);
        Marshal.WriteInt32(ptr, 12, rect.Bottom);
    }

    [ThreadStatic]
    private static int[]? t_accentPolicyPinnedBuffer;

    private static void SetAccentPolicy(IntPtr hwnd, int accentState, int accentFlags, int gradientColor)
    {
        // 复用线程局部 POH 固定缓冲区（16 字节），彻底消除每次模糊/运动降级切换时的 AllocHGlobal/StructureToPtr/FreeHGlobal
        int[] buf = t_accentPolicyPinnedBuffer ??= GC.AllocateArray<int>(4, pinned: true);
        buf[0] = accentState;
        buf[1] = accentFlags;
        buf[2] = gradientColor;
        buf[3] = 0;

        var data = new WINDOWCOMPOSITIONATTRIBDATA
        {
            Attribute = WCA_ACCENT_POLICY,
            Data = Marshal.UnsafeAddrOfPinnedArrayElement(buf, 0),
            SizeOfData = sizeof(int) * 4
        };
        _ = SetWindowCompositionAttribute(hwnd, ref data);
    }

    /// <summary>
    /// 为无边框设置中心、全局快搜及对话框应用跨焦点常驻的 macOS 风格磨砂玻璃窗框（DWM 8px 圆角 + 去原生双描边 + WCA Acrylic/Blur）。
    /// 当渲染层不支持硬件加速或调用方关闭亚克力时自动退化为轻量高斯模糊，确保零闪烁与低 GPU 开销。
    /// </summary>
    public static void ApplyGlassWindowChrome(
        IntPtr hwnd,
        bool useAcrylic = true,
        uint acrylicTintAbgr = 0x0816181D,
        bool isLightTheme = false)
    {
        if (hwnd == IntPtr.Zero) return;

        InitializeFenceDwmFrame(hwnd);
        var backdrop = useAcrylic ? FenceVisualBackdrop.Acrylic : FenceVisualBackdrop.GaussianBlur;
        UpdateFenceBackdropAccent(hwnd, backdrop, updateDarkMode: true, isLightTheme, acrylicTintAbgr);
    }

    private static ReadOnlySpan<char> GetWindowClassNameSpan(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return ReadOnlySpan<char>.Empty;
        var buf = t_classNameBuffer ??= new char[256];
        int len = GetClassName(hwnd, buf, buf.Length);
        return len > 0 ? buf.AsSpan(0, len) : ReadOnlySpan<char>.Empty;
    }

    /// <summary>
    /// 判断指定窗口句柄是否属于 Windows 桌面壳层（Progman / WorkerW / SHELLDLL_DefView / SysListView32）。
    /// 全程复用线程局部缓冲区，避免每次全局点击或切窗产生堆分配。
    /// </summary>
    public static bool IsDesktopShellWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return false;
        var cls = GetWindowClassNameSpan(hwnd);
        if (cls.SequenceEqual("Progman") ||
            cls.SequenceEqual("WorkerW") ||
            cls.SequenceEqual("SHELLDLL_DefView"))
            return true;

        if (cls.SequenceEqual("SysListView32"))
        {
            IntPtr parent = GetParent(hwnd);
            if (parent != IntPtr.Zero && GetWindowClassNameSpan(parent).SequenceEqual("SHELLDLL_DefView"))
                return true;
        }

        return false;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    /// <summary>
    /// 判断目标围栏所在显示器当前是否被外部全屏独占应用/游戏/PPT 放映覆盖，用于贴边条自动静默退避。
    /// </summary>
    public static bool IsFullscreenAppCoveringMonitor(IntPtr ownHwnd)
    {
        if (ownHwnd == IntPtr.Zero) return false;
        IntPtr fg = GetForegroundWindow();
        if (fg == IntPtr.Zero || fg == ownHwnd || IsWindowOwnedByCurrentProcess(fg) || IsDesktopShellWindow(fg))
            return false;

        var cls = GetWindowClassNameSpan(fg);
        if (cls.SequenceEqual("Shell_TrayWnd") || cls.SequenceEqual("Shell_SecondaryTrayWnd"))
            return false;

        if (!GetWindowRect(fg, out var fgRect))
            return false;

        var mon = GetMonitorPhysicalRect(ownHwnd);
        bool coversEntireMonitor =
            fgRect.Left <= mon.Left &&
            fgRect.Top <= mon.Top &&
            fgRect.Right >= mon.Right &&
            fgRect.Bottom >= mon.Bottom;
        if (!coversEntireMonitor)
            return false;

        // 最大化窗口不是全屏：无任务栏的副屏或自动隐藏任务栏时，最大化的微信 / VS Code / Electron 等
        // 无标准标题栏窗口同样铺满整屏，但贴边抽屉必须仍可触达。浏览器 F11、游戏与 PPT 放映均非最大化态。
        if (IsZoomed(fg))
            return false;

        int style = GetWindowLong(fg, GWL_STYLE);
        bool hasCaption = (style & WS_CAPTION) == WS_CAPTION;
        if (!hasCaption)
            return true;

        // 若窗口有标题栏但仍比工作区大（跨越任务栏铺满物理整屏），仍视作全屏覆盖
        var work = GetMonitorWorkAreaPhysical(ownHwnd);
        return mon.Bottom > work.Bottom && fgRect.Bottom >= mon.Bottom;
    }

    /// <summary>
    /// 查找 Windows 原生桌面图标列表控件 (SysListView32)，兼容 Win10 与 Win11 24H2/26H2。
    /// </summary>
    public static IntPtr FindDesktopIconsListView() =>
        DesktopIconRestoreHelper.FindDesktopIconsListView();

    /// <summary>
    /// 检查 Windows 原生桌面图标当前是否可见。
    /// </summary>
    public static bool AreDesktopIconsVisible() =>
        DesktopIconRestoreHelper.AreDesktopIconsVisible();

    /// <summary>
    /// 隐藏或显示 Windows 原生桌面图标（仅切换窗口可见性，不修改注册表，退出时可无损恢复）。
    /// </summary>
    public static bool SetDesktopIconsVisible(bool visible) =>
        DesktopIconRestoreHelper.SetDesktopIconsVisible(visible);

    /// <summary>
    /// 使用系统默认方式打开文件、文件夹或网址。
    /// </summary>
    public static void OpenWithShell(string targetPath)
    {
        if (string.IsNullOrWhiteSpace(targetPath)) return;
        Process.Start(new ProcessStartInfo(targetPath) { UseShellExecute = true });
    }

    /// <summary>
    /// 在资源管理器中定位并选中目标文件或文件夹。
    /// </summary>
    public static void RevealInExplorer(string targetPath)
    {
        if (string.IsNullOrWhiteSpace(targetPath)) return;
        Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{targetPath}\"") { UseShellExecute = true });
    }

    /// <summary>
    /// 弹出 Windows 原生文件/文件夹“属性”对话框。
    /// </summary>
    public static void ShowPropertiesDialog(string targetPath)
    {
        if (string.IsNullOrWhiteSpace(targetPath)) return;
        var info = new SHELLEXECUTEINFO
        {
            cbSize = Marshal.SizeOf<SHELLEXECUTEINFO>(),
            lpVerb = "properties",
            lpFile = targetPath,
            nShow = SW_SHOW,
            fMask = SEE_MASK_INVOKEIDLIST
        };
        ShellExecuteEx(ref info);
    }

    /// <summary>
    /// 原子级单次 SetWindowPos 移动并缩放窗口（相比分别设 Left/Top/Width/Height 减少 4 倍 DWM 重绘与布局抖动）。
    /// </summary>
    public static void ApplyWindowBoundsAtomic(IntPtr hwnd, int x, int y, int width, int height)
    {
        if (hwnd == IntPtr.Zero) return;
        SetWindowPos(hwnd, IntPtr.Zero, x, y, Math.Max(1, width), Math.Max(1, height),
            SWP_NOZORDER | SWP_NOACTIVATE | SWP_NOOWNERZORDER);
    }

    /// <summary>
    /// 原子级单次移动窗口位置（拖动围栏时零撕裂、零二次布局）。
    /// </summary>
    public static void MoveWindowAtomic(IntPtr hwnd, int x, int y)
    {
        if (hwnd == IntPtr.Zero) return;
        SetWindowPos(hwnd, IntPtr.Zero, x, y, 0, 0,
            SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_NOOWNERZORDER);
    }

    /// <summary>
    /// 使用 BeginDeferWindowPos / EndDeferWindowPos 在同一 DWM 垂直同步帧内原子更新多个围栏窗口，
    /// 让自动排布与 2D 联动缩放彻底消除交错掉帧感。
    /// </summary>
    public static void ApplyWindowBoundsBatch(ReadOnlySpan<WindowBoundsOp> ops)
    {
        if (ops.IsEmpty) return;
        if (ops.Length == 1)
        {
            var o = ops[0];
            ApplyWindowBoundsAtomic(o.Hwnd, o.X, o.Y, o.Width, o.Height);
            return;
        }

        IntPtr hdwp = BeginDeferWindowPos(ops.Length);
        if (hdwp == IntPtr.Zero)
        {
            foreach (var o in ops)
                ApplyWindowBoundsAtomic(o.Hwnd, o.X, o.Y, o.Width, o.Height);
            return;
        }

        const uint flags = SWP_NOZORDER | SWP_NOACTIVATE | SWP_NOOWNERZORDER;
        for (int i = 0; i < ops.Length; i++)
        {
            var o = ops[i];
            if (o.Hwnd == IntPtr.Zero) continue;
            hdwp = DeferWindowPos(hdwp, o.Hwnd, IntPtr.Zero, o.X, o.Y, Math.Max(1, o.Width), Math.Max(1, o.Height), flags);
            if (hdwp == IntPtr.Zero)
            {
                for (int j = i; j < ops.Length; j++)
                {
                    var rem = ops[j];
                    ApplyWindowBoundsAtomic(rem.Hwnd, rem.X, rem.Y, rem.Width, rem.Height);
                }
                return;
            }
        }

        EndDeferWindowPos(hdwp);
    }

    /// <summary>
    /// 直接从可执行文件内嵌资源提取应用图标 HICON（零 System.Drawing / GDI+ 依赖）。
    /// 调用方负责在销毁时调用 DestroyIcon。
    /// </summary>
    public static IntPtr LoadEmbeddedAppIcon()
    {
        string? exePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exePath)) return IntPtr.Zero;

        var smallIcons = new IntPtr[1];
        uint extracted = ExtractIconEx(exePath, 0, null, smallIcons, 1);
        if (extracted > 0 && smallIcons[0] != IntPtr.Zero)
            return smallIcons[0];

        var largeIcons = new IntPtr[1];
        extracted = ExtractIconEx(exePath, 0, largeIcons, null, 1);
        return extracted > 0 ? largeIcons[0] : IntPtr.Zero;
    }

    /// <summary>
    /// 温和裁剪进程空闲工作集，释放启动期与设置窗关闭后的瞬时缓冲页。
    /// </summary>
    public static void TrimProcessWorkingSet()
    {
        try
        {
            SetProcessWorkingSetSizeEx(GetCurrentProcess(), new IntPtr(-1), new IntPtr(-1), 0);
        }
        catch
        {
            // 权限受限时静默忽略
        }
    }

    /// <summary>
    /// 判断指定窗口句柄是否属于当前 DeskCorral 进程。
    /// </summary>
    public static bool IsWindowOwnedByCurrentProcess(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return false;
        _ = GetWindowThreadProcessId(hwnd, out uint pid);
        return pid != 0 && pid == (uint)Environment.ProcessId;
    }

    /// <summary>
    /// 临时将窗口提升到最前（Peek 模式）或取消置顶并沉回桌面底层。
    /// </summary>
    public static void SetWindowPeekTopmost(IntPtr hwnd, bool topmost)
    {
        if (hwnd == IntPtr.Zero) return;
        if (topmost)
        {
            SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0,
                SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        }
        else
        {
            SetWindowPos(hwnd, HWND_NOTOPMOST, 0, 0, 0, 0,
                SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
            SetWindowPos(hwnd, HWND_BOTTOM, 0, 0, 0, 0,
                SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        }
    }

    /// <summary>
    /// 枚举当前所有显示器的可用工作区（自动换算为 WPF DIP 逻辑坐标，零 WinForms 依赖）。
    /// </summary>
    public static List<System.Windows.Rect> GetAllMonitorWorkAreasDip()
    {
        var result = new List<System.Windows.Rect>();
        double scale = Math.Max(0.5, GetPrimaryDpiScale());

        try
        {
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMonitor, IntPtr _, ref RECT _, IntPtr _) =>
            {
                var info = new MONITORINFO { cbSize = (uint)Marshal.SizeOf<MONITORINFO>() };
                if (GetMonitorInfo(hMonitor, ref info))
                {
                    double left = info.rcWork.Left / scale;
                    double top = info.rcWork.Top / scale;
                    double width = Math.Max(1, (info.rcWork.Right - info.rcWork.Left) / scale);
                    double height = Math.Max(1, (info.rcWork.Bottom - info.rcWork.Top) / scale);
                    result.Add(new System.Windows.Rect(left, top, width, height));
                }
                return true;
            }, IntPtr.Zero);
        }
        catch
        {
            // 枚举异常时回退主屏工作区
        }

        if (result.Count == 0)
        {
            result.Add(System.Windows.SystemParameters.WorkArea);
        }

        return result;
    }

    /// <summary>
    /// 获取目标窗口所在显示器的物理像素边界，用于将分层辅助线表面限定在单屏范围以降低高刷重绘带宽。
    /// </summary>
    public static RECT GetMonitorPhysicalRect(IntPtr hwnd)
    {
        try
        {
            if (hwnd != IntPtr.Zero)
            {
                IntPtr monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
                if (monitor != IntPtr.Zero)
                {
                    var info = new MONITORINFO { cbSize = (uint)Marshal.SizeOf<MONITORINFO>() };
                    if (GetMonitorInfo(monitor, ref info))
                    {
                        return info.rcMonitor;
                    }
                }
            }
        }
        catch
        {
            // 异常时安全回退虚拟屏范围
        }

        return GetVirtualScreenPhysicalRect();
    }

    /// <summary>
    /// 获取物理坐标点所在显示器的物理像素边界。
    /// </summary>
    public static RECT GetMonitorPhysicalRectFromPoint(POINT pt)
    {
        try
        {
            IntPtr monitor = MonitorFromPoint(pt, MONITOR_DEFAULTTONEAREST);
            if (monitor != IntPtr.Zero)
            {
                var info = new MONITORINFO { cbSize = (uint)Marshal.SizeOf<MONITORINFO>() };
                if (GetMonitorInfo(monitor, ref info))
                {
                    return info.rcMonitor;
                }
            }
        }
        catch
        {
            // 异常时安全回退虚拟屏范围
        }

        return GetVirtualScreenPhysicalRect();
    }

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

    private const int MDT_EFFECTIVE_DPI = 0;

    /// <summary>
    /// 获取目标窗口所在显示器的物理像素工作区（扣除任务栏）。
    /// </summary>
    public static RECT GetMonitorWorkAreaPhysical(IntPtr hwnd)
    {
        try
        {
            if (hwnd != IntPtr.Zero)
            {
                IntPtr monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
                if (monitor != IntPtr.Zero)
                {
                    var info = new MONITORINFO { cbSize = (uint)Marshal.SizeOf<MONITORINFO>() };
                    if (GetMonitorInfo(monitor, ref info))
                    {
                        return info.rcWork;
                    }
                }
            }
        }
        catch
        {
            // 异常时回退虚拟屏范围
        }

        return GetVirtualScreenPhysicalRect();
    }

    /// <summary>
    /// 获取物理坐标点所在显示器的物理像素工作区（扣除任务栏）。
    /// </summary>
    public static RECT GetMonitorWorkAreaPhysicalFromPoint(POINT pt)
    {
        try
        {
            IntPtr monitor = MonitorFromPoint(pt, MONITOR_DEFAULTTONEAREST);
            if (monitor != IntPtr.Zero)
            {
                var info = new MONITORINFO { cbSize = (uint)Marshal.SizeOf<MONITORINFO>() };
                if (GetMonitorInfo(monitor, ref info))
                {
                    return info.rcWork;
                }
            }
        }
        catch
        {
            // 异常时回退虚拟屏范围
        }

        return GetVirtualScreenPhysicalRect();
    }

    /// <summary>
    /// 获取物理坐标点所在显示器的有效 DPI 缩放（PerMonitorV2 下各屏可不同）；失败回退主屏缩放。
    /// </summary>
    public static double GetDpiScaleFromPoint(POINT pt)
    {
        try
        {
            IntPtr monitor = MonitorFromPoint(pt, MONITOR_DEFAULTTONEAREST);
            if (monitor != IntPtr.Zero &&
                GetDpiForMonitor(monitor, MDT_EFFECTIVE_DPI, out uint dpiX, out _) == 0 &&
                dpiX > 0)
            {
                return dpiX / 96.0;
            }
        }
        catch
        {
            // shcore 不可用时回退
        }

        return Math.Max(0.5, GetPrimaryDpiScale());
    }

    /// <summary>
    /// 查询目标窗口所在显示器（或主显示器）的真实刷新率（Hz），用于高刷屏自适应动画帧率。
    /// 自动将 59/119/143/239Hz 等小数刷新率向上对齐至标称整数 VSync 频点；异常驱动安全回退 60Hz。
    /// </summary>
    public static int GetDisplayRefreshRateHz(IntPtr hwnd = default)
    {
        try
        {
            string? deviceName = null;
            if (hwnd != IntPtr.Zero)
            {
                IntPtr monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
                if (monitor != IntPtr.Zero)
                {
                    var info = new MONITORINFOEX { cbSize = (uint)Marshal.SizeOf<MONITORINFOEX>() };
                    if (GetMonitorInfoEx(monitor, ref info) && !string.IsNullOrWhiteSpace(info.szDevice))
                    {
                        deviceName = info.szDevice;
                    }
                }
            }

            var dm = new DEVMODEW { dmSize = (ushort)Marshal.SizeOf<DEVMODEW>() };
            if (EnumDisplaySettings(deviceName, ENUM_CURRENT_SETTINGS, ref dm) && dm.dmDisplayFrequency > 1)
            {
                return DeskCorral.Services.MotionPhysicsHelper.NormalizeRefreshRateHz((int)dm.dmDisplayFrequency);
            }
        }
        catch
        {
            // 远程桌面或异常驱动安全回退默认刷新率
        }

        return 60;
    }

    /// <summary>
    /// 查询当前所有已连接显示器中的最高真实刷新率（Hz），用于初始化 WPF 全局默认动画帧率。
    /// </summary>
    public static int GetMaxDisplayRefreshRateHz()
    {
        int maxHz = GetDisplayRefreshRateHz(IntPtr.Zero);
        try
        {
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMonitor, IntPtr _, ref RECT _, IntPtr _) =>
            {
                var info = new MONITORINFOEX { cbSize = (uint)Marshal.SizeOf<MONITORINFOEX>() };
                if (GetMonitorInfoEx(hMonitor, ref info) && !string.IsNullOrWhiteSpace(info.szDevice))
                {
                    var dm = new DEVMODEW { dmSize = (ushort)Marshal.SizeOf<DEVMODEW>() };
                    if (EnumDisplaySettings(info.szDevice, ENUM_CURRENT_SETTINGS, ref dm) && dm.dmDisplayFrequency > 1)
                    {
                        int hz = DeskCorral.Services.MotionPhysicsHelper.NormalizeRefreshRateHz((int)dm.dmDisplayFrequency);
                        if (hz > maxHz) maxHz = hz;
                    }
                }
                return true;
            }, IntPtr.Zero);
        }
        catch
        {
            // 多屏枚举异常时使用主屏刷新率
        }

        return maxHz;
    }
}
