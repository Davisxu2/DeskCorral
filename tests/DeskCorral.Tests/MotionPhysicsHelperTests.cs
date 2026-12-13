using DeskCorral.Services;

namespace DeskCorral.Tests;

public sealed class MotionPhysicsHelperTests
{
    [Fact]
    public void Damp_IsFrameRateIndependentAcross60Hz144HzAnd240Hz()
    {
        static double Simulate(int hz, double totalSeconds, double lambda)
        {
            double value = 0.0;
            double dt = 1.0 / hz;
            int steps = (int)Math.Round(totalSeconds * hz);
            for (int i = 0; i < steps; i++)
            {
                value = MotionPhysicsHelper.Damp(value, 100.0, lambda, dt);
            }
            return value;
        }

        double at60 = Simulate(60, 0.25, 18.0);
        double at144 = Simulate(144, 0.25, 18.0);
        double at240 = Simulate(240, 0.25, 18.0);

        Assert.InRange(Math.Abs(at60 - at144), 0.0, 0.05);
        Assert.InRange(Math.Abs(at144 - at240), 0.0, 0.05);
    }

    [Fact]
    public void Damp_HandlesZeroNegativeAndNonFiniteDeltaTimeSafely()
    {
        Assert.Equal(10.0, MotionPhysicsHelper.Damp(10.0, 100.0, 18.0, 0.0));
        Assert.Equal(10.0, MotionPhysicsHelper.Damp(10.0, 100.0, 18.0, -0.016));
        Assert.Equal(10.0, MotionPhysicsHelper.Damp(10.0, 100.0, 18.0, double.NaN));
        Assert.Equal(10.0, MotionPhysicsHelper.Damp(10.0, 100.0, 18.0, double.PositiveInfinity));
    }

    [Theory]
    [InlineData(0, 60)]
    [InlineData(59, 60)]
    [InlineData(60, 60)]
    [InlineData(74, 75)]
    [InlineData(89, 90)]
    [InlineData(119, 120)]
    [InlineData(143, 144)]
    [InlineData(144, 144)]
    [InlineData(164, 165)]
    [InlineData(179, 180)]
    [InlineData(239, 240)]
    [InlineData(299, 300)]
    [InlineData(359, 360)]
    [InlineData(479, 480)]
    public void NormalizeRefreshRateHz_SnapsNtscNominalRates(int rawHz, int expectedHz)
    {
        Assert.Equal(expectedHz, MotionPhysicsHelper.NormalizeRefreshRateHz(rawHz));
    }

    [Fact]
    public void ComputeNextScrollTarget_ScalesByWheelLinesAndClampsWithinExtent()
    {
        // Wheel down (negative delta) moves offset down by DefaultWheelScrollStepDip at 3 lines
        double down = MotionPhysicsHelper.ComputeNextScrollTarget(
            baseTargetOffset: 0,
            wheelDelta: -120,
            scrollableExtent: 500,
            wheelLines: 3.0);
        Assert.Equal(MotionPhysicsHelper.DefaultWheelScrollStepDip, down, precision: 3);

        // 6 wheel lines doubles the per-notch travel distance
        double downFast = MotionPhysicsHelper.ComputeNextScrollTarget(
            baseTargetOffset: 0,
            wheelDelta: -120,
            scrollableExtent: 500,
            wheelLines: 6.0);
        Assert.Equal(MotionPhysicsHelper.DefaultWheelScrollStepDip * 2.0, downFast, precision: 3);

        // Clamp cleanly to [0, scrollableExtent]
        double bottom = MotionPhysicsHelper.ComputeNextScrollTarget(480, -240, 500, 3.0);
        double top = MotionPhysicsHelper.ComputeNextScrollTarget(10, 240, 500, 3.0);
        double zeroExtent = MotionPhysicsHelper.ComputeNextScrollTarget(10, -120, 0, 3.0);
        Assert.Equal(500.0, bottom);
        Assert.Equal(0.0, top);
        Assert.Equal(0.0, zeroExtent);
    }

    [Fact]
    public void ResolveScrollBaseOffset_AccumulatesSameDirectionAndReversesImmediately()
    {
        // Scrolling down while already gliding down: continue accumulating from targetOffset
        Assert.Equal(260.0, MotionPhysicsHelper.ResolveScrollBaseOffset(100.0, 260.0, wheelDelta: -120, isAnimating: true));

        // Scrolling up while still gliding down: cancel stale momentum and pivot immediately from currentOffset
        Assert.Equal(100.0, MotionPhysicsHelper.ResolveScrollBaseOffset(100.0, 260.0, wheelDelta: 120, isAnimating: true));

        // Idle scroll always anchors at currentOffset
        Assert.Equal(100.0, MotionPhysicsHelper.ResolveScrollBaseOffset(100.0, 260.0, wheelDelta: -120, isAnimating: false));
    }

    [Fact]
    public void SelectScrollDampingLambda_UsesTighterTrackingForPrecisionTouchpadDeltas()
    {
        double precisionLambda = MotionPhysicsHelper.SelectScrollDampingLambda(18);
        double notchedWheelLambda = MotionPhysicsHelper.SelectScrollDampingLambda(-120);

        Assert.True(precisionLambda > notchedWheelLambda);
    }

    [Fact]
    public void EaseOutCubic_IsMonotonicAndBounded()
    {
        Assert.Equal(0.0, MotionPhysicsHelper.EaseOutCubic(-0.2));
        Assert.Equal(0.0, MotionPhysicsHelper.EaseOutCubic(0.0));
        Assert.Equal(0.875, MotionPhysicsHelper.EaseOutCubic(0.5), precision: 6);
        Assert.Equal(1.0, MotionPhysicsHelper.EaseOutCubic(1.0));
        Assert.Equal(1.0, MotionPhysicsHelper.EaseOutCubic(1.5));
    }
}
