using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;
using AIM9XMod.Services;
using AIM9XMod.Logic;

namespace AIM9XMod
{
    [BepInPlugin(PluginGUID, PluginName, PluginVersion)]
    public class Plugin : BaseUnityPlugin
    {
        // GUID is intentionally not derived from PluginInfo: it is baked into the config file
        // name (com.modder.aim9xmod.cfg) and changing it would orphan every existing config.
        public const string PluginGUID = "com.modder.aim9xmod";
        public const string PluginName = PluginInfo.PLUGIN_NAME;
        // Single source of truth: <Version> in AIM9XMod.csproj (via BepInEx.PluginInfoProps).
        public const string PluginVersion = PluginInfo.PLUGIN_VERSION;

        internal static ManualLogSource Log;
        internal static Harmony HarmonyInstance;
        internal static Plugin Instance;

        // Config entries
        public static ConfigEntry<float> OffBoresightAngle_IR1;
        public static ConfigEntry<float> OffBoresightAngle_S2;
        public static ConfigEntry<float> OffBoresightAngle_MMR;
        public static ConfigEntry<float> FiringGateAngle_IR1;
        public static ConfigEntry<float> FiringGateAngle_S2;
        public static ConfigEntry<float> FiringGateAngle_MMR;
        public static ConfigEntry<float> MissileMaxTurnRate_IR1;
        public static ConfigEntry<float> MissileMaxTurnRate_S2;
        public static ConfigEntry<float> MissileMaxTurnRate_MMR;
        public static ConfigEntry<float> MissileTorqueMultiplier;
        public static ConfigEntry<float> LOALSearchAngle;
        public static ConfigEntry<float> LOALSearchTime;
        public static ConfigEntry<bool> EnableLOAL;
        public static ConfigEntry<bool> EnableHighOffBoresight;
        public static ConfigEntry<bool> EnableEnhancedTurning;
        public static ConfigEntry<bool> UsePeakIRThreshold;
        public static ConfigEntry<bool> EnableViewSlaving;
        public static ConfigEntry<bool> EnableSeekerGrowl;
        public static ConfigEntry<float> GrowlVolume;
        public static ConfigEntry<bool> EnableWavProfileAudio;
        public static ConfigEntry<string> WavProfileFolder;
        public static ConfigEntry<string> WavStandbyFile;
        public static ConfigEntry<string> WavLockFile;
        public static ConfigEntry<string> WavFlaredLockFile;
        public static ConfigEntry<bool> FallbackToSyntheticAudio;
        public static ConfigEntry<float> LaunchMuteSeconds;
        public static ConfigEntry<bool> ShowDetectionPercentDebug;
        public static ConfigEntry<bool> ShowLoalTargetDebug;
        public static ConfigEntry<bool> ShowOffBoresightAngleDebug;
        public static ConfigEntry<float> PrelaunchCueAngle;
        public static ConfigEntry<float> WobbleMaxOffset;
        public static ConfigEntry<float> WobbleSpeed;
        public static ConfigEntry<float> FlareRejection_IR1;
        public static ConfigEntry<float> FlareRejection_S2;
        public static ConfigEntry<float> FlareRejection_MMR;
        public static ConfigEntry<float> Thrust_IR1;
        public static ConfigEntry<float> Thrust_S2;
        public static ConfigEntry<float> Thrust_MMR;
        public static ConfigEntry<float> Burn_IR1;
        public static ConfigEntry<float> Burn_S2;
        public static ConfigEntry<float> Burn_MMR;
        public static ConfigEntry<float> Fuel_IR1;
        public static ConfigEntry<float> Fuel_S2;
        public static ConfigEntry<float> Fuel_MMR;
        public static ConfigEntry<bool> EnableMotorTuning;
        public static ConfigEntry<bool> PreserveMotorDeltaV;

        private SeekerCueService _seekerCueService;

        private void Awake()
        {
            Instance = this;
            Log = Logger;

            // Config
            EnableHighOffBoresight = Config.Bind("Features", "EnableHighOffBoresight", true,
                "Enable 90° off-boresight launch capability for IR missiles");
            EnableEnhancedTurning = Config.Bind("Features", "EnableEnhancedTurning", true,
                "Enable AIM-9X-class turning performance for IR missiles");
            EnableMotorTuning = Config.Bind("Features", "EnableMotorTuning", true,
                "Retune IR missile motors from the per-missile Motor thrust / burn time / fuel mass settings. " +
                "Applied per spawned missile; the prefab keeps vanilla values so HUD range readouts stay meaningful.");
            PreserveMotorDeltaV = Config.Bind("Features", "PreserveMotorDeltaV", true,
                "When true (default), motor thrust is solved so the tuned motor still delivers vanilla delta-v for the " +
                "configured fuel mass and burn time. Set to false to use the thrust values verbatim.");
            EnableLOAL = Config.Bind("MMR-S3", "EnableLOAL", true,
                "Enable Lock-On After Launch for MMR-S3 missiles only.");
            UsePeakIRThreshold = Config.Bind("Features", "UsePeakIRThreshold", false,
                "When true, the flare-evasion relock threshold uses the highest dazzle signal the missile ever " +
                "observed while tracking (IR intensity scaled by aspect, range curve and sun/cloud background). " +
                "When false (default), uses the signal the target presented at the moment of flare evasion.");
            EnableViewSlaving = Config.Bind("Features", "EnableViewSlaving", true,
                "When true, IR missiles without a lock steer toward the player's view direction (center of view marker) " +
                "while scanning for targets. Only affects player-launched missiles.");
            EnableSeekerGrowl = Config.Bind("Features", "EnableSeekerGrowl", true,
                "Enable pre-launch seeker cueing overlay and growl tone feedback.");

            OffBoresightAngle_IR1 = Config.Bind("IRM-S1", "OffBoresightAngle", 50f,
                "Maximum off-boresight seeker angle in degrees (AIM-9X: 90°). " +
                "The firing gate allows 180° but launches beyond this angle go out in LOAL mode.");
            OffBoresightAngle_S2 = Config.Bind("IRM-S2", "OffBoresightAngle", 70f,
                "Maximum off-boresight seeker angle in degrees (AIM-9X: 90°). " +
                "The firing gate allows 180° but launches beyond this angle go out in LOAL mode.");
            OffBoresightAngle_MMR = Config.Bind("MMR-S3", "OffBoresightAngle", 90f,
                "Maximum off-boresight seeker angle in degrees (AIM-9X: 90°). " +
                "The firing gate allows 180° but launches beyond this angle go out in LOAL mode.");

            FiringGateAngle_IR1 = Config.Bind("IRM-S1", "FiringGateAngle", 70f,
                "Maximum angle at which IR missiles can be launched. Targets beyond OffBoresightAngle " +
                "but within this angle launch the missile in LOAL (no-lock) mode.");
            FiringGateAngle_S2 = Config.Bind("IRM-S2", "FiringGateAngle", 100f,
                "Maximum angle at which IR missiles can be launched. Targets beyond OffBoresightAngle " +
                "but within this angle launch the missile in LOAL (no-lock) mode.");
            FiringGateAngle_MMR = Config.Bind("MMR-S3", "FiringGateAngle", 180f,
                "Maximum angle at which IR missiles can be launched. Targets beyond OffBoresightAngle " +
                "but within this angle launch the missile in LOAL (no-lock) mode.");

            MissileMaxTurnRate_IR1 = Config.Bind("IRM-S1", "MaxTurnRate", 6f,
                "Maximum turn rate for IR missile PID. Higher = tighter tracking.");
            MissileMaxTurnRate_S2 = Config.Bind("IRM-S2", "MaxTurnRate", 9f,
                "Maximum turn rate for IR missile PID. Higher = tighter tracking.");
            MissileMaxTurnRate_MMR = Config.Bind("MMR-S3", "MaxTurnRate", 12f,
                "Maximum turn rate for IR missile PID (vanilla default ~3). Higher = tighter tracking.");

            FlareRejection_IR1 = Config.Bind("IRM-S1", "Flare rejection factor", 1.75f,
                "Factor of flares needed to dupe the missile. (1.75f QoL default)");
            FlareRejection_S2 = Config.Bind("IRM-S2", "Flare rejection factor", 2.0f,
                "Factor of flares needed to dupe the missile. (2.0f QoL default)");
            FlareRejection_MMR = Config.Bind("MMR-S3", "Flare rejection factor", 3.0f,
                "Factor of flares needed to dupe the missile. (2.1f QoL default)");

            MissileTorqueMultiplier = Config.Bind("Turning", "TorqueMultiplier", 3f,
                "Multiplier applied to IR missile torque for enhanced maneuverability");

            LOALSearchAngle = Config.Bind("LOAL", "SearchAngle", 90f,
                "Seeker search cone half-angle (degrees) when acquiring target after launch");
            LOALSearchTime = Config.Bind("LOAL", "SearchTime", 8f,
                "Maximum time (seconds) the seeker will search for a target after launch before going ballistic");

            PrelaunchCueAngle = Config.Bind("Cueing", "PrelaunchCueAngle", 12f,
                "Half-angle (degrees) around center-screen used for pre-launch seeker cue candidate selection.");

            GrowlVolume = Config.Bind("Audio", "GrowlVolume", 0.1f,
                "Master growl volume (0-1)");
            EnableWavProfileAudio = Config.Bind("Audio", "EnableWavProfileAudio", true,
                "Use WAV files for seeker standby and lock tones.");
            WavProfileFolder = Config.Bind("Audio", "WavProfileFolder", "SeekerNoises",
                "Folder next to the plugin DLL that contains seeker WAV files.");
            WavStandbyFile = Config.Bind("Audio", "WavStandbyFile", "Aim9Caged.wav",
                "Standby seeker hum WAV filename.");
            WavLockFile = Config.Bind("Audio", "WavLockFile", "Aim9UnCaged.wav",
                "Lock seeker screech WAV filename.");
            WavFlaredLockFile = Config.Bind("Audio", "WavFlaredLockFile", "Aim9UncagedFlared.wav",
                "Flare-contaminated lock WAV filename.");
            FallbackToSyntheticAudio = Config.Bind("Audio", "FallbackToSyntheticAudio", true,
                "Use generated synthetic tones if WAV files are unavailable.");
            LaunchMuteSeconds = Config.Bind("Audio", "LaunchMuteSeconds", 0.5f,
                "How long to mute seeker growl after detecting an IR missile launch (seconds).");
            ShowDetectionPercentDebug = Config.Bind("Debug", "ShowDetectionPercentDebug", false,
                "Show seeker detection percentage text in HUD (debug output).");
            ShowLoalTargetDebug = Config.Bind("Debug", "ShowLoalTargetDebug", false,
                "Log verbose LOAL target-assignment and scan details to BepInEx console. " +
                "Enable when debugging diamond-target priority issues.");
            ShowOffBoresightAngleDebug = Config.Bind("Debug", "ShowOffBoresightAngleDebug", false,
                "Draw seeker off-boresight debug in HUD (current view angle vs selected missile limit).");

            WobbleMaxOffset = Config.Bind("Overlay", "WobbleMaxOffset", 14f,
                "Maximum pixel displacement of the diamond target indicator when detection is at 0%%. " +
                "Scales smoothly to zero at 60%% detection. Set to 0 to disable wobble.");
            WobbleSpeed = Config.Bind("Overlay", "WobbleSpeed", 1.3f,
                "Speed multiplier for the diamond indicator wobble oscillation. " +
                "Higher values produce faster, more erratic movement.");

            Thrust_IR1 = Config.Bind("IRM-S1", "Motor thrust", 2750.0f,
                "Motor thrust in N. (2750.0f QoL default)");
            Thrust_S2 = Config.Bind("IRM-S2", "Motor thrust", 18000.0f,
                "Motor thrust in N. (18000.0f QoL default)");
            Thrust_MMR = Config.Bind("MMR-S3", "Motor thrust", 40000.0f,
                "Motor thrust in N. (28000.0f QoL default)");

            Burn_IR1 = Config.Bind("IRM-S1", "Motor burn time", 2.0f,
                "Motor burn time in seconds. (2.0f QoL default)");
            Burn_S2 = Config.Bind("IRM-S2", "Motor burn time", 2.0f,
                "Motor burn time in seconds. (2.0f QoL default)");
            Burn_MMR = Config.Bind("MMR-S3", "Motor burn time", 2.2f,
                "Motor burn time in seconds. (2.2f QoL default)");

            Fuel_IR1 = Config.Bind("IRM-S1", "Fuel mass", 4.0f,
                "Fuel mass in kg. (4.0f QoL default)");
            Fuel_S2 = Config.Bind("IRM-S2", "Fuel mass", 25.0f,
                "Fuel mass in kg. (25.0f QoL default)");
            Fuel_MMR = Config.Bind("MMR-S3", "Fuel mass", 40.0f,
                "Fuel mass in kg. (40.0f QoL default)");

            HarmonyInstance = new Harmony(PluginGUID);
            HarmonyInstance.PatchAll();

            UnityEngine.SceneManagement.SceneManager.sceneLoaded += OnSceneLoaded;

            _seekerCueService = gameObject.AddComponent<SeekerCueService>();

            Log.LogInfo($"ScreamingMissiles v{PluginVersion} loaded!");
        }

        /// <summary>
        /// Missiles destroyed by a mission unload never raise UnitDisabled, and the next scene
        /// reuses instance IDs while Time.timeSinceLevelLoad restarts. Clear all static
        /// per-missile state and undo shared-asset edits whenever a scene loads.
        /// </summary>
        private void OnSceneLoaded(UnityEngine.SceneManagement.Scene scene, UnityEngine.SceneManagement.LoadSceneMode mode)
        {
            Patches.LOALPatch.ResetAllState();
            SeekerCueState.Reset();
            Patches.OffBoresightPatch.RestoreAll();
        }

        private void OnDestroy()
        {
            if (_seekerCueService != null)
            {
                Destroy(_seekerCueService);
                _seekerCueService = null;
            }

            UnityEngine.SceneManagement.SceneManager.sceneLoaded -= OnSceneLoaded;

            Patches.LOALPatch.ResetAllState();
            SeekerCueState.Reset();
            Patches.OffBoresightPatch.RestoreAll();

            HarmonyInstance?.UnpatchSelf();
            Instance = null;
        }

        private static readonly System.Collections.Generic.HashSet<string> WarnedUnknownWeapons
            = new System.Collections.Generic.HashSet<string>();

        /// <summary>
        /// Build the identifier used for missile-family lookups from a WeaponInfo asset.
        /// Combines the asset name ("AAM1_info") with the display name ("MMR-S3") so both
        /// stock and modded entries resolve regardless of which field carries the token.
        /// </summary>
        public static string WeaponKey(WeaponInfo info)
        {
            if (info == null)
                return string.Empty;

            if (string.IsNullOrWhiteSpace(info.weaponName))
                return info.name;

            return info.name + " " + info.weaponName;
        }

        /// <summary>
        /// Build the identifier used for missile-family lookups from a spawned missile.
        /// Prefers the weapon info because the GameObject name can carry a "(Clone)" suffix
        /// or be renamed by other mods.
        /// </summary>
        public static string WeaponKey(Missile missile)
        {
            if (missile == null)
                return string.Empty;

            WeaponInfo info = null;
            try { info = missile.GetWeaponInfo(); }
            catch (System.Exception) { }

            string key = WeaponKey(info);
            if (!string.IsNullOrWhiteSpace(key))
                return key;

            return missile.name;
        }

        /// <summary>
        /// Resolve the missile family for an identifier, warning once per unrecognized name so
        /// silent IRM-S1 fallbacks are visible in the log.
        /// </summary>
        public static MissileType ResolveType(string weaponName)
        {
            MissileType type;
            if (MissileTypeResolver.TryResolve(weaponName, out type))
                return type;

            if (!string.IsNullOrWhiteSpace(weaponName) && WarnedUnknownWeapons.Add(weaponName))
            {
                Log?.LogWarning(
                    $"[TypeMap] Unrecognized IR weapon '{weaponName}' — falling back to IRM-S1 tuning.");
            }

            return MissileType.IRM_S1;
        }

        public static float GetOffBoresightAngle(string weaponName)
        {
            switch (ResolveType(weaponName))
            {
                case MissileType.IRM_S2:
                    return OffBoresightAngle_S2.Value;
                case MissileType.MMR_S3:
                    return OffBoresightAngle_MMR.Value;
                default:
                    return OffBoresightAngle_IR1.Value;
            }
        }

        public static float GetFiringGateAngle(string weaponName)
        {
            switch (ResolveType(weaponName))
            {
                case MissileType.IRM_S2:
                    return FiringGateAngle_S2.Value;
                case MissileType.MMR_S3:
                    return FiringGateAngle_MMR.Value;
                default:
                    return FiringGateAngle_IR1.Value;
            }
        }

        public static float GetMaxTurnRate(string weaponName)
        {
            switch (ResolveType(weaponName))
            {
                case MissileType.IRM_S2:
                    return MissileMaxTurnRate_S2.Value;
                case MissileType.MMR_S3:
                    return MissileMaxTurnRate_MMR.Value;
                default:
                    return MissileMaxTurnRate_IR1.Value;
            }
        }

        public static float GetFlareRejection(string weaponName)
        {
            switch (ResolveType(weaponName))
            {
                case MissileType.IRM_S2:
                    return FlareRejection_S2.Value;
                case MissileType.MMR_S3:
                    return FlareRejection_MMR.Value;
                default:
                    return FlareRejection_IR1.Value;
            }
        }

        public static void GetMotorTuning(string weaponName, out float thrust, out float burnTime, out float fuelMass)
        {
            switch (ResolveType(weaponName))
            {
                case MissileType.IRM_S2:
                    thrust = Thrust_S2.Value;
                    burnTime = Burn_S2.Value;
                    fuelMass = Fuel_S2.Value;
                    return;
                case MissileType.MMR_S3:
                    thrust = Thrust_MMR.Value;
                    burnTime = Burn_MMR.Value;
                    fuelMass = Fuel_MMR.Value;
                    return;
                default:
                    thrust = Thrust_IR1.Value;
                    burnTime = Burn_IR1.Value;
                    fuelMass = Fuel_IR1.Value;
                    return;
            }
        }

        public static bool IsLoalEnabledForMissile(string weaponName)
        {
            return EnableLOAL.Value && ResolveType(weaponName) == MissileType.MMR_S3;
        }
    }
}
