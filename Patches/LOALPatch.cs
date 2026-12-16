using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using AIM9XMod.Services;
using AIM9XMod.Logic;
using System.Reflection;

namespace AIM9XMod.Patches
{
    /// <summary>
    /// Implements Lock-On After Launch (LOAL) for IR missiles.
    /// 
    /// In vanilla, if an IR missile loses lock or is launched without one, it drifts
    /// on its last known heading with accumulating error until self-destruct.
    /// 
    /// With LOAL, the seeker actively scans for IR-emitting targets within its search
    /// cone during flight. If it finds one with LOS and within the cone, it acquires
    /// lock and begins tracking — just like the AIM-9X Block II datalink capability.
    /// 
    /// Flare evasion memory: when a target successfully decoys the seeker with flares,
    /// the seeker records a relock threshold. By default, this is the aircraft's IR
    /// output at the moment of evasion — so maintaining or reducing throttle keeps you
    /// safe. With UsePeakIRThreshold enabled, the threshold is instead the highest IR
    /// the missile ever observed while tracking that unit — a stricter standard that
    /// requires the aircraft to exceed its historical peak to be reacquired.
    /// </summary>
    [HarmonyPatch]
    public static class LOALPatch
    {
        // Explicit per-missile LOAL state machine (Inactive / Searching / Locked).
        private static readonly Dictionary<int, LoalSearchState> loalStates
            = new Dictionary<int, LoalSearchState>();

        // Peak *signal* (vanilla dazzle value, see RelockGate) observed per unit while the
        // seeker had active lock. Only used when UsePeakIRThreshold is enabled.
        // Key: missile instance ID -> Dictionary of (unit PersistentID -> peak signal)
        private static readonly Dictionary<int, Dictionary<PersistentID, float>> peakObservedSignal
            = new Dictionary<int, Dictionary<PersistentID, float>>();

        // Units that successfully evaded each missile via flares, mapped to the signal the
        // missile must see again before it may relock. The signal is the vanilla dazzle-check
        // value (IR intensity scaled by aspect, range curve and background) sampled at the
        // moment of evasion, or the peak observed signal when UsePeakIRThreshold is enabled.
        // Key: missile instance ID -> Dictionary of (evaded unit PersistentID -> signal threshold)
        private static readonly Dictionary<int, Dictionary<PersistentID, float>> flareEvadedSignals
            = new Dictionary<int, Dictionary<PersistentID, float>>();

        // Preferred LOAL target assignment per missile, seeded from CombatHUD.targetList
        // at launch to support ripple-shot distribution across multiple locked targets.
        private static readonly Dictionary<int, PersistentID> preferredTargetByMissileId
            = new Dictionary<int, PersistentID>();

        // Round-robin cursor per owner aircraft.
        private static readonly Dictionary<PersistentID, int> nextPreferredTargetIndexByOwner
            = new Dictionary<PersistentID, int>();

        // Unit whose onAddIRSource event currently holds the seeker's flare callback.
        // Vanilla IRSeeker.Initialize subscribes the callback and LoseLock unsubscribes it;
        // because the mod can drop/switch lock targets itself we must keep this in sync,
        // otherwise IRSeeker_OnTargetFlare fires with a null IRTarget (NRE inside AddIRSource)
        // or a stale target keeps dazzling the seeker after LOAL re-acquisition.
        private static readonly Dictionary<int, Unit> flareSubscribedUnit = new Dictionary<int, Unit>();

        // Cached Action<IRSource> delegate bound to the seeker instance, keyed by missile instance ID.
        private static readonly Dictionary<int, Action<IRSource>> flareHandlers = new Dictionary<int, Action<IRSource>>();

        private static readonly FieldInfo HudTargetListField = typeof(CombatHUD).GetField(
            "targetList", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

        private static readonly MethodInfo LoseLockMethod = AccessTools.Method(typeof(IRSeeker), "LoseLock");

        private static bool LoalDebug => Plugin.ShowLoalTargetDebug != null && Plugin.ShowLoalTargetDebug.Value;

        private static void LogLoal(string msg)
        {
            if (LoalDebug)
                Plugin.Log.LogInfo("[LOAL-DBG] " + msg);
        }

        // Guard-path diagnostics: these run inside per-frame patches, so they must not repeat
        // on every missile/tick if the game's internals ever move.
        private static readonly HashSet<string> warnedOnce = new HashSet<string>();

        private static void WarnOnce(string key, string message)
        {
            if (warnedOnce.Add(key))
                Plugin.Log?.LogWarning(message);
        }

        /// <summary>
        /// Get the total IR intensity of a unit by summing all non-flare IR sources.
        /// </summary>
        private static float GetTotalIRIntensity(Unit unit)
        {
            return IrSourceAccess.GetTotalIntensity(unit);
        }

        private static void CleanupMissile(int id)
        {
            loalStates.Remove(id);
            peakObservedSignal.Remove(id);
            flareEvadedSignals.Remove(id);
            preferredTargetByMissileId.Remove(id);
            flareSubscribedUnit.Remove(id);
            flareHandlers.Remove(id);
        }

        private static float nextOwnerPruneTime;

        /// <summary>
        /// Drop per-missile and per-owner state at scene changes. Missiles that vanish with a
        /// mission unload never raise UnitDisabled, and instance IDs are reused by the next
        /// scene while Time.timeSinceLevelLoad restarts — a leftover entry would otherwise make
        /// a brand-new missile look like it has been searching since before the scene started,
        /// and inherit a stale preferred target and flare-evasion threshold.
        /// </summary>
        public static void ResetAllState()
        {
            loalStates.Clear();
            peakObservedSignal.Clear();
            flareEvadedSignals.Clear();
            preferredTargetByMissileId.Clear();
            flareSubscribedUnit.Clear();
            flareHandlers.Clear();
            nextPreferredTargetIndexByOwner.Clear();
            nextOwnerPruneTime = 0f;
        }

        /// <summary>
        /// Remove round-robin cursors for owners that no longer exist so the map does not grow
        /// for the lifetime of the process.
        /// </summary>
        private static void PruneOwnerCursors()
        {
            if (nextPreferredTargetIndexByOwner.Count == 0)
                return;

            float now = Time.unscaledTime;
            if (now < nextOwnerPruneTime)
                return;
            nextOwnerPruneTime = now + 10f;

            if (nextPreferredTargetIndexByOwner.Count == 0)
                return;

            var stale = new List<PersistentID>();
            foreach (var owner in nextPreferredTargetIndexByOwner.Keys)
            {
                Unit resolved;
                if (!UnitRegistry.TryGetUnit(new PersistentID?(owner), out resolved) || resolved == null)
                    stale.Add(owner);
            }

            for (int i = 0; i < stale.Count; i++)
                nextPreferredTargetIndexByOwner.Remove(stale[i]);
        }

        /// <summary>
        /// Get (and cache) the Action&lt;IRSource&gt; delegate bound to the seeker that vanilla
        /// subscribes to Unit.onAddIRSource. Delegates are compared by target+method, so a
        /// freshly created delegate also removes a previously subscribed one.
        /// </summary>
        private static Action<IRSource> GetFlareHandler(IRSeeker seeker, Missile missile)
        {
            if (seeker == null || missile == null)
                return null;

            int id = missile.GetInstanceID();
            Action<IRSource> handler;
            if (flareHandlers.TryGetValue(id, out handler) && handler != null)
                return handler;

            var handlerMethod = AccessTools.Method(typeof(IRSeeker), "IRSeeker_OnTargetFlare");
            if (handlerMethod == null)
                return null;

            try
            {
                handler = (Action<IRSource>)Delegate.CreateDelegate(
                    typeof(Action<IRSource>), seeker, handlerMethod);
            }
            catch (Exception)
            {
                return null;
            }

            if (handler != null)
                flareHandlers[id] = handler;

            return handler;
        }

        /// <summary>
        /// Keep the seeker's flare callback subscription consistent with the target the mod
        /// considers locked. Unsubscribes the previously tracked unit and subscribes the new one.
        /// </summary>
        private static void SetFlareSubscription(IRSeeker seeker, Missile missile, Unit newTarget)
        {
            if (seeker == null || missile == null)
                return;

            int id = missile.GetInstanceID();
            Action<IRSource> handler = GetFlareHandler(seeker, missile);

            Unit previous;
            if (flareSubscribedUnit.TryGetValue(id, out previous) && previous != null)
            {
                if (handler != null)
                {
                    try { previous.onAddIRSource -= handler; }
                    catch (Exception) { /* unit already torn down */ }
                }
            }

            if (newTarget != null && handler != null)
            {
                try
                {
                    newTarget.onAddIRSource += handler;
                    flareSubscribedUnit[id] = newTarget;
                    return;
                }
                catch (Exception)
                {
                }
            }

            flareSubscribedUnit.Remove(id);
        }

        /// <summary>
        /// Drop the lock the way vanilla IRSeeker.LoseLock does (unsubscribe + SetTarget(null))
        /// and clear the seeker's lock fields, so nothing later dereferences a stale IRTarget.
        /// </summary>
        private static void ForceReleaseLock(IRSeeker seeker, Missile missile, Traverse t)
        {
            try
            {
                LoseLockMethod?.Invoke(seeker, null);
            }
            catch (Exception)
            {
                if (missile != null && !missile.disabled)
                    missile.SetTarget(null);
            }

            SetFlareSubscription(seeker, missile, null);

            t.Field("IRTarget").SetValue(null);
            t.Field("targetUnit").SetValue(null);
            t.Field("achievedLock").SetValue(false);
        }

        private static bool TryGetHudTargetListForOwner(Missile missile, out List<Unit> targetList)
        {
            targetList = null;
            if (missile == null || missile.owner == null || HudTargetListField == null)
            {
                LogLoal("TryGetHudTargetListForOwner: null missile/owner/field");
                return false;
            }

            var hud = SceneSingleton<CombatHUD>.i;
            if (hud == null || hud.aircraft == null)
            {
                LogLoal("TryGetHudTargetListForOwner: CombatHUD or aircraft is null");
                return false;
            }

            if (hud.aircraft.persistentID != missile.owner.persistentID)
            {
                LogLoal("TryGetHudTargetListForOwner: HUD aircraft != missile owner (AI missile)");
                return false;
            }

            try
            {
                var raw = HudTargetListField.GetValue(hud) as List<Unit>;
                if (raw == null || raw.Count == 0)
                {
                    LogLoal("TryGetHudTargetListForOwner: CombatHUD.targetList is null or empty");
                    return false;
                }

                if (LoalDebug)
                {
                    var names = new System.Text.StringBuilder();
                    for (int i = 0; i < raw.Count; i++)
                        names.Append(raw[i] != null ? raw[i].unitName : "null").Append(", ");
                    LogLoal($"TryGetHudTargetListForOwner: targetList has {raw.Count} entries: [{names}]");
                }

                targetList = raw;
                return true;
            }
            catch (Exception ex)
            {
                LogLoal($"TryGetHudTargetListForOwner: exception reading targetList: {ex.Message}");
                return false;
            }
        }

        private static bool IsValidEnemyTargetForMissile(Missile missile, Unit candidate)
        {
            if (missile == null || missile.owner == null || candidate == null || candidate.disabled)
                return false;

            if (candidate.persistentID == missile.owner.persistentID)
                return false;

            if (missile.NetworkHQ != null && candidate.NetworkHQ == missile.NetworkHQ)
                return false;

            return candidate.HasIRSignature();
        }

        private static bool TryGetAssignedPreferredTarget(Missile missile, out Unit target)
        {
            target = null;
            if (missile == null)
                return false;

            PersistentID pid;
            if (!preferredTargetByMissileId.TryGetValue(missile.GetInstanceID(), out pid))
                return false;

            Unit resolved;
            if (!UnitRegistry.TryGetUnit(new PersistentID?(pid), out resolved))
                return false;

            if (!IsValidEnemyTargetForMissile(missile, resolved))
                return false;

            target = resolved;
            return true;
        }

        private static bool TryAssignPreferredTarget(Missile missile, Unit candidateTarget, string sourceLabel, float minAllowedAngle = 0f)
        {
            if (!IsValidEnemyTargetForMissile(missile, candidateTarget))
            {
                LogLoal($"TryAssignPreferredTarget [{sourceLabel}]: {(candidateTarget != null ? candidateTarget.unitName : "null")} rejected — failed IsValidEnemyTargetForMissile");
                return false;
            }

            Vector3 ownerForward = missile.owner.transform.forward;
            Vector3 ownerPosition = missile.owner.transform.position;
            float offBoresightAngle = Plugin.GetOffBoresightAngle(Plugin.WeaponKey(missile));
            if (minAllowedAngle > 0f)
                offBoresightAngle = Mathf.Max(offBoresightAngle, minAllowedAngle);
            offBoresightAngle = Mathf.Max(1f, offBoresightAngle);

            Vector3 toTarget = candidateTarget.transform.position - ownerPosition;
            float angle = Vector3.Angle(ownerForward, toTarget);
            if (angle > offBoresightAngle)
            {
                LogLoal($"TryAssignPreferredTarget [{sourceLabel}]: {candidateTarget.unitName} rejected — angle {angle:F1}° > offBoresight {offBoresightAngle:F1}°");
                return false;
            }

            preferredTargetByMissileId[missile.GetInstanceID()] = candidateTarget.persistentID;
            Plugin.Log.LogDebug($"[LOAL] Assigned preferred target {candidateTarget.unitName} for missile {missile.GetInstanceID()} via {sourceLabel}.");
            LogLoal($"TryAssignPreferredTarget [{sourceLabel}]: assigned {candidateTarget.unitName} (angle {angle:F1}°)");
            return true;
        }

        /// <summary>
        /// Prefer the target vanilla passed to IRSeeker.Initialize (Spawner.SpawnMissile ->
        /// missile.SetTarget(target)). For salvo launches this is the exact target the weapon
        /// was launched at, so a ripple shot distributes correctly without any list guessing.
        /// Accepts targets up to the firing gate because rear-hemisphere LOAL launches are
        /// deliberately made against a locked target beyond the seeker cone.
        /// </summary>
        private static bool AssignPreferredTargetFromVanillaTarget(Missile missile, Unit vanillaTarget)
        {
            if (missile == null || vanillaTarget == null)
                return false;

            string weaponKey = Plugin.WeaponKey(missile);
            float firingGate = Plugin.GetFiringGateAngle(weaponKey);
            LogLoal($"AssignPreferredTargetFromVanillaTarget: trying {vanillaTarget.unitName}");
            return TryAssignPreferredTarget(missile, vanillaTarget, "IRSeeker.Initialize(target)", firingGate);
        }

        private static bool AssignPreferredTargetFromHudList(Missile missile)
        {
            if (missile == null || missile.owner == null)
                return false;

            List<Unit> hudTargets;
            if (!TryGetHudTargetListForOwner(missile, out hudTargets))
                return false;

            var validTargets = new List<Unit>(hudTargets.Count);

            float offBoresightAngle = Plugin.GetOffBoresightAngle(Plugin.WeaponKey(missile));
            offBoresightAngle = Mathf.Max(1f, offBoresightAngle);

            Vector3 ownerForward = missile.owner.transform.forward;
            Vector3 ownerPosition = missile.owner.transform.position;

            // Index 0 is the primary target; walk the list in priority order.
            for (int i = 0; i < hudTargets.Count; i++)
            {
                var candidate = hudTargets[i];
                if (!IsValidEnemyTargetForMissile(missile, candidate))
                    continue;

                Vector3 toTarget = candidate.transform.position - ownerPosition;
                if (Vector3.Angle(ownerForward, toTarget) > offBoresightAngle)
                    continue;

                validTargets.Add(candidate);
            }

            if (validTargets.Count == 0)
                return false;

            PruneOwnerCursors();

            PersistentID ownerId = missile.owner.persistentID;
            int nextIndex;
            if (!nextPreferredTargetIndexByOwner.TryGetValue(ownerId, out nextIndex))
                nextIndex = 0;

            int selectedIndex = TargetListOrdering.NextRoundRobinIndex(nextIndex, validTargets.Count);
            Unit selectedTarget = validTargets[selectedIndex];

            nextPreferredTargetIndexByOwner[ownerId] = TargetListOrdering.AdvanceRoundRobinCursor(nextIndex, validTargets.Count);

            bool assigned = TryAssignPreferredTarget(missile, selectedTarget, "HUD.targetList");
            if (assigned)
            {
                Plugin.Log.LogDebug($"[LOAL] HUD assignment slot {selectedIndex + 1}/{validTargets.Count} for owner {ownerId}.");
                return true;
            }

            return false;
        }

        private static bool AssignPreferredTargetFromHudPrimary(Missile missile)
        {
            if (missile == null || missile.owner == null)
                return false;

            List<Unit> hudTargets;
            if (!TryGetHudTargetListForOwner(missile, out hudTargets))
            {
                LogLoal("AssignPreferredTargetFromHudPrimary: no HUD target list available");
                return false;
            }

            // CombatHUD.targetList[0] is the primary / diamond-marked target.
            LogLoal($"AssignPreferredTargetFromHudPrimary: trying {hudTargets.Count} HUD targets (index 0 = primary)");
            for (int i = 0; i < hudTargets.Count; i++)
            {
                Unit candidate = hudTargets[i];
                if (TryAssignPreferredTarget(missile, candidate, "HUD.targetList(primary)"))
                    return true;
            }

            LogLoal("AssignPreferredTargetFromHudPrimary: no valid candidate found in HUD target list");
            return false;
        }

        private static bool AssignPreferredTargetFromPrelaunchCue(Missile missile)
        {
            if (missile == null || missile.owner == null)
                return false;

            var hud = SceneSingleton<CombatHUD>.i;
            if (hud == null || hud.aircraft == null || hud.aircraft.persistentID != missile.owner.persistentID)
            {
                LogLoal("AssignPreferredTargetFromPrelaunchCue: skipped (missile owner is not current HUD aircraft)");
                return false;
            }

            CueTargetInfo cue;
            if (!SeekerCueState.TryGetPrelaunchCue(out cue, 0.5f))
            {
                LogLoal("AssignPreferredTargetFromPrelaunchCue: no valid prelaunch cue within 0.5s");
                return false;
            }

            if (cue.target == null)
            {
                LogLoal("AssignPreferredTargetFromPrelaunchCue: prelaunch cue has null target");
                return false;
            }

            LogLoal($"AssignPreferredTargetFromPrelaunchCue: cue target is {cue.target.unitName} (angle {cue.angleDeg:F1}°, dist {cue.distance:F0}m, heat {cue.heat:F2})");
            return TryAssignPreferredTarget(missile, cue.target, "SeekerCueState.PrelaunchCue");
        }

        private static bool TryGetUnitFromMember(object instance, string memberName, out Unit unit)
        {
            unit = null;
            if (instance == null || string.IsNullOrWhiteSpace(memberName))
                return false;

            try
            {
                unit = Traverse.Create(instance).Field(memberName).GetValue<Unit>();
                if (unit != null)
                    return true;
            }
            catch (Exception)
            {
            }

            try
            {
                unit = Traverse.Create(instance).Property(memberName).GetValue<Unit>();
                if (unit != null)
                    return true;
            }
            catch (Exception)
            {
            }

            return false;
        }

        private static bool TryGetActiveLockedTarget(Missile missile, out Unit lockedTarget)
        {
            lockedTarget = null;
            if (missile == null || missile.owner == null)
                return false;

            Unit preferredTarget;
            if (TryGetAssignedPreferredTarget(missile, out preferredTarget))
            {
                lockedTarget = preferredTarget;
                return true;
            }

            object[] lockSources =
            {
                SceneSingleton<CombatHUD>.i,
                missile.owner
            };

            string[] memberNames =
            {
                "lockedTarget",
                "lockTarget",
                "targetUnit",
                "currentTarget",
                "activeTarget",
                "target"
            };

            for (int i = 0; i < lockSources.Length; i++)
            {
                object source = lockSources[i];
                if (source == null)
                    continue;

                for (int j = 0; j < memberNames.Length; j++)
                {
                    Unit candidate;
                    if (!TryGetUnitFromMember(source, memberNames[j], out candidate))
                        continue;

                    if (candidate == null || candidate.disabled)
                        continue;

                    if (candidate.persistentID == missile.owner.persistentID)
                        continue;

                    if (missile.NetworkHQ != null && candidate.NetworkHQ == missile.NetworkHQ)
                        continue;

                    lockedTarget = candidate;
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Patch IRSeeker.Initialize to register missiles for LOAL tracking.
        /// If the target is beyond the seeker cone (e.g. rear-hemisphere launch),
        /// force the missile into LOAL mode so it launches without lock and acquires
        /// after turning.
        /// </summary>
        [HarmonyPatch(typeof(IRSeeker), "Initialize")]
        [HarmonyPostfix]
        public static void IRSeeker_Initialize_Postfix(IRSeeker __instance)
        {
            // Note: 'missile' and 'targetUnit' are declared on the MissileSeeker base class,
            // not on IRSeeker itself. Traverse.Create(__instance).Field("fieldName") resolves
            // inherited fields by walking the type hierarchy, so these lookups work correctly
            // on IRSeeker instances despite the fields living on MissileSeeker.
            var t = Traverse.Create(__instance);
            var missile = t.Field("missile").GetValue<Missile>();
            if (missile == null)
            {
                WarnOnce("init-missile-field", "[LOAL] IRSeeker.Initialize: cannot resolve 'missile' field — skipping LOAL registration.");
                return;
            }

            if (!Plugin.IsLoalEnabledForMissile(Plugin.WeaponKey(missile)))
                return;

            int id = missile.GetInstanceID();
            var state = new LoalSearchState();
            state.Begin(Time.timeSinceLevelLoad);
            loalStates[id] = state;
            peakObservedSignal[id] = new Dictionary<PersistentID, float>();
            flareEvadedSignals[id] = new Dictionary<PersistentID, float>();

            // Target preference: the target vanilla actually launched at first (this is the
            // per-missile target in a salvo), then the primary HUD target, then a round-robin
            // share of the HUD list, and finally the pre-launch seeker cue.
            var vanillaTarget = t.Field("targetUnit").GetValue<Unit>();
            if (!AssignPreferredTargetFromVanillaTarget(missile, vanillaTarget)
                && !AssignPreferredTargetFromHudPrimary(missile)
                && !AssignPreferredTargetFromHudList(missile))
            {
                AssignPreferredTargetFromPrelaunchCue(missile);
            }

            if (LoalDebug)
            {
                Unit assigned;
                string assignedName = TryGetAssignedPreferredTarget(missile, out assigned)
                    ? assigned.unitName
                    : "NONE";
                LogLoal($"Launch assignment result for missile {id}: preferred target = {assignedName}");
            }

            // Check if the target is outside the seeker cone at launch.
            // This handles rear-hemisphere shots: the missile fires forward,
            // enters LOAL, view-slaves toward the target, and locks on once
            // the target enters the seeker's 90° cone.
            var targetUnit = vanillaTarget;
            var irTarget = t.Field("IRTarget").GetValue<IRSource>();
            if (targetUnit != null && irTarget != null && !irTarget.flare)
            {
                Vector3 toTarget = targetUnit.transform.position - missile.transform.position;
                float angle = Vector3.Angle(missile.transform.forward, toTarget);

                float offBoresightAngle = Plugin.GetOffBoresightAngle(Plugin.WeaponKey(missile));
                offBoresightAngle = Mathf.Max(1f, offBoresightAngle);

                if (angle > offBoresightAngle)
                {
                    // Target is outside seeker cone — force LOAL mode.
                    // Vanilla already subscribed targetUnit.onAddIRSource and set the
                    // missile's targetID, so release both properly instead of only nulling
                    // the fields (a flare from that unit would otherwise invoke
                    // IRSeeker_OnTargetFlare with IRTarget == null -> NRE).
                    ForceReleaseLock(__instance, missile, t);

                    Plugin.Log.LogDebug(
                        $"[LOAL] Rear-hemisphere launch: target at {angle:F0}° off-bore, " +
                        $"exceeds {offBoresightAngle}° seeker cone. Entering LOAL.");
                }
                else
                {
                    // Vanilla subscribed this unit in Initialize; track it so a later
                    // LOAL re-acquisition can unsubscribe cleanly.
                    SetFlareSubscription(__instance, missile, targetUnit);
                }
            }
        }

        /// <summary>
        /// Patch IRSeeker.Seek to implement LOAL scanning when the seeker has no lock.
        /// Scans for targets within the search cone, respecting flare evasion memory.
        /// </summary>
        [HarmonyPatch(typeof(IRSeeker), "Seek")]
        [HarmonyPostfix]
        public static void IRSeeker_Seek_Postfix(IRSeeker __instance)
        {
            var t = Traverse.Create(__instance);
            var missile = t.Field("missile").GetValue<Missile>();
            if (missile == null)
            {
                WarnOnce("seek-missile-field", "[LOAL] IRSeeker.Seek: cannot resolve 'missile' field — skipping LOAL scan.");
                return;
            }
            if (!Plugin.IsLoalEnabledForMissile(Plugin.WeaponKey(missile)))
                return;
            if (missile.disabled) return;

            int id = missile.GetInstanceID();
            var irTarget = t.Field("IRTarget").GetValue<IRSource>();
            var targetUnit = t.Field("targetUnit").GetValue<Unit>();

            LoalSearchState loalState;
            loalStates.TryGetValue(id, out loalState);

            // If we have active lock, update peak IR tracking if enabled, then return.
            if (irTarget != null && irTarget.transform != null && targetUnit != null)
            {
                if (loalState != null)
                    loalState.OnLockAcquired();

                if (Plugin.UsePeakIRThreshold.Value)
                {
                    Dictionary<PersistentID, float> peaks;
                    if (peakObservedSignal.TryGetValue(id, out peaks))
                    {
                        // Track the same geometry-aware quantity the relock gate compares.
                        float currentSignal = IrSignalProbe.ComputeSignal(__instance, missile, irTarget, irTarget.intensity);
                        PersistentID uid = targetUnit.persistentID;
                        float existing;
                        if (!peaks.TryGetValue(uid, out existing) || currentSignal > existing)
                            peaks[uid] = currentSignal;
                    }
                }
                return;
            }

            // --- LOAL scanning when we have no lock ---
            if (loalState == null) return;

            float now = Time.timeSinceLevelLoad;
            float budget = Plugin.LOALSearchTime.Value;

            // Lock was lost while the missile is still tracked (terrain mask, target death,
            // flare resolving): re-arm the search window so the missile re-acquires instead of
            // drifting ballistically. Once the budget is spent the state goes Inactive and
            // vanilla behaviour takes over.
            if (loalState.IsLocked && !loalState.OnLockLost(now, budget))
            {
                loalStates.Remove(id);
                return;
            }

            if (!loalState.IsWithinSearchBudget(now, budget))
                return;

            bool guidance = t.Field("guidance").GetValue<bool>();
            if (!guidance) return;

            // Steer LOAL missiles toward the player's active locked target when present,
            // otherwise fall back to player view slaving.
            if (Plugin.EnableViewSlaving.Value && missile.owner != null)
            {
                try
                {
                    var combatHUD = SceneSingleton<CombatHUD>.i;
                    if (combatHUD != null && combatHUD.aircraft != null
                        && combatHUD.aircraft.persistentID == missile.owner.persistentID)
                    {
                        var cam = SceneSingleton<CameraStateManager>.i;
                        if (cam != null)
                        {
                            Vector3 steerDirection = cam.transform.forward;

                            Unit lockedTarget;
                            if (TryGetActiveLockedTarget(missile, out lockedTarget))
                            {
                                Vector3 toTarget = lockedTarget.transform.position - missile.transform.position;
                                if (toTarget.sqrMagnitude > 1f)
                                    steerDirection = toTarget.normalized;
                            }
                            else
                            {
                                Vector3 viewDir;
                                if (SeekerCueState.TryGetViewDirection(out viewDir))
                                    steerDirection = viewDir;
                            }

                            GlobalPosition steerAimpoint = missile.GlobalPosition() + steerDirection * 10000f;
                            missile.SetAimpoint(steerAimpoint, Vector3.zero);
                        }
                    }
                }
                catch (Exception) { /* SceneSingleton not available */ }
            }

            // Throttle candidate scans
            if (!loalState.TryBeginScan(now))
                return;

            // Get the flare evasion blacklist for this missile
            Dictionary<PersistentID, float> evadedLookup = null;
            flareEvadedSignals.TryGetValue(id, out evadedLookup);

            Unit bestTarget = null;
            IRSource bestSource = null;
            float bestScore = float.MaxValue;
            float bestAngle = 0f;
            float bestDistance = 0f;
            float bestHeat = 0f;

            float searchAngle = Plugin.LOALSearchAngle.Value;
            float maxRange = missile.GetWeaponInfo().targetRequirements.maxRange;
            Vector3 missilePos = missile.transform.position;
            Vector3 missileForward = missile.transform.forward;
            FactionHQ missileHQ = missile.NetworkHQ;

            // Prefer assigned target for this missile when valid and in-cone.
            Unit preferred;
            if (TryGetAssignedPreferredTarget(missile, out preferred))
            {
                Vector3 toPreferred = preferred.transform.position - missilePos;
                float preferredDist = toPreferred.magnitude;
                if (preferredDist <= maxRange && preferredDist >= 50f)
                {
                    float preferredAngle = Vector3.Angle(missileForward, toPreferred);
                    if (preferredAngle <= searchAngle && !Physics.Linecast(missilePos, preferred.transform.position, 64))
                    {
                        float preferredHeat = GetTotalIRIntensity(preferred);
                        IRSource preferredSource = IrSourceAccess.GetStrongestNonFlareSource(preferred);
                        float preferredSignal = preferredSource != null
                            ? IrSignalProbe.ComputeSignal(__instance, missile, preferredSource, preferredSource.intensity)
                            : 0f;

                        if (preferredHeat > 0f && preferredSignal > 0f)
                        {
                            bool relockBlocked = false;
                            float evasionSignal = 0f;
                            if (evadedLookup != null
                                && evadedLookup.TryGetValue(preferred.persistentID, out evasionSignal)
                                && !RelockGate.IsRelockAllowed(preferredSignal, evasionSignal))
                            {
                                relockBlocked = true;
                            }

                            if (!relockBlocked)
                            {
                                bestTarget = preferred;
                                bestSource = preferredSource;
                                bestScore = -1000f;
                                bestAngle = preferredAngle;
                                bestDistance = preferredDist;
                                bestHeat = preferredHeat;
                                LogLoal($"Scan: preferred target {preferred.unitName} accepted (angle {preferredAngle:F1}°, dist {preferredDist:F0}m, heat {preferredHeat:F2}, signal {preferredSignal:F3}) — score -1000");
                            }
                            else
                            {
                                LogLoal($"Scan: preferred target {preferred.unitName} REJECTED — relock blocked by flare evasion (signal {preferredSignal:F3} <= threshold {evasionSignal:F3})");
                            }
                        }
                        else
                        {
                            LogLoal($"Scan: preferred target {preferred.unitName} REJECTED — zero IR heat or no usable IR source (heat {preferredHeat:F2}, signal {preferredSignal:F3})");
                        }
                    }
                    else
                    {
                        if (preferredAngle > searchAngle)
                            LogLoal($"Scan: preferred target {preferred.unitName} REJECTED — angle {Vector3.Angle(missileForward, toPreferred):F1}° > searchAngle {searchAngle:F1}° (missile seeker cone)");
                        else
                            LogLoal($"Scan: preferred target {preferred.unitName} REJECTED — terrain LOS blocked");
                    }
                }
                else
                {
                    LogLoal($"Scan: preferred target {preferred.unitName} REJECTED — dist {preferredDist:F0}m out of range [50, {maxRange:F0}]");
                }
            }
            else
            {
                LogLoal("Scan: no preferred target assigned for this missile");
            }

            for (int i = 0; i < UnitRegistry.allUnits.Count; i++)
            {
                Unit unit = UnitRegistry.allUnits[i];
                if (unit == null || unit.disabled) continue;
                if (unit == (Unit)missile) continue;

                // Skip friendlies
                if (missileHQ != null && unit.NetworkHQ == missileHQ) continue;

                // Must have IR signature
                if (!unit.HasIRSignature()) continue;

                // Range check (do early to avoid expensive angle/LOS checks)
                Vector3 toTarget = unit.transform.position - missilePos;
                float dist = toTarget.magnitude;
                if (dist > maxRange || dist < 50f) continue;

                // Cone check — must be within seeker search angle
                float angle = Vector3.Angle(missileForward, toTarget);
                if (angle > searchAngle) continue;

                // --- Flare evasion memory check (vanilla dazzle geometry) ---
                // Relock only when the unit presents more signal than it did when the flare
                // duped the seeker: intensity scaled by aspect, the seeker's range curve and
                // sun/cloud background, i.e. the same value vanilla compares dazzle against.
                float currentIR = GetTotalIRIntensity(unit);
                if (currentIR <= 0f)
                    continue;

                IRSource source = IrSourceAccess.GetStrongestNonFlareSource(unit);
                if (source == null)
                    continue;

                if (evadedLookup != null)
                {
                    float evasionSignal;
                    if (evadedLookup.TryGetValue(unit.persistentID, out evasionSignal))
                    {
                        float currentSignal = IrSignalProbe.ComputeSignal(__instance, missile, source, source.intensity);
                        if (!RelockGate.IsRelockAllowed(currentSignal, evasionSignal))
                            continue; // Aircraft has not out-shone the flare memory yet
                    }
                }

                // Line of sight check (layer 64 = terrain)
                if (Physics.Linecast(missilePos, unit.transform.position, 64))
                    continue;

                // Score by angle and distance (prefer close, on-axis targets)
                float score = angle + dist * 0.001f;
                if (score < bestScore)
                {
                    bestTarget = unit;
                    bestSource = source;
                    bestScore = score;
                    bestAngle = angle;
                    bestDistance = dist;
                    bestHeat = currentIR;
                }
            }

            if (bestTarget != null && bestSource != null)
            {
                SeekerCueState.ReportLoalCandidate(missile, bestTarget, bestScore, bestAngle, bestDistance, bestHeat);

                // Acquire lock
                t.Field("IRTarget").SetValue(bestSource);
                t.Field("targetUnit").SetValue(bestTarget);
                t.Field("driftError").SetValue(Vector3.zero);
                t.Field("dazzleAmount").SetValue(0f);
                t.Field("achievedLock").SetValue(false);

                // Move the flare callback subscription from any previous target to the new one.
                // Leaving the old subscription in place would let the previous aircraft's
                // flares keep dazzling the seeker after re-acquisition.
                SetFlareSubscription(__instance, missile, bestTarget);

                missile.SetTarget(bestTarget);

                // Seeker is locked: scanning goes idle but the state stays armed so a later
                // lock loss (terrain mask, target death, flare resolving) can re-arm search.
                // peakObservedSignal and flareEvadedSignals are kept for continued tracking.
                loalState.OnLockAcquired();

                Plugin.Log.LogDebug(
                    $"[LOAL] Acquired lock on {bestTarget.unitName} at {bestScore:F1} score");

                if (LoalDebug)
                {
                    Unit pref;
                    bool hadPreferred = TryGetAssignedPreferredTarget(missile, out pref);
                    bool lockedPreferred = hadPreferred && pref != null && pref.persistentID == bestTarget.persistentID;
                    LogLoal($"Lock acquired: {bestTarget.unitName} (score {bestScore:F1}, angle {bestAngle:F1}°, dist {bestDistance:F0}m)" +
                        (lockedPreferred ? " — PREFERRED TARGET ✓" : (hadPreferred && pref != null ? $" — OVERRODE preferred target {pref.unitName}!" : " — no preferred target was set")));
                }
            }
            else
            {
                SeekerCueState.ReportLoalCandidate(missile, null, 0f, 0f, 0f, 0f);
            }
        }

        /// <summary>
        /// Snapshot state before IRSeeker_OnTargetFlare runs so we can detect
        /// whether the flare successfully decoyed the seeker.
        /// </summary>
        [HarmonyPatch(typeof(IRSeeker), "IRSeeker_OnTargetFlare")]
        [HarmonyPrefix]
        public static bool IRSeeker_OnTargetFlare_Prefix(
            IRSeeker __instance,
            out FlareEvasionSnapshot __state)
        {
            __state = default;

            // Vanilla IRSeeker_OnTargetFlare dereferences IRTarget unconditionally
            // (IRTarget.transform.position). Any stale subscription on a unit whose flare
            // arrives while the seeker has no lock would throw out of Unit.AddIRSource and
            // abort the flare launch itself, so guard it here for every IR missile.
            var t = Traverse.Create(__instance);
            var irTarget = t.Field("IRTarget").GetValue<IRSource>();
            if (irTarget == null || irTarget.transform == null)
                return false;

            var missile = t.Field("missile").GetValue<Missile>();
            if (missile == null)
                return true;

            if (!Plugin.IsLoalEnabledForMissile(Plugin.WeaponKey(missile)))
                return true;

            var targetUnit = t.Field("targetUnit").GetValue<Unit>();

            if (targetUnit != null && !irTarget.flare)
            {
                __state = new FlareEvasionSnapshot
                {
                    valid = true,
                    unitId = targetUnit.persistentID,
                    originalIRTarget = irTarget
                };
            }

            return true;
        }

        /// <summary>
        /// After the vanilla flare logic runs, check if lock transferred to the flare.
        /// If so, store the peak observed IR for that unit as the evasion threshold.
        /// </summary>
        [HarmonyPatch(typeof(IRSeeker), "IRSeeker_OnTargetFlare")]
        [HarmonyPostfix]
        public static void IRSeeker_OnTargetFlare_Postfix(
            IRSeeker __instance,
            ref FlareEvasionSnapshot __state)
        {
            if (!__state.valid) return;

            var t = Traverse.Create(__instance);
            var missile = t.Field("missile").GetValue<Missile>();
            if (missile == null)
            {
                WarnOnce("flare-missile-field", "[LOAL] IRSeeker_OnTargetFlare: cannot resolve 'missile' field — skipping flare evasion tracking.");
                return;
            }
            if (!Plugin.IsLoalEnabledForMissile(Plugin.WeaponKey(missile)))
                return;

            var currentIRTarget = t.Field("IRTarget").GetValue<IRSource>();

            // If IRTarget changed, the flare won
            if (currentIRTarget != __state.originalIRTarget)
            {
                int missileId = missile.GetInstanceID();

                float thresholdSignal = 0f;

                if (Plugin.UsePeakIRThreshold.Value)
                {
                    // Use the highest signal the missile ever saw while tracking this unit
                    Dictionary<PersistentID, float> peaks;
                    if (peakObservedSignal.TryGetValue(missileId, out peaks))
                        peaks.TryGetValue(__state.unitId, out thresholdSignal);
                }

                // Otherwise use the signal the target presented at the moment of evasion:
                // the tracked IR source's intensity run through the same vanilla geometry
                // (aspect, range curve, sun/cloud background) the dazzle check just used.
                if (thresholdSignal <= 0f && __state.originalIRTarget != null)
                {
                    thresholdSignal = IrSignalProbe.ComputeSignal(
                        __instance, missile, __state.originalIRTarget, __state.originalIRTarget.intensity);
                }

                // Last resort if the source transform was already gone: fall back to the
                // unit's raw intensity sum so the evasion is still remembered.
                if (thresholdSignal <= 0f)
                {
                    Unit evadedUnit;
                    if (UnitRegistry.TryGetUnit(new PersistentID?(__state.unitId), out evadedUnit))
                        thresholdSignal = GetTotalIRIntensity(evadedUnit);
                }

                // Store as the relock threshold
                if (!flareEvadedSignals.ContainsKey(missileId))
                    flareEvadedSignals[missileId] = new Dictionary<PersistentID, float>();

                flareEvadedSignals[missileId][__state.unitId] = thresholdSignal;

                // Re-enter LOAL search mode: refresh the search budget so the missile gets
                // a fresh window to re-acquire after the flare resolves.
                LoalSearchState state;
                if (loalStates.TryGetValue(missileId, out state))
                    state.Begin(Time.timeSinceLevelLoad);
                else
                {
                    state = new LoalSearchState();
                    state.Begin(Time.timeSinceLevelLoad);
                    loalStates[missileId] = state;
                }

                string mode = Plugin.UsePeakIRThreshold.Value ? "peak observed" : "at evasion";
                Plugin.Log.LogDebug(
                    $"[LOAL] Flare evasion: unit {__state.unitId}, signal threshold ({mode}): {thresholdSignal:F3}. " +
                    $"Relock requires a higher dazzle signal (intensity x aspect / (range curve + background)) while in seeker cone.");
            }
        }

        /// <summary>
        /// Prevent premature self-destruct during LOAL search.
        /// 
        /// The vanilla SlowChecks now self-destructs when targetOnLaunch == true
        /// and targetUnit == null. During LOAL, the mod clears targetUnit to null,
        /// which would trigger this condition. This prefix returns false (skipping
        /// vanilla logic) whenever the missile is in active LOAL search and is not
        /// in a terminal condition — regardless of engine state.
        /// 
        /// Terminal conditions (LosingGround, MissedTarget, speed below threshold)
        /// still allow self-destruct when the missile is no longer viable.
        /// </summary>
        [HarmonyPatch(typeof(IRSeeker), "SlowChecks")]
        [HarmonyPrefix]
        public static bool IRSeeker_SlowChecks_Prefix(IRSeeker __instance)
        {
            var t = Traverse.Create(__instance);
            var missile = t.Field("missile").GetValue<Missile>();
            if (missile == null)
            {
                WarnOnce("slowchecks-missile-field", "[LOAL] IRSeeker.SlowChecks: cannot resolve 'missile' field — allowing vanilla SlowChecks.");
                return true;
            }
            if (!Plugin.IsLoalEnabledForMissile(Plugin.WeaponKey(missile)))
                return true;
            if (missile.disabled) return true;

            int id = missile.GetInstanceID();
            LoalSearchState state;
            if (!loalStates.TryGetValue(id, out state) || state == null)
                return true;

            float now = Time.timeSinceLevelLoad;
            float budget = Plugin.LOALSearchTime.Value;
            if (!state.IsWithinSearchBudget(now, budget))
            {
                CleanupMissile(id);
                return true;
            }

            // Engine still running — skip vanilla entirely, LOAL search is active.
            if (missile.EngineOn()) return false;

            // Engine off: check terminal conditions. If the missile is losing ground,
            // missed its target, or is too slow, it's no longer viable — allow
            // vanilla self-destruct.
            float selfDestructSpeed = t.Field("selfDestructAtSpeed").GetValue<float>();
            if (LoalSearchState.SelfDestructAllowed(
                    engineOn: false,
                    losingGround: missile.LosingGround(),
                    missedTarget: missile.MissedTarget(),
                    speed: missile.speed,
                    selfDestructSpeed: selfDestructSpeed))
            {
                CleanupMissile(id);
                return true;
            }

            // Engine off but missile is still viable and LOAL search is active.
            // Return false to block vanilla SlowChecks, which would otherwise
            // self-destruct due to targetOnLaunch == true && targetUnit == null
            // (the mod clears targetUnit during LOAL search).
            return false;
        }

        /// <summary>
        /// Clean up tracking dictionaries when missiles are destroyed.
        /// </summary>
        [HarmonyPatch(typeof(Missile), "UnitDisabled")]
        [HarmonyPostfix]
        public static void Missile_UnitDisabled_Postfix(Missile __instance)
        {
            CleanupMissile(__instance.GetInstanceID());
            SeekerCueState.RemoveMissile(__instance);
        }
    }

    /// <summary>
    /// Snapshot of state before IRSeeker_OnTargetFlare runs.
    /// </summary>
    public struct FlareEvasionSnapshot
    {
        public bool valid;
        public PersistentID unitId;
        public IRSource originalIRTarget;
    }
}
