using System.Windows;

namespace DeskCorral.Services;

/// <summary>物理像素坐标点（低级鼠标钩子坐标系）。</summary>
public readonly record struct PointPx(int X, int Y);

/// <summary>状态机对单个输入事件给出的处理动作。</summary>
public enum GestureAction
{
    /// <summary>原样放行（不吞、不回放）。</summary>
    PassThrough,

    /// <summary>吞掉本次事件（钩子返回非 0）。</summary>
    Swallow,

    /// <summary>命中桌面图标：在当前位置回放右键按下，之后交还原生（图标右键拖放照常）。</summary>
    ReplayDown,

    /// <summary>未拖动就松开：吞掉抬起，并回放一次完整右键单击（原生右键菜单照常弹出）。</summary>
    ReplayClick,

    /// <summary>确认是空白处拖动：开始显示选框（移动事件不吞）。</summary>
    BeginTracking,

    /// <summary>选框跟随移动（移动事件不吞）。</summary>
    UpdateTracking,

    /// <summary>拖动完成：吞掉抬起并提交选框。</summary>
    Complete,

    /// <summary>取消选框（左键按下 / Esc / 超时）。</summary>
    Cancel
}

/// <summary>
/// 桌面空白处“右键拖动新建围栏”的纯手势状态机（Idle → Pending → Tracking → Idle），零 I/O、零 UI 依赖，可单测。
/// 线程：由低级鼠标钩子线程与命中测试后台线程共同驱动，内部加锁保证一致。
/// </summary>
public sealed class RightDragGestureTracker
{
    /// <summary>Pending 阶段等待命中测试结果的最长时间；超时仍未返回按“空白处”处理。</summary>
    public const int HitTestGraceMs = 150;

    /// <summary>Pending / Tracking 超过该时长没有抬起则自愈复位（防止钩子被系统摘除后状态卡死）。</summary>
    public const int StaleTimeoutMs = 5000;

    private enum State { Idle, Pending, Tracking }
    private enum HitResult { Unknown, Blank, Icon }

    private readonly object _gate = new();
    private readonly int _thresholdPx;
    private State _state = State.Idle;
    private HitResult _hit = HitResult.Unknown;
    private long _downAtMs;
    private long _lastActivityMs;
    private PointPx _start;
    private PointPx _current;

    public RightDragGestureTracker(int thresholdPx)
    {
        _thresholdPx = Math.Max(1, thresholdPx);
    }

    /// <summary>手势阈值：max(12, SM_CXDRAG × 2) 物理像素。</summary>
    public static int ComputeThreshold(int systemDragPx) => Math.Max(12, systemDragPx * 2);

    /// <summary>当前是否处于 Pending / Tracking（钩子热路径据此决定是否处理移动事件）。</summary>
    public bool IsActive
    {
        get { lock (_gate) return _state != State.Idle; }
    }

    public bool IsTracking
    {
        get { lock (_gate) return _state == State.Tracking; }
    }

    public PointPx Start
    {
        get { lock (_gate) return _start; }
    }

    public PointPx Current
    {
        get { lock (_gate) return _current; }
    }

    public GestureAction OnRightDown(PointPx pt, bool isDesktopShell, bool modifierHeld, bool fencesHidden, bool injected, long nowMs)
    {
        lock (_gate)
        {
            if (_state != State.Idle)
            {
                // 异常重入（如丢失了抬起）：先复位，再按新按下处理
                Reset();
            }

            if (injected || !isDesktopShell || modifierHeld || fencesHidden)
                return GestureAction.PassThrough;

            _state = State.Pending;
            _hit = HitResult.Unknown;
            _downAtMs = nowMs;
            _lastActivityMs = nowMs;
            _start = pt;
            _current = pt;
            return GestureAction.Swallow;
        }
    }

    /// <summary>后台 LVM_HITTEST 结果回填。命中图标时返回 <see cref="GestureAction.ReplayDown"/>。</summary>
    public GestureAction OnHitTestResult(bool hitIcon)
    {
        lock (_gate)
        {
            if (_state != State.Pending || _hit != HitResult.Unknown)
                return GestureAction.PassThrough;

            if (hitIcon)
            {
                Reset();
                return GestureAction.ReplayDown;
            }

            _hit = HitResult.Blank;
            return GestureAction.PassThrough;
        }
    }

    public GestureAction OnMove(PointPx pt, long nowMs)
    {
        lock (_gate)
        {
            switch (_state)
            {
                case State.Pending:
                    _current = pt;
                    if (!ExceedsThreshold(pt))
                        return GestureAction.PassThrough;

                    bool confirmedBlank = _hit == HitResult.Blank ||
                                          (_hit == HitResult.Unknown && nowMs - _downAtMs >= HitTestGraceMs);
                    if (!confirmedBlank)
                        return GestureAction.PassThrough;

                    _state = State.Tracking;
                    _lastActivityMs = nowMs;
                    return GestureAction.BeginTracking;

                case State.Tracking:
                    _current = pt;
                    _lastActivityMs = nowMs;
                    return GestureAction.UpdateTracking;

                default:
                    return GestureAction.PassThrough;
            }
        }
    }

    public GestureAction OnRightUp(PointPx pt, bool injected, long nowMs)
    {
        lock (_gate)
        {
            if (injected)
                return GestureAction.PassThrough;

            switch (_state)
            {
                case State.Pending:
                    Reset();
                    return GestureAction.ReplayClick;

                case State.Tracking:
                    _current = pt;
                    _state = State.Idle;
                    _hit = HitResult.Unknown;
                    return GestureAction.Complete;

                default:
                    return GestureAction.PassThrough;
            }
        }
    }

    /// <summary>左键按下或 Esc：Tracking 时取消选框；Pending 时同样复位（右键按下从未交给原生）。</summary>
    public GestureAction OnCancelInput()
    {
        lock (_gate)
        {
            if (_state == State.Idle)
                return GestureAction.PassThrough;
            bool wasTracking = _state == State.Tracking;
            Reset();
            return wasTracking ? GestureAction.Cancel : GestureAction.PassThrough;
        }
    }

    /// <summary>超时自愈：Pending / Tracking 连续无活动超过 <see cref="StaleTimeoutMs"/> 复位并返回 Cancel。</summary>
    public GestureAction OnTick(long nowMs)
    {
        lock (_gate)
        {
            if (_state == State.Idle || nowMs - _lastActivityMs < StaleTimeoutMs)
                return GestureAction.PassThrough;
            Reset();
            return GestureAction.Cancel;
        }
    }

    private bool ExceedsThreshold(PointPx pt)
        => Math.Abs(pt.X - _start.X) >= _thresholdPx || Math.Abs(pt.Y - _start.Y) >= _thresholdPx;

    private void Reset()
    {
        _state = State.Idle;
        _hit = HitResult.Unknown;
    }
}

/// <summary>
/// 右键画框新建围栏的几何换算（纯逻辑）。
/// </summary>
public static class RightDragGeometry
{
    public const double MinWidth = 200;
    public const double MinHeight = 140;

    /// <summary>由起点与终点（任意方向拖动）得到规范化矩形。</summary>
    public static Rect FromPoints(Point a, Point b)
        => new(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y));

    /// <summary>
    /// 不足最小尺寸时向拖动方向补足，然后整体夹紧到工作区内（工作区比最小尺寸还小时贴左上）。
    /// </summary>
    public static Rect NormalizeCreateBounds(Rect raw, Rect workArea, double minWidth = MinWidth, double minHeight = MinHeight)
    {
        double width = Math.Min(Math.Max(raw.Width, minWidth), Math.Max(minWidth, workArea.Width));
        double height = Math.Min(Math.Max(raw.Height, minHeight), Math.Max(minHeight, workArea.Height));

        double left = raw.X;
        double top = raw.Y;
        if (left + width > workArea.Right) left = workArea.Right - width;
        if (top + height > workArea.Bottom) top = workArea.Bottom - height;
        if (left < workArea.Left) left = workArea.Left;
        if (top < workArea.Top) top = workArea.Top;

        return new Rect(Math.Round(left), Math.Round(top), Math.Round(width), Math.Round(height));
    }
}
