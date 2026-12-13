namespace DeskCorral.Services;

/// <summary>
/// 2D 浮点坐标点（值类型，避免每帧动画与网格变形堆分配）。
/// </summary>
public readonly record struct PetPoint2D(double X, double Y);

/// <summary>
/// 分层皮肤表情枚举（对应 idle / smirk / cool / surprise 四态立绘）。
/// </summary>
public enum PetSkinMood
{
    Idle = 0,
    Smirk = 1,
    Cool = 2,
    Surprise = 3
}

/// <summary>
/// 手臂当前行为模式。
/// </summary>
public enum PetHandMode
{
    Idle = 0,
    Key = 1,
    Mouse = 2,
    Cheer = 3,
    Sleep = 4
}

/// <summary>
/// 两段 IK 手臂求解结果（肩、肘、腕、指尖及伸展系数）。
/// </summary>
public readonly record struct PetArmPose(
    PetPoint2D Shoulder,
    PetPoint2D Elbow,
    PetPoint2D Wrist,
    PetPoint2D Tip,
    double Extension);

/// <summary>
/// 连击里程碑触发演出状态。
/// </summary>
public sealed record PetComboReaction(
    int Level,
    double StartedAtMs,
    double UntilMs,
    PetSkinMood Mood,
    string Title);

/// <summary>
/// 抬手弧线插值轨迹（三次 Hermite 曲线 + 抛物线抬高弧度，支持随时打断）。
/// </summary>
public readonly record struct PetHandTravel(
    PetPoint2D From,
    PetPoint2D Velocity,
    PetPoint2D To,
    double StartedAtMs,
    double DurationMs,
    double Lift);

/// <summary>
/// 纯数学 2-Bone IK 手臂运动、阻尼弹簧、连续网格蒙皮变形与打字连击引擎。
/// 完全独立于 WPF UI，全部基于真实时间步长 dt（适配 60Hz / 120Hz / 240Hz 显示器）。
/// </summary>
public static class PetIkMotionEngine
{
    public const int ArmGridCols = 8;
    public const int ArmGridRows = 14;
    public const int ArmVertexCount = (ArmGridCols + 1) * (ArmGridRows + 1);

    /// <summary>
    /// 临界阻尼弹簧步进（解析指数形式，无振荡、与刷新率无关）。
    /// </summary>
    public static (double Pos, double Vel) SpringStep(double pos, double vel, double target, double omega, double dt)
    {
        double e = Math.Exp(-omega * dt);
        double d = pos - target;
        double j = vel + omega * d;
        double nextPos = target + (d + j * dt) * e;
        double nextVel = (vel - omega * j * dt) * e;
        return (nextPos, nextVel);
    }

    /// <summary>
    /// 评估 Hermite 抬手弧线轨迹在 nowMs 时刻的精确位置。
    /// </summary>
    public static PetPoint2D EvaluateTravel(in PetHandTravel travel, double nowMs)
    {
        double t = travel.DurationMs > 1e-4
            ? Math.Clamp((nowMs - travel.StartedAtMs) / travel.DurationMs, 0.0, 1.0)
            : 1.0;
        double t2 = t * t;
        double t3 = t2 * t;
        double durSec = travel.DurationMs / 1000.0;

        double h00 = 2.0 * t3 - 3.0 * t2 + 1.0;
        double h10 = t3 - 2.0 * t2 + t;
        double h01 = -2.0 * t3 + 3.0 * t2;

        double x = h00 * travel.From.X + h10 * travel.Velocity.X * durSec + h01 * travel.To.X;
        double liftOffset = 16.0 * t2 * (1.0 - t) * (1.0 - t) * travel.Lift;
        double y = h00 * travel.From.Y + h10 * travel.Velocity.Y * durSec + h01 * travel.To.Y - liftOffset;
        return new PetPoint2D(x, y);
    }

    /// <summary>
    /// 解析 2-Bone IK 求解：根据肩部坐标与目标指尖坐标计算自然的肘部外张与手腕位置。
    /// 支持边缘键帽的轻微弹性伸展，保证指尖精准落在目标键帽上。
    /// </summary>
    public static PetArmPose SolveTwoBoneArm(
        PetPoint2D shoulder,
        PetPoint2D tip,
        bool isLeft,
        double squash = 0.0,
        double palmAngleRad = 0.0,
        double upperLength = 42.0,
        double foreLength = 40.0,
        double palmLength = 10.5)
    {
        double wristX = tip.X + Math.Sin(palmAngleRad) * palmLength;
        double wristY = tip.Y - Math.Cos(palmAngleRad) * palmLength * (1.0 - squash * 0.14);
        var wrist = new PetPoint2D(wristX, wristY);

        double dx = wrist.X - shoulder.X;
        double dy = wrist.Y - shoulder.Y;
        double dist = Math.Max(0.001, Math.Sqrt(dx * dx + dy * dy));

        double nominalReach = upperLength + foreLength;
        double compression = Math.Clamp(dist / (nominalReach * 0.92), 0.32, 1.0);
        double maxReach = nominalReach * 0.99 * compression;
        double extension = Math.Max(1.0, dist / Math.Max(0.001, maxReach));

        double a = upperLength * compression * extension;
        double b = foreLength * compression * extension;

        double along = (a * a - b * b + dist * dist) / (2.0 * dist);
        double height = Math.Sqrt(Math.Max(0.0, a * a - along * along));

        double sign = isLeft ? -1.0 : 1.0;
        double ux = dx / dist;
        double uy = dy / dist;

        var elbow = new PetPoint2D(
            shoulder.X + ux * along + uy * height * sign,
            shoulder.Y + uy * along - ux * height * sign);

        return new PetArmPose(shoulder, elbow, wrist, tip, extension);
    }

    /// <summary>
    /// 使用三段连续平滑骨骼蒙皮（肩→肘→腕→指尖）将源图规则网格变形至目标 IK 姿态。
    /// 写入预分配的 output 缓冲区（长度 >= ArmVertexCount），零堆分配。
    /// </summary>
    /// <param name="srcBones">源手臂图中的 4 个归一化骨骼关键点 (0..1)：[肩, 肘, 腕, 指尖]。</param>
    /// <param name="srcAspect">源图宽高比 (width / height)。</param>
    /// <param name="pose">目标画布坐标系中的 2-Bone IK 姿态。</param>
    /// <param name="widthScale">手臂粗细相对系数。</param>
    /// <param name="squash">敲键落地掌心微挤压强度 (0..1)。</param>
    /// <param name="mouseClickLeft">握鼠态鼠标左键按压强度 (0..1)。</param>
    /// <param name="mouseClickRight">握鼠态鼠标右键按压强度 (0..1)。</param>
    /// <param name="isMouseMode">当前是否处于握鼠模式。</param>
    /// <param name="output">长度至少为 ArmVertexCount 的输出顶点缓冲。</param>
    public static void DeformArmGrid(
        ReadOnlySpan<PetPoint2D> srcBones,
        double srcAspect,
        in PetArmPose pose,
        double widthScale,
        double squash,
        double mouseClickLeft,
        double mouseClickRight,
        bool isMouseMode,
        Span<PetPoint2D> output)
    {
        if (srcBones.Length < 4 || output.Length < ArmVertexCount)
            return;

        // 将源坐标统一到以高度 = 1.0 为基准的各向同性空间 (x in [0..srcAspect], y in [0..1])
        PetPoint2D s0 = new(srcBones[0].X * srcAspect, srcBones[0].Y);
        PetPoint2D s1 = new(srcBones[1].X * srcAspect, srcBones[1].Y);
        PetPoint2D s2 = new(srcBones[2].X * srcAspect, srcBones[2].Y);
        PetPoint2D s3 = new(srcBones[3].X * srcAspect, srcBones[3].Y);

        PetPoint2D d0 = pose.Shoulder;
        PetPoint2D d1 = pose.Elbow;
        PetPoint2D d2 = pose.Wrist;
        PetPoint2D d3 = pose.Tip;

        // 预计算三段骨骼的源/目标切线与法线缩放
        PrepareBone(s0, s1, d0, d1, out var s01, out var d01, out var u01, out double sl01, out double dl01);
        PrepareBone(s1, s2, d1, d2, out var s12, out var d12, out var u12, out double sl12, out double dl12);
        PrepareBone(s2, s3, d2, d3, out var s23, out var d23, out var u23, out double sl23, out double dl23);

        // 根据骨骼未拉伸基准长度计算自然手臂宽度：远距离伸手握鼠时避免袖口横向鼓胀，同时防止极短时压扁
        double stretchNorm = Math.Pow(Math.Max(1.0, pose.Extension), 0.88);
        double upperWidthPx = Math.Clamp((dl01 / (Math.Max(0.05, sl01) * stretchNorm)) * 0.86 * widthScale, 14.0, 125.0);
        double foreWidthPx = Math.Clamp((dl12 / (Math.Max(0.05, sl12) * stretchNorm)) * 0.84 * widthScale, 13.0, 120.0);
        double palmWidthPx = Math.Clamp((dl23 / Math.Max(0.05, sl23)) * 0.84 * widthScale * (1.0 + squash * 0.08), 14.0, 118.0);

        double blendElbow0 = Math.Max(0.05, s1.Y - 0.14);
        double blendElbow1 = Math.Min(0.90, s1.Y + 0.12);
        double blendWrist0 = Math.Max(blendElbow1 + 0.02, s2.Y - 0.08);
        double blendWrist1 = Math.Min(0.98, s2.Y + 0.08);

        int idx = 0;
        for (int r = 0; r <= ArmGridRows; r++)
        {
            double v = (double)r / ArmGridRows;
            for (int c = 0; c <= ArmGridCols; c++)
            {
                double u = (double)c / ArmGridCols;
                var sv = new PetPoint2D(u * srcAspect, v);

                PetPoint2D pt;
                if (v <= blendElbow0)
                {
                    pt = MapPointOnBone(sv, s0, u01, sl01, d0, d01, dl01, upperWidthPx);
                }
                else if (v < blendElbow1)
                {
                    double t = SmoothStep((v - blendElbow0) / Math.Max(1e-4, blendElbow1 - blendElbow0));
                    var pA = MapPointOnBone(sv, s0, u01, sl01, d0, d01, dl01, upperWidthPx);
                    var pB = MapPointOnBone(sv, s1, u12, sl12, d1, d12, dl12, foreWidthPx);
                    pt = Lerp(pA, pB, t);
                }
                else if (v <= blendWrist0)
                {
                    pt = MapPointOnBone(sv, s1, u12, sl12, d1, d12, dl12, foreWidthPx);
                }
                else if (v < blendWrist1)
                {
                    double t = SmoothStep((v - blendWrist0) / Math.Max(1e-4, blendWrist1 - blendWrist0));
                    var pA = MapPointOnBone(sv, s1, u12, sl12, d1, d12, dl12, foreWidthPx);
                    var pB = MapPointOnBone(sv, s2, u23, sl23, d2, d23, dl23, palmWidthPx);
                    pt = Lerp(pA, pB, t);
                }
                else
                {
                    pt = MapPointOnBone(sv, s2, u23, sl23, d2, d23, dl23, palmWidthPx);
                }

                // 握鼠态左右键局部指尖按压微形变
                if (isMouseMode && v > 0.72 && (mouseClickLeft > 0.005 || mouseClickRight > 0.005))
                {
                    double tipWeight = Math.Clamp((v - 0.72) / 0.24, 0.0, 1.0);
                    double leftFinger = Math.Exp(-Math.Pow((u - 0.34) / 0.22, 2.0));
                    double rightFinger = Math.Exp(-Math.Pow((u - 0.66) / 0.22, 2.0));
                    double pressDy = tipWeight * (mouseClickLeft * leftFinger + mouseClickRight * rightFinger) * 2.4;
                    pt = new PetPoint2D(pt.X, pt.Y + pressDy);
                }

                output[idx++] = pt;
            }
        }
    }

    private static void PrepareBone(
        PetPoint2D sa, PetPoint2D sb,
        PetPoint2D da, PetPoint2D db,
        out PetPoint2D sVec, out PetPoint2D dVec,
        out PetPoint2D sUnit, out double sLen, out double dLen)
    {
        sVec = new PetPoint2D(sb.X - sa.X, sb.Y - sa.Y);
        sLen = Math.Max(1e-4, Math.Sqrt(sVec.X * sVec.X + sVec.Y * sVec.Y));
        sUnit = new PetPoint2D(sVec.X / sLen, sVec.Y / sLen);

        dVec = new PetPoint2D(db.X - da.X, db.Y - da.Y);
        dLen = Math.Max(0.01, Math.Sqrt(dVec.X * dVec.X + dVec.Y * dVec.Y));
    }

    private static PetPoint2D MapPointOnBone(
        PetPoint2D sv,
        PetPoint2D sa, PetPoint2D sUnit, double sLen,
        PetPoint2D da, PetPoint2D dVec, double dLen,
        double normalScalePx)
    {
        double rx = sv.X - sa.X;
        double ry = sv.Y - sa.Y;
        double along = (rx * sUnit.X + ry * sUnit.Y) / sLen;
        double perp = -rx * sUnit.Y + ry * sUnit.X;

        double dxUnit = dVec.X / dLen;
        double dyUnit = dVec.Y / dLen;

        return new PetPoint2D(
            da.X + dVec.X * along - dyUnit * perp * normalScalePx,
            da.Y + dVec.Y * along + dxUnit * perp * normalScalePx);
    }

    private static double SmoothStep(double t)
    {
        t = Math.Clamp(t, 0.0, 1.0);
        return t * t * (3.0 - 2.0 * t);
    }

    private static PetPoint2D Lerp(PetPoint2D a, PetPoint2D b, double t) =>
        new(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t);
}

/// <summary>
/// 单侧手臂轨迹与握鼠/打字/庆祝状态控制器（Hermite 抬手弧线 + 临界阻尼弹簧 + 落地挤压）。
/// </summary>
public sealed class PetHandMotionController
{
    private readonly Dictionary<int, (PetPoint2D Target, double AtMs)> _heldKeys = new();
    private PetHandTravel? _travel;
    private double _velX;
    private double _velY;
    private double _palmVel;
    private int _lastKeyIdx = -1;
    private bool _landed;

    public bool IsLeft { get; }
    public PetPoint2D Position { get; private set; }
    public PetPoint2D Target { get; private set; }
    public PetHandMode Mode { get; private set; } = PetHandMode.Idle;
    public double LastKeyAtMs { get; private set; } = -1e6;
    public double ContactAtMs { get; private set; } = -1e6;
    public double Squash { get; private set; }
    public double PalmAngleRad { get; private set; }
    public int ContactSerial { get; private set; }
    public int HeldCount => _heldKeys.Count;

    public PetHandMotionController(bool isLeft, PetPoint2D initialPos)
    {
        IsLeft = isLeft;
        Position = initialPos;
        Target = initialPos;
    }

    public void Reset(PetPoint2D point)
    {
        _heldKeys.Clear();
        _travel = null;
        _velX = 0;
        _velY = 0;
        _palmVel = 0;
        _lastKeyIdx = -1;
        _landed = false;
        LastKeyAtMs = -1e6;
        ContactAtMs = -1e6;
        Squash = 0;
        PalmAngleRad = 0;
        Mode = PetHandMode.Idle;
        Position = point;
        Target = point;
    }

    public void OnKeyDown(int keyIdx, PetPoint2D keyTarget, double nowMs)
    {
        _heldKeys[keyIdx] = (keyTarget, nowMs);
        _lastKeyIdx = keyIdx;
        LastKeyAtMs = nowMs;
        StartTravel(keyTarget, PetHandMode.Key, nowMs, defaultLift: 12.0);
    }

    public void OnKeyUp(int keyIdx)
    {
        _heldKeys.Remove(keyIdx);
    }

    public bool IsTyping(double nowMs) =>
        _heldKeys.Count > 0 || (Mode == PetHandMode.Key && nowMs < Math.Max(ContactAtMs + 95.0, LastKeyAtMs + 210.0));

    public void StartTravel(PetPoint2D target, PetHandMode mode, double nowMs, double defaultLift = 10.0)
    {
        double dx = target.X - Position.X;
        double dy = target.Y - Position.Y;
        double dist = Math.Sqrt(dx * dx + dy * dy);
        double duration = mode == PetHandMode.Key
            ? Math.Clamp(68.0 + dist * 0.52, 72.0, 155.0)
            : Math.Clamp(115.0 + dist * 0.28, 120.0, 210.0);
        double lift = mode == PetHandMode.Key
            ? Math.Clamp(dist * 0.16, 6.0, 22.0)
            : defaultLift;

        Target = target;
        Mode = mode;
        _travel = new PetHandTravel(
            From: Position,
            Velocity: new PetPoint2D(Math.Clamp(_velX, -420.0, 420.0), Math.Clamp(_velY, -420.0, 420.0)),
            To: target,
            StartedAtMs: nowMs,
            DurationMs: duration,
            Lift: lift);
        ContactAtMs = nowMs + duration;
        _landed = false;
    }

    public void Update(double dt, double nowMs, PetPoint2D desired, PetHandMode desiredMode)
    {
        if (desiredMode != Mode)
        {
            StartTravel(desired, desiredMode, nowMs, desiredMode == PetHandMode.Cheer ? 14.0 : 8.0);
        }

        var before = Position;
        double targetPalm = desiredMode == PetHandMode.Cheer ? Math.PI : 0.0;
        (PalmAngleRad, _palmVel) = PetIkMotionEngine.SpringStep(PalmAngleRad, _palmVel, targetPalm, 16.0, dt);

        if (_travel is { } active && nowMs < active.StartedAtMs + active.DurationMs)
        {
            if (desiredMode == PetHandMode.Mouse)
            {
                active = active with { To = desired };
                _travel = active;
                Target = desired;
            }
            Position = PetIkMotionEngine.EvaluateTravel(active, nowMs);
        }
        else
        {
            if (_travel is { } finished)
            {
                Position = finished.To;
                _travel = null;
                if (desiredMode == PetHandMode.Key)
                {
                    ContactSerial++;
                    _landed = true;
                }
            }

            if (desiredMode == PetHandMode.Key)
            {
                Position = Target;
                // 若当前键已松开但同侧仍有按住的组合键，平滑切回最近仍按住的键位
                if (_lastKeyIdx >= 0 && !_heldKeys.ContainsKey(_lastKeyIdx) && _heldKeys.Count > 0 && nowMs > ContactAtMs + 85.0)
                {
                    int latestKey = -1;
                    double latestAt = double.MinValue;
                    PetPoint2D latestPt = Target;
                    foreach (var (k, v) in _heldKeys)
                    {
                        if (v.AtMs > latestAt)
                        {
                            latestAt = v.AtMs;
                            latestKey = k;
                            latestPt = v.Target;
                        }
                    }

                    if (latestKey >= 0)
                    {
                        _lastKeyIdx = latestKey;
                        StartTravel(latestPt, PetHandMode.Key, nowMs);
                    }
                }
            }
            else if (desiredMode == PetHandMode.Mouse)
            {
                Position = desired;
            }
            else
            {
                (double nx, double vx) = PetIkMotionEngine.SpringStep(Position.X, _velX, desired.X, 20.0, dt);
                (double ny, double vy) = PetIkMotionEngine.SpringStep(Position.Y, _velY, desired.Y, 20.0, dt);
                Position = new PetPoint2D(nx, ny);
                _velX = vx;
                _velY = vy;
            }
        }

        if (desiredMode == PetHandMode.Key || desiredMode == PetHandMode.Mouse || _travel.HasValue)
        {
            _velX = (Position.X - before.X) / Math.Max(0.001, dt);
            _velY = (Position.Y - before.Y) / Math.Max(0.001, dt);
        }

        double contactAge = nowMs - ContactAtMs;
        Squash = desiredMode == PetHandMode.Key && _landed && contactAge >= 0 && contactAge < 95.0
            ? Math.Sin(Math.PI * (contactAge / 95.0))
            : 0.0;
    }
}

/// <summary>
/// 连续打字 Combo 追踪与里程碑演出状态机：
/// ×10 得意坏笑 / ×30 酷炫墨镜 / ×60 举起棒棒糖 / ×100 双手庆祝；空闲超过 2.5s 断连（≥30 连击断连触发惊讶）。
/// </summary>
public sealed class PetComboTracker
{
    public const double ComboTimeoutMs = 2500.0;

    private readonly HashSet<PetKeyId> _heldModifiers = new();
    private double _lastKeyMs = -1e6;

    public int Count { get; private set; }
    public int Best { get; private set; }
    public int LastPeak { get; private set; }
    public double ComboDisplayUntilMs { get; private set; }
    public PetComboReaction? ActiveReaction { get; private set; }

    public bool IsVisible(double nowMs) =>
        Count > 0 || nowMs < ComboDisplayUntilMs || ActiveReaction != null;

    public int DisplayCount => Count > 0 ? Count : LastPeak;

    public void Reset()
    {
        _heldModifiers.Clear();
        Count = 0;
        LastPeak = 0;
        ComboDisplayUntilMs = 0;
        ActiveReaction = null;
        _lastKeyMs = -1e6;
    }

    public void OnKeyDown(PetKeyId key, double nowMs)
    {
        if (IsModifierKey(key))
        {
            _heldModifiers.Add(key);
            return;
        }

        if (IsNonComboControlKey(key) || HasShortcutModifierHeld())
            return;

        if (nowMs - _lastKeyMs > ComboTimeoutMs)
            Count = 0;

        Count++;
        if (Count > Best) Best = Count;
        _lastKeyMs = nowMs;
        ComboDisplayUntilMs = nowMs + ComboTimeoutMs;

        if (Count is 10 or 30 or 60 or 100 || (Count > 100 && Count % 100 == 0))
        {
            PetSkinMood mood = Count == 30 ? PetSkinMood.Cool : PetSkinMood.Smirk;
            double duration = Count >= 60 ? 3000.0 : (Count == 30 ? 2200.0 : 1800.0);
            string title = Count switch
            {
                10 => "手感来了",
                30 => "手感火热",
                60 => "甜度爆表",
                _ => "势不可挡"
            };
            ActiveReaction = new PetComboReaction(Count, nowMs, nowMs + duration, mood, title);
        }
    }

    public void OnKeyUp(PetKeyId key)
    {
        _heldModifiers.Remove(key);
    }

    public void Update(double nowMs)
    {
        if (Count > 0 && nowMs - _lastKeyMs > ComboTimeoutMs)
        {
            LastPeak = Count;
            Count = 0;
            ComboDisplayUntilMs = nowMs + 1250.0;
            if (LastPeak >= 30)
            {
                ActiveReaction = new PetComboReaction(0, nowMs, nowMs + 1200.0, PetSkinMood.Surprise, "啊？断了？");
            }
        }

        if (ActiveReaction != null && nowMs > ActiveReaction.UntilMs)
        {
            ActiveReaction = null;
        }
    }

    private bool HasShortcutModifierHeld() =>
        _heldModifiers.Contains(PetKeyId.LeftCtrl) ||
        _heldModifiers.Contains(PetKeyId.RightCtrl) ||
        _heldModifiers.Contains(PetKeyId.LeftAlt) ||
        _heldModifiers.Contains(PetKeyId.RightAlt) ||
        _heldModifiers.Contains(PetKeyId.LeftWin) ||
        _heldModifiers.Contains(PetKeyId.Menu);

    private static bool IsModifierKey(PetKeyId key) => key is
        PetKeyId.LeftShift or PetKeyId.RightShift or
        PetKeyId.LeftCtrl or PetKeyId.RightCtrl or
        PetKeyId.LeftAlt or PetKeyId.RightAlt or
        PetKeyId.LeftWin or PetKeyId.Menu or
        PetKeyId.CapsLock;

    private static bool IsNonComboControlKey(PetKeyId key) => key is
        PetKeyId.None or PetKeyId.Escape or
        PetKeyId.Up or PetKeyId.Down or PetKeyId.Left or PetKeyId.Right;
}
