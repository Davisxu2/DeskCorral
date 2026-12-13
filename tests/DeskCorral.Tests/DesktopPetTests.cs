using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DeskCorral.Models;
using DeskCorral.Services;

namespace DeskCorral.Tests;

public sealed class DesktopPetTests : IDisposable
{
    private readonly string _tempDir;

    public DesktopPetTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "DeskCorralPetTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    [Theory]
    [InlineData((ushort)'Q', PetPawSide.Left, PetKeyZone.LeftTop, PetKeyId.Q)]
    [InlineData((ushort)'A', PetPawSide.Left, PetKeyZone.LeftMid, PetKeyId.A)]
    [InlineData((ushort)'Z', PetPawSide.Left, PetKeyZone.LeftBot, PetKeyId.Z)]
    [InlineData((ushort)'U', PetPawSide.Right, PetKeyZone.RightTop, PetKeyId.U)]
    [InlineData((ushort)'J', PetPawSide.Right, PetKeyZone.RightMid, PetKeyId.J)]
    [InlineData((ushort)'M', PetPawSide.Right, PetKeyZone.RightBot, PetKeyId.M)]
    [InlineData((ushort)0x08, PetPawSide.Right, PetKeyZone.RightTop, PetKeyId.Backspace)] // Backspace
    [InlineData((ushort)0x0D, PetPawSide.Right, PetKeyZone.RightMid, PetKeyId.Enter)]     // Enter
    [InlineData((ushort)0x1B, PetPawSide.Left, PetKeyZone.LeftTop, PetKeyId.Escape)]      // Escape
    [InlineData((ushort)0x70, PetPawSide.Left, PetKeyZone.LeftTop, PetKeyId.F1)]          // F1
    [InlineData((ushort)0x7B, PetPawSide.Right, PetKeyZone.RightTop, PetKeyId.F12)]       // F12
    [InlineData((ushort)0x26, PetPawSide.Right, PetKeyZone.RightBot, PetKeyId.Up)]        // Up Arrow
    [InlineData((ushort)0x28, PetPawSide.Right, PetKeyZone.RightBot, PetKeyId.Down)]      // Down Arrow
    [InlineData((ushort)0x25, PetPawSide.Right, PetKeyZone.RightBot, PetKeyId.Left)]      // Left Arrow
    [InlineData((ushort)0x27, PetPawSide.Right, PetKeyZone.RightBot, PetKeyId.Right)]     // Right Arrow
    [InlineData((ushort)0x2E, PetPawSide.Right, PetKeyZone.RightTop, PetKeyId.Delete)]    // Delete
    [InlineData((ushort)0xBA, PetPawSide.Right, PetKeyZone.RightMid, PetKeyId.Semicolon)] // ;
    [InlineData((ushort)0xC0, PetPawSide.Left, PetKeyZone.LeftTop, PetKeyId.Grave)]       // `
    public void MapKey_RoutesLeftAndRightExactKeysAccurately(
        ushort vKey, PetPawSide expectedPaw, PetKeyZone expectedZone, PetKeyId expectedKey)
    {
        var result = PetKeyMapper.MapKey(vKey, makeCode: 0, isE0: false);

        Assert.Equal(expectedPaw, result.Paw);
        Assert.Equal(expectedZone, result.Zone);
        Assert.Equal(expectedKey, result.Key);
        Assert.False(result.IsAlternate);
    }

    [Fact]
    public void MapKey_DistinguishesLeftAndRightModifiers()
    {
        var leftShift = PetKeyMapper.MapKey(0x10, makeCode: 0x2A, isE0: false);
        var rightShift = PetKeyMapper.MapKey(0x10, makeCode: 0x36, isE0: false);
        var leftCtrl = PetKeyMapper.MapKey(0x11, makeCode: 0x1D, isE0: false);
        var rightCtrl = PetKeyMapper.MapKey(0x11, makeCode: 0x1D, isE0: true);
        var leftAlt = PetKeyMapper.MapKey(0x12, makeCode: 0x38, isE0: false);
        var rightAlt = PetKeyMapper.MapKey(0x12, makeCode: 0x38, isE0: true);
        var leftWin = PetKeyMapper.MapKey(0x5B, makeCode: 0x5B, isE0: true);
        var rightWin = PetKeyMapper.MapKey(0x5C, makeCode: 0x5C, isE0: true);

        Assert.Equal(PetPawSide.Left, leftShift.Paw);
        Assert.Equal(PetKeyId.LeftShift, leftShift.Key);
        Assert.Equal(PetPawSide.Right, rightShift.Paw);
        Assert.Equal(PetKeyId.RightShift, rightShift.Key);

        Assert.Equal(PetPawSide.Left, leftCtrl.Paw);
        Assert.Equal(PetKeyId.LeftCtrl, leftCtrl.Key);
        Assert.Equal(PetPawSide.Right, rightCtrl.Paw);
        Assert.Equal(PetKeyId.RightCtrl, rightCtrl.Key);

        Assert.Equal(PetPawSide.Left, leftAlt.Paw);
        Assert.Equal(PetKeyId.LeftAlt, leftAlt.Key);
        Assert.Equal(PetPawSide.Right, rightAlt.Paw);
        Assert.Equal(PetKeyId.RightAlt, rightAlt.Key);

        Assert.Equal(PetPawSide.Left, leftWin.Paw);
        Assert.Equal(PetKeyId.LeftWin, leftWin.Key);
        Assert.Equal(PetPawSide.Right, rightWin.Paw);
        Assert.Equal(PetKeyId.Menu, rightWin.Key);
    }

    [Fact]
    public void MapKey_SpaceAlternatesPawAndTargetsSpaceKey()
    {
        var first = PetKeyMapper.MapKey(0x20, makeCode: 0x39, isE0: false, nextAlternatePaw: PetPawSide.Left);
        var second = PetKeyMapper.MapKey(0x20, makeCode: 0x39, isE0: false, nextAlternatePaw: PetPawSide.Right);

        Assert.True(first.IsAlternate);
        Assert.Equal(PetPawSide.Left, first.Paw);
        Assert.Equal(PetKeyZone.Space, first.Zone);
        Assert.Equal(PetKeyId.Space, first.Key);

        Assert.True(second.IsAlternate);
        Assert.Equal(PetPawSide.Right, second.Paw);
        Assert.Equal(PetKeyZone.Space, second.Zone);
        Assert.Equal(PetKeyId.Space, second.Key);
    }

    [Theory]
    [InlineData((ushort)0xE5, (ushort)0x1E, false, PetKeyId.A)]         // VK_PROCESSKEY + MakeCode A
    [InlineData((ushort)0xE5, (ushort)0x39, false, PetKeyId.Space)]     // VK_PROCESSKEY + MakeCode Space
    [InlineData((ushort)0xE5, (ushort)0x48, true, PetKeyId.Up)]         // VK_PROCESSKEY + E0 Up
    [InlineData((ushort)0xE5, (ushort)0x53, true, PetKeyId.Delete)]     // VK_PROCESSKEY + E0 Delete
    [InlineData((ushort)0x65, (ushort)0x4C, false, PetKeyId.D5)]        // Numpad 5 -> D5
    [InlineData((ushort)0x6B, (ushort)0x4E, false, PetKeyId.Equal)]     // Numpad + -> Equal
    public void MapKey_SupportsScanCodeFallbackAndNumpadKeys(
        ushort vKey, ushort makeCode, bool isE0, PetKeyId expectedKey)
    {
        var result = PetKeyMapper.MapKey(vKey, makeCode, isE0);
        Assert.Equal(expectedKey, result.Key);
    }

    [Fact]
    public void PetKeyboardLayout_HasValid84Key75PercentGeometryWithoutOverlap()
    {
        var keys = PetKeyboardLayout.Keys;
        Assert.Equal(84, keys.Count);
        Assert.Equal(84, keys.Select(k => k.Id).Distinct().Count());

        for (int row = 0; row < PetKeyboardLayout.RowCount; row++)
        {
            var rowKeys = keys.Where(k => k.Row == row).OrderBy(k => k.ColUnits).ToList();
            Assert.NotEmpty(rowKeys);

            double totalUnits = rowKeys.Sum(k => k.WidthUnits);
            Assert.Equal(PetKeyboardLayout.TotalUnits, totalUnits, precision: 6);

            double cursor = 0;
            foreach (var k in rowKeys)
            {
                Assert.Equal(cursor, k.ColUnits, precision: 6);
                Assert.Equal(k.Index, PetKeyboardLayout.GetIndex(k.Id));
                cursor += k.WidthUnits;
            }
        }

        // 验证映射到 220x77 内胆区时全部键帽位于边界内且互不重叠
        var rects = keys.Select(k => PetKeyboardLayout.ComputeKeyRect(k, 220.0, 77.0)).ToArray();
        for (int i = 0; i < rects.Length; i++)
        {
            var r = rects[i];
            Assert.True(r.X >= 0 && r.Y >= 0);
            Assert.True(r.Width > 8.0 && r.Height > 7.0);
            Assert.True(r.X + r.Width <= 220.01);
            Assert.True(r.Y + r.Height <= 77.01);

            for (int j = i + 1; j < rects.Length; j++)
            {
                var o = rects[j];
                bool overlaps =
                    r.X < o.X + o.Width - 0.01 &&
                    r.X + r.Width > o.X + 0.01 &&
                    r.Y < o.Y + o.Height - 0.01 &&
                    r.Y + r.Height > o.Y + 0.01;
                Assert.False(overlaps, $"Keys {keys[i].Id} and {keys[j].Id} overlap");
            }
        }
    }

    [Fact]
    public void PetSettings_NormalizeClampsOutOfRangeAndInvalidValues()
    {
        var pet = new PetSettings
        {
            Coat = (PetCoat)999,
            Scale = 9.9,
            Opacity = 0.05,
            SleepAfterSeconds = -10,
            Left = double.NaN,
            Top = double.PositiveInfinity
        };

        pet.Normalize();

        Assert.Equal(PetCoat.White, pet.Coat);
        Assert.Equal(PetSettings.MaxScale, pet.Scale);
        Assert.Equal(PetSettings.MinOpacity, pet.Opacity);
        Assert.Equal(0, pet.SleepAfterSeconds);
        Assert.Null(pet.Left);
        Assert.Null(pet.Top);
    }

    [Fact]
    public void PetPalette_AllCoatsReturnFrozenBrushes()
    {
        foreach (PetCoat coat in Enum.GetValues<PetCoat>())
        {
            var palette = PetPalette.ForCoat(coat);
            Assert.True(palette.FurBrush.IsFrozen);
            Assert.True(palette.OutlineBrush.IsFrozen);
            Assert.True(palette.PawPadBrush.IsFrozen);
            Assert.False(string.IsNullOrWhiteSpace(PetPalette.GetDisplayName(coat)));
        }

        Assert.True(PetPalette.ForCoat(PetCoat.Orange).ShowStripes);
        Assert.False(PetPalette.ForCoat(PetCoat.White).ShowStripes);
    }

    [Fact]
    public void StorageService_RoundTripsPetSettingsAndDefaultsLegacyConfig()
    {
        string configPath = Path.Combine(_tempDir, "pet-config.json");
        using var storage = new StorageService(configPath);

        var settings = new AppSettings
        {
            Pet = new PetSettings
            {
                Enabled = true,
                Coat = PetCoat.Black,
                Scale = 1.25,
                Left = 1420,
                Top = 780,
                AlwaysOnTop = false,
                ClickThrough = true,
                Opacity = 0.85,
                SleepAfterSeconds = 60
            }
        };

        storage.SaveNow(settings);
        var loaded = storage.Load();

        Assert.NotNull(loaded.Pet);
        Assert.True(loaded.Pet.Enabled);
        Assert.Equal(PetCoat.Black, loaded.Pet.Coat);
        Assert.Equal(1.25, loaded.Pet.Scale);
        Assert.Equal(1420, loaded.Pet.Left);
        Assert.Equal(780, loaded.Pet.Top);
        Assert.False(loaded.Pet.AlwaysOnTop);
        Assert.True(loaded.Pet.ClickThrough);
        Assert.Equal(0.85, loaded.Pet.Opacity);
        Assert.Equal(60, loaded.Pet.SleepAfterSeconds);

        // 验证不含 pet 节点的旧配置文件也能安全兼容
        string legacyPath = Path.Combine(_tempDir, "legacy.json");
        File.WriteAllText(legacyPath, "{\"schemaVersion\":1,\"fences\":[],\"rules\":[]}");
        using var legacyStorage = new StorageService(legacyPath);
        var legacyLoaded = legacyStorage.Load();

        Assert.NotNull(legacyLoaded.Pet);
        Assert.True(legacyLoaded.Pet.Enabled);
        Assert.Equal(PetCoat.White, legacyLoaded.Pet.Coat);
        Assert.True(legacyLoaded.Pet.ShowMouseCompanion);
        Assert.True(legacyLoaded.Pet.ShowComboBadge);
    }

    [Fact]
    public void PetIkMotionEngine_SpringAndHermiteTravelBehaveSmoothly()
    {
        double pos = 0.0;
        double vel = 0.0;
        for (int i = 0; i < 60; i++)
        {
            (pos, vel) = PetIkMotionEngine.SpringStep(pos, vel, target: 100.0, omega: 18.0, dt: 1.0 / 60.0);
            Assert.True(double.IsFinite(pos) && double.IsFinite(vel));
            Assert.InRange(pos, 0.0, 100.5);
        }
        Assert.InRange(pos, 99.5, 100.1);

        var travel = new PetHandTravel(
            From: new PetPoint2D(20, 150),
            Velocity: new PetPoint2D(0, 0),
            To: new PetPoint2D(120, 150),
            StartedAtMs: 1000.0,
            DurationMs: 100.0,
            Lift: 18.0);

        var start = PetIkMotionEngine.EvaluateTravel(travel, 1000.0);
        var mid = PetIkMotionEngine.EvaluateTravel(travel, 1050.0);
        var end = PetIkMotionEngine.EvaluateTravel(travel, 1100.0);

        Assert.Equal(20.0, start.X, precision: 5);
        Assert.Equal(150.0, start.Y, precision: 5);
        Assert.Equal(120.0, end.X, precision: 5);
        Assert.Equal(150.0, end.Y, precision: 5);
        Assert.Equal(70.0, mid.X, precision: 5);
        Assert.True(mid.Y < 135.0, $"Midpoint should lift upward, got Y={mid.Y}");
    }

    [Fact]
    public void PetIkMotionEngine_TwoBoneSolverAndArmGridDeformAreAccurateAndSymmetric()
    {
        var leftShoulder = new PetPoint2D(110, 96);
        var leftTip = new PetPoint2D(76, 152);
        var leftPose = PetIkMotionEngine.SolveTwoBoneArm(leftShoulder, leftTip, isLeft: true);

        Assert.Equal(leftShoulder, leftPose.Shoulder);
        Assert.Equal(leftTip, leftPose.Tip);
        Assert.True(leftPose.Elbow.X < leftPose.Shoulder.X, "Left elbow should bend outward to the left");

        var rightShoulder = new PetPoint2D(170, 96);
        var rightTip = new PetPoint2D(204, 152);
        var rightPose = PetIkMotionEngine.SolveTwoBoneArm(rightShoulder, rightTip, isLeft: false);
        Assert.True(rightPose.Elbow.X > rightPose.Shoulder.X, "Right elbow should bend outward to the right");
        Assert.Equal(leftPose.Elbow.Y, rightPose.Elbow.Y, precision: 4);

        PetPoint2D[] srcBones =
        [
            new(0.78, 0.14),
            new(0.55, 0.44),
            new(0.36, 0.67),
            new(0.35, 0.81)
        ];

        var restGrid = new PetPoint2D[PetIkMotionEngine.ArmVertexCount];
        var clickGrid = new PetPoint2D[PetIkMotionEngine.ArmVertexCount];

        PetIkMotionEngine.DeformArmGrid(srcBones, 0.72, leftPose, 1.0, 0.0, 0.0, 0.0, isMouseMode: true, restGrid);
        PetIkMotionEngine.DeformArmGrid(srcBones, 0.72, leftPose, 1.0, 0.0, 1.0, 0.0, isMouseMode: true, clickGrid);

        for (int i = 0; i < restGrid.Length; i++)
        {
            Assert.True(double.IsFinite(restGrid[i].X) && double.IsFinite(restGrid[i].Y));
            Assert.True(double.IsFinite(clickGrid[i].X) && double.IsFinite(clickGrid[i].Y));
        }

        // 左键点击应驱动鼠标指尖区向下微压
        int tipRowOffset = PetIkMotionEngine.ArmGridRows * (PetIkMotionEngine.ArmGridCols + 1);
        double avgRestTipY = restGrid.Skip(tipRowOffset).Average(p => p.Y);
        double avgClickTipY = clickGrid.Skip(tipRowOffset).Average(p => p.Y);
        Assert.True(avgClickTipY > avgRestTipY + 0.5, "Left mouse click should depress fingertip vertices");
    }

    [Fact]
    public void PetHandMotionController_TracksKeyMouseAndCheerTransitions()
    {
        var hand = new PetHandMotionController(isLeft: true, new PetPoint2D(100, 130));
        var keyPt = new PetPoint2D(125, 162);

        hand.OnKeyDown(keyIdx: 12, keyPt, nowMs: 0.0);
        Assert.True(hand.IsTyping(10.0));
        Assert.Equal(PetHandMode.Key, hand.Mode);

        for (double t = 16.0; t <= 240.0; t += 16.0)
        {
            hand.Update(0.016, t, keyPt, PetHandMode.Key);
        }
        Assert.Equal(keyPt.X, hand.Position.X, precision: 2);
        Assert.Equal(keyPt.Y, hand.Position.Y, precision: 2);
        Assert.Equal(1, hand.ContactSerial);

        hand.OnKeyUp(12);
        var mousePt = new PetPoint2D(48, 148);
        for (double t = 256.0; t <= 600.0; t += 16.0)
        {
            hand.Update(0.016, t, mousePt, PetHandMode.Mouse);
        }
        Assert.Equal(PetHandMode.Mouse, hand.Mode);
        Assert.Equal(mousePt.X, hand.Position.X, precision: 2);
        Assert.Equal(mousePt.Y, hand.Position.Y, precision: 2);

        var cheerPt = new PetPoint2D(82, 46);
        for (double t = 616.0; t <= 1200.0; t += 16.0)
        {
            hand.Update(0.016, t, cheerPt, PetHandMode.Cheer);
        }
        Assert.Equal(PetHandMode.Cheer, hand.Mode);
        Assert.True(hand.PalmAngleRad > 2.8, $"Cheer should rotate palm upward, got {hand.PalmAngleRad}");
    }

    [Fact]
    public void PetComboTracker_TriggersMilestonesFiltersShortcutsAndHandlesBreakSurprise()
    {
        var tracker = new PetComboTracker();
        double now = 1000.0;

        // 修饰键和 Ctrl+C 快捷键不计入连击
        tracker.OnKeyDown(PetKeyId.LeftCtrl, now);
        tracker.OnKeyDown(PetKeyId.C, now + 20);
        tracker.OnKeyUp(PetKeyId.C);
        tracker.OnKeyUp(PetKeyId.LeftCtrl);
        Assert.Equal(0, tracker.Count);

        for (int i = 1; i <= 10; i++)
        {
            now += 60;
            tracker.OnKeyDown(PetKeyId.A, now);
        }
        Assert.Equal(10, tracker.Count);
        Assert.NotNull(tracker.ActiveReaction);
        Assert.Equal(10, tracker.ActiveReaction!.Level);
        Assert.Equal(PetSkinMood.Smirk, tracker.ActiveReaction.Mood);

        for (int i = 11; i <= 30; i++)
        {
            now += 60;
            tracker.OnKeyDown(PetKeyId.S, now);
        }
        Assert.Equal(30, tracker.Count);
        Assert.Equal(30, tracker.ActiveReaction!.Level);
        Assert.Equal(PetSkinMood.Cool, tracker.ActiveReaction.Mood);

        for (int i = 31; i <= 60; i++)
        {
            now += 60;
            tracker.OnKeyDown(PetKeyId.D, now);
        }
        Assert.Equal(60, tracker.ActiveReaction!.Level);

        for (int i = 61; i <= 100; i++)
        {
            now += 60;
            tracker.OnKeyDown(PetKeyId.F, now);
        }
        Assert.Equal(100, tracker.Count);
        Assert.Equal(100, tracker.Best);
        Assert.Equal(100, tracker.ActiveReaction!.Level);

        // 超过 2.5 秒无输入，高连击断连应触发惊讶反馈
        tracker.Update(now + PetComboTracker.ComboTimeoutMs + 100.0);
        Assert.Equal(0, tracker.Count);
        Assert.Equal(100, tracker.LastPeak);
        Assert.NotNull(tracker.ActiveReaction);
        Assert.Equal(PetSkinMood.Surprise, tracker.ActiveReaction!.Mood);
    }

    [Fact]
    public void PetSkinPackService_SanitizesImportsAndLoadsSkinPacksSafely()
    {
        Assert.Equal(string.Empty, PetSettings.SanitizeSkinId("../evil"));
        Assert.Equal(string.Empty, PetSettings.SanitizeSkinId("sub\\dir"));
        Assert.Equal("my-pet", PetSettings.SanitizeSkinId(" my-pet "));

        string skinsRoot = Path.Combine(_tempDir, "skins-root");
        string sourcePack = Path.Combine(_tempDir, "MyTestSkin");
        Directory.CreateDirectory(sourcePack);

        // 缺少必需文件时应拒绝导入
        var fail = PetSkinPackService.ImportSkinFolder(sourcePack, skinsRoot);
        Assert.False(fail.Success);

        WriteTinyTestPng(Path.Combine(sourcePack, PetSkinPackService.IdleFileName), 32, 24, Colors.Coral);
        WriteTinyTestPng(Path.Combine(sourcePack, PetSkinPackService.LeftArmFileName), 16, 24, Colors.OrangeRed);
        WriteTinyTestPng(Path.Combine(sourcePack, PetSkinPackService.RightArmFileName), 16, 24, Colors.OrangeRed);
        File.WriteAllText(Path.Combine(sourcePack, PetSkinPackService.ManifestFileName), "{\"displayName\":\"测试皮肤\"}");

        var imported = PetSkinPackService.ImportSkinFolder(sourcePack, skinsRoot);
        Assert.True(imported.Success, imported.ErrorMessage);
        Assert.Equal("MyTestSkin", imported.SkinId);

        var discovered = PetSkinPackService.DiscoverSkins(skinsRoot);
        Assert.Single(discovered);
        Assert.Equal("测试皮肤", discovered[0].DisplayName);
        Assert.False(discovered[0].HasSmirk);

        var loaded = PetSkinPackService.TryLoadSkin(imported.SkinId, skinsRoot);
        Assert.NotNull(loaded);
        Assert.True(loaded!.IdleBody.IsFrozen);
        Assert.True(loaded.LeftArm.IsFrozen);
        Assert.True(loaded.RightArm.IsFrozen);
        // 未提供的可选表情应安全回退至 idle.png
        Assert.Same(loaded.IdleBody, loaded.SmirkBody);
        Assert.Same(loaded.IdleBody, loaded.SurpriseBody);
    }

    [Fact]
    public void StorageService_RoundTripsCustomSkinAndCompanionSettings()
    {
        string configPath = Path.Combine(_tempDir, "custom-skin-config.json");
        using var storage = new StorageService(configPath);

        var settings = new AppSettings
        {
            Pet = new PetSettings
            {
                Enabled = true,
                Coat = PetCoat.CustomSkin,
                CustomSkinId = "my-pet",
                ShowMouseCompanion = false,
                ShowComboBadge = false
            }
        };

        storage.SaveNow(settings);
        var loaded = storage.Load();

        Assert.NotNull(loaded.Pet);
        Assert.Equal(PetCoat.CustomSkin, loaded.Pet.Coat);
        Assert.Equal("my-pet", loaded.Pet.CustomSkinId);
        Assert.False(loaded.Pet.ShowMouseCompanion);
        Assert.False(loaded.Pet.ShowComboBadge);
        Assert.True(PetPalette.IsLayeredSkin(loaded.Pet.Coat));
    }

    private static void WriteTinyTestPng(string path, int width, int height, Color color)
    {
        var bmp = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgra32, null);
        byte[] pixels = new byte[width * height * 4];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = color.B;
            pixels[i + 1] = color.G;
            pixels[i + 2] = color.R;
            pixels[i + 3] = color.A;
        }
        bmp.WritePixels(new System.Windows.Int32Rect(0, 0, width, height), pixels, width * 4, 0);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bmp));
        using var fs = File.Create(path);
        encoder.Save(fs);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }
}
