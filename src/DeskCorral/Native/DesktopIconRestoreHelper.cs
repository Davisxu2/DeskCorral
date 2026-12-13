using System.Runtime.InteropServices;

namespace DeskCorral.Native;

/// <summary>
/// 纯 Win32 user32.dll 原生桌面图标可见性控制（零 System.Windows 引用），
/// 供无头 CLI（如 --uninstall-cleanup）在不加载 WPF 程序集的前提下安全恢复桌面图标。
/// </summary>
public static class DesktopIconRestoreHelper
{
    private const int SW_HIDE = 0;
    private const int SW_SHOW = 5;

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindow(string? lpClassName, string? lpWindowName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowEx(IntPtr hWndParent, IntPtr hWndChildAfter, string? lpszClass, string? lpszWindow);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, [Out] char[] lpClassName, int nMaxCount);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [ThreadStatic]
    private static char[]? t_classNameBuf;

    public static IntPtr FindDesktopIconsListView()
    {
        IntPtr progman = FindWindow("Progman", null);
        IntPtr defView = progman != IntPtr.Zero
            ? FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null)
            : IntPtr.Zero;

        if (defView == IntPtr.Zero)
        {
            EnumWindows((hWnd, _) =>
            {
                if (IsClass(hWnd, "WorkerW"))
                {
                    IntPtr found = FindWindowEx(hWnd, IntPtr.Zero, "SHELLDLL_DefView", null);
                    if (found != IntPtr.Zero)
                    {
                        defView = found;
                        return false;
                    }
                }
                return true;
            }, IntPtr.Zero);
        }

        if (defView == IntPtr.Zero) return IntPtr.Zero;

        IntPtr listView = FindWindowEx(defView, IntPtr.Zero, "SysListView32", "FolderView");
        return listView != IntPtr.Zero
            ? listView
            : FindWindowEx(defView, IntPtr.Zero, "SysListView32", null);
    }

    public static bool AreDesktopIconsVisible()
    {
        IntPtr listView = FindDesktopIconsListView();
        return listView == IntPtr.Zero || IsWindowVisible(listView);
    }

    public static bool SetDesktopIconsVisible(bool visible)
    {
        IntPtr listView = FindDesktopIconsListView();
        if (listView == IntPtr.Zero) return false;
        ShowWindow(listView, visible ? SW_SHOW : SW_HIDE);
        return true;
    }

    private static bool IsClass(IntPtr hwnd, string expected)
    {
        var buf = t_classNameBuf ??= new char[256];
        int len = GetClassName(hwnd, buf, buf.Length);
        return len > 0 && buf.AsSpan(0, len).SequenceEqual(expected);
    }
}
