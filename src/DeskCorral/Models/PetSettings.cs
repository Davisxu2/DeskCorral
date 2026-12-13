namespace DeskCorral.Models;

/// <summary>
/// 桌面小猫毛色主题
/// </summary>
public enum PetCoat
{
    /// <summary>经典奶白猫</summary>
    White = 0,

    /// <summary>温暖橘猫（额头虎斑）</summary>
    Orange = 1,

    /// <summary>丝绒黑猫（琥珀金瞳）</summary>
    Black = 2,

    /// <summary>英短蓝猫（雾蓝灰 + 琥珀瞳）</summary>
    Blue = 3,

    // 4 为已移除的形象，保留空位不再复用；旧配置读取时回退为 White


    /// <summary>自定义分层 PNG 皮肤包（2-Bone IK 连续变形手臂 + 连击演出 + 键鼠联动）</summary>
    CustomSkin = 5,

    /// <summary>元气柴犬（赤柴白面 + 奶白豆豆眉 + 开心小舌头）</summary>
    Shiba = 6,

    /// <summary>奶油小狗（奶白毛色 + 暖焦糖垂耳 + 开心小舌头）</summary>
    CreamPuppy = 7
}

/// <summary>
/// 桌面打字小猫持久化配置
/// </summary>
public sealed class PetSettings
{
    public const double MinScale = 0.6;
    public const double MaxScale = 1.8;
    public const double MinOpacity = 0.4;
    public const double MaxOpacity = 1.0;

    /// <summary>是否显示桌面小猫</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>毛色主题 / 角色形象</summary>
    public PetCoat Coat { get; set; } = PetCoat.White;

    /// <summary>自定义分层 PNG 皮肤包目录名（位于 %AppData%\DeskCorral\pet-skins\&lt;CustomSkinId&gt;）</summary>
    public string CustomSkinId { get; set; } = string.Empty;

    /// <summary>是否启用键鼠联动（在键盘旁显示跟随移动与左右键反馈的迷你鼠标）</summary>
    public bool ShowMouseCompanion { get; set; } = true;

    /// <summary>是否显示打字连击徽章与里程碑演出（×10 / ×30 / ×60 / ×100）</summary>
    public bool ShowComboBadge { get; set; } = true;

    /// <summary>窗口缩放倍率 (0.6 ~ 1.8)</summary>
    public double Scale { get; set; } = 1.0;

    /// <summary>自定义窗口左上角 X 坐标（null 表示自动停靠主屏右下角）</summary>
    public double? Left { get; set; }

    /// <summary>自定义窗口左上角 Y 坐标（null 表示自动停靠主屏右下角）</summary>
    public double? Top { get; set; }

    /// <summary>是否置顶悬浮（关闭则贴附桌面层，与围栏一致不遮挡普通应用）</summary>
    public bool AlwaysOnTop { get; set; } = true;

    /// <summary>是否开启鼠标穿透（开启后点击将直接穿过小猫，可从托盘或设置关闭）</summary>
    public bool ClickThrough { get; set; }

    /// <summary>整体不透明度 (0.4 ~ 1.0)</summary>
    public double Opacity { get; set; } = 1.0;

    /// <summary>无键盘输入多少秒后自动打盹（0 表示禁用打盹）</summary>
    public int SleepAfterSeconds { get; set; } = 25;

    public void Normalize()
    {
        if (!Enum.IsDefined(Coat))
            Coat = PetCoat.White;

        CustomSkinId = SanitizeSkinId(CustomSkinId);

        if (double.IsNaN(Scale) || double.IsInfinity(Scale))
            Scale = 1.0;
        else
            Scale = Math.Clamp(Scale, MinScale, MaxScale);

        if (double.IsNaN(Opacity) || double.IsInfinity(Opacity))
            Opacity = 1.0;
        else
            Opacity = Math.Clamp(Opacity, MinOpacity, MaxOpacity);

        if (SleepAfterSeconds < 0)
            SleepAfterSeconds = 0;
        else if (SleepAfterSeconds > 600)
            SleepAfterSeconds = 600;

        if (Left.HasValue && (double.IsNaN(Left.Value) || double.IsInfinity(Left.Value)))
            Left = null;
        if (Top.HasValue && (double.IsNaN(Top.Value) || double.IsInfinity(Top.Value)))
            Top = null;
    }

    public static string SanitizeSkinId(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return string.Empty;

        string trimmed = raw.Trim();
        if (trimmed.Contains("..", StringComparison.Ordinal) ||
            trimmed.IndexOfAny(['/', '\\', ':', '*', '?', '"', '<', '>', '|']) >= 0)
        {
            return string.Empty;
        }

        return trimmed.Length > 64 ? trimmed[..64] : trimmed;
    }
}
