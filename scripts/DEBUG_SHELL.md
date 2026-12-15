# Debug shell: the game console from the PC

```bash
export ANDROID_SERIAL=3470c7c4          # or pass -s SERIAL
scripts/build_debug.sh --install        # build with the shell and install (keeps saves)
scripts/cushell.py                      # interactive
scripts/cushell.py :start sandbox       # one-shot; launches the app if needed
scripts/cushell.py :start world --layer 5
scripts/cushell.py help                 # all console commands, mods' included
scripts/cushell.py getbodyfield brainHealth
printf 'heal\nstarterkit\n' | scripts/cushell.py --json
```

Shell commands (`:start`, `:status`, `:log`, `:launch`, `:stop`), options and exit
codes: `scripts/cushell.py :help`. Everything without a leading `:` is run by the
game's own console.

## On / off

- On: `scripts/build_debug.sh` -> `build/CasualtiesUnknown-debugshell.apk`, own stage
  `work/stage-debug`.
- Off: any other build. The whole mod is `unity/Port/Assets/Game/PortDebug/` under
  `#if PORT_DEBUG_SHELL`; the define comes only from the `PORT_DEBUG_SHELL=1` environment
  variable (`BuildScript.BuildOnly`). Do not ship a debug APK.

## Notes for debugging agents

- The app must be in the foreground; a paused game answers "did not answer" (exit 2).
  `:launch` brings it back.
- `:start` goes through the main menu, so it works from anywhere. It drops the current
  session without saving. `:start world` is a new run; `continue` loads the phone's save.
- `--layer N` is just the game's `skiplayer N` (0-based; 5 = Frozen Chasm).
- Delayed output (`repeat`, errors a few frames later): read it with `:log 20`.
- `echo false` silences the console, and so the shell's output.
- Screenshots: `adb exec-out screencap -p > shot.png`.
- Transport: `adb forward` to `localabstract:cu-debugshell`; only adb shell/root accepted.
