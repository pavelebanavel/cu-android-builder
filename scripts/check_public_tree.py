#!/usr/bin/env python3
"""Refuse to publish anything that belongs to the game, a mod or a build.

Run from the repository root:

    python3 scripts/check_public_tree.py

Exit code 1 lists every offending path.  The same script runs in CI on every
push, so a stray `git add -f` is caught before it reaches the remote.
"""
import re
import subprocess
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent

REQUIRED = [
    "README.md", "AGENTS.md", "ARCHITECTURE.md",
    "LEGAL.md", "LICENSE", "THIRD_PARTY.md", "make_apk.py",
    "scripts/make_game_source.py", "scripts/build_port.sh",
    "scripts/patch_icons.py", "scripts/icon/skin.png", "scripts/icon/accent.png",
    "scripts/icon/dark-accent.png", "scripts/icon/testicon.png",
]

# Paths that must never appear in the published tree.
FORBIDDEN = [
    (re.compile(r"(^|/)decomp/"), "decompiled game or mod code"),
    (re.compile(r"(^|/)notes/"), "local research notes"),
    (re.compile(r"(^|/)work/"), "build scratch space"),
    (re.compile(r"(^|/)build/"), "build output"),
    (re.compile(r"(^|/)logs/"), "build logs"),
    (re.compile(r"(^|/)Library/"), "Unity generated state"),
    (re.compile(r"(^|/)\.venv/"), "local Python environment"),
    (re.compile(r"(^|/)input/.*\.(dll|apk|aab)$"), "user-supplied game files"),
    (re.compile(r"Assembly-CSharp"), "compiled or decompiled game assembly"),
    (re.compile(r"(^|/)Game\.cs$"), "generated game source"),
    (re.compile(r"decompiled", re.I), "decompiled source"),
    (re.compile(r"\.(apk|aab|apks)$"), "installable build"),
    (re.compile(r"\.(assets|resS|bundle|unity3d)$"), "game asset bundle"),
    (re.compile(r"global-metadata\.dat$"), "IL2CPP metadata"),
    (re.compile(r"(^|/)unity/Port/Assets/Plugins/Mods/.*\.(dll|accessors)$"),
     "converted mod"),
    (re.compile(r"\.(pdb|mdb)$"), "debug symbols"),
]

# The only binaries allowed in the tree: the converter's third-party libraries and the
# JSON library the ported code needs.  Anything else is a game, mod or build binary.
ALLOWED_DLLS = {
    "tools/modconv/lib/0Harmony.dll",
    "tools/modconv/lib/Mono.Cecil.dll",
    "tools/modconv/lib/MonoMod.Backports.dll",
    "tools/modconv/lib/MonoMod.Core.dll",
    "tools/modconv/lib/MonoMod.Iced.dll",
    "tools/modconv/lib/MonoMod.ILHelpers.dll",
    "tools/modconv/lib/MonoMod.RuntimeDetour.dll",
    "tools/modconv/lib/MonoMod.Utils.dll",
    "unity/Port/Assets/Plugins/Newtonsoft.Json.dll",
}


def tracked():
    try:
        out = subprocess.run(["git", "ls-files", "-z"], cwd=ROOT,
                             capture_output=True, check=True).stdout
        files = [p for p in out.decode().split("\0") if p]
        if files:
            return files
    except (OSError, subprocess.CalledProcessError):
        pass
    # Not a git checkout: check what a package would contain.
    skip = {".git", ".venv", "build", "work", "logs", "Library", "Temp", "Obj",
            "obj", "bin", "__pycache__"}
    return sorted(p.relative_to(ROOT).as_posix() for p in ROOT.rglob("*")
                  if p.is_file() and not skip.intersection(p.relative_to(ROOT).parts))


def main():
    problems = []
    for rel in tracked():
        for pattern, why in FORBIDDEN:
            if pattern.search(rel):
                problems.append(f"{rel}: {why}")
                break
        if rel.endswith(".dll") and rel not in ALLOWED_DLLS:
            problems.append(f"{rel}: binary that is not an allowed third-party library")
    for rel in REQUIRED:
        if not (ROOT / rel).is_file():
            problems.append(f"{rel}: required file is missing")

    if problems:
        print("public tree check FAILED:")
        for p in sorted(set(problems)):
            print("  " + p)
        return 1
    print(f"public tree check OK ({len(tracked())} files)")
    return 0


if __name__ == "__main__":
    sys.exit(main())
