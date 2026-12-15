# AGENTS.md

Android port of the Windows Unity game **Casualties: Unknown**: the builder, the port
code, and the mod converter. Source of truth for what each part owns is
[`ARCHITECTURE.md`](ARCHITECTURE.md).

## Read first

1. **[`ARCHITECTURE.md`](ARCHITECTURE.md)** — mandatory before any edit. It maps the
   pipeline, the runtime classes, the converter passes and the invariants. Almost every
   change touches something listed there.
2. **[`AGENT_HANDOFF.md`](AGENT_HANDOFF.md)** — current build state, device facts and the
   history of what was already tried. Its older sections can be stale; the step log at the
   end is the freshest.
3. `README.md` — the user-facing build and troubleshooting guide.

## What this project is

- The shipped game is decompiled and **recompiled** into `unity/Port`; the player is an
  arm64 IL2CPP build of that project, with the game's serialized data transplanted in.
- Mods are BepInEx 5 plugins. Their Harmony patches are baked into `Assembly-CSharp.dll`
  **at build time** by `tools/modconv`; nothing patches at runtime, and the Harmony shim in
  the player is a no-op.
- `unity/Port/Assets/Game/Game.cs` is generated from the user's game copy and is not in
  git. The port's own code lives beside it in `unity/Port/Assets/Game/Port/`.

## Commands

```bash
# environment only, no build
python3 make_apk.py --check

# release APK, mods already converted, stage already built
PATH="$PWD/.venv/bin:$PATH" PORT_SKIP_MODS=1 \
  scripts/build_port.sh --out build/CasualtiesUnknown.apk

# release APK with install (the activity clears stale IL2CPP caches; --install too)
PATH="$PWD/.venv/bin:$PATH" PORT_SKIP_MODS=1 \
  scripts/build_port.sh --install --out build/CasualtiesUnknown.apk

# debug shell build (own stage work/stage-debug)
scripts/build_debug.sh                 # build only
scripts/build_debug.sh --install       # build and install
scripts/cushell.py                      # remote console for a debug build

# launch, screenshot and dump logs from the phone
ANDROID_SERIAL=3470c7c4 scripts/device_run.sh 40 run

# checks that must pass before publishing anything
python3 scripts/check_public_tree.py
python3 -m compileall -q make_apk.py scripts
```

A full public build is `python3 make_apk.py "<game folder>"`; the first one takes 20–25
minutes and needs Unity 2022.3.62f3 with Android IL2CPP, SDK, NDK 27.2.12479018, .NET 10.

## Hard rules

- **Never edit `Game.cs`.** It is regenerated on every build. A change to the game's code
  belongs in `scripts/make_game_source.py` as an exact-text fix with its expected count and
  a reason; a mismatch must fail the build.
- **No runtime Harmony.** `tools/modsupport/harmony` applies nothing. A fix is either a
  `tools/modconv` pass or plain code in `Assets/Game/Port/`.
- **The stage is cached.** `scripts/build_port.sh` alone does not re-run `patch_assets.py`,
  `stage_apk.py` or `patch_platform.py`. After changing an asset-side script, rebuild with
  `PORT_GAME_DATA` set or delete the stage. Shader programs are the exception: the build
  re-syncs them from the fresh player (`patch_assets.py --shaders-only`), because a
  fallback shader is compiled into the player but stored in the stage's data.
- **`PortEntry.Boot` is special.** Its body is emitted by the converter, and Unity records
  runtime-init hooks during the player build. Any edit to it needs a full player build.
- **Never patch the same assembly twice.** The build deletes
  `Library/ScriptAssemblies/Assembly-CSharp.dll` before Unity runs; keep that.
- **A build with new metadata must not reuse the old IL2CPP cache.** Unity extracts
  `global-metadata.dat` into `files/il2cpp` once; the custom activity deletes that
  directory before Unity starts when it predates the package update. If the activity is
  bypassed or cleanup fails, delete `files/il2cpp` manually. `files/.port-unpack` is
  Lang/music state, not IL2CPP, and does not need to be cleared for a code update.
- **Nothing from the game, the mods or a build may be committed.** `decomp/`, `notes/`,
  `work/`, `build/`, `Game.cs`, mod DLLs and APKs stay local. `check_public_tree.py` is the
  gate; do not weaken it.
- **Do not revert unrelated working-tree changes.** Port work is often uncommitted and may
  be the user's.
- **Docs and code comments are English; the user writes Russian.** Answer in Russian.

## Where to look

| Question | Section |
|----------|---------|
| How the build flows end to end | `ARCHITECTURE.md` §2 |
| Who owns a runtime class | §4.2 |
| Who owns a converter pass | §5.2 |
| Where to change a specific behaviour | §9 |
| What must stay true | §10 |
| What a device symptom means | §11 |

## Definition of done

A change is finished when the affected build succeeds, the APK starts on the test phone
(OPPO CPH1931, `ANDROID_SERIAL=3470c7c4` preferred), `adb logcat` shows no new exception,
and `ARCHITECTURE.md` still describes the code. Append a short entry to
`AGENT_HANDOFF.md` → `## 12. Step log` with the command, the observation and the conclusion.
