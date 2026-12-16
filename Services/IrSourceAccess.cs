using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace AIM9XMod.Services
{
    /// <summary>
    /// Cached access to <c>Unit.IRSources</c> and the derived heat helpers.
    ///
    /// The previous implementation called <c>Traverse.Create(unit).Field("IRSources")</c> for
    /// every unit on every frame (seeker cue scan, flare-in-cone check, LOAL scan, peak IR
    /// tracking). A Harmony FieldRefAccess delegate resolves the field once and is a plain
    /// field read afterwards. Falls back to Traverse if the field ever disappears so a game
    /// update degrades instead of throwing.
    /// </summary>
    internal static class IrSourceAccess
    {
        private static readonly AccessTools.FieldRef<Unit, List<IRSource>> IRSourcesRef =
            AccessTools.FieldRefAccess<Unit, List<IRSource>>("IRSources");

        private static bool _useTraverse;

        public static List<IRSource> GetSources(Unit unit)
        {
            if (unit == null)
                return null;

            if (!_useTraverse)
            {
                try
                {
                    return IRSourcesRef(unit);
                }
                catch (Exception)
                {
                    _useTraverse = true;
                    Plugin.Log?.LogWarning(
                        "[Perf] Unit.IRSources fast access failed — falling back to reflection for IR source reads.");
                }
            }

            try
            {
                return Traverse.Create(unit).Field("IRSources").GetValue<List<IRSource>>();
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>Total IR intensity of a unit, ignoring flare sources.</summary>
        public static float GetTotalIntensity(Unit unit)
        {
            List<IRSource> sources = GetSources(unit);
            if (sources == null)
                return 0f;

            float total = 0f;
            for (int i = 0; i < sources.Count; i++)
            {
                IRSource source = sources[i];
                if (source != null && !source.flare)
                    total += source.intensity;
            }

            return total;
        }

        /// <summary>True when the unit currently has at least one flare IR source.</summary>
        public static bool HasFlareSource(Unit unit)
        {
            List<IRSource> sources = GetSources(unit);
            if (sources == null)
                return false;

            for (int i = 0; i < sources.Count; i++)
            {
                IRSource source = sources[i];
                if (source != null && source.flare)
                    return true;
            }

            return false;
        }

        /// <summary>
        /// Deterministic pick of the unit's brightest non-flare IR source. Unit.GetIRSource()
        /// returns a random entry (flares included), which is useless for scoring a candidate.
        /// </summary>
        public static IRSource GetStrongestNonFlareSource(Unit unit)
        {
            List<IRSource> sources = GetSources(unit);
            if (sources == null)
                return null;

            IRSource best = null;
            float bestIntensity = 0f;

            for (int i = 0; i < sources.Count; i++)
            {
                IRSource source = sources[i];
                if (source == null || source.flare || source.transform == null)
                    continue;

                if (source.intensity > bestIntensity)
                {
                    bestIntensity = source.intensity;
                    best = source;
                }
            }

            return best;
        }
    }
}
