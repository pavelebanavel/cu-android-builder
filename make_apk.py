#!/usr/bin/env python3
"""Build the Android APK from your own copy of the game and your mods.

Put the Windows game folder wherever is convenient and run one command:

    python3 make_apk.py                      # game in input/game, game/ or next to this file
    python3 make_apk.py "/path/to/Casualties Unknown"
    python3 make_apk.py --check               # only verify the environment

Mods are taken from input/mods/, mods/, *.dll next to this file, or the game's
BepInEx/plugins -- whichever is found first.  Result: build/CasualtiesUnknown.apk
"""
import argparse
import hashlib
import os
import shutil
import subprocess
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent
UNITY_VERSION = "2022.3.62f3"
ILSPY_VERSION = "11.2.0.10050"
NDK_VERSION = "27.2.12479018"
PY_DEPS = ["UnityPy==1.25.4", "pillow", "astc-encoder-py==0.1.12", "lz4"]
GAME_DATA = "CasualtiesUnknown_Data"
# Folders that belong to the builder, never to a dropped game.
PROJECT_DIRS = {"build", "input", "logs", "scripts", "tools", "unity", "work",
                ".git", ".venv", "__pycache__"}
RUNTIME_SHIMS = {"0Harmony.dll", "BepInEx.dll", "DiscordRPC.dll"}


def die(message):
    sys.exit("ERROR: " + message)


def note(message):
    print("note: " + message)


def run(cmd, env=None, **kw):
    if subprocess.run([str(c) for c in cmd], env=env, cwd=ROOT, **kw).returncode:
        die("command failed: " + " ".join(str(c) for c in cmd))


def first_dir(*candidates):
    for c in candidates:
        if c and Path(c).expanduser().is_dir():
            return Path(c).expanduser().resolve()
    return None


def is_game_dir(path):
    """True for the folder that directly contains CasualtiesUnknown_Data."""
    return (path / GAME_DATA).is_dir()


def one_level_down(path):
    """Game folders sitting directly under path (input/game/<game>/ is common)."""
    try:
        return [c for c in sorted(path.iterdir())
                if c.is_dir() and is_game_dir(c)]
    except OSError:
        return []


def resolve_game(explicit):
    """Return the game folder from an optional user path, or from the defaults."""
    if explicit:
        p = Path(explicit).expanduser()
        if not p.exists():
            die(f"game path does not exist: {p}")
        if p.is_file():
            p = p.parent
        p = p.resolve()
        if p.name == GAME_DATA:
            p = p.parent
        if is_game_dir(p):
            return p
        hits = one_level_down(p)
        if len(hits) == 1:
            return hits[0]
        if len(hits) > 1:
            die("several game folders here, pass the exact one with --game:\n  "
                + "\n  ".join(str(h) for h in hits))
        die(f"{p} is not the game folder: it has no {GAME_DATA}")

    for cand in (ROOT / "input/game", ROOT / "game"):
        if cand.is_dir():
            if is_game_dir(cand):
                return cand
            hits = one_level_down(cand)
            if len(hits) == 1:
                return hits[0]
            if len(hits) > 1:
                die(f"several game folders in {cand}, pass one with --game:\n  "
                    + "\n  ".join(str(h) for h in hits))

    hits = [c for c in sorted(ROOT.iterdir())
            if c.is_dir() and c.name not in PROJECT_DIRS and is_game_dir(c)]
    if len(hits) == 1:
        return hits[0]
    if len(hits) > 1:
        die("several game folders next to this script, pass one with --game:\n  "
            + "\n  ".join(str(h) for h in hits))
    die(
        "no game folder found.\n"
        f"  put the Windows game folder into {ROOT / 'input/game'}/ (it must contain\n"
        f"  {GAME_DATA}), or next to this script, or pass its path:\n"
        f'  python3 make_apk.py "$HOME/Games/Casualties Unknown"\n'
        "  python3 make_apk.py --check     # verify the environment without building")


def dlls_in(folder):
    return sorted(p for p in folder.glob("*.dll")
                  if p.is_file() and p.name not in RUNTIME_SHIMS)


def resolve_mods(game, explicit):
    """Return (mod files, description). The files are staged by stage_mods()."""
    if explicit:
        p = Path(explicit).expanduser()
        if not p.exists():
            die(f"mods path does not exist: {p}")
        if p.is_dir():
            return dlls_in(p), str(p.resolve())
        if p.suffix.lower() == ".dll":
            return [p.resolve()], str(p.parent.resolve())
        die(f"mods path must be a folder or a .dll: {p}")

    for cand in (ROOT / "input/mods", ROOT / "mods", ROOT / "Mods",
                 game / "BepInEx/plugins"):
        if cand.is_dir():
            found = dlls_in(cand)
            if found:
                return found, str(cand.resolve())

    dropped = [p for p in sorted(ROOT.glob("*.dll")) if p.name not in RUNTIME_SHIMS]
    if dropped:
        return dropped, str(ROOT)
    return [], ""


def stage_mods(files):
    """prepare_mods.sh reads a folder; give it exactly these DLLs."""
    if not files:
        empty = ROOT / "work/no-mods"
        empty.mkdir(parents=True, exist_ok=True)
        for old in empty.iterdir():
            if old.is_file() or old.is_symlink():
                old.unlink()
        return empty
    stage = ROOT / "work/mods-src"
    stage.mkdir(parents=True, exist_ok=True)
    for old in stage.iterdir():
        if old.is_file() or old.is_symlink():
            old.unlink()
    for src in files:
        if src.resolve().parent == stage.resolve():
            continue
        (stage / src.name).symlink_to(src.resolve())
    return stage


def setup_ndk(unity, ndk):
    """Unity 2022.3 insists on NDK r23b; a newer NDK works when presented as that."""
    target = unity / "Editor/PlaybackEngines/AndroidPlayer/NDK"
    if (target / "toolchains").exists():
        return
    if not ndk:
        die(f"Android NDK {NDK_VERSION} not found; pass --ndk")
    target.mkdir(parents=True, exist_ok=True)
    for entry in ndk.iterdir():
        if entry.is_dir() and not (target / entry.name).exists():
            (target / entry.name).symlink_to(entry)
    (target / "source.properties").write_text(
        "Pkg.Desc = Android NDK\nPkg.Revision = 23.1.7779620\n")


def locate_tools(a):
    """Find Unity, SDK, NDK and helpers; return (paths, problems, notes)."""
    home = Path.home()
    unity = first_dir(a.unity, os.environ.get("PORT_UNITY"),
                      ROOT / "unity" / UNITY_VERSION,
                      home / "Unity/Hub/Editor" / UNITY_VERSION)
    sdk = first_dir(a.sdk, os.environ.get("PORT_SDK"),
                    ROOT / "work/sdk", home / "Android/Sdk")
    ndk = first_dir(a.ndk, os.environ.get("ANDROID_NDK_ROOT"),
                    home / "Android/ndk" / NDK_VERSION,
                    home / "Android/Sdk/ndk" / NDK_VERSION)
    ilspy = shutil.which("ilspycmd") or str(home / ".dotnet/tools/ilspycmd")

    problems, notes = [], []
    if not unity or not (unity / "Editor/Unity").is_file():
        problems.append(f"Unity {UNITY_VERSION} (Linux editor + Android IL2CPP support): --unity")
    elif not (unity / "Editor/PlaybackEngines/AndroidPlayer").is_dir() \
            and not (unity / "Editor/Data/PlaybackEngines/AndroidPlayer").is_dir():
        problems.append("the Unity editor has no Android Build Support module")

    if not sdk or not (sdk / "build-tools").is_dir():
        problems.append("Android SDK with build-tools and platform 33+: --sdk")

    unity_ndk = unity and (unity / "Editor/PlaybackEngines/AndroidPlayer/NDK/toolchains").exists()
    if not ndk and not unity_ndk:
        problems.append(f"Android NDK {NDK_VERSION}: --ndk")

    dotnet = shutil.which("dotnet")
    if not dotnet:
        problems.append(".NET SDK 10 (dotnet)")
    else:
        try:
            version = subprocess.run([dotnet, "--version"], capture_output=True,
                                     text=True, timeout=20).stdout.strip()
            if int(version.split(".")[0]) < 10:
                problems.append(f".NET SDK 10 (found {version})")
        except (OSError, ValueError, subprocess.SubprocessError):
            problems.append(".NET SDK 10 (dotnet --version failed)")

    if not Path(ilspy).is_file():
        problems.append(f"ilspycmd: dotnet tool install -g ilspycmd --version {ILSPY_VERSION}")

    python = ROOT / ".venv/bin/python3"
    if python.exists():
        probe = subprocess.run([python, "-c", "import UnityPy, PIL, astc_encoder, lz4"],
                               capture_output=True)
        if probe.returncode == 0:
            notes.append(f"python packages: ready ({python})")
        else:
            notes.append("python packages: will be installed on the first build")
    else:
        notes.append("python packages: will be installed on the first build (needs internet)")

    free_gb = shutil.disk_usage(ROOT).free / 1e9
    if free_gb < 20:
        problems.append(f"at least 20 GB free space (found {free_gb:.1f} GB)")
    else:
        notes.append(f"free space: {free_gb:.0f} GB")

    return {"unity": unity, "sdk": sdk, "ndk": ndk, "ilspy": ilspy,
            "dotnet": dotnet, "free_gb": free_gb}, problems, notes


def python_env():
    venv = ROOT / ".venv"
    python = venv / "bin/python3"
    probe = [python, "-c", "import UnityPy, PIL, astc_encoder, lz4"]
    if python.exists() and subprocess.run(probe, capture_output=True).returncode == 0:
        return venv / "bin"
    print("--- python packages")
    run([sys.executable, "-m", "venv", venv])
    run([python, "-m", "pip", "install", "-q", *PY_DEPS])
    return venv / "bin"


def ask_yes_no(prompt, default=True):
    """Ask on a terminal; piped runs take the default without waiting."""
    if not sys.stdin.isatty():
        return default
    suffix = " [Y/n]: " if default else " [y/N]: "
    while True:
        try:
            answer = input(prompt + suffix).strip().lower()
        except EOFError:
            return default
        if not answer:
            return default
        if answer in ("y", "yes", "1"):
            return True
        if answer in ("n", "no", "0"):
            return False
        print("  answer y or n")


def wait_for_key():
    """Keep the terminal open after the build so the path stays visible."""
    if not sys.stdin.isatty():
        return
    print("\nPress any key to exit...", flush=True)
    try:
        import termios
        import tty
        fd = sys.stdin.fileno()
        old = termios.tcgetattr(fd)
        try:
            tty.setraw(fd)
            sys.stdin.read(1)
        finally:
            termios.tcsetattr(fd, termios.TCSADRAIN, old)
    except (ImportError, OSError):
        try:
            input()
        except EOFError:
            pass
    print()


def choose_mods(a, game):
    """Resolve mods, asking the user when the choice was not made on the command line."""
    if a.mods:
        files, source = resolve_mods(game, a.mods)
        if not files:
            die(f"no .dll files in {a.mods}")
        return files, source
    if a.no_mods:
        return [], ""

    files, source = resolve_mods(game, None)
    if a.check or not sys.stdin.isatty():
        return files, source

    print(f"\nGame: {game}")
    if files:
        print(f"Mods ({len(files)}): " + ", ".join(p.name for p in files))
        print("  folder:", source)
    else:
        print("No mods found (input/mods, mods/, *.dll next to the script, BepInEx/plugins).")
    if not ask_yes_no("Build with mods?"):
        return [], ""
    if not files:
        print("No mods found - exiting.")
        sys.exit(0)
    return files, source


def main():
    sys.stdout.reconfigure(line_buffering=True)
    ap = argparse.ArgumentParser(
        description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("game_pos", nargs="?", metavar="GAME",
                    help="game folder (same as --game)")
    ap.add_argument("--game", help="game folder (default: input/game, game/ or next to this file)")
    ap.add_argument("--mods", help="folder with mod DLLs, or one .dll")
    ap.add_argument("--no-mods", action="store_true", help="build the base game, no mods")
    ap.add_argument("--bepinex-core", help="default: <game>/BepInEx/core")
    ap.add_argument("--unity", help=f"folder containing Editor/Unity ({UNITY_VERSION})")
    ap.add_argument("--sdk", help="Android SDK")
    ap.add_argument("--ndk", help="Android NDK " + NDK_VERSION)
    ap.add_argument("--out", default="build/CasualtiesUnknown.apk")
    ap.add_argument("--install", action="store_true", help="install with adb")
    ap.add_argument("--check", action="store_true",
                    help="check the environment and the detected paths, then stop")
    a = ap.parse_args()
    home = Path.home()

    if a.game and a.game_pos:
        die("game folder given twice:\n"
            f"  positional: {a.game_pos}\n"
            f"  --game:     {a.game}\n"
            "  if a path contains spaces, quote it: --mods \"/path/with space/plugins\"")

    game = resolve_game(a.game or a.game_pos)
    assembly = game / GAME_DATA / "Managed/Assembly-CSharp.dll"
    if not assembly.is_file():
        die(f"{assembly} not found: this is not a complete Mono build of the game")

    core = first_dir(a.bepinex_core, game / "BepInEx/core", ROOT / "input/bepinex-core")
    tools, problems, notes = locate_tools(a)

    if a.check:
        mod_files, mods_from = choose_mods(a, game)
    else:
        if problems:
            die("missing requirements:\n  - " + "\n  - ".join(problems))
        mod_files, mods_from = choose_mods(a, game)

    print("game:", game)
    print("mods:", ", ".join(m.name for m in mod_files) or "none (base game only)")
    if mods_from:
        print("mods from:", mods_from)
    print("bepinex core:", core or "not found (the bundled shim is used)")

    if a.check:
        print("unity:", tools["unity"] or "not found")
        print("sdk:", tools["sdk"] or "not found")
        print("ndk:", tools["ndk"] or "bundled with Unity")
        print("dotnet:", tools["dotnet"] or "not found")
        print("ilspycmd:", tools["ilspy"])
        for line in notes:
            print(line)
        if problems:
            print("\nmissing requirements:\n  - " + "\n  - ".join(problems))
            sys.exit(1)
        print("\nready to build: python3 make_apk.py")
        return

    setup_ndk(tools["unity"], tools["ndk"])

    env = dict(os.environ)
    env["PATH"] = f"{python_env()}{os.pathsep}{env['PATH']}"
    env["DOTNET_ROLL_FORWARD"] = "Major"
    work = ROOT / "work/auto"
    logs = ROOT / "logs"
    work.mkdir(parents=True, exist_ok=True)
    logs.mkdir(exist_ok=True)

    print("--- decompiling the game")
    decompiled = work / "Assembly-CSharp.decompiled.cs"
    with open(decompiled, "wb") as out:
        run([tools["ilspy"], assembly], env, stdout=out)
    env["PORT_GAME_DECOMPILED"] = str(decompiled)
    print("--- generating game sources")
    run(["python3", "scripts/make_game_source.py"], env, stdout=subprocess.DEVNULL)

    keystore = home / ".android/debug.keystore"
    if not keystore.exists():
        keytool = tools["unity"] / "Editor/PlaybackEngines/AndroidPlayer/OpenJDK/bin/keytool"
        keystore.parent.mkdir(exist_ok=True)
        run([keytool, "-genkeypair", "-keystore", keystore, "-storepass", "android",
             "-keypass", "android", "-alias", "androiddebugkey", "-keyalg", "RSA",
             "-validity", "10000", "-dname", "CN=Android Debug,O=Android,C=US"], env)

    modsdir = ROOT / "unity/Port/Assets/Plugins/Mods"
    reference = ROOT / "unity/Port/Library/ScriptAssemblies/Assembly-CSharp.dll"
    if not reference.exists():
        print("--- first compile of the project (takes a while)")
        for old in modsdir.glob("*.dll"):
            old.unlink()
        boot = {k: v for k, v in env.items() if k != "PORT_MODS"}
        boot["ANDROID_SDK_ROOT"] = str(tools["sdk"])
        subprocess.run([str(tools["unity"] / "Editor/Unity"), "-quit", "-batchmode",
                        "-nographics", "-projectPath", str(ROOT / "unity/Port"),
                        "-buildTarget", "Android",
                        "-logFile", str(logs / "bootstrap.log")], env=boot)
        if not reference.exists():
            die("Unity could not compile the project; see logs/bootstrap.log "
                "(is the Unity license activated?)")

    mods_src = stage_mods(mod_files)
    no_core = ROOT / "work/no-bepinex-core"
    no_core.mkdir(parents=True, exist_ok=True)
    env.update({
        "PORT_UNITY": str(tools["unity"]), "PORT_SDK": str(tools["sdk"]),
        "PORT_KEEP_PREFS": "1",
        "PORT_MODS_SRC": str(mods_src),
        "PORT_BEPINEX_CORE": str(core or no_core),
        "PORT_GAME_DATA": str(game / GAME_DATA),
        "PORT_STAGE": str(work / "stage"),
    })
    if tools["ndk"]:
        env["ANDROID_NDK_ROOT"] = str(tools["ndk"])
    out = Path(a.out).resolve()
    run(["bash", "scripts/build_port.sh", "--out", out,
         *(["--install"] if a.install else [])], env)
    digest = hashlib.sha256()
    with open(out, "rb") as f:
        for block in iter(lambda: f.read(1 << 20), b""):
            digest.update(block)
    print(f"\nDONE: {out} ({out.stat().st_size / 1e6:.0f} MB)\nsha256: {digest.hexdigest()}")
    print(f"APK: {out}")
    wait_for_key()


if __name__ == "__main__":
    main()
