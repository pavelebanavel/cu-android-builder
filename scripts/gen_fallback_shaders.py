#!/usr/bin/env python3
"""Generate stand-in shaders for the game's ShaderGraph shaders.

The game ships 28 `Shader Graphs/*` shaders with D3D11 programs only. Their graphs are
not on disk, so they cannot be recompiled for GLES3 — but their *property sets* are in
the serialized shader, and that is enough to build a stand-in with the same name and the
same properties, which Unity then compiles for the phone.

Three kinds, decided by name and properties (not by guessing from a single heuristic):

  blit     samples `_BlitTexture` — a URP full-screen pass. The stand-in is an identity
           copy, so the effect disappears but the frame still arrives.
  noop     a full-screen overlay drawn without `_BlitTexture` (ScreenPass). The stand-in
           draws nothing: a wrong overlay is worse than a missing one.
  sprite   everything else: sample the material's main texture, tint by its colour.

Output: unity/Port/Assets/Shaders/Fallback/<name>.shader plus
unity/Port/Assets/Editor/fallback_shaders.txt for the Always-Included step.
"""
import json
import os
import re

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(HERE)
PROJECT = os.path.join(ROOT, "unity", "Port")
OUT_DIR = os.path.join(PROJECT, "Assets", "Shaders", "Fallback")

BLIT = {"Shader Graphs/AberrationShader", "Shader Graphs/BonusPass", "Shader Graphs/DamageScreen"}
NOOP = {"Shader Graphs/ScreenPass"}
# ported by hand from the original programs; the files in OUT_DIR are the source
HANDWRITTEN = {"Shader Graphs/FogShader", "Shader Graphs/RainShader", "Shader Graphs/Snowfall"}

# texture property to sample per sprite shader, taken from what its materials bind;
# `None` means "no texture at all, draw the tint colour"
MAIN_TEX = {
    "Shader Graphs/CrystalShimmer": "_MainTex",
    "Shader Graphs/DirtWaterShader": "_SampleTexture2D_b09e3456ac1444539b53e06208e61251_Texture_1_Texture2D",
    "Shader Graphs/DuneShader": "_Dune",
    "Shader Graphs/Emissivesprite": "_MainTex",
    "Shader Graphs/FogShader": "_MainTex",
    "Shader Graphs/HoverShader": "_MainTex",
    "Shader Graphs/HumanShader": "_MainTex",
    "Shader Graphs/Limb": "_MainTex",
    "Shader Graphs/LiquidFill": "_MainTex",
    "Shader Graphs/MagmaShader": "_MagmaTex",
    "Shader Graphs/ObserverShader": "_MainTex",
    "Shader Graphs/OilShader": "_SampleTexture2D_b09e3456ac1444539b53e06208e61251_Texture_1_Texture2D",
    "Shader Graphs/ProgressiveDestructShader": "_MainTex",
    "Shader Graphs/RadBackground": "_MainTex",
    "Shader Graphs/RadLine": "_MainTex",
    "Shader Graphs/RainShader": "_MainTex",
    "Shader Graphs/RedSludgeShader": "_Sludge",
    "Shader Graphs/SapShader": "_SampleTexture2D_b09e3456ac1444539b53e06208e61251_Texture_1_Texture2D",
    "Shader Graphs/ScreenSpaceDistortion": "_MainTex",
    "Shader Graphs/Snowfall": "_MainTex",
    "Shader Graphs/WallHole": "_MainTex",
    "Shader Graphs/WaterShader": "_SampleTexture2D_b09e3456ac1444539b53e06208e61251_Texture_1_Texture2D",
    "Shader Graphs/AlgaeShader": "_SampleTexture2D_b09e3456ac1444539b53e06208e61251_Texture_1_Texture2D",
    "Shader Graphs/BlueHeartPulseShader": None,
}

TYPE_DEFAULT = {
    0: ("Color", "(1,1,1,1)"),
    1: ("Vector", "(0,0,0,0)"),
    2: ("Float", "0"),
    3: ("Range(0,1)", "0"),
    4: ("2D", '"white" {}'),
    5: ("Float", "0"),
}
TYPE_HLSL = {0: "float4", 1: "float4", 2: "float", 3: "float", 4: "TEXTURE2D", 5: "float"}


def props_of(shader, spec):
    """Property declarations, minus Unity's own, with the main texture promoted."""
    decls = []
    for name, _desc, ptype, _flags, _def in spec["props"]:
        if not name or name.startswith("unity_") or name == "_BlitTexture":
            continue
        t, default = TYPE_DEFAULT.get(ptype, ("Float", "0"))
        decls.append(f'        {name} ("{name}", {t}) = {default}')
    return decls


def hlsl_decls(shader, spec, main_tex):
    out = []
    for name, _desc, ptype, _flags, _def in spec["props"]:
        if not name or name.startswith("unity_") or name == "_BlitTexture":
            continue
        if ptype == 4:
            if name == main_tex:
                out.append(f"            TEXTURE2D({name}); SAMPLER(sampler{name}); float4 {name}_ST;")
        else:
            out.append(f"            {TYPE_HLSL.get(ptype, 'float')} {name};")
    return out


BLIT_TEMPLATE = """// Stand-in for {name}: a URP full-screen blit. The effect is gone, the frame is intact.
Shader "{name}"
{{
    Properties
    {{
{props}
    }}
    SubShader
    {{
        Tags {{ "RenderPipeline" = "UniversalPipeline" }}
        ZWrite Off ZTest Always Cull Off
        Pass
        {{
            Name "Pass"
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment FragBilinear
            // Core.hlsl first: it pulls in TextureXR.hlsl, where TEXTURE2D_X lives
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"
{decls}
            ENDHLSL
        }}
    }}
}}
"""

NOOP_TEMPLATE = """// Stand-in for {name}: a full-screen overlay. Drawing nothing is safer than drawing
// a noise texture across the whole frame.
Shader "{name}"
{{
    Properties
    {{
{props}
    }}
    SubShader
    {{
        Tags {{ "RenderPipeline" = "UniversalPipeline" "Queue" = "Transparent" }}
        ZWrite Off ZTest Always Cull Off Blend SrcAlpha OneMinusSrcAlpha
        Pass
        {{
            Name "Pass"
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            struct Attributes {{ float4 positionOS : POSITION; float2 uv : TEXCOORD0; }};
            struct Varyings {{ float4 positionCS : SV_POSITION; }};
            Varyings vert(Attributes v) {{ Varyings o; o.positionCS = TransformObjectToHClip(v.positionOS.xyz); return o; }}
            half4 frag(Varyings i) : SV_Target {{ return half4(0, 0, 0, 0); }}
            ENDHLSL
        }}
    }}
}}
"""

SPRITE_TEMPLATE = """// Stand-in for {name}: the original ShaderGraph is not on disk, so this samples the
// material's main texture and tints it. Properties are kept so the game's materials load.
Shader "{name}"
{{
    Properties
    {{
{props}
    }}
    SubShader
    {{
        Tags {{ "RenderPipeline" = "UniversalPipeline" "Queue" = "Transparent" "RenderType" = "Transparent" "IgnoreProjector" = "True" }}
        Blend SrcAlpha OneMinusSrcAlpha
        Cull Off ZWrite Off
        Pass
        {{
            Name "Unlit"
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            struct Attributes {{ float4 positionOS : POSITION; float2 uv : TEXCOORD0; float4 color : COLOR; }};
            struct Varyings {{ float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; float4 color : COLOR; }};
{decls}
            Varyings vert(Attributes v)
            {{
                Varyings o;
                o.positionCS = TransformObjectToHClip(v.positionOS.xyz);
{uv}
                o.color = v.color;
                return o;
            }}
            half4 frag(Varyings i) : SV_Target
            {{
{body}
            }}
            ENDHLSL
        }}
    }}
}}
"""


def safe_file_name(name):
    return re.sub(r"[^A-Za-z0-9_.-]+", "_", name.replace("Shader Graphs/", "SG_")) + ".shader"


def main():
    specs = json.load(open(os.path.join(ROOT, "notes", "custom_shader_props.json")))
    os.makedirs(OUT_DIR, exist_ok=True)
    names = []
    for name, spec in sorted(specs.items()):
        props = "\n".join(props_of(name, spec))
        if name in HANDWRITTEN:
            names.append(name)
            continue
        main_tex = MAIN_TEX.get(name, "_MainTex")
        if name in BLIT:
            decls = "\n".join(hlsl_decls(name, spec, None))
            text = BLIT_TEMPLATE.format(name=name, props=props, decls=decls)
        elif name in NOOP:
            text = NOOP_TEMPLATE.format(name=name, props=props)
        else:
            decls = "\n".join(hlsl_decls(name, spec, main_tex))
            if main_tex:
                uv = f"                o.uv = TRANSFORM_TEX(v.uv, {main_tex});"
                body = (f"                half4 c = SAMPLE_TEXTURE2D({main_tex}, sampler{main_tex}, i.uv);\n"
                        f"                return c * i.color;")
            else:
                uv = "                o.uv = v.uv;"
                body = "                return half4(1, 1, 1, 1) * i.color;"
            text = SPRITE_TEMPLATE.format(name=name, props=props, decls=decls, uv=uv, body=body)
        path = os.path.join(OUT_DIR, safe_file_name(name))
        with open(path, "w") as fh:
            fh.write(text)
        names.append(name)
    list_path = os.path.join(PROJECT, "Assets", "Editor", "fallback_shaders.txt")
    os.makedirs(os.path.dirname(list_path), exist_ok=True)
    with open(list_path, "w") as fh:
        fh.write("\n".join(names) + "\n")
    print(f"generated {len(names)} stand-in shaders into {OUT_DIR}")
    print(f"list: {list_path}")


if __name__ == "__main__":
    main()
