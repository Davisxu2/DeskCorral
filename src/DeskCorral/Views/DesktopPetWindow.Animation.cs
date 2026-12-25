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

public partial class DesktopPetWindow
{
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
            // 按目标时间推进，避免 144 Hz 等非整数倍刷新率下退化为固定跳帧。
            var now = rea.RenderingTime;
            if (_lastRenderTime == TimeSpan.MinValue || now < _lastRenderTime ||
                now - _lastRenderTime > ActiveFrameInterval * 2)
                _lastRenderTime = now;
            else if (now - _lastRenderTime < ActiveFrameInterval)
                return;
            else
                _lastRenderTime += ActiveFrameInterval;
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
}
