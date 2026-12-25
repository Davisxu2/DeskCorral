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
/// - 互动动画最高 60fps、清醒呼吸 12fps、熟睡 6fps、锁屏/挂起 0fps；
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
    private static readonly TimeSpan ActiveFrameInterval = TimeSpan.FromSeconds(1.0 / 60);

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
            Interval = RenderPerformancePolicy.PetTimerInterval(PetRenderMode.Awake12Fps)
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

        var interval = RenderPerformancePolicy.PetTimerInterval(mode);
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
}
