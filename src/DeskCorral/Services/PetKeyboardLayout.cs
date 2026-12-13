namespace DeskCorral.Services;

/// <summary>
/// 75% 紧凑型 ANSI 实体机械键盘的 84 个物理键位标识。
/// </summary>
public enum PetKeyId
{
    None = -1,

    // Row 0: F 功能键行 (16u)
    Escape = 0,
    F1,
    F2,
    F3,
    F4,
    F5,
    F6,
    F7,
    F8,
    F9,
    F10,
    F11,
    F12,
    PrintScreen,
    Insert,
    Delete,

    // Row 1: 数字行 (16u)
    Grave,
    D1,
    D2,
    D3,
    D4,
    D5,
    D6,
    D7,
    D8,
    D9,
    D0,
    Minus,
    Equal,
    Backspace,
    Home,

    // Row 2: QWERTY 行 (16u)
    Tab,
    Q,
    W,
    E,
    R,
    T,
    Y,
    U,
    I,
    O,
    P,
    LeftBracket,
    RightBracket,
    Backslash,
    PageUp,

    // Row 3: 主键行 (16u)
    CapsLock,
    A,
    S,
    D,
    F,
    G,
    H,
    J,
    K,
    L,
    Semicolon,
    Apostrophe,
    Enter,
    PageDown,

    // Row 4: Shift 行 (16u)
    LeftShift,
    Z,
    X,
    C,
    V,
    B,
    N,
    M,
    Comma,
    Period,
    Slash,
    RightShift,
    Up,
    End,

    // Row 5: 底部修饰键、空格与方向键行 (16u)
    LeftCtrl,
    LeftWin,
    LeftAlt,
    Space,
    RightAlt,
    Menu,
    RightCtrl,
    Left,
    Down,
    Right
}

/// <summary>
/// 键帽配色分组，还原双色 PBT 机械键盘视觉层次。
/// </summary>
public enum PetKeyStyle
{
    Alpha = 0,
    Modifier = 1,
    AccentEsc = 2,
    AccentEnter = 3,
    Space = 4
}

/// <summary>
/// 单个物理键帽的布局规格。
/// </summary>
public readonly record struct PetKeySpec(
    PetKeyId Id,
    int Index,
    string Legend,
    int Row,
    double ColUnits,
    double WidthUnits,
    PetKeyStyle Style,
    PetPawSide DefaultPaw,
    PetKeyZone Zone,
    ushort AsyncVKey,
    double FontSize = 6.2);

/// <summary>
/// 键盘内胆坐标系中的键帽矩形。
/// </summary>
public readonly record struct PetKeyRect(double X, double Y, double Width, double Height)
{
    public double CenterX => X + Width * 0.5;
    public double CenterY => Y + Height * 0.5;
}

/// <summary>
/// 84 键 75% 紧凑型 ANSI 机械键盘的单一事实布局定义（6 行 × 16.0u）。
/// 纯数据与几何计算，与 WPF 解耦，便于渲染与单元测试共用。
/// </summary>
public static class PetKeyboardLayout
{
    public const int RowCount = 6;
    public const double TotalUnits = 16.0;
    public const double KeyGapX = 1.5;
    public const double KeyGapY = 2.0;
    public const double FunctionRowExtraGap = 0.6;
    public const double FunctionRowHeightRatio = 0.83;

    public static IReadOnlyList<PetKeySpec> Keys => s_keys;

    public static int KeyCount => s_keys.Length;

    private static readonly PetKeySpec[] s_keys = BuildKeys();

    public static bool TryGetSpec(PetKeyId id, out PetKeySpec spec)
    {
        int index = (int)id;
        if ((uint)index < (uint)s_keys.Length)
        {
            spec = s_keys[index];
            return true;
        }

        spec = default;
        return false;
    }

    public static int GetIndex(PetKeyId id)
    {
        int index = (int)id;
        return (uint)index < (uint)s_keys.Length ? index : -1;
    }

    /// <summary>
    /// 在给定的键盘键帽区宽高内，计算指定键帽的精确矩形（不重叠、对齐边界）。
    /// </summary>
    public static PetKeyRect ComputeKeyRect(in PetKeySpec spec, double areaWidth, double areaHeight)
    {
        double unitPitch = areaWidth / TotalUnits;
        double x = spec.ColUnits * unitPitch + KeyGapX * 0.5;
        double w = Math.Max(2.0, spec.WidthUnits * unitPitch - KeyGapX);

        double totalVerticalGaps = (RowCount - 1) * KeyGapY + FunctionRowExtraGap;
        double mainRowHeight = Math.Max(2.0, (areaHeight - totalVerticalGaps) / (5.0 + FunctionRowHeightRatio));
        double fnRowHeight = mainRowHeight * FunctionRowHeightRatio;

        double y;
        double h;
        if (spec.Row == 0)
        {
            y = 0.0;
            h = fnRowHeight;
        }
        else
        {
            y = fnRowHeight + KeyGapY + FunctionRowExtraGap + (spec.Row - 1) * (mainRowHeight + KeyGapY);
            h = mainRowHeight;
        }

        return new PetKeyRect(x, y, w, h);
    }

    private static PetKeySpec[] BuildKeys()
    {
        var list = new List<PetKeySpec>(84);

        void AddRow(int row, params (PetKeyId Id, string Legend, double Width, PetKeyStyle Style, PetPawSide Paw, PetKeyZone Zone, ushort VKey, double FontSize)[] items)
        {
            double col = 0.0;
            foreach (var item in items)
            {
                list.Add(new PetKeySpec(
                    Id: item.Id,
                    Index: list.Count,
                    Legend: item.Legend,
                    Row: row,
                    ColUnits: col,
                    WidthUnits: item.Width,
                    Style: item.Style,
                    DefaultPaw: item.Paw,
                    Zone: item.Zone,
                    AsyncVKey: item.VKey,
                    FontSize: item.FontSize));
                col += item.Width;
            }
        }

        // Row 0: F 功能键行（F1-F4 / F5-F8 / F9-F12 双色分组，还原机械键盘真实视觉）
        AddRow(0,
            (PetKeyId.Escape, "Esc", 1.0, PetKeyStyle.AccentEsc, PetPawSide.Left, PetKeyZone.LeftTop, 0x1B, 4.7),
            (PetKeyId.F1, "F1", 1.0, PetKeyStyle.Alpha, PetPawSide.Left, PetKeyZone.LeftTop, 0x70, 4.9),
            (PetKeyId.F2, "F2", 1.0, PetKeyStyle.Alpha, PetPawSide.Left, PetKeyZone.LeftTop, 0x71, 4.9),
            (PetKeyId.F3, "F3", 1.0, PetKeyStyle.Alpha, PetPawSide.Left, PetKeyZone.LeftTop, 0x72, 4.9),
            (PetKeyId.F4, "F4", 1.0, PetKeyStyle.Alpha, PetPawSide.Left, PetKeyZone.LeftTop, 0x73, 4.9),
            (PetKeyId.F5, "F5", 1.0, PetKeyStyle.Modifier, PetPawSide.Left, PetKeyZone.LeftTop, 0x74, 4.9),
            (PetKeyId.F6, "F6", 1.0, PetKeyStyle.Modifier, PetPawSide.Right, PetKeyZone.RightTop, 0x75, 4.9),
            (PetKeyId.F7, "F7", 1.0, PetKeyStyle.Modifier, PetPawSide.Right, PetKeyZone.RightTop, 0x76, 4.9),
            (PetKeyId.F8, "F8", 1.0, PetKeyStyle.Modifier, PetPawSide.Right, PetKeyZone.RightTop, 0x77, 4.9),
            (PetKeyId.F9, "F9", 1.0, PetKeyStyle.Alpha, PetPawSide.Right, PetKeyZone.RightTop, 0x78, 4.9),
            (PetKeyId.F10, "F10", 1.0, PetKeyStyle.Alpha, PetPawSide.Right, PetKeyZone.RightTop, 0x79, 4.4),
            (PetKeyId.F11, "F11", 1.0, PetKeyStyle.Alpha, PetPawSide.Right, PetKeyZone.RightTop, 0x7A, 4.4),
            (PetKeyId.F12, "F12", 1.0, PetKeyStyle.Alpha, PetPawSide.Right, PetKeyZone.RightTop, 0x7B, 4.4),
            (PetKeyId.PrintScreen, "Prt", 1.0, PetKeyStyle.Modifier, PetPawSide.Right, PetKeyZone.RightTop, 0x2C, 4.5),
            (PetKeyId.Insert, "Ins", 1.0, PetKeyStyle.Modifier, PetPawSide.Right, PetKeyZone.RightTop, 0x2D, 4.5),
            (PetKeyId.Delete, "Del", 1.0, PetKeyStyle.Modifier, PetPawSide.Right, PetKeyZone.RightTop, 0x2E, 4.5));

        // Row 1: 数字行
        AddRow(1,
            (PetKeyId.Grave, "`", 1.0, PetKeyStyle.Alpha, PetPawSide.Left, PetKeyZone.LeftTop, 0xC0, 6.2),
            (PetKeyId.D1, "1", 1.0, PetKeyStyle.Alpha, PetPawSide.Left, PetKeyZone.LeftTop, (ushort)'1', 6.0),
            (PetKeyId.D2, "2", 1.0, PetKeyStyle.Alpha, PetPawSide.Left, PetKeyZone.LeftTop, (ushort)'2', 6.0),
            (PetKeyId.D3, "3", 1.0, PetKeyStyle.Alpha, PetPawSide.Left, PetKeyZone.LeftTop, (ushort)'3', 6.0),
            (PetKeyId.D4, "4", 1.0, PetKeyStyle.Alpha, PetPawSide.Left, PetKeyZone.LeftTop, (ushort)'4', 6.0),
            (PetKeyId.D5, "5", 1.0, PetKeyStyle.Alpha, PetPawSide.Left, PetKeyZone.LeftTop, (ushort)'5', 6.0),
            (PetKeyId.D6, "6", 1.0, PetKeyStyle.Alpha, PetPawSide.Right, PetKeyZone.RightTop, (ushort)'6', 6.0),
            (PetKeyId.D7, "7", 1.0, PetKeyStyle.Alpha, PetPawSide.Right, PetKeyZone.RightTop, (ushort)'7', 6.0),
            (PetKeyId.D8, "8", 1.0, PetKeyStyle.Alpha, PetPawSide.Right, PetKeyZone.RightTop, (ushort)'8', 6.0),
            (PetKeyId.D9, "9", 1.0, PetKeyStyle.Alpha, PetPawSide.Right, PetKeyZone.RightTop, (ushort)'9', 6.0),
            (PetKeyId.D0, "0", 1.0, PetKeyStyle.Alpha, PetPawSide.Right, PetKeyZone.RightTop, (ushort)'0', 6.0),
            (PetKeyId.Minus, "-", 1.0, PetKeyStyle.Alpha, PetPawSide.Right, PetKeyZone.RightTop, 0xBD, 6.5),
            (PetKeyId.Equal, "=", 1.0, PetKeyStyle.Alpha, PetPawSide.Right, PetKeyZone.RightTop, 0xBB, 6.2),
            (PetKeyId.Backspace, "⌫", 2.0, PetKeyStyle.Modifier, PetPawSide.Right, PetKeyZone.RightTop, 0x08, 6.5),
            (PetKeyId.Home, "Hm", 1.0, PetKeyStyle.Modifier, PetPawSide.Right, PetKeyZone.RightTop, 0x24, 4.5));

        // Row 2: QWERTY 行
        AddRow(2,
            (PetKeyId.Tab, "Tab", 1.5, PetKeyStyle.Modifier, PetPawSide.Left, PetKeyZone.LeftTop, 0x09, 5.2),
            (PetKeyId.Q, "Q", 1.0, PetKeyStyle.Alpha, PetPawSide.Left, PetKeyZone.LeftTop, (ushort)'Q', 6.2),
            (PetKeyId.W, "W", 1.0, PetKeyStyle.Alpha, PetPawSide.Left, PetKeyZone.LeftTop, (ushort)'W', 6.0),
            (PetKeyId.E, "E", 1.0, PetKeyStyle.Alpha, PetPawSide.Left, PetKeyZone.LeftTop, (ushort)'E', 6.2),
            (PetKeyId.R, "R", 1.0, PetKeyStyle.Alpha, PetPawSide.Left, PetKeyZone.LeftTop, (ushort)'R', 6.2),
            (PetKeyId.T, "T", 1.0, PetKeyStyle.Alpha, PetPawSide.Left, PetKeyZone.LeftTop, (ushort)'T', 6.2),
            (PetKeyId.Y, "Y", 1.0, PetKeyStyle.Alpha, PetPawSide.Right, PetKeyZone.RightTop, (ushort)'Y', 6.2),
            (PetKeyId.U, "U", 1.0, PetKeyStyle.Alpha, PetPawSide.Right, PetKeyZone.RightTop, (ushort)'U', 6.2),
            (PetKeyId.I, "I", 1.0, PetKeyStyle.Alpha, PetPawSide.Right, PetKeyZone.RightTop, (ushort)'I', 6.2),
            (PetKeyId.O, "O", 1.0, PetKeyStyle.Alpha, PetPawSide.Right, PetKeyZone.RightTop, (ushort)'O', 6.2),
            (PetKeyId.P, "P", 1.0, PetKeyStyle.Alpha, PetPawSide.Right, PetKeyZone.RightTop, (ushort)'P', 6.2),
            (PetKeyId.LeftBracket, "[", 1.0, PetKeyStyle.Alpha, PetPawSide.Right, PetKeyZone.RightTop, 0xDB, 6.0),
            (PetKeyId.RightBracket, "]", 1.0, PetKeyStyle.Alpha, PetPawSide.Right, PetKeyZone.RightTop, 0xDD, 6.0),
            (PetKeyId.Backslash, "\\", 1.5, PetKeyStyle.Modifier, PetPawSide.Right, PetKeyZone.RightTop, 0xDC, 6.0),
            (PetKeyId.PageUp, "PU", 1.0, PetKeyStyle.Modifier, PetPawSide.Right, PetKeyZone.RightTop, 0x21, 4.6));

        // Row 3: 主键行
        AddRow(3,
            (PetKeyId.CapsLock, "Caps", 1.75, PetKeyStyle.Modifier, PetPawSide.Left, PetKeyZone.LeftMid, 0x14, 5.0),
            (PetKeyId.A, "A", 1.0, PetKeyStyle.Alpha, PetPawSide.Left, PetKeyZone.LeftMid, (ushort)'A', 6.2),
            (PetKeyId.S, "S", 1.0, PetKeyStyle.Alpha, PetPawSide.Left, PetKeyZone.LeftMid, (ushort)'S', 6.2),
            (PetKeyId.D, "D", 1.0, PetKeyStyle.Alpha, PetPawSide.Left, PetKeyZone.LeftMid, (ushort)'D', 6.2),
            (PetKeyId.F, "F", 1.0, PetKeyStyle.Alpha, PetPawSide.Left, PetKeyZone.LeftMid, (ushort)'F', 6.2),
            (PetKeyId.G, "G", 1.0, PetKeyStyle.Alpha, PetPawSide.Left, PetKeyZone.LeftMid, (ushort)'G', 6.2),
            (PetKeyId.H, "H", 1.0, PetKeyStyle.Alpha, PetPawSide.Right, PetKeyZone.RightMid, (ushort)'H', 6.2),
            (PetKeyId.J, "J", 1.0, PetKeyStyle.Alpha, PetPawSide.Right, PetKeyZone.RightMid, (ushort)'J', 6.2),
            (PetKeyId.K, "K", 1.0, PetKeyStyle.Alpha, PetPawSide.Right, PetKeyZone.RightMid, (ushort)'K', 6.2),
            (PetKeyId.L, "L", 1.0, PetKeyStyle.Alpha, PetPawSide.Right, PetKeyZone.RightMid, (ushort)'L', 6.2),
            (PetKeyId.Semicolon, ";", 1.0, PetKeyStyle.Alpha, PetPawSide.Right, PetKeyZone.RightMid, 0xBA, 6.2),
            (PetKeyId.Apostrophe, "'", 1.0, PetKeyStyle.Alpha, PetPawSide.Right, PetKeyZone.RightMid, 0xDE, 6.2),
            (PetKeyId.Enter, "↵", 2.25, PetKeyStyle.AccentEnter, PetPawSide.Right, PetKeyZone.RightMid, 0x0D, 6.8),
            (PetKeyId.PageDown, "PD", 1.0, PetKeyStyle.Modifier, PetPawSide.Right, PetKeyZone.RightMid, 0x22, 4.6));

        // Row 4: Shift 行
        AddRow(4,
            (PetKeyId.LeftShift, "Shift", 2.25, PetKeyStyle.Modifier, PetPawSide.Left, PetKeyZone.LeftBot, 0xA0, 5.2),
            (PetKeyId.Z, "Z", 1.0, PetKeyStyle.Alpha, PetPawSide.Left, PetKeyZone.LeftBot, (ushort)'Z', 6.2),
            (PetKeyId.X, "X", 1.0, PetKeyStyle.Alpha, PetPawSide.Left, PetKeyZone.LeftBot, (ushort)'X', 6.2),
            (PetKeyId.C, "C", 1.0, PetKeyStyle.Alpha, PetPawSide.Left, PetKeyZone.LeftBot, (ushort)'C', 6.2),
            (PetKeyId.V, "V", 1.0, PetKeyStyle.Alpha, PetPawSide.Left, PetKeyZone.LeftBot, (ushort)'V', 6.2),
            (PetKeyId.B, "B", 1.0, PetKeyStyle.Alpha, PetPawSide.Left, PetKeyZone.LeftBot, (ushort)'B', 6.2),
            (PetKeyId.N, "N", 1.0, PetKeyStyle.Alpha, PetPawSide.Right, PetKeyZone.RightBot, (ushort)'N', 6.2),
            (PetKeyId.M, "M", 1.0, PetKeyStyle.Alpha, PetPawSide.Right, PetKeyZone.RightBot, (ushort)'M', 6.0),
            (PetKeyId.Comma, ",", 1.0, PetKeyStyle.Alpha, PetPawSide.Right, PetKeyZone.RightBot, 0xBC, 6.2),
            (PetKeyId.Period, ".", 1.0, PetKeyStyle.Alpha, PetPawSide.Right, PetKeyZone.RightBot, 0xBE, 6.2),
            (PetKeyId.Slash, "/", 1.0, PetKeyStyle.Alpha, PetPawSide.Right, PetKeyZone.RightBot, 0xBF, 6.0),
            (PetKeyId.RightShift, "⇧", 1.75, PetKeyStyle.Modifier, PetPawSide.Right, PetKeyZone.RightBot, 0xA1, 6.2),
            (PetKeyId.Up, "↑", 1.0, PetKeyStyle.Modifier, PetPawSide.Right, PetKeyZone.RightBot, 0x26, 6.2),
            (PetKeyId.End, "End", 1.0, PetKeyStyle.Modifier, PetPawSide.Right, PetKeyZone.RightBot, 0x23, 4.5));

        // Row 5: 底部修饰键、空格与方向键行
        AddRow(5,
            (PetKeyId.LeftCtrl, "Ctrl", 1.25, PetKeyStyle.Modifier, PetPawSide.Left, PetKeyZone.LeftBot, 0xA2, 4.9),
            (PetKeyId.LeftWin, "Win", 1.25, PetKeyStyle.Modifier, PetPawSide.Left, PetKeyZone.LeftBot, 0x5B, 4.8),
            (PetKeyId.LeftAlt, "Alt", 1.25, PetKeyStyle.Modifier, PetPawSide.Left, PetKeyZone.LeftBot, 0xA4, 5.0),
            (PetKeyId.Space, "", 6.25, PetKeyStyle.Space, PetPawSide.Left, PetKeyZone.Space, 0x20, 5.5),
            (PetKeyId.RightAlt, "Alt", 1.0, PetKeyStyle.Modifier, PetPawSide.Right, PetKeyZone.RightBot, 0xA5, 4.6),
            (PetKeyId.Menu, "Fn", 1.0, PetKeyStyle.Modifier, PetPawSide.Right, PetKeyZone.RightBot, 0x5D, 4.8),
            (PetKeyId.RightCtrl, "Ctrl", 1.0, PetKeyStyle.Modifier, PetPawSide.Right, PetKeyZone.RightBot, 0xA3, 4.4),
            (PetKeyId.Left, "←", 1.0, PetKeyStyle.Modifier, PetPawSide.Right, PetKeyZone.RightBot, 0x25, 6.2),
            (PetKeyId.Down, "↓", 1.0, PetKeyStyle.Modifier, PetPawSide.Right, PetKeyZone.RightBot, 0x28, 6.2),
            (PetKeyId.Right, "→", 1.0, PetKeyStyle.Modifier, PetPawSide.Right, PetKeyZone.RightBot, 0x27, 6.2));

        return list.ToArray();
    }
}
