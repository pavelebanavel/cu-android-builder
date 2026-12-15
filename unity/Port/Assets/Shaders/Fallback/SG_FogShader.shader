// Fog that thins out around the player.
// Hand-ported from the original D3D11 program; gen_fallback_shaders.py must not overwrite it.
Shader "Shader Graphs/FogShader"
{
    Properties
    {
        _MainTex ("_MainTex", 2D) = "white" {}
        _PlayerPos ("_PlayerPos", Vector) = (0,0,0,0)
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
            float4 _PlayerPos;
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
                float4 screen = ComputeScreenPos(TransformWorldToHClip(i.positionWS));
                float2 uv = screen.xy / float2(1.0, _ScreenParams.x / _ScreenParams.y)
                          + _WorldSpaceCameraPos.xy * 0.005;
                float n1 = SimpleNoise(uv + float2(_TimeParameters.x * 0.05, 0.0), 20.7);
                float n2 = SimpleNoise(uv - float2(_TimeParameters.x * 0.04, 0.0), 25.2);
                float dist = length(i.positionWS.xy - _PlayerPos.xy);
                float alpha = n1 * n2 + (dist * 0.1 - 1.4) * 0.45;
                alpha = min(max(max(dist * 0.01, alpha), 0.2), 1.0);
                return float4(0.4725527, 0.4725527, 0.4725527, alpha) * i.color;
            }
            ENDHLSL
        }
    }
}
