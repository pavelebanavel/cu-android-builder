#!/usr/bin/env python3
"""Extract the original D3D11 shader blobs (DXBC) out of the game's Shader assets.

    python3 scripts/dump_shader_blobs.py [--out work/dxbc] [--only NAME]

Why: the shipped shaders are `platforms: [4]` (D3D11) only, so on GLES3 they render as
nothing. The 28 `Shader Graphs/*` are the screen/body effects, and their look is the
game's health feedback. Rather than re-inventing them, the original bytecode is pulled
out and translated mechanically:

    DXBC -> SPIR-V (vkd3d-shader) -> HLSL (spirv-cross) -> a .shader in unity/Port

Layout of a shader program, established by reading a decompressed blob (ScreenPass):

    u32 count                      number of chunks
    u32 headerSize                 = 4 + 12 * count
    count x { u32 offset, u32 size, u32 zero }   contiguous, in order
    chunk 0..:  Unity metadata chunks, magic 0x0c0a75ba
    last stageCounts[j] chunks: one per shader stage, each a 70-byte header followed by
    a complete DXBC container ("DXBC", 16-byte checksum, 1, total size, chunk table)

The blob itself is LZ4-compressed per program (compressedLengths/decompressedLengths),
and UnityPy carries the same fields the asset does.
"""
import argparse
import os
import struct
import sys

import UnityPy
from UnityPy.helpers import CompressionHelper

DATA = "/home/pavelebanavel/Games/Casualties Unknown/CasualtiesUnknown_Data"
ASSET_FILES = ("globalgamemanagers.assets", "resources.assets",
               "sharedassets0.assets", "sharedassets1.assets")
PLATFORM_D3D11 = 4
STAGE_NAMES = {0: "frag", 1: "vert", 2: "geom", 3: "hull", 4: "dom", 5: "comp"}


def die(msg):
    print("FATAL: " + msg, file=sys.stderr)
    raise SystemExit(1)


def u32(buf, off):
    return struct.unpack_from("<I", buf, off)[0]


def dxbc_stage(dxbc):
    """Program type from the shader bytecode chunk.

    Unity strips the RDEF (reflection) chunk from shipped shaders, so names are gone, but
    ISGN/OSGN/SHDR stay. The SHDR chunk starts with a DWORD whose high half is the program
    type (0 pixel, 1 vertex, 2 geometry, 3 hull, 4 domain, 5 compute) and whose low half is
    the shader model. Stage position in the blob is NOT reliable: Unity deduplicates
    identical stages across passes, so the order says nothing about which is which.
    """
    count = u32(dxbc, 28)
    for i in range(count):
        off = u32(dxbc, 32 + 4 * i)
        tag = dxbc[off:off + 4]
        if tag in (b"SHDR", b"SHEX"):
            token = u32(dxbc, off + 8)
            return (token >> 16) & 0xFFFF
    die("DXBC without SHDR/SHEX chunk")


def split_chunks(prog):
    """Return [(offset, size)] of the chunks in one decompressed program."""
    count = u32(prog, 0)
    header = u32(prog, 4)
    if header != 4 + 12 * count:
        die(f"unexpected chunk header {header} for count {count}")
    chunks = []
    for i in range(count):
        off, size, _ = struct.unpack_from("<3I", prog, 4 + 12 * i)
        if off + size > len(prog):
            die(f"chunk {i} {off}+{size} overruns program of {len(prog)} bytes")
        chunks.append((off, size))
    return chunks


def stage_dxbc(prog, chunk):
    """The DXBC container inside a stage chunk."""
    off, size = chunk
    body = prog[off:off + size]
    magic = body.find(b"DXBC")
    if magic < 0:
        die(f"no DXBC in stage chunk at {off} ({size} bytes)")
    total = u32(body, magic + 24)
    if magic + total > len(body):
        die(f"DXBC at {off + magic} claims {total} bytes, chunk holds {len(body) - magic}")
    return body[magic:magic + total]


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--out", default="work/dxbc")
    ap.add_argument("--only", default="", help="substring of the shader name")
    a = ap.parse_args()

    os.makedirs(a.out, exist_ok=True)
    total_shaders = total_progs = total_blobs = 0
    seen = set()
    for f in ASSET_FILES:
        env = UnityPy.load(os.path.join(DATA, f))
        for obj in env.objects:
            if obj.type.name != "Shader":
                continue
            t = obj.read_typetree()
            name = (t.get("m_ParsedForm") or {}).get("m_Name") or ""
            if not name or (a.only and a.only.lower() not in name.lower()):
                continue
            if name in seen:
                continue
            seen.add(name)
            platforms = t.get("platforms") or []
            if PLATFORM_D3D11 not in platforms:
                print(f"  skip {name}: no D3D11 program ({platforms})")
                continue
            pi = platforms.index(PLATFORM_D3D11)
            offsets = t["offsets"][pi]
            clens = t["compressedLengths"][pi]
            dlens = t["decompressedLengths"][pi]
            blob = bytes(t["compressedBlob"])
            safe = "".join(c if c.isalnum() or c in "-_" else "_" for c in name)
            total_shaders += 1
            for j in range(len(offsets)):
                if clens[j] == 0 or dlens[j] < 8:
                    continue  # an empty slot (a platform/pass with no program of its own)
                prog = CompressionHelper.decompress_lz4(
                    blob[offsets[j]:offsets[j] + clens[j]], dlens[j])
                chunks = split_chunks(prog)
                seen_stage = {}
                for chunk in chunks:
                    off, size = chunk
                    if prog.find(b"DXBC", off, off + min(size, 128)) < 0:
                        continue  # a Unity metadata chunk (constant buffers, parameter blob)
                    dxbc = stage_dxbc(prog, chunk)
                    stage = STAGE_NAMES.get(dxbc_stage(dxbc), "stage")
                    seen_stage[stage] = seen_stage.get(stage, 0) + 1
                    out = os.path.join(a.out, f"{safe}.p{j}.{stage}{seen_stage[stage]}.dxbc")
                    with open(out, "wb") as fh:
                        fh.write(dxbc)
                    total_blobs += 1
                total_progs += 1
    print(f"shaders: {total_shaders}, programs: {total_progs}, DXBC blobs: {total_blobs} -> {a.out}")


if __name__ == "__main__":
    main()
