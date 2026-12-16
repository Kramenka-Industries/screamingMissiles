using System;

namespace AIM9XMod.Logic
{
    /// <summary>
    /// Motor tuning maths for IR missiles.
    ///
    /// Vanilla Missile.Motor uses burnRate = fuelMass / burnTime and spends it against the
    /// rigidbody mass, so the delivered delta-v of one burn is
    ///     thrust * burnTime / ((mass + (mass - fuelMass)) / 2)
    /// (identical to Missile.Motor.GetRemainingDeltaV).
    ///
    /// Because the HUD range ladder and the AI firing envelope read CalcRange/CalcDeltaV from
    /// the *prefab* (which the mod must not mutate), rewriting thrust, burn time and fuel mass
    /// independently silently invalidates every range readout and can make the airframe lighter
    /// than its own fuel. These helpers keep the delivered delta-v equal to vanilla for the
    /// requested fuel mass / burn time by solving for thrust.
    /// </summary>
    public static class MotorMath
    {
        /// <summary>Minimum fraction of launch mass the dry airframe must keep.</summary>
        public const float MinDryMassFraction = 0.1f;

        /// <summary>Vanilla single-burn delta-v formula.</summary>
        public static float DeltaV(float thrust, float burnTime, float fuelMass, float launchMass)
        {
            if (thrust <= 0f || burnTime <= 0f || launchMass <= 0f)
                return 0f;

            float avgMass = AverageMass(launchMass, fuelMass);
            if (avgMass <= 0f)
                return 0f;

            return thrust * burnTime / avgMass;
        }

        /// <summary>Thrust required to deliver <paramref name="deltaV"/> for the given burn and fuel.</summary>
        public static float ThrustForDeltaV(float deltaV, float burnTime, float fuelMass, float launchMass)
        {
            if (deltaV <= 0f || burnTime <= 0f || launchMass <= 0f)
                return 0f;

            float avgMass = AverageMass(launchMass, fuelMass);
            if (avgMass <= 0f)
                return 0f;

            return deltaV * avgMass / burnTime;
        }

        /// <summary>
        /// Clamp a requested fuel mass so the airframe keeps a positive dry mass.
        /// </summary>
        public static float ClampFuelMass(float requestedFuelMass, float launchMass)
        {
            if (requestedFuelMass <= 0f)
                return 0f;

            if (launchMass <= 0f)
                return requestedFuelMass;

            float maxFuel = launchMass * (1f - MinDryMassFraction);
            return requestedFuelMass > maxFuel ? maxFuel : requestedFuelMass;
        }

        /// <summary>
        /// Rewrite <paramref name="thrust"/> so the tuned motor delivers the same delta-v as
        /// the original motor, while honouring the requested burn time and fuel mass.
        /// Leaves the inputs untouched when the original motor has no usable delta-v.
        /// </summary>
        public static void PreserveDeltaV(
            ref float thrust,
            ref float burnTime,
            ref float fuelMass,
            float originalThrust,
            float originalBurnTime,
            float originalFuelMass,
            float launchMass)
        {
            float originalDeltaV = DeltaV(originalThrust, originalBurnTime, originalFuelMass, launchMass);
            if (originalDeltaV <= 0f)
                return;

            if (burnTime < 0.01f)
                burnTime = 0.01f;

            fuelMass = ClampFuelMass(fuelMass, launchMass);

            float derivedThrust = ThrustForDeltaV(originalDeltaV, burnTime, fuelMass, launchMass);
            if (derivedThrust > 0f)
                thrust = derivedThrust;
        }

        private static float AverageMass(float launchMass, float fuelMass)
        {
            float dryMass = launchMass - fuelMass;
            return (launchMass + dryMass) * 0.5f;
        }
    }
}
