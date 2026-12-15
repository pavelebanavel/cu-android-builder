#!/usr/bin/env python3
"""Pack the shareable builder sources into build/cu-android-builder.zip.

The archive contains the scripts and the Unity project, but no game code:
no decompiled sources, no Game.cs, no converted mods, no build output.
"""
import zipfile
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
OUT = ROOT / "build/cu-android-builder.zip"
TOP = "cu-android"

ROOT_FILES = [".gitignore", "README.md", "README.ru.md", "AGENTS.md", "ARCHITECTURE.md",
             "LEGAL.md", "LICENSE", "THIRD_PARTY.md", "make_apk.py"]
TREES = ["scripts", "tools", "unity/Port/Assets", "unity/Port/Packages",
         "unity/Port/ProjectSettings", "input", ".github"]
SKIP_DIRS = {"__pycache__", "bin", "obj", "Library", "Temp", "Logs", "UserSettings",
             ".git"}
SKIP_SUFFIXES = (".pyc", ".pyo", ".log", ".pdb", ".mdb")
SKIP_FILES = {
    "unity/Port/Assets/Game/Game.cs",
    "unity/Port/Assets/Plugins/Mods/portmods.accessors",
}


def wanted(path):
    rel = path.relative_to(ROOT).as_posix()
    if rel in SKIP_FILES:
        return False
    if rel.endswith(SKIP_SUFFIXES):
        return False
    if path.parent == ROOT / "unity/Port/Assets/Plugins/Mods" \
            and path.suffix == ".dll":
        return False
    return True


def files():
    for name in ROOT_FILES:
        p = ROOT / name
        if p.is_file():
            yield p
    for tree in TREES:
        base = ROOT / tree
        if not base.is_dir():
            continue
        for p in sorted(base.rglob("*")):
            if not p.is_file() or not wanted(p):
                continue
            if any(part in SKIP_DIRS for part in p.relative_to(ROOT).parts):
                continue
            yield p


def main():
    OUT.parent.mkdir(parents=True, exist_ok=True)
    items = list(files())
    with zipfile.ZipFile(OUT, "w", zipfile.ZIP_DEFLATED, compresslevel=9) as z:
        for p in items:
            z.write(p, f"{TOP}/{p.relative_to(ROOT).as_posix()}")
    print(f"{OUT} ({OUT.stat().st_size / 1e6:.1f} MB, {len(items)} files)")


if __name__ == "__main__":
    main()
