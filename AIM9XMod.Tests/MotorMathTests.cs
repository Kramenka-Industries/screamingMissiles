using AIM9XMod.Logic;

namespace AIM9XMod.Tests;

public class MotorMathTests
{
    [Fact]
    public void DeltaV_MatchesVanillaGetRemainingDeltaV()
    {
        // Missile.Motor.GetRemainingDeltaV: thrust * (fuelMass / burnRate) / ((mass + (mass - fuelMass)) / 2)
        // with burnRate = fuelMass / burnTime, so the middle term is burnTime.
        float thrust = 2750f, burnTime = 2f, fuelMass = 4f, launchMass = 100f;
        float expected = thrust * burnTime / ((launchMass + (launchMass - fuelMass)) * 0.5f);

        Assert.Equal(expected, MotorMath.DeltaV(thrust, burnTime, fuelMass, launchMass), 3);
    }

    [Fact]
    public void PreserveDeltaV_KeepsVanillaDeltaVForTunedBurnAndFuel()
    {
        float oThrust = 2750f, oBurn = 2f, oFuel = 4f, launchMass = 100f;
        float vanillaDeltaV = MotorMath.DeltaV(oThrust, oBurn, oFuel, launchMass);

        float thrust = 9999f;   // arbitrary requested thrust
        float burn = 4f;        // doubled burn time
        float fuel = 4f;        // same fuel -> delta-v must drop unless thrust is corrected

        MotorMath.PreserveDeltaV(ref thrust, ref burn, ref fuel, oThrust, oBurn, oFuel, launchMass);

        Assert.Equal(vanillaDeltaV, MotorMath.DeltaV(thrust, burn, fuel, launchMass), 3);
        Assert.Equal(4f, fuel, 3);
        Assert.Equal(4f, burn, 3);
        Assert.True(thrust < 2750f); // longer burn needs less thrust for the same impulse per mass
    }

    [Fact]
    public void PreserveDeltaV_LeavesValuesUntouchedForUnusableOriginalMotor()
    {
        float thrust = 500f, burn = 1f, fuel = 2f;
        MotorMath.PreserveDeltaV(ref thrust, ref burn, ref fuel, 0f, 0f, 0f, 100f);

        Assert.Equal(500f, thrust, 3);
        Assert.Equal(1f, burn, 3);
        Assert.Equal(2f, fuel, 3);
    }

    [Theory]
    [InlineData(40f, 100f, 40f)]
    [InlineData(95f, 100f, 90f)]
    [InlineData(-5f, 100f, 0f)]
    [InlineData(10f, 0f, 10f)]
    public void ClampFuelMass_KeepsDryAirframeMassPositive(float requested, float launchMass, float expected)
    {
        Assert.Equal(expected, MotorMath.ClampFuelMass(requested, launchMass), 3);
    }

    [Fact]
    public void ThrustForDeltaV_IsInverseOfDeltaV()
    {
        const float deltaV = 116.4f;
        float thrust = MotorMath.ThrustForDeltaV(deltaV, 2.2f, 40f, 220f);
        Assert.Equal(deltaV, MotorMath.DeltaV(thrust, 2.2f, 40f, 220f), 3);
    }
}
