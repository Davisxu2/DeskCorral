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
    private CancellationTokenSource? _desktopWatchLifetime;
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
        _storage.AutoSaveFailed += OnAutoSaveFailed;
    }

    private void OnAutoSaveFailed(Exception error)
    {
        Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            if (!_disposed)
                _trayService.ShowBalloon("自动保存失败",
                    $"最近更改尚未写入，请检查磁盘空间和目录权限。下次修改时会再次保存。\n{error.Message}");
        });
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
            Application.Current?.Dispatcher.BeginInvoke(new Action(async () =>
                await RunAutoRulesOnDesktopAsync(showNotification: true)));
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

        SaveContent();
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

        return FinishDesktopRules(totalAdded, affected, showNotification);
    }

    internal async Task<int> RunAutoRulesOnDesktopAsync(bool showNotification)
    {
        var settings = Settings;
        var paths = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory)
        };
        var candidates = await AutoRuleEngine.ScanAsync(paths.Distinct(StringComparer.OrdinalIgnoreCase), CancellationToken.None);
        if (_disposed || settings != Settings) return 0;
        var result = AutoRuleEngine.OrganizeCandidates(candidates, Settings);
        return FinishDesktopRules(result.AddedCount, result.AffectedFenceIds, showNotification);
    }

    private int FinishDesktopRules(int totalAdded, HashSet<string> affected, bool showNotification)
    {
        foreach (string fenceId in affected)
        {
            if (_windows.TryGetValue(fenceId, out var win))
                win.RefreshItems();
        }

        if (totalAdded > 0)
        {
            SaveContent();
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
        SaveContent();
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
        FinishOnboarding(result, watchDesktopForRules, hideNativeIcons);
    }

    internal void FinishOnboarding(AutoRuleEngine.OrganizeResult result, bool watchDesktopForRules, bool hideNativeIcons)
    {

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

        if (result.CreatedFenceIds.Count > 0)
        {
            SaveLayout();
            FencesCollectionChanged?.Invoke();
        }
        else SaveContent();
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
        SaveContent();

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
        SaveContent();
    }

    internal void SaveContent() => _storage.ScheduleSave(Settings);

    private Point GetNextCascadePosition()
    {
        var workArea = SystemParameters.WorkArea;
        int offset = (Settings.Fences.Count % 8) * 32;
        return new Point(workArea.Left + 80 + offset, workArea.Top + 80 + offset);
    }

    private void StopDesktopRuleWatcher()
    {
        _desktopWatchLifetime?.Cancel();
        _desktopWatchLifetime?.Dispose();
        _desktopWatchLifetime = null;
        _desktopAutoRuleWatcher?.Dispose();
        _desktopAutoRuleWatcher = null;
    }

    private void UpdateDesktopRuleWatcher()
    {
        StopDesktopRuleWatcher();

        if (!Settings.AutoWatchDesktopForRules) return;

        string desktopDir = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        if (!Directory.Exists(desktopDir)) return;

        try
        {
            _desktopAutoRuleWatcher = new FileSystemWatcher(desktopDir)
            {
                IncludeSubdirectories = false,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName
            };
            _desktopWatchLifetime = new();
            var token = _desktopWatchLifetime.Token;
            var pending = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var dispatcher = Application.Current.Dispatcher;
            void Enqueue(object sender, FileSystemEventArgs e)
            {
                lock (pending)
                {
                    if (token.IsCancellationRequested || !pending.Add(e.FullPath) || pending.Count > 1) return;
                }
                _ = ProcessDesktopBatchAsync(pending, dispatcher, token);
            }
            _desktopAutoRuleWatcher.Created += Enqueue;
            _desktopAutoRuleWatcher.Renamed += Enqueue;
            _desktopAutoRuleWatcher.EnableRaisingEvents = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            StopDesktopRuleWatcher();
            _trayService.ShowBalloon("无法监听桌面", ex.Message);
        }
    }

    private async Task ProcessDesktopBatchAsync(HashSet<string> pending, Dispatcher dispatcher, CancellationToken token)
    {
        try
        {
            await Task.Delay(250, token).ConfigureAwait(false);
            string[] paths;
            lock (pending)
            {
                paths = pending.ToArray();
                pending.Clear();
            }
            var candidates = AutoRuleEngine.ProbePaths(paths, token);
            if (candidates.Count == 0) return;
            await dispatcher.InvokeAsync(() =>
            {
                if (_disposed || token.IsCancellationRequested || !Settings.AutoWatchDesktopForRules) return;
                var result = AutoRuleEngine.OrganizeCandidates(candidates, Settings);
                foreach (string id in result.AffectedFenceIds)
                    if (_windows.TryGetValue(id, out var win)) win.RefreshItems();
                if (result.AddedCount > 0) SaveContent();
            }, DispatcherPriority.Background, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested || dispatcher.HasShutdownStarted)
        {
            // 关闭或重设监听器时丢弃旧批次。
        }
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
        StopDesktopRuleWatcher();
        _storage.AutoSaveFailed -= OnAutoSaveFailed;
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
