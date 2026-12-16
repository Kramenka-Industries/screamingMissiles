using System;
using System.Reflection;
using HarmonyLib;

namespace AIM9XMod.Patches
{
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
            if (!Plugin.EnableEnhancedTurning.Value) return;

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
            Plugin.Log?.LogDebug(
                    $"[Motor] {weaponKey} Thrust {oThrust}->{newThrust}, BurnTime {oBurn}->{newBurn}, FuelMass {oFuel}->{newFuel}");

            ThrustRef(motor) = newThrust;
            BurnTimeRef(motor) = newBurn;
            FuelMassRef(motor) = newFuel;
        }
    }
}
