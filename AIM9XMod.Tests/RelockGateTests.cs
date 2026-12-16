using AIM9XMod.Logic;

namespace AIM9XMod.Tests;

public class RelockGateTests
{
    [Theory]
    [InlineData(1f, 0f, 0.5f)]     // source forward points at the seeker: 0.5x term only
    [InlineData(0f, 1f, 2f)]       // source forward points away (seeker sees into the plume): 2.0x
    [InlineData(1f, 1f, 2.5f)]     // both dots positive (vanilla adds them)
    [InlineData(-1f, 0f, 0f)]      // clamped away
    public void ComputeAspectCoef_MatchesVanillaAspectCoef(float dotFacingSeeker, float dotPointingAway, float expected)
    {
        Assert.Equal(expected, RelockGate.ComputeAspectCoef(dotFacingSeeker, dotPointingAway), 3);
    }

    [Fact]
    public void ComputeBackgroundTerm_ClampsBrightnessThenDoubles()
    {
        // Bright sun behind the target, no cloud: 1 * 1 * 1 = 1 -> doubled = 2
        Assert.Equal(2f, RelockGate.ComputeBackgroundTerm(1f, 0f, 1f), 3);

        // Fully cloud-occluded: 0
        Assert.Equal(0f, RelockGate.ComputeBackgroundTerm(1f, 1f, 1f), 3);

        // Target in front of the sun (negative dot): clamped to 0
        Assert.Equal(0f, RelockGate.ComputeBackgroundTerm(-1f, 0f, 1f), 3);

        // Partially lit: 0.5 brightness, then doubled
        Assert.Equal(1f, RelockGate.ComputeBackgroundTerm(0.5f, 0f, 1f), 3);
    }

    [Fact]
    public void ComputeSignal_ReproducesVanillaDazzleDenominator()
    {
        // vanilla: num5 = intensity * (1 + aspectCoef) / (rangeCoef + background*2)
        const float intensity = 1.5f, aspectCoef = 2.0f, rangeCoef = 0.4f, backgroundTerm = 0.6f;
        float expected = intensity * (1f + aspectCoef) / (rangeCoef + backgroundTerm);

        Assert.Equal(expected, RelockGate.ComputeSignal(intensity, aspectCoef, rangeCoef, backgroundTerm), 3);
    }

    [Fact]
    public void ComputeSignal_IsZeroForZeroIntensityAndSafeForZeroDenominator()
    {
        Assert.Equal(0f, RelockGate.ComputeSignal(0f, 2f, 0.5f, 0.5f), 3);
        Assert.True(RelockGate.ComputeSignal(1f, 0f, 0f, 0f) > 0f);
    }

    [Fact]
    public void ComputeSignal_HighAspectAtCloseRangeOutweighsLowAspectAtRange()
    {
        float highAspectClose = RelockGate.ComputeSignal(1f, 2f, 0.2f, 0f);
        float lowAspectFar = RelockGate.ComputeSignal(1f, 0.5f, 0.9f, 0f);

        Assert.True(highAspectClose > lowAspectFar);
    }

    [Theory]
    [InlineData(1.0f, 0.5f, true)]   // brighter signal after the flare: relock allowed
    [InlineData(0.5f, 0.5f, false)]  // equal: still blocked
    [InlineData(0.4f, 0.5f, false)]  // dimmer: blocked
    [InlineData(0f, 0.5f, false)]    // no signal: blocked
    [InlineData(0.2f, 0f, true)]     // no recorded threshold: allowed
    public void IsRelockAllowed_RequiresCurrentSignalAboveThreshold(float current, float threshold, bool expected)
    {
        Assert.Equal(expected, RelockGate.IsRelockAllowed(current, threshold));
    }

    [Fact]
    public void IsRelockAllowed_BetterGeometryUnblocksWhileWorseGeometryStaysBlocked()
    {
        // Signal captured at evasion.
        float threshold = RelockGate.ComputeSignal(1.0f, 0.5f, 0.6f, 0.2f);

        // Same heat but better aspect and closer: relock.
        float betterGeometry = RelockGate.ComputeSignal(1.0f, 2.0f, 0.3f, 0.2f);
        Assert.True(RelockGate.IsRelockAllowed(betterGeometry, threshold));

        // Same heat at longer range: still blocked.
        float worseGeometry = RelockGate.ComputeSignal(1.0f, 0.5f, 0.9f, 0.2f);
        Assert.False(RelockGate.IsRelockAllowed(worseGeometry, threshold));
    }

    [Theory]
    [InlineData(0f, 1000f, 0f)]
    [InlineData(500f, 1000f, 0.5f)]
    [InlineData(2000f, 1000f, 1f)]
    [InlineData(100f, 0f, 1f)]
    public void FallbackRangeCoef_ClampsDistanceRatio(float distance, float maxRange, float expected)
    {
        Assert.Equal(expected, RelockGate.FallbackRangeCoef(distance, maxRange), 3);
    }
}
