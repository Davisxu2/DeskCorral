using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using DeskCorral.Native;

namespace DeskCorral.Services;

/// <summary>
/// 零 WinForms 依赖的轻量级 Win32 Shell_NotifyIconW 托盘图标 + 原生暗色 WPF 右键菜单服务。
/// 彻底省去 System.Windows.Forms 与 GDI+ 运行时加载开销，并支持 Explorer 重启自动恢复图标。
/// </summary>
public sealed class TrayIconService : IDisposable
{
    private const int WM_TRAYICON = 0x8000 + 1; // WM_APP + 1
    private const int WM_LBUTTONDBLCLK = 0x0203;
    private const int WM_RBUTTONUP = 0x0205;
    private const int WM_CONTEXTMENU = 0x007B;
    private const int NIN_BALLOONHIDE = 0x0403;
    private const int NIN_BALLOONTIMEOUT = 0x0404;
    private const int NIN_BALLOONUSERCLICK = 0x0405;

    private const uint NIM_ADD = 0x00000000;
    private const uint NIM_MODIFY = 0x00000001;
    private const uint NIM_DELETE = 0x00000002;
    private const uint NIM_SETVERSION = 0x00000004;
    private const uint NOTIFYICON_VERSION = 3; // 保持旧回调布局（lParam 低位即消息），同时启用 NIN_BALLOON* 通知

    private const uint NIF_MESSAGE = 0x00000001;
    private const uint NIF_ICON = 0x00000002;
    private const uint NIF_TIP = 0x00000004;
    private const uint NIF_INFO = 0x00000010;
    private const uint NIIF_INFO = 0x00000001;

    private const uint TrayIconId = 1;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATA
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szInfo;
        public uint uVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Shell_NotifyIcon(uint dwMessage, ref NOTIFYICONDATA lpData);

    private readonly HwndSource _messageWindow;
    private readonly uint _taskbarCreatedMsg;
    private readonly IntPtr _hIcon;
    private ContextMenu? _contextMenu;
    private MenuItem? _togglePeekItem;
    private MenuItem? _quickSearchItem;
    private MenuItem? _togglePrivacyItem;
    private MenuItem? _toggleHideItem;
    private MenuItem? _toggleHideNativeIconsItem;
    private MenuItem? _toggleLockItem;
    private MenuItem? _togglePetItem;
    private MenuItem? _togglePetClickThroughItem;
    private MenuItem? _toggleTranslationItem;
    private MenuItem? _snapshotsMenuItem;
    private MenuItem? _togglePerformanceItem;
    private bool _performanceModeActive;
    private bool _performanceModeAuto;
    private Action? _pendingBalloonClick;
    private bool _areFencesHidden;
    private bool _lockAllFences;
    private bool _hideNativeIcons;
    private bool _enableDoubleClickQuickHide = true;
    private bool _petEnabled;
    private bool _petClickThrough;
    private bool _translationEnabled;
    private bool _isPeekModeActive;
    private string _peekHotkeyHint = "Win+Shift+F";
    private string _quickSearchHotkeyHint = "Ctrl+Shift+Space";
    private bool _privacyModeEnabled;
    private IReadOnlyList<(string Id, string Name)> _snapshots = [];
    private bool _iconAdded;
    private bool _versionedCallbacks;
    private bool _disposed;

    public event Action? TogglePeekModeRequested;
    public event Action? OpenQuickSearchRequested;
    public event Action? TogglePrivacyModeRequested;
    public event Action? ToggleQuickHideRequested;
    public event Action? ToggleHideNativeIconsRequested;
    public event Action? NewCustomFenceRequested;
    public event Action? NewFolderPortalRequested;
    public event Action? NewClockFenceRequested;
    public event Action? NewMemoFenceRequested;
    public event Action? NewAgendaFenceRequested;
    public event Action? AutoArrangeRequested;
    public event Action? RunAutoRulesRequested;
    public event Action? SaveLayoutSnapshotRequested;
    public event Action<string>? ApplyLayoutSnapshotRequested;
    public event Action? RescueOffScreenFencesRequested;
    public event Action? ToggleLockAllRequested;
    public event Action? TogglePetRequested;
    public event Action? TogglePetClickThroughRequested;
    public event Action? ToggleTranslationRequested;
    public event Action? TogglePerformanceModeRequested;
    public event Action? OpenSettingsRequested;
    public event Action? OpenConfigFolderRequested;
    public event Action? ExitRequested;

    public TrayIconService()
    {
        _taskbarCreatedMsg = Win32Interop.RegisterWindowMessage("TaskbarCreated");
        _hIcon = Win32Interop.LoadEmbeddedAppIcon();

        var parameters = new HwndSourceParameters("DeskCorral_TrayMessageSink")
        {
            Width = 0,
            Height = 0,
            WindowStyle = 0
        };
        _messageWindow = new HwndSource(parameters);
        _messageWindow.AddHook(WndProc);

        AddTrayIcon();
    }

    private ContextMenu EnsureContextMenu()
    {
        if (_contextMenu != null)
            return _contextMenu;

        _togglePeekItem = CreateMenuItem("瞬时呼出围栏 (Peek)", () => TogglePeekModeRequested?.Invoke());
        _quickSearchItem = CreateMenuItem("跨围栏全局快搜...", () => OpenQuickSearchRequested?.Invoke());
        _togglePrivacyItem = CreateMenuItem("隐私遮罩模式（投屏防窥）", () => TogglePrivacyModeRequested?.Invoke(), checkable: true);
        _toggleHideItem = CreateMenuItem("隐藏所有围栏 (双击桌面空白处)", () => ToggleQuickHideRequested?.Invoke());
        _toggleHideNativeIconsItem = CreateMenuItem("隐藏系统原生桌面图标", () => ToggleHideNativeIconsRequested?.Invoke(), checkable: true);
        _toggleLockItem = CreateMenuItem("锁定所有围栏位置", () => ToggleLockAllRequested?.Invoke(), checkable: true);
        _togglePetItem = CreateMenuItem("显示桌面小猫", () => TogglePetRequested?.Invoke(), checkable: true);
        _togglePetClickThroughItem = CreateMenuItem("小猫鼠标穿透", () => TogglePetClickThroughRequested?.Invoke(), checkable: true);
        _toggleTranslationItem = CreateMenuItem("启用随手译", () => ToggleTranslationRequested?.Invoke(), checkable: true);
        _snapshotsMenuItem = new MenuItem { Header = "布局快照与多屏" };
        _togglePerformanceItem = CreateMenuItem("性能模式", () => TogglePerformanceModeRequested?.Invoke(), checkable: true);

        _contextMenu = new ContextMenu { Placement = PlacementMode.MousePoint };
        _contextMenu.Items.Add(_togglePeekItem);
        _contextMenu.Items.Add(_quickSearchItem);
        _contextMenu.Items.Add(_togglePrivacyItem);
        _contextMenu.Items.Add(new Separator());
        _contextMenu.Items.Add(_toggleHideItem);
        _contextMenu.Items.Add(_toggleHideNativeIconsItem);
        _contextMenu.Items.Add(new Separator());
        _contextMenu.Items.Add(CreateMenuItem("新建自定义围栏...", () => NewCustomFenceRequested?.Invoke()));
        _contextMenu.Items.Add(CreateMenuItem("新建文件夹传送门...", () => NewFolderPortalRequested?.Invoke()));
        _contextMenu.Items.Add(CreateMenuItem("新建桌面时钟", () => NewClockFenceRequested?.Invoke()));
        _contextMenu.Items.Add(CreateMenuItem("新建备忘录", () => NewMemoFenceRequested?.Invoke()));
        _contextMenu.Items.Add(CreateMenuItem("新建日程围栏（Google 日历）", () => NewAgendaFenceRequested?.Invoke()));
        _contextMenu.Items.Add(new Separator());
        _contextMenu.Items.Add(_togglePetItem);
        _contextMenu.Items.Add(_togglePetClickThroughItem);
        _contextMenu.Items.Add(_toggleTranslationItem);
        _contextMenu.Items.Add(new Separator());
        _contextMenu.Items.Add(CreateMenuItem("一键自动排布所有围栏", () => AutoArrangeRequested?.Invoke()));
        _contextMenu.Items.Add(CreateMenuItem("按规则整理桌面", () => RunAutoRulesRequested?.Invoke()));
        _contextMenu.Items.Add(_snapshotsMenuItem);
        _contextMenu.Items.Add(_toggleLockItem);
        _contextMenu.Items.Add(_togglePerformanceItem);
        _contextMenu.Items.Add(new Separator());
        _contextMenu.Items.Add(CreateMenuItem("设置与规则管理...", () => OpenSettingsRequested?.Invoke()));
        _contextMenu.Items.Add(CreateMenuItem("打开配置目录", () => OpenConfigFolderRequested?.Invoke()));
        _contextMenu.Items.Add(new Separator());
        _contextMenu.Items.Add(CreateMenuItem("退出 DeskCorral", () => ExitRequested?.Invoke()));

        SyncMenuItemStates();
        RebuildSnapshotsSubmenu();
        return _contextMenu;
    }

    private static MenuItem CreateMenuItem(string header, Action onClick, bool checkable = false)
    {
        var item = new MenuItem { Header = header, IsCheckable = checkable };
        item.Click += (_, _) => onClick();
        return item;
    }

    private void AddTrayIcon()
    {
        if (_disposed) return;

        var data = CreateBaseData(NIF_MESSAGE | NIF_ICON | NIF_TIP);
        data.uCallbackMessage = WM_TRAYICON;
        data.hIcon = _hIcon;
        data.szTip = "DeskCorral 桌面围栏";
        _iconAdded = Shell_NotifyIcon(NIM_ADD, ref data);
        if (_iconAdded)
        {
            var versionData = CreateBaseData(0);
            versionData.uVersion = NOTIFYICON_VERSION;
            _versionedCallbacks = Shell_NotifyIcon(NIM_SETVERSION, ref versionData);
        }
    }

    private NOTIFYICONDATA CreateBaseData(uint flags) => new()
    {
        cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATA>(),
        hWnd = _messageWindow.Handle,
        uID = TrayIconId,
        uFlags = flags,
        szTip = string.Empty,
        szInfo = string.Empty,
        szInfoTitle = string.Empty
    };

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (_taskbarCreatedMsg != 0 && (uint)msg == _taskbarCreatedMsg)
        {
            AddTrayIcon();
            handled = true;
            return IntPtr.Zero;
        }

        if (msg == WM_TRAYICON)
        {
            int mouseMsg = (int)(lParam.ToInt64() & 0xFFFF);
            if (mouseMsg == WM_LBUTTONDBLCLK)
            {
                ToggleQuickHideRequested?.Invoke();
                handled = true;
            }
            else if (mouseMsg == WM_CONTEXTMENU || (mouseMsg == WM_RBUTTONUP && !_versionedCallbacks))
            {
                ShowContextMenu();
                handled = true;
            }
            else if (mouseMsg == NIN_BALLOONUSERCLICK)
            {
                var onClick = _pendingBalloonClick;
                _pendingBalloonClick = null;
                onClick?.Invoke();
                handled = true;
            }
            else if (mouseMsg is NIN_BALLOONTIMEOUT or NIN_BALLOONHIDE)
            {
                _pendingBalloonClick = null;
            }
        }

        return IntPtr.Zero;
    }

    private void ShowContextMenu()
    {
        if (_disposed) return;
        // 将隐藏消息窗提前，使点击菜单外部时 WPF ContextMenu 可立即自动收起
        Win32Interop.SetForegroundWindow(_messageWindow.Handle);
        EnsureContextMenu().IsOpen = true;
    }

    public void UpdateMenuState(
        bool areFencesHidden,
        bool lockAllFences,
        bool hideNativeIcons,
        bool enableDoubleClickQuickHide = true,
        bool petEnabled = false,
        bool petClickThrough = false,
        bool isPeekModeActive = false,
        string? peekHotkeyHint = null,
        string? quickSearchHotkeyHint = null,
        bool privacyModeEnabled = false,
        bool performanceModeActive = false,
        bool performanceModeAuto = false,
        bool translationEnabled = false)
    {
        _performanceModeActive = performanceModeActive;
        _performanceModeAuto = performanceModeAuto;
        _areFencesHidden = areFencesHidden;
        _lockAllFences = lockAllFences;
        _hideNativeIcons = hideNativeIcons;
        _enableDoubleClickQuickHide = enableDoubleClickQuickHide;
        _petEnabled = petEnabled;
        _petClickThrough = petClickThrough;
        _translationEnabled = translationEnabled;
        _isPeekModeActive = isPeekModeActive;
        _peekHotkeyHint = peekHotkeyHint ?? string.Empty;
        _quickSearchHotkeyHint = quickSearchHotkeyHint ?? string.Empty;
        _privacyModeEnabled = privacyModeEnabled;
        SyncMenuItemStates();
    }

    public void UpdateLayoutSnapshots(IReadOnlyList<(string Id, string Name)> snapshots)
    {
        _snapshots = snapshots;
        RebuildSnapshotsSubmenu();
    }

    private void SyncMenuItemStates()
    {
        if (_contextMenu == null) return;
        string peekSuffix = string.IsNullOrWhiteSpace(_peekHotkeyHint) ? string.Empty : $" ({_peekHotkeyHint})";
        _togglePeekItem!.Header = _isPeekModeActive
            ? $"退出 Peek 置顶{peekSuffix}"
            : $"瞬时呼出围栏 Peek{peekSuffix}";

        string searchSuffix = string.IsNullOrWhiteSpace(_quickSearchHotkeyHint) ? string.Empty : $" ({_quickSearchHotkeyHint})";
        _quickSearchItem!.Header = $"跨围栏全局快搜{searchSuffix}...";

        _togglePrivacyItem!.IsChecked = _privacyModeEnabled;

        string hint = _enableDoubleClickQuickHide ? " (双击桌面空白处)" : string.Empty;
        _toggleHideItem!.Header = _areFencesHidden
            ? $"显示所有围栏{hint}"
            : $"隐藏所有围栏{hint}";
        _toggleHideNativeIconsItem!.IsChecked = _hideNativeIcons;
        _toggleLockItem!.IsChecked = _lockAllFences;
        _togglePetItem!.IsChecked = _petEnabled;
        _togglePetClickThroughItem!.IsChecked = _petClickThrough;
        _togglePetClickThroughItem.IsEnabled = _petEnabled;
        _toggleTranslationItem!.IsChecked = _translationEnabled;
        _togglePerformanceItem!.IsChecked = _performanceModeActive;
        _togglePerformanceItem.Header = _performanceModeAuto ? "性能模式（自动）" : "性能模式";
    }

    private void RebuildSnapshotsSubmenu()
    {
        if (_snapshotsMenuItem == null) return;
        _snapshotsMenuItem.Items.Clear();

        _snapshotsMenuItem.Items.Add(CreateMenuItem("保存当前布局为快照...", () => SaveLayoutSnapshotRequested?.Invoke()));
        _snapshotsMenuItem.Items.Add(CreateMenuItem("将屏外围栏拉回可见区", () => RescueOffScreenFencesRequested?.Invoke()));

        if (_snapshots.Count > 0)
        {
            _snapshotsMenuItem.Items.Add(new Separator());
            foreach (var (id, name) in _snapshots)
            {
                string capturedId = id;
                _snapshotsMenuItem.Items.Add(CreateMenuItem($"应用快照：{name}", () => ApplyLayoutSnapshotRequested?.Invoke(capturedId)));
            }
        }
    }

    /// <summary>
    /// 显示托盘气泡；<paramref name="onClick"/> 在用户点击该气泡时回调（超时或被关闭则丢弃）。
    /// </summary>
    public void ShowBalloon(string title, string message, Action? onClick = null)
    {
        if (_disposed || !_iconAdded) return;
        _pendingBalloonClick = onClick;

        var data = CreateBaseData(NIF_INFO);
        data.szInfoTitle = title.Length > 63 ? title[..63] : title;
        data.szInfo = message.Length > 255 ? message[..255] : message;
        data.dwInfoFlags = NIIF_INFO;
        Shell_NotifyIcon(NIM_MODIFY, ref data);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (_contextMenu != null)
        {
            _contextMenu.IsOpen = false;
        }
        if (_iconAdded)
        {
            var data = CreateBaseData(0);
            Shell_NotifyIcon(NIM_DELETE, ref data);
            _iconAdded = false;
        }

        _messageWindow.RemoveHook(WndProc);
        _messageWindow.Dispose();

        if (_hIcon != IntPtr.Zero)
        {
            Win32Interop.DestroyIcon(_hIcon);
        }
    }
}
