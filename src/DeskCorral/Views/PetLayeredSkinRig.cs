using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using System.Windows.Shapes;
using DeskCorral.Services;

namespace DeskCorral.Views;

/// <summary>
/// 本地分层 PNG 皮肤包的硬件加速渲染器：
/// - 底层：四态表情立绘（idle / smirk / cool / surprise）+ 临界阻尼弹簧位移/倾斜/弹跳；
/// - 前景层：正交相机 Viewport3D 单 MeshGeometry3D 连续骨骼蒙皮手臂（1 次 GPU 绘制零接缝、每帧零堆分配）；
/// - 演出层：×60 棒棒糖矢量道具 + ×100 金色星芒粒子爆发 + 未放皮肤包时的友好引导卡片。
/// </summary>
public sealed class PetLayeredSkinRig
{
    private const int SparkleCount = 12;

    private readonly Canvas _bodyHost;
    private readonly Viewport3D _armsViewport;
    private readonly Canvas _propsHost;

    private readonly Image _bodyImage;
    private readonly ScaleTransform _bodyBreathScale;
    private readonly RotateTransform _bodyTiltRotate;
    private readonly TranslateTransform _bodyOffsetTransform;
    private readonly Border _emptyHintCard;

    private readonly OrthographicCamera _orthoCamera;
    private readonly MeshGeometry3D _leftArmMesh;
    private readonly MeshGeometry3D _rightArmMesh;
    private readonly GeometryModel3D _leftArmModel;
    private readonly GeometryModel3D _rightArmModel;
    private readonly PetPoint2D[] _deformScratch = new PetPoint2D[PetIkMotionEngine.ArmVertexCount];

    private readonly Canvas _lollipopGroup;
    private readonly RotateTransform _lollipopRotate;
    private readonly TranslateTransform _lollipopTranslate;

    private readonly Path[] _sparkleNodes = new Path[SparkleCount];
    private readonly TranslateTransform[] _sparkleOffsets = new TranslateTransform[SparkleCount];
    private readonly ScaleTransform[] _sparkleScales = new ScaleTransform[SparkleCount];
    private readonly RotateTransform[] _sparkleRotates = new RotateTransform[SparkleCount];
    private readonly double[] _sparkleAngles = new double[SparkleCount];
    private readonly double[] _sparkleSpeeds = new double[SparkleCount];
    private double _lastSparkleBurstStartMs = -1e6;

    // 身体阻尼弹簧状态
    private double _bodyShift;
    private double _bodyShiftVel;
    private double _bodyTilt;
    private double _bodyTiltVel;
    private double _bodyBob;
    private double _bodyBobVel;

    private LoadedPetSkinPack? _skin;
    private PetSkinMood _currentMood = PetSkinMood.Idle;
    private double _canvasWidth = 280.0;
    private double _canvasHeight = 216.0;
    private double _bodyLeft;
    private double _bodyTop;
    private double _bodyRenderWidth = 176.0;
    private double _bodyRenderHeight = 132.0;

    public bool HasLoadedSkin => _skin != null;
    public string? LoadedSkinId => _skin?.Id;
    public string? LoadedSkinDisplayName => _skin?.DisplayName;

    public PetLayeredSkinRig(Canvas bodyHost, Viewport3D armsViewport, Canvas propsHost)
    {
        _bodyHost = bodyHost;
        _armsViewport = armsViewport;
        _propsHost = propsHost;

        // 1. 主体立绘 Image + 弹簧变换
        _bodyBreathScale = new ScaleTransform(1, 1);
        _bodyTiltRotate = new RotateTransform(0);
        _bodyOffsetTransform = new TranslateTransform(0, 0);
        var bodyTransforms = new TransformGroup();
        bodyTransforms.Children.Add(_bodyBreathScale);
        bodyTransforms.Children.Add(_bodyTiltRotate);
        bodyTransforms.Children.Add(_bodyOffsetTransform);

        _bodyImage = new Image
        {
            Stretch = Stretch.Uniform,
            IsHitTestVisible = false,
            RenderTransform = bodyTransforms
        };
        RenderOptions.SetBitmapScalingMode(_bodyImage, BitmapScalingMode.HighQuality);
        _bodyHost.Children.Add(_bodyImage);

        // 2. 未放皮肤时的 macOS 克制引导提示卡
        _emptyHintCard = BuildEmptyHintCard();
        _bodyHost.Children.Add(_emptyHintCard);

        // 3. GPU 硬件加速正交纹理网格手臂 Viewport3D（零接缝 + 100% 原始 PNG 色彩与透明通道）
        _orthoCamera = new OrthographicCamera(
            position: new Point3D(140, -108, 100),
            lookDirection: new Vector3D(0, 0, -1),
            upDirection: new Vector3D(0, 1, 0),
            width: 280);
        _armsViewport.Camera = _orthoCamera;

        _leftArmMesh = CreateArmGridMesh(zPlane: 0.2);
        _rightArmMesh = CreateArmGridMesh(zPlane: 0.5);

        _leftArmModel = new GeometryModel3D { Geometry = _leftArmMesh };
        _rightArmModel = new GeometryModel3D { Geometry = _rightArmMesh };

        var sceneGroup = new Model3DGroup();
        sceneGroup.Children.Add(new AmbientLight(Colors.White));
        sceneGroup.Children.Add(_leftArmModel);
        sceneGroup.Children.Add(_rightArmModel);

        _armsViewport.Children.Clear();
        _armsViewport.Children.Add(new ModelVisual3D { Content = sceneGroup });

        // 4. 棒棒糖矢量道具（×60 左手举起庆祝）
        (_lollipopGroup, _lollipopRotate, _lollipopTranslate) = BuildLollipopProp();
        _propsHost.Children.Add(_lollipopGroup);

        // 5. 预分配金色星芒爆发粒子（×100 庆祝，零每帧堆分配）
        InitSparkles();
    }

    public bool LoadSkin(string? skinId, string? rootOverride = null)
    {
        _skin = PetSkinPackService.TryLoadSkin(skinId, rootOverride);
        _currentMood = PetSkinMood.Idle;

        if (_skin == null)
        {
            _bodyImage.Source = null;
            _bodyImage.Visibility = Visibility.Collapsed;
            _emptyHintCard.Visibility = Visibility.Visible;
            _leftArmModel.Material = null;
            _leftArmModel.BackMaterial = null;
            _rightArmModel.Material = null;
            _rightArmModel.BackMaterial = null;
            _lollipopGroup.Visibility = Visibility.Collapsed;
            HideSparkles();
            return false;
        }

        _emptyHintCard.Visibility = Visibility.Collapsed;
        _bodyImage.Visibility = Visibility.Visible;
        _bodyImage.Source = _skin.IdleBody;

        var leftMat = CreateUnlitSpriteMaterial(_skin.LeftArm);
        var rightMat = CreateUnlitSpriteMaterial(_skin.RightArm);
        _leftArmModel.Material = leftMat;
        _leftArmModel.BackMaterial = leftMat;
        _rightArmModel.Material = rightMat;
        _rightArmModel.BackMaterial = rightMat;

        UpdateLayoutMetrics(_canvasWidth, _canvasHeight, hasMouseWing: _canvasWidth > 300);
        return true;
    }

    public void UpdateLayoutMetrics(double canvasWidth, double canvasHeight, bool hasMouseWing)
    {
        _canvasWidth = canvasWidth;
        _canvasHeight = canvasHeight;

        _armsViewport.Width = canvasWidth;
        _armsViewport.Height = canvasHeight;
        _orthoCamera.Position = new Point3D(canvasWidth * 0.5, -canvasHeight * 0.5, 100);
        _orthoCamera.Width = canvasWidth;

        double centerX = hasMouseWing ? 192.0 : canvasWidth * 0.5;
        if (_skin != null)
        {
            double aspect = _skin.IdleBody.PixelHeight > 0
                ? (double)_skin.IdleBody.PixelWidth / _skin.IdleBody.PixelHeight
                : 4.0 / 3.0;
            double scale = _skin.Manifest.BodyScale;
            _bodyRenderHeight = 166.0 * scale;
            _bodyRenderWidth = _bodyRenderHeight * aspect;
            _bodyLeft = centerX - _bodyRenderWidth * 0.5;
            _bodyTop = 39.0 + _skin.Manifest.BodyOffsetY;

            _bodyImage.Width = _bodyRenderWidth;
            _bodyImage.Height = _bodyRenderHeight;
            Canvas.SetLeft(_bodyImage, _bodyLeft);
            Canvas.SetTop(_bodyImage, _bodyTop);

            _bodyBreathScale.CenterX = _bodyRenderWidth * 0.5;
            _bodyBreathScale.CenterY = _bodyRenderHeight * 0.72;
            _bodyTiltRotate.CenterX = _bodyRenderWidth * 0.5;
            _bodyTiltRotate.CenterY = _bodyRenderHeight * 0.78;
        }

        Canvas.SetLeft(_emptyHintCard, Math.Max(14, centerX - 96));
        Canvas.SetTop(_emptyHintCard, 48);
    }

    public void TriggerBodyHitImpulse()
    {
        _bodyBobVel += 11.5;
    }

    public (PetPoint2D LeftShoulder, PetPoint2D RightShoulder) GetCurrentShoulders()
    {
        if (_skin == null)
        {
            double cx = _canvasWidth > 300 ? 192.0 : _canvasWidth * 0.5;
            return (new PetPoint2D(cx - 38, 132), new PetPoint2D(cx + 38, 132));
        }

        double lx = _bodyLeft + _bodyRenderWidth * _skin.Manifest.LeftShoulderU + _bodyShift;
        double ly = _bodyTop + _bodyRenderHeight * _skin.Manifest.LeftShoulderV + _bodyBob;
        double rx = _bodyLeft + _bodyRenderWidth * _skin.Manifest.RightShoulderU + _bodyShift;
        double ry = _bodyTop + _bodyRenderHeight * _skin.Manifest.RightShoulderV + _bodyBob;

        return (new PetPoint2D(lx, ly), new PetPoint2D(rx, ry));
    }

    public void UpdateFrame(
        double dt,
        double nowMs,
        double breathWave,
        double sleepBlend,
        PetSkinMood mood,
        PetComboReaction? reaction,
        PetHandMotionController leftHand,
        PetHandMotionController rightHand,
        bool mouseLeftDown,
        bool mouseRightDown)
    {
        if (_skin == null)
        {
            HideSparkles();
            _lollipopGroup.Visibility = Visibility.Collapsed;
            return;
        }

        // 1. 表情立绘切换（仅状态变化时赋值，零冗余布局）
        if (mood != _currentMood)
        {
            _currentMood = mood;
            _bodyImage.Source = _skin.GetBodyForMood(mood);
        }

        // 2. 身体阻尼弹簧跟随双手重心 + 敲键弹性微震
        double centerX = _canvasWidth > 300 ? 192.0 : _canvasWidth * 0.5;
        double activeBias = 0.0;
        if (leftHand.Mode == PetHandMode.Key) activeBias += leftHand.Position.X - centerX;
        if (rightHand.Mode == PetHandMode.Key) activeBias += rightHand.Position.X - centerX;
        if (leftHand.Mode == PetHandMode.Mouse) activeBias += (leftHand.Position.X - centerX) * 0.32;

        double targetShift = sleepBlend > 0.5 ? 0.0 : Math.Clamp(activeBias * 0.045, -7.5, 7.5);
        double targetTilt = sleepBlend > 0.5 ? 0.0 : Math.Clamp(activeBias * 0.018, -3.2, 3.2);
        double targetBob = breathWave * 1.15 * (1.0 + 0.3 * sleepBlend) + sleepBlend * 4.5;

        (_bodyShift, _bodyShiftVel) = PetIkMotionEngine.SpringStep(_bodyShift, _bodyShiftVel, targetShift, 11.0, dt);
        (_bodyTilt, _bodyTiltVel) = PetIkMotionEngine.SpringStep(_bodyTilt, _bodyTiltVel, targetTilt, 11.0, dt);
        (_bodyBob, _bodyBobVel) = PetIkMotionEngine.SpringStep(_bodyBob, _bodyBobVel, targetBob, 20.0, dt);

        _bodyOffsetTransform.X = _bodyShift;
        _bodyOffsetTransform.Y = _bodyBob;
        _bodyTiltRotate.Angle = _bodyTilt;
        _bodyBreathScale.ScaleX = 1.0 + breathWave * 0.006;
        _bodyBreathScale.ScaleY = 1.0 - breathWave * 0.008;

        // 3. 左右双臂 2-Bone IK + 8×14 连续骨骼网格实时变形（原地更新 MeshGeometry3D.Positions）
        var (leftShoulder, rightShoulder) = GetCurrentShoulders();
        double reachScale = _canvasWidth > 300 ? 1.08 : 0.96;

        var leftPose = PetIkMotionEngine.SolveTwoBoneArm(
            shoulder: leftShoulder,
            tip: leftHand.Position,
            isLeft: true,
            squash: leftHand.Squash,
            palmAngleRad: leftHand.PalmAngleRad,
            upperLength: 43.0 * reachScale,
            foreLength: 41.0 * reachScale,
            palmLength: 10.5);

        var rightPose = PetIkMotionEngine.SolveTwoBoneArm(
            shoulder: rightShoulder,
            tip: rightHand.Position,
            isLeft: false,
            squash: rightHand.Squash,
            palmAngleRad: rightHand.PalmAngleRad,
            upperLength: 43.0 * reachScale,
            foreLength: 41.0 * reachScale,
            palmLength: 10.5);

        PetIkMotionEngine.DeformArmGrid(
            _skin.LeftArmBones,
            _skin.LeftArmAspect,
            leftPose,
            _skin.Manifest.ArmWidthScale,
            leftHand.Squash,
            mouseLeftDown ? 1.0 : 0.0,
            mouseRightDown ? 1.0 : 0.0,
            isMouseMode: leftHand.Mode == PetHandMode.Mouse,
            _deformScratch);
        ApplyVerticesToMesh(_leftArmMesh, _deformScratch, zPlane: 0.2);

        PetIkMotionEngine.DeformArmGrid(
            _skin.RightArmBones,
            _skin.RightArmAspect,
            rightPose,
            _skin.Manifest.ArmWidthScale,
            rightHand.Squash,
            mouseClickLeft: 0.0,
            mouseClickRight: 0.0,
            isMouseMode: false,
            _deformScratch);
        ApplyVerticesToMesh(_rightArmMesh, _deformScratch, zPlane: 0.5);

        // 4. ×60 棒棒糖道具（左手庆祝举起时握在左掌上方）
        bool showLollipop = reaction != null && reaction.Level == 60 && leftHand.Mode == PetHandMode.Cheer;
        if (showLollipop)
        {
            _lollipopGroup.Visibility = Visibility.Visible;
            _lollipopTranslate.X = leftHand.Position.X - 4.0;
            _lollipopTranslate.Y = leftHand.Position.Y - 12.0;
            _lollipopRotate.Angle = -14.0 + Math.Sin(nowMs * 0.011) * 10.0;
        }
        else if (_lollipopGroup.Visibility != Visibility.Collapsed)
        {
            _lollipopGroup.Visibility = Visibility.Collapsed;
        }

        // 5. ×100 金色星芒粒子爆发
        if (reaction != null && reaction.Level >= 100 && Math.Abs(reaction.StartedAtMs - _lastSparkleBurstStartMs) > 10.0)
        {
            _lastSparkleBurstStartMs = reaction.StartedAtMs;
        }

        UpdateSparkles(nowMs, centerX, 74.0);
    }

    private static Material CreateUnlitSpriteMaterial(BitmapSource bitmap)
    {
        var brush = new ImageBrush(bitmap)
        {
            Stretch = Stretch.Fill,
            AlignmentX = AlignmentX.Left,
            AlignmentY = AlignmentY.Top,
            TileMode = TileMode.None
        };
        RenderOptions.SetBitmapScalingMode(brush, BitmapScalingMode.HighQuality);
        brush.Freeze();

        var mat = new DiffuseMaterial(brush) { AmbientColor = Colors.White };
        mat.Freeze();
        return mat;
    }

    private static MeshGeometry3D CreateArmGridMesh(double zPlane)
    {
        int cols = PetIkMotionEngine.ArmGridCols;
        int rows = PetIkMotionEngine.ArmGridRows;

        var positions = new Point3DCollection(PetIkMotionEngine.ArmVertexCount);
        var uvs = new PointCollection(PetIkMotionEngine.ArmVertexCount);
        var indices = new Int32Collection(cols * rows * 6);

        for (int r = 0; r <= rows; r++)
        {
            double v = (double)r / rows;
            for (int c = 0; c <= cols; c++)
            {
                double u = (double)c / cols;
                positions.Add(new Point3D(0, 0, zPlane));
                uvs.Add(new Point(u, v));
            }
        }

        int stride = cols + 1;
        for (int r = 0; r < rows; r++)
        {
            for (int c = 0; c < cols; c++)
            {
                int i00 = r * stride + c;
                int i01 = i00 + 1;
                int i10 = i00 + stride;
                int i11 = i10 + 1;

                indices.Add(i00);
                indices.Add(i10);
                indices.Add(i11);

                indices.Add(i00);
                indices.Add(i11);
                indices.Add(i01);
            }
        }

        uvs.Freeze();
        indices.Freeze();

        return new MeshGeometry3D
        {
            Positions = positions,
            TextureCoordinates = uvs,
            TriangleIndices = indices
        };
    }

    private static void ApplyVerticesToMesh(MeshGeometry3D mesh, ReadOnlySpan<PetPoint2D> vertices, double zPlane)
    {
        var positions = mesh.Positions;
        int count = Math.Min(positions.Count, vertices.Length);
        for (int i = 0; i < count; i++)
        {
            positions[i] = new Point3D(vertices[i].X, -vertices[i].Y, zPlane);
        }
    }

    private static Border BuildEmptyHintCard()
    {
        var bg = new SolidColorBrush(Color.FromArgb(0xE8, 0x1E, 0x20, 0x28));
        bg.Freeze();
        var border = new SolidColorBrush(Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF));
        border.Freeze();
        var titleBrush = new SolidColorBrush(Color.FromRgb(0xF5, 0xF5, 0xF7));
        titleBrush.Freeze();
        var subBrush = new SolidColorBrush(Color.FromRgb(0xAE, 0xB4, 0xC2));
        subBrush.Freeze();

        var stack = new StackPanel { Margin = new Thickness(12, 8, 12, 8) };
        stack.Children.Add(new TextBlock
        {
            Text = "等待导入分层皮肤包",
            FontFamily = new FontFamily("Segoe UI Variable Text, Microsoft YaHei UI"),
            FontSize = 11.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = titleBrush,
            TextAlignment = TextAlignment.Center
        });
        stack.Children.Add(new TextBlock
        {
            Text = "右键 → 导入含 idle / left-arm / right-arm PNG 文件夹",
            FontFamily = new FontFamily("Segoe UI Variable Text, Microsoft YaHei UI"),
            FontSize = 9.2,
            Foreground = subBrush,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 3, 0, 0)
        });

        return new Border
        {
            Width = 192,
            CornerRadius = new CornerRadius(10),
            Background = bg,
            BorderBrush = border,
            BorderThickness = new Thickness(1),
            Child = stack,
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false
        };
    }

    private static (Canvas Group, RotateTransform Rotate, TranslateTransform Translate) BuildLollipopProp()
    {
        var rotate = new RotateTransform(0, 0, 0);
        var translate = new TranslateTransform(0, 0);
        var tg = new TransformGroup();
        tg.Children.Add(rotate);
        tg.Children.Add(translate);

        var canvas = new Canvas
        {
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false,
            RenderTransform = tg
        };

        var stickBrush = new SolidColorBrush(Color.FromRgb(0xF4, 0xF5, 0xF8));
        stickBrush.Freeze();
        var stickStroke = new SolidColorBrush(Color.FromRgb(0xB8, 0xBE, 0xCC));
        stickStroke.Freeze();
        var candyFill = new SolidColorBrush(Color.FromRgb(0xF4, 0x3F, 0x5E));
        candyFill.Freeze();
        var candyRim = new SolidColorBrush(Color.FromRgb(0xB9, 0x1C, 0x3C));
        candyRim.Freeze();
        var swirlStroke = new SolidColorBrush(Color.FromRgb(0xFF, 0xF4, 0xE6));
        swirlStroke.Freeze();
        var goldBow = new SolidColorBrush(Color.FromRgb(0xFF, 0xD1, 0x47));
        goldBow.Freeze();

        // 糖棍
        var stick = new Rectangle
        {
            Width = 3.2,
            Height = 20,
            RadiusX = 1.6,
            RadiusY = 1.6,
            Fill = stickBrush,
            Stroke = stickStroke,
            StrokeThickness = 0.6
        };
        Canvas.SetLeft(stick, -1.6);
        Canvas.SetTop(stick, -16);
        canvas.Children.Add(stick);

        // 糖球底盘
        var candy = new Ellipse
        {
            Width = 22,
            Height = 22,
            Fill = candyFill,
            Stroke = candyRim,
            StrokeThickness = 1.3
        };
        Canvas.SetLeft(candy, -11);
        Canvas.SetTop(candy, -36);
        canvas.Children.Add(candy);

        // 螺旋奶白糖纹
        var swirl = new Path
        {
            Data = Geometry.Parse("M 0,-25 C 3,-25 4,-29 0,-30 C -5,-31 -6,-23 0,-21 C 7,-19 9,-29 2,-33"),
            Stroke = swirlStroke,
            StrokeThickness = 2.0,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round
        };
        canvas.Children.Add(swirl);

        // 蝴蝶结小装饰
        var bow = new Path
        {
            Data = Geometry.Parse("M -5,-16 L 0,-13.5 L 5,-16 L 4,-11.5 L 0,-13.5 L -4,-11.5 Z"),
            Fill = goldBow
        };
        canvas.Children.Add(bow);

        return (canvas, rotate, translate);
    }

    private void InitSparkles()
    {
        var starGeom = Geometry.Parse("M 0,-5 L 1.4,-1.4 L 5,0 L 1.4,1.4 L 0,5 L -1.4,1.4 L -5,0 L -1.4,-1.4 Z");
        starGeom.Freeze();

        var goldFill = new SolidColorBrush(Color.FromRgb(0xFF, 0xD7, 0x4A));
        goldFill.Freeze();
        var whiteFill = new SolidColorBrush(Color.FromRgb(0xFF, 0xF8, 0xDC));
        whiteFill.Freeze();

        for (int i = 0; i < SparkleCount; i++)
        {
            double angle = (Math.PI * 2.0 * i / SparkleCount) + (i % 2 == 0 ? 0.14 : -0.1);
            _sparkleAngles[i] = angle;
            _sparkleSpeeds[i] = 44.0 + (i % 3) * 16.0;

            var scale = new ScaleTransform(1, 1);
            var rotate = new RotateTransform(0);
            var translate = new TranslateTransform(0, 0);
            var tg = new TransformGroup();
            tg.Children.Add(scale);
            tg.Children.Add(rotate);
            tg.Children.Add(translate);

            var path = new Path
            {
                Data = starGeom,
                Fill = i % 3 == 0 ? whiteFill : goldFill,
                Opacity = 0,
                IsHitTestVisible = false,
                RenderTransform = tg
            };

            _sparkleNodes[i] = path;
            _sparkleOffsets[i] = translate;
            _sparkleScales[i] = scale;
            _sparkleRotates[i] = rotate;
            _propsHost.Children.Add(path);
        }
    }

    private void UpdateSparkles(double nowMs, double originX, double originY)
    {
        double age = nowMs - _lastSparkleBurstStartMs;
        if (age < 0 || age > 1250.0)
        {
            HideSparkles();
            return;
        }

        double t = age / 1250.0;
        double ease = 1.0 - Math.Pow(1.0 - t, 2.2);
        double alpha = t < 0.18 ? t / 0.18 : (1.0 - (t - 0.18) / 0.82);

        for (int i = 0; i < SparkleCount; i++)
        {
            double dist = _sparkleSpeeds[i] * ease;
            double x = originX + Math.Cos(_sparkleAngles[i]) * dist * 1.25;
            double y = originY + Math.Sin(_sparkleAngles[i]) * dist * 0.85 + t * t * 14.0;
            double s = (0.65 + (i % 3) * 0.22) * (1.0 - t * 0.45);

            _sparkleOffsets[i].X = x;
            _sparkleOffsets[i].Y = y;
            _sparkleScales[i].ScaleX = s;
            _sparkleScales[i].ScaleY = s;
            _sparkleRotates[i].Angle = t * 160.0 * (i % 2 == 0 ? 1 : -1);
            _sparkleNodes[i].Opacity = Math.Clamp(alpha, 0.0, 1.0);
        }
    }

    private void HideSparkles()
    {
        for (int i = 0; i < SparkleCount; i++)
        {
            if (_sparkleNodes[i].Opacity > 0)
                _sparkleNodes[i].Opacity = 0;
        }
    }
}
