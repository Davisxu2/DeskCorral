using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;
using DeskCorral.Models;
using DeskCorral.Native;
using DeskCorral.Services;

namespace DeskCorral.Views;

/// <summary>
/// 独立透明桌面小猫窗口（经典 Bongo Cat 风格）：
/// - 纯 WPF 矢量 Path + GPU RenderTransform，零像素着色器，高 DPI 锐利；
/// - 自适应三档帧率：打字/互动活跃期切至 CompositionTarget.Rendering (60/120/144Hz)，清醒呼吸 20fps、熟睡 15fps、锁屏/挂起 0fps；
/// - 支持置顶悬浮 / 贴桌面层切换、鼠标穿透、自由拖拽、滚轮缩放、4 套毛色、眨眼与自动打盹。
/// </summary>
public partial class DesktopPetWindow : Window
{
    public const double BaseWidth = 280.0;
    public const double WideBaseWidth = 342.0;
    public const double MouseWingOffset = 62.0;
    public const double BaseHeight = 216.0;
    public const double FloatingBaseHeight = 256.0;

    private const double FloatingKeyboardScaleX = 0.80;
    private const double FloatingKeyboardScaleY = 0.68;
    private const double FloatingKeyboardAngleDeg = 3.2;
    private const double FloatingKeyboardTop = 166.0;

    private static readonly Geometry DeskRimNarrowGeom = Frozen.ParseGeometry("M 12,193 L 268,193 L 267,199 Q 266,203 261,203 L 19,203 Q 14,203 13,199 Z");
    private static readonly Geometry DeskRimWideGeom = Frozen.ParseGeometry("M 12,193 L 330,193 L 329,199 Q 328,203 323,203 L 19,203 Q 14,203 13,199 Z");
    private static readonly Geometry DeskPlateNarrowGeom = Frozen.ParseGeometry("M 28,96 L 252,96 Q 258,96 260,102 L 269,191 Q 270,198 263,198 L 17,198 Q 10,198 11,191 L 20,102 Q 22,96 28,96 Z");
    private static readonly Geometry DeskPlateWideGeom = Frozen.ParseGeometry("M 28,96 L 314,96 Q 320,96 322,102 L 331,191 Q 332,198 325,198 L 17,198 Q 10,198 11,191 L 20,102 Q 22,96 28,96 Z");
    private static readonly Geometry DeskHighlightNarrowGeom = Frozen.ParseGeometry("M 28,98.8 L 252,98.8");
    private static readonly Geometry DeskHighlightWideGeom = Frozen.ParseGeometry("M 28,98.8 L 314,98.8");

    private double CurrentCanvasWidth => _settings.ShowMouseCompanion ? WideBaseWidth : BaseWidth;
    private double CurrentCanvasHeight => _isLayeredSkinMode ? FloatingBaseHeight : BaseHeight;
    private double CurrentStageOffsetX => _settings.ShowMouseCompanion ? MouseWingOffset : 0.0;
    private double CurrentCharacterCenterX => _settings.ShowMouseCompanion ? 192.0 : BaseWidth * 0.5;

    private const double KeysOriginX = 30.0; // RealKeyboardContainer.Left(24) + KeyboardKeysLayer.Left(6)
    private const double KeysOriginY = 109.0; // RealKeyboardContainer.Top(103) + KeyboardKeysLayer.Top(6)
    private const double KeysAreaWidth = 220.0;
    private const double KeysAreaHeight = 77.0;

    private const double LeftShoulderBaseX = 89.0;
    private const double LeftShoulderBaseY = 94.0;
    private const double RightShoulderBaseX = 191.0;
    private const double RightShoulderBaseY = 94.0;

    private const int WM_MOUSEACTIVATE = 0x0021;
    private const int MA_NOACTIVATE = 3;
    private const int WM_POWERBROADCAST = 0x0218;
    private const int PBT_APMSUSPEND = 0x0004;
    private const int PBT_APMRESUMESUSPEND = 0x0007;
    private const int PBT_APMRESUMEAUTOMATIC = 0x0012;

    private const ushort VK_CAPITAL = 0x14;
    private const ushort VK_RWIN = 0x5C;
    private const ushort VK_NUMPAD0 = 0x60;
    private const ushort VK_MULTIPLY = 0x6A;
    private const ushort VK_ADD = 0x6B;
    private const ushort VK_SUBTRACT = 0x6D;
    private const ushort VK_DECIMAL = 0x6E;
    private const ushort VK_DIVIDE = 0x6F;

    private const double MinPawHoldMs = 82.0;
    private const double MinKeyHoldMs = 95.0;
    private const double StuckKeyVerifyMs = 1200.0;
    private const double ActiveHighRefreshTailMs = 950.0;
    private const double KeyTravelPx = 1.5;
    private static readonly TimeSpan AwakeIdleInterval = TimeSpan.FromMilliseconds(50);
    private static readonly TimeSpan SleepIdleInterval = TimeSpan.FromMilliseconds(66);

    // 真实双色 PBT 机械键盘配色（macOS 深灰阳极铝 + 克制冰蓝按压背光）
    private static readonly Color AlphaFaceColor = Color.FromRgb(0x3B, 0x41, 0x50);
    private static readonly Color AlphaBorderColor = Color.FromRgb(0x52, 0x5A, 0x6E);
    private static readonly Color AlphaLegendColor = Color.FromRgb(0xE8, 0xEC, 0xF4);

    private static readonly Color ModFaceColor = Color.FromRgb(0x2B, 0x30, 0x3C);
    private static readonly Color ModBorderColor = Color.FromRgb(0x41, 0x48, 0x59);
    private static readonly Color ModLegendColor = Color.FromRgb(0xB8, 0xC2, 0xD6);

    private static readonly Color EscFaceColor = Color.FromRgb(0x9C, 0x44, 0x48);
    private static readonly Color EscBorderColor = Color.FromRgb(0xB8, 0x5A, 0x5F);
    private static readonly Color EscLegendColor = Color.FromRgb(0xFC, 0xEC, 0xEF);

    private static readonly Color EnterFaceColor = Color.FromRgb(0x37, 0x54, 0x72);
    private static readonly Color EnterBorderColor = Color.FromRgb(0x4E, 0x72, 0x97);
    private static readonly Color EnterLegendColor = Color.FromRgb(0xEA, 0xF3, 0xFC);

    private static readonly Color SpaceFaceColor = Color.FromRgb(0x41, 0x47, 0x57);
    private static readonly Color SpaceBorderColor = Color.FromRgb(0x59, 0x61, 0x76);
    private static readonly Color SpaceBarIdleColor = Color.FromRgb(0x69, 0x73, 0x8A);

    private static readonly Color KeyActiveFaceColor = Color.FromRgb(0x30, 0xB8, 0xF6);
    private static readonly Color KeyActiveBorderColor = Color.FromRgb(0xC6, 0xF0, 0xFF);
    private static readonly Color KeyActiveLegendColor = Colors.White;

    // 分层皮肤悬浮白色键盘主题（复刻清爽白色键帽 + 暖金橙色高亮）
    private static readonly Color LightAlphaFaceColor = Color.FromRgb(0xF6, 0xF7, 0xF9);
    private static readonly Color LightAlphaBorderColor = Color.FromRgb(0xD2, 0xD6, 0xDF);
    private static readonly Color LightAlphaLegendColor = Color.FromRgb(0x2B, 0x2F, 0x38);

    private static readonly Color LightModFaceColor = Color.FromRgb(0xEA, 0xEC, 0xF0);
    private static readonly Color LightModBorderColor = Color.FromRgb(0xC8, 0xCD, 0xD8);
    private static readonly Color LightModLegendColor = Color.FromRgb(0x3C, 0x42, 0x4E);

    private static readonly Color LightAccentFaceColor = Color.FromRgb(0xF5, 0xA6, 0x23);
    private static readonly Color LightAccentBorderColor = Color.FromRgb(0xD9, 0x89, 0x12);
    private static readonly Color LightAccentLegendColor = Colors.White;

    private static readonly Color LightKeyActiveFaceColor = Color.FromRgb(0xF5, 0x9E, 0x0B);
    private static readonly Color LightKeyActiveBorderColor = Color.FromRgb(0xFD, 0xE6, 0x8A);
    private static readonly Color LightKeyActiveLegendColor = Colors.White;

    private static readonly SolidColorBrush DarkAlphaSkirtBrush = FreezeSolid(0x22, 0x26, 0x31);
    private static readonly SolidColorBrush DarkModSkirtBrush = FreezeSolid(0x1A, 0x1D, 0x26);
    private static readonly SolidColorBrush DarkEscSkirtBrush = FreezeSolid(0x66, 0x2D, 0x30);
    private static readonly SolidColorBrush DarkEnterSkirtBrush = FreezeSolid(0x23, 0x36, 0x4B);
    private static readonly SolidColorBrush DarkSpaceSkirtBrush = FreezeSolid(0x26, 0x2A, 0x36);

    private static readonly SolidColorBrush LightAlphaSkirtBrush = FreezeSolid(0xC9, 0xCE, 0xD8);
    private static readonly SolidColorBrush LightModSkirtBrush = FreezeSolid(0xBE, 0xC4, 0xCF);
    private static readonly SolidColorBrush LightAccentSkirtBrush = FreezeSolid(0xC6, 0x7A, 0x0E);

    private static readonly SolidColorBrush DarkMouseBodyBrush = FreezeSolid(0x2E, 0x34, 0x42);
    private static readonly SolidColorBrush DarkMouseBorderBrush = FreezeSolid(0x14, 0x17, 0x1F);
    private static readonly SolidColorBrush DarkMouseHighlightBrush = FreezeSolid(0x39, 0x40, 0x52);
    private static readonly SolidColorBrush DarkMouseDividerBrush = FreezeSolid(0x1B, 0x1F, 0x29);
    private static readonly SolidColorBrush DarkMouseWheelBrush = FreezeSolid(0x64, 0x74, 0x8B);

    private static readonly SolidColorBrush LightMouseBodyBrush = FreezeSolid(0xF5, 0xF6, 0xF8);
    private static readonly SolidColorBrush LightMouseBorderBrush = FreezeSolid(0x2A, 0x2E, 0x37);
    private static readonly SolidColorBrush LightMouseHighlightBrush = FreezeSolid(0xFF, 0xFF, 0xFF);
    private static readonly SolidColorBrush LightMouseDividerBrush = FreezeSolid(0x2A, 0x2E, 0x37);
    private static readonly SolidColorBrush LightMouseWheelBrush = FreezeSolid(0x3D, 0x42, 0x4F);
    private static readonly SolidColorBrush LightKbShellBrush = FreezeSolid(0x1B, 0x1D, 0x24);
    private static readonly SolidColorBrush LightKbWellBrush = FreezeSolid(0x2A, 0x2E, 0x38);
    private static readonly SolidColorBrush AmberGlowBrush = FreezeSolid(0xF5, 0x9E, 0x0B);

    private static readonly Geometry CatLeftEarOuterGeo = FreezeGeom("M 90,53 Q 81,15 100,14 Q 115,15 123,39 Z");
    private static readonly Geometry CatLeftEarInnerGeo = FreezeGeom("M 96,46 Q 91,26 101,25 Q 110,26 115,40 Z");
    private static readonly Geometry CatRightEarOuterGeo = FreezeGeom("M 157,39 Q 165,15 180,14 Q 199,15 190,53 Z");
    private static readonly Geometry CatRightEarInnerGeo = FreezeGeom("M 165,40 Q 170,26 179,25 Q 189,26 184,46 Z");

    private static readonly Geometry ShibaLeftEarOuterGeo = FreezeGeom("M 86,56 Q 76,18 98,16 Q 114,17 125,38 Z");
    private static readonly Geometry ShibaLeftEarInnerGeo = FreezeGeom("M 93,48 Q 88,26 99,24 Q 110,26 116,40 Z");
    private static readonly Geometry ShibaRightEarOuterGeo = FreezeGeom("M 155,38 Q 166,17 182,16 Q 204,18 194,56 Z");
    private static readonly Geometry ShibaRightEarInnerGeo = FreezeGeom("M 164,40 Q 170,26 181,24 Q 192,26 187,48 Z");

    private static readonly Geometry FloppyLeftEarOuterGeo = FreezeGeom("M 95,43 C 77,39 62,56 60,80 C 59,93 69,99 78,92 C 85,86 88,69 91,56 Z");
    private static readonly Geometry FloppyLeftEarInnerGeo = FreezeGeom("M 87,52 C 77,55 69,69 68,81 C 68,86 73,88 77,84 C 82,78 85,66 87,52 Z");
    private static readonly Geometry FloppyRightEarOuterGeo = FreezeGeom("M 185,43 C 203,39 218,56 220,80 C 221,93 211,99 202,92 C 195,86 192,69 189,56 Z");
    private static readonly Geometry FloppyRightEarInnerGeo = FreezeGeom("M 193,52 C 203,55 211,69 212,81 C 212,86 207,88 203,84 C 198,78 195,66 193,52 Z");

    private static readonly Geometry CatNoseGeo = FreezeGeom("M 137.5,70.5 L 142.5,70.5 L 140,73.5 Z");
    private static readonly Geometry DogNoseGeo = FreezeGeom("M 135.5,71.5 C 135.5,69.0 144.5,69.0 144.5,71.5 C 144.5,74.2 135.5,74.2 135.5,71.5 Z");

    private static Geometry FreezeGeom(string data)
    {
        var g = Geometry.Parse(data);
        g.Freeze();
        return g;
    }

    private static SolidColorBrush FreezeSolid(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    private Color ActiveKeyFace => _isLightKeyboardTheme ? LightKeyActiveFaceColor : KeyActiveFaceColor;
    private Color ActiveKeyBorder => _isLightKeyboardTheme ? LightKeyActiveBorderColor : KeyActiveBorderColor;
    private Color ActiveKeyLegend => _isLightKeyboardTheme ? LightKeyActiveLegendColor : KeyActiveLegendColor;

    private static readonly Color CapsLedOffColor = Color.FromRgb(0x1C, 0x20, 0x29);
    private static readonly Color CapsLedOnColor = Color.FromRgb(0x34, 0xC7, 0x59);

    private static readonly FontFamily KeyLegendFont = new("Segoe UI Variable Small, Segoe UI");

    private readonly record struct KeyCanvasTarget(double CenterX, double TopY, double Width, double Height);

    private readonly PetSettings _settings;
    private readonly Action _onSettingsMutated;
    private readonly Action _onHideRequested;
    private readonly Action _onOpenSettingsRequested;

    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly DispatcherTimer _idleTimer;
    private readonly Random _rng = new();

    // 84 键独立键帽状态数组（零每帧堆分配）
    private readonly KeyCanvasTarget[] _keyTargets;
    private readonly Border[] _keySkirts;
    private readonly SolidColorBrush[] _keyFaceBrushes;
    private readonly SolidColorBrush[] _keyBorderBrushes;
    private readonly SolidColorBrush[] _keyLegendBrushes;
    private readonly TranslateTransform[] _keyOffsets;
    private readonly Color[] _keyBaseFaceColors;
    private readonly Color[] _keyBaseBorderColors;
    private readonly Color[] _keyBaseLegendColors;
    private bool _isLightKeyboardTheme;
    private readonly int[] _keyPressedCounts;
    private readonly double[] _keyLastPressMs;
    private readonly double[] _keyMinHoldUntilMs;
    private readonly double[] _keyGlow;
    private readonly double[] _keyDepth;
    private readonly bool[] _keyDirty;
    private SolidColorBrush? _capsLockLedBrush;
    private bool _capsLockOn;

    // 开放肩线渐变猫臂几何（填充闭合、描边开口，零接缝衔接猫身且零每帧堆分配）
    private sealed class MutableArmRibbon
    {
        public readonly PathFigure FillFigure;
        public readonly QuadraticBezierSegment FillSideA;
        public readonly ArcSegment FillTipArc;
        public readonly QuadraticBezierSegment FillSideB;
        public readonly PathGeometry FillGeometry;

        public readonly PathFigure StrokeFigure;
        public readonly QuadraticBezierSegment StrokeSideA;
        public readonly ArcSegment StrokeTipArc;
        public readonly QuadraticBezierSegment StrokeSideB;
        public readonly PathGeometry StrokeGeometry;

        public MutableArmRibbon()
        {
            FillSideA = new QuadraticBezierSegment(default, default, isStroked: false);
            FillTipArc = new ArcSegment(default, new Size(6, 6), 0, false, SweepDirection.Counterclockwise, isStroked: false);
            FillSideB = new QuadraticBezierSegment(default, default, isStroked: false);
            FillFigure = new PathFigure(default, [FillSideA, FillTipArc, FillSideB], closed: true);
            FillGeometry = new PathGeometry([FillFigure]);

            StrokeSideA = new QuadraticBezierSegment(default, default, isStroked: true);
            StrokeTipArc = new ArcSegment(default, new Size(6, 6), 0, false, SweepDirection.Counterclockwise, isStroked: true);
            StrokeSideB = new QuadraticBezierSegment(default, default, isStroked: true);
            StrokeFigure = new PathFigure(default, [StrokeSideA, StrokeTipArc, StrokeSideB], closed: false);
            StrokeGeometry = new PathGeometry([StrokeFigure]);
        }

        public void Update(
            double sx, double sy,
            double cx, double cy,
            double px, double py,
            double rShoulder, double rMid, double rPaw,
            double torsoMinX, double torsoMaxX, double deskTopY)
        {
            static (double Ux, double Uy) Normalize(double x, double y, double fbX, double fbY)
            {
                double len = Math.Sqrt(x * x + y * y);
                return len > 0.001 ? (x / len, y / len) : (fbX, fbY);
            }

            var (u0x, u0y) = Normalize(cx - sx, cy - sy, 0, 1);
            var (u1x, u1y) = Normalize(px - cx, py - cy, u0x, u0y);
            var (umx, umy) = Normalize(u0x + u1x, u0y + u1y, u1x, u1y);

            // 肩部法向向竖直下垂方向柔和收敛，确保两端稳稳落在猫身轮廓内、绝不切出桌沿
            var (usx, usy) = Normalize(u0x * 0.55, Math.Max(0.45, u0y + 0.55), 0, 1);

            // 屏幕坐标系 (+Y 向下) 下顺时针 90° 法向量为 (-uy, ux)
            double a0x = Math.Clamp(sx - usy * rShoulder, torsoMinX, torsoMaxX);
            double a0y = Math.Min(sy + usx * rShoulder, deskTopY);
            double b0x = Math.Clamp(sx + usy * rShoulder, torsoMinX, torsoMaxX);
            double b0y = Math.Min(sy - usx * rShoulder, deskTopY);

            var a0 = new Point(a0x, a0y);
            var a1 = new Point(cx - umy * rMid, cy + umx * rMid);
            var a2 = new Point(px - u1y * rPaw, py + u1x * rPaw);

            var b2 = new Point(px + u1y * rPaw, py - u1x * rPaw);
            var b1 = new Point(cx + umy * rMid, cy - umx * rMid);
            var b0 = new Point(b0x, b0y);

            var tipSize = new Size(rPaw, rPaw);

            FillFigure.StartPoint = a0;
            FillSideA.Point1 = a1;
            FillSideA.Point2 = a2;
            FillTipArc.Point = b2;
            FillTipArc.Size = tipSize;
            FillSideB.Point1 = b1;
            FillSideB.Point2 = b0;

            StrokeFigure.StartPoint = a0;
            StrokeSideA.Point1 = a1;
            StrokeSideA.Point2 = a2;
            StrokeTipArc.Point = b2;
            StrokeTipArc.Size = tipSize;
            StrokeSideB.Point1 = b1;
            StrokeSideB.Point2 = b0;
        }
    }

    private readonly MutableArmRibbon _leftArmRibbon;
    private readonly MutableArmRibbon _rightArmRibbon;
    private PetLayeredSkinRig? _layeredSkinRig;
    private bool _isLayeredSkinMode;
    private bool _hasPuppyTongue;

    // 分层皮肤 2-Bone IK 双手控制器与全局连击追踪器
    private readonly PetHandMotionController _ikLeftHand = new(isLeft: true, new PetPoint2D(120, 128));
    private readonly PetHandMotionController _ikRightHand = new(isLeft: false, new PetPoint2D(200, 128));
    private readonly PetComboTracker _comboTracker = new();
    private int _lastLeftContactSerial;
    private int _lastRightContactSerial;
    private int _lastShownComboCount = -1;
    private string _lastShownComboTitle = string.Empty;
    private double _comboPopIntensity;

    // 键鼠联动迷你鼠标实时物理状态
    private double _mouseTargetX = 51.0;
    private double _mouseTargetY = 148.0;
    private double _mouseCurX = 51.0;
    private double _mouseCurY = 148.0;
    private double _mouseTiltTargetDeg;
    private double _mouseTiltCurDeg;
    private bool _mouseLeftDown;
    private bool _mouseRightDown;
    private double _mouseLeftGlow;
    private double _mouseRightGlow;
    private double _mouseWheelImpulse;
    private double _lastMouseActivityMs = -1e6;

    private readonly List<int> _leftHeldKeys = new(8);
    private readonly List<int> _rightHeldKeys = new(8);
    private readonly Queue<double> _recentKeyTimesMs = new();

    private IntPtr _hwnd;
    private HwndSource? _hwndSource;
    private bool _allowRaiseAboveDesktop;
    private bool _isHighRefreshAttached;
    private bool _isAnimationPaused;
    private bool _sessionSwitchSubscribed;
    private bool _resourcesCleanedUp;
    private bool _allowClose;

    // 左右爪精准定位与弹性状态
    private double _leftMinHoldUntilMs;
    private double _rightMinHoldUntilMs;
    private double _leftImpact;
    private double _rightImpact;
    private double _leftHop;
    private double _rightHop;
    private double _leftPawCurX;
    private double _leftPawCurY;
    private double _leftPawTargetX;
    private double _leftPawTargetY;
    private double _rightPawCurX;
    private double _rightPawCurY;
    private double _rightPawTargetX;
    private double _rightPawTargetY;
    private double _lastFrameMs;
    private double _lastStuckCheckMs;

    // 视线追随、身体微倾、眨眼与睡眠状态
    private double _lastActivityMs;
    private double _nextBlinkMs;
    private double _blinkStartMs = -10000;
    private double _happyUntilMs = -10000;
    private double _earTwitchIntensity;
    private double _bodyBounce;
    private double _gazeTargetX;
    private double _gazeTargetY;
    private double _gazeCurX;
    private double _gazeCurY;
    private double _sleepBlend; // 0 = 清醒, 1 = 熟睡
    private bool _isSleeping;

    // 拖动交互（物理像素坐标系 + VSync 合并提交，消除高回报率鼠标拖动掉帧与多屏混合 DPI 跳变）
    private bool _isPerformanceMode;
    private bool LimitPetRendering => _isPerformanceMode || Motion.IsReduced;
    private bool _isDragging;
    private bool _dragMoved;
    private bool _hasPendingDragMove;
    private Win32Interop.POINT _dragStartCursorPx;
    private Win32Interop.POINT _lastDragCursorPx;
    private Win32Interop.RECT _dragStartWindowRectPx;
    private Win32Interop.RECT _dragVirtualScreenPx;
    private int _dragWidthPx;
    private int _dragHeightPx;
    private int _lastDragCommittedX = int.MinValue;
    private int _lastDragCommittedY = int.MinValue;
    private TimeSpan _lastRenderTime = TimeSpan.MinValue;
    private double _lastLeftClickMs = -10000;

    public IntPtr NativeHandle => _hwnd;

    public DesktopPetWindow(
        PetSettings settings,
        Action onSettingsMutated,
        Action onHideRequested,
        Action onOpenSettingsRequested)
    {
        InitializeComponent();

        _settings = settings;
        _onSettingsMutated = onSettingsMutated;
        _onHideRequested = onHideRequested;
        _onOpenSettingsRequested = onOpenSettingsRequested;

        int keyCount = PetKeyboardLayout.KeyCount;
        _keyTargets = new KeyCanvasTarget[keyCount];
        _keySkirts = new Border[keyCount];
        _keyFaceBrushes = new SolidColorBrush[keyCount];
        _keyBorderBrushes = new SolidColorBrush[keyCount];
        _keyLegendBrushes = new SolidColorBrush[keyCount];
        _keyOffsets = new TranslateTransform[keyCount];
        _keyBaseFaceColors = new Color[keyCount];
        _keyBaseBorderColors = new Color[keyCount];
        _keyBaseLegendColors = new Color[keyCount];
        _keyPressedCounts = new int[keyCount];
        _keyLastPressMs = new double[keyCount];
        _keyMinHoldUntilMs = new double[keyCount];
        _keyGlow = new double[keyCount];
        _keyDepth = new double[keyCount];
        _keyDirty = new bool[keyCount];

        BuildMechanicalKeyboard();

        // 初始化左右手臂可复用开放肩线渐变几何
        var defaultLeft = ComputePawTarget((int)PetKeyId.F, PetPawSide.Left);
        _leftPawCurX = _leftPawTargetX = defaultLeft.TipX;
        _leftPawCurY = _leftPawTargetY = defaultLeft.TipY;
        _leftArmRibbon = new MutableArmRibbon();
        LeftArmFillPath.Data = _leftArmRibbon.FillGeometry;
        LeftArmStrokePath.Data = _leftArmRibbon.StrokeGeometry;

        var defaultRight = ComputePawTarget((int)PetKeyId.J, PetPawSide.Right);
        _rightPawCurX = _rightPawTargetX = defaultRight.TipX;
        _rightPawCurY = _rightPawTargetY = defaultRight.TipY;
        _rightArmRibbon = new MutableArmRibbon();
        RightArmFillPath.Data = _rightArmRibbon.FillGeometry;
        RightArmStrokePath.Data = _rightArmRibbon.StrokeGeometry;

        SyncCapsLockIndicator(force: true);

        double now = _clock.Elapsed.TotalMilliseconds;
        _lastActivityMs = now;
        _lastFrameMs = now;
        _nextBlinkMs = now + 2600;

        _idleTimer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = AwakeIdleInterval
        };
        _idleTimer.Tick += (_, _) => StepAnimation();

        SourceInitialized += OnSourceInitialized;
        Closing += OnWindowClosing;
        Closed += OnWindowClosed;
        LostMouseCapture += OnPetLostMouseCapture;

        ApplySettings(reposition: true);
    }

    private void BuildMechanicalKeyboard()
    {
        var alphaSkirtBrush = DarkAlphaSkirtBrush;
        var modSkirtBrush = DarkModSkirtBrush;
        var escSkirtBrush = DarkEscSkirtBrush;
        var enterSkirtBrush = DarkEnterSkirtBrush;
        var spaceSkirtBrush = DarkSpaceSkirtBrush;

        var keys = PetKeyboardLayout.Keys;
        for (int i = 0; i < keys.Count; i++)
        {
            var spec = keys[i];
            var rect = PetKeyboardLayout.ComputeKeyRect(spec, KeysAreaWidth, KeysAreaHeight);
            _keyTargets[i] = new KeyCanvasTarget(
                CenterX: KeysOriginX + rect.CenterX,
                TopY: KeysOriginY + rect.Y,
                Width: rect.Width,
                Height: rect.Height);

            var (faceColor, borderColor, legendColor, skirtBrush) = spec.Style switch
            {
                PetKeyStyle.Modifier => (ModFaceColor, ModBorderColor, ModLegendColor, modSkirtBrush),
                PetKeyStyle.AccentEsc => (EscFaceColor, EscBorderColor, EscLegendColor, escSkirtBrush),
                PetKeyStyle.AccentEnter => (EnterFaceColor, EnterBorderColor, EnterLegendColor, enterSkirtBrush),
                PetKeyStyle.Space => (SpaceFaceColor, SpaceBorderColor, SpaceBarIdleColor, spaceSkirtBrush),
                _ => (AlphaFaceColor, AlphaBorderColor, AlphaLegendColor, alphaSkirtBrush)
            };

            _keyBaseFaceColors[i] = faceColor;
            _keyBaseBorderColors[i] = borderColor;
            _keyBaseLegendColors[i] = legendColor;

            var faceBrush = new SolidColorBrush(faceColor);
            var borderBrush = new SolidColorBrush(borderColor);
            var legendBrush = new SolidColorBrush(legendColor);
            var offset = new TranslateTransform(0, 0);

            _keyFaceBrushes[i] = faceBrush;
            _keyBorderBrushes[i] = borderBrush;
            _keyLegendBrushes[i] = legendBrush;
            _keyOffsets[i] = offset;

            // 1. 静态 3D 键帽底部侧壁（按压时顶帽沉入其中，呈现机械轴体触底手感）
            var skirt = new Border
            {
                Width = rect.Width,
                Height = rect.Height + 0.8,
                CornerRadius = new CornerRadius(2.4),
                Background = skirtBrush,
                SnapsToDevicePixels = true
            };
            _keySkirts[i] = skirt;
            Canvas.SetLeft(skirt, rect.X);
            Canvas.SetTop(skirt, rect.Y + 0.6);
            KeyboardKeysLayer.Children.Add(skirt);

            // 2. 可下压发光键帽顶面
            var cap = new Border
            {
                Width = rect.Width,
                Height = Math.Max(3.0, rect.Height - 0.7),
                CornerRadius = new CornerRadius(2.2),
                Background = faceBrush,
                BorderBrush = borderBrush,
                BorderThickness = new Thickness(0.55, 0.85, 0.55, 0.35),
                RenderTransform = offset,
                SnapsToDevicePixels = true
            };

            if (spec.Id == PetKeyId.Space)
            {
                cap.Child = new Border
                {
                    Width = 26,
                    Height = 1.3,
                    CornerRadius = new CornerRadius(0.65),
                    Background = legendBrush,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
            }
            else if (spec.Id == PetKeyId.CapsLock)
            {
                var grid = new Grid();
                _capsLockLedBrush = new SolidColorBrush(CapsLedOffColor);
                var led = new Ellipse
                {
                    Width = 2.2,
                    Height = 2.2,
                    Fill = _capsLockLedBrush,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(1.8, 1.5, 0, 0)
                };
                grid.Children.Add(led);
                grid.Children.Add(CreateKeyLegend(spec.Legend, spec.FontSize, legendBrush, new Thickness(1.6, 0, 0, 0)));
                cap.Child = grid;
            }
            else if (spec.Id is PetKeyId.F or PetKeyId.J)
            {
                var grid = new Grid();
                grid.Children.Add(CreateKeyLegend(spec.Legend, spec.FontSize, legendBrush, new Thickness(0, 0, 0, 1.0)));
                grid.Children.Add(new Border
                {
                    Width = 3.8,
                    Height = 0.75,
                    CornerRadius = new CornerRadius(0.4),
                    Background = legendBrush,
                    Opacity = 0.65,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Bottom,
                    Margin = new Thickness(0, 0, 0, 0.9)
                });
                cap.Child = grid;
            }
            else
            {
                cap.Child = CreateKeyLegend(spec.Legend, spec.FontSize, legendBrush, new Thickness(0));
            }

            Canvas.SetLeft(cap, rect.X);
            Canvas.SetTop(cap, rect.Y);
            KeyboardKeysLayer.Children.Add(cap);
        }
    }

    private static TextBlock CreateKeyLegend(string text, double fontSize, Brush foreground, Thickness margin) =>
        new()
        {
            Text = text,
            FontFamily = KeyLegendFont,
            FontSize = fontSize,
            FontWeight = FontWeights.SemiBold,
            Foreground = foreground,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            Margin = margin,
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
            LineHeight = fontSize * 1.05
        };

    private (double TipX, double TipY, double SparkX, double SparkY) ComputePawTarget(int keyIndex, PetPawSide side)
    {
        var t = _keyTargets[keyIndex];
        double keyX = t.CenterX;

        // 空格键按左右爪落点自然落在左右中段，避免猫爪横跨键盘中央
        if (keyIndex == (int)PetKeyId.Space)
        {
            keyX = side == PetPawSide.Left
                ? t.CenterX - t.Width * 0.22
                : t.CenterX + t.Width * 0.22;
        }

        // 爪尖轻触键帽顶沿，既明确指向当前按键又不遮挡发光键帽字符
        return (keyX, t.TopY - 4.4, keyX, t.TopY + 1.0);
    }

    private void SyncCapsLockIndicator(bool force = false)
    {
        if (_capsLockLedBrush == null) return;
        bool isOn = Win32Interop.IsKeyToggled(VK_CAPITAL);
        if (force || isOn != _capsLockOn)
        {
            _capsLockOn = isOn;
            _capsLockLedBrush.Color = isOn ? CapsLedOnColor : CapsLedOffColor;
        }
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        _hwndSource = HwndSource.FromHwnd(_hwnd);
        _hwndSource?.AddHook(WndProc);

        if (!_sessionSwitchSubscribed)
        {
            SystemEvents.SessionSwitch += OnSessionSwitch;
            _sessionSwitchSubscribed = true;
        }

        ApplyWindowStylesAndZOrder();
        SyncRenderMode(LimitPetRendering && HasRecentInput(_clock.Elapsed.TotalMilliseconds));
    }

    private void OnWindowClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (!_allowClose)
        {
            e.Cancel = true;
            return;
        }

        CleanupResources();
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        _allowClose = true;
        CleanupResources();
    }

    private void CleanupResources()
    {
        if (_resourcesCleanedUp) return;
        _resourcesCleanedUp = true;

        if (_sessionSwitchSubscribed)
        {
            SystemEvents.SessionSwitch -= OnSessionSwitch;
            _sessionSwitchSubscribed = false;
        }

        DetachHighRefresh();
        _idleTimer.Stop();
        _hwndSource?.RemoveHook(WndProc);
    }

    private void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
    {
        if (e.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.ConsoleDisconnect or SessionSwitchReason.RemoteDisconnect)
        {
            _ = Dispatcher.BeginInvoke(() => SetAnimationPaused(true));
        }
        else if (e.Reason is SessionSwitchReason.SessionUnlock or SessionSwitchReason.ConsoleConnect or SessionSwitchReason.RemoteConnect)
        {
            _ = Dispatcher.BeginInvoke(() => SetAnimationPaused(false));
        }
    }

    private void SetAnimationPaused(bool paused)
    {
        if (_isAnimationPaused == paused || _allowClose) return;
        _isAnimationPaused = paused;

        SyncRenderMode(HasRecentInput(_clock.Elapsed.TotalMilliseconds));
        if (!paused && _hwnd != IntPtr.Zero)
        {
            _lastFrameMs = _clock.Elapsed.TotalMilliseconds;
            SyncCapsLockIndicator();
            StepAnimation();
        }
    }

    public void ApplyPerformanceMode(bool performanceMode)
    {
        _isPerformanceMode = performanceMode;
        SyncRenderMode(HasRecentInput(_clock.Elapsed.TotalMilliseconds));
    }

    private bool HasRecentInput(double now) =>
        _isDragging || _leftHeldKeys.Count > 0 || _rightHeldKeys.Count > 0 ||
        now - _lastActivityMs < ActiveHighRefreshTailMs;

    private void SyncRenderMode(bool active)
    {
        if (_hwnd == IntPtr.Zero || _allowClose) return;
        var mode = RenderPerformancePolicy.ResolvePetRenderMode(
            LimitPetRendering, active, _sleepBlend >= 0.99, _isAnimationPaused);
        if (mode == PetRenderMode.HighRefresh)
        {
            AttachHighRefresh();
            return;
        }

        DetachHighRefresh();
        if (mode == PetRenderMode.PausedIdle)
        {
            _idleTimer.Stop();
            return;
        }

        var interval = mode == PetRenderMode.Capped15Fps ? SleepIdleInterval : AwakeIdleInterval;
        if (_idleTimer.Interval != interval) _idleTimer.Interval = interval;
        _idleTimer.Start();
    }

    private void WakeForInput(bool immediateFrame = true)
    {
        if (_isAnimationPaused || _allowClose || _hwnd == IntPtr.Zero) return;
        bool limited = LimitPetRendering;
        if (limited) _lastActivityMs = _clock.Elapsed.TotalMilliseconds;
        bool needsFirstFrame = limited ? !_idleTimer.IsEnabled : !_isHighRefreshAttached;
        SyncRenderMode(active: true);
        if (needsFirstFrame && (limited || immediateFrame)) StepAnimation();
    }

    public void CloseSilently()
    {
        _allowClose = true;
        Close();
    }

    public void ApplySettings(bool reposition = false)
    {
        _settings.Normalize();

        ApplyCoat(_settings.Coat);
        ApplyDeskLayoutMetrics();
        Opacity = _settings.Opacity;

        double targetW = Math.Round(CurrentCanvasWidth * _settings.Scale);
        double targetH = Math.Round(CurrentCanvasHeight * _settings.Scale);
        Width = targetW;
        Height = targetH;

        if (reposition || (!_settings.Left.HasValue && !_settings.Top.HasValue))
        {
            ApplyStoredOrDefaultPosition();
        }
        else
        {
            ClampPositionIntoVirtualScreen();
        }

        Topmost = _settings.AlwaysOnTop;
        if (_hwnd != IntPtr.Zero)
        {
            ApplyWindowStylesAndZOrder();
        }
    }

    private void ApplyDeskLayoutMetrics()
    {
        bool wide = _settings.ShowMouseCompanion;
        bool floating = _isLayeredSkinMode;
        double canvasW = CurrentCanvasWidth;
        double canvasH = CurrentCanvasHeight;
        double stageOffsetX = CurrentStageOffsetX;
        double centerX = CurrentCharacterCenterX;

        PetCanvas.Width = canvasW;
        PetCanvas.Height = canvasH;

        // 分层皮肤模式：纯透明悬浮舞台（隐藏遮挡躯干的大桌面与暗色鼠标垫）
        Visibility deskVis = floating ? Visibility.Collapsed : Visibility.Visible;
        ShadowOuter.Visibility = deskVis;
        ShadowInner.Visibility = deskVis;
        DeskRim.Visibility = deskVis;
        DeskPlate.Visibility = deskVis;
        DeskHighlight.Visibility = deskVis;

        ShadowOuter.Width = wide ? 322 : 260;
        ShadowInner.Width = wide ? 286 : 224;
        DeskRim.Data = wide ? DeskRimWideGeom : DeskRimNarrowGeom;
        DeskPlate.Data = wide ? DeskPlateWideGeom : DeskPlateNarrowGeom;
        DeskHighlight.Data = wide ? DeskHighlightWideGeom : DeskHighlightNarrowGeom;

        Canvas.SetLeft(CoreCharacterLayer, stageOffsetX);
        Canvas.SetLeft(CorePawsLayer, stageOffsetX);
        MouseCompanionWing.Visibility = wide ? Visibility.Visible : Visibility.Collapsed;

        // 悬浮鼠标样式 vs 桌面暗色鼠标样式
        MousepadOuterBorder.Visibility = floating ? Visibility.Collapsed : Visibility.Visible;
        MousepadInnerBorder.Visibility = floating ? Visibility.Collapsed : Visibility.Visible;
        MouseLeftLabel.Visibility = floating ? Visibility.Visible : Visibility.Collapsed;
        MouseRightLabel.Visibility = floating ? Visibility.Visible : Visibility.Collapsed;
        MiniMouseBody.Background = floating ? LightMouseBodyBrush : DarkMouseBodyBrush;
        MiniMouseBody.BorderBrush = floating ? LightMouseBorderBrush : DarkMouseBorderBrush;
        MiniMouseBody.BorderThickness = new Thickness(floating ? 1.8 : 1.4);
        MiniMouseHighlight.Background = floating ? LightMouseHighlightBrush : DarkMouseHighlightBrush;
        MiniMouseDividerV.Stroke = floating ? LightMouseDividerBrush : DarkMouseDividerBrush;
        MiniMouseDividerH.Stroke = floating ? LightMouseDividerBrush : DarkMouseDividerBrush;
        MouseScrollWheel.Background = floating ? LightMouseWheelBrush : DarkMouseWheelBrush;

        if (floating)
        {
            // 悬浮微倾紧凑白色键盘（位于角色胸前下方，完整露出躯干与胸标）
            Canvas.SetLeft(RealKeyboardContainer, centerX - 116.0);
            Canvas.SetTop(RealKeyboardContainer, FloatingKeyboardTop);
            KeyboardScaleTransform.ScaleX = FloatingKeyboardScaleX;
            KeyboardScaleTransform.ScaleY = FloatingKeyboardScaleY;
            KeyboardRotateTransform.Angle = FloatingKeyboardAngleDeg;
            KeyboardChamferBorder.Visibility = Visibility.Collapsed;
            KeyboardShellBorder.Background = LightKbShellBrush;
            KeyboardWellBorder.Background = LightKbWellBrush;

            // 更新默认悬浮鼠标锚点
            if (_lastMouseActivityMs < -1e5)
            {
                _mouseCurX = _mouseTargetX = 64.0;
                _mouseCurY = _mouseTargetY = 188.0;
                MiniMouseOffset.X = _mouseCurX;
                MiniMouseOffset.Y = _mouseCurY;
            }
        }
        else
        {
            Canvas.SetLeft(RealKeyboardContainer, 24.0 + stageOffsetX);
            Canvas.SetTop(RealKeyboardContainer, 103.0);
            KeyboardScaleTransform.ScaleX = 1.0;
            KeyboardScaleTransform.ScaleY = 1.0;
            KeyboardRotateTransform.Angle = 0.0;
            KeyboardChamferBorder.Visibility = Visibility.Visible;
            if (Resources["PetKbShellBgBrush"] is Brush darkShell) KeyboardShellBorder.Background = darkShell;
            if (Resources["PetKbWellBgBrush"] is Brush darkWell) KeyboardWellBorder.Background = darkWell;
        }

        ApplyKeyboardTheme(floating);

        // 连击徽章：居中悬浮于角色头顶正上方
        double badgeCenterX = floating ? centerX : (stageOffsetX + BaseWidth * 0.5);
        Canvas.SetLeft(ComboHudBadge, Math.Max(4.0, badgeCenterX - ComboHudBadge.Width * 0.5));
        Canvas.SetTop(ComboHudBadge, floating ? 2.0 : 2.0);

        _layeredSkinRig?.UpdateLayoutMetrics(canvasW, canvasH, wide);
    }

    private void ApplyKeyboardTheme(bool isLightFloating)
    {
        if (_isLightKeyboardTheme == isLightFloating)
            return;

        _isLightKeyboardTheme = isLightFloating;
        var keys = PetKeyboardLayout.Keys;
        for (int i = 0; i < keys.Count; i++)
        {
            var spec = keys[i];
            Color face;
            Color border;
            Color legend;
            SolidColorBrush skirt;

            if (isLightFloating)
            {
                (face, border, legend, skirt) = spec.Style switch
                {
                    PetKeyStyle.AccentEsc or PetKeyStyle.AccentEnter =>
                        (LightAccentFaceColor, LightAccentBorderColor, LightAccentLegendColor, LightAccentSkirtBrush),
                    PetKeyStyle.Modifier =>
                        (LightModFaceColor, LightModBorderColor, LightModLegendColor, LightModSkirtBrush),
                    PetKeyStyle.Space =>
                        (LightAlphaFaceColor, LightAlphaBorderColor, LightModLegendColor, LightAlphaSkirtBrush),
                    _ =>
                        (LightAlphaFaceColor, LightAlphaBorderColor, LightAlphaLegendColor, LightAlphaSkirtBrush)
                };
            }
            else
            {
                (face, border, legend, skirt) = spec.Style switch
                {
                    PetKeyStyle.Modifier => (ModFaceColor, ModBorderColor, ModLegendColor, DarkModSkirtBrush),
                    PetKeyStyle.AccentEsc => (EscFaceColor, EscBorderColor, EscLegendColor, DarkEscSkirtBrush),
                    PetKeyStyle.AccentEnter => (EnterFaceColor, EnterBorderColor, EnterLegendColor, DarkEnterSkirtBrush),
                    PetKeyStyle.Space => (SpaceFaceColor, SpaceBorderColor, SpaceBarIdleColor, DarkSpaceSkirtBrush),
                    _ => (AlphaFaceColor, AlphaBorderColor, AlphaLegendColor, DarkAlphaSkirtBrush)
                };
            }

            _keyBaseFaceColors[i] = face;
            _keyBaseBorderColors[i] = border;
            _keyBaseLegendColors[i] = legend;
            _keySkirts[i].Background = skirt;

            if (_keyGlow[i] <= 0.008)
            {
                _keyFaceBrushes[i].Color = face;
                _keyBorderBrushes[i].Color = border;
                _keyLegendBrushes[i].Color = legend;
            }
            else
            {
                _keyDirty[i] = true;
            }
        }
    }

    /// <summary>
    /// 将标准键盘内某颗键帽坐标精确映射至当前舞台坐标系（含分层悬浮模式的缩放与微倾旋转矩阵）。
    /// </summary>
    private PetPoint2D ComputeLayeredKeyTarget(int keyIndex, PetPawSide side)
    {
        var t = _keyTargets[keyIndex];
        double localKeyX = t.CenterX - 24.0;
        if (keyIndex == (int)PetKeyId.Space)
        {
            localKeyX += side == PetPawSide.Left ? -t.Width * 0.22 : t.Width * 0.22;
        }
        double localKeyY = (t.TopY + t.Height * 0.45) - 103.0;

        if (!_isLayeredSkinMode)
        {
            return new PetPoint2D(t.CenterX + CurrentStageOffsetX, t.TopY + 0.5);
        }

        // 与 RealKeyboardContainer 的 ScaleTransform(0.80, 0.68) + RotateTransform(+3.2°) around (116, 45) 严格一致
        const double cx = 116.0;
        const double cy = 45.0;
        double sx = (localKeyX - cx) * FloatingKeyboardScaleX;
        double sy = (localKeyY - cy) * FloatingKeyboardScaleY;
        double rad = FloatingKeyboardAngleDeg * (Math.PI / 180.0);
        double cos = Math.Cos(rad);
        double sin = Math.Sin(rad);
        double rx = sx * cos - sy * sin + cx;
        double ry = sx * sin + sy * cos + cy;

        double kbLeft = CurrentCharacterCenterX - 116.0;
        return new PetPoint2D(kbLeft + rx, FloatingKeyboardTop + ry);
    }

    public void ResetToDefaultPosition()
    {
        _settings.Left = null;
        _settings.Top = null;
        ApplyStoredOrDefaultPosition();
        _onSettingsMutated();
    }

    public void RaiseAboveDesktopShellIfPinnedToDesktop()
    {
        if (_settings.AlwaysOnTop || _hwnd == IntPtr.Zero) return;

        _allowRaiseAboveDesktop = true;
        try
        {
            Win32Interop.RaiseAboveDesktopShell(_hwnd);
        }
        finally
        {
            _allowRaiseAboveDesktop = false;
        }
    }

    private void ApplyWindowStylesAndZOrder()
    {
        if (_hwnd == IntPtr.Zero) return;
        Win32Interop.ApplyPetWindowStyle(_hwnd, _settings.ClickThrough);
        Win32Interop.ApplyPetZOrder(_hwnd, _settings.AlwaysOnTop);
    }

    private void ApplyStoredOrDefaultPosition()
    {
        var workArea = SystemParameters.WorkArea;
        if (_settings.Left.HasValue && _settings.Top.HasValue)
        {
            Left = _settings.Left.Value;
            Top = _settings.Top.Value;
            ClampPositionIntoVirtualScreen();
        }
        else
        {
            Left = Math.Round(workArea.Right - Width - 22);
            Top = Math.Round(workArea.Bottom - Height - 14);
        }
    }

    private void ClampPositionIntoVirtualScreen()
    {
        if (_hwnd != IntPtr.Zero && Win32Interop.GetWindowRect(_hwnd, out var rectPx))
        {
            int wPx = Math.Max(1, rectPx.Right - rectPx.Left);
            int hPx = Math.Max(1, rectPx.Bottom - rectPx.Top);
            var (clampedX, clampedY) = ClampPhysicalPosition(rectPx.Left, rectPx.Top, wPx, hPx);
            if (clampedX != rectPx.Left || clampedY != rectPx.Top)
            {
                Win32Interop.MoveWindowAtomic(_hwnd, clampedX, clampedY);
            }
            return;
        }

        double minLeft = SystemParameters.VirtualScreenLeft - Width * 0.5;
        double maxLeft = SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - Width * 0.5;
        double minTop = SystemParameters.VirtualScreenTop;
        double maxTop = SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - Height * 0.4;

        Left = Math.Clamp(Left, minLeft, maxLeft);
        Top = Math.Clamp(Top, minTop, maxTop);
    }

    private static (int X, int Y) ClampPhysicalPosition(int x, int y, int widthPx, int heightPx) =>
        ClampPhysicalPosition(x, y, widthPx, heightPx, Win32Interop.GetVirtualScreenPhysicalRect());

    private static (int X, int Y) ClampPhysicalPosition(int x, int y, int widthPx, int heightPx, Win32Interop.RECT vs)
    {
        int minX = vs.Left - widthPx / 2;
        int maxX = Math.Max(minX, vs.Right - widthPx / 2);
        int minY = vs.Top;
        int maxY = Math.Max(minY, vs.Bottom - (int)(heightPx * 0.4));
        return (Math.Clamp(x, minX, maxX), Math.Clamp(y, minY, maxY));
    }

    private void ApplyCoat(PetCoat coat)
    {
        bool useLayered = PetPalette.IsLayeredSkin(coat);
        _isLayeredSkinMode = useLayered;

        if (useLayered)
        {
            _layeredSkinRig ??= new PetLayeredSkinRig(LayeredSkinBodyHost, LayeredSkinArmsViewport, LayeredSkinPropsHost);
            _layeredSkinRig.UpdateLayoutMetrics(CurrentCanvasWidth, CurrentCanvasHeight, _settings.ShowMouseCompanion);
            _layeredSkinRig.LoadSkin(_settings.CustomSkinId);

            CatUpperBody.Visibility = Visibility.Collapsed;
            LeftPawContainer.Visibility = Visibility.Collapsed;
            RightPawContainer.Visibility = Visibility.Collapsed;

            LayeredSkinHitProxy.Visibility = Visibility.Visible;
            LayeredSkinBodyHost.Visibility = Visibility.Visible;
            LayeredSkinArmsViewport.Visibility = Visibility.Visible;
            LayeredSkinPropsHost.Visibility = Visibility.Visible;

            if (Resources["PetSparkGoldBrush"] is Brush goldSpark)
            {
                LeftTapSpark.Stroke = goldSpark;
                RightTapSpark.Stroke = goldSpark;
            }
            MouseLeftBtnGlow.Background = AmberGlowBrush;
            MouseRightBtnGlow.Background = AmberGlowBrush;

            StepAnimation();
            return;
        }

        LayeredSkinBodyHost.Visibility = Visibility.Collapsed;
        LayeredSkinArmsViewport.Visibility = Visibility.Collapsed;
        LayeredSkinPropsHost.Visibility = Visibility.Collapsed;

        LayeredSkinHitProxy.Visibility = Visibility.Collapsed;

        CatUpperBody.Visibility = Visibility.Visible;
        LeftPawContainer.Visibility = Visibility.Visible;
        RightPawContainer.Visibility = Visibility.Visible;

        if (Resources["PetSparkBrush"] is Brush cyanSpark)
        {
            LeftTapSpark.Stroke = cyanSpark;
            RightTapSpark.Stroke = cyanSpark;
            MouseLeftBtnGlow.Background = cyanSpark;
            MouseRightBtnGlow.Background = cyanSpark;
        }

        var p = PetPalette.ForCoat(coat);
        bool isDog = PetPalette.IsDogCharacter(coat);
        _hasPuppyTongue = p.ShowPuppyTongue;

        CatBodyMain.Fill = p.FurBrush;
        CatBodyMain.Stroke = p.OutlineBrush;
        CatBodyShade.Fill = p.FurShadeBrush;

        if (p.FloppyEars)
        {
            LeftEarOuter.Data = FloppyLeftEarOuterGeo;
            LeftEarInner.Data = FloppyLeftEarInnerGeo;
            RightEarOuter.Data = FloppyRightEarOuterGeo;
            RightEarInner.Data = FloppyRightEarInnerGeo;
        }
        else if (isDog)
        {
            LeftEarOuter.Data = ShibaLeftEarOuterGeo;
            LeftEarInner.Data = ShibaLeftEarInnerGeo;
            RightEarOuter.Data = ShibaRightEarOuterGeo;
            RightEarInner.Data = ShibaRightEarInnerGeo;
        }
        else
        {
            LeftEarOuter.Data = CatLeftEarOuterGeo;
            LeftEarInner.Data = CatLeftEarInnerGeo;
            RightEarOuter.Data = CatRightEarOuterGeo;
            RightEarInner.Data = CatRightEarInnerGeo;
        }

        LeftEarOuter.Fill = p.EffectiveEarBrush;
        LeftEarOuter.Stroke = p.OutlineBrush;
        LeftEarInner.Fill = p.InnerEarBrush;

        RightEarOuter.Fill = p.EffectiveEarBrush;
        RightEarOuter.Stroke = p.OutlineBrush;
        RightEarInner.Fill = p.InnerEarBrush;

        ForeheadStripes.Visibility = p.ShowStripes ? Visibility.Visible : Visibility.Collapsed;
        StripeCenter.Stroke = p.StripeBrush;
        StripeLeft.Stroke = p.StripeBrush;
        StripeRight.Stroke = p.StripeBrush;

        MuzzlePatch.Visibility = p.ShowMuzzlePatch ? Visibility.Visible : Visibility.Collapsed;
        MuzzlePatch.Fill = p.MuzzleBrush;

        EyebrowBeansGroup.Visibility = p.ShowEyebrowBeans ? Visibility.Visible : Visibility.Collapsed;
        LeftEyebrowBean.Fill = p.StripeBrush;
        RightEyebrowBean.Fill = p.StripeBrush;

        CatNose.Data = isDog ? DogNoseGeo : CatNoseGeo;
        CatNose.Fill = p.EffectiveNoseBrush;
        PuppyTonguePath.Stroke = p.OutlineBrush;
        PuppyTonguePath.Visibility = _hasPuppyTongue ? Visibility.Visible : Visibility.Collapsed;

        Visibility whiskersVis = p.HideWhiskers ? Visibility.Collapsed : Visibility.Visible;
        LeftWhiskers.Visibility = whiskersVis;
        RightWhiskers.Visibility = whiskersVis;

        LeftCheek.Fill = p.CheekBrush;
        RightCheek.Fill = p.CheekBrush;

        LeftEyeOuter.Fill = p.EyeOuterBrush;
        LeftEyePupil.Fill = p.EyePupilBrush;
        LeftEyeShine.Fill = p.EyeHighlightBrush;
        RightEyeOuter.Fill = p.EyeOuterBrush;
        RightEyePupil.Fill = p.EyePupilBrush;
        RightEyeShine.Fill = p.EyeHighlightBrush;

        SleepEyeLeft.Stroke = p.NoseMouthBrush;
        SleepEyeRight.Stroke = p.NoseMouthBrush;
        HappyEyeLeft.Stroke = p.NoseMouthBrush;
        HappyEyeRight.Stroke = p.NoseMouthBrush;

        NormalMouth.Stroke = p.NoseMouthBrush;
        ExcitedMouthStroke.Stroke = p.NoseMouthBrush;
        LeftWhiskers.Stroke = p.NoseMouthBrush;
        RightWhiskers.Stroke = p.NoseMouthBrush;

        LeftPawUpShape.Fill = p.FurBrush;
        LeftPawUpShape.Stroke = p.OutlineBrush;
        LeftArmFillPath.Fill = p.FurBrush;
        LeftArmStrokePath.Stroke = p.OutlineBrush;
        LeftPawTipToes.Stroke = p.OutlineBrush;
        LeftPawSleepShape.Fill = p.FurBrush;
        LeftPawSleepShape.Stroke = p.OutlineBrush;

        RightPawUpShape.Fill = p.FurBrush;
        RightPawUpShape.Stroke = p.OutlineBrush;
        RightArmFillPath.Fill = p.FurBrush;
        RightArmStrokePath.Stroke = p.OutlineBrush;
        RightPawTipToes.Stroke = p.OutlineBrush;
        RightPawSleepShape.Fill = p.FurBrush;
        RightPawSleepShape.Stroke = p.OutlineBrush;

        LeftPadMain.Fill = p.PawPadBrush;
        LeftPadToe1.Fill = p.PawPadBrush;
        LeftPadToe2.Fill = p.PawPadBrush;
        LeftPadToe3.Fill = p.PawPadBrush;
        RightPadMain.Fill = p.PawPadBrush;
        RightPadToe1.Fill = p.PawPadBrush;
        RightPadToe2.Fill = p.PawPadBrush;
        RightPadToe3.Fill = p.PawPadBrush;

        StepAnimation();
    }

    /// <summary>
    /// 外部 Raw Input 按下通知：立即唤醒、点亮并下压对应实体键帽，同时驱动猫爪伸向该键位。
    /// </summary>
    public void NotifyKeyPressed(PetKeyMapping mapping)
    {
        double now = _clock.Elapsed.TotalMilliseconds;
        bool wokeUp = _isSleeping;
        _isSleeping = false;
        _lastActivityMs = now;

        _recentKeyTimesMs.Enqueue(now);
        PruneRecentKeys(now);

        int keyIdx = PetKeyboardLayout.GetIndex(mapping.Key);
        if (keyIdx < 0)
        {
            keyIdx = mapping.Zone == PetKeyZone.Space
                ? (int)PetKeyId.Space
                : (mapping.Paw == PetPawSide.Left ? (int)PetKeyId.F : (int)PetKeyId.J);
        }

        _keyPressedCounts[keyIdx]++;
        _keyLastPressMs[keyIdx] = now;
        _keyMinHoldUntilMs[keyIdx] = now + MinKeyHoldMs;
        _keyGlow[keyIdx] = 1.0;
        _keyDepth[keyIdx] = 1.0;
        _keyDirty[keyIdx] = true;

        if (keyIdx == (int)PetKeyId.CapsLock)
        {
            _ = Dispatcher.BeginInvoke(DispatcherPriority.Background, () => SyncCapsLockIndicator());
        }

        var target = ComputePawTarget(keyIdx, mapping.Paw);
        var fullKeyTarget = ComputeLayeredKeyTarget(keyIdx, mapping.Paw);

        _comboTracker.OnKeyDown(mapping.Key, now);
        if (_comboTracker.Count > 0)
        {
            _comboPopIntensity = 1.0;
        }

        // 视线与轻微倾斜焦点同步指向当前被按下的物理键帽
        var keyRect = _keyTargets[keyIdx];
        _gazeTargetX = Math.Clamp((keyRect.CenterX - BaseWidth * 0.5) / (KeysAreaWidth * 0.5), -1.0, 1.0);
        _gazeTargetY = Math.Clamp((keyRect.TopY - KeysOriginY) / KeysAreaHeight, 0.0, 1.0);

        if (mapping.Paw == PetPawSide.Left)
        {
            bool wasDown = IsLeftPawDown(now);
            TrackHeldKey(_leftHeldKeys, keyIdx);
            _ikLeftHand.OnKeyDown(keyIdx, fullKeyTarget, now);
            _leftMinHoldUntilMs = now + MinPawHoldMs;
            _leftImpact = 1.0;
            _leftPawTargetX = target.TipX;
            _leftPawTargetY = target.TipY;
            LeftSparkOffset.X = target.SparkX;
            LeftSparkOffset.Y = target.SparkY;
            if (!wasDown)
            {
                _leftPawCurX = target.TipX;
                _leftPawCurY = target.TipY - 5.0;
                _leftHop = 0.0;
            }
            else
            {
                _leftHop = 1.0;
            }
        }
        else
        {
            bool wasDown = IsRightPawDown(now);
            TrackHeldKey(_rightHeldKeys, keyIdx);
            _ikRightHand.OnKeyDown(keyIdx, fullKeyTarget, now);
            _rightMinHoldUntilMs = now + MinPawHoldMs;
            _rightImpact = 1.0;
            _rightPawTargetX = target.TipX;
            _rightPawTargetY = target.TipY;
            RightSparkOffset.X = target.SparkX;
            RightSparkOffset.Y = target.SparkY;
            if (!wasDown)
            {
                _rightPawCurX = target.TipX;
                _rightPawCurY = target.TipY - 5.0;
                _rightHop = 0.0;
            }
            else
            {
                _rightHop = 1.0;
            }
        }

        _bodyBounce = Math.Min(1.0, _bodyBounce + (wokeUp ? 0.95 : 0.42));
        if (wokeUp || _recentKeyTimesMs.Count >= 4)
        {
            _earTwitchIntensity = Math.Min(1.0, _earTwitchIntensity + (wokeUp ? 1.0 : 0.45));
        }

        WakeForInput();
    }

    /// <summary>
    /// 外部 Raw Input 抬起通知：释放对应实体键帽计数，并自动将猫爪切回同侧仍在按住的组合键（如有）。
    /// </summary>
    public void NotifyKeyReleased(PetKeyMapping mapping)
    {
        _comboTracker.OnKeyUp(mapping.Key);

        int keyIdx = PetKeyboardLayout.GetIndex(mapping.Key);
        if (keyIdx >= 0)
        {
            _keyPressedCounts[keyIdx] = Math.Max(0, _keyPressedCounts[keyIdx] - 1);
            _keyDirty[keyIdx] = true;

            if (_keyPressedCounts[keyIdx] == 0)
            {
                _leftHeldKeys.Remove(keyIdx);
                _rightHeldKeys.Remove(keyIdx);
                _ikLeftHand.OnKeyUp(keyIdx);
                _ikRightHand.OnKeyUp(keyIdx);
            }

            if (keyIdx == (int)PetKeyId.CapsLock)
            {
                _ = Dispatcher.BeginInvoke(DispatcherPriority.Background, () => SyncCapsLockIndicator());
            }
        }

        // 若组合键（如 Ctrl+C）松开其中一个键而另一个仍按住，猫爪平滑回到仍按住的键位
        if (mapping.Paw == PetPawSide.Left && _leftHeldKeys.Count > 0)
        {
            var nextTarget = ComputePawTarget(_leftHeldKeys[^1], PetPawSide.Left);
            _leftPawTargetX = nextTarget.TipX;
            _leftPawTargetY = nextTarget.TipY;
        }
        else if (mapping.Paw == PetPawSide.Right && _rightHeldKeys.Count > 0)
        {
            var nextTarget = ComputePawTarget(_rightHeldKeys[^1], PetPawSide.Right);
            _rightPawTargetX = nextTarget.TipX;
            _rightPawTargetY = nextTarget.TipY;
        }

        WakeForInput(immediateFrame: false);
    }

    /// <summary>
    /// 外部 Raw Input 鼠标状态通知：驱动键鼠联动迷你鼠标滑动/点击/滚轮，以及分层皮肤左手握鼠联动。
    /// </summary>
    public void NotifyMouseState(PetMouseEvent mouseEvent)
    {
        if (!_settings.ShowMouseCompanion)
            return;

        double now = _clock.Elapsed.TotalMilliseconds;
        _lastMouseActivityMs = now;

        if (_isLayeredSkinMode)
        {
            _mouseTargetX = 64.0 + (mouseEvent.NormalizedX - 0.5) * 20.0;
            _mouseTargetY = 188.0 + (mouseEvent.NormalizedY - 0.5) * 24.0;
            _mouseTiltTargetDeg = (mouseEvent.NormalizedX - 0.5) * 12.0;
        }
        else
        {
            _mouseTargetX = 51.0 + (mouseEvent.NormalizedX - 0.5) * 22.0;
            _mouseTargetY = 148.0 + (mouseEvent.NormalizedY - 0.5) * 38.0;
            _mouseTiltTargetDeg = (mouseEvent.NormalizedX - 0.5) * 14.0;
        }

        bool prevLeft = _mouseLeftDown;
        bool prevRight = _mouseRightDown;
        _mouseLeftDown = mouseEvent.LeftDown;
        _mouseRightDown = mouseEvent.RightDown;

        if (_mouseLeftDown && !prevLeft) _mouseLeftGlow = 1.0;
        if (_mouseRightDown && !prevRight) _mouseRightGlow = 1.0;
        if (mouseEvent.WheelDelta != 0)
        {
            _mouseWheelImpulse = Math.Clamp(Math.Sign(mouseEvent.WheelDelta) * 1.0, -1.0, 1.0);
        }

        if (mouseEvent.HasButtonChange || mouseEvent.WheelDelta != 0)
        {
            _isSleeping = false;
            _lastActivityMs = now;
        }

        WakeForInput();
    }

    private static void TrackHeldKey(List<int> heldKeys, int keyIdx)
    {
        heldKeys.Remove(keyIdx);
        heldKeys.Add(keyIdx);
        if (heldKeys.Count > 12)
        {
            heldKeys.RemoveAt(0);
        }
    }

    private void TriggerFriendlyWave()
    {
        double now = _clock.Elapsed.TotalMilliseconds;
        _isSleeping = false;
        _lastActivityMs = now;
        _happyUntilMs = now + 720.0;
        _earTwitchIntensity = 1.0;
        _bodyBounce = 0.85;
        _gazeTargetX = 0;
        _gazeTargetY = 0.5;

        int fIdx = (int)PetKeyId.F;
        int jIdx = (int)PetKeyId.J;
        int spaceIdx = (int)PetKeyId.Space;

        var leftTarget = ComputePawTarget(fIdx, PetPawSide.Left);
        _leftPawCurX = _leftPawTargetX = leftTarget.TipX;
        _leftPawCurY = _leftPawTargetY = leftTarget.TipY;
        LeftSparkOffset.X = leftTarget.SparkX;
        LeftSparkOffset.Y = leftTarget.SparkY;
        _leftMinHoldUntilMs = now + 120.0;
        _leftImpact = 1.0;

        var rightTarget = ComputePawTarget(jIdx, PetPawSide.Right);
        _rightPawCurX = _rightPawTargetX = rightTarget.TipX;
        _rightPawCurY = _rightPawTargetY = rightTarget.TipY;
        RightSparkOffset.X = rightTarget.SparkX;
        RightSparkOffset.Y = rightTarget.SparkY;
        _rightMinHoldUntilMs = now + 220.0;
        _rightImpact = 0.9;

        foreach (int idx in new[] { fIdx, jIdx, spaceIdx })
        {
            _keyMinHoldUntilMs[idx] = now + 150.0;
            _keyGlow[idx] = 1.0;
            _keyDepth[idx] = 1.0;
            _keyDirty[idx] = true;
        }

        WakeForInput();
    }

    private bool IsLeftPawDown(double now) => _leftHeldKeys.Count > 0 || now < _leftMinHoldUntilMs;
    private bool IsRightPawDown(double now) => _rightHeldKeys.Count > 0 || now < _rightMinHoldUntilMs;

    private void PruneRecentKeys(double now)
    {
        while (_recentKeyTimesMs.Count > 0 && now - _recentKeyTimesMs.Peek() > 750.0)
        {
            _recentKeyTimesMs.Dequeue();
        }
    }

    private void AttachHighRefresh()
    {
        if (LimitPetRendering || _isHighRefreshAttached || _allowClose || _isAnimationPaused) return;
        _isHighRefreshAttached = true;
        _lastRenderTime = TimeSpan.MinValue;
        _idleTimer.Stop();
        CompositionTarget.Rendering += OnCompositionRendering;
    }

    private void DetachHighRefresh()
    {
        if (!_isHighRefreshAttached) return;
        _isHighRefreshAttached = false;
        _lastRenderTime = TimeSpan.MinValue;
        CompositionTarget.Rendering -= OnCompositionRendering;
    }

    private void OnCompositionRendering(object? sender, EventArgs e)
    {
        if (e is RenderingEventArgs rea)
        {
            if (rea.RenderingTime == _lastRenderTime) return;
            _lastRenderTime = rea.RenderingTime;
        }

        StepAnimation();
    }

    private void StepAnimation()
    {
        if (_isDragging) StepDragMove();
        double now = _clock.Elapsed.TotalMilliseconds;
        double dt = Math.Clamp((now - _lastFrameMs) / 1000.0, 0.001, 0.06);
        _lastFrameMs = now;

        // 1. 长按键校验与卡键自愈：仅对持续按住超过 1.2s 的键按 220ms 节流查询物理态
        if ((_leftHeldKeys.Count > 0 || _rightHeldKeys.Count > 0) && now - _lastStuckCheckMs >= 220.0)
        {
            _lastStuckCheckMs = now;
            VerifyLongHeldKeys(now);
        }

        PruneRecentKeys(now);

        // 2. 自动打盹检测与柔和睡眠过渡
        if (_settings.SleepAfterSeconds > 0 &&
            !_isSleeping &&
            _leftHeldKeys.Count == 0 &&
            _rightHeldKeys.Count == 0 &&
            now - _lastActivityMs >= _settings.SleepAfterSeconds * 1000.0)
        {
            _isSleeping = true;
        }

        double targetSleep = _isSleeping ? 1.0 : 0.0;
        double sleepLerpRate = _isSleeping ? 2.4 : 14.0; // 睡着慢、惊醒快
        _sleepBlend += (targetSleep - _sleepBlend) * Math.Min(1.0, dt * sleepLerpRate);
        if (Math.Abs(targetSleep - _sleepBlend) < 0.004)
            _sleepBlend = targetSleep;

        // 3. 指数衰减各项动效强度（低于阈值归零，防止浮点次正规数持续脏标记 DP）
        double fastDecay = Math.Exp(-dt * 15.0);
        double midDecay = Math.Exp(-dt * 10.0);
        double hopDecay = Math.Exp(-dt * 24.0);
        _leftImpact = _leftImpact > 0.001 ? _leftImpact * fastDecay : 0.0;
        _rightImpact = _rightImpact > 0.001 ? _rightImpact * fastDecay : 0.0;
        _leftHop = _leftHop > 0.002 ? _leftHop * hopDecay : 0.0;
        _rightHop = _rightHop > 0.002 ? _rightHop * hopDecay : 0.0;
        _bodyBounce = _bodyBounce > 0.001 ? _bodyBounce * midDecay : 0.0;
        _earTwitchIntensity = _earTwitchIntensity > 0.001 ? _earTwitchIntensity * midDecay : 0.0;

        // 4. 视线与身体微微偏向当前敲击区域（停打后柔和回正看向用户）
        bool hasActiveTypingFocus =
            _leftHeldKeys.Count > 0 ||
            _rightHeldKeys.Count > 0 ||
            (now - _lastActivityMs) < 680.0;
        double desiredGazeX = hasActiveTypingFocus && !_isSleeping ? _gazeTargetX : 0.0;
        double desiredGazeY = hasActiveTypingFocus && !_isSleeping ? _gazeTargetY : 0.0;
        double gazeLerp = Math.Min(1.0, dt * (hasActiveTypingFocus ? 16.0 : 5.5));
        _gazeCurX += (desiredGazeX - _gazeCurX) * gazeLerp;
        _gazeCurY += (desiredGazeY - _gazeCurY) * gazeLerp;
        if (Math.Abs(_gazeCurX) < 0.002 && desiredGazeX == 0.0) _gazeCurX = 0.0;
        if (Math.Abs(_gazeCurY) < 0.002 && desiredGazeY == 0.0) _gazeCurY = 0.0;

        // 5. 呼吸节律（清醒 ~3.2s 周期，熟睡 ~4.4s 缓慢深呼吸）
        double breathFreq = 1.95 - 0.52 * _sleepBlend;
        double breathWave = Math.Sin(now / 1000.0 * breathFreq);
        double breathAmp = 1.0 + 0.35 * _sleepBlend;

        double bodyLeanX = _gazeCurX * 3.6;
        double bodyOffsetY = breathWave * 1.0 * breathAmp + _sleepBlend * 4.8 + _bodyBounce * 2.0;
        double bodyTiltDeg = _gazeCurX * 2.1;

        // 6. 耳朵微抖 & 7. 眨眼表情
        double earWave = _earTwitchIntensity > 0.0 ? Math.Sin(now * 0.042) * _earTwitchIntensity : 0.0;
        var (sleepingEyes, happyEyes, blinkScaleY, excitedMouth) = EvaluateFaceExpression(now);

        // 8. 更新左右爪精准伸爪定位与按压弹性
        double pawGlide = Math.Min(1.0, dt * 36.0);
        _leftPawCurX += (_leftPawTargetX - _leftPawCurX) * pawGlide;
        _leftPawCurY += (_leftPawTargetY - _leftPawCurY) * pawGlide;
        _rightPawCurX += (_rightPawTargetX - _rightPawCurX) * pawGlide;
        _rightPawCurY += (_rightPawTargetY - _rightPawCurY) * pawGlide;

        bool leftDown = IsLeftPawDown(now);
        bool rightDown = IsRightPawDown(now);
        double leftShoulderX = LeftShoulderBaseX + bodyLeanX * 0.85;
        double leftShoulderY = LeftShoulderBaseY + bodyOffsetY * 0.45;
        double rightShoulderX = RightShoulderBaseX + bodyLeanX * 0.85;
        double rightShoulderY = RightShoulderBaseY + bodyOffsetY * 0.45;

        // 8B. 更新键鼠联动迷你鼠标与连击状态机
        bool mouseAnimating = UpdateMiniMouseVisual(dt);
        _comboTracker.Update(now);
        bool comboAnimating = UpdateComboHud(now, dt);

        if (_isLayeredSkinMode && _layeredSkinRig != null)
        {
            UpdateLayeredSkinFrame(dt, now, breathWave);
            LeftTapSpark.Opacity = leftDown ? Math.Clamp(_leftImpact * 0.92, 0, 0.9) : 0;
            RightTapSpark.Opacity = rightDown ? Math.Clamp(_rightImpact * 0.92, 0, 0.9) : 0;
        }
        else
        {
            BodyBreathScale.ScaleX = 1.0 + breathWave * 0.008 * breathAmp + _bodyBounce * 0.015;
            BodyBreathScale.ScaleY = 1.0 - breathWave * 0.012 * breathAmp - _bodyBounce * 0.020;
            BodyOffsetTransform.X = bodyLeanX;
            BodyOffsetTransform.Y = bodyOffsetY;
            if (Math.Abs(BodyTiltRotate.Angle - bodyTiltDeg) > 0.002)
                BodyTiltRotate.Angle = bodyTiltDeg;

            double targetEyeX = _gazeCurX * 2.2;
            double targetEyeY = _gazeCurY * 1.5;
            if (Math.Abs(EyeLookOffset.X - targetEyeX) > 0.002)
                EyeLookOffset.X = targetEyeX;
            if (Math.Abs(EyeLookOffset.Y - targetEyeY) > 0.002)
                EyeLookOffset.Y = targetEyeY;

            double targetLeftEar = -earWave * 5.2 - _sleepBlend * 4.5;
            double targetRightEar = earWave * 5.2 + _sleepBlend * 4.5;
            if (Math.Abs(LeftEarRotate.Angle - targetLeftEar) > 0.002)
                LeftEarRotate.Angle = targetLeftEar;
            if (Math.Abs(RightEarRotate.Angle - targetRightEar) > 0.002)
                RightEarRotate.Angle = targetRightEar;

            Apply2DFaceExpression(sleepingEyes, happyEyes, blinkScaleY, excitedMouth);

            UpdatePawVisual(
                isLeft: true,
                isDown: leftDown,
                impact: _leftImpact,
                hop: _leftHop,
                shoulderX: leftShoulderX,
                shoulderY: leftShoulderY,
                curX: _leftPawCurX,
                curY: _leftPawCurY,
                upNode: LeftPawUp,
                upOffset: LeftPawUpOffset,
                reachNode: LeftPawReach,
                sleepNode: LeftPawSleep,
                sleepOffset: LeftPawSleepOffset,
                armRibbon: _leftArmRibbon,
                tipFurScale: LeftPawTipFurScale,
                tipFurRotate: LeftPawTipFurRotate,
                tipFurTranslate: LeftPawTipFurTranslate,
                spark: LeftTapSpark,
                breathWave: breathWave);

            UpdatePawVisual(
                isLeft: false,
                isDown: rightDown,
                impact: _rightImpact,
                hop: _rightHop,
                shoulderX: rightShoulderX,
                shoulderY: rightShoulderY,
                curX: _rightPawCurX,
                curY: _rightPawCurY,
                upNode: RightPawUp,
                upOffset: RightPawUpOffset,
                reachNode: RightPawReach,
                sleepNode: RightPawSleep,
                sleepOffset: RightPawSleepOffset,
                armRibbon: _rightArmRibbon,
                tipFurScale: RightPawTipFurScale,
                tipFurRotate: RightPawTipFurRotate,
                tipFurTranslate: RightPawTipFurTranslate,
                spark: RightTapSpark,
                breathWave: breathWave);
        }

        // 9. 84 颗实体机械键帽逐键下压与冰蓝背光衰减（仅写入处于活跃/过渡态的键，零多余脏区）
        bool anyKeyAnimating = UpdateMechanicalKeycaps(now, dt);

        // 10. 睡眠 zZz 漂浮
        UpdateSleepZzz(now);

        // 11. 自适应降频：活跃动画与拖拽结束后解绑 VSync 回调，静息态低功耗运行
        bool needsHighRefresh =
            _isDragging ||
            (now - _lastActivityMs) < ActiveHighRefreshTailMs ||
            _leftHeldKeys.Count > 0 ||
            _rightHeldKeys.Count > 0 ||
            now < _leftMinHoldUntilMs ||
            now < _rightMinHoldUntilMs ||
            now < _happyUntilMs ||
            (now - _blinkStartMs) < 160.0 ||
            anyKeyAnimating ||
            mouseAnimating ||
            comboAnimating ||
            (_isLayeredSkinMode && (_ikLeftHand.IsTyping(now) || _ikRightHand.IsTyping(now) || _comboTracker.ActiveReaction != null || (now - _lastMouseActivityMs) < 1200.0)) ||
            Math.Abs(_gazeCurX) > 0.01 ||
            Math.Abs(_gazeCurY) > 0.01 ||
            _bodyBounce > 0.015 ||
            (_sleepBlend > 0.01 && _sleepBlend < 0.99);

        SyncRenderMode(LimitPetRendering ? HasRecentInput(now) : _isHighRefreshAttached && needsHighRefresh);
    }

    private bool UpdateMiniMouseVisual(double dt)
    {
        if (!_settings.ShowMouseCompanion)
            return false;

        double lerp = Math.Min(1.0, dt * 22.0);
        _mouseCurX += (_mouseTargetX - _mouseCurX) * lerp;
        _mouseCurY += (_mouseTargetY - _mouseCurY) * lerp;
        _mouseTiltCurDeg += (_mouseTiltTargetDeg - _mouseTiltCurDeg) * lerp;

        MiniMouseOffset.X = _mouseCurX;
        MiniMouseOffset.Y = _mouseCurY;
        MiniMouseTilt.Angle = _mouseTiltCurDeg;

        double glowDecay = Math.Exp(-dt * 12.0);
        _mouseLeftGlow = _mouseLeftDown ? 0.85 : (_mouseLeftGlow > 0.01 ? _mouseLeftGlow * glowDecay : 0.0);
        _mouseRightGlow = _mouseRightDown ? 0.85 : (_mouseRightGlow > 0.01 ? _mouseRightGlow * glowDecay : 0.0);
        _mouseWheelImpulse = Math.Abs(_mouseWheelImpulse) > 0.015 ? _mouseWheelImpulse * Math.Exp(-dt * 14.0) : 0.0;

        MouseLeftBtnGlow.Opacity = _mouseLeftGlow;
        MouseRightBtnGlow.Opacity = _mouseRightGlow;
        MouseWheelOffset.Y = -_mouseWheelImpulse * 2.1;

        return _mouseLeftDown ||
               _mouseRightDown ||
               _mouseLeftGlow > 0.01 ||
               _mouseRightGlow > 0.01 ||
               Math.Abs(_mouseWheelImpulse) > 0.015 ||
               Math.Abs(_mouseTargetX - _mouseCurX) > 0.15 ||
               Math.Abs(_mouseTargetY - _mouseCurY) > 0.15;
    }

    private bool UpdateComboHud(double now, double dt)
    {
        if (!_settings.ShowComboBadge || !_comboTracker.IsVisible(now))
        {
            if (ComboHudBadge.Visibility != Visibility.Collapsed)
            {
                ComboHudBadge.Visibility = Visibility.Collapsed;
                ComboHudBadge.Opacity = 0;
            }
            return false;
        }

        var reaction = _comboTracker.ActiveReaction;
        int count = _comboTracker.DisplayCount;
        string title = string.IsNullOrEmpty(reaction?.Title) ? "COMBO" : reaction.Title;

        if (count != _lastShownComboCount)
        {
            _lastShownComboCount = count;
            string countLabel = count > 0 ? $"×{count}" : string.Empty;
            Visibility countVis = count > 0 ? Visibility.Visible : Visibility.Collapsed;
            ComboCountText.Text = countLabel;
            ComboCountOutline1.Text = countLabel;
            ComboCountOutline2.Text = countLabel;
            ComboCountOutline3.Text = countLabel;
            ComboCountOutline4.Text = countLabel;
            ComboCountText.Visibility = countVis;
            ComboCountOutline1.Visibility = countVis;
            ComboCountOutline2.Visibility = countVis;
            ComboCountOutline3.Visibility = countVis;
            ComboCountOutline4.Visibility = countVis;
        }

        if (!string.Equals(title, _lastShownComboTitle, StringComparison.Ordinal))
        {
            _lastShownComboTitle = title;
            ComboTitleText.Text = title;
            ComboTitleOutline1.Text = title;
            ComboTitleOutline2.Text = title;
            ComboTitleOutline3.Text = title;
            if (!string.Equals(title, "COMBO", StringComparison.Ordinal))
            {
                _comboPopIntensity = 1.0;
            }
        }

        _comboPopIntensity = _comboPopIntensity > 0.01 ? _comboPopIntensity * Math.Exp(-dt * 16.0) : 0.0;
        double scale = 1.0 + _comboPopIntensity * 0.14;
        ComboBadgeScale.ScaleX = scale;
        ComboBadgeScale.ScaleY = scale;

        double fade = _comboTracker.Count > 0 || reaction != null
            ? 1.0
            : Math.Clamp((_comboTracker.ComboDisplayUntilMs - now) / 450.0, 0.0, 1.0);

        ComboHudBadge.Opacity = fade;
        if (ComboHudBadge.Visibility != Visibility.Visible)
        {
            ComboHudBadge.Visibility = Visibility.Visible;
        }

        return _comboPopIntensity > 0.01 || fade < 0.99 || _comboTracker.Count > 0 || reaction != null;
    }

    private void UpdateLayeredSkinFrame(double dt, double now, double breathWave)
    {
        if (_layeredSkinRig == null)
            return;

        double centerX = CurrentCharacterCenterX;
        bool hasMouseWing = _settings.ShowMouseCompanion;
        var reaction = _comboTracker.ActiveReaction;

        // 1. 仲裁左手模式：×60 棒棒糖举手 > 打字优先 > 睡眠 > 握鼠联动 > 键盘自然搭放待机
        PetPoint2D leftIdlePos = new(centerX - 58.0, 190.0 + breathWave * 1.1);
        PetPoint2D leftSleepPos = new(centerX - 56.0, 184.0 + breathWave * 0.6);
        PetPoint2D leftCheerPos = new(
            centerX - 74.0 + Math.Sin(now * 0.011) * 5.0,
            108.0 + Math.Cos(now * 0.011) * 4.0);
        PetPoint2D mouseGripPos = new(_mouseCurX + 1.0, _mouseCurY - 4.0);

        bool mouseActiveRecently = hasMouseWing && (_mouseLeftDown || _mouseRightDown || (now - _lastMouseActivityMs) < 4200.0);
        double reactionAgeMs = reaction != null ? Math.Max(0.0, now - reaction.StartedAtMs) : double.MaxValue;
        bool forceLeftCheer = reaction != null && reaction.Level >= 60 && reactionAgeMs < 1400.0;
        bool leftCheerActive = reaction != null && reaction.Level >= 60 && !_ikLeftHand.IsTyping(now) && (now - _lastMouseActivityMs) > 450.0;

        PetHandMode leftDesiredMode;
        PetPoint2D leftDesiredPos;
        if (forceLeftCheer)
        {
            leftDesiredMode = PetHandMode.Cheer;
            leftDesiredPos = leftCheerPos;
        }
        else if (_ikLeftHand.IsTyping(now))
        {
            leftDesiredMode = PetHandMode.Key;
            leftDesiredPos = _ikLeftHand.Target;
        }
        else if (_sleepBlend > 0.55)
        {
            leftDesiredMode = PetHandMode.Sleep;
            leftDesiredPos = leftSleepPos;
        }
        else if (leftCheerActive)
        {
            leftDesiredMode = PetHandMode.Cheer;
            leftDesiredPos = leftCheerPos;
        }
        else if (mouseActiveRecently)
        {
            leftDesiredMode = PetHandMode.Mouse;
            leftDesiredPos = mouseGripPos;
        }
        else
        {
            leftDesiredMode = PetHandMode.Idle;
            leftDesiredPos = leftIdlePos;
        }

        // 2. 仲裁右手模式：×100 短暂举手庆祝 > 打字优先 > 睡眠 > 键盘自然搭放待机
        PetPoint2D rightIdlePos = new(centerX + 54.0, 194.0 + breathWave * 1.1);
        PetPoint2D rightSleepPos = new(centerX + 54.0, 188.0 + breathWave * 0.6);
        PetPoint2D rightCheerPos = new(
            centerX + 74.0 - Math.Sin(now * 0.011) * 5.0,
            108.0 + Math.Cos(now * 0.011) * 4.0);
        bool forceRightCheer = reaction != null && reaction.Level >= 100 && reactionAgeMs < 1100.0;
        bool rightCheerActive = reaction != null && reaction.Level >= 100 && !_ikRightHand.IsTyping(now);

        PetHandMode rightDesiredMode;
        PetPoint2D rightDesiredPos;
        if (forceRightCheer)
        {
            rightDesiredMode = PetHandMode.Cheer;
            rightDesiredPos = rightCheerPos;
        }
        else if (_ikRightHand.IsTyping(now))
        {
            rightDesiredMode = PetHandMode.Key;
            rightDesiredPos = _ikRightHand.Target;
        }
        else if (_sleepBlend > 0.55)
        {
            rightDesiredMode = PetHandMode.Sleep;
            rightDesiredPos = rightSleepPos;
        }
        else if (rightCheerActive)
        {
            rightDesiredMode = PetHandMode.Cheer;
            rightDesiredPos = rightCheerPos;
        }
        else
        {
            rightDesiredMode = PetHandMode.Idle;
            rightDesiredPos = rightIdlePos;
        }

        _ikLeftHand.Update(dt, now, leftDesiredPos, leftDesiredMode);
        _ikRightHand.Update(dt, now, rightDesiredPos, rightDesiredMode);

        // 敲键落点触发身体弹性微震冲量
        if (_ikLeftHand.ContactSerial != _lastLeftContactSerial)
        {
            _lastLeftContactSerial = _ikLeftHand.ContactSerial;
            _layeredSkinRig.TriggerBodyHitImpulse();
        }
        if (_ikRightHand.ContactSerial != _lastRightContactSerial)
        {
            _lastRightContactSerial = _ikRightHand.ContactSerial;
            _layeredSkinRig.TriggerBodyHitImpulse();
        }

        PetSkinMood mood = reaction?.Mood ?? (now < _happyUntilMs ? PetSkinMood.Smirk : PetSkinMood.Idle);
        _layeredSkinRig.UpdateFrame(
            dt,
            now,
            breathWave,
            _sleepBlend,
            mood,
            reaction,
            _ikLeftHand,
            _ikRightHand,
            _mouseLeftDown,
            _mouseRightDown);
    }

    private void VerifyLongHeldKeys(double now)
    {
        var keys = PetKeyboardLayout.Keys;
        bool leftChanged = false;
        bool rightChanged = false;

        for (int i = 0; i < keys.Count; i++)
        {
            if (_keyPressedCounts[i] <= 0) continue;
            if (now - _keyLastPressMs[i] < StuckKeyVerifyMs) continue;

            if (IsSpecStillPhysicallyPressed(keys[i]))
            {
                _keyLastPressMs[i] = now;
            }
            else
            {
                _keyPressedCounts[i] = 0;
                _keyDirty[i] = true;
                if (_leftHeldKeys.Remove(i)) leftChanged = true;
                if (_rightHeldKeys.Remove(i)) rightChanged = true;
                _ikLeftHand.OnKeyUp(i);
                _ikRightHand.OnKeyUp(i);
            }
        }

        if (leftChanged && _leftHeldKeys.Count > 0)
        {
            var next = ComputePawTarget(_leftHeldKeys[^1], PetPawSide.Left);
            _leftPawTargetX = next.TipX;
            _leftPawTargetY = next.TipY;
        }

        if (rightChanged && _rightHeldKeys.Count > 0)
        {
            var next = ComputePawTarget(_rightHeldKeys[^1], PetPawSide.Right);
            _rightPawTargetX = next.TipX;
            _rightPawTargetY = next.TipY;
        }
    }

    private static bool IsSpecStillPhysicallyPressed(in PetKeySpec spec)
    {
        if (spec.AsyncVKey != 0 && Win32Interop.IsVirtualKeyPressed(spec.AsyncVKey))
            return true;

        return spec.Id switch
        {
            PetKeyId.Menu => Win32Interop.IsVirtualKeyPressed(VK_RWIN),
            PetKeyId.D0 => Win32Interop.IsVirtualKeyPressed(VK_NUMPAD0),
            PetKeyId.D1 => Win32Interop.IsVirtualKeyPressed(VK_NUMPAD0 + 1),
            PetKeyId.D2 => Win32Interop.IsVirtualKeyPressed(VK_NUMPAD0 + 2),
            PetKeyId.D3 => Win32Interop.IsVirtualKeyPressed(VK_NUMPAD0 + 3),
            PetKeyId.D4 => Win32Interop.IsVirtualKeyPressed(VK_NUMPAD0 + 4),
            PetKeyId.D5 => Win32Interop.IsVirtualKeyPressed(VK_NUMPAD0 + 5),
            PetKeyId.D6 => Win32Interop.IsVirtualKeyPressed(VK_NUMPAD0 + 6),
            PetKeyId.D7 => Win32Interop.IsVirtualKeyPressed(VK_NUMPAD0 + 7),
            PetKeyId.D8 => Win32Interop.IsVirtualKeyPressed(VK_NUMPAD0 + 8) || Win32Interop.IsVirtualKeyPressed(VK_MULTIPLY),
            PetKeyId.D9 => Win32Interop.IsVirtualKeyPressed(VK_NUMPAD0 + 9),
            PetKeyId.Equal => Win32Interop.IsVirtualKeyPressed(VK_ADD),
            PetKeyId.Minus => Win32Interop.IsVirtualKeyPressed(VK_SUBTRACT),
            PetKeyId.Period => Win32Interop.IsVirtualKeyPressed(VK_DECIMAL),
            PetKeyId.Slash => Win32Interop.IsVirtualKeyPressed(VK_DIVIDE),
            _ => false
        };
    }

    private bool UpdateMechanicalKeycaps(double now, double dt)
    {
        bool anyAnimating = false;
        double glowDecay = Math.Exp(-dt * 11.5);
        double depthDecay = Math.Exp(-dt * 20.0);

        for (int i = 0; i < _keyGlow.Length; i++)
        {
            if (!_keyDirty[i]) continue;

            bool isHeld = _keyPressedCounts[i] > 0 || now < _keyMinHoldUntilMs[i];
            if (isHeld)
            {
                _keyGlow[i] = 1.0;
                _keyDepth[i] = 1.0;
                _keyFaceBrushes[i].Color = ActiveKeyFace;
                _keyBorderBrushes[i].Color = ActiveKeyBorder;
                _keyLegendBrushes[i].Color = ActiveKeyLegend;
                _keyOffsets[i].Y = KeyTravelPx;
                anyAnimating = true;
                continue;
            }

            double g = _keyGlow[i] * glowDecay;
            double d = _keyDepth[i] * depthDecay;

            if (g > 0.008 || d > 0.008)
            {
                _keyGlow[i] = g;
                _keyDepth[i] = d;
                _keyFaceBrushes[i].Color = LerpColor(_keyBaseFaceColors[i], ActiveKeyFace, g);
                _keyBorderBrushes[i].Color = LerpColor(_keyBaseBorderColors[i], ActiveKeyBorder, g);
                _keyLegendBrushes[i].Color = LerpColor(_keyBaseLegendColors[i], ActiveKeyLegend, g);
                _keyOffsets[i].Y = d * KeyTravelPx;
                anyAnimating = true;
            }
            else
            {
                _keyGlow[i] = 0.0;
                _keyDepth[i] = 0.0;
                _keyFaceBrushes[i].Color = _keyBaseFaceColors[i];
                _keyBorderBrushes[i].Color = _keyBaseBorderColors[i];
                _keyLegendBrushes[i].Color = _keyBaseLegendColors[i];
                _keyOffsets[i].Y = 0.0;
                _keyDirty[i] = false;
            }
        }

        return anyAnimating;
    }

    private (bool SleepingEyes, bool HappyEyes, double BlinkScaleY, bool ExcitedMouth) EvaluateFaceExpression(double now)
    {
        bool sleepingEyes = _sleepBlend > 0.55;
        bool happyEyes = !sleepingEyes && now < _happyUntilMs;
        double blinkScaleY = 1.0;

        // 自然随机眨眼（仅清醒时）
        if (!sleepingEyes && !happyEyes)
        {
            if (now >= _nextBlinkMs)
            {
                _blinkStartMs = now;
                _nextBlinkMs = now + 2600 + _rng.Next(0, 3800);
                AttachHighRefresh();
            }

            double blinkAge = now - _blinkStartMs;
            if (blinkAge >= 0 && blinkAge < 140.0)
            {
                double phase = blinkAge / 140.0;
                double closeness = phase < 0.5 ? phase * 2.0 : (1.0 - phase) * 2.0;
                blinkScaleY = Math.Max(0.08, 1.0 - closeness * 0.92);
            }
        }

        // 快速连打或双击互动时切换开心小张嘴
        bool excited = !sleepingEyes && (_recentKeyTimesMs.Count >= 5 || now < _happyUntilMs);
        return (sleepingEyes, happyEyes, blinkScaleY, excited);
    }

    private void Apply2DFaceExpression(bool sleepingEyes, bool happyEyes, double blinkScaleY, bool excitedMouth)
    {
        SleepingEyesGroup.Visibility = sleepingEyes ? Visibility.Visible : Visibility.Collapsed;
        HappyEyesGroup.Visibility = happyEyes ? Visibility.Visible : Visibility.Collapsed;
        AwakeEyesGroup.Visibility = (!sleepingEyes && !happyEyes) ? Visibility.Visible : Visibility.Collapsed;

        if (!sleepingEyes && !happyEyes)
        {
            EyeBlinkScale.ScaleY = blinkScaleY;
        }

        ExcitedMouthGroup.Visibility = excitedMouth ? Visibility.Visible : Visibility.Collapsed;
        NormalMouth.Visibility = excitedMouth ? Visibility.Collapsed : Visibility.Visible;
        PuppyTonguePath.Visibility = (_hasPuppyTongue && !excitedMouth) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdatePawVisual(
        bool isLeft,
        bool isDown,
        double impact,
        double hop,
        double shoulderX,
        double shoulderY,
        double curX,
        double curY,
        UIElement upNode,
        TranslateTransform upOffset,
        UIElement reachNode,
        UIElement sleepNode,
        TranslateTransform sleepOffset,
        MutableArmRibbon armRibbon,
        ScaleTransform tipFurScale,
        RotateTransform tipFurRotate,
        TranslateTransform tipFurTranslate,
        Shape spark,
        double breathWave)
    {
        if (_sleepBlend > 0.55 && !isDown)
        {
            upNode.Visibility = Visibility.Collapsed;
            reachNode.Visibility = Visibility.Collapsed;
            sleepNode.Visibility = Visibility.Visible;
            sleepOffset.Y = breathWave * 0.6;
            spark.Opacity = 0;
            return;
        }

        sleepNode.Visibility = Visibility.Collapsed;

        if (isDown)
        {
            upNode.Visibility = Visibility.Collapsed;
            reachNode.Visibility = Visibility.Visible;

            // 同侧快速连打时产生轻快小弹跳，触键瞬间爪尖微压扁
            double tipX = curX;
            double tipY = curY - hop * 5.0 + impact * 1.4;

            double dx = tipX - shoulderX;
            double dy = tipY - shoulderY;
            double dist = Math.Sqrt(dx * dx + dy * dy);
            double outwardSign = isLeft ? -1.0 : 1.0;
            double bendScale = Math.Clamp(dist / 65.0, 0.35, 1.15);

            double ctrlX = (shoulderX + tipX) * 0.5 + outwardSign * 9.5 * bendScale;
            double ctrlY = (shoulderY + tipY) * 0.5 - 6.0 * bendScale;

            double rPaw = 6.2 + impact * 0.55;
            double leanShift = BodyOffsetTransform.X * 0.85;
            armRibbon.Update(
                shoulderX, shoulderY,
                ctrlX, ctrlY,
                tipX, tipY,
                rShoulder: 8.2,
                rMid: 6.0,
                rPaw: rPaw,
                torsoMinX: 80.5 + leanShift,
                torsoMaxX: 199.5 + leanShift,
                deskTopY: 98.2);

            double tangentX = tipX - ctrlX;
            double tangentY = tipY - ctrlY;
            double angleDeg = Math.Atan2(tangentY, tangentX) * (180.0 / Math.PI);

            tipFurScale.ScaleX = 1.0 - impact * 0.06;
            tipFurScale.ScaleY = 1.0 + impact * 0.09;
            tipFurRotate.Angle = angleDeg;
            tipFurTranslate.X = tipX;
            tipFurTranslate.Y = tipY;

            spark.Opacity = Math.Clamp(impact * 0.92, 0, 0.9);
        }
        else
        {
            reachNode.Visibility = Visibility.Collapsed;
            upNode.Visibility = Visibility.Visible;
            upOffset.Y = breathWave * 1.1;
            spark.Opacity = 0;
        }
    }

    private void UpdateSleepZzz(double now)
    {
        if (_sleepBlend < 0.25)
        {
            SleepZzzGroup.Visibility = Visibility.Collapsed;
            return;
        }

        SleepZzzGroup.Visibility = Visibility.Visible;
        double baseOpacity = Math.Clamp((_sleepBlend - 0.25) / 0.75, 0, 1);
        double t = now / 2400.0;

        AnimateSingleZ(SleepZ1, SleepZ1Offset, (t + 0.00) % 1.0, baseOpacity);
        AnimateSingleZ(SleepZ2, SleepZ2Offset, (t + 0.33) % 1.0, baseOpacity);
        AnimateSingleZ(SleepZ3, SleepZ3Offset, (t + 0.66) % 1.0, baseOpacity);
    }

    private static void AnimateSingleZ(TextBlock label, TranslateTransform offset, double phase, double masterAlpha)
    {
        double alpha = phase < 0.25
            ? phase / 0.25
            : (phase > 0.72 ? (1.0 - phase) / 0.28 : 1.0);
        label.Opacity = Math.Clamp(alpha * masterAlpha * 0.92, 0, 1);
        offset.Y = -phase * 14.0;
        offset.X = Math.Sin(phase * Math.PI * 2.0) * 3.0;
    }

    private static Color LerpColor(Color from, Color to, double t)
    {
        t = Math.Clamp(t, 0, 1);
        return Color.FromRgb(
            (byte)(from.R + (to.R - from.R) * t),
            (byte)(from.G + (to.G - from.G) * t),
            (byte)(from.B + (to.B - from.B) * t));
    }

    #region 鼠标交互（拖拽、双击撸猫、滚轮缩放、右键菜单）

    private void OnPetMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_settings.ClickThrough || _hwnd == IntPtr.Zero) return;

        if (!Win32Interop.GetWindowRect(_hwnd, out _dragStartWindowRectPx))
            return;

        _isDragging = true;
        _dragMoved = false;
        _hasPendingDragMove = false;
        _dragVirtualScreenPx = Win32Interop.GetVirtualScreenPhysicalRect();
        _dragWidthPx = Math.Max(1, _dragStartWindowRectPx.Right - _dragStartWindowRectPx.Left);
        _dragHeightPx = Math.Max(1, _dragStartWindowRectPx.Bottom - _dragStartWindowRectPx.Top);
        _lastDragCommittedX = _dragStartWindowRectPx.Left;
        _lastDragCommittedY = _dragStartWindowRectPx.Top;
        Win32Interop.GetCursorPos(out _dragStartCursorPx);
        _lastDragCursorPx = _dragStartCursorPx;
        CaptureMouse();
        WakeForInput(immediateFrame: false);
        e.Handled = true;
    }

    private void OnPetMouseMove(object sender, MouseEventArgs e)
    {
        if (!_isDragging)
        {
            if (LimitPetRendering) WakeForInput();
            return;
        }

        if (e.LeftButton != MouseButtonState.Pressed)
        {
            FinishDrag(persistIfMoved: true);
            return;
        }

        // 将 500–1000Hz 高回报率鼠标事件合并到 VSync 垂直同步帧提交，零撕裂且不压垮透明分层窗口
        _hasPendingDragMove = true;
    }

    private void StepDragMove(bool forceFlush = false)
    {
        if (!_isDragging || _hwnd == IntPtr.Zero) return;

        if (!Win32Interop.GetCursorPos(out var curPx)) return;
        bool cursorChanged = curPx.X != _lastDragCursorPx.X || curPx.Y != _lastDragCursorPx.Y;
        if (!forceFlush && !_hasPendingDragMove && !cursorChanged) return;

        _hasPendingDragMove = false;
        _lastDragCursorPx = curPx;

        int dxPx = curPx.X - _dragStartCursorPx.X;
        int dyPx = curPx.Y - _dragStartCursorPx.Y;

        if (!_dragMoved && Math.Abs(dxPx) + Math.Abs(dyPx) < 4)
            return;

        _dragMoved = true;

        var (clampedX, clampedY) = ClampPhysicalPosition(
            _dragStartWindowRectPx.Left + dxPx,
            _dragStartWindowRectPx.Top + dyPx,
            _dragWidthPx,
            _dragHeightPx,
            _dragVirtualScreenPx);

        if (clampedX != _lastDragCommittedX || clampedY != _lastDragCommittedY)
        {
            _lastDragCommittedX = clampedX;
            _lastDragCommittedY = clampedY;
            Win32Interop.MoveWindowAtomic(_hwnd, clampedX, clampedY);
        }
    }

    private void OnPetMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDragging) return;

        StepDragMove(forceFlush: true);
        bool wasMoved = _dragMoved;
        FinishDrag(persistIfMoved: true);

        if (!wasMoved)
        {
            double now = _clock.Elapsed.TotalMilliseconds;
            if (now - _lastLeftClickMs <= Win32Interop.GetDoubleClickTime())
            {
                _lastLeftClickMs = -10000;
                TriggerFriendlyWave();
            }
            else
            {
                _lastLeftClickMs = now;
                if (_isSleeping)
                {
                    TriggerFriendlyWave();
                }
            }
        }

        e.Handled = true;
    }

    private void OnPetLostMouseCapture(object sender, MouseEventArgs e)
    {
        if (_isDragging)
        {
            FinishDrag(persistIfMoved: true);
        }
    }

    private void FinishDrag(bool persistIfMoved)
    {
        StepDragMove(forceFlush: true);
        bool moved = _dragMoved;
        _isDragging = false;
        _dragMoved = false;
        _hasPendingDragMove = false;

        if (IsMouseCaptured)
        {
            ReleaseMouseCapture();
        }

        if (persistIfMoved && moved)
        {
            _settings.Left = Math.Round(Left);
            _settings.Top = Math.Round(Top);
            _onSettingsMutated();
        }
    }

    private void OnPetMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (_settings.ClickThrough) return;
        if (LimitPetRendering) WakeForInput();

        double delta = e.Delta > 0 ? 0.1 : -0.1;
        double nextScale = Math.Round(Math.Clamp(_settings.Scale + delta, PetSettings.MinScale, PetSettings.MaxScale), 2);
        if (Math.Abs(nextScale - _settings.Scale) < 0.001) return;

        ApplyScaleCenteredAtomic(nextScale);
        e.Handled = true;
    }

    /// <summary>
    /// 以小猫中心为锚点单次原子更新尺寸与坐标，消除滚轮缩放时 Left/Top/Width/Height 分次写入引发的视觉抖动。
    /// </summary>
    private void ApplyScaleCenteredAtomic(double nextScale)
    {
        _settings.Scale = nextScale;
        double newWDip = Math.Round(CurrentCanvasWidth * nextScale);
        double newHDip = Math.Round(CurrentCanvasHeight * nextScale);

        if (_hwnd != IntPtr.Zero && Win32Interop.GetWindowRect(_hwnd, out var curPx))
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            double scaleX = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
            double scaleY = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;

            int newWPx = Math.Max(1, (int)Math.Round(newWDip * scaleX));
            int newHPx = Math.Max(1, (int)Math.Round(newHDip * scaleY));
            int centerX = (curPx.Left + curPx.Right) / 2;
            int centerY = (curPx.Top + curPx.Bottom) / 2;

            var (clampedX, clampedY) = ClampPhysicalPosition(
                centerX - newWPx / 2,
                centerY - newHPx / 2,
                newWPx,
                newHPx);

            Win32Interop.ApplyWindowBoundsAtomic(_hwnd, clampedX, clampedY, newWPx, newHPx);
        }
        else
        {
            double oldW = Width;
            double oldH = Height;
            Left = Math.Round(Left + (oldW - newWDip) * 0.5);
            Top = Math.Round(Top + (oldH - newHDip) * 0.5);
            Width = newWDip;
            Height = newHDip;
            ClampPositionIntoVirtualScreen();
        }

        _settings.Left = Math.Round(Left);
        _settings.Top = Math.Round(Top);
        _onSettingsMutated();
    }

    private void OnPetMouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_settings.ClickThrough) return;
        if (LimitPetRendering) WakeForInput();

        if (_hwnd != IntPtr.Zero)
        {
            Win32Interop.SetForegroundWindow(_hwnd);
        }

        var menu = BuildContextMenu();
        menu.PlacementTarget = this;
        menu.IsOpen = true;
        e.Handled = true;
    }

    private ContextMenu BuildContextMenu()
    {
        var menu = new ContextMenu();

        // 1. 切换毛色 / 形象子菜单（按 4 款猫咪 → 元气柴犬 → 奶油小狗 → 分层皮肤排序）
        var coatMenu = new MenuItem { Header = "切换形象 / 毛色" };
        PetCoat[] orderedCoats =
        [
            PetCoat.White,
            PetCoat.Orange,
            PetCoat.Black,
            PetCoat.Blue,
            PetCoat.Shiba,
            PetCoat.CreamPuppy,
            PetCoat.CustomSkin
        ];
        foreach (PetCoat coat in orderedCoats)
        {
            var item = new MenuItem
            {
                Header = PetPalette.GetDisplayName(coat),
                IsCheckable = true,
                IsChecked = _settings.Coat == coat
            };
            var captured = coat;
            item.Click += (_, _) =>
            {
                _settings.Coat = captured;
                ApplySettings();
                _onSettingsMutated();
            };
            coatMenu.Items.Add(item);
        }
        menu.Items.Add(coatMenu);

        // 1B. 本地分层皮肤包快捷菜单（扫描 %AppData%\DeskCorral\pet-skins\）
        var skinMenu = new MenuItem { Header = "分层皮肤包 (PNG)" };
        var skins = PetSkinPackService.DiscoverSkins();
        if (skins.Count == 0)
        {
            skinMenu.Items.Add(new MenuItem { Header = "（暂无皮肤包，点击下方导入）", IsEnabled = false });
        }
        else
        {
            foreach (var skin in skins)
            {
                var skinItem = new MenuItem
                {
                    Header = skin.DisplayName,
                    IsCheckable = true,
                    IsChecked = _settings.Coat == PetCoat.CustomSkin &&
                                string.Equals(_layeredSkinRig?.LoadedSkinId ?? _settings.CustomSkinId, skin.Id, StringComparison.OrdinalIgnoreCase)
                };
                string capturedId = skin.Id;
                skinItem.Click += (_, _) =>
                {
                    _settings.CustomSkinId = capturedId;
                    _settings.Coat = PetCoat.CustomSkin;
                    ApplySettings();
                    _onSettingsMutated();
                };
                skinMenu.Items.Add(skinItem);
            }
        }
        skinMenu.Items.Add(new Separator());

        var importSkinItem = new MenuItem { Header = "导入皮肤文件夹..." };
        importSkinItem.Click += (_, _) => ImportSkinFolderInteractive();
        skinMenu.Items.Add(importSkinItem);

        var openSkinDirItem = new MenuItem { Header = "打开皮肤目录" };
        openSkinDirItem.Click += (_, _) => OpenSkinsDirectoryInExplorer();
        skinMenu.Items.Add(openSkinDirItem);
        menu.Items.Add(skinMenu);

        // 1C. 键鼠联动与连击徽章快捷开关
        var mouseCompanionItem = new MenuItem
        {
            Header = "显示键鼠联动迷你鼠标",
            IsCheckable = true,
            IsChecked = _settings.ShowMouseCompanion
        };
        mouseCompanionItem.Click += (_, _) =>
        {
            _settings.ShowMouseCompanion = !_settings.ShowMouseCompanion;
            ApplySettings();
            _onSettingsMutated();
        };
        menu.Items.Add(mouseCompanionItem);

        var comboBadgeItem = new MenuItem
        {
            Header = "显示打字连击徽章",
            IsCheckable = true,
            IsChecked = _settings.ShowComboBadge
        };
        comboBadgeItem.Click += (_, _) =>
        {
            _settings.ShowComboBadge = !_settings.ShowComboBadge;
            ApplySettings();
            _onSettingsMutated();
        };
        menu.Items.Add(comboBadgeItem);

        // 2. 尺寸预设子菜单
        var sizeMenu = new MenuItem { Header = "窗口大小" };
        (string Label, double Scale)[] presets =
        [
            ("小巧 (80%)", 0.8),
            ("标准 (100%)", 1.0),
            ("较大 (125%)", 1.25),
            ("超大 (150%)", 1.5)
        ];
        foreach (var (label, scale) in presets)
        {
            var item = new MenuItem
            {
                Header = label,
                IsCheckable = true,
                IsChecked = Math.Abs(_settings.Scale - scale) < 0.05
            };
            double capturedScale = scale;
            item.Click += (_, _) => ApplyScaleCenteredAtomic(capturedScale);
            sizeMenu.Items.Add(item);
        }
        menu.Items.Add(sizeMenu);

        menu.Items.Add(new Separator());

        // 3. 置顶 vs 贴桌面
        var topmostItem = new MenuItem
        {
            Header = "始终置顶悬浮",
            IsCheckable = true,
            IsChecked = _settings.AlwaysOnTop
        };
        topmostItem.Click += (_, _) =>
        {
            _settings.AlwaysOnTop = !_settings.AlwaysOnTop;
            ApplySettings();
            _onSettingsMutated();
        };
        menu.Items.Add(topmostItem);

        // 4. 鼠标穿透
        var clickThroughItem = new MenuItem
        {
            Header = "开启鼠标穿透（可在托盘关闭）",
            IsCheckable = true,
            IsChecked = _settings.ClickThrough
        };
        clickThroughItem.Click += (_, _) =>
        {
            _settings.ClickThrough = !_settings.ClickThrough;
            ApplySettings();
            _onSettingsMutated();
        };
        menu.Items.Add(clickThroughItem);

        menu.Items.Add(new Separator());

        var resetPosItem = new MenuItem { Header = "回到右下角默认位置" };
        resetPosItem.Click += (_, _) => ResetToDefaultPosition();
        menu.Items.Add(resetPosItem);

        var openSettingsItem = new MenuItem { Header = "桌面小猫设置..." };
        openSettingsItem.Click += (_, _) => _onOpenSettingsRequested();
        menu.Items.Add(openSettingsItem);

        menu.Items.Add(new Separator());

        var hideItem = new MenuItem { Header = "隐藏桌面小猫" };
        hideItem.Click += (_, _) => _onHideRequested();
        menu.Items.Add(hideItem);

        return menu;
    }

    public bool ImportSkinFolderInteractive()
    {
        var dialog = new OpenFolderDialog
        {
            Title = "选择包含 idle.png / left-arm.png / right-arm.png 的皮肤文件夹"
        };
        if (dialog.ShowDialog() != true || string.IsNullOrWhiteSpace(dialog.FolderName))
            return false;

        var (success, skinId, errorMessage) = PetSkinPackService.ImportSkinFolder(dialog.FolderName);
        if (!success || string.IsNullOrEmpty(skinId))
        {
            MessageBox.Show(errorMessage, "导入分层皮肤失败", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }

        _settings.CustomSkinId = skinId;
        _settings.Coat = PetCoat.CustomSkin;
        ApplySettings();
        _onSettingsMutated();
        return true;
    }

    public static void OpenSkinsDirectoryInExplorer()
    {
        string dir = PetSkinPackService.EnsureSkinsRootDirectory();
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
        }
        catch
        {
            // 忽略外部资源管理器拉起失败
        }
    }

    #endregion

    #region Win32 消息处理（防抢焦点、防 Win+D 最小化、贴桌面沉底）

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        switch (msg)
        {
            case WM_MOUSEACTIVATE:
                // 点击小猫不抢走前台编辑器/聊天窗口的输入焦点
                handled = true;
                return new IntPtr(MA_NOACTIVATE);

            case Win32Interop.WM_SYSCOMMAND:
                int cmd = wParam.ToInt32() & 0xFFF0;
                if (cmd is Win32Interop.SC_MINIMIZE or Win32Interop.SC_MAXIMIZE)
                {
                    handled = true;
                    return IntPtr.Zero;
                }
                break;

            case WM_POWERBROADCAST:
                int powerEvent = wParam.ToInt32();
                if (powerEvent == PBT_APMSUSPEND)
                {
                    SetAnimationPaused(true);
                }
                else if (powerEvent is PBT_APMRESUMESUSPEND or PBT_APMRESUMEAUTOMATIC)
                {
                    SetAnimationPaused(false);
                }
                break;

            case Win32Interop.WM_WINDOWPOSCHANGING:
                if (!_settings.AlwaysOnTop && !_allowRaiseAboveDesktop && lParam != IntPtr.Zero)
                {
                    var pos = Marshal.PtrToStructure<Win32Interop.WINDOWPOS>(lParam);
                    if ((pos.flags & Win32Interop.SWP_NOZORDER) == 0)
                    {
                        pos.hwndInsertAfter = Win32Interop.HWND_BOTTOM;
                        Marshal.StructureToPtr(pos, lParam, fDeleteOld: false);
                    }
                }
                break;
        }

        return IntPtr.Zero;
    }

    #endregion
}
