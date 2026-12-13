using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using DeskCorral.Models;
using DeskCorral.Native;
using DeskCorral.Views;
using Application = System.Windows.Application;

namespace DeskCorral.Services;

/// <summary>
/// 应用核心调度器：统一管理围栏窗口生命周期、Quick-Hide、全局 Peek 呼出、跨围栏快搜、
/// 隐私遮罩、多屏拓扑自适应与布局快照、Win+D 桌面层恢复、跨围栏拖拽、自动归类规则与持久化。
/// </summary>
public sealed partial class FenceManager : IDisposable
{
    private const long PeekActivationGraceMs = 260;
    private const int MaxNamedLayoutSnapshots = 30;

    private readonly StorageService _storage;
    private readonly DesktopHookService _hookService;
    private readonly GlobalHotkeyService _hotkeyService;
    private readonly GlobalKeyboardInputService _keyboardInputService;
    private readonly TrayIconService _trayService;
    private readonly Dictionary<string, FenceWindow> _windows = new(StringComparer.Ordinal);

    private FileSystemWatcher? _desktopAutoRuleWatcher;
    private SettingsWindow? _settingsWindow;
    private QuickSearchWindow? _quickSearchWindow;
    private OnboardingWindow? _onboardingWindow;
    private DesktopPetWindow? _petWindow;
    private AlignmentGuideOverlayWindow? _guideOverlay;
    private DispatcherTimer? _displayChangeDebounceTimer;
    private DispatcherTimer? _reminderTimer;
    private DispatcherTimer? _fullscreenCheckTimer;
    private Dictionary<string, Rect>? _resizeSnapshot;
    private HashSet<string>? _resizeRolledUpIds;
    private SnapGeometryHelper.ResizeEdges _resizeEdgesBrokenFree;
    private readonly List<Rect> _resizeAlignTargets = new(16);
    private readonly List<Win32Interop.WindowBoundsOp> _resizeBatchOps = new(16);
    private readonly List<(FenceWindow Window, Rect Bounds)> _resizeUpdatedNeighbors = new(16);
    private readonly List<Rect> _resizeLiveOthers = new(16);
    private readonly Dictionary<string, Rect> _resizePendingNeighborBounds = new(StringComparer.Ordinal);
    private readonly List<SnapGeometryHelper.AlignmentGuide> _resizePendingGuides = new(8);
    private bool _resizeHasPendingCommit;
    private bool _resizePendingGuidesDirty;
    private long _resizeLastCommitTicks;
    private double _resizeMinCommitIntervalMs = 8.0;
    private double _resizeRefScale = 1.0;
    private Win32Interop.RECT _resizeVirtualScreenPx;
    private Win32Interop.RECT _resizeMonitorPx;
    private Rect _resizeWorkArea;
    private EventHandler? _resizeFlushRenderHandler;
    private TimeSpan _resizeLastFlushRenderTime = TimeSpan.MinValue;
    private EventHandler? _autoArrangeRenderHandler;
    private string _currentDisplaySignature = "default";
    private bool _displayEventsSubscribed;
    private bool _isPeekModeActive;
    private bool _wasHiddenBeforePeek;
    private long _peekEnteredTickMs;
    private bool _nativeIconsWereVisibleOnStartup = true;
    private bool _disposed;
    private bool _startupCompleted;

    public AppSettings Settings { get; private set; } = new();
    public StorageService Storage => _storage;
    public bool IsPeekModeActive => _isPeekModeActive;
    public bool IsPeekHotkeyRegistered => _hotkeyService.IsPeekHotkeyRegistered;
    public bool IsQuickSearchHotkeyRegistered => _hotkeyService.IsQuickSearchHotkeyRegistered;

    public event Action? FencesCollectionChanged;
    public event Action? PetSettingsChanged;
    public event Action? GlobalAppearanceChanged;
    public event Action? PeekModeChanged;
    public event Action? PrivacyModeChanged;
    public event Action? LayoutSnapshotsChanged;

    public FenceManager(StorageService? storage = null)
    {
        _storage = storage ?? new StorageService();
        _hookService = new DesktopHookService();
        _hotkeyService = new GlobalHotkeyService();
        _keyboardInputService = new GlobalKeyboardInputService();
        _trayService = new TrayIconService();
    }

    public void Start(bool openSettingsOnStart = false, bool createFenceAtCursorOnStart = false)
    {
        bool isFirstLaunch = !File.Exists(_storage.ConfigPath);
        Settings = _storage.Load();

        _nativeIconsWereVisibleOnStartup = Win32Interop.AreDesktopIconsVisible();
        AppDomain.CurrentDomain.ProcessExit += OnProcessExit;

        // 与系统实际状态同步开机自启与桌面右键菜单
        Settings.StartWithWindows = AutoStartService.IsEnabled();
        DesktopContextMenuService.SetEnabled(Settings.EnableDesktopContextMenu);

        // 启动时识别当前显示器拓扑：若启用多屏自适应则恢复对应布局，并确保全部围栏处于可见屏幕内
        InitializeDisplayTopologyOnStartup();

        _hookService.DoubleClickQuickHideEnabled = Settings.EnableDoubleClickQuickHide;
        _hookService.RightDragCreateEnabled = Settings.EnableRightDragCreateFence;
        _hookService.FencesHidden = Settings.AreFencesHidden;
        WireRightDragCreate();
        _hookService.BlankDesktopDoubleClicked += () =>
            Application.Current?.Dispatcher.BeginInvoke(ToggleQuickHide);
        _hookService.DesktopShellActivated += () =>
            Application.Current?.Dispatcher.BeginInvoke(RaiseAllAboveDesktopShell);
        _hookService.ExternalWindowActivated += () =>
            Application.Current?.Dispatcher.BeginInvoke(OnExternalWindowActivated);
        _hookService.Start();

        _hotkeyService.PeekHotkeyPressed += () =>
            Application.Current?.Dispatcher.BeginInvoke(TogglePeekMode);
        _hotkeyService.QuickSearchHotkeyPressed += () =>
            Application.Current?.Dispatcher.BeginInvoke(ToggleQuickSearch);
        SyncGlobalHotkeys();
        WireTranslationEvents();

        WireTrayEvents();
        _keyboardInputService.KeyPressed += mapping => _petWindow?.NotifyKeyPressed(mapping);
        _keyboardInputService.KeyReleased += mapping => _petWindow?.NotifyKeyReleased(mapping);
        _keyboardInputService.MouseStateChanged += mouseEvent => _petWindow?.NotifyMouseState(mouseEvent);
        RefreshPerformanceMode();
        UpdateTrayMenuState();
        SyncTrayLayoutSnapshots();

        for (int i = 0; i < Settings.Fences.Count; i++)
        {
            CreateAndShowWindow(Settings.Fences[i], entranceDelayMs: i * 55);
        }

        SubscribeDisplayEvents();
        StartReminderTimer();
        SyncDesktopPetState();
        SyncNativeDesktopIconsVisibility();
        UpdateDesktopRuleWatcher();

        bool balloonShown = false;
        if (openSettingsOnStart)
        {
            OpenSettingsWindow();
        }
        else if (isFirstLaunch)
        {
            _trayService.ShowBalloon(
                "DeskCorral 已启动",
                "已创建默认围栏。按 Win+Shift+F 可随时 Peek 呼出围栏，按 Ctrl+Shift+Space 可跨围栏快搜。");
            balloonShown = true;
        }

        // 热键冲突提示优先于性能模式提示（同一时刻只显示一个托盘气泡）
        _startupCompleted = true;
        FencesCollectionChanged += SyncGoogleCalendarSchedule;
        SyncGoogleCalendarSchedule();
        balloonShown |= NotifyHotkeyConflictsIfNeeded();
        if (!balloonShown)
        {
            RefreshPerformanceMode(allowNotice: true);
        }

        if (createFenceAtCursorOnStart)
        {
            Application.Current?.Dispatcher.BeginInvoke(() => CreateFenceAtCursor());
        }
        else if (!Settings.OnboardingCompleted && !openSettingsOnStart)
        {
            Application.Current?.Dispatcher.BeginInvoke(() => OpenOnboardingWindow());
        }

        ScheduleGentleMemoryTrim(delayMs: 10_000, trimWorkingSet: false);
    }

    private void OnProcessExit(object? sender, EventArgs e)
    {
        RestoreNativeDesktopIconsIfNeeded();
    }

    private void WireTrayEvents()
    {
        _trayService.TogglePeekModeRequested += () =>
            Application.Current?.Dispatcher.BeginInvoke(TogglePeekMode);
        _trayService.OpenQuickSearchRequested += () =>
            Application.Current?.Dispatcher.BeginInvoke(OpenQuickSearch);
        _trayService.TogglePrivacyModeRequested += () =>
            Application.Current?.Dispatcher.BeginInvoke(TogglePrivacyMode);
        _trayService.ToggleQuickHideRequested += () =>
            Application.Current?.Dispatcher.BeginInvoke(ToggleQuickHide);
        _trayService.ToggleHideNativeIconsRequested += () =>
            Application.Current?.Dispatcher.BeginInvoke(ToggleHideNativeDesktopIcons);
        _trayService.NewCustomFenceRequested += () =>
            Application.Current?.Dispatcher.BeginInvoke(() => PromptCreateCustomFence());
        _trayService.NewFolderPortalRequested += () =>
            Application.Current?.Dispatcher.BeginInvoke(PromptCreateFolderPortal);
        _trayService.NewClockFenceRequested += () =>
            Application.Current?.Dispatcher.BeginInvoke(() => CreateClockFence());
        _trayService.NewMemoFenceRequested += () =>
            Application.Current?.Dispatcher.BeginInvoke(() => CreateMemoFence());
        _trayService.NewAgendaFenceRequested += () =>
            Application.Current?.Dispatcher.BeginInvoke(() => CreateAgendaFence());
        _trayService.AutoArrangeRequested += () =>
            Application.Current?.Dispatcher.BeginInvoke(AutoArrangeFences);
        _trayService.RunAutoRulesRequested += () =>
            Application.Current?.Dispatcher.BeginInvoke(() => RunAutoRulesOnDesktop(showNotification: true));
        _trayService.SaveLayoutSnapshotRequested += () =>
            Application.Current?.Dispatcher.BeginInvoke(() => PromptSaveLayoutSnapshot());
        _trayService.ApplyLayoutSnapshotRequested += id =>
            Application.Current?.Dispatcher.BeginInvoke(() => ApplyLayoutSnapshot(id));
        _trayService.RescueOffScreenFencesRequested += () =>
            Application.Current?.Dispatcher.BeginInvoke(() => ClampAllFencesToVisibleMonitors(showNotification: true));
        _trayService.ToggleLockAllRequested += () =>
            Application.Current?.Dispatcher.BeginInvoke(ToggleLockAll);
        _trayService.TogglePetRequested += () =>
            Application.Current?.Dispatcher.BeginInvoke(ToggleDesktopPet);
        _trayService.TogglePetClickThroughRequested += () =>
            Application.Current?.Dispatcher.BeginInvoke(TogglePetClickThrough);
        _trayService.ToggleTranslationRequested += () =>
            Application.Current?.Dispatcher.BeginInvoke(ToggleTranslationEnabled);
        _trayService.TogglePerformanceModeRequested += () =>
            Application.Current?.Dispatcher.BeginInvoke(TogglePerformanceModeFromTray);
        _trayService.OpenSettingsRequested += () =>
            Application.Current?.Dispatcher.BeginInvoke(() => OpenSettingsWindow());
        _trayService.OpenConfigFolderRequested += () =>
        {
            if (Directory.Exists(_storage.ConfigDirectory))
                Win32Interop.OpenWithShell(_storage.ConfigDirectory);
        };
        _trayService.ExitRequested += () =>
            Application.Current?.Dispatcher.BeginInvoke(() => Application.Current.Shutdown());
    }

    private void CreateAndShowWindow(FenceData data, int entranceDelayMs = 0)
    {
        var window = new FenceWindow(data, this);
        _windows[data.Id] = window;
        window.Show();

        if (Settings.AreFencesHidden)
        {
            window.SetQuickHidden(true, animate: false);
        }
        else
        {
            window.PlayEntranceAnimation(entranceDelayMs);
        }
        SyncEdgeDockFullscreenTimer();
    }

    public void PromptCreateCustomFence(Window? owner = null)
    {
        var dialog = new InputDialog("新建自定义围栏", "请输入围栏名称：", "新围栏", owner);
        if (dialog.ShowDialog() == true && !string.IsNullOrWhiteSpace(dialog.InputText))
        {
            CreateCustomFence(dialog.InputText.Trim());
        }
    }

    public void PromptCreateFolderPortal()
    {
        var browser = new OpenFolderDialog
        {
            Title = "选择要实时映射为桌面传送门的文件夹"
        };

        if (browser.ShowDialog() == true && Directory.Exists(browser.FolderName))
        {
            string selectedPath = browser.FolderName;
            string folderName = Path.GetFileName(selectedPath.TrimEnd(Path.DirectorySeparatorChar));
            if (string.IsNullOrWhiteSpace(folderName))
                folderName = selectedPath;

            CreateFolderPortal(folderName, selectedPath);
        }
    }

    public FenceData CreateCustomFence(string title, Rect? bounds = null) =>
        CreateCustomFenceCore(title, bounds, initialPaths: null);

    private FenceData CreateCustomFenceCore(string title, Rect? bounds, IReadOnlyList<string>? initialPaths)
    {
        var pos = GetNextCascadePosition();
        var fence = new FenceData
        {
            Title = title,
            Kind = FenceKind.Custom,
            Left = pos.X,
            Top = pos.Y,
            Width = 368,
            Height = 256,
            TintColor = !string.IsNullOrWhiteSpace(Settings.DefaultTintColor) ? Settings.DefaultTintColor : "#151A24",
            HeaderColor = !string.IsNullOrWhiteSpace(Settings.DefaultHeaderColor) ? Settings.DefaultHeaderColor : "#1F293B",
            BackgroundOpacity = Settings.DefaultBackgroundOpacity ?? FencePalette.DefaultOpacity
        };

        ApplyRequestedBounds(fence, bounds);
        if (initialPaths is { Count: > 0 })
        {
            foreach (string path in initialPaths)
            {
                if (string.IsNullOrWhiteSpace(path)) continue;
                bool isDir = Directory.Exists(path);
                if (!isDir && !File.Exists(path)) continue;
                if (FenceItemHelper.ContainsPath(fence.Items, path, recursive: true)) continue;

                string rawName = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                if (string.IsNullOrWhiteSpace(rawName)) rawName = path;
                fence.Items.Add(new FenceItem
                {
                    DisplayName = FolderPortalService.GetFriendlyDisplayName(rawName, isDir),
                    TargetPath = path,
                    IsDirectory = isDir
                });
            }
        }

        Settings.Fences.Add(fence);
        CreateAndShowWindow(fence);
        SaveLayout();
        FencesCollectionChanged?.Invoke();
        return fence;
    }

    public FenceData CreateFolderPortal(string title, string folderPath, Rect? bounds = null)
    {
        var pos = GetNextCascadePosition();
        var fence = new FenceData
        {
            Title = title,
            Kind = FenceKind.FolderPortal,
            PortalPath = folderPath,
            Left = pos.X,
            Top = pos.Y,
            Width = 400,
            Height = 304,
            TintColor = !string.IsNullOrWhiteSpace(Settings.DefaultTintColor) ? Settings.DefaultTintColor : "#141821",
            HeaderColor = !string.IsNullOrWhiteSpace(Settings.DefaultHeaderColor) ? Settings.DefaultHeaderColor : "#242238",
            BackgroundOpacity = Settings.DefaultBackgroundOpacity ?? FencePalette.DefaultOpacity
        };

        ApplyRequestedBounds(fence, bounds);
        Settings.Fences.Add(fence);
        CreateAndShowWindow(fence);
        SaveLayout();
        FencesCollectionChanged?.Invoke();
        return fence;
    }

    public FenceData CreateClockFence(string title = "桌面时钟")
    {
        var pos = GetNextCascadePosition();
        var fence = new FenceData
        {
            Title = title,
            Kind = FenceKind.Clock,
            Left = pos.X,
            Top = pos.Y,
            Width = 336,
            Height = 160,
            TintColor = !string.IsNullOrWhiteSpace(Settings.DefaultTintColor) ? Settings.DefaultTintColor : "#0A0B0E",
            HeaderColor = !string.IsNullOrWhiteSpace(Settings.DefaultHeaderColor) ? Settings.DefaultHeaderColor : "#0A0B0E",
            BackgroundOpacity = Settings.DefaultBackgroundOpacity ?? FencePalette.DefaultOpacity,
            ClockUse24Hour = true,
            ClockShowSeconds = true,
            ClockShowLunarDate = true,
            ClockPureBlackCard = true
        };

        Settings.Fences.Add(fence);
        CreateAndShowWindow(fence);
        SaveLayout();
        FencesCollectionChanged?.Invoke();
        return fence;
    }

    public FenceData CreateMemoFence(string? title = null, MemoMode mode = MemoMode.PlainText, Rect? bounds = null)
    {
        var pos = GetNextCascadePosition();
        int existingMemos = Settings.Fences.Count(f => f.Kind == FenceKind.Memo);
        string resolvedTitle = !string.IsNullOrWhiteSpace(title)
            ? title.Trim()
            : (existingMemos == 0 ? "备忘录" : $"备忘录 {existingMemos + 1}");

        var fence = new FenceData
        {
            Title = resolvedTitle,
            Kind = FenceKind.Memo,
            MemoMode = mode,
            MemoFontSize = 13.5,
            Left = pos.X,
            Top = pos.Y,
            Width = 336,
            Height = 272,
            TintColor = !string.IsNullOrWhiteSpace(Settings.DefaultTintColor) ? Settings.DefaultTintColor : "#1E1B14",
            HeaderColor = !string.IsNullOrWhiteSpace(Settings.DefaultHeaderColor) ? Settings.DefaultHeaderColor : "#2E2718",
            BackgroundOpacity = Settings.DefaultBackgroundOpacity ?? FencePalette.DefaultOpacity
        };

        ApplyRequestedBounds(fence, bounds);
        Settings.Fences.Add(fence);
        CreateAndShowWindow(fence);
        SaveLayout();
        FencesCollectionChanged?.Invoke();
        return fence;
    }

    public void DeleteFence(string fenceId)
    {
        if (_windows.TryGetValue(fenceId, out var window))
        {
            _windows.Remove(fenceId);
            window.CloseSilently();
        }

        Settings.Fences.RemoveAll(f => f.Id == fenceId);
        MemoAttachmentService.DeleteFenceAssets(_storage.ConfigDirectory, fenceId);
        SyncEdgeDockFullscreenTimer();
        SaveLayout();
        FencesCollectionChanged?.Invoke();
    }

    public void ResetFencePosition(string fenceId)
    {
        if (!_windows.TryGetValue(fenceId, out var window)) return;
        if (window.Data.DockEdge != FenceDockEdge.None || window.Data.IsRolledUp)
        {
            window.Data.DockEdge = FenceDockEdge.None;
            window.Data.IsRolledUp = false;
            window.SetDockEdgeFromMenu(FenceDockEdge.None, resetPinned: true);
        }
        var workArea = SystemParameters.WorkArea;
        double left = Math.Round((workArea.Width - window.Data.Width) / 2 + workArea.Left);
        double top = Math.Round((workArea.Height - window.Data.Height) / 2 + workArea.Top);
        window.MoveToPosition(left, top);
        if (Settings.AreFencesHidden)
        {
            ToggleQuickHide();
        }
        SaveLayout();
    }

    public void ToggleQuickHide()
    {
        if (_isPeekModeActive)
        {
            _wasHiddenBeforePeek = false;
            ExitPeekMode();
        }

        Settings.AreFencesHidden = !Settings.AreFencesHidden;
        int idx = 0;
        foreach (var window in _windows.Values)
        {
            window.SetQuickHidden(Settings.AreFencesHidden, animate: true, staggerDelayMs: idx++ * 35);
        }
        SyncNativeDesktopIconsVisibility();
        UpdateTrayMenuState();
        SaveLayout();
    }

    public void TogglePeekMode()
    {
        if (_isPeekModeActive)
            ExitPeekMode();
        else
            EnterPeekMode();
    }

    /// <summary>
    /// 全局 Peek 模式：将所有围栏瞬间置顶浮现在当前工作窗口之上；若围栏处于隐藏态则临时显现。
    /// </summary>
    public void EnterPeekMode()
    {
        if (_disposed || _isPeekModeActive || _windows.Count == 0)
            return;

        _isPeekModeActive = true;
        _peekEnteredTickMs = Environment.TickCount64;
        _wasHiddenBeforePeek = Settings.AreFencesHidden;

        FenceWindow? firstWindow = null;
        int idx = 0;
        foreach (var window in _windows.Values)
        {
            firstWindow ??= window;
            if (_wasHiddenBeforePeek)
            {
                window.SetQuickHidden(false, animate: true, staggerDelayMs: idx++ * 20);
            }
            window.SetPeekTopmost(true);
            window.ApplyVisualStyle(animate: false);
        }

        firstWindow?.Activate();
        UpdateTrayMenuState();
        PeekModeChanged?.Invoke();
    }

    /// <summary>
    /// 退出全局 Peek 模式：所有围栏平滑沉回桌面底层，若呼出前处于 Quick-Hide 则恢复隐藏。
    /// </summary>
    public void ExitPeekMode()
    {
        if (!_isPeekModeActive)
            return;

        _isPeekModeActive = false;
        bool restoreHidden = _wasHiddenBeforePeek && Settings.AreFencesHidden;
        _wasHiddenBeforePeek = false;

        int idx = 0;
        foreach (var window in _windows.Values)
        {
            window.SetPeekTopmost(false);
            if (restoreHidden)
            {
                window.SetQuickHidden(true, animate: true, staggerDelayMs: idx++ * 20);
            }
            else
            {
                window.ApplyVisualStyle(animate: false);
            }
        }

        UpdateTrayMenuState();
        PeekModeChanged?.Invoke();
    }

    private void OnExternalWindowActivated()
    {
        RefreshAllEdgeDockFullscreenSuppression();

        if (!_isPeekModeActive)
            return;

        // 给予热键按下后的短暂宽限期，避免焦点切换瞬间误退 Peek
        if (Environment.TickCount64 - _peekEnteredTickMs < PeekActivationGraceMs)
            return;

        ExitPeekMode();
    }

    public void RefreshAllEdgeDockFullscreenSuppression()
    {
        if (_disposed) return;
        foreach (var window in _windows.Values)
        {
            if (window.IsEdgeDocked)
            {
                window.UpdateFullscreenSuppression();
            }
        }
    }

    /// <summary>
    /// 仅在存在屏幕边缘贴边围栏时启用 1 秒轻量全屏状态轮询，覆盖 F11 原地全屏与退出全屏焦点落回自身窗口的场景；
    /// 无贴边围栏时完全停止，保持 0% 空闲开销。
    /// </summary>
    public void SyncEdgeDockFullscreenTimer()
    {
        if (_disposed || !_windows.Values.Any(w => w.IsEdgeDocked))
        {
            _fullscreenCheckTimer?.Stop();
            return;
        }

        if (_fullscreenCheckTimer == null)
        {
            _fullscreenCheckTimer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromSeconds(1)
            };
            _fullscreenCheckTimer.Tick += (_, _) => RefreshAllEdgeDockFullscreenSuppression();
        }

        if (!_fullscreenCheckTimer.IsEnabled)
        {
            _fullscreenCheckTimer.Start();
        }
    }

    /// <summary>
    /// 切换隐私遮罩模式（投屏/录屏/开会防窥）：隐藏围栏内图标、文件名与备忘录内容，不破坏任何文件。
    /// </summary>
    public void TogglePrivacyMode()
    {
        Settings.PrivacyModeEnabled = !Settings.PrivacyModeEnabled;
        foreach (var window in _windows.Values)
        {
            window.RefreshPrivacyOverlay(animate: true);
        }
        UpdateTrayMenuState();
        SaveLayout();
        PrivacyModeChanged?.Invoke();
    }

    public void ToggleQuickSearch()
    {
        if (_quickSearchWindow != null && _quickSearchWindow.IsVisible)
        {
            _quickSearchWindow.CloseSafely();
            return;
        }
        OpenQuickSearch();
    }

    public void OpenQuickSearch()
    {
        if (_disposed) return;

        if (_quickSearchWindow != null && _quickSearchWindow.IsLoaded)
        {
            _quickSearchWindow.Activate();
            return;
        }

        _quickSearchWindow = new QuickSearchWindow(this);
        _quickSearchWindow.Closed += (_, _) => _quickSearchWindow = null;
        _quickSearchWindow.Show();
        _quickSearchWindow.Activate();
    }

    /// <summary>
    /// 定位并聚焦指定围栏（由跨围栏快搜触发：自动解除隐藏与卷帘折叠、可选下钻到指定子组、可选精准定位备忘录条目或文本并触发微弹跳高亮）。
    /// </summary>
    public void FocusFence(
        string fenceId,
        IReadOnlyList<string>? groupPathIds = null,
        string? memoItemId = null,
        string? memoHighlightText = null)
    {
        if (Settings.AreFencesHidden && !_isPeekModeActive)
        {
            ToggleQuickHide();
        }

        if (_windows.TryGetValue(fenceId, out var window))
        {
            if (groupPathIds != null)
            {
                window.NavigateToGroupPath(groupPathIds);
            }
            window.FlashAttention();
            if (window.Data.Kind == FenceKind.Memo)
            {
                window.FocusMemoTarget(memoItemId, memoHighlightText);
            }
        }
    }

    public void SyncGlobalHotkeys()
    {
        _hotkeyService.UpdatePeekHotkey(Settings.EnablePeekHotkey, Settings.PeekHotkey);
        _hotkeyService.UpdateQuickSearchHotkey(Settings.EnableQuickSearchHotkey, Settings.QuickSearchHotkey);
        UpdateTrayMenuState();
        if (_startupCompleted)
        {
            NotifyHotkeyConflictsIfNeeded();
        }
    }

    private void InitializeDisplayTopologyOnStartup()
    {
        var monitors = Win32Interop.GetAllMonitorWorkAreasDip();
        _currentDisplaySignature = DisplayTopologyHelper.BuildSignature(monitors);

        bool changed = false;
        if (Settings.AutoAdaptDisplayChanges &&
            Settings.DisplayLayouts.TryGetValue(_currentDisplaySignature, out var savedLayout) &&
            savedLayout.Count > 0)
        {
            var updated = DisplayTopologyHelper.ApplySnapshots(Settings.Fences, savedLayout, monitors);
            changed = updated.Count > 0;
        }

        // 启动越界兜底：防止上次在副屏关闭后，本次单屏启动导致围栏遗留在不可见坐标
        foreach (var fence in Settings.Fences)
        {
            var before = new Rect(fence.Left, fence.Top, fence.Width, fence.Height);
            var clamped = DisplayTopologyHelper.ClampBoundsToMonitors(before, monitors);
            if (Math.Abs(clamped.Left - before.Left) > 0.5 ||
                Math.Abs(clamped.Top - before.Top) > 0.5 ||
                Math.Abs(clamped.Width - before.Width) > 0.5 ||
                Math.Abs(clamped.Height - before.Height) > 0.5)
            {
                fence.Left = clamped.Left;
                fence.Top = clamped.Top;
                fence.Width = clamped.Width;
                fence.Height = clamped.Height;
                changed = true;
            }
        }

        if (Settings.AutoAdaptDisplayChanges && !Settings.DisplayLayouts.ContainsKey(_currentDisplaySignature))
        {
            Settings.DisplayLayouts[_currentDisplaySignature] = DisplayTopologyHelper.CaptureSnapshots(Settings.Fences);
            changed = true;
        }

        if (changed)
        {
            _storage.ScheduleSave(Settings);
        }
    }

    private void SubscribeDisplayEvents()
    {
        if (_displayEventsSubscribed) return;
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        _displayEventsSubscribed = true;
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        if (_disposed) return;
        Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            if (_disposed) return;
            if (_displayChangeDebounceTimer == null)
            {
                _displayChangeDebounceTimer = new DispatcherTimer
                {
                    Interval = TimeSpan.FromMilliseconds(450)
                };
                _displayChangeDebounceTimer.Tick += OnDisplayChangeDebounceTick;
            }
            _displayChangeDebounceTimer.Stop();
            _displayChangeDebounceTimer.Start();
        });
    }

    private void OnDisplayChangeDebounceTick(object? sender, EventArgs e)
    {
        _displayChangeDebounceTimer?.Stop();
        if (_disposed) return;

        foreach (var window in _windows.Values)
        {
            window.InvalidateDisplayPerformanceCache();
        }

        // 远程桌面接入/断开会触发显示变化：重新评估性能模式
        RefreshPerformanceMode();
        HandleDisplayTopologyChanged();
    }

    private void HandleDisplayTopologyChanged()
    {
        var monitors = Win32Interop.GetAllMonitorWorkAreasDip();
        string newSig = DisplayTopologyHelper.BuildSignature(monitors);
        string oldSig = _currentDisplaySignature;

        // 无论是否开启自适应都要跟上实际拓扑，否则 IsDisplayTransitionPending 会一直为 true
        _currentDisplaySignature = newSig;

        if (Settings.AutoAdaptDisplayChanges &&
            !string.Equals(newSig, oldSig, StringComparison.Ordinal))
        {
            // 旧拓扑沿用切换前最后一次稳定记录的布局，不再采样此刻已被系统挤压过的坐标
            CancelAutoArrangeAnimation();
            var changedIds = DisplayLayoutCoordinator.ApplyTopologyChange(
                Settings.DisplayLayouts, oldSig, newSig, monitors, Settings.Fences);

            foreach (var fence in Settings.Fences)
            {
                // 系统可能已直接改动窗口实际尺寸，即使数据未变也重新下发一次坐标
                if (_windows.TryGetValue(fence.Id, out var win))
                {
                    win.ApplySnapshotBounds(
                        new Rect(fence.Left, fence.Top, fence.Width, fence.Height),
                        fence.IsRolledUp);
                }
            }

            SyncEdgeDockFullscreenTimer();
            _storage.ScheduleSave(Settings);
            if (changedIds.Count > 0)
            {
                FencesCollectionChanged?.Invoke();
            }
            return;
        }

        // 即使拓扑签名相同（如任务栏高度或缩放调整），仍执行屏外安全兜底
        ClampAllFencesToVisibleMonitors(showNotification: false);
    }

    private int ApplyBoundsSnapshotsInternal(IReadOnlyList<FenceBoundsSnapshot> snapshots, IReadOnlyList<Rect> monitors)
    {
        CancelAutoArrangeAnimation();
        var updatedIds = DisplayTopologyHelper.ApplySnapshots(Settings.Fences, snapshots, monitors);
        foreach (string id in updatedIds)
        {
            if (_windows.TryGetValue(id, out var win))
            {
                win.ApplySnapshotBounds(
                    new Rect(win.Data.Left, win.Data.Top, win.Data.Width, win.Data.Height),
                    win.Data.IsRolledUp);
            }
        }
        SyncEdgeDockFullscreenTimer();
        return updatedIds.Count;
    }

    /// <summary>
    /// 将所有越界或漂移到断开副屏的围栏一键拉回当前可见显示器工作区。
    /// </summary>
    public int ClampAllFencesToVisibleMonitors(bool showNotification = false)
    {
        var monitors = Win32Interop.GetAllMonitorWorkAreasDip();
        int movedCount = 0;

        foreach (var fence in Settings.Fences)
        {
            var before = new Rect(fence.Left, fence.Top, fence.Width, fence.Height);
            var clamped = DisplayTopologyHelper.ClampBoundsToMonitors(before, monitors);
            if (Math.Abs(clamped.Left - before.Left) > 0.5 ||
                Math.Abs(clamped.Top - before.Top) > 0.5 ||
                Math.Abs(clamped.Width - before.Width) > 0.5 ||
                Math.Abs(clamped.Height - before.Height) > 0.5)
            {
                fence.Left = clamped.Left;
                fence.Top = clamped.Top;
                fence.Width = clamped.Width;
                fence.Height = clamped.Height;
                if (_windows.TryGetValue(fence.Id, out var win))
                {
                    win.ApplySnapshotBounds(clamped, fence.IsRolledUp);
                }
                movedCount++;
            }
        }

        if (movedCount > 0)
        {
            SaveLayout();
            FencesCollectionChanged?.Invoke();
        }

        if (showNotification)
        {
            string msg = movedCount > 0
                ? $"已将 {movedCount} 个屏幕外围栏安全拉回当前可见显示器。"
                : "所有围栏均位于当前可见显示器范围内。";
            _trayService.ShowBalloon("屏幕边界校准完成", msg);
        }

        return movedCount;
    }

    public void PromptSaveLayoutSnapshot(Window? owner = null)
    {
        string defaultName = $"布局方案 {Settings.LayoutSnapshots.Count + 1}";
        var dlg = new InputDialog("保存布局快照", "请输入布局方案名称（如：办公双屏 / 笔记本单屏）：", defaultName, owner);
        if (dlg.ShowDialog() == true && !string.IsNullOrWhiteSpace(dlg.InputText))
        {
            SaveLayoutSnapshot(dlg.InputText.Trim());
        }
    }

    public LayoutSnapshot SaveLayoutSnapshot(string name)
    {
        string trimmed = string.IsNullOrWhiteSpace(name)
            ? $"布局方案 {Settings.LayoutSnapshots.Count + 1}"
            : name.Trim();

        var monitors = Win32Interop.GetAllMonitorWorkAreasDip();
        string sig = DisplayTopologyHelper.BuildSignature(monitors);
        var bounds = DisplayTopologyHelper.CaptureSnapshots(Settings.Fences);

        var existing = Settings.LayoutSnapshots.FirstOrDefault(s =>
            string.Equals(s.Name, trimmed, StringComparison.OrdinalIgnoreCase));

        LayoutSnapshot snapshot;
        if (existing != null)
        {
            existing.DisplaySignature = sig;
            existing.CreatedAtUtc = DateTime.UtcNow;
            existing.Fences = bounds;
            snapshot = existing;
        }
        else
        {
            snapshot = new LayoutSnapshot
            {
                Name = trimmed,
                DisplaySignature = sig,
                CreatedAtUtc = DateTime.UtcNow,
                Fences = bounds
            };
            Settings.LayoutSnapshots.Insert(0, snapshot);
            if (Settings.LayoutSnapshots.Count > MaxNamedLayoutSnapshots)
            {
                Settings.LayoutSnapshots.RemoveRange(
                    MaxNamedLayoutSnapshots,
                    Settings.LayoutSnapshots.Count - MaxNamedLayoutSnapshots);
            }
        }

        SaveLayout();
        SyncTrayLayoutSnapshots();
        LayoutSnapshotsChanged?.Invoke();
        return snapshot;
    }

    public bool ApplyLayoutSnapshot(string snapshotId)
    {
        var snapshot = Settings.LayoutSnapshots.FirstOrDefault(s =>
            string.Equals(s.Id, snapshotId, StringComparison.Ordinal));
        if (snapshot == null)
            return false;

        if (Settings.AreFencesHidden)
        {
            ToggleQuickHide();
        }

        var monitors = Win32Interop.GetAllMonitorWorkAreasDip();
        ApplyBoundsSnapshotsInternal(snapshot.Fences, monitors);
        SaveLayout();
        FencesCollectionChanged?.Invoke();
        return true;
    }

    public bool DeleteLayoutSnapshot(string snapshotId)
    {
        int removed = Settings.LayoutSnapshots.RemoveAll(s =>
            string.Equals(s.Id, snapshotId, StringComparison.Ordinal));
        if (removed == 0)
            return false;

        SaveLayout();
        SyncTrayLayoutSnapshots();
        LayoutSnapshotsChanged?.Invoke();
        return true;
    }

    private void SyncTrayLayoutSnapshots()
    {
        var items = Settings.LayoutSnapshots
            .Select(s => (s.Id, s.Name))
            .ToList();
        _trayService.UpdateLayoutSnapshots(items);
    }

    private void RecordCurrentDisplayLayout()
    {
        if (!Settings.AutoAdaptDisplayChanges || _windows.Count == 0 || string.IsNullOrWhiteSpace(_currentDisplaySignature))
            return;

        // 分辨率切换的防抖窗口内（实际拓扑已变、尚未处理）不记录，避免被动挤压污染旧拓扑布局
        string liveSig = DisplayTopologyHelper.BuildSignature(Win32Interop.GetAllMonitorWorkAreasDip());
        DisplayLayoutCoordinator.TryRecordStableLayout(
            Settings.DisplayLayouts, _currentDisplaySignature, liveSig, Settings.Fences);
    }

    /// <summary>
    /// 显示拓扑已变化但尚未完成自适应处理（DisplaySettingsChanged 防抖期间）。
    /// 期间由系统引起的窗口尺寸变化属于被动变化，不应回写围栏数据。
    /// </summary>
    public bool IsDisplayTransitionPending =>
        DisplayLayoutCoordinator.IsTransitionPending(
            _currentDisplaySignature,
            DisplayTopologyHelper.BuildSignature(Win32Interop.GetAllMonitorWorkAreasDip()));

    public void ToggleHideNativeDesktopIcons()
    {
        Settings.HideNativeDesktopIconsWhileRunning = !Settings.HideNativeDesktopIconsWhileRunning;
        SyncNativeDesktopIconsVisibility();
        UpdateTrayMenuState();
        SaveLayout();
    }

    public void ToggleLockAll()
    {
        Settings.LockAllFences = !Settings.LockAllFences;
        foreach (var window in _windows.Values)
        {
            window.RefreshInteractionState();
        }
        UpdateTrayMenuState();
        SaveLayout();
    }

    public void ToggleDesktopPet()
    {
        Settings.Pet ??= new PetSettings();
        Settings.Pet.Enabled = !Settings.Pet.Enabled;
        ApplyPetSettingsChanged();
    }

    public void TogglePetClickThrough()
    {
        Settings.Pet ??= new PetSettings();
        Settings.Pet.ClickThrough = !Settings.Pet.ClickThrough;
        ApplyPetSettingsChanged();
    }

    public void ResetDesktopPetPosition()
    {
        Settings.Pet ??= new PetSettings();
        if (_petWindow != null)
        {
            _petWindow.ResetToDefaultPosition();
        }
        else
        {
            Settings.Pet.Left = null;
            Settings.Pet.Top = null;
            SaveLayout();
            PetSettingsChanged?.Invoke();
        }
    }

    public void ApplyPetSettingsChanged()
    {
        Settings.Pet ??= new PetSettings();
        Settings.Pet.Normalize();
        SyncDesktopPetState();
        UpdateTrayMenuState();
        SaveLayout();
        PetSettingsChanged?.Invoke();
    }

    private void SyncDesktopPetState()
    {
        Settings.Pet ??= new PetSettings();
        Settings.Pet.Normalize();

        if (Settings.Pet.Enabled)
        {
            if (_petWindow == null)
            {
                _petWindow = new DesktopPetWindow(
                    Settings.Pet,
                    onSettingsMutated: () =>
                    {
                        UpdateTrayMenuState();
                        SaveLayout();
                        PetSettingsChanged?.Invoke();
                    },
                    onHideRequested: () =>
                    {
                        Settings.Pet.Enabled = false;
                        ApplyPetSettingsChanged();
                    },
                    onOpenSettingsRequested: () => OpenSettingsWindow(selectPetSection: true));
                _petWindow.ApplyPerformanceMode(IsPerformanceModeActive);
                _petWindow.Show();
            }
            else
            {
                _petWindow.ApplySettings();
            }

            _keyboardInputService.Start(trackMouse: Settings.Pet.ShowMouseCompanion);
        }
        else
        {
            _keyboardInputService.Stop();
            if (_petWindow != null)
            {
                _petWindow.CloseSilently();
                _petWindow = null;
            }
        }
    }

    private void UpdateTrayMenuState()
    {
        Settings.Pet ??= new PetSettings();
        Settings.Translation ??= new TranslationSettings();
        _hookService.FencesHidden = Settings.AreFencesHidden;
        _trayService.UpdateMenuState(
            Settings.AreFencesHidden,
            Settings.LockAllFences,
            Settings.HideNativeDesktopIconsWhileRunning,
            Settings.EnableDoubleClickQuickHide,
            Settings.Pet.Enabled,
            Settings.Pet.ClickThrough,
            _isPeekModeActive,
            Settings.EnablePeekHotkey ? Settings.PeekHotkey : null,
            Settings.EnableQuickSearchHotkey ? Settings.QuickSearchHotkey : null,
            Settings.PrivacyModeEnabled,
            IsPerformanceModeActive,
            IsPerformanceModeAutoEnabled,
            Settings.Translation.Enabled);
    }

    /// <summary>
    /// 统一计算并同步 Windows 系统原生桌面图标的可见性。
    /// </summary>
    public void SyncNativeDesktopIconsVisibility()
    {
        bool shouldHide = Settings.HideNativeDesktopIconsWhileRunning ||
                          (Settings.AreFencesHidden && Settings.QuickHideIncludesDesktopIcons);
        Win32Interop.SetDesktopIconsVisible(!shouldHide);
    }

    private void RestoreNativeDesktopIconsIfNeeded()
    {
        if (_nativeIconsWereVisibleOnStartup)
        {
            Win32Interop.SetDesktopIconsVisible(true);
        }
    }

    /// <summary>
    /// 按 Win+D 显示桌面时，把所有未隐藏的围栏浮到桌面壳层之上。
    /// </summary>
    public void RaiseAllAboveDesktopShell()
    {
        _petWindow?.RaiseAboveDesktopShellIfPinnedToDesktop();

        if (Settings.AreFencesHidden) return;
        foreach (var window in _windows.Values)
        {
            if (window.IsEdgeDocked)
            {
                window.UpdateFullscreenSuppression();
            }
            window.RaiseAboveDesktopShell();
        }
    }

    public IEnumerable<Rect> GetOtherFenceRects(string excludeFenceId)
    {
        foreach (var (id, window) in _windows)
        {
            if (id == excludeFenceId || !window.IsVisible || window.IsEdgeDocked) continue;
            yield return new Rect(window.Left, window.Top, window.ActualWidth, window.ActualHeight);
        }
    }

    private sealed class AutoArrangeTrack
    {
        public required FenceWindow Window { get; init; }
        public required Rect Start { get; init; }
        public required Rect Target { get; init; }
        public required double TargetExpandedHeight { get; init; }
        public required double DelayMs { get; init; }
        public bool Finished { get; set; }
        public bool HasLastOp { get; set; }
        public Win32Interop.WindowBoundsOp LastOp { get; set; }
    }

    private void CancelAutoArrangeAnimation()
    {
        if (_autoArrangeRenderHandler != null)
        {
            CompositionTarget.Rendering -= _autoArrangeRenderHandler;
            _autoArrangeRenderHandler = null;
            foreach (var win in _windows.Values)
            {
                win.SetFastBackdropDuringMotion(false);
            }
        }
    }

    /// <summary>
    /// 一键将当前所有围栏整齐排布在桌面工作区网格中：
    /// 单一 VSync (CompositionTarget.Rendering) 驱动 + BeginDeferWindowPos 整批原子提交，60/120/144Hz 满帧丝滑。
    /// </summary>
    public void AutoArrangeFences()
    {
        if (_windows.Count == 0) return;

        CancelAutoArrangeAnimation();

        var specs = _windows.Values
            .Where(w => !w.IsEdgeDocked)
            .Select(w => new FenceLayoutEngine.TileFenceSpec(w.Data.Id, w.GetCurrentEffectiveBounds(), w.Data.IsRolledUp))
            .ToList();
        if (specs.Count == 0) return;

        var workArea = SystemParameters.WorkArea;
        int gap = Math.Clamp(Settings.LayoutGap, 4, 32);
        var layout = FenceLayoutEngine.ComputeAutoTileLayout(specs, workArea, outerMargin: 18, gap: gap);

        if (Settings.AreFencesHidden)
        {
            ToggleQuickHide();
        }

        var tracks = new List<AutoArrangeTrack>(layout.Count);
        int idx = 0;
        foreach (var (id, bounds) in layout)
        {
            if (!_windows.TryGetValue(id, out var win)) continue;
            win.CancelActiveGeometryAnimations();

            double targetLeft = Math.Round(bounds.Left);
            double targetTop = Math.Round(bounds.Top);
            double targetW = Math.Max(FenceLayoutEngine.DefaultMinWidth, Math.Round(bounds.Width));
            double targetExpandedH = Math.Max(FenceLayoutEngine.DefaultMinHeight, Math.Round(bounds.Height));
            double targetH = win.Data.IsRolledUp ? 36.0 : targetExpandedH;

            tracks.Add(new AutoArrangeTrack
            {
                Window = win,
                Start = win.GetCurrentEffectiveBounds(),
                Target = new Rect(targetLeft, targetTop, targetW, targetH),
                TargetExpandedHeight = targetExpandedH,
                DelayMs = idx++ * 36.0
            });
        }

        if (tracks.Count == 0) return;

        foreach (var tr in tracks)
        {
            tr.Window.SetFastBackdropDuringMotion(true);
        }

        const double durationMs = 340.0;
        var sw = Stopwatch.StartNew();
        TimeSpan lastRenderTime = TimeSpan.MinValue;
        var batchOps = new List<Win32Interop.WindowBoundsOp>(tracks.Count);
        var activeFrameWindows = new List<(FenceWindow Window, Rect Rect, bool Persist)>(tracks.Count);

        EventHandler? handler = null;
        handler = (_, args) =>
        {
            if (_disposed)
            {
                CancelAutoArrangeAnimation();
                return;
            }

            if (args is RenderingEventArgs rea)
            {
                if (rea.RenderingTime == lastRenderTime) return;
                lastRenderTime = rea.RenderingTime;
            }

            double nowMs = sw.Elapsed.TotalMilliseconds;
            batchOps.Clear();
            activeFrameWindows.Clear();
            bool allFinished = true;

            foreach (var tr in tracks)
            {
                if (tr.Finished) continue;

                double elapsed = nowMs - tr.DelayMs;
                if (elapsed < 0)
                {
                    allFinished = false;
                    continue;
                }

                double t = Math.Min(1.0, elapsed / durationMs);
                double ease = FenceWindow.EaseOutSoftBack(t);
                bool done = t >= 1.0;

                Rect stepRect = done
                    ? tr.Target
                    : new Rect(
                        tr.Start.Left + (tr.Target.Left - tr.Start.Left) * ease,
                        tr.Start.Top + (tr.Target.Top - tr.Start.Top) * ease,
                        Math.Max(FenceLayoutEngine.DefaultMinWidth, tr.Start.Width + (tr.Target.Width - tr.Start.Width) * ease),
                        Math.Max(36.0, tr.Start.Height + (tr.Target.Height - tr.Start.Height) * ease));

                if (tr.Window.NativeHandle != IntPtr.Zero)
                {
                    var op = tr.Window.ComputeDeviceBoundsOp(stepRect);
                    bool changed = !tr.HasLastOp ||
                                   done ||
                                   op.X != tr.LastOp.X ||
                                   op.Y != tr.LastOp.Y ||
                                   op.Width != tr.LastOp.Width ||
                                   op.Height != tr.LastOp.Height;
                    if (changed)
                    {
                        tr.HasLastOp = true;
                        tr.LastOp = op;
                        tr.Window.BeginExternalBoundsUpdate();
                        batchOps.Add(op);
                        activeFrameWindows.Add((tr.Window, done ? new Rect(tr.Target.Left, tr.Target.Top, tr.Target.Width, tr.TargetExpandedHeight) : stepRect, done));
                    }
                }
                else
                {
                    tr.Window.ApplyProgrammaticBounds(stepRect);
                }

                if (done)
                {
                    tr.Finished = true;
                }
                else
                {
                    allFinished = false;
                }
            }

            if (batchOps.Count > 0)
            {
                Win32Interop.ApplyWindowBoundsBatch(CollectionsMarshal.AsSpan(batchOps));
                foreach (var (win, rect, persist) in activeFrameWindows)
                {
                    win.EndExternalBoundsUpdate(rect, persistToData: persist);
                    if (persist)
                    {
                        win.PlaySnapSettleBounce();
                    }
                }
            }

            if (allFinished)
            {
                CancelAutoArrangeAnimation();
                SaveLayout();
                FencesCollectionChanged?.Invoke();
            }
        };

        _autoArrangeRenderHandler = handler;
        CompositionTarget.Rendering += handler;
    }

    private AlignmentGuideOverlayWindow EnsureGuideOverlay()
    {
        _guideOverlay ??= new AlignmentGuideOverlayWindow();
        return _guideOverlay;
    }

    public void HideAlignmentGuides()
    {
        _guideOverlay?.HideGuides();
    }

    /// <summary>
    /// 拍摄拖动会话开始时其他静止围栏的参考矩形快照，避免 120Hz 拖动期每帧重复 GetWindowRect 与 List 分配。
    /// </summary>
    public List<Rect> CaptureOtherFenceRectsInReferenceDip(string excludeFenceId, double refScale)
    {
        double invScale = refScale > 0 ? 1.0 / refScale : 1.0;
        var list = new List<Rect>(Math.Max(0, _windows.Count - 1));
        foreach (var rect in GetOtherFenceRectsInReferenceDip(excludeFenceId, invScale))
        {
            list.Add(rect);
        }
        return list;
    }

    /// <summary>
    /// 实时拖动磁吸对齐（物理像素统一换算至单一参考 DPI，彻底消除多屏混合 DPI 拖动跳变与参考线偏移）。
    /// </summary>
    public SnapGeometryHelper.SnapMoveResult ResolveLiveDragPhysical(
        string movingFenceId,
        Rect rawRectRefDip,
        double refScale,
        Win32Interop.RECT virtualScreenPx,
        bool applyGridFallback,
        IReadOnlyList<Rect>? cachedOthersRefDip = null,
        Win32Interop.RECT? preferredMonitorPx = null)
    {
        double invScale = refScale > 0 ? 1.0 / refScale : 1.0;
        var others = cachedOthersRefDip ?? CaptureOtherFenceRectsInReferenceDip(movingFenceId, refScale);
        var virtualWorkArea = new Rect(
            virtualScreenPx.Left * invScale,
            virtualScreenPx.Top * invScale,
            Math.Max(1, virtualScreenPx.Right - virtualScreenPx.Left) * invScale,
            Math.Max(1, virtualScreenPx.Bottom - virtualScreenPx.Top) * invScale);

        int gap = Math.Clamp(Settings.LayoutGap, 4, 32);
        var result = SnapGeometryHelper.SnapMoveWithGuides(
            rawRectRefDip,
            others,
            virtualWorkArea,
            Settings.EnableSnapToGrid,
            Settings.GridSize,
            gap: gap,
            applyGridFallback: applyGridFallback);

        if (!applyGridFallback && Settings.EnableSnapToGrid && result.Guides.Count > 0)
        {
            EnsureGuideOverlay().ShowGuidesScaled(result.Guides, refScale, virtualScreenPx, preferredMonitorPx);
        }
        else
        {
            HideAlignmentGuides();
        }

        return result;
    }

    private IEnumerable<Rect> GetOtherFenceRectsInReferenceDip(string excludeFenceId, double invRefScale)
    {
        foreach (var (id, window) in _windows)
        {
            if (id == excludeFenceId || !window.IsVisible || window.IsEdgeDocked) continue;
            if (window.NativeHandle != IntPtr.Zero && Win32Interop.GetWindowRect(window.NativeHandle, out var px))
            {
                yield return new Rect(
                    px.Left * invRefScale,
                    px.Top * invRefScale,
                    Math.Max(1, px.Right - px.Left) * invRefScale,
                    Math.Max(1, px.Bottom - px.Top) * invRefScale);
            }
            else
            {
                yield return new Rect(window.Left, window.Top, window.ActualWidth, window.ActualHeight);
            }
        }
    }

    /// <summary>
    /// 缩放会话开始（WM_ENTERSIZEMOVE）：拍摄所有围栏的初始几何快照与显示参数，保证全程可逆、零累计漂移、零逐帧堆分配。
    /// </summary>
    public void BeginResizeSession(string resizedFenceId)
    {
        CancelAutoArrangeAnimation();
        StopResizeFlushLoop();
        var snapshot = new Dictionary<string, Rect>(StringComparer.Ordinal);
        var rolledUp = new HashSet<string>(StringComparer.Ordinal);

        foreach (var (id, win) in _windows)
        {
            if (!win.IsVisible || win.IsEdgeDocked) continue;
            if (id != resizedFenceId && (win.Data.IsLocked || Settings.LockAllFences)) continue;

            snapshot[id] = win.GetCurrentEffectiveBounds();
            if (win.Data.IsRolledUp)
            {
                rolledUp.Add(id);
            }
            if (id != resizedFenceId && Settings.EnableCooperativeResize)
            {
                win.SetFastBackdropDuringMotion(true);
            }
        }

        _resizeSnapshot = snapshot;
        _resizeRolledUpIds = rolledUp;
        _resizeEdgesBrokenFree = SnapGeometryHelper.ResizeEdges.None;
        _resizePendingNeighborBounds.Clear();
        _resizePendingGuides.Clear();
        _resizeHasPendingCommit = false;
        _resizePendingGuidesDirty = false;
        _resizeLastCommitTicks = 0;

        IntPtr targetHwnd = _windows.TryGetValue(resizedFenceId, out var resizedWin) ? resizedWin.NativeHandle : IntPtr.Zero;
        int displayHz = Win32Interop.GetDisplayRefreshRateHz(targetHwnd);
        _resizeMinCommitIntervalMs = RenderPerformancePolicy.ComputeMinFrameIntervalMs(displayHz);
        _resizeVirtualScreenPx = Win32Interop.GetVirtualScreenPhysicalRect();
        _resizeMonitorPx = Win32Interop.GetMonitorPhysicalRect(targetHwnd);
        _resizeRefScale = resizedWin != null
            ? VisualTreeHelper.GetDpi(resizedWin).DpiScaleX
            : Win32Interop.GetPrimaryDpiScale();
        if (_resizeRefScale <= 0) _resizeRefScale = 1.0;

        if (snapshot.TryGetValue(resizedFenceId, out var initSelf))
        {
            _resizeWorkArea = GetWorkAreaForRect(initSelf);
        }
        else
        {
            _resizeWorkArea = SystemParameters.WorkArea;
        }

        StartResizeFlushLoop();
    }

    private void StartResizeFlushLoop()
    {
        StopResizeFlushLoop();
        _resizeLastFlushRenderTime = TimeSpan.MinValue;
        _resizeFlushRenderHandler = OnResizeFlushRendering;
        CompositionTarget.Rendering += _resizeFlushRenderHandler;
    }

    private void StopResizeFlushLoop()
    {
        if (_resizeFlushRenderHandler != null)
        {
            CompositionTarget.Rendering -= _resizeFlushRenderHandler;
            _resizeFlushRenderHandler = null;
        }
        _resizeLastFlushRenderTime = TimeSpan.MinValue;
    }

    private void OnResizeFlushRendering(object? sender, EventArgs e)
    {
        if (!_resizeHasPendingCommit || _disposed) return;

        if (e is RenderingEventArgs rea)
        {
            if (rea.RenderingTime == _resizeLastFlushRenderTime) return;
            _resizeLastFlushRenderTime = rea.RenderingTime;
        }

        FlushPendingResizeCommit(Stopwatch.GetTimestamp(), updateGuides: true);
    }

    private void FlushPendingResizeCommit(long nowTicks, bool updateGuides)
    {
        _resizeLastCommitTicks = nowTicks;
        _resizeHasPendingCommit = false;

        if (_resizePendingNeighborBounds.Count > 0)
        {
            _resizeBatchOps.Clear();
            _resizeUpdatedNeighbors.Clear();

            foreach (var (id, targetBounds) in _resizePendingNeighborBounds)
            {
                if (!_windows.TryGetValue(id, out var win)) continue;
                var cur = win.GetCurrentEffectiveBounds();
                if (Math.Abs(cur.Left - targetBounds.Left) <= 0.5 &&
                    Math.Abs(cur.Top - targetBounds.Top) <= 0.5 &&
                    Math.Abs(cur.Width - targetBounds.Width) <= 0.5 &&
                    Math.Abs(cur.Height - targetBounds.Height) <= 0.5)
                {
                    continue;
                }

                double l = Math.Round(targetBounds.Left);
                double t = Math.Round(targetBounds.Top);
                double w = Math.Max(FenceLayoutEngine.DefaultMinWidth, Math.Round(targetBounds.Width));
                double expandedH = Math.Max(FenceLayoutEngine.DefaultMinHeight, Math.Round(targetBounds.Height));
                double actualH = win.Data.IsRolledUp ? 36.0 : expandedH;

                if (win.NativeHandle != IntPtr.Zero)
                {
                    win.BeginExternalBoundsUpdate();
                    _resizeBatchOps.Add(win.ComputeDeviceBoundsOp(new Rect(l, t, w, actualH)));
                    _resizeUpdatedNeighbors.Add((win, new Rect(l, t, w, expandedH)));
                }
                else
                {
                    win.ApplyProgrammaticBounds(targetBounds);
                }
            }

            _resizePendingNeighborBounds.Clear();

            if (_resizeBatchOps.Count > 0)
            {
                Win32Interop.ApplyWindowBoundsBatch(CollectionsMarshal.AsSpan(_resizeBatchOps));
                for (int i = 0; i < _resizeUpdatedNeighbors.Count; i++)
                {
                    var (win, b) = _resizeUpdatedNeighbors[i];
                    win.EndExternalBoundsUpdate(b, persistToData: true);
                }
            }
        }

        if (updateGuides && _resizePendingGuidesDirty)
        {
            _resizePendingGuidesDirty = false;
            if (Settings.EnableSnapToGrid && _resizePendingGuides.Count > 0)
            {
                EnsureGuideOverlay().ShowGuidesScaled(_resizePendingGuides, _resizeRefScale, _resizeVirtualScreenPx, _resizeMonitorPx);
            }
            else
            {
                HideAlignmentGuides();
            }
        }
    }

    /// <summary>
    /// 缩放会话中逐帧求解（WM_SIZING）：
    /// 1) 同步返回主拖动围栏的精确磁吸与限位矩形，保证鼠标跟手零延迟；
    /// 2) 复用预分配缓冲并将相邻围栏 BeginDeferWindowPos 批提交与参考线更新严格按显示器 Hz 节流 + VSync 尾帧冲刷，
    ///    防止 500–1000Hz 高回报率鼠标超额轰炸 DWM 导致掉帧。
    /// </summary>
    public Rect ResolveLiveResize(string resizedFenceId, SnapGeometryHelper.ResizeEdges activeEdges, Rect rawRect)
    {
        if (_resizeSnapshot == null || !_resizeSnapshot.ContainsKey(resizedFenceId))
        {
            BeginResizeSession(resizedFenceId);
        }

        var snapshot = _resizeSnapshot!;
        var initSelf = snapshot[resizedFenceId];
        int gap = Math.Clamp(Settings.LayoutGap, 4, 32);

        // 记录哪些拖动边已经脱离起始位置 > 吸附阈值（脱离后再拖回来才会柔和磁吸，起步不卡手）
        const double breakFreeDist = SnapGeometryHelper.LiveSnapThreshold + 2.0;
        if (activeEdges.HasFlag(SnapGeometryHelper.ResizeEdges.Right) && Math.Abs(rawRect.Right - initSelf.Right) > breakFreeDist)
            _resizeEdgesBrokenFree |= SnapGeometryHelper.ResizeEdges.Right;
        if (activeEdges.HasFlag(SnapGeometryHelper.ResizeEdges.Left) && Math.Abs(rawRect.Left - initSelf.Left) > breakFreeDist)
            _resizeEdgesBrokenFree |= SnapGeometryHelper.ResizeEdges.Left;
        if (activeEdges.HasFlag(SnapGeometryHelper.ResizeEdges.Bottom) && Math.Abs(rawRect.Bottom - initSelf.Bottom) > breakFreeDist)
            _resizeEdgesBrokenFree |= SnapGeometryHelper.ResizeEdges.Bottom;
        if (activeEdges.HasFlag(SnapGeometryHelper.ResizeEdges.Top) && Math.Abs(rawRect.Top - initSelf.Top) > breakFreeDist)
            _resizeEdgesBrokenFree |= SnapGeometryHelper.ResizeEdges.Top;

        // 1) 对齐磁吸候选：复用缓冲，零逐帧列表分配
        _resizeAlignTargets.Clear();
        foreach (var (id, rect) in snapshot)
        {
            if (id == resizedFenceId) continue;
            if (Settings.EnableCooperativeResize && IsCoupledAlongActiveEdges(initSelf, rawRect, rect, activeEdges))
                continue;
            _resizeAlignTargets.Add(rect);
        }

        Rect candidateRect = rawRect;
        if (Settings.EnableSnapToGrid && _resizeAlignTargets.Count > 0)
        {
            var snapRes = SnapGeometryHelper.SnapResizeWithGuides(
                rawRect, activeEdges, _resizeAlignTargets, enableSnap: true, gap: gap);
            double cLeft = snapRes.Bounds.Left;
            double cRight = snapRes.Bounds.Right;
            double cTop = snapRes.Bounds.Top;
            double cBottom = snapRes.Bounds.Bottom;

            // 起步阶段如果某条边被磁吸拉回起始原位，则放行原始拖动位置，彻底消除起步粘滞感
            if (activeEdges.HasFlag(SnapGeometryHelper.ResizeEdges.Right) &&
                !_resizeEdgesBrokenFree.HasFlag(SnapGeometryHelper.ResizeEdges.Right) &&
                Math.Abs(cRight - initSelf.Right) <= 1.5)
                cRight = rawRect.Right;

            if (activeEdges.HasFlag(SnapGeometryHelper.ResizeEdges.Left) &&
                !_resizeEdgesBrokenFree.HasFlag(SnapGeometryHelper.ResizeEdges.Left) &&
                Math.Abs(cLeft - initSelf.Left) <= 1.5)
                cLeft = rawRect.Left;

            if (activeEdges.HasFlag(SnapGeometryHelper.ResizeEdges.Bottom) &&
                !_resizeEdgesBrokenFree.HasFlag(SnapGeometryHelper.ResizeEdges.Bottom) &&
                Math.Abs(cBottom - initSelf.Bottom) <= 1.5)
                cBottom = rawRect.Bottom;

            if (activeEdges.HasFlag(SnapGeometryHelper.ResizeEdges.Top) &&
                !_resizeEdgesBrokenFree.HasFlag(SnapGeometryHelper.ResizeEdges.Top) &&
                Math.Abs(cTop - initSelf.Top) <= 1.5)
                cTop = rawRect.Top;

            candidateRect = new Rect(
                cLeft,
                cTop,
                Math.Max(FenceLayoutEngine.DefaultMinWidth, cRight - cLeft),
                Math.Max(FenceLayoutEngine.DefaultMinHeight, cBottom - cTop));
        }

        // 2) 2D 快照弹性联动缩放：写入待提交队列
        Rect finalRect = candidateRect;
        if (Settings.EnableCooperativeResize && snapshot.Count > 1)
        {
            var solution = FenceLayoutEngine.SolveCooperativeResizeFromSnapshot(
                resizedFenceId,
                activeEdges,
                candidateRect,
                snapshot,
                _resizeRolledUpIds,
                _resizeWorkArea,
                gap: gap);

            finalRect = solution.ClampedDraggedRect;

            if (solution.NeighborUpdates.Count > 0)
            {
                foreach (var (id, targetBounds) in solution.NeighborUpdates)
                {
                    _resizePendingNeighborBounds[id] = targetBounds;
                }
                _resizeHasPendingCommit = true;
            }
        }

        // 3) 按最新目标几何汇总对齐参考线（复用列表），并按显示器 Hz 节奏批提交至 DWM
        if (Settings.EnableSnapToGrid)
        {
            _resizeLiveOthers.Clear();
            foreach (var (id, window) in _windows)
            {
                if (id == resizedFenceId || !window.IsVisible) continue;
                if (_resizePendingNeighborBounds.TryGetValue(id, out var pending))
                {
                    double h = window.Data.IsRolledUp ? 36.0 : pending.Height;
                    _resizeLiveOthers.Add(new Rect(pending.Left, pending.Top, pending.Width, h));
                }
                else
                {
                    _resizeLiveOthers.Add(window.GetCurrentEffectiveBounds());
                }
            }

            var guides = SnapGeometryHelper.CollectGuidesForRect(finalRect, _resizeLiveOthers, gap: gap, filterEdges: activeEdges);
            _resizePendingGuides.Clear();
            for (int i = 0; i < guides.Count; i++)
            {
                _resizePendingGuides.Add(guides[i]);
            }
            _resizePendingGuidesDirty = true;
            _resizeHasPendingCommit = true;
        }

        if (_resizeHasPendingCommit)
        {
            long nowTicks = Stopwatch.GetTimestamp();
            double elapsedMs = _resizeLastCommitTicks == 0
                ? double.MaxValue
                : (nowTicks - _resizeLastCommitTicks) * 1000.0 / Stopwatch.Frequency;
            if (elapsedMs >= _resizeMinCommitIntervalMs)
            {
                FlushPendingResizeCommit(nowTicks, updateGuides: true);
            }
        }

        return finalRect;
    }

    private static Rect GetWorkAreaForRect(Rect rect)
    {
        var primary = SystemParameters.WorkArea;
        var center = new Point(rect.Left + rect.Width * 0.5, rect.Top + rect.Height * 0.5);
        if (primary.Contains(center))
            return primary;

        return new Rect(
            SystemParameters.VirtualScreenLeft,
            SystemParameters.VirtualScreenTop,
            SystemParameters.VirtualScreenWidth,
            SystemParameters.VirtualScreenHeight);
    }

    private static bool IsCoupledAlongActiveEdges(Rect initSelf, Rect rawRect, Rect other, SnapGeometryHelper.ResizeEdges activeEdges)
    {
        double spanTop = Math.Min(initSelf.Top, rawRect.Top);
        double spanBottom = Math.Max(initSelf.Bottom, rawRect.Bottom);
        double spanLeft = Math.Min(initSelf.Left, rawRect.Left);
        double spanRight = Math.Max(initSelf.Right, rawRect.Right);

        double vOverlap = Math.Min(spanBottom, other.Bottom) - Math.Max(spanTop, other.Top);
        double hOverlap = Math.Min(spanRight, other.Right) - Math.Max(spanLeft, other.Left);

        if (vOverlap >= 16)
        {
            if (activeEdges.HasFlag(SnapGeometryHelper.ResizeEdges.Right) && other.Left >= initSelf.Right - 28)
                return true;
            if (activeEdges.HasFlag(SnapGeometryHelper.ResizeEdges.Left) && other.Right <= initSelf.Left + 28)
                return true;
        }

        if (hOverlap >= 16)
        {
            if (activeEdges.HasFlag(SnapGeometryHelper.ResizeEdges.Bottom) && other.Top >= initSelf.Bottom - 28)
                return true;
            if (activeEdges.HasFlag(SnapGeometryHelper.ResizeEdges.Top) && other.Bottom <= initSelf.Top + 28)
                return true;
        }

        return false;
    }

    /// <summary>
    /// 缩放会话结束（WM_EXITSIZEMOVE）：冲刷尾部相邻更新、清理快照、隐藏参考线并落盘配置。
    /// </summary>
    public void EndResizeSession()
    {
        if (_resizeHasPendingCommit)
        {
            FlushPendingResizeCommit(Stopwatch.GetTimestamp(), updateGuides: false);
        }

        StopResizeFlushLoop();
        _resizePendingNeighborBounds.Clear();
        _resizePendingGuides.Clear();
        _resizeAlignTargets.Clear();
        _resizeBatchOps.Clear();
        _resizeUpdatedNeighbors.Clear();
        _resizeLiveOthers.Clear();
        _resizePendingGuidesDirty = false;
        _resizeHasPendingCommit = false;
        _resizeSnapshot = null;
        _resizeRolledUpIds = null;
        _resizeEdgesBrokenFree = SnapGeometryHelper.ResizeEdges.None;
        foreach (var win in _windows.Values)
        {
            win.SetFastBackdropDuringMotion(false);
        }
        HideAlignmentGuides();
        SaveLayout();
        FencesCollectionChanged?.Invoke();
    }

    /// <summary>
    /// 跨围栏拖拽移动自定义条目（支持普通条目与虚拟子组，并支持直接落入目标围栏的指定子组层级）。
    /// </summary>
    internal bool IsCustomItemGroup(string fenceId, string itemId)
    {
        var fence = Settings.Fences.FirstOrDefault(f => f.Id == fenceId && f.Kind == FenceKind.Custom);
        if (fence == null) return false;
        return FenceItemHelper.FindItemLocation(fence.Items, itemId)?.Item.IsGroup == true;
    }

    public bool MoveItemBetweenFences(
        string sourceFenceId,
        string itemId,
        string targetFenceId,
        IReadOnlyList<string>? targetGroupPathIds = null)
    {
        if (sourceFenceId == targetFenceId) return false;

        var source = Settings.Fences.FirstOrDefault(f => f.Id == sourceFenceId && f.Kind == FenceKind.Custom);
        var target = Settings.Fences.FirstOrDefault(f => f.Id == targetFenceId && f.Kind == FenceKind.Custom);
        if (source == null || target == null) return false;

        var located = FenceItemHelper.FindItemLocation(source.Items, itemId);
        if (located == null) return false;

        var moving = located.Value.Item;
        var (targetList, targetChain) = FenceItemHelper.ResolveGroupPath(target.Items, targetGroupPathIds);

        // 若拖入的是子组，不可落入自由画布子围栏，且嵌套深度不超过上限
        if (moving.IsGroup &&
            (targetChain.Any(g => g.HasCanvasBounds) ||
             targetChain.Count + FenceItemHelper.GetSubtreeGroupDepth(moving) > FenceItemHelper.MaxGroupDepth))
            return false;

        located.Value.ParentList.Remove(moving);
        if (moving.IsGroup || !FenceItemHelper.ContainsPath(targetList, moving.TargetPath, recursive: false))
        {
            targetList.Add(moving);
        }

        if (_windows.TryGetValue(sourceFenceId, out var srcWin)) srcWin.RefreshItems();
        if (_windows.TryGetValue(targetFenceId, out var dstWin)) dstWin.RefreshItems();

        SaveLayout();
        return true;
    }

    /// <summary>
    /// 运行自动归类规则扫描用户桌面与公用桌面（不移动或删除原始桌面文件）。
    /// </summary>
    public int RunAutoRulesOnDesktop(bool showNotification = false)
    {
        string userDesktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        string publicDesktop = Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory);

        var r1 = AutoRuleEngine.OrganizeDirectory(userDesktop, Settings);
        var r2 = !string.IsNullOrWhiteSpace(publicDesktop) &&
                 !publicDesktop.Equals(userDesktop, StringComparison.OrdinalIgnoreCase)
            ? AutoRuleEngine.OrganizeDirectory(publicDesktop, Settings)
            : new AutoRuleEngine.OrganizeResult(0, []);

        int totalAdded = r1.AddedCount + r2.AddedCount;
        var affected = new HashSet<string>(r1.AffectedFenceIds, StringComparer.Ordinal);
        affected.UnionWith(r2.AffectedFenceIds);

        foreach (string fenceId in affected)
        {
            if (_windows.TryGetValue(fenceId, out var win))
                win.RefreshItems();
        }

        if (totalAdded > 0)
        {
            SaveLayout();
        }

        if (showNotification)
        {
            string msg = totalAdded > 0
                ? $"已按规则将 {totalAdded} 个桌面条目归类到对应围栏（原桌面文件保持不动）。"
                : "未发现可新增归类的桌面条目（所有匹配项已在围栏中）。";
            _trayService.ShowBalloon("桌面自动归类完成", msg);
        }

        return totalAdded;
    }

    public void ApplyGlobalSettingsChanged()
    {
        _hookService.DoubleClickQuickHideEnabled = Settings.EnableDoubleClickQuickHide;
        _hookService.RightDragCreateEnabled = Settings.EnableRightDragCreateFence;
        AutoStartService.SetEnabled(Settings.StartWithWindows);
        DesktopContextMenuService.SetEnabled(Settings.EnableDesktopContextMenu);
        SyncGlobalHotkeys();
        SyncTranslationState();
        SyncNativeDesktopIconsVisibility();
        UpdateTrayMenuState();
        UpdateDesktopRuleWatcher();
        RefreshPerformanceMode();

        foreach (var window in _windows.Values)
        {
            window.ApplyVisualStyle();
            window.RefreshInteractionState();
            window.RefreshPrivacyOverlay(animate: true);
            window.RefreshIconsIfThumbnailSettingChanged();
        }

        SaveLayout();
    }

    /// <summary>
    /// 一键将指定配色（及可选透明度）同步应用到所有桌面围栏，并记为新建围栏默认外观。
    /// </summary>
    public void ApplyAppearanceToAllFences(string tintHex, string headerHex, double? opacity = null, bool persistAsDefault = true)
    {
        if (persistAsDefault)
        {
            Settings.DefaultTintColor = tintHex;
            Settings.DefaultHeaderColor = headerHex;
            if (opacity.HasValue)
            {
                Settings.DefaultBackgroundOpacity = FencePalette.ClampOpacity(opacity.Value);
            }
        }

        foreach (var fence in Settings.Fences)
        {
            fence.TintColor = tintHex;
            fence.HeaderColor = headerHex;
            if (opacity.HasValue)
            {
                fence.BackgroundOpacity = FencePalette.ClampOpacity(opacity.Value);
            }
            if (fence.Kind == FenceKind.Clock)
            {
                fence.ClockPureBlackCard = false;
            }
        }

        foreach (var window in _windows.Values)
        {
            window.ApplyVisualStyle(animate: true);
        }

        SaveLayout();
        GlobalAppearanceChanged?.Invoke();
    }

    /// <summary>
    /// 一键调整全部围栏的毛玻璃通透度，并记为新建围栏默认通透度。
    /// </summary>
    public void ApplyOpacityToAllFences(double opacity, bool persistAsDefault = true)
    {
        double clamped = FencePalette.ClampOpacity(opacity);
        if (persistAsDefault)
        {
            Settings.DefaultBackgroundOpacity = clamped;
        }

        foreach (var fence in Settings.Fences)
        {
            fence.BackgroundOpacity = clamped;
        }

        foreach (var window in _windows.Values)
        {
            window.ApplyVisualStyle(animate: true);
        }

        SaveLayout();
        GlobalAppearanceChanged?.Invoke();
    }

    public void ReloadAllFromSettings(AppSettings newSettings)
    {
        CancelAutoArrangeAnimation();
        if (_isPeekModeActive)
        {
            _isPeekModeActive = false;
            _wasHiddenBeforePeek = false;
        }
        _quickSearchWindow?.CloseSafely();
        _quickSearchWindow = null;

        foreach (var win in _windows.Values.ToList())
        {
            win.CloseSilently();
        }
        _windows.Clear();

        _keyboardInputService.Stop();
        if (_petWindow != null)
        {
            _petWindow.CloseSilently();
            _petWindow = null;
        }

        Settings = newSettings;
        Settings.Pet ??= new PetSettings();
        Settings.Pet.Normalize();
        Settings.Translation ??= new TranslationSettings();
        Settings.Translation.Normalize();
        InitializeDisplayTopologyOnStartup();
        _storage.SaveNow(Settings);
        ApplyGlobalSettingsChanged();
        SyncDesktopPetState();
        UpdateTrayMenuState();
        SyncTrayLayoutSnapshots();

        foreach (var fence in Settings.Fences)
        {
            CreateAndShowWindow(fence);
        }
        SyncEdgeDockFullscreenTimer();

        FencesCollectionChanged?.Invoke();
        PetSettingsChanged?.Invoke();
        TranslationSettingsChanged?.Invoke();
        PrivacyModeChanged?.Invoke();
        LayoutSnapshotsChanged?.Invoke();
    }

    public void OpenSettingsWindow(bool selectPetSection = false)
        => OpenSettingsWindow(selectPetSection ? SettingsSection.Pet : (SettingsSection?)null);

    public void OpenSettingsWindow(SettingsSection? section)
    {
        if (_settingsWindow != null && _settingsWindow.IsLoaded)
        {
            if (section is { } target)
            {
                _settingsWindow.SelectSection(target);
            }
            if (_settingsWindow.WindowState == WindowState.Minimized)
            {
                _settingsWindow.WindowState = WindowState.Normal;
            }
            _settingsWindow.Activate();
            return;
        }

        _settingsWindow = new SettingsWindow(this, section);
        _settingsWindow.Activated += (_, _) => RefreshAllEdgeDockFullscreenSuppression();
        _settingsWindow.Closed += (_, _) =>
        {
            _settingsWindow = null;
            ScheduleGentleMemoryTrim(delayMs: 800, trimWorkingSet: true);
        };
        _settingsWindow.Show();
    }

    public void OpenOnboardingWindow(Window? owner = null)
    {
        if (_disposed) return;

        if (_onboardingWindow != null && _onboardingWindow.IsLoaded)
        {
            _onboardingWindow.Activate();
            return;
        }

        _onboardingWindow = new OnboardingWindow(this);
        if (owner != null && owner.IsLoaded)
        {
            _onboardingWindow.Owner = owner;
        }
        _onboardingWindow.Closed += (_, _) => _onboardingWindow = null;
        _onboardingWindow.Show();
        _onboardingWindow.Activate();
    }

    public void MarkOnboardingCompleted()
    {
        if (Settings.OnboardingCompleted) return;
        Settings.OnboardingCompleted = true;
        SaveLayout();
    }

    public void ApplyOnboardingSelection(
        IReadOnlyList<string> directories,
        IReadOnlyList<OnboardingCategory> selectedCategories,
        bool ensureTodayMemo,
        bool watchDesktopForRules,
        bool hideNativeIcons)
    {
        var result = AutoRuleEngine.ApplyOnboardingCategories(
            Settings,
            directories,
            selectedCategories,
            ensureTodayMemo);

        Settings.AutoWatchDesktopForRules = watchDesktopForRules;
        Settings.HideNativeDesktopIconsWhileRunning = hideNativeIcons;
        Settings.OnboardingCompleted = true;

        bool createdNewWindows = false;
        var activeIds = new HashSet<string>(Settings.Fences.Select(f => f.Id), StringComparer.Ordinal);
        foreach (string staleId in _windows.Keys.Where(id => !activeIds.Contains(id)).ToList())
        {
            if (_windows.Remove(staleId, out var staleWin))
            {
                staleWin.CloseSilently();
            }
        }

        foreach (var fence in Settings.Fences)
        {
            if (!_windows.ContainsKey(fence.Id))
            {
                CreateAndShowWindow(fence);
                createdNewWindows = true;
            }
            else if (result.AffectedFenceIds.Contains(fence.Id))
            {
                _windows[fence.Id].RefreshItems();
            }
        }

        if (createdNewWindows)
        {
            AutoArrangeFences();
        }

        ApplyGlobalSettingsChanged();
        FencesCollectionChanged?.Invoke();
    }

    /// <summary>
    /// 在 UI 线程执行来自本机 Named Pipe CLI / MCP 的待办自动化请求，并同步刷新相关围栏界面与持久化。
    /// </summary>
    /// <param name="desktopSnapshot">调用方在后台线程预先扫描好的桌面清单（只读清单类请求使用，避免在 UI 线程扫盘）。</param>
    public IpcCommandResponse ExecuteIpcCommand(IpcCommandRequest request, IReadOnlyList<DesktopEntry>? desktopSnapshot = null)
    {
        if (_disposed)
            return new IpcCommandResponse { Ok = false, Error = "应用正在退出" };

        if (FenceInventoryService.IsInventoryOp(request.Op))
        {
            return FenceInventoryService.Execute(
                Settings,
                request,
                () => desktopSnapshot ?? SystemDesktopInventory.Shared.Scan());
        }

        if (FenceInventoryService.IsDisplayListOp(request.Op))
            return FenceInventoryService.ListDisplays(Settings, Native.DisplayEnumerator.GetDisplays());

        if (OrganizePlanService.IsOrganizeOp(request.Op))
            return ExecuteOrganizeCommand(request, desktopSnapshot);

        if (string.Equals(request.Op?.Trim(), "app.shutdownAndRestore", StringComparison.OrdinalIgnoreCase))
        {
            Settings.HideNativeDesktopIconsWhileRunning = false;
            Settings.AreFencesHidden = false;
            _nativeIconsWereVisibleOnStartup = true;
            DesktopIconRestoreHelper.SetDesktopIconsVisible(true);
            _storage.SaveNow(Settings);
            _ = Application.Current?.Dispatcher.BeginInvoke(() => Application.Current.Shutdown());
            return new IpcCommandResponse { Ok = true, Message = "已恢复桌面图标并准备退出" };
        }

        var result = TodoCommandService.Execute(Settings, request);
        if (!result.Mutated)
            return result.Response;

        foreach (string createdId in result.CreatedFenceIds)
        {
            var fence = Settings.Fences.FirstOrDefault(f => string.Equals(f.Id, createdId, StringComparison.Ordinal));
            if (fence != null && !_windows.ContainsKey(fence.Id))
            {
                CreateAndShowWindow(fence);
            }
        }

        foreach (string updatedId in result.UpdatedFenceIds)
        {
            if (_windows.TryGetValue(updatedId, out var win))
            {
                win.RefreshMemoFromExternal();
            }
        }

        SaveLayout();
        if (result.CreatedFenceIds.Count > 0)
        {
            FencesCollectionChanged?.Invoke();
        }
        return result.Response;
    }

    private void StartReminderTimer()
    {
        if (_reminderTimer != null) return;
        _reminderTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(30)
        };
        _reminderTimer.Tick += (_, _) => CheckDueTodoReminders();
        _reminderTimer.Start();
    }

    private void CheckDueTodoReminders()
    {
        if (_disposed) return;

        var due = TodoCommandService.CollectDueReminders(Settings, DateTime.Now);
        if (due.Count == 0) return;

        // 仅标记 ReminderNotified 持久化，不重刷清单视图以免打断正在编辑行的键盘焦点
        SaveLayout();

        var first = due[0];
        string body = due.Count == 1
            ? first.Text
            : $"{first.Text}（另有 {due.Count - 1} 项待办到点）";
        _trayService.ShowBalloon(
            $"待办提醒 · {first.FenceTitle}",
            body,
            () => FocusFence(first.FenceId, memoItemId: first.ItemId));
    }

    private void ScheduleGentleMemoryTrim(int delayMs, bool trimWorkingSet)
    {
        _ = Task.Run(async () =>
        {
            await Task.Delay(delayMs).ConfigureAwait(false);
            if (_disposed) return;
            GC.Collect(2, GCCollectionMode.Optimized, blocking: false);
            if (trimWorkingSet)
            {
                GC.WaitForPendingFinalizers();
                Win32Interop.TrimProcessWorkingSet();
            }
        });
    }

    public void SaveLayout()
    {
        RecordCurrentDisplayLayout();
        _storage.ScheduleSave(Settings);
    }

    private Point GetNextCascadePosition()
    {
        var workArea = SystemParameters.WorkArea;
        int offset = (Settings.Fences.Count % 8) * 32;
        return new Point(workArea.Left + 80 + offset, workArea.Top + 80 + offset);
    }

    private void UpdateDesktopRuleWatcher()
    {
        _desktopAutoRuleWatcher?.Dispose();
        _desktopAutoRuleWatcher = null;

        if (!Settings.AutoWatchDesktopForRules) return;

        string desktopDir = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        if (!Directory.Exists(desktopDir)) return;

        try
        {
            _desktopAutoRuleWatcher = new FileSystemWatcher(desktopDir)
            {
                IncludeSubdirectories = false,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName,
                EnableRaisingEvents = true
            };
            _desktopAutoRuleWatcher.Created += (_, e) => OnDesktopFileCreated(e.FullPath);
            _desktopAutoRuleWatcher.Renamed += (_, e) => OnDesktopFileCreated(e.FullPath);
        }
        catch
        {
            // ignore watcher startup error
        }
    }

    private void OnDesktopFileCreated(string fullPath)
    {
        Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            string? fenceId = AutoRuleEngine.TryRouteSinglePath(fullPath, Settings);
            if (fenceId != null)
            {
                if (_windows.TryGetValue(fenceId, out var win))
                    win.RefreshItems();
                SaveLayout();
            }
        });
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        CancelAutoArrangeAnimation();
        StopResizeFlushLoop();
        _displayChangeDebounceTimer?.Stop();
        _displayChangeDebounceTimer = null;
        _reminderTimer?.Stop();
        _reminderTimer = null;
        _fullscreenCheckTimer?.Stop();
        _fullscreenCheckTimer = null;
        if (_displayEventsSubscribed)
        {
            SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
            _displayEventsSubscribed = false;
        }

        AppDomain.CurrentDomain.ProcessExit -= OnProcessExit;
        RestoreNativeDesktopIconsIfNeeded();

        _quickSearchWindow?.CloseSafely();
        _quickSearchWindow = null;
        _onboardingWindow?.Close();
        _onboardingWindow = null;
        DisposeTranslation();
        DisposeGoogleCalendar();
        _desktopAutoRuleWatcher?.Dispose();
        _hotkeyService.Dispose();
        UnsubscribePerformanceEvents();
        DisposeRightDragUi();
        _keyboardInputService.Dispose();
        _hookService.Dispose();
        _trayService.Dispose();

        if (_petWindow != null)
        {
            _petWindow.CloseSilently();
            _petWindow = null;
        }

        _guideOverlay?.Close();
        _guideOverlay = null;

        foreach (var win in _windows.Values.ToList())
        {
            win.CloseSilently();
        }
        _windows.Clear();

        _storage.SaveNow(Settings);
        _storage.Dispose();
    }
}
