<p align="center">
  <b>English</b> | <a href="README.ru.md">Русский</a>
</p>

# Android port builder for Casualties: Unknown

Turn your Windows copy of Casualties: Unknown into a native Android APK.

Build it on a Linux x86_64 computer with about 20 GB free; the first build takes 20 to 25
minutes. The phone needs Android 8.0 (API 26) or newer, arm64, with about 2 GB free. The
output is `build/CasualtiesUnknown.apk`, roughly 620 MB.

> This is an unofficial fan project and has no connection to Orsoniks or Oro Interactive.
> You need to own the game, and the APK is for personal use only. Redistribution is
> prohibited. See [LEGAL.md](LEGAL.md).

## System setup

You need Unity 2022.3.62f3 with Android Build Support (IL2CPP), the Android SDK (build-tools,
platform 33+), Android NDK 27.2.12479018, .NET SDK 10 and Python 3.

### Arch Linux

```bash
sudo pacman -S --needed git python dotnet-sdk unzip
dotnet tool install -g ilspycmd --version 11.2.0.10050
export PATH="$HOME/.dotnet/tools:$PATH"
```

Unity 2022.3.62f3 comes from Unity Hub (Installs → Archive); tick Android Build Support and
Android SDK & NDK Tools during install. The SDK and NDK can also come from the AUR
(`android-sdk`, `android-ndk`), but the NDK has to be 27.2.12479018.

### Ubuntu / WSL

```bash
sudo apt update
sudo apt install -y git python3 python3-venv unzip curl
curl -fsSL https://dot.net/v1/dotnet-install.sh | bash -s -- --channel 10.0
export PATH="$HOME/.dotnet:$HOME/.dotnet/tools:$PATH"
dotnet tool install -g ilspycmd --version 11.2.0.10050
```

Unity 2022.3.62f3 is the Linux editor with Android Build Support. The Android SDK and NDK
27.2.12479018 come through Android Studio or the SDK Manager.

## Build

```bash
git clone https://github.com/pavelebanavel/cu-android-builder.git
cd cu-android-builder

# check the environment (fast, no build)
python3 make_apk.py --check

# build the APK; the path is the game folder with CasualtiesUnknown_Data
python3 make_apk.py "/path/to/Casualties Unknown"
```

If the game is in `input/game/`, you can leave the path out:

```bash
python3 make_apk.py
```

If Unity, the SDK or the NDK is in a non-standard location, pass the paths:

```bash
python3 make_apk.py \
  --unity ~/Unity/2022.3.62f3 \
  --sdk ~/Android/Sdk \
  --ndk ~/Android/ndk/27.2.12479018 \
  "/path/to/Casualties Unknown"
```

When it finishes, the script prints the path to the APK and waits for a key press.

## Mods

The builder picks up mods from `BepInEx/plugins` inside the game folder and asks
`Build with mods? [Y/n]`. Enter or `y` builds with them, `n` builds without.

To use another folder:

```bash
python3 make_apk.py --mods "/path/to/mods" "/path/to/Casualties Unknown"
```

Gamepad support comes from the Analog Expie mod, file `GamepadSupport.dll`
([Nexus: scavprototype/mods/578](https://www.nexusmods.com/scavprototype/mods/578)). Its
rumble goes to the phone's vibration motor, with or without a controller attached; a
device with no vibration motor stays silent. On a phone without amplitude control it plays
as short pulses with pauses, so the motor does not drone. **Vibration exists only with this
mod**: the game itself never drives the phone's motor on Android, so a build without
`GamepadSupport.dll` does not vibrate at all. The Port Settings list has a **Force vibration
off** switch for muting the mod. Minigames also work with a finger: the paw snaps to the
tap, so keypad digits and shrapnel are picked where you touch.

Tested mods: `GamepadSupport` for the controller, `QoL.Unknown` for inventory and UI, and
`ComfortsUnknown.Performance` for performance. Other BepInEx mods are converted too, with no
guarantee they work.

## The APK

`build/CasualtiesUnknown.apk` installs like any other APK, on Android 8.0+ arm64 phones.

## First launch

The first start takes a minute or two while the game unpacks its data.

Game files live in:

```
/storage/emulated/0/Android/data/com.pavelebanavel.casualtiesunknown.port/files/
```

| File / folder | Contents |
|---------------|----------|
| `save.sv` | your save, copy it before uninstalling |
| `settings.json` | game settings |
| `Lang/`, `custommusic/` | language files and your music |
| `BepInEx/config/` | mod settings, created on first run |
| `padtrace.log` | controller log, written when the pad mod is active |

## Troubleshooting

| Problem | Fix |
|---------|-----|
| `no game folder found` | Put the game in `input/game/` or run `python3 make_apk.py "/path/to/game"` |
| `mods were not found` | DLLs into `input/mods/` or `BepInEx/plugins`, or use `--no-mods` |
| Unity license error | Open Unity Hub, sign in, activate a Personal license |
| `ilspycmd` not found | `dotnet tool install -g ilspycmd --version 11.2.0.10050`, then restart the terminal |
| Build fails after a game update | The port patches exact code, and an update can move it. The build stops with `FAIL fix ...`; open an issue with `logs/build.log` |
| Black screen or crash on start | Check `adb logcat`; send `logs/build.log` if the build succeeded |
| Gamepad does nothing | Make sure `GamepadSupport` is in the build, connect the pad before launch, and check `padtrace.log` |
| Low FPS | In the game settings set the FPS limit to `0` (the panel's maximum rate) or `120`; vsync is off on Android and does nothing. Turn on *Pixelated rendering* and close background apps |

Build logs: `logs/build.log`, `logs/bootstrap.log`, `logs/patch_assets.log`,
`unity/Port/logs/modbuild.log`.

## FAQ

**Other Unity games?** No, the fixes are specific to Casualties: Unknown.

**Share the APK?** No, redistribution of the APK is prohibited under DMCA rules.

**Needs internet?** Only the first build, to fetch Python packages. The game runs offline.

**Multiplayer?** No, Steam features (friends, achievements, multiplayer) are stubbed out.

**Other mods?** They get converted but may not work. Windows-only UI and native calls usually
fail.

**PC saves work?** Usually yes, if you copy the files into the app folder. Back up first.

## How it works

1. `ilspycmd` decompiles `Assembly-CSharp.dll` from your copy
2. `make_game_source.py` applies Android fixes by exact text match
3. `prepare_mods.sh` builds the converter and rewrites the mods: field accessors are baked
   in, the controller path is rewritten for Android, Windows-only pieces are replaced
4. Unity compiles with IL2CPP for arm64 and builds the player
5. The player code is transplanted into a copy of the game data, then zipped, aligned and
   signed

Nothing from the game is stored here: no decompiled code, no assets, no APKs, no converted
mods.

Changing the builder itself? [`ARCHITECTURE.md`](ARCHITECTURE.md) maps what each part owns,
and [`AGENTS.md`](AGENTS.md) lists the rules and the verified commands.

## Credits

- Casualties: Unknown, by Orsoniks / Oro Interactive
- Mods by the QoL.Unknown, ComfortsUnknown.Performance and GamepadSupport authors
- Tools: Unity, BepInEx, Harmony, MonoMod, Mono.Cecil and Newtonsoft.Json. Licences in
  [THIRD_PARTY.md](THIRD_PARTY.md)

## License

Builder code is MIT, see [LICENSE](LICENSE). The licence does not cover the game, its assets
or third-party components (see [THIRD_PARTY.md](THIRD_PARTY.md)).
