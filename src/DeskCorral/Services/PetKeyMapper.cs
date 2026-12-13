namespace DeskCorral.Services;

/// <summary>
/// 小猫拍击的爪子侧别
/// </summary>
public enum PetPawSide
{
    Left = 0,
    Right = 1
}

/// <summary>
/// 迷你键盘高亮反馈区域（7 块简洁键帽群）
/// </summary>
public enum PetKeyZone
{
    LeftTop = 0,
    LeftMid = 1,
    LeftBot = 2,
    Space = 3,
    RightTop = 4,
    RightMid = 5,
    RightBot = 6
}

public readonly record struct PetKeyMapping(
    PetPawSide Paw,
    PetKeyZone Zone,
    bool IsAlternate,
    PetKeyId Key = PetKeyId.None);

/// <summary>
/// 将 Win32 Raw Input 虚拟键码、扫描码与扩展标志精准映射为 75% 物理键位及对应猫爪。
/// 纯静态无状态映射，只用于驱动实时键盘灯效与猫爪定位，不记录或缓存任何输入内容。
/// </summary>
public static class PetKeyMapper
{
    private const ushort VK_BACK = 0x08;
    private const ushort VK_TAB = 0x09;
    private const ushort VK_RETURN = 0x0D;
    private const ushort VK_SHIFT = 0x10;
    private const ushort VK_CONTROL = 0x11;
    private const ushort VK_MENU = 0x12;
    private const ushort VK_PAUSE = 0x13;
    private const ushort VK_CAPITAL = 0x14;
    private const ushort VK_ESCAPE = 0x1B;
    private const ushort VK_SPACE = 0x20;
    private const ushort VK_PRIOR = 0x21;
    private const ushort VK_NEXT = 0x22;
    private const ushort VK_END = 0x23;
    private const ushort VK_HOME = 0x24;
    private const ushort VK_LEFT = 0x25;
    private const ushort VK_UP = 0x26;
    private const ushort VK_RIGHT = 0x27;
    private const ushort VK_DOWN = 0x28;
    private const ushort VK_SNAPSHOT = 0x2C;
    private const ushort VK_INSERT = 0x2D;
    private const ushort VK_DELETE = 0x2E;
    private const ushort VK_LWIN = 0x5B;
    private const ushort VK_RWIN = 0x5C;
    private const ushort VK_APPS = 0x5D;
    private const ushort VK_NUMPAD0 = 0x60;
    private const ushort VK_NUMPAD9 = 0x69;
    private const ushort VK_MULTIPLY = 0x6A;
    private const ushort VK_ADD = 0x6B;
    private const ushort VK_SUBTRACT = 0x6D;
    private const ushort VK_DECIMAL = 0x6E;
    private const ushort VK_DIVIDE = 0x6F;
    private const ushort VK_F1 = 0x70;
    private const ushort VK_F12 = 0x7B;
    private const ushort VK_SCROLL = 0x91;
    private const ushort VK_LSHIFT = 0xA0;
    private const ushort VK_RSHIFT = 0xA1;
    private const ushort VK_LCONTROL = 0xA2;
    private const ushort VK_RCONTROL = 0xA3;
    private const ushort VK_LMENU = 0xA4;
    private const ushort VK_RMENU = 0xA5;
    private const ushort VK_OEM_1 = 0xBA;      // ; :
    private const ushort VK_OEM_PLUS = 0xBB;   // = +
    private const ushort VK_OEM_COMMA = 0xBC;  // , <
    private const ushort VK_OEM_MINUS = 0xBD;  // - _
    private const ushort VK_OEM_PERIOD = 0xBE; // . >
    private const ushort VK_OEM_2 = 0xBF;      // / ?
    private const ushort VK_OEM_3 = 0xC0;      // ` ~
    private const ushort VK_OEM_4 = 0xDB;      // [ {
    private const ushort VK_OEM_5 = 0xDC;      // \ |
    private const ushort VK_OEM_6 = 0xDD;      // ] }
    private const ushort VK_OEM_7 = 0xDE;      // ' "
    private const ushort VK_OEM_102 = 0xE2;    // ISO 扩展键

    private const ushort MakeCodeRightShift = 0x36;

    /// <summary>
    /// 根据虚拟键码、扫描码和 E0 扩展标志解析精确物理键位、爪子侧别与高亮键区。
    /// 对于空格等双手交替键，使用 <paramref name="nextAlternatePaw"/> 决定本次落爪。
    /// </summary>
    public static PetKeyMapping MapKey(ushort vKey, ushort makeCode, bool isE0, PetPawSide nextAlternatePaw = PetPawSide.Left)
    {
        PetKeyId key = ResolveKeyId(vKey, makeCode, isE0);

        if (key == PetKeyId.Space)
        {
            return new PetKeyMapping(nextAlternatePaw, PetKeyZone.Space, IsAlternate: true, Key: PetKeyId.Space);
        }

        if (PetKeyboardLayout.TryGetSpec(key, out var spec))
        {
            return new PetKeyMapping(spec.DefaultPaw, spec.Zone, IsAlternate: false, Key: spec.Id);
        }

        // 未知多媒体/厂商专用键：兜底到右侧功能键位，确保爪子仍有自然响应
        return new PetKeyMapping(PetPawSide.Right, PetKeyZone.RightBot, IsAlternate: false, Key: PetKeyId.Menu);
    }

    private static PetKeyId ResolveKeyId(ushort vKey, ushort makeCode, bool isE0)
    {
        // 优先处理需要结合 MakeCode / E0 区分左右侧的修饰键
        if (vKey == VK_SHIFT)
            return makeCode == MakeCodeRightShift ? PetKeyId.RightShift : PetKeyId.LeftShift;

        if (vKey == VK_CONTROL)
            return isE0 ? PetKeyId.RightCtrl : PetKeyId.LeftCtrl;

        if (vKey == VK_MENU)
            return isE0 ? PetKeyId.RightAlt : PetKeyId.LeftAlt;

        // 直接映射虚拟键码
        PetKeyId fromVKey = vKey switch
        {
            VK_ESCAPE => PetKeyId.Escape,
            VK_BACK => PetKeyId.Backspace,
            VK_TAB => PetKeyId.Tab,
            VK_CAPITAL => PetKeyId.CapsLock,
            VK_RETURN => PetKeyId.Enter,
            VK_SPACE => PetKeyId.Space,

            VK_LSHIFT => PetKeyId.LeftShift,
            VK_RSHIFT => PetKeyId.RightShift,
            VK_LCONTROL => PetKeyId.LeftCtrl,
            VK_RCONTROL => PetKeyId.RightCtrl,
            VK_LMENU => PetKeyId.LeftAlt,
            VK_RMENU => PetKeyId.RightAlt,
            VK_LWIN => PetKeyId.LeftWin,
            VK_RWIN or VK_APPS => PetKeyId.Menu,

            VK_SNAPSHOT or VK_SCROLL or VK_PAUSE => PetKeyId.PrintScreen,
            VK_INSERT => PetKeyId.Insert,
            VK_DELETE => PetKeyId.Delete,
            VK_HOME => PetKeyId.Home,
            VK_END => PetKeyId.End,
            VK_PRIOR => PetKeyId.PageUp,
            VK_NEXT => PetKeyId.PageDown,

            VK_UP => PetKeyId.Up,
            VK_DOWN => PetKeyId.Down,
            VK_LEFT => PetKeyId.Left,
            VK_RIGHT => PetKeyId.Right,

            VK_OEM_3 => PetKeyId.Grave,
            VK_OEM_MINUS or VK_SUBTRACT => PetKeyId.Minus,
            VK_OEM_PLUS or VK_ADD => PetKeyId.Equal,
            VK_OEM_4 => PetKeyId.LeftBracket,
            VK_OEM_6 => PetKeyId.RightBracket,
            VK_OEM_5 or VK_OEM_102 => PetKeyId.Backslash,
            VK_OEM_1 => PetKeyId.Semicolon,
            VK_OEM_7 => PetKeyId.Apostrophe,
            VK_OEM_COMMA => PetKeyId.Comma,
            VK_OEM_PERIOD or VK_DECIMAL => PetKeyId.Period,
            VK_OEM_2 or VK_DIVIDE => PetKeyId.Slash,
            VK_MULTIPLY => PetKeyId.D8,

            (ushort)'0' or VK_NUMPAD0 => PetKeyId.D0,
            (ushort)'1' or (VK_NUMPAD0 + 1) => PetKeyId.D1,
            (ushort)'2' or (VK_NUMPAD0 + 2) => PetKeyId.D2,
            (ushort)'3' or (VK_NUMPAD0 + 3) => PetKeyId.D3,
            (ushort)'4' or (VK_NUMPAD0 + 4) => PetKeyId.D4,
            (ushort)'5' or (VK_NUMPAD0 + 5) => PetKeyId.D5,
            (ushort)'6' or (VK_NUMPAD0 + 6) => PetKeyId.D6,
            (ushort)'7' or (VK_NUMPAD0 + 7) => PetKeyId.D7,
            (ushort)'8' or (VK_NUMPAD0 + 8) => PetKeyId.D8,
            (ushort)'9' or VK_NUMPAD9 => PetKeyId.D9,

            (ushort)'A' => PetKeyId.A,
            (ushort)'B' => PetKeyId.B,
            (ushort)'C' => PetKeyId.C,
            (ushort)'D' => PetKeyId.D,
            (ushort)'E' => PetKeyId.E,
            (ushort)'F' => PetKeyId.F,
            (ushort)'G' => PetKeyId.G,
            (ushort)'H' => PetKeyId.H,
            (ushort)'I' => PetKeyId.I,
            (ushort)'J' => PetKeyId.J,
            (ushort)'K' => PetKeyId.K,
            (ushort)'L' => PetKeyId.L,
            (ushort)'M' => PetKeyId.M,
            (ushort)'N' => PetKeyId.N,
            (ushort)'O' => PetKeyId.O,
            (ushort)'P' => PetKeyId.P,
            (ushort)'Q' => PetKeyId.Q,
            (ushort)'R' => PetKeyId.R,
            (ushort)'S' => PetKeyId.S,
            (ushort)'T' => PetKeyId.T,
            (ushort)'U' => PetKeyId.U,
            (ushort)'V' => PetKeyId.V,
            (ushort)'W' => PetKeyId.W,
            (ushort)'X' => PetKeyId.X,
            (ushort)'Y' => PetKeyId.Y,
            (ushort)'Z' => PetKeyId.Z,

            >= VK_F1 and <= VK_F12 => (PetKeyId)((int)PetKeyId.F1 + (vKey - VK_F1)),

            _ => PetKeyId.None
        };

        if (fromVKey != PetKeyId.None)
            return fromVKey;

        // 扫描码兜底（兼容 IME VK_PROCESSKEY 或特殊布局键盘驱动）
        return ResolveFromScanCode(makeCode, isE0);
    }

    private static PetKeyId ResolveFromScanCode(ushort makeCode, bool isE0)
    {
        if (isE0)
        {
            return makeCode switch
            {
                0x1C => PetKeyId.Enter,
                0x1D => PetKeyId.RightCtrl,
                0x35 => PetKeyId.Slash,
                0x37 => PetKeyId.PrintScreen,
                0x38 => PetKeyId.RightAlt,
                0x47 => PetKeyId.Home,
                0x48 => PetKeyId.Up,
                0x49 => PetKeyId.PageUp,
                0x4B => PetKeyId.Left,
                0x4D => PetKeyId.Right,
                0x4F => PetKeyId.End,
                0x50 => PetKeyId.Down,
                0x51 => PetKeyId.PageDown,
                0x52 => PetKeyId.Insert,
                0x53 => PetKeyId.Delete,
                0x5B => PetKeyId.LeftWin,
                0x5C or 0x5D => PetKeyId.Menu,
                _ => PetKeyId.None
            };
        }

        return makeCode switch
        {
            0x01 => PetKeyId.Escape,
            0x02 => PetKeyId.D1,
            0x03 => PetKeyId.D2,
            0x04 => PetKeyId.D3,
            0x05 => PetKeyId.D4,
            0x06 => PetKeyId.D5,
            0x07 => PetKeyId.D6,
            0x08 => PetKeyId.D7,
            0x09 => PetKeyId.D8,
            0x0A => PetKeyId.D9,
            0x0B => PetKeyId.D0,
            0x0C => PetKeyId.Minus,
            0x0D => PetKeyId.Equal,
            0x0E => PetKeyId.Backspace,
            0x0F => PetKeyId.Tab,
            0x10 => PetKeyId.Q,
            0x11 => PetKeyId.W,
            0x12 => PetKeyId.E,
            0x13 => PetKeyId.R,
            0x14 => PetKeyId.T,
            0x15 => PetKeyId.Y,
            0x16 => PetKeyId.U,
            0x17 => PetKeyId.I,
            0x18 => PetKeyId.O,
            0x19 => PetKeyId.P,
            0x1A => PetKeyId.LeftBracket,
            0x1B => PetKeyId.RightBracket,
            0x1C => PetKeyId.Enter,
            0x1D => PetKeyId.LeftCtrl,
            0x1E => PetKeyId.A,
            0x1F => PetKeyId.S,
            0x20 => PetKeyId.D,
            0x21 => PetKeyId.F,
            0x22 => PetKeyId.G,
            0x23 => PetKeyId.H,
            0x24 => PetKeyId.J,
            0x25 => PetKeyId.K,
            0x26 => PetKeyId.L,
            0x27 => PetKeyId.Semicolon,
            0x28 => PetKeyId.Apostrophe,
            0x29 => PetKeyId.Grave,
            0x2A => PetKeyId.LeftShift,
            0x2B => PetKeyId.Backslash,
            0x2C => PetKeyId.Z,
            0x2D => PetKeyId.X,
            0x2E => PetKeyId.C,
            0x2F => PetKeyId.V,
            0x30 => PetKeyId.B,
            0x31 => PetKeyId.N,
            0x32 => PetKeyId.M,
            0x33 => PetKeyId.Comma,
            0x34 => PetKeyId.Period,
            0x35 => PetKeyId.Slash,
            0x36 => PetKeyId.RightShift,
            0x38 => PetKeyId.LeftAlt,
            0x39 => PetKeyId.Space,
            0x3A => PetKeyId.CapsLock,
            0x3B => PetKeyId.F1,
            0x3C => PetKeyId.F2,
            0x3D => PetKeyId.F3,
            0x3E => PetKeyId.F4,
            0x3F => PetKeyId.F5,
            0x40 => PetKeyId.F6,
            0x41 => PetKeyId.F7,
            0x42 => PetKeyId.F8,
            0x43 => PetKeyId.F9,
            0x44 => PetKeyId.F10,
            0x57 => PetKeyId.F11,
            0x58 => PetKeyId.F12,
            _ => PetKeyId.None
        };
    }
}
