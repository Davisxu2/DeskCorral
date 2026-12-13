using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace DeskCorral.Native;

/// <summary>
/// 轻量级 Win32 RegisterHotKey 全局快捷键服务（零键盘钩子开销，用于全局 Peek 瞬时呼出与跨围栏快搜）。
/// </summary>
public sealed class GlobalHotkeyService : IDisposable
{
    private const int WM_HOTKEY = 0x0312;
    private const int WM_CLIPBOARDUPDATE = 0x031D;
    private const int PeekHotkeyId = 0x4F46;        // 'OF'
    private const int QuickSearchHotkeyId = 0x4F53; // 'OS'
    private const int TranslateHotkeyId = 0x4F54;   // 'OT'

    public const uint MOD_ALT = 0x0001;
    public const uint MOD_CONTROL = 0x0002;
    public const uint MOD_SHIFT = 0x0004;
    public const uint MOD_WIN = 0x0008;
    public const uint MOD_NOREPEAT = 0x4000;

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AddClipboardFormatListener(IntPtr hwnd);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RemoveClipboardFormatListener(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern uint GetClipboardSequenceNumber();

    private HwndSource? _messageWindow;
    private bool _peekRegistered;
    private bool _quickSearchRegistered;
    private bool _translateRegistered;
    private bool _clipboardListenerRegistered;
    private bool _disposed;

    public bool IsPeekHotkeyRegistered => _peekRegistered;
    public string? ActivePeekHotkey { get; private set; }

    public bool IsQuickSearchHotkeyRegistered => _quickSearchRegistered;
    public string? ActiveQuickSearchHotkey { get; private set; }

    public bool IsTranslateHotkeyRegistered => _translateRegistered;
    public string? ActiveTranslateHotkey { get; private set; }

    public bool IsClipboardListenerRegistered => _clipboardListenerRegistered;

    public event Action? PeekHotkeyPressed;
    public event Action? QuickSearchHotkeyPressed;
    public event Action? TranslateHotkeyPressed;
    public event Action<uint, bool>? ClipboardUpdated;

    /// <summary>
    /// 预设可选全局 Peek 快捷键列表（尽量避开 Windows 保留快捷键与常见输入法切换键）。
    /// </summary>
    public static readonly (string Spec, string Label)[] PresetHotkeys =
    [
        ("Win+Shift+F", "Win + Shift + F（推荐）"),
        ("Alt+Space", "Alt + Space"),
        ("Ctrl+Alt+Space", "Ctrl + Alt + Space"),
        ("Alt+Q", "Alt + Q"),
        ("Ctrl+Shift+D", "Ctrl + Shift + D")
    ];

    /// <summary>
    /// 预设可选全局跨围栏快搜快捷键列表。
    /// </summary>
    public static readonly (string Spec, string Label)[] PresetQuickSearchHotkeys =
    [
        ("Ctrl+Shift+Space", "Ctrl + Shift + Space（推荐）"),
        ("Alt+Shift+Space", "Alt + Shift + Space"),
        ("Ctrl+Alt+F", "Ctrl + Alt + F"),
        ("Win+Shift+K", "Win + Shift + K"),
        ("Alt+S", "Alt + S")
    ];

    /// <summary>
    /// 预设可选全局随手译快捷键列表。
    /// </summary>
    public static readonly (string Spec, string Label)[] PresetTranslateHotkeys =
    [
        ("Alt+D", "Alt + D（推荐）"),
        ("Ctrl+Alt+T", "Ctrl + Alt + T"),
        ("Ctrl+Shift+Y", "Ctrl + Shift + Y"),
        ("Alt+T", "Alt + T")
    ];

    /// <summary>
    /// 解析快捷键字符串（如 "Win+Shift+F" / "Alt+Space"）为 Win32 修饰键与虚拟键码。
    /// 至少需要 1 个修饰键 + 1 个主键。
    /// </summary>
    public static bool TryParseHotkey(string? spec, out uint modifiers, out uint virtualKey)
    {
        modifiers = 0;
        virtualKey = 0;

        if (string.IsNullOrWhiteSpace(spec))
            return false;

        string[] tokens = spec.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (tokens.Length < 2)
            return false;

        for (int i = 0; i < tokens.Length; i++)
        {
            string t = tokens[i].ToUpperInvariant();
            switch (t)
            {
                case "WIN":
                case "WINDOWS":
                    modifiers |= MOD_WIN;
                    break;
                case "CTRL":
                case "CONTROL":
                    modifiers |= MOD_CONTROL;
                    break;
                case "ALT":
                    modifiers |= MOD_ALT;
                    break;
                case "SHIFT":
                    modifiers |= MOD_SHIFT;
                    break;
                default:
                    if (virtualKey != 0)
                        return false; // 不允许多个主键
                    if (!TryParseVirtualKey(t, out virtualKey))
                        return false;
                    break;
            }
        }

        if (modifiers == 0 || virtualKey == 0)
            return false;

        modifiers |= MOD_NOREPEAT;
        return true;
    }

    private const int ProbeHotkeyId = 0x4F50; // 'OP'

    /// <summary>
    /// 试注册后立即注销，探测组合当前是否未被其他程序占用（须在 UI 线程调用）。
    /// </summary>
    public static bool IsCombinationAvailable(string spec)
    {
        if (!TryParseHotkey(spec, out uint mods, out uint vk))
            return false;
        if (!RegisterHotKey(IntPtr.Zero, ProbeHotkeyId, mods, vk))
            return false;
        UnregisterHotKey(IntPtr.Zero, ProbeHotkeyId);
        return true;
    }

    /// <summary>
    /// 从候选组合中挑出最多 <paramref name="max"/> 个可用的替代热键：
    /// 跳过当前冲突组合、另一个功能已占用的组合以及不可用组合（纯逻辑，可注入探测函数）。
    /// </summary>
    public static IReadOnlyList<string> SuggestAlternatives(
        IEnumerable<string> candidates,
        string? current,
        string? reservedByOtherFeature,
        Func<string, bool> isAvailable,
        int max = 2)
    {
        var result = new List<string>(max);
        foreach (string spec in candidates)
        {
            if (result.Count >= max) break;
            if (string.Equals(spec, current, StringComparison.OrdinalIgnoreCase)) continue;
            if (string.Equals(spec, reservedByOtherFeature, StringComparison.OrdinalIgnoreCase)) continue;
            if (!TryParseHotkey(spec, out _, out _)) continue;
            if (!isAvailable(spec)) continue;
            result.Add(spec);
        }
        return result;
    }

    /// <summary>冲突提示去重键，如 "Peek:Win+Shift+F"。</summary>
    public static string BuildConflictKey(string feature, string spec) => $"{feature}:{spec}";

    private static bool TryParseVirtualKey(string token, out uint vk)
    {
        vk = 0;
        if (token.Length == 1)
        {
            char c = token[0];
            if (c is >= 'A' and <= 'Z' or >= '0' and <= '9')
            {
                vk = c;
                return true;
            }
        }

        switch (token)
        {
            case "SPACE":
                vk = 0x20;
                return true;
            case "TAB":
                vk = 0x09;
                return true;
            case "OEM3":
            case "`":
                vk = 0xC0;
                return true;
        }

        if (token.StartsWith('F') && token.Length is 2 or 3 &&
            int.TryParse(token[1..], out int fNum) && fNum is >= 1 and <= 12)
        {
            vk = (uint)(0x70 + (fNum - 1));
            return true;
        }

        return false;
    }

    public bool UpdatePeekHotkey(bool enabled, string? spec)
    {
        if (_disposed) return false;

        UnregisterPeekHotkey();

        if (!enabled || string.IsNullOrWhiteSpace(spec))
            return true;

        if (!TryParseHotkey(spec, out uint mods, out uint vk))
            return false;

        EnsureMessageWindow();
        if (_messageWindow == null)
            return false;

        if (RegisterHotKey(_messageWindow.Handle, PeekHotkeyId, mods, vk))
        {
            _peekRegistered = true;
            ActivePeekHotkey = spec;
            return true;
        }

        return false;
    }

    public void UnregisterPeekHotkey()
    {
        if (_peekRegistered && _messageWindow != null)
        {
            UnregisterHotKey(_messageWindow.Handle, PeekHotkeyId);
        }
        _peekRegistered = false;
        ActivePeekHotkey = null;
    }

    public bool UpdateQuickSearchHotkey(bool enabled, string? spec)
    {
        if (_disposed) return false;

        UnregisterQuickSearchHotkey();

        if (!enabled || string.IsNullOrWhiteSpace(spec))
            return true;

        if (!TryParseHotkey(spec, out uint mods, out uint vk))
            return false;

        EnsureMessageWindow();
        if (_messageWindow == null)
            return false;

        if (RegisterHotKey(_messageWindow.Handle, QuickSearchHotkeyId, mods, vk))
        {
            _quickSearchRegistered = true;
            ActiveQuickSearchHotkey = spec;
            return true;
        }

        return false;
    }

    public void UnregisterQuickSearchHotkey()
    {
        if (_quickSearchRegistered && _messageWindow != null)
        {
            UnregisterHotKey(_messageWindow.Handle, QuickSearchHotkeyId);
        }
        _quickSearchRegistered = false;
        ActiveQuickSearchHotkey = null;
    }

    public bool UpdateTranslateHotkey(bool enabled, string? spec)
    {
        if (_disposed) return false;

        UnregisterTranslateHotkey();

        if (!enabled || string.IsNullOrWhiteSpace(spec))
            return true;

        if (!TryParseHotkey(spec, out uint mods, out uint vk))
            return false;

        EnsureMessageWindow();
        if (_messageWindow == null)
            return false;

        if (RegisterHotKey(_messageWindow.Handle, TranslateHotkeyId, mods, vk))
        {
            _translateRegistered = true;
            ActiveTranslateHotkey = spec;
            return true;
        }

        return false;
    }

    public void UnregisterTranslateHotkey()
    {
        if (_translateRegistered && _messageWindow != null)
        {
            UnregisterHotKey(_messageWindow.Handle, TranslateHotkeyId);
        }
        _translateRegistered = false;
        ActiveTranslateHotkey = null;
    }

    public bool UpdateClipboardListener(bool enabled)
    {
        if (_disposed) return false;

        if (!enabled)
        {
            UnregisterClipboardListener();
            return true;
        }

        if (_clipboardListenerRegistered)
            return true;

        EnsureMessageWindow();
        if (_messageWindow == null)
            return false;

        if (AddClipboardFormatListener(_messageWindow.Handle))
        {
            _clipboardListenerRegistered = true;
            return true;
        }

        return false;
    }

    public void UnregisterClipboardListener()
    {
        if (_clipboardListenerRegistered && _messageWindow != null)
        {
            RemoveClipboardFormatListener(_messageWindow.Handle);
        }
        _clipboardListenerRegistered = false;
    }

    private static bool IsCtrlOnlyPressed()
    {
        bool ctrlDown = Win32Interop.IsVirtualKeyPressed(0x11);   // VK_CONTROL
        if (!ctrlDown) return false;

        bool altDown = Win32Interop.IsVirtualKeyPressed(0x12);    // VK_MENU
        bool shiftDown = Win32Interop.IsVirtualKeyPressed(0x10);  // VK_SHIFT
        bool lWinDown = Win32Interop.IsVirtualKeyPressed(0x5B);   // VK_LWIN
        bool rWinDown = Win32Interop.IsVirtualKeyPressed(0x5C);   // VK_RWIN
        return !altDown && !shiftDown && !lWinDown && !rWinDown;
    }

    private void EnsureMessageWindow()
    {
        if (_messageWindow != null) return;
        var parameters = new HwndSourceParameters("DeskCorral_GlobalHotkeySink")
        {
            Width = 0,
            Height = 0,
            WindowStyle = 0
        };
        _messageWindow = new HwndSource(parameters);
        _messageWindow.AddHook(WndProc);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_HOTKEY)
        {
            int id = wParam.ToInt32();
            if (id == PeekHotkeyId)
            {
                PeekHotkeyPressed?.Invoke();
                handled = true;
            }
            else if (id == QuickSearchHotkeyId)
            {
                QuickSearchHotkeyPressed?.Invoke();
                handled = true;
            }
            else if (id == TranslateHotkeyId)
            {
                TranslateHotkeyPressed?.Invoke();
                handled = true;
            }
        }
        else if (msg == WM_CLIPBOARDUPDATE && _clipboardListenerRegistered)
        {
            uint seq = GetClipboardSequenceNumber();
            bool ctrlOnly = IsCtrlOnlyPressed();
            ClipboardUpdated?.Invoke(seq, ctrlOnly);
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        UnregisterPeekHotkey();
        UnregisterQuickSearchHotkey();
        UnregisterTranslateHotkey();
        UnregisterClipboardListener();
        if (_messageWindow != null)
        {
            _messageWindow.RemoveHook(WndProc);
            _messageWindow.Dispose();
            _messageWindow = null;
        }
    }
}
