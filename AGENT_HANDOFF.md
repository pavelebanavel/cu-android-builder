# Agent handoff — Casualties Unknown → Android, gamepad input

_Last updated: 2026-12-03, by DeepSeek V4.1 Flash Free (opencode session)._

This file is the shared working memory for the gamepad-input task. The user hands it to a
stronger agent when a session gets stuck. **Every agent must append a short entry to
`## Step log` after each action**, with the exact command, what it observed, what it
concluded, and what it will do next. Never delete earlier entries; correct facts by adding
a new entry.

**Architecture first.** [`ARCHITECTURE.md`](ARCHITECTURE.md) maps what each part of the port
owns, and [`AGENTS.md`](AGENTS.md) is the execution contract. Read both before acting on
this file; where an old entry here disagrees with the current code or with those files, the
newer verified fact wins.

The user writes in Russian. Code, comments and this file are in English.

---

## 1. Goal

Port the Windows Unity game **Casualties Unknown** to Android (arm64, IL2CPP) so that:

- the base game is playable, and
- three BepInEx mods work: **QoL.Unknown**, **ComfortsUnknown.Performance**,
  **Analog Expie / GamepadSupport** (`com.asserto.gamepadsupport`),
- the gamepad behaves like it does on PC.

QoL's own controller implementation is **not wanted** (user, 2026-12-03): only
GamepadSupport should own the pad.

---

## 2. Current state (2026-12-04)

- Repo: `/home/pavelebanavel/Projects/cu-android` (git HEAD `3890219` + uncommitted port work).
- Latest APK: `build/probe-game.apk` = **build 10** (622.7 MB, 2026-12-04 13:29).
  `build/auto-test.apk` (624 MB) is the clean-copy build from `make_apk.py`.
- Build 10 contains, in order of importance:
  1. BepInEx shim `ConfigFile.Save()` no longer throws (root cause of a dead plugin, see §5).
  2. `PadBaseInput.mousePresent => true` injected into the mod at conversion time.
  3. QoL `ControllerInputManager.Update` emptied (its Windows cursor driver throws every
     frame on Android and fights GamepadSupport for the pointer).
  4. `RaycastPointerSupport`: `GetEventSystemRaycastResults` uses the pad cursor, and
     `PlayerCamera.Update` calls `EnsureResolved()` before its raycast.
  5. `QoLEmptySlotSupport`: QoL's `ContainerTransferPatcher` steps aside when the target
     slot or `dragItem` is null, so vanilla moves a carried item into an empty hand.
  6. `PadTrace` instrumentation (see §6).
- Build 10 is installed on the **old phone**. Verified 2026-12-04 15:06: game running,
  `cfgwrite=ok`, no exceptions in `padtrace.log`. The user reports the gamepad input
  issues (carry into an empty hand, wound panel) are fixed in build 10.
- One-command build: `make_apk.py` + `README.md`; shareable sources are
  `build/cu-android-builder.zip` (2.6 MB, no decompiled game code).
- The user's main phone is an **iQOO Neo 10** (`I2405`, Android 16, API 36), not a Samsung.
  It is reachable at `192.168.3.31`, wireless-debugging port changes on every toggle.
- The old phone is a **CPH1931** (OPPO, Android 10, 1600×720), USB serial `3470c7c4`.
  Its `adb` connection is stable; the iQOO's wireless `adb` drops whenever the adb daemon
  restarts. **Prefer the old phone for testing**, as the user asked.

---

## 3. How the port works (facts that are easy to get wrong)

- Mods are CIL assemblies. They are **not** loaded at runtime. `tools/modconv` (Cecil)
  applies their Harmony patches **at build time** into `Assembly-CSharp.dll`, then IL2CPP
  compiles the result.
- **The Harmony shim in the player is a no-op.** `Harmony.Patch(...)` and `PatchAll()`
  return without patching (`tools/modsupport/harmony/Shim.cs`). Any runtime `Patch` call in
  port code does nothing. Fixes must be either build-time converter passes or plain Unity
  code.
- Converter passes that matter here:
  - `tools/modconv/SdlPadSupport.cs` — replaces GamepadSupport's SDL2 P/Invokes with calls
    to `PortPad` (`unity/Port/Assets/Game/Port/PortPad.cs`).
  - `tools/modconv/PadBaseInputSupport.cs` — injects `mousePresent => true` into
    `GamepadSupport.PadBaseInput`.
  - `tools/modconv/QoLControllerSupport.cs` — empties `QoL_Unknown.ControllerInputManager.Update`.
  - `tools/modconv/AccessorSupport.cs` — `FieldRefAccess` rewriting; calls the two passes above.
  - `tools/modconv/EngineProxySupport.cs` — emits `PortEngine` proxies for patched
    `UnityEngine.*` methods and redirects call sites in `Assembly-CSharp`
    (e.g. `Input.GetKey`, `Input.get_mousePosition`; 163 sites in the current build).
- `PortPad` → Java `com.orsoniks.ports.PortPadBridge`
  (`unity/Port/Assets/Plugins/Android/com/orsoniks/ports/PortPadBridge.java`).
  Java key codes → SDL button indexes → mod's `SdlPad` → `Pad.Buttons` (ushort bitfield).
  Confirmed mapping: A=304→SDL 0→bit 12 (0x1000), B=305→1→13, X=307→2→14, Y=308→3→15,
  L1=310→9→bit 8 (0x0100), R1=311→10→bit 9, THUMBL=317→7→bit 6, THUMBR=318→8→bit 7,
  SELECT=314→4→bit 5, START=315→6→bit 4 (0x0010), MODE=316→5.
  Sticks: X/Y (0x00/0x01) left, Z/RZ (0x03/0x04) right, LTRIGGER/RTRIGGER (0x02/0x05).
- Rumble goes to the **phone vibrator** (`VibrationEffect.createOneShot`), not the pad.
  `VIBRATE` permission is added by `scripts/patch_manifest.py`.
- That rumble is the **GamepadSupport mod's** (`SdlPad.Write` → `PortPad.WriteRumble`); the
  game itself never drives the phone's motor on Android. A build without
  `GamepadSupport.dll` has no vibration source at all, and the Force vibration off switch
  then does nothing.
- Pad key events are forwarded to the bridge and then to `super`, not consumed.
- `Input.mousePresent` is false on the iQOO with a pad and no mouse. The mod's
  `PadBaseInput` did not override it, and `StandaloneInputModule.Process()` skips
  `ProcessMouseEvent()` when it is false. Hence the injected override. **This is the
  prime suspect for every "cursor moves but nothing is grabbed/clicked" symptom.**

---

## 4. What already works (verified in `padtrace.log`)

- Base game boots on both phones; all three mods initialize.
- GamepadSupport initializes: `pad backend: sdl2`, `active=True sdl=True aim=True`.
- Pad is detected: `pad count=1 attached=True name=Microsoft X-Box 360 pad`.
- Buttons arrive and resolve to actions:
  - `key 96 -> sdl 0` → `buttons 0x1000 a actions=[attack]`
  - `key 108 -> sdl 6` → `buttons 0x0010 start actions=[pause]`
  - `key 102 -> sdl 9` → `buttons 0x0100 lb`
- `cfgwrite=ok` after the app creates `files/BepInEx/config` itself (see §5).

---

## 5. Root causes found so far

### 5.1 Plugin was dead on the iQOO (fixed in build 7/8)

`GamepadSupport.Plugin.Awake()` calls `Config.Save()`. On the iQOO the app's external
files dir was mounted such that the adb-pushed `files/BepInEx` was invisible to the app, so
`StreamWriter` threw `DirectoryNotFoundException` and aborted `Awake` **before**
`PadInput.Init()`. Result: `active=False sdl=False`, all Java key events ignored by the mod.

Fix:

- `tools/modsupport/bepinex/Shim.cs`: `ConfigFile.Save()` creates the directory, retries
  three times, and on failure only logs a warning. Values stay in memory.
- `Paths.ConfigPath` retries `Directory.CreateDirectory` on every access.
- The `files/BepInEx` tree was deleted over adb so the **app** creates it; then the app can
  read/write its own config. `padtrace.log` now shows `cfgwrite=ok`.

### 5.2 Runtime Harmony is a no-op (corrected assumption)

Earlier sessions added `PortGamepadFixes` runtime patches for `BaseInput.mousePresent` and
`UIUtil.GetEventSystemRaycastResults`. They never applied. They were removed in build 8.
The real mouse fix is `PadBaseInputSupport.cs` (build-time IL injection).

### 5.3 QoL's controller stack (disabled in build 8)

QoL runs `ControllerInputManager.Update` on any Unity joystick: it forces
`Cursor.visible = true`, drives its own virtual mouse through `SetCursorPos` (user32 →
`DllNotFoundException` every frame on Android), and duplicates movement. Its `Update` is
emptied at conversion; every QoL controller feature is gated on `IsControllerActive`, which
now stays false. User confirmed this is desired.

---

## 6. Instrumentation: `padtrace.log`

Path: `/sdcard/Android/data/com.orsoniks.casualtiesunknown.port/files/padtrace.log`
(`Application.persistentDataPath/padtrace.log`).

- Java side (`PortPadBridge`) truncates it once at activity init and appends raw keys:
  `pad: key <android> -> sdl <n> action down/up repeat <n> held <list>`
- C# side (`PadTrace` in
  `unity/Port/Assets/Game/Port/PortGamepadFixes.cs`) appends:
  - `N state active=... found=... sdl=... connected=... aim=... owns=... buttons=0x.... mods=... pad count=... attached=... name=... cfgwrite=...` every 120 frames
  - `N buttons 0x.... -> 0x.... <names> actions=[...] carry=... aim=... owns=... pos=x,y drag=<item> wound=<bool> minigame=<bool>` on every `Pad.Buttons` change
  - mirrored `Warning/Error/Exception` messages and anything containing `com.asserto`,
    `PortPad`, `PadTrace`, `Gamepad Support`; identical messages are collapsed
    (`previous message repeated N more time(s)`).
- `PadTrace` is a **passive observer**: it must not call `Bindings.EnsureResolved()`, or it
  changes the input→raycast order it measures.
- Pull: `adb -s 3470c7c4 pull /sdcard/Android/data/com.orsoniks.casualtiesunknown.port/files/padtrace.log /tmp/opencode/padtrace.log`

Known gap: `carry`, `drag`, `radial` are only sampled on button changes, so short-lived
carry transitions can be missed. **Next instrumentation step: log changes of `_carry`,
`pc.dragItem`, `pc.radialOpen`, `pc.woundView.activeSelf`, and `SlotNav.Target(LB/RB)`
even when buttons do not change.**

---

## 7. User-reported input bugs (verbatim intent, 2026-12-03)

Tested on the iQOO with **build 7** (config fix, but before the `mousePresent` injection).
These must be re-tested on build 8 before being treated as current.

### 7.1 Inventory (radial, opens on X)

- **Original (PC):** opens on X. With an item in the right hand, pressing LB grabs it;
  pressing another slot bind (e.g. RB) moves it there (left hand).
- **Port:** opens on X. Pressing a bind moves the cursor to the correct slot but does not
  grab the item; releasing the bind (e.g. LB) closes the inventory.

Relevant mod code: `Bindings.ResolveSlots` → `SlotNav.Target` → `PressSlot`
(`_carry = Held`), then `ResolveCarry` holds `iteminteract` (mouse1) while carrying;
`Carry.Held` is dropped after 0.25 s if `pc.dragItem == null`.
`SlotNav` maps LB → first hand slot, RB → last hand slot, dpad → ring slots.

### 7.2 Health / medicine panel (opens on Y)

- **Original (PC):** same slot binds; the item is grabbed, the cursor returns to where it
  was with the item selected, then **A** applies it (only A).
- **Port:** binds work intermittently. Presumably after touching a slot with a finger, the
  hotkeys select their slot as in the original and return the cursor to the highlighted
  area (e.g. the hand), but pressing A only deselects. Before that touch, binds select the
  item currently under the cursor instead of their slot (vague, not 100% reproducible).

This matches "the EventSystem never processes mouse movement/clicks because
`mousePresent == false`; touch events do work, so a finger touch temporarily fixes the
pointer state". Build 8 should change this; verify before deeper work.

---

## 8. Hypotheses, ranked

1. **`mousePresent` (build 8) fixes 7.1/7.2.** The EventSystem input module skipped every
   mouse event; touch events still worked, which is exactly the "works after touching the
   screen" symptom. Re-test first; do not add more fixes until this is ruled in/out.
2. If 7.1 persists: the 0.25 s `Carry.Held` drop (`pc.dragItem == null`) fires because the
   game's drag start raycast uses a stale `Input.mousePosition` on the frame of the press.
   `Input.mousePosition` is proxied through `PortEngine` and returns `PadCursor.Position`
   only while `PadCursor.Owns`; verify `owns=True` at the press frame.
3. If 7.1 persists: `SlotNav.Target` returns a stale/other slot because `SlotNav.Build`
   rebuilds every 0.2 s and `InvButton` objects may not be active yet on the first inventory
   frame.
4. If releasing LB closes the inventory: find what closes the radial in `PlayerCamera` when
   `dragItem == null` (possibly a pointer-leave / click-outside check), and whether the
   synthetic `iteminteract` press/release lands outside the radial.
5. If 7.2 persists: the game's wound-view click is `OnPointerDown` on the limb; the
   EventSystem pointer position comes from `PadBaseInput.mousePosition`, which needs
   `PadCursor.Owns`. Check the `owns` value at the A press and whether `PadCursor.Position`
   equals the limb's screen position.

---

## 9. Build / install / test

```bash
cd /home/pavelebanavel/Projects/cu-android
scripts/build_port.sh > logs/build-inputN.log 2>&1      # ~10-15 min
# verify: grep -E "error CS|Build Finished|signed:" logs/build-inputN.log

# old phone (USB, preferred)
adb -s 3470c7c4 install -r -d build/probe-game.apk
D=/sdcard/Android/data/com.orsoniks.casualtiesunknown.port/files
adb -s 3470c7c4 shell "rm -rf $D/il2cpp $D/.port-unpack; rm -f $D/padtrace.log"
adb -s 3470c7c4 shell am force-stop com.orsoniks.casualtiesunknown.port
adb -s 3470c7c4 shell am start -n com.orsoniks.casualtiesunknown.port/com.orsoniks.ports.UnityPlayerActivity
```

Old-phone gotchas:

- If `padtrace.log` stays at 47 bytes, the activity was stopped (screen off / keyguard).
  Wake it first: `input keyevent KEYCODE_WAKEUP`, `wm dismiss-keyguard`, swipe up, then start.
- `rm -rf il2cpp` works on the old phone (files are app-owned but shell can delete there).
- On the iQOO, `rm -rf il2cpp` fails (files app-owned, dirs 2750); move it aside instead:
  `cd $D; mv il2cpp il2cpp.staleN`. Unity then extracts fresh metadata. A stale
  `global-metadata.dat` crashes IL2CPP with SIGSEGV.
- iQOO wireless adb: `adb connect 192.168.3.31:<port>`; the port changes on every wireless
  debugging toggle. `adb mdns services` is often empty. The adb daemon restarts
  unpredictably; re-`connect` after it does.
- Build script uses plain `adb`; with two devices set `ANDROID_SERIAL=<serial>` or install
  manually.

---

## 10. Open questions for the user

- Which build was tested when reporting 7.1/7.2? (assumed build 7)
- Does the pad now work on the **old phone** with build 8? (pad must be moved to it)
- Jump: which button should jump, and does it work now?
- Right mouse / Android BACK: still an issue on build 8?

---

## 11. Next steps (in order)

1. Move the pad to the old phone, launch build 8, re-test 7.1 and 7.2. Capture the trace.
2. Add carry/radial/drag/`SlotNav.Target` transition logging to `PadTrace` (see §6 gap).
3. If `mousePresent` did not fix it, instrument `PadCursor.Owns`, `PadCursor.Position`,
   `Input.mousePosition` (proxied value), and `PlayerCamera.dragItem` at the exact press
   frame.
4. Only then change behaviour. One change per build; record the build log name in the step
   log.
5. When presses behave, remove `PadTrace` and the Java key trace.

---

## 12. Step log

### 2026-12-03 — DeepSeek V4.1 Flash Free

- Read `padtrace.log` from the iQOO. Found `DirectoryNotFoundException` in
  `GamepadSupport.Plugin.Awake` → `ConfigFile.Save()`; plugin never reached `PadInput.Init`.
- Fixed `Shim.cs` (`Save` retries, never throws; `Paths.ConfigPath` retries) — build 7.
- Deleted the adb-owned `files/BepInEx` tree; the app recreated it; `cfgwrite=ok`.
- Confirmed on the old phone: `pad backend: sdl2`, `active=True sdl=True aim=True`.
- Found that the player's Harmony shim is a no-op; removed the dead `PortGamepadFixes`
  runtime patches.
- Added `tools/modconv/PadBaseInputSupport.cs` (`mousePresent => true`) — build 8.
- Added `tools/modconv/QoLControllerSupport.cs` (empties QoL controller `Update`) — build 8.
- Installed build 8 on the old phone; game running, pad not connected yet
  (`pad count=0 attached=False`).
- Next: user plugs the pad into the old phone and re-tests inventory + health panel.

### 2026-12-03 evening — Claude (build 9)

- Pulled build 8 `padtrace.log` from CPH1931 (it contains a pad session): LB/RB warp the
  cursor and set `carry=Held`, but `drag=-` stays on later button changes, i.e. the grab
  never happens.
- Root cause 1 (read in the converted IL): the ComfortsUnknown `PointerResultsPatch.Prefix`
  and QoL `UIUtil_GetEventSystemRaycastResults_Prefix` read `Input.mousePosition` inside
  their own assemblies. Only `Assembly-CSharp` call sites are redirected to `PortEngine`,
  so UI raycasts used the real (last touch) position. This supersedes hypothesis 8.1 as
  the explanation of "works after touching the screen".
- Root cause 2 (likely, from code order; not measured): `PlayerCamera.Update` raycasts
  before the first `GetKey*` call that runs `Bindings.EnsureResolved` and warps the cursor.
- Fix: new `tools/modconv/RaycastPointerSupport.cs`, called from `Program.cs` after the
  engine redirect: fills `pos` from `PortEngine.get_mousePosition()` at the top of
  `GetEventSystemRaycastResults`, and calls `EnsureResolved()` at the top of
  `PlayerCamera.Update`.
- Note: `AccessorSupport.Apply` runs on mod assemblies; passes that edit the game assembly
  belong in `Program.cs`. Do not `pkill -f` a pattern that matches your own shell.
- Other direct `Input.mousePosition` reads remain in QoL (about 24 mentions in the
  decompile) and ComfortsUnknown; same class of bug if a QoL feature ignores the pad cursor.
- `logs/build-input9.log`: success; converted IL verified; installed on CPH1931; game
  runs, `active=True sdl=True`. NOT yet tested with a pad.
- Next: user re-tests 7.1 (X, LB, RB) and 7.2 (Y, slot bind, A), without touching the
  screen; pull `padtrace.log`.

### 2026-12-03 late — Claude (build 10)

- User on build 9: wound view fixed; moving a carried item onto an empty HAND with LB/RB
  fails (item stays where it was); hand -> ring via d-pad works.
- `padtrace.log` (saved as `logs/padtrace-build9.log`): `NullReferenceException` in QoL
  `ContainerTransferPatcher.TryPerformInventoryAction_Prefix` on such releases.
- Fix: `tools/modconv/QoLEmptySlotSupport.cs` returns true (vanilla move) when the target
  item or `dragItem` is null. Verified in the converted IL. Installed on CPH1931, launches.
  Not yet tested with a pad.
- Open question: that prefix only gets that far if `expanddesc` (LeftShift) reads as held
  through the real `UnityEngine.Input`; why that happens with LB/RB is unknown.

### 2026-12-04 — Claude: one-command build
- `make_apk.py` (+ README.md): game folder + mods -> `build/CasualtiesUnknown.apk`.
  Verified in a clean copy (`~/Projects/cu-cleanroom`, no Library, fresh stage); that APK
  reaches the start screen on CPH1931. Pad not re-tested on it.
- Jump fix that existed only in `Game.cs` is now in `make_game_source.py`.
- `build_port.sh` rebuilds the stage from game data when `PORT_GAME_DATA` is set;
  `prepare_mods.sh` converts every DLL in the mods folder.
- `build/cu-android-builder.zip`: shareable sources without decompiled game code.

### 2026-12-04 — DeepSeek V4.1 Flash Free: state check

- Verified the builder archive: 274 files, 2.6 MB, no `decomp/`, no `Game.cs`, contains
  `make_apk.py`, `README.md`, `scripts/`, `tools/`, `unity/Port` project and the two
  `input/*/.keep` placeholders. `AGENT_HANDOFF.md` is intentionally not in it.
- Verified build 10 on CPH1931 (`3470c7c4`): `versionName=1.0.2`, `lastUpdateTime`
  2026-12-04 14:48; `padtrace.log` is alive (80 KB, last write 15:06), `cfgwrite=ok`,
  zero `Exception`/`user32` lines, `pad count=0`.
- User confirms the gamepad input issues (inventory carry, wound panel) are fixed in
  build 10. The trace above is from a later session without a pad, hence no `pad: key`
  lines; treat it as a health check, not as evidence against the fix.
- Updated §2 of this file to describe build 10 instead of build 8.

### 2026-12-04 — DeepSeek V4.1 Flash Free: one-command build hardening

- `make_apk.py` now finds the inputs itself: game in `input/game`, `game/`, next to
  the script, or by positional/`--game` path (accepts the game folder, its `_Data`
  folder, or the `.exe`); mods in `input/mods`, `mods/`, `*.dll` next to the script, or
  `game/BepInEx/plugins`, or `--mods` (folder or single DLL).
- BepInEx core is optional now: mods are staged as symlinks into `work/mods-src`, and
  `work/no-bepinex-core` is passed when no core exists. Verified `prepare_mods.sh` on
  that path: same 51 accessor lines, same converter output.
- Added `--check`: prints detected game/mods, Unity/SDK/NDK/dotnet/ilspycmd, free space,
  and missing requirements without building.
- Added `scripts/make_builder_zip.py`; rebuilt `build/cu-android-builder.zip`
  (3.2 MB, 276 files, no `Game.cs`/decompile, includes `input/*/.keep`).
- Full run `python3 make_apk.py --game "$HOME/Games/Casualties Unknown"
  --out build/CasualtiesUnknown.apk` succeeded (log `logs/make-apk.log`): 624 MB, signed,
  arm64; sha256 `be889721380624ecd254824b7b29db673d28133c8b82f47443351ea25b78281e`.
  Not installed on the phone (no `--install`), so build 10 there is untouched.

### 2026-12-04 — DeepSeek V4.1 Flash Free: interactive one-command flow

- User ran `make_apk.py --game ... --mods /home/.../Casualties Unknown/BepInEx/plugins`
  without quotes; the shell split the path and argparse saw the tail as a positional game
  path. The error now names both values and reminds that paths with spaces need quotes.
  `--mods` is no longer required: the game's `BepInEx/plugins` is detected automatically.
- `make_apk.py` is now step-by-step: `python3 make_apk.py "/path/to/game"` resolves the
  game, validates the environment, auto-detects mods, prints them and asks
  `Ставить моды? [Y/n]`. Yes + no mods -> message and exit without building; No -> base
  game. After a successful build it prints `APK: <path>` and waits for any key (skipped
  when stdin is not a terminal). `--no-mods` and `--check` skip the prompt.
- Verified the prompt branches with a fake TTY: y -> 3 mods, n -> 0, empty -> 3;
  yes with an empty mod folder -> exit 0 without building.
- `README.md` updated; `build/cu-android-builder.zip` regenerated (276 files, 3.2 MB).

### 2026-12-04 — DeepSeek V4.1 Flash Free: English UI and docs

- User asked for English interfaces and documentation. `make_apk.py` prompts and messages
  are ASCII/English now (`Build with mods? [Y/n]`, `Game:`, `Mods (n):`, `Press any key to
  exit...`), and the y/n parser accepts only `y/yes/1` and `n/no/0`.
- `README.md` rewritten in English.
- Regenerated `build/cu-android-builder.zip`.




### 2026-12-04 — DeepSeek V4.1 Flash Free: self-sufficiency proof and public tree

- Proved the builder zip is self-sufficient. Extracted `build/cu-android-builder.zip` into
  an empty folder, ran `ilspycmd` on the user's `Assembly-CSharp.dll`, then
  `PORT_GAME_DECOMPILED=... scripts/make_game_source.py`: `Game.cs` and both stubs came
  out byte-identical to the repo (sha256 `ca0b7db4...`, 59 564 lines). `prepare_mods.sh`
  built the converter and the three shims from source and produced byte-identical
  `ComfortsUnknown.Performance.dll`, `GamepadSupport.dll`, `QoL.Unknown.dll` and
  `portmods.accessors`. A full `make_apk.py` run from that extracted tree built a 624 MB
  APK (sha256 `9c4b2758...`), so no decompiled file is needed at build time.
- `unity/Port/Assets/Editor/BuildScript.cs`: removed the author's absolute fallback paths
  (`/home/pavelebanavel/Android`); the defaults are now `$HOME/Android` and
  `$HOME/Android/ndk/27.2.12479018`, the same as `build_port.sh`.
- Public tree hardened: added `LEGAL.md`, `LICENSE` (MIT, code only), `THIRD_PARTY.md`
  (Harmony 2.16.0, Mono.Cecil 0.11.6, MonoMod 25.4.0-alpha.dev, Newtonsoft.Json 13.0.2,
  TextMesh Pro/URP under the Unity Companion License, LiberationSans OFL, EmojiOne CC BY),
  `scripts/check_public_tree.py` and `.github/workflows/public-tree.yml`.
- `.gitignore` now excludes `/decomp/`, `/notes/`, `unity/Port/Assets/Game/Game.cs`,
  `*.apk|aab|apks`; `input/` keeps its two `.keep` placeholders. `git rm --cached`
  removed `decomp/`, `notes/` and `Game.cs` from the private index (files stay on disk).
- `scripts/make_builder_zip.py` also skips `.log/.pdb/.mdb` and ships `.github/`;
  regenerated `build/cu-android-builder.zip` (2.6 MB, 280 files).
- Fresh public repo prepared at `/home/pavelebanavel/Projects/cu-public/cu-android`
  (git init, one commit, `check_public_tree.py` OK, 280 files). Full build from that tree
  started as `cu-zip-build2` to re-verify after the `BuildScript.cs` change.

### 2026-12-04 — DeepSeek V4.1 Flash Free: package name changed to pavelebanavel

- `com.orsoniks.casualtiesunknown.port` → `com.pavelebanavel.casualtiesunknown.port`
- `companyName: Orsoniks` → `companyName: pavelebanavel`
- Java package `com.orsoniks.ports` → `com.pavelebanavel.ports`
- Updated in: `BuildScript.cs`, `ProjectSettings.asset`, `PortPad.cs`, `UnityPlayerActivity.java`,
  `PortPadBridge.java`, `build_port.sh`, `device_run.sh`, `patch_activity.py`
- README.md file path updated to new package name
- Builder zip and public repo regenerated (276 files, check OK)

### 2026-12-04 — DeepSeek V4.1 Flash Free: final public build succeeds

- Fixed `patch_activity.py` length mismatch: Java package changed to `com.pavlevan.ports` (8
  chars like `orsoniks`), application ID stays `com.pavelebanavel.casualtiesunknown.port`.
- Updated `PortPad.cs`, `build_port.sh`, `device_run.sh`, `patch_activity.py` to use
  `com.pavlevan.ports.UnityPlayerActivity`.
- Builder zip and public repo regenerated (276 files, check OK).
- Full build from public tree: **624 MB APK, sha256 `c36ca3e5706ef83b409a1790628b5a07ebb97571d5ee2fd28afb396ed356b9bf`**.
- `aapt dump badging`: package `com.pavelebanavel.casualtiesunknown.port`, version 1.0.2,
  minSdk 26, targetSdk 33, permissions INTERNET + VIBRATE.
- Signed with debug key.

### 2026-12-05 — DeepSeek V4.1 Flash Free: rumble never reached the bridge

- Nexus confirms Analog Expie has configurable rumble, so the mod is not the missing piece.
- Bug: `GamepadSupport.Rumble.Send` and `Rumble.Stop` read `XInput.Slot`. That is -1 on
  Android because the SDL backend is live, so `Send` returned before calling the writer and
  no rumble call ever reached `PortPad.Rumble`.
- Added `tools/modconv/RumbleSlotSupport.cs`, called from `AccessorSupport.RewriteMod`:
  the two slot reads inside `Rumble` now use `PadInput.Slot`, which returns the SDL slot.
  Verified in the converted DLL: `int slot = PadInput.Slot` and `Mathf.Max(0, PadInput.Slot)`.
- `PortPadBridge.rumble`: first nonzero request writes one line to `padtrace.log`
  (`rumble first low=... high=... amp=... vibrator=true/false`) so a device test can tell
  "request arrived" from "motor did not".
- Rebuilt APK: 624.4 MB, sha256 `d86224abf0cc4a82ab2701fd6b4c4fe3d8322c6448d1569e5bd3c9ba60e81a25`.
  No device connected, so vibration itself is not tested on hardware yet.
- README (both languages) now says rumble goes to the phone's vibrator.

### 2026-12-05 — DeepSeek V4.1 Flash Free: 30 fps lock and the 120 Hz cap

- Reported: the game locks to 30 fps unless the FPS limit is set to 120 up front, and
  vsync can hold it at 60 on a 120 Hz panel.
- Cause: the game maps FPS limit `0` to `Application.targetFrameRate = -1`. On Android
  `-1` means a fixed 30 fps (vSyncCount is ignored there), so the "no limit" option was
  the slowest one. The vsync toggle set `QualitySettings.vSyncCount = 1`, which on some
  devices still caps presentation at 60 even though Android docs say it is ignored.
- `PortDisplay` now owns both: `NativeRefreshRate()` takes the highest rate in
  `Screen.resolutions` (falling back to `Screen.currentResolution.refreshRateRatio`),
  `ApplyFrameRate(0)` sets that rate instead of `-1`, and `ApplyVSync` keeps
  `vSyncCount = 0` so the requested rate is what runs.
- `scripts/make_game_source.py` rewrites the two original lines to those calls; both are
  present in the generated `Game.cs` and in the IL2CPP output
  (`PortDisplay_ApplyFrameRate`, `PortDisplay_ApplyVSync` at the video-setting applies).
- Rebuilt APK: 624.4 MB, sha256 `dea735d19cc1f93a4efddbfb218e2c7ae9bebc0c1c92c52ad3bc031503be8864`.
  No device connected, so `0`, `120` and the vsync toggle are not measured on hardware yet.
- README (both languages): the low-FPS row now says `0` is the panel maximum.

### 2026-12-05 — DeepSeek V4.1 Flash Free: vsync default off, quality levels no longer re-enable it

- Reported: with vsync on, FPS fell from 110-120 to 80-100; the default config should have
  vsync off.
- Cause: `unity/Port/ProjectSettings/QualitySettings.asset` had `vSyncCount: 1` on Medium
  and above, and the game starts at Ultra (`m_CurrentQuality: 5`). Whatever
  `PortDisplay.ApplyVSync` set was restored by the quality level. The vsync setting itself
  also defaulted to `true`.
- Changed: all six quality levels now have `vSyncCount: 0`, and `make_game_source.py`
  rewrites the setting's default to `false` (plus the existing `ApplyVSync` guard).
- Verified on the iQOO Neo 10 (I2405), Android 13, 1260x2800 120 Hz panel:
  - fresh `settings.json`: `vsync = false`, `framerate = 0`;
  - limit `0` on the old build: FPS counter 118, not 30;
  - `vsync = true` forced into `settings.json`, limit `0`, new build: counter holds 120.
- Rebuilt APK: 624.4 MB, sha256 `22cd5117528889db3f69035d34c83e5bf509f738eafe27e08070a8111dea4ac7`.
- README (both languages): the low-FPS row notes vsync is off on Android.

### 2026-12-05 — DeepSeek V4.1 Flash Free: touch presses resolved where the finger is

- Reported: in the keypad and shrapnel minigames a tap acted at the hand's previous
  position. Hovering over a digit and tapping empty space pressed the digit again, and
  starting the next shard grabbed where the last one had been.
- Cause: every minigame aims with `MinigameBase.handPos`, a spring that chases
  `Input.mousePosition`, and resolves the press with a raycast from the hand sprite
  (`currentMinigame.Update(UIUtil.GetEventSystemRaycastResults(handSprite.transform.position))`).
  A mouse has already caught up before the click; a touch lands at a new place in the same
  frame as the click, so the press used the old hand position.
- Added `unity/Port/Assets/Game/Port/PortTouch.cs` (`PointerLocal`, clamped to the 1048
  unit screen) and a `make_game_source.py` patch in `MinigameBase.UpdateHandVisuals`:
  on `Input.touchCount > 0 && Input.GetKeyDown(attack)` the hand jumps to the finger and
  `handVelocity` is zeroed before the click flags and the raycast are evaluated. The
  spring still runs afterwards, so shake and drag are unchanged; a gamepad has no
  touches, so pad minigames are untouched.
- Rebuilt APK: 624.4 MB, sha256 `a136e4d60073aed890d69411f4dd464c8ffdea940c15b09cd58ec8dda0597391`.
  Confirmed compiled in IL2CPP (`PortTouch_PointerLocal` called from
  `MinigameBase_UpdateHandVisuals` behind the touchCount/GetKeyDown guard).
- User tested the keypad and shrapnel minigames on the phone: the fix works.
- README (both languages): minigames can be played with a finger.

### 2026-12-05 — DeepSeek V4.1 Flash Free: adaptive launcher icon

- Requested: replace Unity's default icon with the cat PNG, background from the icon
  palette, and a plain black fallback where adaptive icons are unavailable.
- The player APK already carries an adaptive icon: `mipmap/app_icon` is a binary XML
  (`res/Qu.xml`) naming `@0x7f030002` background and `@0x7f030003` foreground, with the
  layers as `res/3z.png` and `res/QZ.png`; `mipmap/app_icon_round` is `res/hH.xml`.
- Added `scripts/patch_icons.py` and `scripts/icon/foreground.png` (the cat). The script
  reads the resource names and IDs from the player's `aapt2 dump resources`, generates a
  432x432 foreground inside the 60% safe zone, a solid `#E8B4B8` background, a 96x96
  black-background fallback, and recompiles the adaptive XML with aapt2 `--stable-ids`
  so the existing background/foreground IDs stay put. Both the normal and round XML get
  a `<monochrome>` layer (the cat), which Android 13+ uses for themed icons and older
  versions ignore.
- Wired into `scripts/build_port.sh` between staging and packaging.
- `scripts/check_public_tree.py` now requires the icon source and the patch script.
- README (both languages) documents the icon; THIRD_PARTY notes the cat's origin.
- Rebuilt APK: 624.4 MB, sha256 `7d8d7eec57a18a7b4ee368a8db5720223b58cf12b045b2112220b691ae049691`;
  `aapt2 dump` confirms `res/Qu.xml` and `res/hH.xml` carry background, foreground and
  monochrome, all pointing at the existing resource IDs.
- Public builder: 286 files, commit `4f688a3`.

### 2026-12-05 — DeepSeek V4.1 Flash Free: layered icon with a system-palette background

- Requested: the icon from three aligned layers the user supplies, with the background
  chosen here, and a dynamic background on Android 12+.
- `scripts/icon/` now holds `skin.png` (the full cat), `accents.png` (eyes, paws, tail),
  `pupils.png` (the slits) and `reference.png` (the flattened original); the old
  `foreground.png` is gone.
- `scripts/patch_icons.py` was rewritten: it paints the three layers, writes a 432x432
  foreground, a solid `#E8B4B8` background, a 96x96 black-background fallback and a
  monochrome mask (`skin` alpha minus `pupils` alpha, so the pupils are holes). Colours:
  body `#202020`, accents `#F6E7E1`, pupils `#000000`.
- Unity's resource table has no monochrome layer, so the script now rebuilds
  `resources.arsc` with aapt2 and replaces the staged `res/` tree. All 16 existing
  resources are pinned with `--stable-ids` (`app_icon` 0x7f030000, `app_icon_round`
  0x7f030001, background 0x7f030002, foreground 0x7f030003, the colour/id/strings/styles
  as before) and `ic_launcher_monochrome` is added at 0x7f030004; `verify()` aborts if an
  ID moves, a layer is missing, or the v31 XML loses `system_accent1_100` (0x0106003a).
- Two adaptive XMLs: `mipmap-anydpi-v21` (Android 8-11) with the pink background and
  `mipmap-anydpi-v31` (Android 12+) with `@android:color/system_accent1_100`, which
  follows the wallpaper palette. Both keep the coloured cat and point `<monochrome>` at
  the pupil-cut mask; Android 13 tints that layer one colour, so the pupils read as
  background-coloured holes.
- `scripts/check_public_tree.py` requires the four layer PNGs instead of `foreground.png`;
  `THIRD_PARTY.md` names the layers. READMEs were left as they were (user's request).
- `work/stage` is a stale 2026-11-28 stage that still carries `com.orsoniks...` and no
  VIBRATE permission — patching icons into it produced an APK that would install as a
  second app. The current stage is `work/auto/stage` (`com.pavelebanavel...`, activity
  patched, VIBRATE); always patch and package that one.
- Rebuilt APK: 624.4 MB, sha256 `9f5a435367d7401c11786a67bb92af2dae787be66cda24f90a53a54fff28ffb8`;
  `aapt2 dump` shows five mipmaps, the v31 XML on `system_accent1_100`, the monochrome ID
  unchanged at 0x7f030004, package `com.pavelebanavel.casualtiesunknown.port` and VIBRATE.
- Public builder: 289 files, commit `5622e01`. The READMEs no longer have an icon section
  (user's request); `THIRD_PARTY.md` names the four layer files.

### 2026-12-05 — DeepSeek V4.1 Flash Free: testicon fallback, restored nose, multi-tone themed icon

- Requested: `testicon.png` (the shaded original) is the fallback, the flat three-layer
  cat is the adaptive icon, and the themed icon may use more than two tones.
- `scripts/icon/` now holds `skin.png`, `accent.png`, `dark-accent.png` and
  `testicon.png`; `accents.png`, `pupils.png` and `reference.png` are gone and
  `cat_bbox()` takes the union of the four current files.
- The normal foreground is the three flat layers stacked with body `#202020`, accent
  `#F6E7E1`, dark `#000000`; the black nose is back (the user noticed it missing).
  `app_icon.png` (the 96 px fallback) is `testicon.png` on `#E8B4B8`, scaled to 92% of
  the canvas with LANCZOS.
- Themed icons: Launcher3 paints `<monochrome>` with one tint but keeps the layer's
  alpha (`ThemedIconDrawable`, colour filter `SRC_IN`; the Android docs only ask for a
  single layer, not a single tone), so alpha levels read as extra tones blended over the
  launcher background. The mask now has four levels: body and pupil 255, eye patch 105,
  paws and tail 176, nose 199 (`PATCH_ALPHA`, `LIMB_ALPHA`, `NOSE_ALPHA`).
  `split_marks()` cuts `accent.png` at row `FACE_CUT` into face and limb marks, and
  `blobs()` splits `dark-accent.png` into the pupil and the nose.
- Rebuilt from `work/auto/stage`: APK 624.4 MB, sha256
  `a52b9e3e663403c4c06674ad815563e127e541ccd7e9826e431abbfc03cfebec`. The shipped
  `ic_launcher_monochrome.png` keeps alpha levels 0/105/176/199/255; package
  `com.pavelebanavel.casualtiesunknown.port`, VIBRATE present, five mipmaps, monochrome
  at 0x7f030004.

### 2026-12-05 — DeepSeek V4.1 Flash Free: fallback is testicon.png as-is

- The user: on devices where adaptive icons are off, the launcher must get
  `testicon.png` literally — not the cat composed on pink, not scaled into a safe zone.
- `build_images()` now returns `testicon.copy()` as `app_icon.png` (256x256 RGBA,
  unchanged); `LEGACY_CANVAS` and `LEGACY_SAFE` were removed.
- Rebuilt from `work/auto/stage`: APK 624.4 MB, sha256
  `2ef9ede503187ad93003a1e7f2a6c5e1d5420c97f4722c8b215686ae3217cff1`. The shipped
  `res/mipmap-mdpi-v4/app_icon.png` matches `scripts/icon/testicon.png` pixel for pixel
  (alpha and RGB); package, VIBRATE, five mipmaps and monochrome 0x7f030004 unchanged.

### 2026-12-05 — DeepSeek V4.1 Flash Free: what the Vivo launcher really draws

- Measured on the iQOO Neo 10 (Android 17, `com.android.launcher3/com.bbk.launcher2.Launcher`).
  The launcher has no `roundIcon` support at all: every `roundIcon` string in
  `BBKLauncher2.apk` is part of `backgroundIconDrawable` / `mRoundIconRadius`. It draws the
  app's `android:icon` drawable over its own plate and keeps a per-app icon cache.
- A test APK with a bitmap icon and no adaptive icon (`com.pavelebanavel.icontest.legacy`)
  does show its PNG, masked to a circle. So the legacy PNG is reachable only when the APK
  declares no adaptive icon; with one present the launcher always uses it.
- `Settings.System.theme_icons_style` (Vivo "иконки в стиле темы") decides which layer of an
  adaptive icon is drawn: `1` renders the `<monochrome>` layer tinted (measured `#474747`
  over the `#E2E2E2` plate, with the 0.41/0.69 tones blending to 162/119), `0` renders the
  colour foreground. A legacy bitmap is desaturated by the same switch.
- The adaptive foreground is therefore `testicon.png` itself on the shared frame: the shaded
  art with its pink marks, since that is what the launcher shows. `BODY`, `ACCENT` and `DARK`
  are gone; `skin.png`, `accent.png` and `dark-accent.png` are read only for the monochrome
  tones, which still ship as 0x7f030004.
- Rebuilt from `work/auto/stage`: APK 624.4 MB, sha256
  `0b8bc63664dc94aa593c937e076683cf1c7dae3fbb7ee5e2dee09685c3129489`, installed over the
  previous build with `install -r`. Public repo at `d614379`; `check_public_tree.py` OK.

### 2026-12-05 — DeepSeek V4.1 Flash Free: what the Vivo launcher really draws

- Measured on the iQOO Neo 10 (Android 17, `com.android.launcher3/com.bbk.launcher2.Launcher`).
  The launcher has no `roundIcon` support at all: every `roundIcon` string in
  `BBKLauncher2.apk` is part of `backgroundIconDrawable` / `mRoundIconRadius`. It draws the
  app's `android:icon` drawable over its own plate and keeps a per-app icon cache.
- A test APK with a bitmap icon and no adaptive icon (`com.pavelebanavel.icontest.legacy`)
  does show its PNG, masked to a circle. So the legacy PNG is reachable only when the APK
  declares no adaptive icon; with one present the launcher always uses it.
- `Settings.System.theme_icons_style` (Vivo "иконки в стиле темы") decides which layer of an
  adaptive icon is drawn: `1` renders the `<monochrome>` layer tinted (measured `#474747`
  over the `#E2E2E2` plate, with the 0.41/0.69 tones blending to 162/119), `0` renders the
  colour foreground. A legacy bitmap is desaturated by the same switch.
- The adaptive foreground is therefore `testicon.png` itself on the shared frame: the shaded
  art with its pink marks, since that is what the launcher shows. `BODY`, `ACCENT` and `DARK`
  are gone; `skin.png`, `accent.png` and `dark-accent.png` are read only for the monochrome
  tones, which still ship as 0x7f030004.
- Rebuilt from `work/auto/stage`: APK 624.4 MB, sha256
  `0b8bc63664dc94aa593c937e076683cf1c7dae3fbb7ee5e2dee09685c3129489`, installed over the
  previous build with `install -r`. Public repo at `d614379`; `check_public_tree.py` OK.

### 2026-12-06 — DeepSeek V4.1 Flash Free: startup SIGSEGV was a stale metadata cache

- Every "new build crashes at launch" after a plain `adb install -r` was the **external
  metadata cache**, not the mod code. Unity extracts `global-metadata.dat` and the assembly
  resources once into
  `/storage/emulated/0/Android/data/com.pavelebanavel.casualtiesunknown.port/files/il2cpp`
  and keeps using that copy. A new `libil2cpp.so` with old metadata dies in
  `il2cpp_init -> Runtime::Init -> MetadataCache::InitializeGCSafe ->
  GlobalMetadata::InitializeGenericMethodTable`: a generic method spec resolves to a null
  `MethodInfo`, then `Il2CppGenericMethodHash::Hash` dereferences it (`SIGSEGV`, fault
  addr 0x48). The tombstone is in the app's own `files/tombstone_*.toml`-style dump and is
  readable over adb; symbolise its PCs against
  `unity/Port/Library/Bee/artifacts/Android/d8kzr/libil2cpp.so`.
- Fix for manual installs: after `adb -s <serial> install -r`, delete
  `files/il2cpp` and `files/.port-unpack` before launching. `scripts/build_port.sh
  --install` already does this; it does **not** pass `-s`, so with both the OPPO and the
  iQOO connected set `ANDROID_SERIAL` first or install by hand.
- The `.cctor` rewrite was still fixed to end with `ret` (invalid IL is a latent hazard),
  but it was not the crash: IL2CPP compiles a missing trailing `ret` into the same C++
  fall-through, so the "fixed" build had the same BuildId `885eb685…` and the same crash.
- Current probe build: a green 56x56 corner lamp (always visible while `DebugEnabled`)
  proves the overlay is running; inside a `BandageMinigame` it also draws a yellow 160x6 /
  6x160 crosshair, a 14x14 centre dot and four 12x12 radius ticks at
  `minigameScreen.position + DebugCenter * uiScale`. `GUI.DrawTexture(Texture2D.whiteTexture)`
  is used instead of `GUI.Box` because the default box style can be transparent. The first
  OnGUI frame writes `files/cu_bandage_debug.json` once. Tuning: D-pad moves the center
  (D-pad Down is ignored while LT is held, so the save chord does not nudge Y), LT/RT
  shrink/grow the radius, hold LT and tap D-pad Down to save. Probe defaults are center
  (0,0), radius 250.
- Final probe APK 624.4 MB, sha256
  `27cec7ba6df752478930ebc4a5bc8854b7774da325d0c70889f8da2c5806f8cf`, `libil2cpp.so`
  BuildId `598caf0ac8aff37861a5e356faabb868a59f75f9`, metadata sha256
  `bb6bcb345484f0f731adfbb70af2b80da5ec0e6586965cb9fce1087a03b0187d`. Verified launching
  on the OPPO (`CPH1931`, Android 10) with the cache cleared; the green lamp is visible and
  the JSON is written. (An intermediate `9189b40f…` build lacked the LT save guard.)
- Working tree vs GitHub `pavelebanavel/cu-android-builder` `d614379` (2026-12-05):
  288 of 289 files are byte-identical; the only tracked difference is
  `tools/modconv/AccessorSupport.cs`, which adds the `MinigameBandageSupport.Apply(module)`
  call. `Program.cs` is back to identical after the redundant game-assembly call was
  removed. `tools/modconv/MinigameBandageSupport.cs` is untracked and deliberately not in
  the public tree (it contains the probe overlay). `scripts/check_public_tree.py` passes on
  a fresh clone (289 files). No accidental edits from the previous cycle: the rumble,
  FPS/vsync, touch and icon changes all match GitHub. Caution:
  `scripts/make_builder_zip.py` copies all of `tools/`, so a public zip made now would ship
  the probe file and the hook; finish the bandage feature and strip the debug overlay
  before regenerating the public tree.

### 2026-12-06 — probe build 2: DebugTick was unreachable; LB/RB radius

- `DebugTick` never ran. `HookPluginUpdate` inserted the call *before* the target
  instruction of the first `brtrue` in `Plugin.Update`. Cecil retargets the branch to the
  same instruction after the insert, so the layout became `brtrue IL_000e / ret /
  call DebugTick / IL_000e: ...`: the true path jumped over the call and the false path
  returned. Fixed by inserting **after** the branch target (`il.InsertAfter`). The
  generated `GamepadSupport__1.cpp` now shows the call after the `_active` check.
- Radius control moved from LT/RT to **LB/RB** (`Btn.LB = 256`, `Btn.RB = 512`); the SDL
  backend maps controller buttons 9/10 to those bits. Center still moves with the D-pad;
  save is still hold LT + tap D-pad Down.
- Probe build 2: `build/probe-game.apk` sha256
  `0f72a3fcadd3417612a71857caff1c80ca199e77db94c65a202a28af922c9eb4`, `libil2cpp.so`
  BuildId `a806f065d79784ae4f2bbfa1b4661ce08180726c`, metadata unchanged
  (`bb6bcb34…`). Installed on the OPPO at 13:00; cache cleared; game launched (pid alive),
  `cu_bandage_debug.json` written with `{"x":0,"y":0,"r":250}`. Not yet confirmed by the
  user that the crosshair moves.
- OPPO OTG auto-off: the 10-minute timer is in SystemUI, not Settings.
  `com.coloros.systemui.notification.helper.OtgHelper` schedules an exact alarm
  `ACTION_CLOSE_OTG` with a hardcoded `DELAY_TIME = 600000` ms whenever
  `sys.oppo.otg_support` turns on while `getOtgState()` is not 1. The receiver calls
  `closeOtg()` only if the state at alarm time is 0; state 1 leaves OTG on and does not
  reschedule. `getOtgState()` reads `/sys/class/power_supply/usb/otg_online` (1 = in use,
  0 = not in use, -1 = unreadable). `closeOtg()` writes
  `persist.vendor.otg.switch=false` and `sys.oppo.otg_support=0`.
  The Settings toggle and the (hidden) `RealmeOtgTile` both use the same two writes:
  `SystemProperties.set("persist.vendor.otg.switch", ...)` plus
  `Settings.Global.putInt(..., "sys.oppo.otg_support", ...)`. Shell cannot perform either
  (`setprop` is SELinux-denied; `settings put` lacks WRITE_SECURE_SETTINGS), and `adb root`
  is refused on the production build, so there is no adb one-liner.
  Workaround to test: connect the gamepad **before** enabling OTG, so the observer sees
  state 1 and cancels the alarm. If it still closes after 10 minutes, ColorOS is reporting
  the pad as state 0 and the only options are UI automation (MacroDroid/Accessibility) or a
  Bluetooth pad.
- OPPO is reachable over Wi-Fi adb at `192.168.3.38:5555` (`adb tcpip 5555` was enabled);
  USB serial `3470c7c4` still works. Keep using `-s` — the iQOO is also connected.

### 2026-12-06 — final build: bandage orbit baked, probe removed

- The probe's saved centre (-0.3046, -0.0441 UI units) was D-pad overshoot: the OPPO
  runs landscape 1600x720, so `uiScale = 720/1080 = 0.667` and the saved offset is
  0.2 screen pixels. The bandage orbit centre is the minigame screen centre, so the
  shim bakes centre (0,0) and radius 400.3525 (the saved value; the roll orbits at
  `Lerp(253, 390, condition)` and the game clamps hand distance to >=250, so 400.35
  covers the roll's 390-unit maximum with a small margin).
- `tools/modconv/MinigameBandageSupport.cs` is now a two-fix compatibility shim:
  `Bandage() -> dir * 400.3525` and unconditional `ResolveMinigame()` centring. All
  probe fields, `DebugTick`, `SaveDebug`, the OnGUI overlay and the `Plugin.Update`
  hook are gone. The converted `GamepadSupport.dll` has only the original `Active`
  field; `Bandage` is `ldarg.0; ldc.r4 400.3525; call op_Multiply; ret`; `Plugin.Update`
  and `OnGUI` are untouched. The generated `GamepadSupport.cpp` contains
  `Vector2_op_Multiply(..., 400.352509f)` and zero `DebugTick` references.
- Final APK: `build/CasualtiesUnknown.apk`, 624.4 MB, sha256
  `b5a08980cdb7ce34942f1ed7f2296b86703cfb5c973d7a12f4329dc3b6b02fc9`, `libil2cpp.so`
  BuildId `8bf7884f5c9d5fa5b946f55904aaae41496d7041`, metadata sha256
  `88be2fa4c2afca9c9d74190120ad9edc0315d30497c3096df00715bb9cec4f44` (the clean
  pre-probe value; matches `CasualtiesUnknown-prev.apk`).
- Installed on the OPPO over Wi-Fi adb at 13:44, `Success`, caches cleared, launched;
  pid alive, disclaimer screen captured, no fatal logcat entries.
- `README.md` / `README.ru.md`: the gamepad paragraph now mentions the widened bandage
  orbit and cursor centring.
- Public tree: commit `8616d43` on `pavelebanavel/cu-android-builder` (main) adds
  `tools/modconv/MinigameBandageSupport.cs`, publishes the `AccessorSupport.cs` hook,
  and syncs both READMEs. `check_public_tree.py` OK (290 files). Builder zip regenerated
  from the working tree (290 files, 2.7 MB) and re-checked from a fresh extraction.

### 2026-12-06 late — DeepSeek V4.1 Flash Free: soft haptics profile

- `PortPadBridge.rumble` now picks a profile once per session from the vibrator's
  capabilities and writes it to `padtrace.log` (`haptics profile=soft|rich sdk=..`).
  `rich` is the old amplitude path, byte-for-byte, and is what the iQOO takes.
- `soft` is for phones without amplitude control (OPPO CPH1931/API 29), where every
  non-zero request is played at full power. A long one-shot there is a buzz, so the
  profile keeps full power but rations it: 40–70 ms pulses, 200–300 ms start-to-start
  (stronger rumble, shorter period), at least 120 ms between starts, 0.10 floor.
  Onset fires on a real jump (+0.12 and at least x1.6); a decaying tail is not
  re-pulsed, only a held level ticks. Below the floor the motor is cancelled.
- iQOO saves pulled to `/tmp/opencode/iqoo-backup/` before installing.
- Note: the previous cursor fix lives only in the built `GamepadSupport.dll`, so
  `prepare_mods.sh` must not run for a Java-only rebuild. `scripts/build_port.sh` now
  accepts `PORT_SKIP_MODS=1` for that; it keeps the DLLs as they are.
- Build: `build/soft-haptics.apk` (also copied to `build/CasualtiesUnknown.apk`),
  sha256 `387d7a87d4fcfb090782d8da7af8c9c8fd6be08eea0a1e882a81e19fe58521d4`,
  GamepadSupport.dll unchanged (`c52b3070…`).
- OPPO: installed 22:23 with `install -r`, saves intact, launched; user reports
  "все норм и работает приятненько". iQOO: incremental `install -r` at 23:03,
  saves intact, `haptics profile=rich sdk=37`, pad `Microsoft X-Box 360 pad`,
  no crash; user reports "все ок".
- Clearing the iQOO il2cpp cache over adb failed on Android 17 (`Permission denied`
  under `files/il2cpp`); the metadata is identical between these builds, so the stale
  cache is harmless. Remember this when a build changes `global-metadata.dat`.
- READMEs: both gamepad paragraphs mention the pulse behaviour on phones without
  amplitude control.

### 2026-12-07 — Claude: Frozen Chasm white overlay (awaiting visual check)

- Cause: the generic sprite stand-ins. `BackgroundSnow` (level1) is a white Square with
  alpha 1, sorting order 1000, material `Shader Graphs/Snowfall`; the stand-in filled it
  solid. `FogShader` also drew a flat 0.8-1.0 alpha layer (`SetFog` on biomeDepth 5).
- Fix: hand-ported both fragment programs from `work/graph-hlsl` into
  `Shaders/Fallback/SG_Snowfall.shader` and `SG_FogShader.shader`;
  `gen_fallback_shaders.py` now skips them (`HANDWRITTEN`).
- `build_port.sh` does not re-transplant shaders into an existing stage. Used a copy,
  `work/stage-snowfog`: `PORT_SKIP_MODS=1 PORT_STAGE=... scripts/build_port.sh`, then
  `patch_assets.transplant_shaders` limited to those two (donor `build/probe.apk`),
  `patch_platform.py`, `patch_icons.py`, `package_apk.py`. Run with `.venv/bin` on PATH.
  `work/stage-neutral` and `work/auto/stage` still hold the OLD shaders.
- `build/snowfog.apk` installed on CPH1931 with `install -r`; launches. Metadata unchanged.
  Previous APK: `build/CasualtiesUnknown-before-snowfog.apk`.
- logcat at start: `Unknown error occurred while loading 'archive:/CAB-441bc35a...'`;
  not investigated, unknown whether it predates this build.
- Next: user checks Frozen Chasm (visibility, flakes, FPS).

### 2026-12-07 — Claude: Frozen Chasm fix confirmed

- User tested `build/snowfog.apk`: the location is playable.
- Committed as `7b793c7` on `main` (the two shaders and `gen_fallback_shaders.py` only;
  other uncommitted work left untouched). Not pushed or synced to the public builder tree.
- The two shaders are now also transplanted into `work/stage-neutral` and
  `work/auto/stage`, superseding the "OLD shaders" note above.
- `build/CasualtiesUnknown.apk` was not replaced; the fixed APK is `build/snowfog.apk`.

### 2026-12-07 19:02 — Claude: release build

- `PORT_SKIP_MODS=1 scripts/build_port.sh --out build/CasualtiesUnknown.apk` (stage-neutral,
  `.venv/bin` on PATH), log `logs/build-release.log`, success. APK contains the new Snowfall
  and FogShader programs. Copied to `~/Downloads/CasualtiesUnknown.apk`, sha256
  `fb6e2c25...`. Supersedes the "not replaced" note above. Not installed on a device.

### 2026-12-08 — Claude: debug shell (game console over adb)

- Added a build-time optional debug shell; usage and design in `scripts/DEBUG_SHELL.md`.
- `scripts/build_debug.sh --install`, then `scripts/cushell.py`. Define `PORT_DEBUG_SHELL`.
- Verified on CPH1931: `:start sandbox`, `basicscourse`, `world --layer 5`, `continue`,
  `menu`, console commands, paused app. A build without the define has no trace of it in
  `global-metadata.dat`.
- The OPPO now has `build/CasualtiesUnknown-debugshell.apk` installed.
- `build/probe.apk` was last rebuilt WITHOUT the define.

### Touch controls prototype (agent step)
- New: `unity/Port/Assets/Game/Port/PortInput.cs`, `PortTouchSkin.cs`, `PortTouchControls.cs` (+`PortTouchLayout`, `PortTouchHud`).
  `make_game_source.py` rewrites every `Input.GetKey/GetKeyDown/GetKeyUp/mousePosition` in Game.cs to `PortInput.*`.
- Scheme: floating stick bottom-left (flick up = jump, small jump button), finger = mouse (item/player/usable/inventory
  icon -> iteminteract held; elsewhere -> attack), one edge tab top-right opens a 3-column action panel, close button
  only when something is closable. No on-screen mouse buttons.
- Textures: `<persistentDataPath>/touch/skin/<name>.png` (names in `PortTouchArt`), hot reload ~1s; config
  `<persistentDataPath>/touch/touch.json`. Code-drawn pixel-art placeholders are used until PNGs exist.
- Debug shell: `:touch down|move <id> <x> <y>`, `:touch up <id>`, `:touchstate`.
- Verified on CPH1931 (3470c7c4, 1600x720, scale 3) via injected fingers: stick left/right/up, flick jump, world attack,
  interact on player/item, handle opens panel, panel cell taps. NOT yet verified: real finger feel, throw drag-aim,
  minigames, inventory drag, skin PNG hot reload, left-handed mode, visuals (no screenshot reviewed).

### Touch controls, round 2 (agent step)
- Removed panel cells inventory/wounds/craft/pause/speed (the game's own buttons + Android Back do it); the edge tab now only holds throw, crawl, bark (+rack/unload for the marksman).
- Jump is smaller and level with the stick; new swap-weapon button (left of jump) and hand button (above jump).
- Hand button: tap = grab mode on/off (world touches become right-button; Ctrl "altview" held for item highlight; items count only in this mode),
  hold (`autoPickupHoldSeconds`) = game's own `body.AutoPickUpItem` on the nearest item. In grab mode a quick tap on an item
  (`quickTapSeconds`/`quickTapMoveArt`) keeps it grabbed and opens the radial; the next touch places it. Longer/moving touch = plain drag.
- `PortTouchUi`: while the layer is active the game's wound/craft buttons, moodles and speed bar are scaled by `uiScale` (1.7) from their own corners; original places kept.
- Debug shell: `:uidump [depth] [all]`, `:items [category]`, `:spawnrow <step> <dx> <ids...>`.
- Verified with injected fingers on 3470c7c4: hand tap/hold, quick pickup + drop, swap, jump button. Test field spawned around the player (x +3..+18 weapons/ammo/tools, -3..-18 medical, +20..+37 containers/wearables, -22..-44 food/liquids/misc).

### 2026-12-12 — touch controls yield to a connected pad

- Auto mode ran the touch check before the pad check in `PortTouchMode.Poll`, so a tap
  (`Input.touchCount > 0`) set `physical = false` and brought the stick/buttons back even
  with a gamepad attached. Pad presence is now checked first: while a pad is attached,
  Auto stays physical and no tap enables the touch layer. The bug hit pad players tapping
  puzzle numbers or picking a lock with a finger.
- On Android, presence comes from `PortPad.Attached()` (the Java `InputDevice` scan, with
  its 1.5 s disconnect hysteresis). Unity's `Input.GetJoystickNames()` keeps a disconnected
  pad in its list; trusting it here left the layer hidden after an unplug. It remains the
  fallback outside Android and when the bridge is unavailable; `PortPad.Available` was
  added for that check.
- With `Active == false`, `Input.simulateMouseWithTouches` stays on, so native UI and
  minigames still receive taps (number entry, lockpicking) while the pad drives the game.
- `PortMenu` Auto note and the config/header comments now describe presence, not activity.
- Verified on 3470c7c4 with a temporary uinput gamepad (`BUS_USB`, Xbox 360 IDs; the
  device was removed after the test): pad attached -> `active=false physical=true`; a held
  touch left `physical=true`, no controls on screen, and the same tap still hit the world
  ("Interact"); a tap on the game's craft button opened the native crafting panel with
  the pad attached, so native UI clicks keep working. After unplug, one touch restored
  `physical=false active=true` and the
  stick/buttons even though Unity still reported `joy=1` (the bridge said `pad=False`):
  that is why Android cannot use `Input.GetJoystickNames()` for this decision. Force touch
  kept the layer with the pad attached; Touch: never kept it hidden. No physical pad was
  available, so the virtual device stood in for presence.

### 2026-12-13 — faster intro skip wheel

- User: the startup lore skip wheel must appear sooner and fill faster. `PortTouchSkip`:
  `ShowAfter` 0.3 s -> 0.2 s, `SkipAfter` 2.3 s -> 1 s (the ring now fills over 0.8 s).
  Comments in the file updated to match.
- Rebuilt `build/CasualtiesUnknown.apk` (log `logs/build-skipfast.log`) and
  `build/CasualtiesUnknown-debugshell.apk` (`logs/build-skipfast-debug.log`); the generated
  IL2CPP code in `Assembly-CSharp__21.cpp` shows 0.2f/1.0f.
- Installed the debugshell APK on 3470c7c4 with `install -r -d` (last installed build was
  the same debugshell variant), cleared `files/il2cpp` and `files/.port-unpack`, launched;
  pid alive. Not yet tested by the user's hand.

### 2026-12-13 — architecture map and agent contract

- Added `ARCHITECTURE.md`: pipeline stages and their owners, runtime port classes, converter
  passes, asset surgery, a "where to change X" index, invariants and device failure modes.
- Added root `AGENTS.md`: mandatory first read, verified commands, hard rules, definition of
  done. It is the file agent tools load automatically at session start.
- `scripts/check_public_tree.py` now requires both files, so they cannot disappear from the
  published tree; `scripts/make_builder_zip.py` ships them.
- README, README.ru and the top of this file point at them.
- Fixed a stale `com/orsoniks` path in `scripts/patch_activity.py`'s docstring; the package
  is `com.pavlevan.ports`.
- Verified: `python3 scripts/check_public_tree.py` OK, `python3 -m compileall -q make_apk.py
  scripts` clean.

### 2026-12-13 14:05 — cached stage kept the old Fungal Pools rain shader

- User: the Fungal Pools shader fix was visible in the test build but missing from the
  release APK. Reproduced from the artifacts:
  `Shader Graphs/RainShader` in `work/stage-neutral/assets/bin/Data/sharedassets1.assets`
  was the old stand-in (1235 B blob, sha256 prefix `5291eb89`); `work/stage-debug` and the
  fresh `build/probe.apk` had the hand-port (1680 B, `5819c0be`). `build/CasualtiesUnknown.apk`
  (13:19) had the old blob; `build/CasualtiesUnknown-debugshell.apk` (13:22) had the new one.
- Cause is the cached-stage invariant, not the shader: the RainShader transplant on
  Dec 11 was applied to the re-staged `work/stage-debug`, while `work/stage-neutral`
  (sharedassets1.assets from Dec 7) was never re-staged. `build_port.sh` without
  `PORT_GAME_DATA` does not run `patch_assets.py`, so the release build packaged the stale
  program. All other 67 shaders already matched the player.
- Fixed `work/stage-neutral` with a targeted `patch_assets.transplant_shaders` of RainShader
  from `build/probe.apk` (old APK kept as `build/CasualtiesUnknown-before-rain.apk`) and
  repackaged with `scripts/package_apk.py work/stage-neutral build/CasualtiesUnknown.apk
  --store-data`. New APK sha256 `ec77e1a406807640c1da87e4aa29ba341581c0dfc5fad091d3739a9d27fe728c`;
  `libil2cpp.so` and `global-metadata.dat` are unchanged from the 13:19 build.
- Guard: `patch_assets.py` now skips shaders whose parsed form and program fields already
  match the donor, and has `--shaders-only`; `build_port.sh` runs it against a cached stage
  after every Unity build. A stale stage now syncs only the changed shader instead of
  rewriting all shader-bearing files. ARCHITECTURE §2/§10 and AGENTS.md state the exception.
- Verified: `patch_assets.py work/stage-neutral build/probe.apk --shaders-only` reports
  `0 transplanted, 68 already current`; the same command on a copy with the old blob reports
  `1 transplanted, 67 already current` and ends with `5819c0be`. Installed the new APK on
  CPH1931 with `install -r -d`, cleared the IL2CPP/unpack caches, launched; pid alive, no
  fatal logcat. Visual check of Fungal Pools still pending.

### 2026-12-13 14:20 — stale IL2CPP cache crashed the iQOO; the activity now clears it

- User connected the main phone (iQOO I2405, Android 17) and reported the old update-crash:
  `build/CasualtiesUnknown.apk` installed at 14:10:09, SIGSEGV at 14:10:12 (process uptime
  2 s). Tombstone: `SIGSEGV, code 2 (SEGV_ACCERR)`, `Cause: stack pointer is close to top
  of stack; likely stack overflow`, 512 frames, most of them the same `libil2cpp.so`
  offset `0x18789cc` (BuildId `69982ffb…`, the new APK's). The OPPO with the same APK
  launched because its caches had just been cleared.
- Cause was confirmed, not guessed: the cached
  `files/il2cpp/Metadata/global-metadata.dat` was from 2026-12-12 18:45, sha256
  `e7ed21d7…`; the APK ships `2a7a5280…`. The cache directory predates the package's
  `lastUpdateTime` (14:10:09), so Unity ran the new `libil2cpp.so` against the previous
  build's metadata. `adb shell rm -rf files/il2cpp` is denied on Android 17 (the files
  are app-owned); `run-as` is unavailable because the APK is not debuggable. `.port-unpack`
  was untouched and is unrelated (it only governs Lang/music).
- Fix in `unity/Port/Assets/Plugins/Android/com/pavlevan/ports/UnityPlayerActivity.java`:
  `clearStaleIl2cppCache()` runs before `super.onCreate()`, compares the `il2cpp` directory
  mtime with `PackageInfo.lastUpdateTime`, deletes the tree when stale, and removes old
  `il2cpp.stale.*` leftovers. A failed cleanup only logs; it never blocks startup.
- Rebuilt via `PORT_SKIP_MODS=1 scripts/build_port.sh --out build/CasualtiesUnknown.apk`
  (log `logs/build-cacheguard.log`); the cached-stage shader sync reported 68 already
  current. APK sha256 `f686dbb7f223e1e4…`; previous APK kept as
  `build/CasualtiesUnknown-before-cacheguard.apk`.
- Installed on the iQOO over the stale cache: logcat shows
  `cleared stale IL2CPP cache (cache 1797075939360 < update 1797146167387)` and
  `removed old IL2CPP cache il2cpp.stale.1797075929`; the re-extracted metadata sha256 is
  now `2a7a5280…`, matching the APK. App runs (120 FPS, disclaimer screen). A second
  launch does not clear anything and stays up.
- AGENTS.md and ARCHITECTURE.md (§10.8, §11) now describe the automatic cleanup;
  `files/.port-unpack` is documented as Lang/music state, not IL2CPP.

### 2026-12-13 14:35 — QoL "new on the debug phone" was only an update-check timing difference

- User: the debug phone (OPPO) seemed to have a newer QoL than the main phone (iQOO),
  which showed 1.1.6. Both actually run **QoL 1.1.6**, baked into their APKs:
  `build/CasualtiesUnknown.apk` and `build/CasualtiesUnknown-debugshell.apk` both contain
  two `1.1.6` strings in `global-metadata.dat`; both phones'
  `files/qol-mod-plugin-version-cache.json` lists QoL `1.1.6`; the iQOO logcat says
  `QoL is out of date! v1.1.6 -> 1.1.7`.
- The difference is the online check only. OPPO's package was updated at 14:02:50 and its
  check ran at 14:03:02, before `nexusmods-versions.json` was republished: HTTP
  `Last-Modified: Sun, 13 Dec 2026 07:10:43 GMT` = 14:10:43 local. It logged
  `QoL is up to date! v1.1.6 -> 1.1.6` and showed no banner. The iQOO was updated at
  14:16:07; its check at 14:16:55 saw the new metadata and logged
  `QoL is out of date! v1.1.6 -> 1.1.7`, so the banner appeared.
- 1.1.7 exists only as the latest Nexus metadata; no local DLL or APK contains it (GitHub
  releases still list 1.1.6). Restarting the app on OPPO after ~14:13 makes it see 1.1.7
  too. An actual 1.1.7 update would need a new DLL, modconv run and rebuild.

### 2026-12-13 15:05 — rumble follows the phone's motor, not a connected pad

- User: GamepadSupport vibration only worked with a pad attached. It must work whenever the
  device has a vibration motor (so a Chromebook without one stays silent), and Port Settings
  needs a forced vibration-off switch alongside the forced touch modes.
- `PortPadBridge.java` now exposes `hasVibrator()` (the same `Vibrator.hasVibrator()` check
  `rumble()` already used internally). `PortPad.HasVibrator()` caches it;
  `PortPad.RumbleAllowed` is `hasVibrator && !touch.json.forceVibrationOff`;
  `PortPad.Rumble()` sends a zero when the gate is closed.
- The managed gate was inside GamepadSupport, not the bridge: `Rumble.Send` returns when
  `PadInput.Slot < 0`, `SdlPad.Write` returns when no controller handle is open, and
  `PadInput.BindRumble` binds `Writer = SdlPad.Write`. `RumbleSlotSupport.cs` now also
  rewrites `SdlPad.get_Slot` and `SdlPad.Write` to pass while `PortPad.RumbleAllowed`, and
  rebinds `Rumble.Writer` to the new `PortPad.WriteRumble` (same `Func<int,float,float,bool>`
  shape). The mod's own shaping, decay and Rumble config stay untouched.
- `PortTouchConfig` gained `forceVibrationOff` (saved in `touch/touch.json`). The Port
  Settings panel gained a fourth checkbox row, **Force vibration off**; it is independent of
  the three touch-mode radio rows and calls `PortPad.MuteRumble()` when switched on.
- Verified in the converted IL: `SdlPad.get_Slot` calls `PortPad.get_RumbleAllowed` instead
  of returning -1 with no pad, `SdlPad.Write` calls it before its early false return, and
  `PadInput.BindRumble` has `ldftn PortPad::WriteRumble`.
- Rebuilt with `PORT_MODS_SRC=$PWD/work/mods-src scripts/build_port.sh --install
  --out build/CasualtiesUnknown.apk`; previous APK kept as
  `build/CasualtiesUnknown-before-rumble.apk`. Next: verify vibration with no pad on the
  OPPO and that the panel switch mutes it.

### 2026-12-13 15:25 — build mods from `work/mods-fixed`, not `work/mods-src`

- The first rebuild after the rumble change failed in IL2CPP with
  `Found a method reference we cannot resolve to a method definition:
  Item& PlayerCamera::__port_ref_customizedItem(PlayerCamera)`.
- Cause: `work/mods-src/QoL.Unknown.dll` is itself a converted DLL (it already contains
  `__port_ref_*` references from an earlier rewrite). `prepare_mods.sh` therefore saw no
  `FieldRefAccess` sites in it and wrote only 48 accessor lines; the build needed 55,
  including QoL's `customizedItem`, `worldBlocks` and `spawnedSettings`.
- The canonical source set is now `work/mods-fixed/`:
  patched `GamepadSupport.dll` (sha `72f0fa0f…`), original `QoL.Unknown.dll` from
  `BepInEx/plugins` (which rewrites byte-identically to the old converted QoL,
  sha `d1e0e5ab…`), and `ComfortsUnknown.Performance.dll`.
- Rewriting that folder produces 55 accessor lines. Builds must use
  `PORT_MODS_SRC=$PWD/work/mods-fixed scripts/build_port.sh ...`; do not point
  `PORT_MODS_SRC` at `work/mods-src`, whose QoL copy is already converted.
- Rebuild running; previous failed build log saved as `logs/build-rumble-failed.log`.

### 2026-12-13 16:45 — rumble tested on OPPO with no gamepad

- Installed `build/CasualtiesUnknown.apk` (sha256 `f4b4af6f…`, built 15:27) on the OPPO
  `3470c7c4`; the phone booted it at 15:28:20. No gamepad was attached:
  `padtrace.log` says `pad count=0 attached=False name=none` on every state line.
- The mod still loads its SDL backend (`pad backend: sdl2`) and the pad-free rumble path
  ran: after a gameplay event in Basic Training, `padtrace.log` recorded
  `pad: rumble first low=0.9469596 high=0.6469673 amp=0.9469596 vibrator=true`.
  This is the Java bridge receiving a real, non-zero request with the phone's motor
  present and no controller. Audio was already going through the same bridge, so only
  the pad gates were missing, as diagnosed.
- Port Settings shows four rows: Touch: auto, Touch: always, Touch: never, and the
  Force vibration off switch.  The `Touch:` prefix keeps the three modes apart from the
  other settings; the mode values in `touch.json` are unchanged (0/1/2).
  Toggling **Force vibration off** wrote `"forceVibrationOff": true` to `touch.json` and
  logged `PORT menu: force vibration off on saved`; toggling it back wrote `false`.
  With it on, the same training event produced no `rumble first` line (the bridge only
  received a zero-amplitude call), while `haptics profile=soft sdk=29` was still traced.
- Saves were compared before and after: `save.sv` and `autosave.sv` hashes are unchanged
  (`86669451…` and `8c9f2070…`). New training runs were started only to reach a gameplay
  event; the app was force-stopped rather than save-and-quit, so nothing was written.
- Final APK rebuilt from the durable source set:
  `PORT_MODS_SRC=$PWD/work/mods-fixed scripts/build_port.sh --out build/CasualtiesUnknown.apk`
  (exit 0, 55 accessor lines). sha256 `a9dd0fc57b048f30…`, 624.5 MB, contains
  `[PortPad] rumble allowed/muted` and `WriteRumble`. Installed on the OPPO with
  `adb -s 3470c7c4 install -r build/CasualtiesUnknown.apk` at 16:49:03. Install per
  device with `adb -s <serial>`; the build script's own install step fails while both
  phones are attached.
- On the final build the OPPO logged `[PortPad] rumble allowed (vibrator=yes)` with no
  gamepad attached, then `PortPad:WriteRumble(...)`; the user confirmed the vibration
  physically by testing the phone. `touch.json` was left with
  `"forceVibrationOff": false`.

### 2026-12-13 — touch controls replaced with the web prototype
- Source: `~/Downloads/controls-prototype`. Changed `PortTouchControls.cs`, `PortTouchSkin.cs`
  (`controlScale`), new `PortTouchProtoArt.cs`. Originals: `work/backup-controls/`.
- Verified on 3470c7c4 (debug shell, `:touch`): stick, jump, bark, ragdoll toggle, throw, hand,
  two fingers; idle sprites pixel-exact at u=5; no exceptions. Real fingers not tried yet.
- Not ported: the prototype's INPUT DEBUG HUD and hint. `idleAlpha`/`stickRadiusArt`/`stickZoneArt`
  no longer affect the stick and cluster.
- `/tmp` (tmpfs) was full and broke `patch_assets.py`; `TMPDIR=$PWD/work/tmp` works around it.

### 2026-12-14 — touch in minigames (bugreports.txt)
- Cause: `Begin` asked the interface first. On a minigame's own panel that gave role `Ui` with
  no click (hand follows, nothing presses), and a hidden inventory slot under it gave `Ui/iteminteract`,
  which the game reads as "exit the minigame" (bandage closed on tap).
- Fix: in a minigame any new finger is `World` + `Hold(Attack)` + pointer; the close button keeps priority.
  Backup: `work/backup-controls/PortTouchControls.pre-minigame.cs`.
- Not verified end to end: could not open a minigame through `:touch` (crates sit off the pointer, wound view
  needs a body tap). Release build installed on 3470c7c4.
- Still open from bugreports.txt: dead zone between cluster buttons, bigger `specialUseButton`, highlight on hand, menu names.

### 2026-12-14 — HUD bottom-left sliding off screen (PortTouchUi)
- Symptom (user, intermittent, persists until restart): craft button, wound button and moodles
  sit ~40-60 px too low, partly off screen; the speed bar is fine.
- Hypothesis (not reproduced): `Orig.shift` was a world-space delta removed from `rt.position` every
  frame; when the canvas scale changes while the HUD is grown, the old delta no longer matches and the
  difference stays in the anchored position. Now the shift is kept in canvas units (`localShift`, `Move`).
- `Watch` logs `PortTouchUi: ... left the screen` (logcat, Unity) once per 5 s if a left-cluster element's
  corner goes below the screen corner: pull it if the bug returns. Backup: `work/backup-controls/PortTouchControls.pre-uifix.cs`.

### 2026-12-14 — dead zone around the cluster (bugreports.txt #2)
- `PortTouchLayout.clusterZone` = bounding box of the four buttons + 8 art px; a new finger there (after
  the buttons, the minigame rule and the game's interface, before the stick/world) becomes `Button` kind 0
  and does nothing. Backup: `work/backup-controls/PortTouchControls.pre-deadzone.cs`. Not tested by hand yet.
- Open: #3 bigger `specialUseButton`, #4 highlight on hand, #5 Port Settings names.

### 2026-12-14 — bigger wound-view action button (bugreports.txt #3)
- `PortTouchUi.Apply` scales `WoundView.view.specialUseButton` by `cfg.uiScale` (1.7) in place; the game
  only writes its position (lerp to limb + 60), never its scale. Restored by `Restore()`.
  Backup: `work/backup-controls/PortTouchControls.pre-specialuse.cs`. Not tested by hand yet.
- Open: #4 highlight on hand, #5 Port Settings names.
