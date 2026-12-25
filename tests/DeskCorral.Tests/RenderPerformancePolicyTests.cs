using DeskCorral.Models;
using DeskCorral.Native;
using DeskCorral.Services;

namespace DeskCorral.Tests;

public sealed class RenderPerformancePolicyTests
{
    [Theory]
    [InlineData(false, false, false, false, PetRenderMode.Awake12Fps)]
    [InlineData(false, false, false, true, PetRenderMode.PausedIdle)]
    [InlineData(false, false, true, false, PetRenderMode.Sleep6Fps)]
    [InlineData(false, false, true, true, PetRenderMode.PausedIdle)]
    [InlineData(false, true, false, false, PetRenderMode.HighRefresh)]
    [InlineData(false, true, false, true, PetRenderMode.PausedIdle)]
    [InlineData(false, true, true, false, PetRenderMode.HighRefresh)]
    [InlineData(false, true, true, true, PetRenderMode.PausedIdle)]
    [InlineData(true, false, false, false, PetRenderMode.PausedIdle)]
    [InlineData(true, false, false, true, PetRenderMode.PausedIdle)]
    [InlineData(true, false, true, false, PetRenderMode.PausedIdle)]
    [InlineData(true, false, true, true, PetRenderMode.PausedIdle)]
    [InlineData(true, true, false, false, PetRenderMode.Capped15Fps)]
    [InlineData(true, true, false, true, PetRenderMode.PausedIdle)]
    [InlineData(true, true, true, false, PetRenderMode.Capped15Fps)]
    [InlineData(true, true, true, true, PetRenderMode.PausedIdle)]
    public void ResolvePetRenderMode_CoversAllStates(bool limited, bool active, bool sleeping, bool paused, PetRenderMode expected)
    {
        Assert.Equal(expected, RenderPerformancePolicy.ResolvePetRenderMode(limited, active, sleeping, paused));
    }

    [Theory]
    [InlineData(PetRenderMode.Awake12Fps, 12)]
    [InlineData(PetRenderMode.Sleep6Fps, 6)]
    [InlineData(PetRenderMode.Capped15Fps, 15)]
    public void PetTimer_DistinguishesIdleAndLimitedActiveCadences(PetRenderMode mode, int fps)
    {
        Assert.Equal(1.0 / fps, RenderPerformancePolicy.PetTimerInterval(mode).TotalSeconds, precision: 6);
    }

    [Theory]
    [InlineData(PerformanceModePreference.On, 2, false, true)]
    [InlineData(PerformanceModePreference.Off, 0, true, false)]
    [InlineData(PerformanceModePreference.Auto, 2, false, false)]
    [InlineData(PerformanceModePreference.Auto, 1, false, true)]
    [InlineData(PerformanceModePreference.Auto, 0, false, true)]
    [InlineData(PerformanceModePreference.Auto, 2, true, true)]
    public void ResolvePerformanceMode_FollowsPreferenceAndHardware(
        PerformanceModePreference preference, int tier, bool remote, bool expected)
    {
        Assert.Equal(expected, RenderPerformancePolicy.ResolvePerformanceMode(preference, tier, remote));
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    public void ShouldReduceMotion_WhenPerformanceOrSystemAnimationsOff(bool perf, bool sysOff, bool expected)
    {
        Assert.Equal(expected, RenderPerformancePolicy.ShouldReduceMotion(perf, sysOff));
    }

    [Fact]
    public void ResolveEffectiveBackdropMode_NeverChangesUserChoiceWhenInactive()
    {
        Assert.Equal(FenceBackdropMode.AlwaysAcrylic,
            RenderPerformancePolicy.ResolveEffectiveBackdropMode(FenceBackdropMode.AlwaysAcrylic, false));
        Assert.Equal(FenceBackdropMode.SolidTranslucent,
            RenderPerformancePolicy.ResolveEffectiveBackdropMode(FenceBackdropMode.AlwaysAcrylic, true));
    }

    [Theory]
    [InlineData(FenceBackdropMode.AlwaysAcrylic, false, false, false, 2, Win32Interop.FenceVisualBackdrop.Acrylic)]
    [InlineData(FenceBackdropMode.AlwaysAcrylic, false, false, true, 2, Win32Interop.FenceVisualBackdrop.GaussianBlur)]
    [InlineData(FenceBackdropMode.AlwaysAcrylic, false, false, false, 0, Win32Interop.FenceVisualBackdrop.GaussianBlur)]
    [InlineData(FenceBackdropMode.AlwaysGaussianBlur, false, false, false, 2, Win32Interop.FenceVisualBackdrop.GaussianBlur)]
    [InlineData(FenceBackdropMode.SolidTranslucent, true, true, false, 2, Win32Interop.FenceVisualBackdrop.Solid)]
    [InlineData(FenceBackdropMode.TransparentToBlurOnHover, false, false, false, 2, Win32Interop.FenceVisualBackdrop.Transparent)]
    [InlineData(FenceBackdropMode.TransparentToBlurOnHover, true, false, false, 2, Win32Interop.FenceVisualBackdrop.GaussianBlur)]
    [InlineData(FenceBackdropMode.TransparentToBlurOnHover, false, true, false, 2, Win32Interop.FenceVisualBackdrop.GaussianBlur)]
    [InlineData(FenceBackdropMode.TransparentToBlurOnSelect, true, false, false, 2, Win32Interop.FenceVisualBackdrop.Transparent)]
    [InlineData(FenceBackdropMode.TransparentToBlurOnSelect, false, true, false, 2, Win32Interop.FenceVisualBackdrop.GaussianBlur)]
    public void ResolveVisualBackdrop_ResolvesExpectedDwmBackdrop(
        FenceBackdropMode mode,
        bool isHovered,
        bool isSelectedOrFocused,
        bool isInMotion,
        int renderTier,
        Win32Interop.FenceVisualBackdrop expected)
    {
        var actual = RenderPerformancePolicy.ResolveVisualBackdrop(
            mode,
            isPureBlackClock: false,
            isHovered: isHovered,
            isSelectedOrFocused: isSelectedOrFocused,
            isInMotion: isInMotion,
            renderTier: renderTier);

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void ResolveVisualBackdrop_PureBlackClockAlwaysUsesSolid()
    {
        var actual = RenderPerformancePolicy.ResolveVisualBackdrop(
            FenceBackdropMode.AlwaysAcrylic,
            isPureBlackClock: true,
            isHovered: true,
            isSelectedOrFocused: true,
            isInMotion: false,
            renderTier: 2);

        Assert.Equal(Win32Interop.FenceVisualBackdrop.Solid, actual);
    }

    [Theory]
    [InlineData(FenceBackdropMode.AlwaysAcrylic, false, false)]
    [InlineData(FenceBackdropMode.AlwaysGaussianBlur, false, false)]
    [InlineData(FenceBackdropMode.SolidTranslucent, false, false)]
    [InlineData(FenceBackdropMode.TransparentToBlurOnHover, false, true)]
    [InlineData(FenceBackdropMode.TransparentToBlurOnSelect, false, true)]
    [InlineData(FenceBackdropMode.TransparentToBlurOnHover, true, false)]
    public void ShouldAnimateHoverSurfaceColor_OnlyAnimatesDynamicTransparentModes(
        FenceBackdropMode mode,
        bool isPureBlackClock,
        bool expected)
    {
        Assert.Equal(expected, RenderPerformancePolicy.ShouldAnimateHoverSurfaceColor(mode, isPureBlackClock));
    }

    [Theory]
    [InlineData(144, 0, Win32Interop.FenceVisualBackdrop.GaussianBlur, 30)]
    [InlineData(144, 1, Win32Interop.FenceVisualBackdrop.GaussianBlur, 60)]
    [InlineData(59, 2, Win32Interop.FenceVisualBackdrop.Acrylic, 60)]
    [InlineData(60, 2, Win32Interop.FenceVisualBackdrop.GaussianBlur, 60)]
    [InlineData(90, 2, Win32Interop.FenceVisualBackdrop.GaussianBlur, 90)]
    [InlineData(119, 2, Win32Interop.FenceVisualBackdrop.Acrylic, 120)]
    [InlineData(144, 2, Win32Interop.FenceVisualBackdrop.Acrylic, 144)]
    [InlineData(165, 2, Win32Interop.FenceVisualBackdrop.GaussianBlur, 165)]
    [InlineData(239, 2, Win32Interop.FenceVisualBackdrop.Solid, 240)]
    [InlineData(360, 2, Win32Interop.FenceVisualBackdrop.Solid, 360)]
    [InlineData(480, 2, Win32Interop.FenceVisualBackdrop.Solid, 480)]
    [InlineData(600, 2, Win32Interop.FenceVisualBackdrop.Solid, 480)]
    [InlineData(0, 2, Win32Interop.FenceVisualBackdrop.GaussianBlur, 60)]
    public void GetRecommendedAnimationFrameRate_AdaptsToTierBackdropAndDisplayHz(
        int displayHz,
        int renderTier,
        Win32Interop.FenceVisualBackdrop backdrop,
        int expectedFps)
    {
        int actual = RenderPerformancePolicy.GetRecommendedAnimationFrameRate(displayHz, renderTier, backdrop);
        Assert.Equal(expectedFps, actual);
    }

    [Theory]
    [InlineData(60, 15.0)]
    [InlineData(120, 7.5)]
    [InlineData(144, 6.25)]
    [InlineData(240, 3.75)]
    [InlineData(360, 2.5)]
    public void ComputeMinFrameIntervalMs_TracksRefreshRateWithSafetyHeadroom(int displayHz, double expectedMs)
    {
        double intervalMs = RenderPerformancePolicy.ComputeMinFrameIntervalMs(displayHz);
        double fullFrameMs = 1000.0 / displayHz;
        Assert.True(intervalMs > 0.0 && intervalMs < fullFrameMs);
        Assert.Equal(expectedMs, intervalMs, precision: 2);
    }

    [Fact]
    public void GetMaxDisplayRefreshRateHz_ReturnsSanePositiveRefreshRate()
    {
        int hz = Win32Interop.GetMaxDisplayRefreshRateHz();
        Assert.InRange(hz, 24, 500);
    }

    [Fact]
    public void ShouldAnimateHoverTransition_DisabledOnSoftwareTierZero()
    {
        Assert.False(RenderPerformancePolicy.ShouldAnimateHoverTransition(0));
        Assert.True(RenderPerformancePolicy.ShouldAnimateHoverTransition(1));
        Assert.True(RenderPerformancePolicy.ShouldAnimateHoverTransition(2));
    }

    [Fact]
    public void GetDisplayRefreshRateHz_ReturnsSanePositiveRefreshRate()
    {
        int hz = Win32Interop.GetDisplayRefreshRateHz(IntPtr.Zero);
        Assert.InRange(hz, 24, 500);
    }

    [Fact]
    public void DesktopHookService_StartsTogglesAndStopsBackgroundMouseHookThreadCleanly()
    {
        using var service = new DesktopHookService
        {
            DoubleClickQuickHideEnabled = false
        };

        service.Start();
        Assert.False(service.IsMouseHookThreadRunning);

        service.DoubleClickQuickHideEnabled = true;
        Assert.True(service.IsMouseHookThreadRunning);

        service.DoubleClickQuickHideEnabled = false;
        Assert.False(service.IsMouseHookThreadRunning);

        service.DoubleClickQuickHideEnabled = true;
        Assert.True(service.IsMouseHookThreadRunning);

        service.Dispose();
        Assert.False(service.IsMouseHookThreadRunning);
    }
}
