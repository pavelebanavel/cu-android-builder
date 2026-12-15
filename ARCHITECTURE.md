# Architecture: what owns what

Port of **Casualties: Unknown** (Windows, Unity 2022.3.62f3, Mono, x86_64) to **Android**
(arm64, IL2CPP, GLES3, URP 14). Package `com.pavelebanavel.casualtiesunknown.port`,
minSdk 26, target 33.

This file is the responsibility map. It answers one question: *which file owns which part
of the port, and what has to stay true when it changes.* `AGENTS.md` at the repository root
makes reading this file the first step of any task. When a responsibility moves, move the
line here in the same change.

Paths are relative to the repository root unless stated otherwise.

---

## 1. The shape of the port

The shipped APK is not converted. The builder compiles its own empty Android player from
`unity/Port` and transplants the game into it:

1. The game's `Assembly-CSharp.dll` is decompiled, patched and **recompiled** as the
   player's own `Assembly-CSharp`. IL2CPP compiles code; the shipped Mono assembly and its
   armeabi-v7a player cannot run on arm64.
2. Mods' Harmony patches are applied to that assembly **at build time**, by rewriting IL.
   Nothing patches at runtime, and the Harmony assembly inside the player is a no-op.
3. The shipped serialized content — levels, `resources.assets`, `sharedassets*`, shaders,
   textures — is copied into the skeleton and rewritten for GLES3.
4. The player tree is zipped, aligned and signed.

Three consequences shape almost every decision in this repository:

- **Generated code is not source.** `unity/Port/Assets/Game/Game.cs` is produced from the
  user's game on every build and is gitignored. Port fixes go into the generator, never into
  the generated file.
- **The player's code and the game's data are built separately**, then combined in a
  *stage* directory. A stale stage silently keeps old assets.
- **Nothing from the game may be stored here.** `scripts/check_public_tree.py` enforces it in
  CI; `LEGAL.md` explains the legal side.

---

## 2. Pipeline and its owners

`make_apk.py` is the public one-command entry point: it locates the tools, builds the Python
environment, decompiles, generates the game source, does one bootstrap compile, and then
runs `scripts/build_port.sh` with the right environment. `scripts/build_port.sh` is the same
pipeline for development, assuming the environment already exists.

A **stage** (`work/stage-neutral`, `work/stage-debug`, or `work/stage` for `make_apk.py`) is
a copy of the game's data folder with the Android fixes applied, plus the player skeleton.
The build overwrites its code half with the freshly built player and packages the result.

| # | Step | Owner | Produces |
|---|------|-------|----------|
| 1 | Resolve Unity, SDK, NDK, game, mods | `make_apk.py` | `work/`, `.venv` with UnityPy, Pillow, astc-encoder-py, lz4 |
| 2 | Decompile | `make_apk.py` → `ilspycmd` | `work/Assembly-CSharp.decompiled.cs` |
| 3 | Game source + port fixes | `scripts/make_game_source.py` | `Assets/Game/Game.cs`, stubs in `Assets/Game/Port/` |
| 4 | Mod conversion | `scripts/prepare_mods.sh` | shims, rewritten mods, `portmods.accessors` in `Assets/Plugins/Mods/` |
| 5 | Player build | `scripts/build_port.sh` → Unity `BuildScript.BuildOnly`, `ModBuildHook` | `build/probe.apk` (IL2CPP, arm64, GLES3) with the patches baked in |
| 6 | Stage content (only when `PORT_GAME_DATA` is set) | `scripts/stage_apk.py`, `scripts/patch_assets.py`, `scripts/patch_platform.py` | stage with the game's data, GLES3 shaders/textures, Android player settings, Android build stamps |
| 7 | Player transplant | `scripts/build_port.sh` | stage's `libil2cpp.so`, `global-metadata.dat`, `RuntimeInitializeOnLoads.json`, `ScriptingAssemblies.json`, `Managed/Resources` and `classes.dex` match the fresh player |
| 8 | Activity and manifest | `scripts/patch_activity.py`, `scripts/patch_manifest.py` | manifest points at the port's activity; `VIBRATE` granted |
| 9 | Icon | `scripts/patch_icons.py` | adaptive icon from `scripts/icon/*.png` |
| 10 | Package | `scripts/package_apk.py` | zipaligned, debug-signed `build/CasualtiesUnknown.apk` |
| 11 | Install and observe | `--install`, `scripts/device_run.sh`, `scripts/cushell.py` | app started, stale IL2CPP caches cleared, logs and screenshots in `work/phone/` |

Two facts about step 6 and 7 that cause most "my change did nothing" confusion:

- `make_apk.py` sets `PORT_GAME_DATA`, so it **rebuilds the stage from the game every time**.
  A plain `scripts/build_port.sh` does **not**: it reuses `work/stage-neutral` as-is. After
  changing `patch_assets.py`, `stage_apk.py` or an asset-side script, rebuild with
  `PORT_GAME_DATA` set or delete the stage. Shader programs are the one exception: they are
  compiled into the fresh player from `Assets/Shaders/Fallback/`, so a cached-stage build
  runs `patch_assets.py --shaders-only` and re-syncs them (textures, audio, platform and
  player settings still need a re-stage).
- The stage's IL2CPP half is replaced on every build, but only the parts listed in step 7.
  Anything else Unity produces (a new native library, a new data file) has to be added to
  `scripts/build_port.sh` explicitly.

---

## 3. Repository map

| Path | Owns |
|------|------|
| `make_apk.py` | public build: checks, venv, decompilation, first compile, environment for `build_port.sh` |
| `scripts/` | one job per script; the catalogue is in §6 |
| `tools/modconv/` | IL rewriting: mod rewrite, patch baking, field accessors, plugin bootstrap |
| `tools/modsupport/` | API shims the converted mods compile and run against |
| `unity/Port/` | the Android Unity project that becomes the player |
| `unity/2022.3.62f3/` | locally installed Unity editor (gitignored) |
| `decomp/` | decompiled game and mods (local only, never published) |
| `input/game/`, `input/mods/` | the user's game and mods (local only) |
| `work/` | stages, mod staging, phone captures, scratch |
| `build/` | APKs, donor, builder zip |
| `logs/` | `build.log`, `bootstrap.log`, `patch_assets.log`, `unity/Port/logs/modbuild.log` |
| `AGENTS.md` | execution contract: commands, rules, first read |
| `AGENT_HANDOFF.md` | working memory: decisions, build history, device facts |
| `PLAN.md` | the original recon and plan |
| `notes/` | local research notes, gitignored |

---

## 4. `unity/Port` — the player project

Paths in this section are relative to `unity/Port/`.

Only three things are compiled into the player: the recompiled game
(`Assets/Game/Game.cs`), the port code (`Assets/Game/Port/`, `Assets/Game/PortDebug/`), and
the converted mods plus shims (`Assets/Plugins/Mods/`). Everything else supports the build.

### 4.1 Editor code (runs inside Unity)

| File | Owns |
|------|------|
| `Assets/Editor/BuildScript.cs` | player settings and the build: IL2CPP, arm64, GLES3, orientation, always-included shaders (stock and fallback), `PORT_*` switches, debug-shell define, output path, the `Build Finished` line the script greps for |
| `Assets/Editor/ModBuildHook.cs` | runs `modconv` on the freshly compiled `Assembly-CSharp.dll` before IL2CPP consumes it; `logs/modbuild.state` stops it from patching the same assembly twice |
| `Assets/Editor/stock_shaders.txt`, `Assets/Editor/fallback_shaders.txt` | shader lists put into Always Included Shaders, so Unity compiles them for GLES3 inside the player |
| `Assets/Editor/material_variants.json` | (shader, keywords) pairs the build pre-warms, so the phone does not compile those variants at runtime |

`BuildScript` has two phases on purpose: `Port/1 Configure` writes player settings and needs
an editor restart before `Port/2 Build`, because Unity reads some settings at editor start.
`build_port.sh` calls `BuildOnly` only; `make_apk.py` performs the bootstrap compile.

### 4.2 Runtime port code (`Assets/Game/Port/`)

The runtime classes register themselves with `[RuntimeInitializeOnLoadMethod]`, and the
MonoBehaviours survive scene loads with `DontDestroyOnLoad`; nothing has to be placed in a
scene.

| File | Owns |
|------|------|
| `PortEntry.cs` | the one runtime-init hook that exists in source. Its body is empty until `modconv` fills it with the mod bootstrap; this is why editing it requires a full player build, not a script recompile |
| `PortPaths.cs` | `Lang/` and `custommusic/` on Android: unpack from the APK's StreamingAssets into `persistentDataPath` once (`.port-unpack` stamp), then hand those paths to the game |
| `PortDisplay.cs` | landscape-first resolution seeding, and normalising a `settings.json` written in portrait |
| `PortInput.cs` | the only gate gameplay code uses for keys and pointer. `make_game_source.py` rewrites `Input.GetKey*` and `Input.mousePosition` to it; it asks the engine first, then the touch layer |
| `PortTouch.cs` | minigames: snaps the aiming "hand" to the finger on the press frame, so the raycast resolves where the player touched |
| `PortTouchMode.cs` | who drives: finger or physical device. A connected pad always wins; keyboard/mouse switch on activity; forced modes come from `PortMenu` |
| `PortTouchControls.cs` | touch controls part 2: a finger becomes the game's left or right mouse button; the fixed stick (left 40% of the screen, usable objects there still win), the hand/swap/spec/jump cluster (hold spec, slide to throw/bark/ragdoll), the edge panel (rack/unload only) and action-name-keyed virtual keys live here; exposes `Query`/`Held`/`Down`/`Up`/`Pointer` to `PortInput` |
| `PortTouchSkin.cs` | touch controls part 1: configuration (`touch/touch.json`) and textures — per-name PNGs in `persistentDataPath/touch/skin/`, code-drawn placeholders, hot reload |
| `PortTouchProtoArt.cs` | the embedded PNGs of the stick and the cluster and their inverted pressed look; a file of the same name in `touch/skin/` still wins |
| `PortTouchSkip.cs` | hold-to-skip the intro (ring at 0.2 s, pause key at 1 s) |
| `PortMenu.cs` | port settings as an object in the camp menu (touch mode rows Touch: auto / Touch: always / Touch: never, plus a Force vibration off switch), saved to `touch/touch.json` |
| `PortPad.cs` | managed half of the pad backend: the methods `modconv` rewrites SDL's `DllImport`s to call; forwards to Java `PortPadBridge`. Also owns the rumble gate: the device's own vibration motor (`hasVibrator`) and the Force vibration off switch, so rumble needs no pad. Only the GamepadSupport mod calls it, so a build without that mod has no vibration at all |
| `PortGamepadFixes.cs` | `PadTrace`: mirrors Unity and mod log messages and pad state into `padtrace.log`; creates `BepInEx/config` early. It is an instrument, not a fix |
| `ComponentHolderShim.cs` | the VisualScripting extension methods the decompiled source calls (`GetComponent<T>` on `UnityEngine.Object`, `GetOrAddComponent`, ...) |
| `SteamManagerStub.cs`, `RPCManagerStub.cs` | replace the Windows-only Steam and Discord managers the decompiled source expects |
| `Assets/Game/PortDebug/PortDebugShell.cs` | in-game console, compiled only with `PORT_DEBUG_SHELL`; the remote end is `scripts/cushell.py` |

### 4.3 Java (`Assets/Plugins/Android/com/pavlevan/ports/`)

| File | Owns |
|------|------|
| `UnityPlayerActivity.java` | the activity in front of Unity's player. Android maps a mouse's right button to `KEYCODE_BACK` before the app sees it; this rebuilds it as a real secondary-button event, so right-click works and rebinding sees a mouse button instead of Escape |
| `PortPadBridge.java` | reads the gamepad events Android already delivers, maps key/axis codes to SDL indexes, appends raw events to `padtrace.log`, reports `hasVibrator()`, and drives the phone vibrator for rumble |

### 4.4 The rest of the project

| Path | Owns |
|------|------|
| `Assets/Scenes/Empty.unity` | the only scene; the game builds its own world at runtime |
| `Assets/Settings/` | URP assets used by the player build |
| `Assets/Shaders/Fallback/` | generated stand-ins for the game's `Shader Graphs/*` shaders (see §7) |
| `Assets/Resources/PortTouch/` | source art for the port UI. The stage keeps the game's own `resources.assets`, so runtime art is loaded from files (`PortTouchSkin`) or embedded in code (`PortMenu`) |
| `Assets/Plugins/Mods/` | converted mods and shims, produced by `prepare_mods.sh`; the DLLs are gitignored |
| `ProjectSettings/` | bundle id, min/target SDK, build settings |

---

## 5. Mods: conversion and shims

Mods are ordinary BepInEx 5 plugins. Their `Harmony.Patch` calls never run on the phone;
instead the patch bodies are compiled into the game assembly.

### 5.1 `scripts/prepare_mods.sh` — rewrite the mods

1. Builds and copies the three shims (`0Harmony.dll`, `BepInEx.dll`, `DiscordRPC.dll`).
2. For every other DLL in the mods folder, runs
   `modconv rewrite <src> <dst> --search ... --accessors-out portmods.accessors`.
   Rewriting needs an **unpatched** `unity/Port/Library/ScriptAssemblies/Assembly-CSharp.dll`
   to resolve the game's types; the script refuses to run without it.
3. Deduplicates the accessor manifest and fails if the expected mods produced nothing.

Input folder: `input/mods/`, `mods/`, `*.dll` next to `make_apk.py`, or the game's
`BepInEx/plugins` — whichever is found first. `PORT_MODS_SRC` overrides it.

### 5.2 `tools/modconv` — two modes

`rewrite` works on a mod assembly and is called by `prepare_mods.sh`. The default mode (no
verb) works on the game assembly and is called by `ModBuildHook` during the player build.

Passes that change the **mod** (run from `AccessorSupport.RewriteMod`):

| File | Owns |
|------|------|
| `AccessorSupport.cs` (rewrite half) | `AccessTools.FieldRefAccess` call sites become delegates bound to accessors that will exist in the game assembly; also normalises references and renames an assembly whose name cannot be a file name (`QoL Unknown` → `QoL.Unknown`) |
| `SdlPadSupport.cs` | GamepadSupport's SDL2 `DllImport` bodies become calls into `PortPad`; the mod's own axis, deadzone, binding and menu code stays |
| `RumbleSlotSupport.cs` | `Rumble.Send` reads the slot from `XInput.Slot`, which stays -1 on the SDL path; point it at `PadInput.Slot`. Also removes the pad-only gates: `SdlPad.Slot` and `SdlPad.Write` pass while `PortPad.RumbleAllowed` (motor present, not forced off), and `Rumble.Writer` becomes `PortPad.WriteRumble`, so rumble works with no controller |
| `PadBaseInputSupport.cs` | injects `mousePresent => true` into the mod's `PadBaseInput`; without it `StandaloneInputModule` skips every pointer event on a phone |
| `QoLControllerSupport.cs` | empties QoL's own `ControllerInputManager.Update`; it drives a Windows cursor and fights GamepadSupport for the pointer |
| `QoLEmptySlotSupport.cs` | null-guards QoL's container transfer, which otherwise throws when an item is released on an empty hand |

Passes that change the **game assembly** (run from `Program.cs` during `patch`):

| File | Owns |
|------|------|
| `AccessorSupport.cs` (patch half) | emits the `__port_ref_*` field accessors the rewritten mods bind to |
| `EngineProxySupport.cs` | emits `PortEngine` proxies for patched `UnityEngine.*` methods and redirects call sites inside the game assembly (e.g. `Input.GetMouseButton`) |
| `RaycastPointerSupport.cs` | points UI raycast call sites at the pad cursor, so mod UI follows the virtual pointer |
| `BootstrapSupport.cs` | fills `PortEntry.Boot` with a bootstrap that adds every converted plugin component to one persistent GameObject; also emits the baked static state |
| `StaticStateSupport.cs` | bakes the size of static collections that a mod grows while its transpilers run, because that growth code no longer exists at runtime |
| `SelfReferenceSupport.cs` | repairs type references scoped to `Assembly-CSharp.dll` itself, which IL2CPP otherwise rejects as "Unresolved type reference" |
| `Program.cs` | verbs, Harmony patch application, branch widening, core-type rehoming, output validation |

`PluginMergeSupport.cs` is **not wired into either verb**; plugin assemblies are compiled by
Unity as ordinary managed plugins. Do not assume it runs.

### 5.3 `tools/modsupport` — the runtime shims

| Project | Owns |
|---------|------|
| `harmony/` | a `0Harmony` with the attributes and API surface the mods compile against. `Patch`, `PatchAll` and friends **do nothing** — this is the no-op that makes runtime patching impossible by design |
| `bepinex/` | `BaseUnityPlugin`, logging, config files, paths, plugin metadata. `ConfigFile.Save` retries and degrades to a warning instead of killing a plugin's `Awake` |
| `discordrpc/` | a stub with the members QoL touches; the real assembly pulls in Windows registry APIs |

A mod that needs a new BepInEx or Harmony API gets it here, then the mods are prepared
again. A mod that needs different IL gets a new pass in `tools/modconv`.

---

## 6. Script catalogue

Build and conversion:

| Script | Owns |
|--------|------|
| `make_apk.py` | public one-command build and environment check (`--check`) |
| `scripts/build_port.sh` | full dev build: converter, mods, Unity, transplant, package |
| `scripts/build_debug.sh` | the same build with `PORT_DEBUG_SHELL=1` and its own stage |
| `scripts/make_game_source.py` | decompiled game → `Game.cs`; every fix is exact text with an expected count |
| `scripts/prepare_mods.sh` | shims and mod rewriting |
| `scripts/package_apk.py` | zip layout, splitting, deflate rules, alignment, signing |

Asset surgery (stage side):

| Script | Owns |
|--------|------|
| `scripts/stage_apk.py` | donor player skeleton + the game's data; Mono and IL2CPP paths; drops Windows-only pieces; moves `Lang/` and `custommusic/` to StreamingAssets |
| `scripts/patch_assets.py` | shader programs, texture formats, player settings in the staged data; calls `patch_platform.py` last |
| `scripts/patch_platform.py` | the build-target int in serialized-file headers (Windows stamp → Android) |
| `scripts/gen_fallback_shaders.py` | stand-in shaders for the 28 `Shader Graphs/*` shaders whose graphs are not on disk |
| `scripts/patch_activity.py` | manifest activity name and the fresh `classes.dex` |
| `scripts/patch_manifest.py` | appends `uses-permission` to binary XML without moving existing string indexes |
| `scripts/patch_icons.py` | layered adaptive icon from `scripts/icon/` |

Research and diagnostics (not part of the APK):

| Script | Owns |
|--------|------|
| `scripts/shaders_inventory.py`, `shader_platforms.py`, `dump_shader_blobs.py` | what shaders exist, which platforms they carry, their DXBC blobs |
| `scripts/materials_inventory.py` | materials, shaders and keywords |
| `scripts/texture_budget.py` | texture memory of a staged port |
| `scripts/extract_sprites.py`, `classify_sprites.py`, `make_sprite_sheets.py` | sprite extraction and browsing |
| `scripts/dump_scene.py` | GameObject tree of a level file |
| `scripts/unpack_unitypackage.py` | `.unitypackage` → project `Assets/` |
| `scripts/wine_reference.sh`, `wine_session.sh` | the Windows build under Wine, for reference frames and input comparison |

Device and release:

| Script | Owns |
|--------|------|
| `scripts/device_run.sh` | repeatable launch: clear logcat, start, screenshot, meminfo, dump |
| `scripts/prepare_device.sh` | one-time phone setup (OPPO CPH1931, Android 10) |
| `scripts/cushell.py` | remote console for a debug-shell build |
| `scripts/check_public_tree.py` | refuses to publish game code, mods, assets, builds; runs in CI |
| `scripts/make_builder_zip.py` | shareable builder sources without game code |

---

## 7. Asset surgery, in the order it runs

`scripts/patch_assets.py` does three jobs, each with a count that must be non-zero or the
port is silently broken:

1. **Shaders.** The game ships D3D11 programs only. Every shader the donor player also has
   gets the donor's GLES3 program fields copied in: 40 stock shaders from the real URP
   package, 28 `Shader Graphs/*` from the generated stand-ins. Transplanting zero must fail.
2. **Textures.** BC7/DXT cannot be sampled by GLES3. The compressed textures are decoded and
   re-encoded as ASTC 4x4 — one byte per texel, the same budget the Windows build spends on
   BC7. RGBA32 was tried and starved a 3 GB phone.
3. **Player settings.** Orientation, multithreaded rendering, vsync and related values live
   in the serialized data, not in `ProjectSettings`, so they are written here.

Then `patch_platform.py` rewrites the build-target stamp in every serialized file header.
Without it the player refuses the data with *"The file can not be loaded because it was
created for another build target"*, which on the phone is a black screen.

`gen_fallback_shaders.py` classifies each `Shader Graphs/*` shader by its properties: `blit`
(identity copy), `noop` (draws nothing), `sprite` (main texture, tinted). The graphs are not
on disk, so a stand-in with the same name and properties is the only way to get a GLES3
program.

---

## 8. Debug shell

- On: `scripts/build_debug.sh` → `build/CasualtiesUnknown-debugshell.apk`, stage
  `work/stage-debug`, define `PORT_DEBUG_SHELL` from the environment.
- Off: every other build. The whole shell is
  `Assets/Game/PortDebug/PortDebugShell.cs` under `#if PORT_DEBUG_SHELL`.
- Client: `scripts/cushell.py` (`:start`, `:status`, `:log`, `:launch`, `:stop`; anything
  without `:` goes to the game's own console). `scripts/DEBUG_SHELL.md` is the manual.

The shell is how game state is inspected without a debugger: run a console command, read a
field, drive a scene. It is not shipped in release builds and must not leak into them.

---

## 9. Where to make a change

Runtime classes are in `unity/Port/Assets/Game/Port/`; converter passes are in
`tools/modconv/`.

| Task | File |
|------|------|
| The decompiled game needs another Android fix | `scripts/make_game_source.py`, in `FIXES`, with the expected count and a reason |
| New runtime behaviour on Android | `unity/Port/Assets/Game/Port/<Class>.cs`, self-registering |
| Keys or pointer must go through the touch layer | `PortInput.cs` (the rewrite lives in `make_game_source.py`) |
| Touch gesture, button or HUD | `PortTouchControls.cs`; look and reload in `PortTouchSkin.cs` |
| Touch vs pad decision | `PortTouchMode.cs`; the menu that chooses it in `PortMenu.cs` |
| Minigame tap lands in the wrong place | `PortTouch.cs` |
| Intro skip timing | `PortTouchSkip.cs` |
| Gamepad mapping, rumble, pad cursor | `PortPad.cs`, `PortPadBridge.java`, `SdlPadSupport.cs`, `RumbleSlotSupport.cs`, then `padtrace.log` |
| Vibration missing or unwanted | `PortPad.RumbleAllowed` (motor + Force vibration off), `RumbleSlotSupport.cs`, `PortPadBridge.rumble()` |
| Right-click / BACK handling | `UnityPlayerActivity.java`, then `patch_activity.py` |
| New Android permission | `scripts/patch_manifest.py` call in `build_port.sh` |
| Player settings, build flags, orientation | `BuildScript.Configure` |
| A shader is missing or magenta on the phone | `gen_fallback_shaders.py`, `stock_shaders.txt`, then `patch_assets.py` |
| Texture format or memory | `patch_assets.py` texture pass, `texture_budget.py` to measure |
| Black screen, "another build target" | `patch_platform.py` |
| "Language missing!" | `PortPaths.cs` and the StreamingAssets step in `stage_apk.py` |
| A mod needs a BepInEx/Harmony API | `tools/modsupport/<shim>` |
| A mod needs different IL | a new pass in `tools/modconv`, called from `SdlPadSupport`-style dispatch |
| Icon, name, package id | `scripts/icon/`, `patch_icons.py`, `ProjectSettings` |
| Zip layout, signing, alignment | `package_apk.py` |
| What may be published | `check_public_tree.py` |

---

## 10. Invariants

1. **`Game.cs` is generated.** Never edit it. Edit `make_game_source.py`; every fix is
   anchored on exact decompiled text and fails loudly (`FAIL fix ...`) when a game update
   moves it.
2. **Runtime Harmony does nothing.** `tools/modsupport/harmony/Shim.cs` returns without
   patching. A fix is either a converter pass or plain port code.
3. **`PortEntry.Boot` is filled by `modconv`.** Unity records runtime-init hooks at build
   time, so the mod bootstrap can only be reached through a hook present in source. Editing
   `PortEntry` needs a full player build.
4. **The stage is cached.** Without `PORT_GAME_DATA`, asset-side changes are not re-applied.
   Delete the stage or set the variable. Shader programs are re-synced from the fresh
   player on every build, so a fallback shader edit cannot stay behind in the cached stage.
5. **The mods are rewritten against an unpatched game assembly.** `build_port.sh` deletes
   `Library/ScriptAssemblies/Assembly-CSharp.dll` and `Library/Bee/PlayerScriptAssemblies/...`
   before the Unity build; patching an already patched assembly duplicates every prefix.
6. **The whole player half must match.** After IL2CPP, `libil2cpp.so`,
   `global-metadata.dat`, `RuntimeInitializeOnLoads.json`, `ScriptingAssemblies.json`,
   `Managed/Resources` and `classes.dex` all come from the same fresh build.
7. **Activity names must keep their length** for the binary-manifest replacement; the patch
   checks it instead of trusting it.
8. **Device caches outlive the APK.** Unity extracts `global-metadata.dat` into
   `files/il2cpp` once and reuses it across updates. The custom activity deletes that
   directory before Unity starts when its mtime is older than the package's
   `lastUpdateTime`, so a new-metadata build cannot run against the previous cache. If the
   activity is bypassed or cleanup fails, delete `files/il2cpp` manually.
   `files/.port-unpack` belongs to `PortPaths` (Lang/music), not IL2CPP.
9. **The published tree contains no game, mod or build material.** `build/`, `work/`,
   `decomp/`, `notes/`, `Game.cs`, mod DLLs and APKs stay out.
10. **Docs tell the truth.** Device facts and build history change; when a fact here is
    corrected by reality, correct this file in the same change.

---

## 11. Failure modes seen on device

| Symptom | Cause | Owner |
|---------|-------|-------|
| Black screen, logcat says *"Unable to initialize the Unity Engine"* | serialized files still stamped StandaloneWindows64 | `patch_platform.py` |
| SIGSEGV right after an update install | old `global-metadata.dat` extracted in `files/il2cpp` | the activity deletes it before Unity starts; `--install` also clears it |
| *"Language missing!"*, no music | `Application.dataPath` is the APK file on Android | `PortPaths.cs`, `stage_apk.py` |
| Stretched picture on first launch | resolution seeded from the portrait panel | `PortDisplay.cs` |
| Pad cursor moves but clicks do nothing | `BaseInput.mousePresent` is false, pointer events skipped | `PadBaseInputSupport.cs` |
| A mod initialises but its features are missing | stripped/duplicated patches, or stale `Assembly-CSharp.dll` | `ModBuildHook`, invariant 5 |
| Mod UI ignores the pad cursor | raycasts read the real pointer | `RaycastPointerSupport.cs` |
| IL2CPP: *"Unresolved type reference ... scope Assembly-CSharp.dll"* | self-scoped references from imported IL | `SelfReferenceSupport.cs` |
| IL2CPP: *"NullReferenceException in ConnectBlock"*, *"Stack empty"* | short branch out of range after MonoMod | `Program.RepairBranches` |
| A mod's embedded resources vanish after adding another mod | stage's `Managed/Resources` not refreshed | `build_port.sh` |
| Build stops with `FAIL fix ...` | the game updated and the decompiled text moved | `make_game_source.py` |
| Build stops after Unity with no APK | Unity failed; read `logs/build.log` for `error CS` | `build_port.sh` |

---

## 12. Documentation map

| File | Holds |
|------|-------|
| `AGENTS.md` | the contract every agent follows: first read, commands, hard rules |
| `ARCHITECTURE.md` | this responsibility map |
| `AGENT_HANDOFF.md` | running history, device facts, decisions, step log |
| `PLAN.md` | the original recon: engine, packages, data layout, plan |
| `README.md`, `README.ru.md` | user-facing build and troubleshooting docs |
| `LEGAL.md`, `THIRD_PARTY.md`, `LICENSE` | legal and licensing |
| `scripts/DEBUG_SHELL.md` | the remote console |
| `notes/TOUCH_INPUT_REFERENCE.md` | game input internals (local only, gitignored) |
