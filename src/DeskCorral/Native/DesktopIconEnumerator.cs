using System.IO;
using System.Runtime.InteropServices;
using DeskCorral.Services;

namespace DeskCorral.Native;

/// <summary>
/// 零 UIA 桌面图标几何枚举器：通过纯 IUnknown 虚表 COM（IShellWindows → IFolderView → IShellItem）
/// 在后台 STA 线程查询物理屏幕矩形内命中的真实桌面文件/文件夹路径。
/// </summary>
public static class DesktopIconEnumerator
{
    private const uint CLSCTX_LOCAL_SERVER = 0x4;
    private const int SWC_DESKTOP = 0x8;
    private const int SWFO_NEEDDISPATCH = 0x1;
    private const uint SVGIO_ALLVIEW = 0x00000002;
    private const uint SFGAO_FILESYSTEM = 0x40000000;
    private const uint SIGDN_FILESYSPATH = 0x80058000;

    private static readonly Guid CLSID_ShellWindows = new("9BA05972-F6A8-11CF-A442-00A0C90A8F39");
    private static readonly Guid IID_IShellWindows = new("85CB6900-4D95-11CF-960C-0080C7F4EE85");
    private static readonly Guid SID_STopLevelBrowser = new("4C96BE40-915C-11CF-99D3-00AA004AE837");
    private static readonly Guid IID_IShellBrowser = new("000214E2-0000-0000-C000-000000000046");
    private static readonly Guid IID_IShellFolder = new("000214E6-0000-0000-C000-000000000046");
    private static readonly Guid IID_IShellItem = new("43826d1e-e718-42ee-bc55-a1e261c37bfe");

    [StructLayout(LayoutKind.Sequential)]
    private struct VARIANT
    {
        public ushort vt, wReserved1, wReserved2, wReserved3;
        public IntPtr data1, data2;
    }

    [ComImport, Guid("85CB6900-4D95-11CF-960C-0080C7F4EE85"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellWindows
    {
        [PreserveSig] int GetTypeInfoCount(out uint pctinfo);
        [PreserveSig] int GetTypeInfo(uint iTInfo, uint lcid, out IntPtr ppTInfo);
        [PreserveSig] int GetIDsOfNames(ref Guid riid, IntPtr rgszNames, uint cNames, uint lcid, IntPtr rgDispId);
        [PreserveSig] int Invoke(int dispIdMember, ref Guid riid, uint lcid, ushort wFlags, IntPtr pDispParams, IntPtr pVarResult, IntPtr pExcepInfo, IntPtr puArgErr);
        [PreserveSig] int get_Count(out int count);
        [PreserveSig] int Item(VARIANT index, [MarshalAs(UnmanagedType.Interface)] out object? folder);
        [PreserveSig] int _NewEnum([MarshalAs(UnmanagedType.IUnknown)] out object? ppunk);
        [PreserveSig] int Register([MarshalAs(UnmanagedType.Interface)] object? pid, int hwnd, int swClass, out int plCookie);
        [PreserveSig] int RegisterPending(int lThreadId, ref VARIANT pvarloc, ref VARIANT pvarlocRoot, int swClass, out int plCookie);
        [PreserveSig] int Revoke(int lCookie);
        [PreserveSig] int OnNavigate(int lCookie, ref VARIANT pvarloc);
        [PreserveSig] int OnActivated(int lCookie, short fActive);
        [PreserveSig] int FindWindowSW(ref VARIANT pvarloc, ref VARIANT pvarlocRoot, int swClass, out int pHWND, int swfwOptions, [MarshalAs(UnmanagedType.Interface)] out object? ppdispOut);
    }

    [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IServiceProvider
    {
        [PreserveSig] int QueryService(ref Guid guidService, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object? ppvObject);
    }

    [ComImport, Guid("000214E2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellBrowser
    {
        [PreserveSig] int GetWindow(out IntPtr phwnd);
        [PreserveSig] int ContextSensitiveHelp([MarshalAs(UnmanagedType.Bool)] bool fEnterMode);
        [PreserveSig] int InsertMenusSB(IntPtr hmenuShared, IntPtr lpMenuWidths);
        [PreserveSig] int SetMenuSB(IntPtr hmenuShared, IntPtr holemenuRes, IntPtr hwndActiveObject);
        [PreserveSig] int RemoveMenusSB(IntPtr hmenuShared);
        [PreserveSig] int SetStatusTextSB(IntPtr pszStatusText);
        [PreserveSig] int EnableModelessSB([MarshalAs(UnmanagedType.Bool)] bool fEnable);
        [PreserveSig] int TranslateAcceleratorSB(IntPtr pmsg, ushort wID);
        [PreserveSig] int BrowseObject(IntPtr pidl, uint wFlags);
        [PreserveSig] int GetViewStateStream(uint grfMode, out IntPtr ppStrm);
        [PreserveSig] int GetControlWindow(uint id, out IntPtr phwnd);
        [PreserveSig] int SendControlMsg(uint id, uint uMsg, IntPtr wParam, IntPtr lParam, out IntPtr pret);
        [PreserveSig] int QueryActiveShellView([MarshalAs(UnmanagedType.Interface)] out object? ppshv);
    }

    [ComImport, Guid("000214E3-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellView
    {
        [PreserveSig] int GetWindow(out IntPtr phwnd);
    }

    [ComImport, Guid("CDE725B0-CCC9-4519-917E-325D72FAB4CE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFolderView
    {
        [PreserveSig] int GetCurrentViewMode(out uint pViewMode);
        [PreserveSig] int SetCurrentViewMode(uint viewMode);
        [PreserveSig] int GetFolder(ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object? ppv);
        [PreserveSig] int Item(int iItemIndex, out IntPtr ppidl);
        [PreserveSig] int ItemCount(uint uFlags, out int pcItems);
        [PreserveSig] int Items(uint uFlags, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object? ppv);
        [PreserveSig] int GetSelectionMarkedItem(out int piItem);
        [PreserveSig] int GetFocusedItem(out int piItem);
        [PreserveSig] int GetItemPosition(IntPtr pidl, out Win32Interop.POINT ppt);
        [PreserveSig] int GetSpacing(ref Win32Interop.POINT ppt);
    }

    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        [PreserveSig] int BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int GetParent([MarshalAs(UnmanagedType.Interface)] out IShellItem? ppsi);
        [PreserveSig] int GetDisplayName(uint sigdnName, out IntPtr ppszName);
        [PreserveSig] int GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);
        [PreserveSig] int Compare([MarshalAs(UnmanagedType.Interface)] IShellItem psi, uint hint, out int piOrder);
    }

    [DllImport("ole32.dll", PreserveSig = true)]
    private static extern int CoCreateInstance(
        ref Guid rclsid,
        IntPtr pUnkOuter,
        uint dwClsContext,
        ref Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out IShellWindows? ppv);

    [DllImport("shell32.dll", PreserveSig = true)]
    private static extern int SHCreateItemWithParent(
        IntPtr pidlParent,
        [MarshalAs(UnmanagedType.Interface)] object psfParent,
        IntPtr pidl,
        ref Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItem? ppvItem);

    public static Win32Interop.RECT NormalizePhysicalRect(PointPx a, PointPx b) => new()
    {
        Left = Math.Min(a.X, b.X),
        Top = Math.Min(a.Y, b.Y),
        Right = Math.Max(a.X, b.X),
        Bottom = Math.Max(a.Y, b.Y)
    };

    /// <summary>
    /// 判断选框客户区矩形是否命中位于 slotTopLeft 的桌面图标槽位。
    /// IFolderView::GetItemPosition 返回格子左上角，因此对左右与底部适当内缩，避免擦过邻格留白误圈图标。
    /// </summary>
    public static bool IntersectsIconSlot(
        Win32Interop.RECT marqueeClient,
        Win32Interop.POINT slotTopLeft,
        int cellW,
        int cellH)
    {
        if (cellW <= 0 || cellH <= 0)
            return false;

        int padX = Math.Max(4, (int)(cellW * 0.10));
        int padTop = 2;
        int padBottom = Math.Max(6, (int)(cellH * 0.16));

        int slotLeft = slotTopLeft.X + padX;
        int slotTop = slotTopLeft.Y + padTop;
        int slotRight = Math.Max(slotLeft + 1, slotTopLeft.X + cellW - padX);
        int slotBottom = Math.Max(slotTop + 1, slotTopLeft.Y + cellH - padBottom);

        return marqueeClient.Left < slotRight &&
               marqueeClient.Right > slotLeft &&
               marqueeClient.Top < slotBottom &&
               marqueeClient.Bottom > slotTop;
    }

    /// <summary>
    /// 在后台 STA 线程枚举选框内命中的桌面文件系统路径（自动过滤回收站/此电脑等虚拟项）。
    /// </summary>
    public static async Task<IReadOnlyList<string>> QueryFileSystemPathsInRectAsync(
        Win32Interop.RECT screenRectPx,
        int timeoutMs = 450)
    {
        if (screenRectPx.Right <= screenRectPx.Left || screenRectPx.Bottom <= screenRectPx.Top)
            return [];

        var tcs = new TaskCompletionSource<IReadOnlyList<string>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                tcs.TrySetResult(QueryFileSystemPathsInRectSta(screenRectPx));
            }
            catch
            {
                tcs.TrySetResult([]);
            }
        })
        {
            IsBackground = true,
            Name = "DeskCorral.DesktopIconEnum"
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();

        try
        {
            return await tcs.Task.WaitAsync(TimeSpan.FromMilliseconds(timeoutMs)).ConfigureAwait(false);
        }
        catch
        {
            return [];
        }
    }

    private static IReadOnlyList<string> QueryFileSystemPathsInRectSta(Win32Interop.RECT screenRectPx)
    {
        var results = new List<string>();
        IShellWindows? shellWindows = null;
        object? desktopDisp = null;
        object? browserObj = null;
        object? viewObj = null;
        object? folderObj = null;

        try
        {
            Guid clsid = CLSID_ShellWindows;
            Guid iidSw = IID_IShellWindows;
            if (CoCreateInstance(ref clsid, IntPtr.Zero, CLSCTX_LOCAL_SERVER, ref iidSw, out shellWindows) < 0 ||
                shellWindows == null)
            {
                return results;
            }

            var empty1 = new VARIANT();
            var empty2 = new VARIANT();
            if (shellWindows.FindWindowSW(ref empty1, ref empty2, SWC_DESKTOP, out _, SWFO_NEEDDISPATCH, out desktopDisp) < 0 ||
                desktopDisp is not IServiceProvider sp)
            {
                return results;
            }

            Guid sid = SID_STopLevelBrowser;
            Guid iidSb = IID_IShellBrowser;
            if (sp.QueryService(ref sid, ref iidSb, out browserObj) < 0 || browserObj is not IShellBrowser browser)
                return results;

            if (browser.QueryActiveShellView(out viewObj) < 0 || viewObj is not IFolderView folderView)
                return results;

            IntPtr viewHwnd = Win32Interop.FindDesktopIconsListView();
            if (viewHwnd == IntPtr.Zero && viewObj is IShellView shellView)
            {
                shellView.GetWindow(out viewHwnd);
            }
            if (viewHwnd == IntPtr.Zero)
                return results;

            var topLeft = new Win32Interop.POINT { X = screenRectPx.Left, Y = screenRectPx.Top };
            var bottomRight = new Win32Interop.POINT { X = screenRectPx.Right, Y = screenRectPx.Bottom };
            if (!Win32Interop.ScreenToClient(viewHwnd, ref topLeft) || !Win32Interop.ScreenToClient(viewHwnd, ref bottomRight))
                return results;

            var marqueeClient = new Win32Interop.RECT
            {
                Left = Math.Min(topLeft.X, bottomRight.X),
                Top = Math.Min(topLeft.Y, bottomRight.Y),
                Right = Math.Max(topLeft.X, bottomRight.X),
                Bottom = Math.Max(topLeft.Y, bottomRight.Y)
            };

            var spacing = new Win32Interop.POINT();
            if (folderView.GetSpacing(ref spacing) < 0 || spacing.X <= 0 || spacing.Y <= 0)
            {
                spacing.X = 90;
                spacing.Y = 110;
            }

            Guid iidSf = IID_IShellFolder;
            if (folderView.GetFolder(ref iidSf, out folderObj) < 0 || folderObj == null)
                return results;

            if (folderView.ItemCount(SVGIO_ALLVIEW, out int count) < 0 || count <= 0)
                return results;

            Guid iidSi = IID_IShellItem;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < count; i++)
            {
                if (folderView.Item(i, out IntPtr pidl) < 0 || pidl == IntPtr.Zero)
                    continue;

                IShellItem? shellItem = null;
                IntPtr pszName = IntPtr.Zero;
                try
                {
                    if (folderView.GetItemPosition(pidl, out var pos) < 0)
                        continue;

                    if (!IntersectsIconSlot(marqueeClient, pos, spacing.X, spacing.Y))
                        continue;

                    if (SHCreateItemWithParent(IntPtr.Zero, folderObj, pidl, ref iidSi, out shellItem) < 0 || shellItem == null)
                        continue;

                    if (shellItem.GetAttributes(SFGAO_FILESYSTEM, out uint attrs) < 0 || (attrs & SFGAO_FILESYSTEM) == 0)
                        continue;

                    if (shellItem.GetDisplayName(SIGDN_FILESYSPATH, out pszName) < 0 || pszName == IntPtr.Zero)
                        continue;

                    string? path = Marshal.PtrToStringUni(pszName);
                    if (string.IsNullOrWhiteSpace(path))
                        continue;

                    string fileName = Path.GetFileName(path);
                    if (fileName.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase) ||
                        fileName.Equals("thumbs.db", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if ((File.Exists(path) || Directory.Exists(path)) && seen.Add(path))
                    {
                        results.Add(path);
                    }
                }
                finally
                {
                    if (pszName != IntPtr.Zero) Marshal.FreeCoTaskMem(pszName);
                    if (shellItem != null && Marshal.IsComObject(shellItem)) Marshal.ReleaseComObject(shellItem);
                    Marshal.FreeCoTaskMem(pidl);
                }
            }
        }
        finally
        {
            ReleaseIfCom(folderObj);
            ReleaseIfCom(viewObj);
            ReleaseIfCom(browserObj);
            ReleaseIfCom(desktopDisp);
            ReleaseIfCom(shellWindows);
        }

        return results;
    }

    private static void ReleaseIfCom(object? obj)
    {
        if (obj != null && Marshal.IsComObject(obj))
        {
            Marshal.ReleaseComObject(obj);
        }
    }
}
