using System;

namespace AIM9XMod.Logic
{
    public enum LoalPhase
    {
        /// <summary>Not tracking this missile (vanilla behaviour applies).</summary>
        Inactive,
        /// <summary>No lock; the seeker is scanning for a target.</summary>
        Searching,
        /// <summary>Seeker has a lock; LOAL scanning is idle but re-arm stays armed.</summary>
        Locked
    }

    /// <summary>
    /// Explicit state machine for a single MMR-S3 LOAL missile.
    ///
    ///   Inactive --Begin()--> Searching --OnLockAcquired()--> Locked
    ///   Locked --OnLockLost()--> Searching     (re-acquire while budget lasts)
    ///   * --OnLockLost() after budget--> Inactive  (vanilla guidance resumes)
    ///
    /// All time is passed in by the caller so transitions are unit testable and the
    /// scene-restart behaviour of Time.timeSinceLevelLoad cannot produce negative elapsed
    /// time inside the state itself.
    /// </summary>
    public sealed class LoalSearchState
    {
        public const float DefaultScanIntervalSeconds = 0.25f;

        public LoalPhase Phase { get; private set; }

        public float SearchStartTime { get; private set; }

        public float LastScanTime { get; private set; }

        public LoalSearchState()
        {
            Phase = LoalPhase.Inactive;
        }

        public bool IsActive
        {
            get { return Phase != LoalPhase.Inactive; }
        }

        public bool IsSearching
        {
            get { return Phase == LoalPhase.Searching; }
        }

        public bool IsLocked
        {
            get { return Phase == LoalPhase.Locked; }
        }

        /// <summary>Start (or restart) a search window from <paramref name="now"/>.</summary>
        public void Begin(float now)
        {
            Phase = LoalPhase.Searching;
            SearchStartTime = now;
            LastScanTime = 0f;
        }

        /// <summary>Seconds since the current search window started; never negative.</summary>
        public float SearchElapsed(float now)
        {
            float elapsed = now - SearchStartTime;
            return elapsed > 0f ? elapsed : 0f;
        }

        public bool IsWithinSearchBudget(float now, float searchBudgetSeconds)
        {
            if (Phase == LoalPhase.Inactive)
                return false;

            return SearchElapsed(now) <= searchBudgetSeconds;
        }

        public void OnLockAcquired()
        {
            if (Phase == LoalPhase.Inactive)
                return;

            Phase = LoalPhase.Locked;
        }

        /// <summary>
        /// Seeker lost its lock (terrain mask, target death, flare resolving, ...) while the
        /// missile is still tracked. Returns true when search was re-armed so the missile keeps
        /// steering and may re-acquire; returns false when the budget is spent, in which case
        /// the state goes Inactive and vanilla ballistic/destruct behaviour takes over.
        /// </summary>
        public bool OnLockLost(float now, float searchBudgetSeconds)
        {
            if (Phase == LoalPhase.Inactive)
                return false;

            if (!IsWithinSearchBudget(now, searchBudgetSeconds))
            {
                Phase = LoalPhase.Inactive;
                return false;
            }

            if (Phase != LoalPhase.Searching)
            {
                Phase = LoalPhase.Searching;
                LastScanTime = 0f;
            }

            return true;
        }

        /// <summary>Throttle candidate scans to one per <paramref name="intervalSeconds"/>.</summary>
        public bool TryBeginScan(float now, float intervalSeconds = DefaultScanIntervalSeconds)
        {
            if (Phase != LoalPhase.Searching)
                return false;

            if (now - LastScanTime < intervalSeconds)
                return false;

            LastScanTime = now;
            return true;
        }

        /// <summary>
        /// The terminal conditions vanilla IRSeeker.SlowChecks uses (minus the LOAL-only
        /// "targetOnLaunch &amp;&amp; targetUnit == null" rule that the mod neutralises).
        /// </summary>
        public static bool SelfDestructAllowed(bool engineOn, bool losingGround, bool missedTarget, float speed, float selfDestructSpeed)
        {
            if (engineOn)
                return false;

            return losingGround || missedTarget || speed < selfDestructSpeed;
        }
    }
}
