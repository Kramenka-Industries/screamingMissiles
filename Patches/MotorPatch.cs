using System;
using System.Reflection;
using AIM9XMod.Logic;
using HarmonyLib;

namespace AIM9XMod.Patches
{
    /// <summary>
    /// Retunes IR missile motors from config.
    ///
    /// The tuning is applied to the spawned missile only (the prefab stays vanilla so the HUD
    /// range ladder and AI firing envelope keep the numbers vanilla CalcRange/CalcDeltaV
    /// produce). With PreserveDeltaV enabled the configured fuel mass and burn time are kept
    /// and the thrust is solved so the motor delivers vanilla delta-v, which keeps the prefab
    /// based range readouts accurate.
    /// </summary>
    [HarmonyPatch]
    public static class EnhancedMotorPatch
    {
        private static readonly FieldInfo MotorsField =
            AccessTools.Field(typeof(Missile), "motors");

        private static readonly Type MotorType =
            AccessTools.Inner(typeof(Missile), "Motor");

        private static readonly AccessTools.FieldRef<object, float> ThrustRef =
            AccessTools.FieldRefAccess<float>(MotorType, "thrust");

        private static readonly AccessTools.FieldRef<object, float> BurnTimeRef =
            AccessTools.FieldRefAccess<float>(MotorType, "burnTime");

        private static readonly AccessTools.FieldRef<object, float> FuelMassRef =
            AccessTools.FieldRefAccess<float>(MotorType, "fuelMass");

        [HarmonyPatch(typeof(Missile), "StartMissile")]
        [HarmonyPostfix]
        public static void Missile_StartMissile_Postfix(Missile __instance)
        {
            if (Plugin.EnableMotorTuning == null || !Plugin.EnableMotorTuning.Value)
                return;

            // Check if this missile has an IR seeker
            var seeker = __instance.gameObject.GetComponent<IRSeeker>();
            if (seeker == null) return;

            if (!(MotorsField.GetValue(__instance) is Array motors) || motors.Length == 0)
                return;

            object motor = motors.GetValue(0);
            if (motor == null)
                return;

            string weaponKey = Plugin.WeaponKey(__instance);
            float newThrust;
            float newBurn;
            float newFuel;
            Plugin.GetMotorTuning(weaponKey, out newThrust, out newBurn, out newFuel);

            float oThrust = ThrustRef(motor);
            float oBurn = BurnTimeRef(motor);
            float oFuel = FuelMassRef(motor);

            float launchMass = 0f;
            try
            {
                launchMass = __instance.rb != null ? __instance.rb.mass : 0f;
            }
            catch (Exception)
            {
                launchMass = 0f;
            }

            if (Plugin.PreserveMotorDeltaV != null && Plugin.PreserveMotorDeltaV.Value && launchMass > 0f)
            {
                float requestedThrust = newThrust;
                MotorMath.PreserveDeltaV(
                    ref newThrust, ref newBurn, ref newFuel,
                    oThrust, oBurn, oFuel, launchMass);

                if (Math.Abs(newThrust - requestedThrust) > 0.5f)
                {
                    Plugin.Log?.LogDebug(
                        $"[Motor] {weaponKey} thrust {newThrust:F0}N derived from config {requestedThrust:F0}N " +
                        $"to keep delta-v constant (fuel {newFuel:F1}kg, burn {newBurn:F2}s, launch mass {launchMass:F1}kg).");
                }
            }
            else
            {
                float clampedFuel = MotorMath.ClampFuelMass(newFuel, launchMass);
                if (clampedFuel < newFuel)
                {
                    Plugin.Log?.LogWarning(
                        $"[Motor] {weaponKey} fuel mass {newFuel:F1}kg exceeds airframe capacity at {launchMass:F1}kg launch mass — clamped to {clampedFuel:F1}kg.");
                    newFuel = clampedFuel;
                }
            }

            Plugin.Log?.LogDebug(
                $"[Motor] {weaponKey} Thrust {oThrust}->{newThrust}, BurnTime {oBurn}->{newBurn}, FuelMass {oFuel}->{newFuel}");

            ThrustRef(motor) = newThrust;
            BurnTimeRef(motor) = newBurn;
            FuelMassRef(motor) = newFuel;
        }
    }
}
