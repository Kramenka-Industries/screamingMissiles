# Agent Notes

## Build / test

- `nuget.config` already declares the BepInEx NuGet source
  (`https://nuget.bepinex.dev/v3/index.json`), so plain `dotnet restore` works. Only add it with
  `dotnet nuget add source` if the config file is bypassed.
- `dotnet build AIM9XMod.csproj -c Release` builds the plugin (net472).
- `dotnet test AIM9XMod.Tests/AIM9XMod.Tests.csproj -c Release` runs the unit tests (net8.0).
  Pure logic lives in `Logic/` and is linked into the test project; game-facing code is not
  testable outside the game, so keep decision math in `Logic/`.
- Version lives only in `<Version>` in `AIM9XMod.csproj`; `Plugin.PluginVersion` reads it from
  the `BepInEx.PluginInfoProps` generated `PluginInfo.PLUGIN_VERSION`. Do not hardcode it again.

## Game facts worth remembering

- `CombatHUD.targetList` / `WeaponManager.targetList`: **index 0 is the primary (diamond-marked)
  target**. `AddTargetList` inserts at 0, `ShowTargetInfo`/`DeselectLast`/`Fire` read `[0]`, and
  `SalvoFire` launches in list order 0..n-1 passing each target into `Spawner.SpawnMissile`.
- `Spawner.SpawnMissile` calls `missile.SetTarget(target)` before `IRSeeker.Initialize(target, ...)`,
  so `IRSeeker.targetUnit` at `Initialize` is the per-missile launch target.
- `IRSeeker.Initialize` subscribes `targetUnit.onAddIRSource += IRSeeker_OnTargetFlare`;
  `IRSeeker.LoseLock` unsubscribes and calls `missile.SetTarget(null)`. Any code that clears
  `IRTarget`/`targetUnit` itself must also drop that subscription — vanilla
  `IRSeeker_OnTargetFlare` dereferences `IRTarget.transform` unconditionally.
- `HUDMissileState` is a UI widget instantiated by `CombatHUD.ShowWeaponStation`; its GameObject
  name is the UI prefab (`MissileUI(Clone)`), never a missile name. Resolve missile families from
  `weaponStation.WeaponInfo` (`Plugin.WeaponKey(info)`).
- `WeaponInfo.targetRequirements` is a shared ScriptableObject asset: per-asset writes affect both
  teams and persist across missions. Snapshot and restore them (`OffBoresightPatch.RestoreAll`).
- `Missile.Motor` uses `burnRate = fuelMass / burnTime` against `rb.mass`; single-burn delta-v is
  `thrust * burnTime / ((mass + (mass - fuelMass)) / 2)`. HUD range and AI envelopes read the
  prefab, so keep delta-v constant (`Logic/MotorMath.cs`) instead of changing thrust freely.
- Missiles destroyed by a scene unload never raise `UnitDisabled`. Static per-missile state must be
  cleared on `SceneManager.sceneLoaded`, and `Time.timeSinceLevelLoad` restarts per scene, so never
  subtract timestamps from different scenes.

## Debug: LOAL diamond-target priority

To trace why a missile ignores the diamond-marked target set `ShowLoalTargetDebug = true` in
`BepInEx/config/com.modder.aim9xmod.cfg` (under `[Debug]`) before launching a missile.

Log lines prefixed `[LOAL-DBG]` will appear in the BepInEx console and show:

- Contents of `CombatHUD.targetList` at launch time
- Which assignment path succeeded (vanilla launch target, HUD primary, HUD-list round-robin, or
  prelaunch cue) and with what target
- The final preferred target assigned to the missile
- Per-check rejection reasons during the in-flight seeker scan (angle, range, LOS, IR heat, flare)
- Whether the eventual lock matched the preferred target or overrode it
