using System.Runtime.InteropServices;

namespace DeskCorral.Native;

/// <summary>
/// 跨进程 LVM_HITTEST：判断屏幕坐标下是否有桌面图标（取代 UI Automation，避免加载 UIA 程序集与代理线程）。
/// 只能在后台线程调用（含跨进程内存读写与 SendMessageTimeout），严禁在低级鼠标钩子回调中直接调用。
/// </summary>
public static class DesktopListViewProbe
{
    private const uint LVM_FIRST = 0x1000;
    private const uint LVM_HITTEST = LVM_FIRST + 18;
    private const uint LVHT_ONITEM = 0x0002 | 0x0004 | 0x0008; // ICON | LABEL | STATEICON

    private const uint PROCESS_VM_OPERATION = 0x0008;
    private const uint PROCESS_VM_READ = 0x0010;
    private const uint PROCESS_VM_WRITE = 0x0020;
    private const uint MEM_COMMIT = 0x1000;
    private const uint MEM_RESERVE = 0x2000;
    private const uint MEM_RELEASE = 0x8000;
    private const uint PAGE_READWRITE = 0x04;
    private const uint SMTO_ABORTIFHUNG = 0x0002;

    [StructLayout(LayoutKind.Sequential)]
    private struct LVHITTESTINFO
    {
        public Win32Interop.POINT pt;
        public uint flags;
        public int iItem;
        public int iSubItem;
        public int iGroup;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SendMessageTimeout(
        IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, uint fuFlags, uint uTimeout, out IntPtr lpdwResult);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr VirtualAllocEx(IntPtr hProcess, IntPtr lpAddress, UIntPtr dwSize, uint flAllocationType, uint flProtect);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool VirtualFreeEx(IntPtr hProcess, IntPtr lpAddress, UIntPtr dwSize, uint dwFreeType);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WriteProcessMemory(IntPtr hProcess, IntPtr lpBaseAddress, ref LVHITTESTINFO lpBuffer, UIntPtr nSize, out UIntPtr lpNumberOfBytesWritten);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReadProcessMemory(IntPtr hProcess, IntPtr lpBaseAddress, out LVHITTESTINFO lpBuffer, UIntPtr nSize, out UIntPtr lpNumberOfBytesRead);

    /// <summary>
    /// 屏幕物理坐标处是否命中桌面图标。返回 null 表示无法判断（找不到列表、权限不足或 Explorer 无响应）。
    /// </summary>
    public static bool? HitTestIcon(int screenX, int screenY, uint timeoutMs = 80)
    {
        IntPtr listView = Win32Interop.FindDesktopIconsListView();
        if (listView == IntPtr.Zero) return null;

        Win32Interop.GetWindowThreadProcessId(listView, out uint pid);
        if (pid == 0) return null;

        IntPtr process = OpenProcess(PROCESS_VM_OPERATION | PROCESS_VM_READ | PROCESS_VM_WRITE, false, pid);
        if (process == IntPtr.Zero) return null;

        IntPtr remote = IntPtr.Zero;
        var size = (UIntPtr)(uint)Marshal.SizeOf<LVHITTESTINFO>();
        try
        {
            remote = VirtualAllocEx(process, IntPtr.Zero, size, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);
            if (remote == IntPtr.Zero) return null;

            var pt = new Win32Interop.POINT { X = screenX, Y = screenY };
            if (!Win32Interop.ScreenToClient(listView, ref pt)) return null;

            var info = new LVHITTESTINFO { pt = pt, iItem = -1 };
            if (!WriteProcessMemory(process, remote, ref info, size, out _)) return null;

            if (SendMessageTimeout(listView, LVM_HITTEST, IntPtr.Zero, remote, SMTO_ABORTIFHUNG, timeoutMs, out IntPtr result) == IntPtr.Zero)
                return null;

            if (!ReadProcessMemory(process, remote, out var read, size, out _)) return null;

            int index = (int)result.ToInt64();
            return index >= 0 && read.iItem >= 0 && (read.flags & LVHT_ONITEM) != 0;
        }
        catch
        {
            return null;
        }
        finally
        {
            if (remote != IntPtr.Zero) VirtualFreeEx(process, remote, UIntPtr.Zero, MEM_RELEASE);
            CloseHandle(process);
        }
    }
}
