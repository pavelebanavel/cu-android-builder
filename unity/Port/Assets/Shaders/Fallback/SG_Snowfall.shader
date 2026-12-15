// Falling flakes: two thresholded noise layers on a screen-covering white sprite.
// Hand-ported from the original D3D11 program; gen_fallback_shaders.py must not overwrite it.
Shader "Shader Graphs/Snowfall"
{
    Properties
    {
        _MainTex ("_MainTex", 2D) = "white" {}
    }
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "Queue" = "Transparent" "RenderType" = "Transparent" "IgnoreProjector" = "True" }
        Blend SrcAlpha OneMinusSrcAlpha
        Cull Off ZWrite Off
        Pass
        {
            Name "Unlit"
            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            struct Attributes { float4 positionOS : POSITION; float4 color : COLOR; };
            struct Varyings { float4 positionCS : SV_POSITION; float4 color : COLOR; float3 positionWS : TEXCOORD0; };

            Varyings vert(Attributes v)
            {
                Varyings o;
                o.positionWS = TransformObjectToWorld(v.positionOS.xyz);
                o.positionCS = TransformWorldToHClip(o.positionWS);
                o.color = v.color;
                return o;
            }
            // Unity Shader Graph "Simple Noise" (Hash_Tchou_2_1), as found in the game's DXBC
            float Hash(float2 p)
            {
                uint2 v = (uint2)(int2)p;
                v.y ^= 1103515245u;
                v.x += v.y;
                v.x *= v.y;
                v.x ^= v.x >> 5u;
                v.x *= 0x27d4eb2du;
                return (v.x >> 8u) * (1.0 / 16777215.0);
            }
            float ValueNoise(float2 uv)
            {
                float2 i = floor(uv);
                float2 f = frac(uv);
                f = f * f * (3.0 - 2.0 * f);
                float a = Hash(i), b = Hash(i + float2(1, 0));
                float c = Hash(i + float2(0, 1)), d = Hash(i + float2(1, 1));
                return lerp(lerp(a, b, f.x), lerp(c, d, f.x), f.y);
            }
            float SimpleNoise(float2 uv, float scale)
            {
                return ValueNoise(uv * scale) * 0.125
                     + ValueNoise(uv * scale * 0.5) * 0.25
                     + ValueNoise(uv * scale * 0.25) * 0.5;
            }

            float4 frag(Varyings i) : SV_Target
            {
                float2 layerA = i.positionWS.xy + float2(0.0, _TimeParameters.x * 2.0);
                float2 layerB = i.positionWS.xy + float2(0.0, _TimeParameters.x * 2.5);
                float a = smoothstep(0.735, 0.900, SimpleNoise(layerA, 12.0));
                float b = smoothstep(0.740, 0.900, SimpleNoise(layerB, 12.0));
                return float4(1.0, 1.0, 1.0, max(a, b)) * i.color;
            }
            ENDHLSL
        }
    }
}
