using System.Collections.Concurrent;
using System.Windows.Media;
using DeskCorral.Native;

namespace DeskCorral.Services;

/// <summary>
/// 围栏底色预设与毛玻璃光学参数（浅色/深色磨砂统一管理，预冻结画刷零运行时堆分配）。
/// </summary>
public sealed record FenceColorPreset(
    string Id,
    string Name,
    string TintHex,
    string HeaderHex,
    bool IsLight)
{
    public SolidColorBrush TintBrush => FencePalette.GetCachedBrush(TintHex);
}

public sealed record FenceOpacityPreset(string Label, double Value);

public static class FencePalette
{
    private static readonly ConcurrentDictionary<string, SolidColorBrush> CachedBrushes = new(StringComparer.OrdinalIgnoreCase);

    public const double DefaultOpacity = 0.50;
    public const byte MinLightForegroundAlpha = 88;
    public static SolidColorBrush LightSwatchBorderBrush { get; } = FreezeBrush("#44000000");
    public static SolidColorBrush DarkSwatchBorderBrush { get; } = FreezeBrush("#52FFFFFF");

    public static SolidColorBrush GetCachedBrush(string hex) =>
        CachedBrushes.GetOrAdd(hex, static h => FreezeBrush(h));

    /// <summary>
    /// 14 套克制耐看的毛玻璃配色预设（7 套浅色磨砂 + 7 套深色磨砂，兼容全部历史深色方案）。
    /// </summary>
    public static IReadOnlyList<FenceColorPreset> Presets { get; } =
    [
        // 浅色磨砂系列（明亮通透，办公环境柔和不沉闷）
        new("frost-white", "霜白玻璃", "#F5F7FA", "#EAEFF7", IsLight: true),
        new("cloud-gray", "浅云灰", "#E4E8EE", "#D6DCE5", IsLight: true),
        new("ice-blue", "冰雾蓝", "#DCEBFF", "#C8DFFA", IsLight: true),
        new("mint-mist", "薄荷青", "#DBF3E8", "#C5EAD9", IsLight: true),
        new("warm-sand", "暖米白", "#F5EFE4", "#E9DFCC", IsLight: true),
        new("sakura-mist", "樱花雾粉", "#F8E3EB", "#EED0DC", IsLight: true),
        new("lavender-mist", "淡薰衣草", "#E9E3F9", "#DBD2F3", IsLight: true),

        // 深色磨砂系列（沉稳护眼，保留全部原有预设并新增中性石墨灰）
        new("graphite-gray", "石墨灰", "#2E333D", "#39404D", IsLight: false),
        new("deep-ocean", "深海蓝", "#151A24", "#1F293B", IsLight: false),
        new("forest-green", "森林绿", "#14201C", "#1D312A", IsLight: false),
        new("midnight-purple", "暗夜紫", "#1B1626", "#27203A", IsLight: false),
        new("warm-charcoal", "暖炭灰", "#201C19", "#302823", IsLight: false),
        new("memo-amber", "备忘暗金", "#1E1B14", "#2E2718", IsLight: false),
        new("obsidian-black", "曜石黑", "#121316", "#1C1E24", IsLight: false)
    ];

    public const double MinOpacity = 0.10;
    public const double MaxOpacity = 1.00;

    /// <summary>
    /// 背景不透明度预设：数值越高越不透明；毛玻璃材质最低一档也保留磨砂雾面，100% 为完全不透出壁纸的实色。
    /// </summary>
    public static IReadOnlyList<FenceOpacityPreset> OpacityPresets { get; } =
    [
        new("20% · 清透玻璃", 0.20),
        new("35% · 轻磨砂", 0.35),
        new("50% · 磨砂", 0.50),
        new("68% · 浓磨砂", 0.68),
        new("85% · 近实色", 0.85),
        new("100% · 实色", 1.00)
    ];

    public static double ClampOpacity(double opacity) =>
        double.IsNaN(opacity) ? DefaultOpacity : Math.Clamp(opacity, MinOpacity, MaxOpacity);

    public static Color ParseHexColor(string? hex, Color fallback)
    {
        if (string.IsNullOrWhiteSpace(hex))
            return fallback;

        try
        {
            if (ColorConverter.ConvertFromString(hex) is Color c)
                return c;
        }
        catch
        {
            // ignore invalid hex
        }
        return fallback;
    }

    /// <summary>
    /// 按 Rec.601 感知亮度判断底色是否属于浅色系，用于自动切换深/浅文字与控件对比度。
    /// </summary>
    public static double GetPerceivedLuminance(Color color) =>
        (0.299 * color.R + 0.587 * color.G + 0.114 * color.B) / 255.0;

    public static bool IsLightColor(Color color) => GetPerceivedLuminance(color) >= 0.58;

    /// <summary>
    /// 结合底色明暗与实际绘制不透明度判断是否应切换为深色文字，防止极低不透明度浅色叠加深色壁纸时对比度不足。
    /// </summary>
    public static bool ShouldUseDarkForeground(Color tintColor, byte effectiveBodyAlpha) =>
        IsLightColor(tintColor) && effectiveBodyAlpha >= MinLightForegroundAlpha;

    public static FenceColorPreset? FindByTintHex(string? tintHex)
    {
        if (string.IsNullOrWhiteSpace(tintHex))
            return null;

        for (int i = 0; i < Presets.Count; i++)
        {
            if (string.Equals(Presets[i].TintHex, tintHex, StringComparison.OrdinalIgnoreCase))
                return Presets[i];
        }
        return null;
    }

    /// <summary>
    /// 毛玻璃最低雾度：浅色底。DWM 亚克力（不带渐变标志）自身已提供模糊与约 15% 的轻雾面，
    /// 这里只需保证最通透档仍有乳白层次，且不低于 <see cref="MinLightForegroundAlpha"/>，让深色文字始终清晰。
    /// </summary>
    public const byte LightGlassFloorAlpha = MinLightForegroundAlpha;

    /// <summary>毛玻璃最低雾度：深色底（烟熏玻璃）。</summary>
    public const byte DarkGlassFloorAlpha = 56;

    /// <summary>
    /// 计算正文/标题栏画刷 Alpha。
    /// - 毛玻璃（Acrylic / GaussianBlur）：滑杆控制“玻璃浓度”，最通透一档也保留一层磨砂雾面，
    ///   从雾度下限平滑升到 100% 实色（低段用缓曲线，让 20%~50% 之间仍有明显的玻璃层次）；
    /// - 纯色半透明：没有模糊可依托，百分比即真实不透明度；
    /// - 所有材质 100% 时都完全盖住背后的壁纸；标题栏比正文略实一档以保留层次。
    /// </summary>
    public static (byte BodyAlpha, byte HeaderAlpha) ComputeSurfaceAlphas(
        Win32Interop.FenceVisualBackdrop backdrop,
        double opacity,
        bool isLight,
        bool isHovered)
    {
        if (backdrop == Win32Interop.FenceVisualBackdrop.Transparent)
            return (1, 1);

        double clamped = ClampOpacity(opacity);
        double bodyValue;

        if (backdrop == Win32Interop.FenceVisualBackdrop.Solid)
        {
            bodyValue = clamped * 255.0;
        }
        else
        {
            double floor = isLight ? LightGlassFloorAlpha : DarkGlassFloorAlpha;
            double t = (clamped - MinOpacity) / (MaxOpacity - MinOpacity);
            bodyValue = floor + (255.0 - floor) * Math.Pow(t, 1.25);

            // 仅“透明转磨砂”模式会传入 isHovered=true：悬停时略加实一档，提示可交互
            if (isHovered)
                bodyValue += 14.0;
        }

        byte body = (byte)Math.Clamp(Math.Round(bodyValue), 20, 255);
        byte header = (byte)Math.Clamp(body + 16, 36, 255);
        return (body, header);
    }

    /// <summary>
    /// 为 DWM ACCENT_ENABLE_ACRYLICBLURBEHIND 生成低不透明度基底色（Alpha >= 1 激活完整 30px 亚克力磨砂，
    /// 同时将具体颜色过渡与通透度留给 WPF RootBorder 平滑动画控制）。
    /// </summary>
    public static uint MakeDwmAcrylicBaseAbgr(Color tintColor, bool isLight)
    {
        byte alpha = isLight ? (byte)0x08 : (byte)0x04;
        return Win32Interop.MakeAbgrColor(alpha, tintColor.R, tintColor.G, tintColor.B);
    }

    public static SolidColorBrush FreezeBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    public static SolidColorBrush FreezeBrush(string hex) =>
        FreezeBrush(ParseHexColor(hex, Colors.Transparent));
}
