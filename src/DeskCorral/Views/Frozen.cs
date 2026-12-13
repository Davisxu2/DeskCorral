using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace DeskCorral.Views;

/// <summary>
/// 视图层静态共享资源的冻结工厂：冻结后的 Freezable 可跨实例共享、免变更通知开销。
/// 纯色画刷请用 <see cref="Services.FencePalette.FreezeBrush(Color)"/>。
/// </summary>
internal static class Frozen
{
    public static Geometry ParseGeometry(string pathData) => Freeze(Geometry.Parse(pathData));

    public static CubicEase EaseOut() => Freeze(new CubicEase { EasingMode = EasingMode.EaseOut });

    private static T Freeze<T>(T freezable) where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }
}
