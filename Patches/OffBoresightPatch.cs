using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace AIM9XMod.Patches
{
    /// <summary>
    /// Patches the HUD and AI to allow IR missile launches up to 180°.
    /// The firing gate uses FiringGateAngle (180°) so you can launch at targets behind you.
    /// The seeker itself is limited to OffBoresightAngle (90°) — launches beyond 90° go
    /// out in LOAL mode and the missile must turn to acquire the target within its seeker cone.
    /// </summary>
    [HarmonyPatch]
    public static class OffBoresightPatch
    {
        /// <summary>
        /// Original targetRequirements of every WeaponInfo asset the AI prefix widened.
        /// The AI gate lives on the shared ScriptableObject asset (both teams, all aircraft),
        /// so the write is snapshotted and restored when the mod unloads or the scene changes
        /// instead of being applied permanently.
        /// </summary>
        private static readonly Dictionary<int, KeyValuePair<WeaponInfo, TargetRequirements>> OriginalRequirements
            = new Dictionary<int, KeyValuePair<WeaponInfo, TargetRequirements>>();

        /// <summary>
        /// Patch HUDMissileState.SetHUDWeaponState to widen the firing gate for IR weapons.
        /// Uses FiringGateAngle (180°) so the HUD won't show "OUT OF ARC" for rear targets.
        ///
        /// The missile family must be resolved from the WeaponInfo asset: __instance is the
        /// HUD widget instantiated by CombatHUD.ShowWeaponStation and its GameObject is always
        /// named after the UI prefab ("MissileUI(Clone)"), which never resolves to a family.
        /// </summary>
        [HarmonyPatch(typeof(HUDMissileState), "SetHUDWeaponState")]
        [HarmonyPostfix]
        public static void HUDMissileState_SetHUDWeaponState_Postfix(HUDMissileState __instance, WeaponStation weaponStation)
        {
            if (!Plugin.EnableHighOffBoresight.Value) return;
            if (weaponStation == null) return;

            var info = weaponStation.WeaponInfo;
            if (info == null) return;

            if (info.targetRequirements.minIR <= 0f) return;

            var field = AccessTools.Field(typeof(HUDMissileState), "minAlignment");
            if (field != null)
            {
                float firingAngle = Plugin.GetFiringGateAngle(Plugin.WeaponKey(info));
                field.SetValue(__instance, firingAngle);
            }
        }

        /// <summary>
        /// Patch CombatAI.AnalyzeTarget to allow AI to fire IR missiles at wider angles.
        /// AI uses the seeker angle (90°) since AI missiles don't benefit from view-slaving.
        ///
        /// New full signature: AnalyzeTarget(WeaponStation, Unit, TrackingInfo, float armorTierOffset = 0.0f, float targetDistance = 1000f, bool mobile = false)
        /// Only one overload exists, so name-based [HarmonyPatch] resolution works without specifying parameter types.
        /// The prefix only declares WeaponStation (Harmony allows parameter subset).
        ///
        /// QOL compatibility: The QOL mod's WeaponVariantModifier may create duplicate
        /// MissileDefinition objects and modify WeaponInfo.targetRequirements for custom
        /// weapon variants. This prefix reads targetRequirements at patch time (not cached),
        /// so any QOL modifications to targetRequirements are naturally picked up.
        /// </summary>
        [HarmonyPatch(typeof(CombatAI), "AnalyzeTarget")]
        [HarmonyPrefix]
        public static void CombatAI_AnalyzeTarget_Prefix(WeaponStation weaponStation)
        {
            if (!Plugin.EnableHighOffBoresight.Value) return;
            if (weaponStation == null) return;

            var info = weaponStation.WeaponInfo;
            if (info == null || info.targetRequirements.minIR <= 0f) return;

            float offAngle = Plugin.GetOffBoresightAngle(Plugin.WeaponKey(info));

            var reqs = info.targetRequirements;
            int id = info.GetInstanceID();

            TargetRequirements original = reqs;
            KeyValuePair<WeaponInfo, TargetRequirements> tracked;
            if (OriginalRequirements.TryGetValue(id, out tracked))
                original = tracked.Value;

            float desired = Mathf.Max(original.minAlignment, offAngle);
            if (Mathf.Approximately(reqs.minAlignment, desired))
                return;

            if (!OriginalRequirements.ContainsKey(id))
                OriginalRequirements[id] = new KeyValuePair<WeaponInfo, TargetRequirements>(info, original);

            reqs.minAlignment = desired;
            info.targetRequirements = reqs;
        }

        /// <summary>
        /// Restore every WeaponInfo asset this patch widened. Called when the mod unloads and
        /// when the scene changes, so no shared asset keeps modded values across missions.
        /// </summary>
        public static void RestoreAll()
        {
            if (OriginalRequirements.Count == 0)
                return;

            foreach (var pair in OriginalRequirements)
            {
                var info = pair.Value.Key;
                if (info == null)
                    continue;

                info.targetRequirements = pair.Value.Value;
            }

            OriginalRequirements.Clear();
        }
    }
}
