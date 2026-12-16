using System;

namespace AIM9XMod.Logic
{
    /// <summary>
    /// Geometry-aware reacquisition gate for IR missiles.
    ///
    /// Vanilla IRSeeker_OnTargetFlare decides whether a flare dupes the seeker by comparing an
    /// accumulating dazzle value against the signal the target presents to the seeker:
    ///
    ///     signal = IRTarget.intensity * (1 + AspectCoef) / (RangeCoef + BackgroundBrightness * 2)
    ///
    /// (IRSeeker.cs: num5 = IRTarget.intensity * (1f + num3) / (num + num4) with
    /// num3 = AspectCoef(vector), num = RangeCoef(distance), num4 = Clamp01(BackgroundBrightness) * 2.)
    ///
    /// This type reproduces that signal so the mod's reacquisition gate compares the same
    /// quantity vanilla uses: the target must present at least the signal it presented when
    /// the flare duped the seeker (aspect, range and background included), not merely a higher
    /// raw IR sum. All inputs are supplied by the caller so the maths stays testable outside
    /// the game; Unity-side sampling lives in Services/IrSignalProbe.cs.
    /// </summary>
    public static class RelockGate
    {
        /// <summary>
        /// Vanilla aspect weighting (IRSeeker.AspectCoef): 0.5x when the source's forward
        /// points at the seeker, 2.0x when it points away (seeker looking into the plume).
        /// <paramref name="dotFacingSeeker"/> = Dot(-sourceForward, missileToTarget),
        /// <paramref name="dotPointingAway"/> = Dot(sourceForward, missileToTarget).
        /// </summary>
        public static float ComputeAspectCoef(float dotFacingSeeker, float dotPointingAway)
        {
            return Clamp01(dotFacingSeeker) * 0.5f + Clamp01(dotPointingAway) * 2f;
        }

        /// <summary>
        /// Vanilla background brightness term (sun behind the target, cloud-occluded).
        /// The caller supplies the un-clamped term; vanilla clamps it and doubles it.
        /// </summary>
        public static float ComputeBackgroundTerm(float sunFacing, float cloudOcclusion, float sunBlue)
        {
            float brightness = Clamp01(sunFacing) * (1f - Clamp01(cloudOcclusion)) * sunBlue;
            return Clamp01(brightness) * 2f;
        }

        /// <summary>
        /// The signal the seeker sees for one IR source, identical to vanilla's dazzle check
        /// value. <paramref name="rangeCoef"/> comes from the seeker's serialized rangeFactor
        /// curve; <paramref name="backgroundTerm"/> is already clamped/doubled.
        /// </summary>
        public static float ComputeSignal(float sourceIntensity, float aspectCoef, float rangeCoef, float backgroundTerm)
        {
            if (sourceIntensity <= 0f)
                return 0f;

            float denominator = rangeCoef + backgroundTerm;
            if (denominator <= 0f)
                denominator = 0.0001f;

            return sourceIntensity * (1f + aspectCoef) / denominator;
        }

        /// <summary>
        /// Reacquisition is allowed once the candidate presents more signal than the recorded
        /// evasion threshold (same comparison direction as vanilla's dazzleAmount &gt; num5,
        /// inverted: the target has to out-shine the flare memory).
        /// </summary>
        public static bool IsRelockAllowed(float currentSignal, float thresholdSignal)
        {
            if (currentSignal <= 0f)
                return false;

            if (thresholdSignal <= 0f)
                return true;

            return currentSignal > thresholdSignal;
        }

        /// <summary>
        /// Fallback range factor when the seeker's rangeFactor curve cannot be read: vanilla
        /// passes distance / maxRange through that curve, and using the raw ratio keeps the
        /// term monotonic with distance instead of disabling it. Both the threshold sample and
        /// the reacquisition sample use the same fallback, so the gate stays consistent.
        /// </summary>
        public static float FallbackRangeCoef(float distance, float maxRange)
        {
            if (maxRange <= 0f)
                return 1f;

            float t = distance / maxRange;
            if (t < 0f)
                t = 0f;
            if (t > 1f)
                t = 1f;
            return t;
        }

        private static float Clamp01(float value)
        {
            if (value < 0f)
                return 0f;
            if (value > 1f)
                return 1f;
            return value;
        }
    }
}
