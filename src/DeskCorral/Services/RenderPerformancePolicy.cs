using DeskCorral.Models;
using DeskCorral.Native;

namespace DeskCorral.Services;

public enum PetRenderMode
{
    HighRefresh = 0,
    Awake20Fps = 1,
    Capped15Fps = 2,
    PausedIdle = 3,
    Awake12Fps = 4,
    Sleep6Fps = 5
}

/// <summary>
/// 集中管理围栏材质降级、悬停动画开关与显示器刷新率自适应策略（纯逻辑、零 UI 依赖）。
/// 用于在核显、高刷屏、Win10/Win11 DWM 及远程桌面/软件渲染等不同硬件规格下保持稳定流畅交互。
/// </summary>
public static class RenderPerformancePolicy
{
    public static PetRenderMode ResolvePetRenderMode(
        bool performanceOrReducedMotion, bool isActiveOrDragging, bool isSleeping, bool isPausedBySystem)
    {
        if (isPausedBySystem) return PetRenderMode.PausedIdle;
        if (performanceOrReducedMotion)
            return isActiveOrDragging ? PetRenderMode.Capped15Fps : PetRenderMode.PausedIdle;
        if (isActiveOrDragging) return PetRenderMode.HighRefresh;
        return isSleeping ? PetRenderMode.Sleep6Fps : PetRenderMode.Awake12Fps;
    }

    public static TimeSpan PetTimerInterval(PetRenderMode mode) => mode switch
    {
        PetRenderMode.Awake12Fps => TimeSpan.FromSeconds(1.0 / 12),
        PetRenderMode.Sleep6Fps => TimeSpan.FromSeconds(1.0 / 6),
        PetRenderMode.Capped15Fps => TimeSpan.FromSeconds(1.0 / 15),
        PetRenderMode.Awake20Fps => TimeSpan.FromSeconds(1.0 / 20),
        _ => throw new ArgumentOutOfRangeException(nameof(mode))
    };

    public const int DefaultFrameRate = 60;
    public const int MaxAdaptiveFrameRate = 480;
    public const int SoftwareFrameRate = 30;

    /// <summary>
    /// 根据用户材质设置、围栏状态、运动状态与 WPF 硬件加速等级解析最终 DWM 底层材质。
    /// - 透明转模糊模式统一使用轻量 DWM GaussianBlur，避免鼠标划过时同步初始化 Acrylic 造成 50~200ms 卡顿；
    /// - 拖动/缩放/几何动画期间，或 WPF 退化为软件渲染（Tier 0）时，自动将重型 Acrylic 降级为轻量 GaussianBlur。
    /// </summary>
    public static Win32Interop.FenceVisualBackdrop ResolveVisualBackdrop(
        FenceBackdropMode mode,
        bool isPureBlackClock,
        bool isHovered,
        bool isSelectedOrFocused,
        bool isInMotion,
        int renderTier)
    {
        if (isPureBlackClock)
            return Win32Interop.FenceVisualBackdrop.Solid;

        var desired = mode switch
        {
            FenceBackdropMode.AlwaysAcrylic => Win32Interop.FenceVisualBackdrop.Acrylic,
            FenceBackdropMode.AlwaysGaussianBlur => Win32Interop.FenceVisualBackdrop.GaussianBlur,
            FenceBackdropMode.SolidTranslucent => Win32Interop.FenceVisualBackdrop.Solid,
            FenceBackdropMode.TransparentToBlurOnHover => (isHovered || isSelectedOrFocused)
                ? Win32Interop.FenceVisualBackdrop.GaussianBlur
                : Win32Interop.FenceVisualBackdrop.Transparent,
            FenceBackdropMode.TransparentToBlurOnSelect => isSelectedOrFocused
                ? Win32Interop.FenceVisualBackdrop.GaussianBlur
                : Win32Interop.FenceVisualBackdrop.Transparent,
            _ => Win32Interop.FenceVisualBackdrop.Acrylic
        };

        if (desired == Win32Interop.FenceVisualBackdrop.Acrylic && (isInMotion || renderTier <= 0))
            return Win32Interop.FenceVisualBackdrop.GaussianBlur;

        return desired;
    }

    /// <summary>
    /// 解析性能模式是否生效：On → 开启；Off → 关闭；Auto → WPF 渲染层级 &lt; 2 或远程桌面会话时开启。
    /// 系统“关闭动画”只影响动效（见 <see cref="ShouldReduceMotion"/>），不触发材质降级。
    /// </summary>
    public static bool ResolvePerformanceMode(
        PerformanceModePreference preference,
        int renderTier,
        bool isRemoteSession)
    {
        return preference switch
        {
            PerformanceModePreference.On => true,
            PerformanceModePreference.Off => false,
            _ => renderTier < 2 || isRemoteSession
        };
    }

    /// <summary>
    /// 是否应关闭非必要动效：性能模式生效，或用户在 Windows 中关闭了“显示动画效果”。
    /// </summary>
    public static bool ShouldReduceMotion(bool performanceModeActive, bool systemAnimationsDisabled)
        => performanceModeActive || systemAnimationsDisabled;

    /// <summary>
    /// 性能模式生效时使用纯色半透明材质（零 DWM 模糊合成），否则沿用用户选择；绝不回写用户配置。
    /// </summary>
    public static FenceBackdropMode ResolveEffectiveBackdropMode(FenceBackdropMode userMode, bool performanceModeActive)
        => performanceModeActive ? FenceBackdropMode.SolidTranslucent : userMode;

    /// <summary>
    /// 判断是否允许执行悬停微动效。在 WPF Tier 0（纯软件光栅化，如远程桌面/核显驱动异常/虚拟机）下关闭悬停动画，
    /// 保留瞬时高对比度边框与高亮反馈，避免 CPU 软渲染掉帧。
    /// </summary>
    public static bool ShouldAnimateHoverTransition(int renderTier) => renderTier >= 1;

    /// <summary>
    /// 判断鼠标悬停/离开时是否需要对整窗背景画刷做颜色插值动画。
    /// 常驻材质（始终亚克力 / 轻量高斯模糊 / 纯色半透明）在悬停时保持底色与高光层稳定、仅瞬时提亮 1px 边框，
    /// 彻底避免鼠标每次经过围栏都触发整窗 180ms 连续 DWM 模糊重合成风暴。
    /// </summary>
    public static bool ShouldAnimateHoverSurfaceColor(
        FenceBackdropMode mode,
        bool isPureBlackClock)
    {
        if (isPureBlackClock)
            return false;

        return mode is FenceBackdropMode.TransparentToBlurOnHover or FenceBackdropMode.TransparentToBlurOnSelect;
    }

    /// <summary>
    /// 结合显示器实际刷新率、WPF 渲染层级与当前 DWM 材质计算推荐动画帧率：
    /// - Tier 0（软件渲染）：30fps；
    /// - Tier 1（部分硬件加速）：封顶 60fps；
    /// - Tier 2+（完整 DirectX 硬件加速）：完整匹配显示器真实刷新率（60~480Hz，自动标准化 59/119/143/239Hz 等小数频点）。
    /// 注：窗口移动/缩放/排布等几何运动期已由 <see cref="ResolveVisualBackdrop"/> 自动切换为轻量 GaussianBlur，
    /// 静止窗口内的 GPU 悬停/点击/入场/滚动动效可直接满帧匹配显示器刷新率。
    /// </summary>
    public static int GetRecommendedAnimationFrameRate(
        int displayRefreshHz,
        int renderTier,
        Win32Interop.FenceVisualBackdrop activeBackdrop = Win32Interop.FenceVisualBackdrop.GaussianBlur)
    {
        _ = activeBackdrop;

        if (renderTier <= 0)
            return SoftwareFrameRate;

        if (renderTier == 1)
            return DefaultFrameRate;

        int safeHz = MotionPhysicsHelper.NormalizeRefreshRateHz(displayRefreshHz);
        return Math.Clamp(safeHz, DefaultFrameRate, MaxAdaptiveFrameRate);
    }

    /// <summary>
    /// 计算用于高回报率鼠标（500–1000Hz）实时缩放的最小 DWM 批提交间隔（毫秒），
    /// 既严格贴合显示器真实 Hz（如 144Hz ≈ 6.25ms、240Hz ≈ 3.75ms），又防止单帧内反复触发 EndDeferWindowPos。
    /// </summary>
    public static double ComputeMinFrameIntervalMs(int displayRefreshHz)
    {
        int hz = Math.Clamp(MotionPhysicsHelper.NormalizeRefreshRateHz(displayRefreshHz), DefaultFrameRate, MaxAdaptiveFrameRate);
        // 留出 10% 余量，确保不因系统计时器抖动错过当前 VSync 窗口
        return (1000.0 / hz) * 0.90;
    }
}
