using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using DeskCorral.Services;

namespace DeskCorral.Native;

/// <summary>
/// 监听全局桌面交互事件：
/// 1. 低级鼠标钩子 (WH_MOUSE_LL) 运行在独立轻量 Win32 消息泵线程上，与 WPF UI 线程彻底隔离，
///    即使 UI 正在执行 DWM 切换或重绘，系统物理鼠标指针也绝不掉帧/卡顿。
/// 2. WinEventHook (EVENT_SYSTEM_FOREGROUND) 检测 Win+D / 点击桌面，保持围栏可见。
/// </summary>
public sealed class DesktopHookService : IDisposable
{
    private const int WH_MOUSE_LL = 14;
    private const int WM_MOUSEMOVE = 0x0200;
    private const int WM_LBUTTONDOWN = 0x0201;
    private const int WM_RBUTTONDOWN = 0x0204;
    private const int WM_RBUTTONUP = 0x0205;
    private const uint LLMHF_INJECTED = 0x00000001;
    private const int VK_SHIFT = 0x10;
    private const int VK_CONTROL = 0x11;
    private const int VK_MENU = 0x12;
    private const int SM_CXDRAG = 68;
    private const uint WM_QUIT = 0x0012;
    private const uint PM_NOREMOVE = 0x0000;

    private const uint EVENT_SYSTEM_FOREGROUND = 0x0003;
    private const uint WINEVENT_OUTOFCONTEXT = 0x0000;

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public Win32Interop.POINT pt;
    }

    private delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);
    private delegate void WinEventDelegate(
        IntPtr hWinEventHook, uint eventType, IntPtr hwnd,
        int idObject, int idChild, uint dwEventThread, uint dwmsEventTime);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern int GetMessage(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PeekMessage(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax, uint wRemoveMsg);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TranslateMessage(ref MSG lpMsg);

    [DllImport("user32.dll")]
    private static extern IntPtr DispatchMessage(ref MSG lpMsg);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostThreadMessage(uint idThread, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);

    [DllImport("user32.dll")]
    private static extern IntPtr SetWinEventHook(
        uint eventMin, uint eventMax, IntPtr hmodWinEventProc,
        WinEventDelegate lpfnWinEventProc, uint idProcess, uint idThread, uint dwFlags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWinEvent(IntPtr hWinEventHook);

    // 保持委托引用，防止被 GC 回收导致钩子崩溃
    private readonly LowLevelMouseProc _mouseProc;
    private readonly WinEventDelegate _winEventProc;
    private readonly object _mouseHookLock = new();

    private Thread? _mouseHookThread;
    private uint _mouseHookThreadId;
    private IntPtr _mouseHookHandle;
    private IntPtr _foregroundHookHandle;
    private bool _started;
    private volatile bool _doubleClickQuickHideEnabled = true;
    private volatile bool _rightDragCreateEnabled;
    private volatile bool _fencesHidden;
    private volatile bool _reportGlobalButtonDown;
    private RightDragGestureTracker? _gestureTracker;
    private BlockingCollection<Action>? _gestureWork;
    private Thread? _gestureWorkerThread;

    private long _lastClickTimeMs;
    private Win32Interop.POINT _lastClickPoint;
    private long _metricsCachedAtMs;
    private uint _cachedDoubleClickMs = 500;
    private int _cachedMaxDx = 4;
    private int _cachedMaxDy = 4;
    private volatile bool _disposed;

    /// <summary>
    /// 指示低级鼠标钩子是否正运行在独立后台消息泵线程上。
    /// </summary>
    public bool IsMouseHookThreadRunning
    {
        get
        {
            lock (_mouseHookLock)
            {
                return _mouseHookThread is { IsAlive: true } && _mouseHookHandle != IntPtr.Zero;
            }
        }
    }

    /// <summary>
    /// 是否启用双击桌面空白处触发 Quick-Hide。
    /// 关闭时会立即卸载 WH_MOUSE_LL 钩子并退出专用线程，彻底避免高回报率鼠标在禁用态仍被系统唤醒。
    /// </summary>
    public bool DoubleClickQuickHideEnabled
    {
        get => _doubleClickQuickHideEnabled;
        set
        {
            if (_doubleClickQuickHideEnabled == value) return;
            _doubleClickQuickHideEnabled = value;
            if (!_started || _disposed) return;

            if (value)
            {
                EnsureMouseHookInstalled();
            }
            else
            {
                _lastClickTimeMs = 0;
                if (!IsMouseHookNeeded) RemoveMouseHook();
            }
        }
    }

    /// <summary>
    /// 是否启用“在桌面空白处右键拖动新建围栏”。与双击隐藏任一开启即保持 WH_MOUSE_LL 钩子。
    /// </summary>
    public bool RightDragCreateEnabled
    {
        get => _rightDragCreateEnabled;
        set
        {
            if (_rightDragCreateEnabled == value) return;
            _rightDragCreateEnabled = value;
            if (!_started || _disposed) return;

            if (value)
            {
                EnsureMouseHookInstalled();
            }
            else
            {
                if (_gestureTracker?.OnCancelInput() == GestureAction.Cancel)
                    RightDragCanceled?.Invoke();
                if (!IsMouseHookNeeded) RemoveMouseHook();
            }
        }
    }

    /// <summary>围栏处于 Quick-Hide 时不拦截右键（保留原生桌面行为）。</summary>
    public bool FencesHidden
    {
        get => _fencesHidden;
        set => _fencesHidden = value;
    }

    private bool IsMouseHookNeeded => _doubleClickQuickHideEnabled || _rightDragCreateEnabled;

    /// <summary>右键拖动越过阈值、确认为桌面空白处：开始显示选框（物理像素）。</summary>
    public event Action<PointPx, PointPx>? RightDragBegan;

    /// <summary>选框跟随鼠标（物理像素；在钩子线程触发，订阅方须自行合并投递到 UI 线程）。</summary>
    public event Action<PointPx>? RightDragMoved;

    /// <summary>松开右键完成画框（起点、终点，物理像素）。</summary>
    public event Action<PointPx, PointPx>? RightDragCompleted;

    /// <summary>选框被取消（左键按下、超时自愈或功能关闭）。</summary>
    public event Action? RightDragCanceled;

    /// <summary>为 true 时，任意位置的左/右键按下都会触发 <see cref="GlobalButtonDown"/>（用于关闭画框后的创建菜单）。</summary>
    public bool ReportGlobalButtonDown
    {
        get => _reportGlobalButtonDown;
        set => _reportGlobalButtonDown = value;
    }

    /// <summary>全局鼠标按下（物理像素，钩子线程触发，订阅方须自行投递到 UI 线程）。</summary>
    public event Action<PointPx>? GlobalButtonDown;

    /// <summary>
    /// 当用户双击桌面空白处时触发
    /// </summary>
    public event Action? BlankDesktopDoubleClicked;

    /// <summary>
    /// 当桌面壳层 (Progman/WorkerW) 成为前台窗口（例如按下 Win+D 或点击桌面）时触发
    /// </summary>
    public event Action? DesktopShellActivated;

    /// <summary>
    /// 当非 DeskCorral 进程的外部窗口成为前台窗口时触发（用于 Peek 模式下点击外部自动退出）
    /// </summary>
    public event Action? ExternalWindowActivated;

    public DesktopHookService()
    {
        _mouseProc = MouseHookCallback;
        _winEventProc = WinEventCallback;
    }

    public void Start()
    {
        if (_disposed || _started) return;
        _started = true;

        if (IsMouseHookNeeded)
        {
            EnsureMouseHookInstalled();
        }

        if (_foregroundHookHandle == IntPtr.Zero)
        {
            _foregroundHookHandle = SetWinEventHook(
                EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND,
                IntPtr.Zero, _winEventProc, 0, 0, WINEVENT_OUTOFCONTEXT);
        }
    }

    private void EnsureMouseHookInstalled()
    {
        lock (_mouseHookLock)
        {
            if (_disposed || !IsMouseHookNeeded) return;
            if (_mouseHookThread is { IsAlive: true }) return;

            using var readyEvent = new ManualResetEventSlim(false);
            var thread = new Thread(() => RunMouseHookLoop(readyEvent))
            {
                Name = "DeskCorral.MouseHook",
                IsBackground = true,
                Priority = ThreadPriority.AboveNormal
            };
            _mouseHookThread = thread;
            thread.Start();

            // 等待钩子线程完成 Win32 消息队列初始化与挂钩后再返回，保证紧随其后的关闭/销毁零竞态
            readyEvent.Wait(TimeSpan.FromSeconds(2));
        }
    }

    private void RunMouseHookLoop(ManualResetEventSlim readyEvent)
    {
        IntPtr localHook = IntPtr.Zero;
        try
        {
            // 强制为当前线程创建 Win32 消息队列，确保后续 PostThreadMessage(WM_QUIT) 必达
            _ = PeekMessage(out _, IntPtr.Zero, 0, 0, PM_NOREMOVE);
            _mouseHookThreadId = GetCurrentThreadId();

            if (!_disposed && IsMouseHookNeeded)
            {
                _gestureTracker ??= new RightDragGestureTracker(
                    RightDragGestureTracker.ComputeThreshold(Win32Interop.GetSystemMetrics(SM_CXDRAG)));
                IntPtr moduleHandle = GetModuleHandle(null);
                localHook = SetWindowsHookEx(WH_MOUSE_LL, _mouseProc, moduleHandle, 0);
                _mouseHookHandle = localHook;
            }
        }
        finally
        {
            try
            {
                readyEvent.Set();
            }
            catch (ObjectDisposedException)
            {
                // 若主线程极端情况下等待超时并已释放信号，静默忽略
            }
        }

        if (localHook == IntPtr.Zero)
        {
            _mouseHookThreadId = 0;
            return;
        }

        try
        {
            while (!_disposed && IsMouseHookNeeded && GetMessage(out MSG msg, IntPtr.Zero, 0, 0) > 0)
            {
                TranslateMessage(ref msg);
                DispatchMessage(ref msg);
            }
        }
        finally
        {
            UnhookWindowsHookEx(localHook);
            _mouseHookHandle = IntPtr.Zero;
            _mouseHookThreadId = 0;
            _lastClickTimeMs = 0;
        }
    }

    private void RemoveMouseHook()
    {
        lock (_mouseHookLock)
        {
            var thread = _mouseHookThread;
            uint tid = _mouseHookThreadId;
            _mouseHookThread = null;

            if (tid != 0)
            {
                _ = PostThreadMessage(tid, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
            }

            if (thread is { IsAlive: true } && thread != Thread.CurrentThread)
            {
                thread.Join(1000);
            }
        }
    }

    private IntPtr MouseHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode < 0)
            return CallNextHookEx(_mouseHookHandle, nCode, wParam, lParam);

        int msg = (int)wParam;

        // 最热路径（WM_MOUSEMOVE 1000-4000Hz）：无手势进行中时第一时间放行，零结构体封送与堆分配
        if (msg == WM_MOUSEMOVE)
        {
            var tracker = _gestureTracker;
            if (tracker != null && tracker.IsActive)
                HandleGestureMove(tracker, lParam);
            return CallNextHookEx(_mouseHookHandle, nCode, wParam, lParam);
        }

        if (_reportGlobalButtonDown && (msg == WM_LBUTTONDOWN || msg == WM_RBUTTONDOWN) && !IsInjected(lParam))
        {
            GlobalButtonDown?.Invoke(ReadPoint(lParam));
        }

        if ((msg == WM_RBUTTONDOWN || msg == WM_RBUTTONUP) && _rightDragCreateEnabled && _gestureTracker != null)
        {
            if (HandleGestureRightButton(_gestureTracker, msg, lParam))
                return (IntPtr)1; // 吞掉
            return CallNextHookEx(_mouseHookHandle, nCode, wParam, lParam);
        }

        if (msg == WM_LBUTTONDOWN && _gestureTracker is { IsActive: true } activeTracker &&
            activeTracker.OnCancelInput() == GestureAction.Cancel)
        {
            RightDragCanceled?.Invoke();
        }

        if (msg == WM_LBUTTONDOWN && _doubleClickQuickHideEnabled)
        {
            var pt = new Win32Interop.POINT
            {
                X = Marshal.ReadInt32(lParam),
                Y = Marshal.ReadInt32(lParam, 4)
            };
            IntPtr hitHwnd = Win32Interop.WindowFromPoint(pt);

            if (Win32Interop.IsDesktopShellWindow(hitHwnd))
            {
                long now = Environment.TickCount64;
                if (_metricsCachedAtMs == 0 || (now - _metricsCachedAtMs) > 30_000)
                {
                    _cachedDoubleClickMs = Win32Interop.GetDoubleClickTime();
                    _cachedMaxDx = Math.Max(4, Win32Interop.GetSystemMetrics(Win32Interop.SM_CXDOUBLECLK));
                    _cachedMaxDy = Math.Max(4, Win32Interop.GetSystemMetrics(Win32Interop.SM_CYDOUBLECLK));
                    _metricsCachedAtMs = now;
                }

                bool isDoubleClick =
                    _lastClickTimeMs > 0 &&
                    (now - _lastClickTimeMs) <= _cachedDoubleClickMs &&
                    Math.Abs(pt.X - _lastClickPoint.X) <= _cachedMaxDx &&
                    Math.Abs(pt.Y - _lastClickPoint.Y) <= _cachedMaxDy;

                if (isDoubleClick)
                {
                    _lastClickTimeMs = 0;
                    var clickPt = pt;
                    // 严禁在 WH_MOUSE_LL 回调中做耗时调用，转交后台线程判断点击处是否为桌面图标
                    Task.Run(() => VerifyBlankDesktopAndNotify(clickPt));
                }
                else
                {
                    _lastClickTimeMs = now;
                    _lastClickPoint = pt;
                }
            }
            else
            {
                _lastClickTimeMs = 0;
            }
        }

        return CallNextHookEx(_mouseHookHandle, nCode, wParam, lParam);
    }

    // ───────────── 右键画框（钩子线程只调用状态机与轻量 user32 查询，I/O 与回放交给后台线程） ─────────────

    private static PointPx ReadPoint(IntPtr lParam) => new(Marshal.ReadInt32(lParam), Marshal.ReadInt32(lParam, 4));

    private static bool IsInjected(IntPtr lParam)
    {
        uint flags = (uint)Marshal.ReadInt32(lParam, 12);
        return (flags & LLMHF_INJECTED) != 0;
    }

    private static bool IsModifierHeld()
        => Win32Interop.IsVirtualKeyPressed(VK_SHIFT) ||
           Win32Interop.IsVirtualKeyPressed(VK_CONTROL) ||
           Win32Interop.IsVirtualKeyPressed(VK_MENU);

    private void HandleGestureMove(RightDragGestureTracker tracker, IntPtr lParam)
    {
        long now = Environment.TickCount64;
        if (tracker.OnTick(now) == GestureAction.Cancel)
        {
            RightDragCanceled?.Invoke();
            return;
        }

        var pt = ReadPoint(lParam);
        switch (tracker.OnMove(pt, now))
        {
            case GestureAction.BeginTracking:
                RightDragBegan?.Invoke(tracker.Start, pt);
                break;
            case GestureAction.UpdateTracking:
                RightDragMoved?.Invoke(pt);
                break;
        }
    }

    /// <returns>是否吞掉该事件。</returns>
    private bool HandleGestureRightButton(RightDragGestureTracker tracker, int msg, IntPtr lParam)
    {
        long now = Environment.TickCount64;
        if (tracker.OnTick(now) == GestureAction.Cancel)
        {
            RightDragCanceled?.Invoke();
        }

        var pt = ReadPoint(lParam);
        bool injected = IsInjected(lParam);

        if (msg == WM_RBUTTONDOWN)
        {
            if (injected)
                return false;

            bool isShell = Win32Interop.IsDesktopShellWindow(Win32Interop.WindowFromPoint(new Win32Interop.POINT { X = pt.X, Y = pt.Y }));
            var action = tracker.OnRightDown(pt, isShell, isShell && IsModifierHeld(), _fencesHidden, injected, now);
            if (action != GestureAction.Swallow)
                return false;

            // 跨进程命中测试放到后台线程；命中图标则在当前位置回放右键按下，交还原生拖放/菜单
            QueueGestureWork(() =>
            {
                bool? hitIcon = DesktopListViewProbe.HitTestIcon(pt.X, pt.Y);
                if (hitIcon is null) return; // 无法判断：保持 Unknown，150ms 宽限后按空白处处理
                if (tracker.OnHitTestResult(hitIcon.Value) == GestureAction.ReplayDown)
                    MouseInputInjector.RightDown();
            });
            return true;
        }

        switch (tracker.OnRightUp(pt, injected, now))
        {
            case GestureAction.ReplayClick:
                QueueGestureWork(() => MouseInputInjector.RightClick());
                return true;
            case GestureAction.Complete:
                RightDragCompleted?.Invoke(tracker.Start, pt);
                return true;
            default:
                return false;
        }
    }

    private void QueueGestureWork(Action work)
    {
        if (_disposed) return;
        if (_gestureWork == null)
        {
            lock (_mouseHookLock)
            {
                if (_gestureWork == null)
                {
                    var queue = new BlockingCollection<Action>();
                    var thread = new Thread(() =>
                    {
                        foreach (var item in queue.GetConsumingEnumerable())
                        {
                            try { item(); }
                            catch { /* 单次回放/命中测试失败不影响后续手势 */ }
                        }
                    })
                    {
                        Name = "DeskCorral.GestureWorker",
                        IsBackground = true
                    };
                    _gestureWorkerThread = thread;
                    thread.Start();
                    _gestureWork = queue;
                }
            }
        }

        try
        {
            _gestureWork.Add(work);
        }
        catch (InvalidOperationException)
        {
            // 已 CompleteAdding（正在释放）
        }
    }

    private void VerifyBlankDesktopAndNotify(Win32Interop.POINT pt)
    {
        // 跨进程 LVM_HITTEST：点中了桌面图标则不触发 Quick-Hide，避免干扰双击打开桌面文件；
        // 无法判断时（null）已通过窗口类名校验，仍安全触发
        if (DesktopListViewProbe.HitTestIcon(pt.X, pt.Y) == true)
            return;

        BlankDesktopDoubleClicked?.Invoke();
    }

    private void WinEventCallback(
        IntPtr hWinEventHook, uint eventType, IntPtr hwnd,
        int idObject, int idChild, uint dwEventThread, uint dwmsEventTime)
    {
        if (eventType != EVENT_SYSTEM_FOREGROUND || hwnd == IntPtr.Zero)
            return;

        if (Win32Interop.IsDesktopShellWindow(hwnd))
        {
            DesktopShellActivated?.Invoke();
            return;
        }

        if (ExternalWindowActivated != null && !Win32Interop.IsWindowOwnedByCurrentProcess(hwnd))
        {
            ExternalWindowActivated.Invoke();
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        RemoveMouseHook();
        _gestureWork?.CompleteAdding();

        if (_foregroundHookHandle != IntPtr.Zero)
        {
            UnhookWinEvent(_foregroundHookHandle);
            _foregroundHookHandle = IntPtr.Zero;
        }
    }
}
