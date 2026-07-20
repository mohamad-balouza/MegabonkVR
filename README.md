# MegabonkVR — real stereo VR mod for Megabonk

In-world stereo VR (true 3D depth, 6DoF head-tracked camera, you stand inside the world) for
**Megabonk** (Steam, developer Ved), keeping normal third-person gameplay and gamepad/keyboard
controls. DMC5/REFramework-style "real VR" — NOT virtual cinema, NOT first-person, no motion
controllers. HMD: Quest 3 via Virtual Desktop (VDXR or SteamVR); any OpenXR runtime works.

**Status (2026-07-18): fully playable.** Stereo + head tracking + decoupled comfort camera +
readable UI all confirmed working in-headset by the author.

---

## Current state

| Milestone | Status |
|---|---|
| M1 Spike: OpenXR injection into 2023.2 IL2CPP build | ✅ done (checkpoints A–D) |
| M2 Camera: decoupled VR rig, recenter, comfort | ✅ done, user-confirmed (comfort/shake/scale good) |
| M3 UI: HUD/menus on floating panel + artifact hide-list | ✅ done, user-confirmed |
| M4 Rendering audit (PPv2/MK.Toon per-eye) | ⏸ no artifacts reported; audit only if something shows up |
| M5 Polish (perf knobs, VR low-HP vignette) | ⏳ backlog |
| M6 Safety (leaderboard-off) + Thunderstore publish | ⏳ backlog — leaderboard patch is the top priority next task |
| Head-motion stutter fix | ⏸ parked by author (details below) |

## Game / environment facts (verified)

- Game dir: `D:\SteamLibrary\steamapps\common\Megabonk` (game v1.0.69 at time of writing)
- Unity **2023.2.22f1**, IL2CPP (metadata v29.1, NOT obfuscated), Built-in RP, PPv2, MK.Toon,
  Rewired input, **runs D3D11** (D3D12Core.dll ships but unused; we launch with `-force-d3d11`)
- Loader: **BepInEx 6.0.0-be.755 IL2CPP win-x64** (Thunderstore community standard,
  `BepInEx-BepInExPack_IL2CPP` 6.0.755) — already installed in the game dir with interop generated
- No anti-cheat (no EAC/VAC). ONLY risk: **global leaderboard bans for modded scores** (dev
  server-bans cheaters; community norm = disable score upload when modded). See backlog #1.
- No other VR mod exists for this game (this is the first).
- Camera: custom (no Cinemachine), classes in `Assets.Scripts.Camera` ns: `CameraMovement`,
  `CameraInput`, `CameraBob`, `CameraShakerController`, `CameraFollowBean`, `ECameraState`.
  (We never needed to patch them — the rig decoupling was enough.)

## How it works (architecture)

Boot chain:
1. **Drop-in native XR**: `UnityOpenXR.dll` + `openxr_loader.dll` (from **com.unity.xr.openxr
   1.17.1** registry tarball) live in `Megabonk_Data\Plugins\x86_64\`;
   `UnitySubsystemsManifest.json` in `Megabonk_Data\UnitySubsystems\UnityOpenXR\`. The stock
   UnityPlayer scans that folder at every boot and registers "OpenXR Display"/"OpenXR Input"
   subsystem descriptors. Discovery is boot-time ONLY — files must exist before launch.
2. **`Plugin.Load()`** (src/MegabonkVR/Plugin.cs): config binds, `DllImportResolver` for
   UnityOpenXR (engine loads it lazily; absolute-path resolve), ClassInjector registrations,
   spawns the driver GameObject. **No engine/interop calls here — they hard-crash** (see landmines).
3. **`VrSpikeBehaviour`** (Spike/): first Update → checkpoint A (descriptor enumeration),
   OpenXR runtime selection (`XR_RUNTIME_JSON`; VDXR/SteamVR/registry detection in
   Xr/XrRuntimeSelector.cs), then auto-starts XR after `AutoStartDelaySeconds`.
4. **`OpenXrBootstrap`** (Xr/): hand-rolled replacement for Unity's OpenXRLoader — P/Invokes
   UnityOpenXR exports directly (Xr/OpenXrNative.cs mirrors OpenXRLoaderBase.cs 1.17.1):
   load loader lib → proc-addr hook passthrough → `session_InitializeSession` → callbacks →
   `NativeConfig_SetRenderMode(0)` (**MultiPass — mandatory**, no stereo-instanced shader
   variants exist in this build) → create display+input subsystems from descriptors →
   on XrReady: display.Start(), `session_BeginSession`, input.Start(). Message loop pumped
   every frame from the behaviour. No XR Management / ScriptableObjects involved at all.
5. **`VrCameraRig`** (CameraRig/): own DontDestroyOnLoad GO. Follows game camera **position +
   yaw only** (smoothed, `YawFollowSpeed`); VR child camera gets full 6DoF HMD pose
   (`InputTracking.GetLocalPosition/Rotation(XRNode.CenterEye)`) as local pose each LateUpdate.
   Game camera keeps rendering the flat desktop window (`stereoTargetEye = None`) so game logic
   (Camera.main) and desktop mirror stay intact. `XRDevice.DisableAutoXRCameraTracking` on ours.
6. **`VrUiManager`** (Ui/): redirects every screen-space root canvas to a hidden
   **orthographic** capture camera (`orthographicSize = Screen.height/2` ⇒ canvas scaleFactor
   stays 1 — critical, perspective capture broke UI-particle scaling) rendering into a
   screen-sized RT on an unnamed layer; a world-space canvas + RawImage panel on the rig shows
   the RT (`PanelDistance`/`PanelWidth`). Per-frame **hide-list** (`HideObjects` config)
   suppresses UI that composites badly on a panel: `Particles_UI` (additive level-up
   burst/confetti → opaque yellow blobs) and `ColorFilter/GoldFilter/WaterFilter/LowHpFilter`
   (fullscreen tints → floating grey card). Everything restored on XR shutdown.

### In-game controls
- **F9** — toggle XR on/off
- **F10** — recenter (captures current head pos/yaw as forward)
- **F11** — dump UI diagnostics to log (nested canvases, particle systems, big translucent
  graphics) — use this whenever a UI artifact appears, it identifies the object by name

### Config (`<Game>\BepInEx\config\com.mohamad.megabonkvr.cfg`)
`Enabled`, `AutoStartXR`, `AutoStartDelaySeconds`, `XrRuntimeJson` (empty = system default;
point at `libs/native/mockruntime/unity-mock-runtime.json` for headless testing),
`Camera.YawFollowSpeed`, `UI.PanelDistance`, `UI.PanelWidth`, `UI.HideObjects`.

## Dev workflow

```powershell
dotnet build src\MegabonkVR\MegabonkVR.csproj     # refs live in game's BepInEx\core + interop
powershell -File tools\install.ps1                 # deploys plugin + native bits to game dir
# launch Megabonk (Steam launch options: -force-d3d11), read <Game>\BepInEx\LogOutput.log
```
- **Headless full-chain test without a headset**: set `XrRuntimeJson` to the Unity mock runtime
  json in `libs/native/mockruntime/` → launch flat → log shows CHECKPOINT A/B/C pass and
  1512×1680 eye textures. Mock gives a static origin pose (checkpoint D needs real HMD).
- **NEVER deploy or Stop-Process while the game runs** (DLL is locked; and killing the process
  kills the user's session — this happened once). Pattern used: background watcher that waits
  for process exit then runs install.ps1.
- `Player.log`: `%USERPROFILE%\AppData\LocalLow\Ved\Megabonk\Player.log` (boot-time
  `[Subsystems]` lines prove manifest discovery).
- Git repo initialized, **no commits yet** — make an initial commit before major new work.

## ⚠ IL2CPP interop landmines (each one was a real crash/failure in this build)

1. **No engine/interop calls in `BasePlugin.Load()`** — hard native crash. Defer to a
   MonoBehaviour's first Update.
2. **`SubsystemManager.GetSubsystemDescriptors<T>` throws `VerificationException`**
   (Il2CppInterop codegen bug w/ interface-constrained generics) and
   **`GetAllSubsystemDescriptors(List<ISubsystemDescriptor>)` crashes natively.**
   Working path (Xr/SubsystemDescriptors.cs): read static field
   `SubsystemDescriptorStore.s_IntegratedDescriptors`, create via
   `SubsystemDescriptorBindings.Create(descriptor.m_Ptr)` +
   `SubsystemManager.GetIntegratedSubsystemByPtr(ptr)`.
3. **Managed descriptor list is empty until SubsystemManager's il2cpp cctor runs** — force with
   `IL2CPP.il2cpp_runtime_class_init(IL2CPP.GetIl2CppClass("UnityEngine.SubsystemsModule.dll","UnityEngine","SubsystemManager"))`.
4. **DllImport("UnityOpenXR") fails** without a `NativeLibrary.SetDllImportResolver` to the
   absolute path (engine loads the native lib lazily; Plugins dir not on search path).
5. **CS0656 NullableAttribute conflict** with Il2Cppmscorlib — solved by in-source attribute
   definitions (src/MegabonkVR/Properties/NullableAttributes.cs). Don't delete that file.
6. **`CommonUsages` / `TryGetFeatureValue<T>` are stripped** from this build;
   `InputTracking.GetLocalPosition/GetLocalRotation(XRNode)` survived — use those.
   When unsure what survived, use the reflection dumper pattern (MetadataLoadContext over
   `BepInEx\interop\*.dll`) before writing interop code.
7. Prefer **non-generic** interop APIs everywhere (`GetComponent(Il2CppType.Of<T>()).TryCast<T>()`).

---

## Backlog for next sessions (in recommended order)

### 1. Leaderboard-off safety patch (M6 part 1 — DO THIS FIRST, ban-risk while playing modded)
Until it exists: **manually disable score upload in the game's own settings.**
Research already done — metadata symbols found:
- Game-side: `SteamLeaderboardsManagerNew`, `QueueLeaderboardUpload`, `LeaderboardUploadQueued`,
  `UploadLeaderboardScore`, `OnLeaderboardScoreUploaded`, `isLeaderboardUploadInProgress`,
  `upload_score_to_leaderboard` (looks like the settings key for the in-game toggle),
  `leaderboardBannedPlayers`, `skippingLeaderboards`, `numRunsForLeaderboards`.
- Steamworks-side: `SteamUserStats.UploadLeaderboardScore` / `ISteamUserStats_UploadLeaderboardScore`.
Plan: reference `BepInEx\interop\Assembly-CSharp.dll`, dump `SteamLeaderboardsManagerNew` API
(reflection dumper), Harmony-prefix `QueueLeaderboardUpload` (and/or the Steamworks
`UploadLeaderboardScore` wrapper) to no-op while the mod is enabled. Config
`Safety.DisableLeaderboardUpload` **default true**, log loudly when a blocked upload happens.
BepInEx 6 IL2CPP Harmony works on interop methods (game modding template used it:
github.com/Oksamies/MEGABONK_SIMPLE_MOD). New file: `src/MegabonkVR/GamePatches/LeaderboardPatches.cs`.

### 2. Head-motion stutter (parked by author — "not always the case, slight")
Hypothesis: pose applied in our `LateUpdate` races the game camera's own LateUpdate movement
(script-order), and/or pose sampled too early vs render. Fix: apply HMD pose in
`Application.onBeforeRender` (subscribe via interop delegate) instead of/in addition to
LateUpdate; also move rig-follow there. Compare. If interop event subscription is painful,
try `Il2CppInterop DelegateSupport.ConvertDelegate<Action>` into `Application.add_onBeforeRender`.

### 3. VR low-HP vignette (replaces hidden `LowHpFilter`)
We hide the game's fullscreen tints (grey-card artifact). Low-HP feedback is gameplay-relevant.
Build a head-locked red vignette: small canvas/quad parented to the **VR camera** (not rig),
alpha driven by player HP — find HP via `Assembly-CSharp` (dump for Health/Player classes) or
cheaper: hook the same state that toggles `LowHpFilter.SetActive` (Harmony postfix) and mirror
its on/off into our vignette.

### 4. Performance / polish (M5)
- Config: `XRSettings.eyeTextureResolutionScale` knob (interop property confirmed present).
- MultiPass doubles draw calls + the flat mirror renders a 3rd view. Option: config to disable
  game-camera rendering during runs (set `targetTexture` to a dummy 1×1 RT or `enabled=false` —
  but verify game logic that reads Camera.main still behaves; that's why we kept it rendering).
- `XRSettings.gameViewRenderMode` for mirror control.
- Frame-timing capture in a late-game horde (worst case) before/after.

### 5. M4 rendering audit (only if artifacts appear)
No per-eye artifacts reported so far (MK.Toon fine under MultiPass; PPv2 doesn't run on the VR
camera at all since it has no PostProcessLayer — if the HMD image ever looks too "flat" vs the
mirror, that's why; copying PostProcessLayer from the game camera is the experiment, with
screen-space effects (vignette/CA/motion blur/TAA) disabled per-eye).

### 6. Thunderstore publish (M6 part 2) — the user is undecided; ask before doing
This would be the **first VR mod for Megabonk**. Checklist:
- **Package layout**: zip with `manifest.json` (name `MegabonkVR`, version_number, website_url,
  description ≤250 chars, `dependencies: ["BepInEx-BepInExPack_IL2CPP-6.0.755"]`), `README.md`,
  `icon.png` (exactly 256×256), and the plugin under `plugins/` per BepInExPack convention
  (mod managers map `plugins/` → `BepInEx/plugins/`). Community: `megabonk` on thunderstore.io.
- **⚠ The hard part — native files**: r2modman/Gale install only into the profile's BepInEx
  folders; they will NOT place `UnityOpenXR.dll`/`openxr_loader.dll` into
  `Megabonk_Data\Plugins\x86_64\` or the `UnitySubsystems` manifest into `Megabonk_Data\`.
  Solution (UUVR-patcher pattern): ship the native files inside the plugin folder as content,
  and at `Load()` time (safe: pure file I/O, no engine calls) check-and-copy them into the game
  dir next to `Environment.ProcessPath`, then log "restart required" on first install (boot-time
  discovery). Second launch activates XR. Handle in-use/locked files gracefully.
- **Safety default**: leaderboard-off patch (backlog #1) must ship enabled by default + README warning.
- **Licensing**: our code is original (no UUVR code copied — recipe only), so license is our
  choice (MIT suggested). Redistributing Unity's `UnityOpenXR.dll`/`openxr_loader.dll` follows
  the same accepted community practice as LCVR/RepoXR/UUVR (Unity Companion License, used with
  Unity runtime) — note it in THIRD-PARTY notices. OpenXR loader is Apache-2.0 (Khronos).
- **README content**: Quest 3 + Virtual Desktop setup (VDXR or SteamVR), SteamVR/other OpenXR
  runtimes, `-force-d3d11` launch option, F9/F10/F11 keys, config reference, known limitations
  (no motion controllers by design, mirror shows flat view, leaderboard upload disabled).
- Optional: Rai Pal compatibility note; NexusMods mirror (scene also uses MelonLoader there —
  BepInEx-only is fine, just say so).

## Reference material (already in repo / scratch)
- `libs/native/openxr/` — the exact native bits deployed (OpenXR plugin 1.17.1)
- `libs/native/mockruntime/` — Unity mock OpenXR runtime for headless tests
- Unity OpenXR package source (init sequence reference): package tarball
  `com.unity.xr.openxr-1.17.1` from `download.packages.unity.com` (Runtime/*.cs, esp.
  OpenXRLoader.cs / OpenXRLoaderBase.cs / OpenXRRenderSettings.cs)
- External references: DaXcess/LCVR + RepoXR (runtime init recipe, Mono), Raicuparta/uuvr
  (IL2CPP patterns, UI redirect), DSprtn/GTFO_VR_Plugin (manual-compositor fallback — never needed)
- Claude project memory: `megabonk-vr-project` + `megabonk-vr-spike-results` (landmine list)
