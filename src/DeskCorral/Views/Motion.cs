using System.Windows;
using System.Windows.Media;

namespace DeskCorral.Views;

/// <summary>
/// 全局动效降级开关：性能模式或系统“关闭动画效果”时由 <c>FenceManager</c> 置位。
/// 视图层统一通过 <see cref="EffectiveRenderTier"/> 读取渲染层级——降级时返回 0，
/// 让既有的 Tier 0 分支（关闭悬停插值、平滑滚动、入场动画、Acrylic 降级）自动生效。
/// </summary>
public static class Motion
{
    public static bool IsReduced { get; set; }

    /// <summary>WPF 渲染层级；动效降级时返回 0。</summary>
    public static int EffectiveRenderTier => IsReduced ? 0 : RenderCapability.Tier >> 16;

    /// <summary>是否允许播放非必要动效（入场、弹跳、徽标闪烁等）。</summary>
    public static bool AllowsDecorativeAnimation => !IsReduced && SystemParameters.ClientAreaAnimation;

    /// <summary>降级时把过渡时长压为 0（立即到位）。</summary>
    public static TimeSpan Scale(TimeSpan duration) => IsReduced ? TimeSpan.Zero : duration;
}
