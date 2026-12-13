using System.Runtime.InteropServices;

namespace DeskCorral.Native;

/// <summary>
/// 通过 SendInput 回放被钩子吞掉的右键事件。回放事件的 dwExtraInfo 打上 <see cref="DeskCorralInjectionTag"/>，
/// 钩子识别后一律放行，杜绝回放循环。只在后台线程调用。
/// </summary>
public static class MouseInputInjector
{
    /// <summary>"OFNC" —— DeskCorral 注入标记。</summary>
    public static readonly IntPtr DeskCorralInjectionTag = new(0x4F464E43);

    private const uint INPUT_MOUSE = 0;
    private const uint MOUSEEVENTF_RIGHTDOWN = 0x0008;
    private const uint MOUSEEVENTF_RIGHTUP = 0x0010;

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    // INPUT 联合体按最大成员（MOUSEINPUT）布局即可
    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public MOUSEINPUT mi;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, [In] INPUT[] pInputs, int cbSize);

    public static bool RightDown() => Send(MOUSEEVENTF_RIGHTDOWN);

    public static bool RightClick() => Send(MOUSEEVENTF_RIGHTDOWN, MOUSEEVENTF_RIGHTUP);

    private static bool Send(params uint[] flags)
    {
        var inputs = new INPUT[flags.Length];
        for (int i = 0; i < flags.Length; i++)
        {
            inputs[i] = new INPUT
            {
                type = INPUT_MOUSE,
                mi = new MOUSEINPUT { dwFlags = flags[i], dwExtraInfo = DeskCorralInjectionTag }
            };
        }
        return SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>()) == inputs.Length;
    }
}
