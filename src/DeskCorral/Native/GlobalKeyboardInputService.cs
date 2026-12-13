using System.Runtime.InteropServices;
using System.Windows.Interop;
using DeskCorral.Services;

namespace DeskCorral.Native;

/// <summary>
/// 全局只读鼠标状态快照（用于驱动桌面宠物的键鼠联动迷你鼠标与左手握鼠动画）。
/// </summary>
public readonly record struct PetMouseEvent(
    double NormalizedX,
    double NormalizedY,
    bool LeftDown,
    bool RightDown,
    bool MiddleDown,
    int WheelDelta,
    bool HasMove,
    bool HasButtonChange);

/// <summary>
/// 基于 Win32 Raw Input (RIDEV_INPUTSINK) 的全局只读键鼠通知服务。
/// 相比 WH_KEYBOARD_LL / WH_MOUSE_LL 全局钩子：
/// 1. 绝不拦截或延迟任何系统键鼠消息，写代码、画图与打游戏零延迟；
/// 2. 仅读取键位区域与鼠标按键/归一化位置用于驱动桌宠动画，绝不记录输入内容；
/// 3. 复用预分配非托管缓冲区，高频打字与高回报率鼠标移动零堆内存分配。
/// </summary>
public sealed class GlobalKeyboardInputService : IDisposable
{
    private const int WM_INPUT = 0x00FF;
    private const int WM_DISPLAYCHANGE = 0x007E;
    private static readonly IntPtr HWND_MESSAGE = new(-3);

    private const ushort HID_USAGE_PAGE_GENERIC = 0x01;
    private const ushort HID_USAGE_GENERIC_MOUSE = 0x02;
    private const ushort HID_USAGE_GENERIC_KEYBOARD = 0x06;

    private const uint RIDEV_REMOVE = 0x00000001;
    private const uint RIDEV_INPUTSINK = 0x00000100;

    private const uint RID_INPUT = 0x10000003;
    private const uint RIM_TYPEMOUSE = 0;
    private const uint RIM_TYPEKEYBOARD = 1;

    private const ushort RI_KEY_BREAK = 0x0001;
    private const ushort RI_KEY_E0 = 0x0002;
    private const ushort VK_OVERRUN_INVALID = 0xFF;

    private const ushort RI_MOUSE_LEFT_BUTTON_DOWN = 0x0001;
    private const ushort RI_MOUSE_LEFT_BUTTON_UP = 0x0002;
    private const ushort RI_MOUSE_RIGHT_BUTTON_DOWN = 0x0004;
    private const ushort RI_MOUSE_RIGHT_BUTTON_UP = 0x0008;
    private const ushort RI_MOUSE_MIDDLE_BUTTON_DOWN = 0x0010;
    private const ushort RI_MOUSE_MIDDLE_BUTTON_UP = 0x0020;
    private const ushort RI_MOUSE_WHEEL = 0x0400;

    private const uint DefaultBufferCapacity = 128;
    private const uint MaxBufferCapacity = 64 * 1024;
    private const long StaleKeyTimeoutMs = 1800;
    private const long MouseMoveCoalesceMs = 12;
    private const long VirtualScreenCacheTtlMs = 2000;

    [StructLayout(LayoutKind.Sequential)]
    private struct RAWINPUTDEVICE
    {
        public ushort usUsagePage;
        public ushort usUsage;
        public uint dwFlags;
        public IntPtr hwndTarget;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RAWINPUTHEADER
    {
        public uint dwType;
        public uint dwSize;
        public IntPtr hDevice;
        public IntPtr wParam;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RAWKEYBOARD
    {
        public ushort MakeCode;
        public ushort Flags;
        public ushort Reserved;
        public ushort VKey;
        public uint Message;
        public uint ExtraInformation;
    }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct RAWMOUSE
    {
        [FieldOffset(0)] public ushort usFlags;
        [FieldOffset(4)] public ushort usButtonFlags;
        [FieldOffset(6)] public short usButtonData;
        [FieldOffset(8)] public uint ulRawButtons;
        [FieldOffset(12)] public int lLastX;
        [FieldOffset(16)] public int lLastY;
        [FieldOffset(20)] public uint ulExtraInformation;
    }

    private readonly record struct PressedKeyEntry(PetKeyMapping Mapping, ushort RawVKey, long LastSeenTickMs);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterRawInputDevices(
        [MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] RAWINPUTDEVICE[] pRawInputDevices,
        uint uiNumDevices,
        uint cbSize);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetRawInputData(
        IntPtr hRawInput,
        uint uiCommand,
        IntPtr pData,
        ref uint pcbSize,
        uint cbSizeHeader);

    private static readonly uint RawInputHeaderSize = (uint)Marshal.SizeOf<RAWINPUTHEADER>();
    private static readonly uint RawInputDeviceSize = (uint)Marshal.SizeOf<RAWINPUTDEVICE>();
    private static readonly int PayloadOffset = Marshal.SizeOf<RAWINPUTHEADER>();
    private static readonly int MinKeyboardPayloadSize = PayloadOffset + Marshal.SizeOf<RAWKEYBOARD>();
    private static readonly int MinMousePayloadSize = PayloadOffset + Marshal.SizeOf<RAWMOUSE>();

    // 预计算各 blittable 结构体字段偏移，WM_INPUT 热路径直接读内存，彻底消除每次 Marshal.PtrToStructure 编组开销
    private static readonly int HeaderTypeOffset = (int)Marshal.OffsetOf<RAWINPUTHEADER>(nameof(RAWINPUTHEADER.dwType));
    private static readonly int KbMakeCodeOffset = PayloadOffset + (int)Marshal.OffsetOf<RAWKEYBOARD>(nameof(RAWKEYBOARD.MakeCode));
    private static readonly int KbFlagsOffset = PayloadOffset + (int)Marshal.OffsetOf<RAWKEYBOARD>(nameof(RAWKEYBOARD.Flags));
    private static readonly int KbVKeyOffset = PayloadOffset + (int)Marshal.OffsetOf<RAWKEYBOARD>(nameof(RAWKEYBOARD.VKey));
    private static readonly int MouseButtonFlagsOffset = PayloadOffset + (int)Marshal.OffsetOf<RAWMOUSE>(nameof(RAWMOUSE.usButtonFlags));
    private static readonly int MouseButtonDataOffset = PayloadOffset + (int)Marshal.OffsetOf<RAWMOUSE>(nameof(RAWMOUSE.usButtonData));
    private static readonly int MouseLastXOffset = PayloadOffset + (int)Marshal.OffsetOf<RAWMOUSE>(nameof(RAWMOUSE.lLastX));
    private static readonly int MouseLastYOffset = PayloadOffset + (int)Marshal.OffsetOf<RAWMOUSE>(nameof(RAWMOUSE.lLastY));

    // 记录当前按住的键及最后活跃时间，过滤系统自动重复同时防止丢失 Break 后吞键
    private readonly Dictionary<uint, PressedKeyEntry> _pressedKeys = new();
    private readonly List<uint> _expiredKeysScratch = new(8);

    private HwndSource? _messageSink;
    private IntPtr _bufferPtr = IntPtr.Zero;
    private uint _bufferCapacity;
    private PetPawSide _nextAlternatePaw = PetPawSide.Left;
    private bool _isRegistered;
    private bool _isMouseRegistered;
    private bool _mouseLeftDown;
    private bool _mouseRightDown;
    private bool _mouseMiddleDown;
    private long _lastMouseMoveNotifyTickMs;
    private Win32Interop.RECT _cachedVirtualScreenRect;
    private long _virtualScreenCacheTickMs;
    private bool _disposed;

    public event Action<PetKeyMapping>? KeyPressed;
    public event Action<PetKeyMapping>? KeyReleased;
    public event Action<PetMouseEvent>? MouseStateChanged;

    public bool IsRunning => _isRegistered && !_disposed;
    public bool IsMouseTrackingEnabled => _isMouseRegistered && !_disposed;

    public void Start() => Start(trackMouse: true);

    public void Start(bool trackMouse)
    {
        if (_disposed) return;
        if (_isRegistered)
        {
            SetMouseTrackingEnabled(trackMouse);
            return;
        }

        if (!EnsureBuffer(DefaultBufferCapacity))
            return;

        var parameters = new HwndSourceParameters("DeskCorral_PetRawInputSink")
        {
            Width = 0,
            Height = 0,
            WindowStyle = 0,
            ParentWindow = HWND_MESSAGE
        };
        _messageSink = new HwndSource(parameters);
        _messageSink.AddHook(WndProc);

        var keyboardDevice = new RAWINPUTDEVICE
        {
            usUsagePage = HID_USAGE_PAGE_GENERIC,
            usUsage = HID_USAGE_GENERIC_KEYBOARD,
            dwFlags = RIDEV_INPUTSINK,
            hwndTarget = _messageSink.Handle
        };

        if (trackMouse)
        {
            var devices = new[]
            {
                keyboardDevice,
                new RAWINPUTDEVICE
                {
                    usUsagePage = HID_USAGE_PAGE_GENERIC,
                    usUsage = HID_USAGE_GENERIC_MOUSE,
                    dwFlags = RIDEV_INPUTSINK,
                    hwndTarget = _messageSink.Handle
                }
            };

            if (RegisterRawInputDevices(devices, (uint)devices.Length, RawInputDeviceSize))
            {
                _isRegistered = true;
                _isMouseRegistered = true;
                return;
            }
        }

        // 仅追踪键盘（或鼠标注册失败时优雅退回仅键盘），关闭迷你鼠标时零高频鼠标 WM_INPUT 投递
        _isRegistered = RegisterRawInputDevices([keyboardDevice], 1, RawInputDeviceSize);
        _isMouseRegistered = false;
        if (!_isRegistered)
        {
            CleanupSinkOnly();
        }
    }

    /// <summary>
    /// 按需动态开关全局鼠标 Raw Input 订阅：关闭迷你鼠标时彻底注销，消除 1000Hz+ 鼠标微动对 UI 线程的消息打扰。
    /// </summary>
    public void SetMouseTrackingEnabled(bool enabled)
    {
        if (_disposed || !_isRegistered || _messageSink == null || _isMouseRegistered == enabled)
            return;

        if (enabled)
        {
            var mouseDevice = new RAWINPUTDEVICE
            {
                usUsagePage = HID_USAGE_PAGE_GENERIC,
                usUsage = HID_USAGE_GENERIC_MOUSE,
                dwFlags = RIDEV_INPUTSINK,
                hwndTarget = _messageSink.Handle
            };
            _isMouseRegistered = RegisterRawInputDevices([mouseDevice], 1, RawInputDeviceSize);
            _virtualScreenCacheTickMs = 0;
        }
        else
        {
            var removeMouse = new RAWINPUTDEVICE
            {
                usUsagePage = HID_USAGE_PAGE_GENERIC,
                usUsage = HID_USAGE_GENERIC_MOUSE,
                dwFlags = RIDEV_REMOVE,
                hwndTarget = IntPtr.Zero
            };
            _ = RegisterRawInputDevices([removeMouse], 1, RawInputDeviceSize);
            _isMouseRegistered = false;
            _mouseLeftDown = false;
            _mouseRightDown = false;
            _mouseMiddleDown = false;
        }
    }

    public void Stop()
    {
        if (_isRegistered)
        {
            var devices = _isMouseRegistered
                ? new[]
                {
                    new RAWINPUTDEVICE
                    {
                        usUsagePage = HID_USAGE_PAGE_GENERIC,
                        usUsage = HID_USAGE_GENERIC_KEYBOARD,
                        dwFlags = RIDEV_REMOVE,
                        hwndTarget = IntPtr.Zero
                    },
                    new RAWINPUTDEVICE
                    {
                        usUsagePage = HID_USAGE_PAGE_GENERIC,
                        usUsage = HID_USAGE_GENERIC_MOUSE,
                        dwFlags = RIDEV_REMOVE,
                        hwndTarget = IntPtr.Zero
                    }
                }
                : new[]
                {
                    new RAWINPUTDEVICE
                    {
                        usUsagePage = HID_USAGE_PAGE_GENERIC,
                        usUsage = HID_USAGE_GENERIC_KEYBOARD,
                        dwFlags = RIDEV_REMOVE,
                        hwndTarget = IntPtr.Zero
                    }
                };
            _ = RegisterRawInputDevices(devices, (uint)devices.Length, RawInputDeviceSize);
            _isRegistered = false;
            _isMouseRegistered = false;
        }

        _pressedKeys.Clear();
        _mouseLeftDown = false;
        _mouseRightDown = false;
        _mouseMiddleDown = false;
        CleanupSinkOnly();
    }

    private void CleanupSinkOnly()
    {
        if (_messageSink != null)
        {
            _messageSink.RemoveHook(WndProc);
            _messageSink.Dispose();
            _messageSink = null;
        }
    }

    private bool EnsureBuffer(uint requiredSize)
    {
        if (requiredSize == 0 || requiredSize > MaxBufferCapacity)
            return false;

        if (requiredSize <= _bufferCapacity && _bufferPtr != IntPtr.Zero)
            return true;

        uint allocSize = Math.Clamp(Math.Max(requiredSize, DefaultBufferCapacity), DefaultBufferCapacity, MaxBufferCapacity);
        IntPtr newPtr;
        try
        {
            newPtr = Marshal.AllocHGlobal((int)allocSize);
        }
        catch
        {
            return false;
        }

        if (_bufferPtr != IntPtr.Zero)
        {
            Marshal.FreeHGlobal(_bufferPtr);
        }

        _bufferPtr = newPtr;
        _bufferCapacity = allocSize;
        return true;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_INPUT && !_disposed)
        {
            try
            {
                ProcessRawInput(lParam);
            }
            catch
            {
                // 静默忽略极端输入驱动异常，绝不弹出全局未处理异常对话框干扰用户
            }
        }
        else if (msg == WM_DISPLAYCHANGE)
        {
            _virtualScreenCacheTickMs = 0;
        }
        return IntPtr.Zero;
    }

    private void ProcessRawInput(IntPtr hRawInput)
    {
        if (_bufferPtr == IntPtr.Zero && !EnsureBuffer(DefaultBufferCapacity))
            return;

        uint size = _bufferCapacity;
        uint bytesRead = GetRawInputData(hRawInput, RID_INPUT, _bufferPtr, ref size, RawInputHeaderSize);
        if (bytesRead == uint.MaxValue)
        {
            uint needed = 0;
            if (GetRawInputData(hRawInput, RID_INPUT, IntPtr.Zero, ref needed, RawInputHeaderSize) != 0 ||
                needed == 0 ||
                needed > MaxBufferCapacity)
            {
                return;
            }

            if (!EnsureBuffer(needed))
                return;

            size = _bufferCapacity;
            bytesRead = GetRawInputData(hRawInput, RID_INPUT, _bufferPtr, ref size, RawInputHeaderSize);
            if (bytesRead == uint.MaxValue)
                return;
        }

        if (bytesRead < RawInputHeaderSize)
            return;

        uint dwType = unchecked((uint)Marshal.ReadInt32(_bufferPtr, HeaderTypeOffset));
        if (dwType == RIM_TYPEMOUSE)
        {
            if (bytesRead >= MinMousePayloadSize)
            {
                ProcessMouseRawInput();
            }
            return;
        }

        if (dwType != RIM_TYPEKEYBOARD || bytesRead < MinKeyboardPayloadSize)
            return;

        ushort kbVKey = unchecked((ushort)Marshal.ReadInt16(_bufferPtr, KbVKeyOffset));
        if (kbVKey == 0 || kbVKey == VK_OVERRUN_INVALID)
            return;

        ushort kbMakeCode = unchecked((ushort)Marshal.ReadInt16(_bufferPtr, KbMakeCodeOffset));
        ushort kbFlags = unchecked((ushort)Marshal.ReadInt16(_bufferPtr, KbFlagsOffset));
        bool isBreak = (kbFlags & RI_KEY_BREAK) != 0;
        bool isE0 = (kbFlags & RI_KEY_E0) != 0;
        uint keyToken = ((uint)kbVKey << 16) | (((uint)kbMakeCode & 0x7FFFu) << 1) | (isE0 ? 1u : 0u);
        long nowMs = Environment.TickCount64;

        if (!isBreak)
        {
            PruneStaleKeys(nowMs);

            if (_pressedKeys.TryGetValue(keyToken, out var existing))
            {
                // 正常系统长按自动重复（通常 30~500ms 间隔）：刷新活跃时间并抑制重复敲击；
                // 若间隔已超过超时阈值，说明期间因 UAC / Win+L 丢失了 Break，放行本次按下避免吞键
                if (nowMs - existing.LastSeenTickMs < StaleKeyTimeoutMs)
                {
                    _pressedKeys[keyToken] = existing with { LastSeenTickMs = nowMs };
                    return;
                }
            }

            var mapping = PetKeyMapper.MapKey(kbVKey, kbMakeCode, isE0, _nextAlternatePaw);
            if (mapping.IsAlternate)
            {
                _nextAlternatePaw = _nextAlternatePaw == PetPawSide.Left
                    ? PetPawSide.Right
                    : PetPawSide.Left;
            }

            if (_pressedKeys.Count > 24)
            {
                _pressedKeys.Clear();
            }

            _pressedKeys[keyToken] = new PressedKeyEntry(mapping, kbVKey, nowMs);
            KeyPressed?.Invoke(mapping);
        }
        else
        {
            if (_pressedKeys.Remove(keyToken, out var releasedEntry))
            {
                KeyReleased?.Invoke(releasedEntry.Mapping);
            }
            else
            {
                var fallback = PetKeyMapper.MapKey(kbVKey, kbMakeCode, isE0, _nextAlternatePaw);
                // 交替键（如空格）未记录按下侧时避免错减另一侧爪子计数
                if (!fallback.IsAlternate)
                {
                    KeyReleased?.Invoke(fallback);
                }
            }
        }
    }

    private void PruneStaleKeys(long nowMs)
    {
        if (_pressedKeys.Count == 0) return;

        _expiredKeysScratch.Clear();
        foreach (var (token, entry) in _pressedKeys)
        {
            if (nowMs - entry.LastSeenTickMs >= StaleKeyTimeoutMs)
            {
                _expiredKeysScratch.Add(token);
            }
        }

        for (int i = 0; i < _expiredKeysScratch.Count; i++)
        {
            uint token = _expiredKeysScratch[i];
            if (!_pressedKeys.TryGetValue(token, out var entry)) continue;

            if (IsEntryStillPressed(entry))
            {
                _pressedKeys[token] = entry with { LastSeenTickMs = nowMs };
            }
            else
            {
                _pressedKeys.Remove(token);
                KeyReleased?.Invoke(entry.Mapping);
            }
        }
    }

    private static bool IsEntryStillPressed(PressedKeyEntry entry)
    {
        if (PetKeyboardLayout.TryGetSpec(entry.Mapping.Key, out var spec) &&
            spec.AsyncVKey != 0 &&
            Win32Interop.IsVirtualKeyPressed(spec.AsyncVKey))
        {
            return true;
        }

        return entry.RawVKey != 0 && Win32Interop.IsVirtualKeyPressed(entry.RawVKey);
    }

    private void ProcessMouseRawInput()
    {
        if (MouseStateChanged == null)
            return;

        ushort flags = unchecked((ushort)Marshal.ReadInt16(_bufferPtr, MouseButtonFlagsOffset));
        bool buttonChanged = false;

        if ((flags & RI_MOUSE_LEFT_BUTTON_DOWN) != 0) { _mouseLeftDown = true; buttonChanged = true; }
        if ((flags & RI_MOUSE_LEFT_BUTTON_UP) != 0) { _mouseLeftDown = false; buttonChanged = true; }
        if ((flags & RI_MOUSE_RIGHT_BUTTON_DOWN) != 0) { _mouseRightDown = true; buttonChanged = true; }
        if ((flags & RI_MOUSE_RIGHT_BUTTON_UP) != 0) { _mouseRightDown = false; buttonChanged = true; }
        if ((flags & RI_MOUSE_MIDDLE_BUTTON_DOWN) != 0) { _mouseMiddleDown = true; buttonChanged = true; }
        if ((flags & RI_MOUSE_MIDDLE_BUTTON_UP) != 0) { _mouseMiddleDown = false; buttonChanged = true; }

        int wheelDelta = (flags & RI_MOUSE_WHEEL) != 0 ? Marshal.ReadInt16(_bufferPtr, MouseButtonDataOffset) : 0;
        int lastX = Marshal.ReadInt32(_bufferPtr, MouseLastXOffset);
        int lastY = Marshal.ReadInt32(_bufferPtr, MouseLastYOffset);
        bool hasMove = lastX != 0 || lastY != 0;

        long nowMs = Environment.TickCount64;
        if (!buttonChanged && wheelDelta == 0)
        {
            if (!hasMove) return;
            if (nowMs - _lastMouseMoveNotifyTickMs < MouseMoveCoalesceMs)
                return;
            _lastMouseMoveNotifyTickMs = nowMs;
        }

        double nx = 0.5;
        double ny = 0.5;
        if (Win32Interop.GetCursorPos(out var pt))
        {
            if (_virtualScreenCacheTickMs == 0 || nowMs - _virtualScreenCacheTickMs >= VirtualScreenCacheTtlMs)
            {
                _cachedVirtualScreenRect = Win32Interop.GetVirtualScreenPhysicalRect();
                _virtualScreenCacheTickMs = nowMs;
            }
            var virt = _cachedVirtualScreenRect;
            double w = Math.Max(1.0, virt.Right - virt.Left);
            double h = Math.Max(1.0, virt.Bottom - virt.Top);
            nx = Math.Clamp((pt.X - virt.Left) / w, 0.0, 1.0);
            ny = Math.Clamp((pt.Y - virt.Top) / h, 0.0, 1.0);
        }

        MouseStateChanged.Invoke(new PetMouseEvent(
            NormalizedX: nx,
            NormalizedY: ny,
            LeftDown: _mouseLeftDown,
            RightDown: _mouseRightDown,
            MiddleDown: _mouseMiddleDown,
            WheelDelta: wheelDelta,
            HasMove: hasMove,
            HasButtonChange: buttonChanged));
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        Stop();

        if (_bufferPtr != IntPtr.Zero)
        {
            Marshal.FreeHGlobal(_bufferPtr);
            _bufferPtr = IntPtr.Zero;
            _bufferCapacity = 0;
        }
    }
}
