using AIM9XMod.Logic;
using HarmonyLib;
using UnityEngine;

namespace AIM9XMod.Services
{
    /// <summary>
    /// Samples the vanilla dazzle-check geometry for one IR source so the reacquisition gate can
    /// compare like-for-like with what fooled the seeker.
    ///
    /// Mirrors IRSeeker's private helpers:
    ///   RangeCoef(distance)        = rangeFactor.Evaluate(distance / weaponInfo.maxRange)
    ///   AspectCoef(targetVector)   = Clamp01(Dot(-src.forward, v)) * 0.5 + Clamp01(Dot(src.forward, v)) * 2
    ///   BackgroundBrightness(v)    = Clamp01(Dot(v, -sun.forward)) * (1 - cloudOcclusion(missilePos)) * sun.color.b
    /// where v is the normalized missile-to-source direction.
    /// </summary>
    internal static class IrSignalProbe
    {
        private static readonly AccessTools.FieldRef<IRSeeker, AnimationCurve> RangeFactorRef =
            AccessTools.FieldRefAccess<IRSeeker, AnimationCurve>("rangeFactor");

        private static bool _rangeCurveUnavailable;

        /// <summary>
        /// Signal the seeker would see for <paramref name="source"/> at the given intensity.
        /// Returns 0 when the source or geometry cannot be sampled.
        /// </summary>
        public static float ComputeSignal(IRSeeker seeker, Missile missile, IRSource source, float intensity)
        {
            if (seeker == null || missile == null || source == null || source.transform == null)
                return 0f;

            Vector3 missilePos = missile.transform.position;
            Vector3 sourcePos = source.transform.position;
            Vector3 sourceForward = source.transform.forward;

            Vector3 toTarget = sourcePos - missilePos;
            float distance = toTarget.magnitude;
            if (distance < 0.01f)
                return 0f;

            Vector3 dir = toTarget / distance;

            float dotFacingSeeker = Vector3.Dot(-sourceForward, dir);
            float dotPointingAway = Vector3.Dot(sourceForward, dir);
            float aspectCoef = RelockGate.ComputeAspectCoef(dotFacingSeeker, dotPointingAway);

            float maxRange = 1000f;
            try
            {
                WeaponInfo info = missile.GetWeaponInfo();
                if (info != null && info.targetRequirements.maxRange > 0f)
                    maxRange = info.targetRequirements.maxRange;
            }
            catch (System.Exception)
            {
            }

            float rangeCoef = EvaluateRangeCoef(seeker, distance, maxRange);

            float sunFacing = 0f;
            float cloudOcclusion = 0f;
            float sunBlue = 0f;
            SampleEnvironment(missilePos, dir, out sunFacing, out cloudOcclusion, out sunBlue);
            float backgroundTerm = RelockGate.ComputeBackgroundTerm(sunFacing, cloudOcclusion, sunBlue);

            return RelockGate.ComputeSignal(intensity, aspectCoef, rangeCoef, backgroundTerm);
        }

        private static float EvaluateRangeCoef(IRSeeker seeker, float distance, float maxRange)
        {
            if (!_rangeCurveUnavailable)
            {
                try
                {
                    AnimationCurve curve = RangeFactorRef(seeker);
                    if (curve != null && curve.length > 0)
                        return curve.Evaluate(distance / maxRange);
                }
                catch (System.Exception)
                {
                    _rangeCurveUnavailable = true;
                    Plugin.Log?.LogWarning(
                        "[Relock] IRSeeker.rangeFactor unavailable — using distance/maxRange as the range term.");
                }
            }

            return RelockGate.FallbackRangeCoef(distance, maxRange);
        }

        private static void SampleEnvironment(Vector3 missilePos, Vector3 dir, out float sunFacing, out float cloudOcclusion, out float sunBlue)
        {
            sunFacing = 0f;
            cloudOcclusion = 0f;
            sunBlue = 0f;

            try
            {
                LevelInfo level = NetworkSceneSingleton<LevelInfo>.i;
                if (level == null)
                    return;

                cloudOcclusion = level.GetCloudOcclusion(missilePos);

                Light sun = level.sun;
                if (sun != null)
                {
                    sunFacing = Vector3.Dot(dir, -sun.transform.forward);
                    sunBlue = sun.color.b;
                }
            }
            catch (System.Exception)
            {
            }
        }
    }
}
