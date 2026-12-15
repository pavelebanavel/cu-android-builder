#!/usr/bin/env python3
"""Asset surgery on the staged game data: shader programs, texture formats, player settings.

    python3 scripts/patch_assets.py work/stage build/donor.apk

Three jobs, each with a count that has to be non-zero or the port is silently broken:

1. shaders — the game ships D3D11 programs only (`platforms: [4]`). Every shader the
   donor also has gets its GLES3 program fields copied in (`platforms: [9]`): the 40
   stock ones from the real URP package, the 28 `Shader Graphs/*` from the generated
   stand-ins (scripts/gen_fallback_shaders.py). A run that transplants 0 must fail.

2. textures — BC7/DXT cannot be sampled by GLES3. The 44 compressed textures (76 MB on
   disk, the 1920x1080 art) are decoded and re-encoded as ASTC 4x4. Not RGBA32: that
   costs 4 bytes/texel and grew sharedassets0.assets from 127 MB to 365 MB, which is
   what starved the 3 GB test phone. ASTC 4x4 is 1 byte/texel — the same budget the
   Windows build spends on BC7 — and the device advertises
   GL_KHR_texture_compression_astc_ldr.

3. player settings — orientation, MT rendering, vsync. These live in the data, not in
   the manifest, and a wrong value is a cadence or layout bug, not a crash.
"""
import argparse
import hashlib
import os
import shutil
import struct
import subprocess
import sys
import tempfile
import zipfile

from PIL import Image
import UnityPy
from UnityPy.enums import TextureFormat

SHADER_PROGRAM_FIELDS = (
    "platforms", "offsets", "compressedLengths", "decompressedLengths",
    "compressedBlob", "stageCounts",
)

# formats GLES3 can sample; everything else gets decoded and re-encoded as ASTC 4x4
GLES3_SAFE = {TextureFormat.Alpha8, TextureFormat.RGB24, TextureFormat.RGBA32,
              TextureFormat.ARGB32, TextureFormat.RGBA4444, TextureFormat.RGB565,
              TextureFormat.R8, TextureFormat.RGBAHalf,
              TextureFormat.ASTC_RGBA_4x4, TextureFormat.ASTC_RGB_4x4,
              TextureFormat.ASTC_RGBA_6x6, TextureFormat.ASTC_RGB_6x6}

# ASTC 4x4: 1 byte per texel, which is exactly what BC7 costs, so a texture that fit in
# the Windows build fits here too. 6x6 would be 0.44 B/texel but visibly softens the
# painted 1920x1080 art, and the saving (~34 MB) is not what decides whether the phone
# survives.
ASTC_BLOCK = 4
ASTC_FORMAT = TextureFormat.ASTC_RGBA_4x4
ASTC_QUALITY = "THOROUGH"  # ~9 Mpix/s on 8 threads: the whole set takes seconds


def die(msg):
    print("FATAL: " + msg, file=sys.stderr)
    raise SystemExit(1)


def asset_files(data_dir):
    for f in sorted(os.listdir(data_dir)):
        p = os.path.join(data_dir, f)
        if f.endswith(".assets") or f in ("level0", "level1", "globalgamemanagers"):
            if os.path.isfile(p):
                yield p


def save_env(env, path):
    """Write a modified SerializedFile back.

    UnityPy reads object bodies lazily from the file it opened, so saving in place
    truncates the source before the untouched objects are read back — the file comes out
    at a few tens of KB with every object empty. Save to a temp dir, then move it over.
    """
    tmp = tempfile.mkdtemp(prefix="save-")
    env.save(pack="none", out_path=tmp)
    base = os.path.basename(path)
    produced = os.path.join(tmp, base)
    if not os.path.exists(produced):
        die(f"save produced nothing for {base}")
    shutil.move(produced, path)


def donor_shader_trees(apk):
    """Read the donor's shader objects out of its globalgamemanagers.assets."""
    tmp = tempfile.mkdtemp(prefix="donor-shaders-")
    with zipfile.ZipFile(apk) as z:
        parts = [n for n in z.namelist()
                 if n.startswith("assets/bin/Data/globalgamemanagers.assets")]
        if not parts:
            die("donor APK has no globalgamemanagers.assets")
        base = "assets/bin/Data/globalgamemanagers.assets"
        merged = os.path.join(tmp, "ggm.assets")
        with open(merged, "wb") as out:
            # Unity 2022 splits files over 1 MB into .splitN parts, base name first
            for name in sorted(parts, key=lambda n: (len(n), n)):
                out.write(z.read(name))
    env = UnityPy.load(merged)
    trees = {}
    for obj in env.objects:
        if obj.type.name != "Shader":
            continue
        t = obj.read_typetree()
        name = (t.get("m_ParsedForm") or {}).get("m_Name") or ""
        if name:
            trees[name] = t
    return trees


def _props(parsed_form):
    """Property (name, type) pairs — the contract a material relies on."""
    pi = (parsed_form or {}).get("m_PropInfo") or {}
    return [(p.get("m_Name"), p.get("m_Type")) for p in (pi.get("m_Props") or [])]


# Unity injects these into every shader at import (lightmap globals) and URP's
# full-screen pass injects _BlitTexture. They are never authored and never set by a
# material, so a stand-in lacking them has lost nothing a material could carry.
ENGINE_PROPS = {"unity_Lightmaps", "unity_LightmapsInd", "unity_ShadowMasks", "_BlitTexture"}


def transplant_shaders(data_dir, donor):
    total, unchanged, skipped, mismatched, repassed = 0, 0, [], [], []
    for path in asset_files(data_dir):
        env = UnityPy.load(path)
        changed = 0
        for obj in env.objects:
            if obj.type.name != "Shader":
                continue
            t = obj.read_typetree()
            pf = t.get("m_ParsedForm") or {}
            name = pf.get("m_Name") or ""
            d = donor.get(name)
            if d is None:
                if name:
                    skipped.append(name)
                continue
            # The blob and the parsed form must come from the *same* shader. Each pass in
            # the parsed form carries m_Platforms, the list of platforms that pass has a
            # program for, and Unity's subshader selection reads it: a pass that says
            # D3D11 while the blob only holds GLES3 programs makes Unity reject the whole
            # shader with "none of subshaders/fallbacks are suitable" and render it as
            # magenta — which is exactly what happened when only the blob was swapped
            # (every one of the 68 shaders, TMP text included, came out magenta).
            g_subs = [len(s.get("m_Passes") or []) for s in (pf.get("m_SubShaders") or [])]
            d_pf = d.get("m_ParsedForm") or {}
            d_subs = [len(s.get("m_Passes") or []) for s in (d_pf.get("m_SubShaders") or [])]
            # Taking the donor's parsed form moves the material-visible property set to
            # the donor's, so every property the game's shader declares has to exist in
            # the donor — otherwise a material property silently falls back to its
            # default. For stock shaders the two lists are identical; for the generated
            # stand-ins they were built to match.
            lost = [p for p in _props(pf)
                    if p[0] not in ENGINE_PROPS and p not in set(_props(d_pf))]
            if lost:
                mismatched.append((name, g_subs, d_subs, f"loses {lost[:3]}"))
                continue
            # A cached stage is re-synced on every dev build (see build_port.sh). Do not
            # rewrite a file whose shader already matches the donor: UnityPy saves the
            # whole serialized file, and doing that for all 68 shaders on every build
            # churns hundreds of megabytes for nothing.
            if t.get("m_ParsedForm") == d_pf and all(
                    t.get(k) == d.get(k) for k in SHADER_PROGRAM_FIELDS):
                unchanged += 1
                continue
            t["m_ParsedForm"] = d_pf
            for k in SHADER_PROGRAM_FIELDS:
                t[k] = d[k]
            obj.save_typetree(t)
            changed += 1
            total += 1
            if g_subs != d_subs:
                # A stock shader can gain a pass between the game's Unity build and ours
                # (Unlit grew a GBuffer pass in URP 14), and the generated stand-ins have
                # a single pass where the game's ShaderGraph has three. The blob is one
                # compressed stream per platform whose layout *is* the parsed form, so a
                # pass cannot be cut out of it.
                repassed.append((name, g_subs, d_subs))
        if changed:
            save_env(env, path)
            print(f"  {os.path.basename(path)}: {changed} shaders transplanted")
    print(f"shaders: {total} transplanted, {unchanged} already current, "
          f"{len(skipped)} without a donor (custom graphs), "
          f"{len(mismatched)} layout mismatches")
    for name, g, d in repassed:
        print(f"  took donor parsed form for {name}: game passes {g} vs donor {d} (same properties)")
    if mismatched:
        for row in mismatched:
            print(f"  mismatch {row[0]}: game passes {row[1]} vs donor {row[2]}"
                  + (f" — {row[3]}" if len(row) > 3 else ""))
    if skipped:
        print("  no donor:", ", ".join(sorted(set(skipped))[:6]),
              "..." if len(set(skipped)) > 6 else "")
    if total == 0 and unchanged == 0:
        die("transplanted 0 shaders — the donor and the game share no shader names")
    return total


def astc_encoder(threads):
    """One shared astcenc context; building it per texture throws away the CPU detection."""
    import astc_encoder as astc

    preset = getattr(astc.ASTCQualityPreset, ASTC_QUALITY)
    cfg = astc.ASTCConfig(astc.ASTCProfile.LDR, ASTC_BLOCK, ASTC_BLOCK, 1, preset)
    return astc, astc.ASTCContext(cfg, threads=threads), astc.ASTCSwizzle.from_str("RGBA")


def encode_astc(img, enc, cache):
    """RGBA pixels -> ASTC blocks, memoised by pixel content.

    The cache matters because re-running the port re-encodes the same art every time, and
    an ASTC encode is not free; keying on the pixels also means a texture that only moved
    between data files is not encoded twice.
    """
    astc, ctx, swizzle = enc
    img = img.convert("RGBA")
    w, h = img.size
    raw = img.tobytes()
    key = hashlib.sha1(f"{w}x{h}x{ASTC_BLOCK}".encode() + raw).hexdigest()
    path = os.path.join(cache, key + ".astc")
    try:
        with open(path, "rb") as f:
            return f.read()
    except FileNotFoundError:
        pass
    data = ctx.compress(astc.ASTCImage(astc.ASTCType.U8, w, h, 1, raw), swizzle)
    tmp = path + ".tmp"
    with open(tmp, "wb") as f:
        f.write(data)
    os.replace(tmp, path)
    return data


def fix_textures(data_dir):
    converted, failed, seen = 0, [], 0
    cache = os.path.join(os.path.dirname(os.path.dirname(os.path.abspath(__file__))),
                         "work", "astc-cache")
    os.makedirs(cache, exist_ok=True)
    enc = astc_encoder(min(8, os.cpu_count() or 1))
    for path in asset_files(data_dir):
        env = UnityPy.load(path)
        changed = 0
        grew = 0
        for obj in env.objects:
            if obj.type.name != "Texture2D":
                continue
            try:
                d = obj.read()
            except Exception as e:
                failed.append((f"path_id {obj.path_id}", f"read: {e}"))
                continue
            fmt = d.m_TextureFormat
            if fmt in GLES3_SAFE:
                continue
            seen += 1
            try:
                # UnityPy decodes D3D BC7 data in top-down order, while GLES samples
                # ASTC rows from the opposite origin. Reverse rows during conversion so
                # the Android GPU displays the authored orientation.
                img = d.image.transpose(Image.Transpose.FLIP_TOP_BOTTOM)
                if img is None:
                    failed.append((d.m_Name, str(fmt)))
                    continue
                before = d.m_CompleteImageSize
                data = encode_astc(img, enc, cache)
                # Bypass UnityPy's set_image: it has no ASTC writer, and we already own the
                # blocks. Dropping m_StreamData is what makes the pixels travel with the
                # serialized file instead of pointing at a .resource stream we no longer
                # fill in.
                d.image_data = data
                d.m_CompleteImageSize = len(data)
                d.m_TextureFormat = ASTC_FORMAT
                d.m_MipCount = 1
                if getattr(d, "m_MipMap", None) is not None:
                    d.m_MipMap = False
                if d.m_StreamData is not None:
                    d.m_StreamData.path = ""
                    d.m_StreamData.offset = 0
                    d.m_StreamData.size = 0
                d.save()
                changed += 1
                converted += 1
                grew += len(data) - before
            except Exception as e:  # keep going: one bad texture must not stop the port
                failed.append((d.m_Name, f"{fmt}: {e}"))
        if changed:
            save_env(env, path)
            print(f"  {os.path.basename(path)}: {changed} textures -> ASTC {ASTC_BLOCK}x{ASTC_BLOCK}"
                  f" ({grew / 1048576:+.1f} MB)")
    print(f"textures: {seen} not GLES3-safe, {converted} converted to ASTC, {len(failed)} failed")
    for name, why in failed[:8]:
        print(f"  failed {name}: {why}")
    return converted, seen


def patch_audio(data_dir):
    """Keep Vorbis compressed in memory instead of decoding every clip to 16-bit PCM.

    The sound library is 656 clips; 591 of them are `DecompressOnLoad`, 67 MB of Vorbis
    that becomes roughly 380 MB of PCM the moment the game loads them — and it loads the
    whole library while the main menu comes up. On a desktop nobody notices; on the 3 GB
    test phone it is the difference between 1.5 GB and 0.9 GB at the title screen.
    `CompressedInMemory` keeps the 67 MB and decodes per play, which the SD665 can afford.
    """
    changed = 0
    for path in asset_files(data_dir):
        env = UnityPy.load(path)
        n = 0
        for obj in env.objects:
            if obj.type.name != "AudioClip":
                continue
            t = obj.read_typetree()
            if t.get("m_LoadType") == 0:  # DecompressOnLoad
                t["m_LoadType"] = 1  # CompressedInMemory
                obj.save_typetree(t)
                n += 1
        if n:
            save_env(env, path)
            print(f"  {os.path.basename(path)}: {n} clips -> CompressedInMemory")
            changed += n
    print(f"audio: {changed} clips kept compressed in memory")
    return changed


def _monoscript_names(env):
    """pathID -> class name, for resolving a MonoBehaviour's m_Script."""
    names = {}
    for obj in env.objects:
        if obj.type.name != "MonoScript":
            continue
        try:
            names[obj.path_id] = obj.read().m_ClassName
        except Exception:
            pass
    return names


def _monobehaviours(env):
    """(pathID, m_Script pathID, raw body) for every MonoBehaviour in a serialized file."""
    out = []
    for obj in env.objects:
        if obj.type.name != "MonoBehaviour":
            continue
        raw = obj.get_raw_data()
        file_id, script = struct.unpack_from("<iq", raw, 16)
        out.append((obj.path_id, script, raw, obj.byte_start))
    return out


def donor_urp_settings(apk):
    """The donor's UniversalRenderPipelineGlobalSettings body, from its own APK build.

    The body is authoritative for how our URP 14.0.12 runtime reads this class, because
    the donor player was built from the same package as this project.
    """
    tmp = tempfile.mkdtemp(prefix="donor-urp-")
    with zipfile.ZipFile(apk) as z:
        parts = sorted((n for n in z.namelist()
                        if n.startswith("assets/bin/Data/globalgamemanagers.assets")),
                       key=lambda n: (len(n), n))
        if not parts:
            die("donor APK has no globalgamemanagers.assets")
        merged = os.path.join(tmp, "ggm.assets")
        with open(merged, "wb") as out:
            for name in parts:
                out.write(z.read(name))
    env = UnityPy.load(merged)
    names = _monoscript_names(env)
    for _pid, script, raw, _off in _monobehaviours(env):
        if names.get(script) == "UniversalRenderPipelineGlobalSettings":
            return raw
    die("donor APK has no UniversalRenderPipelineGlobalSettings")


def fix_urp_global_settings(data_dir, apk):
    """Replace the game's URP global-settings body with the donor's layout.

    This one asset is what made the whole port die on a 3 GB phone: RSS ran from 133 MB to
    1.6 GB in two seconds and the process was killed right after "Product Name", before the
    graphics device existed. Dropping the object alone makes the build boot, so the crash
    is in reading it, not in anything it points at.

    The reason is a serialization-layout drift. The game's body has two int fields fewer
    before `renderingLayerNames` than our URP 14.0.12 expects, and two more after it:

        game   28: "UniversalRenderPipelineGlobalSettings"  72: 3, 1, 7 "Default"  ...  0,1
        donor  28: "UniversalRenderPipelineGlobalSettings"  72: 0, 1, 3, 1, 7 "Default" ...

    Both files claim URP 14.0.12, so this is a stale asset layout rather than a package
    mismatch — and a type-tree-less player has no way to notice: it reads the array length
    from the wrong offset, gets a huge number and allocates until the phone kills it.

    The donor's body is the reference, since the donor player is built from the same
    package this port compiles against. Only the m_Script pointer is rewritten, so the
    object keeps pointing at the game's own MonoScript. Both bodies are 160 bytes, so the
    file is patched in place and no re-serialization (which could reorder anything else)
    happens.
    """
    path = os.path.join(data_dir, "globalgamemanagers.assets")
    env = UnityPy.load(path)
    names = _monoscript_names(env)
    target = None
    for pid, script, raw, off in _monobehaviours(env):
        if names.get(script) == "UniversalRenderPipelineGlobalSettings":
            target = (pid, raw, off)
            break
    if target is None:
        print("urp global settings: object not found, nothing to do")
        return
    pid, game_raw, offset = target
    donor_raw = donor_urp_settings(apk)
    if len(donor_raw) != len(game_raw):
        die(f"URP global settings: donor body {len(donor_raw)} B, game body "
            f"{len(game_raw)} B — cannot patch in place")
    script_pptr = struct.pack("<iq", *struct.unpack_from("<iq", game_raw, 16))
    patched = bytearray(donor_raw)
    patched[16:28] = script_pptr
    patched = bytes(patched)
    if patched == game_raw:
        print(f"urp global settings: object {pid} already in the donor layout")
        return
    with open(path, "r+b") as fh:
        fh.seek(offset)
        fh.write(patched)
    print(f"urp global settings: object {pid} body replaced with the donor layout "
          f"({len(patched)} B, m_Script kept)")


def patch_player_settings(data_dir):
    path = os.path.join(data_dir, "globalgamemanagers")
    env = UnityPy.load(path)
    notes = []
    for obj in env.objects:
        if obj.type.name == "PlayerSettings":
            t = obj.read_typetree()
            if t.get("defaultScreenOrientation") != 3:
                t["defaultScreenOrientation"] = 3  # LandscapeLeft
                notes.append("orientation=LandscapeLeft")
            if t.get("m_MTRendering"):
                t["m_MTRendering"] = False
                notes.append("MT rendering off")
            if t.get("defaultScreenWidth") != 1920:
                t["defaultScreenWidth"] = 1920
                t["defaultScreenHeight"] = 1080
                notes.append("screen 1920x1080")
            obj.save_typetree(t)
        elif obj.type.name == "BuildSettings":
            # The one field that decides which graphics API the player asks EGL for.
            # This is a Windows build's `globalgamemanagers`, so it says Direct3D11 (2):
            #     UnityEngine.Rendering.GraphicsDeviceType
            #     OpenGLES2 = 8, OpenGLES3 = 11, Direct3D11 = 2, Vulkan = 21
            # The Android player takes the first entry it supports and, finding D3D11
            # unsupported, silently drops to OpenGL ES 2.0 — which is why the log said
            # `[EGL] Request: ES 2.0`, every shader was asked for its GLES2 program
            # (`Desired shader compiler platform 5 is not available in shader blob`, 36
            # times), and ASTC textures had no path to the GPU at all. The donor APK,
            # which Unity itself built for Android, has [11] = OpenGLES3; match it.
            t = obj.read_typetree()
            if t.get("m_GraphicsAPIs") != [11]:
                t["m_GraphicsAPIs"] = [11]
                notes.append("graphics API=OpenGLES3")
                obj.save_typetree(t)
        elif obj.type.name == "QualitySettings":
            t = obj.read_typetree()
            for q in t.get("m_QualitySettings", []):
                if q.get("vSyncCount") == 0:
                    q["vSyncCount"] = 1
            notes.append("vsync=1 on all levels")
            obj.save_typetree(t)
    save_env(env, path)
    print("player settings:", "; ".join(notes) if notes else "nothing to change")


def verify(data_dir):
    gles3, d3d11, other = 0, 0, 0
    for path in asset_files(data_dir):
        env = UnityPy.load(path)
        for obj in env.objects:
            if obj.type.name != "Shader":
                continue
            t = obj.read_typetree()
            plats = list(t.get("platforms") or [])
            if 9 in plats:
                gles3 += 1
            elif 4 in plats:
                d3d11 += 1
            elif plats:
                other += 1
    print(f"verify: shaders with GLES3 programs {gles3}, still D3D11 {d3d11}, other {other}")
    return gles3, d3d11


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("stage")
    ap.add_argument("donor_apk")
    ap.add_argument("--skip-textures", action="store_true")
    ap.add_argument("--skip-audio", action="store_true")
    ap.add_argument("--skip-shaders", action="store_true")
    ap.add_argument("--shaders-only", action="store_true",
                    help="sync shader programs into an existing cached stage and stop")
    a = ap.parse_args()
    data_dir = os.path.join(a.stage, "assets", "bin", "Data")
    if not os.path.isdir(data_dir):
        die(f"no staged data at {data_dir}")

    if not a.skip_shaders:
        donor = donor_shader_trees(a.donor_apk)
        print(f"donor shaders: {len(donor)}")
        transplant_shaders(data_dir, donor)
        if a.shaders_only:
            gles3, d3d11 = verify(data_dir)
            if d3d11 and not gles3:
                die("no shader ended up with a GLES3 program")
            return
    if not a.skip_textures:
        fix_textures(data_dir)
    if not a.skip_audio:
        patch_audio(data_dir)
    fix_urp_global_settings(data_dir, a.donor_apk)
    patch_player_settings(data_dir)
    gles3, d3d11 = verify(data_dir)
    if d3d11 and not gles3 and not a.skip_shaders:
        die("no shader ended up with a GLES3 program")
    # last, because it edits raw header bytes and must not be undone by a UnityPy save
    subprocess.run([sys.executable, os.path.join(os.path.dirname(__file__),
                                                 "patch_platform.py"), a.stage], check=True)


if __name__ == "__main__":
    main()
