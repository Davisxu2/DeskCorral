namespace DeskCorral.Services;

/// <summary>
/// 与刷新率无关的平滑运动数学与阻尼插值工具（纯逻辑、零 UI 依赖）。
/// 在 60 / 120 / 144 / 165 / 240 / 360Hz 等任意显示器刷新率下保持完全一致的物理衰减曲线与响应手感。
/// </summary>
public static class MotionPhysicsHelper
{
    public const double DefaultWheelScrollStepDip = 54.0;
    public const double WheelDampingLambda = 18.0;
    public const double PrecisionTouchpadDampingLambda = 32.0;
    public const double ScrollSettleThresholdDip = 0.25;

    /// <summary>
    /// 帧率无关指数阻尼插值：无论帧间隔是 16.67ms (60Hz) 还是 2.78ms (360Hz)，
    /// 经过相同真实时间后收敛比例完全一致，且不会产生过冲。
    /// </summary>
    public static double Damp(double current, double target, double lambda, double deltaTimeSeconds)
    {
        if (!double.IsFinite(deltaTimeSeconds) || deltaTimeSeconds <= 0.0 || !double.IsFinite(lambda) || lambda <= 0.0)
            return current;

        double factor = 1.0 - Math.Exp(-lambda * deltaTimeSeconds);
        return current + (target - current) * factor;
    }

    /// <summary>
    /// 计算本次滚轮事件的基准起点：同向连滚沿用惯性目标以累加行程，反向急停立即切换为当前可视偏移以实现零延迟转向。
    /// </summary>
    public static double ResolveScrollBaseOffset(
        double currentOffset,
        double targetOffset,
        int wheelDelta,
        bool isAnimating)
    {
        if (!isAnimating || wheelDelta == 0)
            return currentOffset;

        double remaining = targetOffset - currentOffset;
        bool reversing = (wheelDelta < 0 && remaining < 0.0) || (wheelDelta > 0 && remaining > 0.0);
        return reversing ? currentOffset : targetOffset;
    }

    /// <summary>
    /// 根据鼠标滚轮/精确触控板增量计算单次滚动目标偏移量，并钳制在合法滚动范围内。
    /// </summary>
    public static double ComputeNextScrollTarget(
        double baseTargetOffset,
        int wheelDelta,
        double scrollableExtent,
        double wheelLines = 3.0)
    {
        if (scrollableExtent <= 0.0 || wheelDelta == 0)
            return Math.Clamp(baseTargetOffset, 0.0, Math.Max(0.0, scrollableExtent));

        double normalizedLines = wheelLines > 0.0 ? Math.Clamp(wheelLines, 1.0, 12.0) : 3.0;
        double stepPerNotch = DefaultWheelScrollStepDip * (normalizedLines / 3.0);
        double deltaDip = -(wheelDelta / 120.0) * stepPerNotch;
        return Math.Clamp(baseTargetOffset + deltaDip, 0.0, scrollableExtent);
    }

    /// <summary>
    /// 区分传统段落式鼠标滚轮（±120 倍数）与高精度触控板/无极滚轮微增量，自动选择跟手阻尼系数。
    /// </summary>
    public static double SelectScrollDampingLambda(int wheelDelta) =>
        Math.Abs(wheelDelta) < 100 ? PrecisionTouchpadDampingLambda : WheelDampingLambda;

    /// <summary>
    /// 标准化 Windows 驱动回报的截断小数刷新率（如 59.94Hz → 59、143.85Hz → 143、239.76Hz → 239），
    /// 向上对齐至标称整数 VSync 频率，避免 WPF Timeline 帧时钟比真实垂直同步慢 1Hz 而产生周期性掉帧。
    /// </summary>
    public static int NormalizeRefreshRateHz(int rawHz)
    {
        if (rawHz <= 1)
            return RenderPerformancePolicy.DefaultFrameRate;

        return rawHz switch
        {
            59 => 60,
            74 => 75,
            89 => 90,
            119 => 120,
            143 => 144,
            164 => 165,
            179 => 180,
            239 => 240,
            299 => 300,
            359 => 360,
            479 => 480,
            _ => rawHz
        };
    }

    /// <summary>
    /// 标准三次缓出曲线（零过冲，用于拖动松手吸附网格等克制归位动效）。
    /// </summary>
    public static double EaseOutCubic(double t)
    {
        t = Math.Clamp(t, 0.0, 1.0);
        double u = 1.0 - t;
        return 1.0 - u * u * u;
    }
}
