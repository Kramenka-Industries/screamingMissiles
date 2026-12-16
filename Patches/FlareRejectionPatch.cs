using HarmonyLib;
using UnityEngine;

namespace AIM9XMod.Patches
{
    [HarmonyPatch]
    public static class FlareRejectionPatch
    {
        [HarmonyPatch(typeof(IRSeeker), "Initialize")]
        [HarmonyPostfix]
        public static void IRSeeker_Initialize_Postfix(IRSeeker __instance)
        {
            var t = Traverse.Create(__instance);
            var missile = t.Field("missile").GetValue<Missile>();
            if (missile == null)
            {
                return;
            }

            // patch flare rejection factor
            float flareRejection = Plugin.GetFlareRejection(Plugin.WeaponKey(missile));
            Plugin.Log.LogDebug($"[LOAL] Flare rejection {t.Field("flareRejection").GetValue<float>()}->{flareRejection}");
            t.Field("flareRejection").SetValue(flareRejection);
        }
    }
}