// Fungal Pools rain: two scrolling streak textures sampled in world space, blended and tinted.
// Hand-ported from the original D3D11 program; gen_fallback_shaders.py must not overwrite it.
Shader "Shader Graphs/RainShader"
{
    Properties
    {
        _MainTex ("_MainTex", 2D) = "white" {}
        _SampleTexture2D_435d1cc1870a4957a8fd368742c119e4_Texture_1_Texture2D ("_SampleTexture2D_435d1cc1870a4957a8fd368742c119e4_Texture_1_Texture2D", 2D) = "white" {}
        _SampleTexture2D_4a4e932e2304493fb47c99c2e99c25b2_Texture_1_Texture2D ("_SampleTexture2D_4a4e932e2304493fb47c99c2e99c25b2_Texture_1_Texture2D", 2D) = "white" {}
    }
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "Queue" = "Transparent" "RenderType" = "Transparent" "IgnoreProjector" = "True" }
        Blend SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha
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

            TEXTURE2D(_SampleTexture2D_435d1cc1870a4957a8fd368742c119e4_Texture_1_Texture2D);
            SAMPLER(sampler_SampleTexture2D_435d1cc1870a4957a8fd368742c119e4_Texture_1_Texture2D);
            TEXTURE2D(_SampleTexture2D_4a4e932e2304493fb47c99c2e99c25b2_Texture_1_Texture2D);
            SAMPLER(sampler_SampleTexture2D_4a4e932e2304493fb47c99c2e99c25b2_Texture_1_Texture2D);

            Varyings vert(Attributes v)
            {
                Varyings o;
                o.positionWS = TransformObjectToWorld(v.positionOS.xyz);
                o.positionCS = TransformWorldToHClip(o.positionWS);
                o.color = v.color;
                return o;
            }

            float4 frag(Varyings i) : SV_Target
            {
                // near layer: world space, falls at 2 units/s
                float2 uvNear = i.positionWS.xy * 0.02 + float2(0.0, _TimeParameters.x * 2.0);
                // far layer: 0.2 parallax against the camera, falls at 1.4 units/s
                float2 uvFar = (i.positionWS.xy - _WorldSpaceCameraPos.xy * 0.2) * 0.032
                             + float2(0.0, _TimeParameters.x * 1.4);
                float4 a = SAMPLE_TEXTURE2D(_SampleTexture2D_435d1cc1870a4957a8fd368742c119e4_Texture_1_Texture2D,
                                            sampler_SampleTexture2D_435d1cc1870a4957a8fd368742c119e4_Texture_1_Texture2D, uvNear);
                float4 b = SAMPLE_TEXTURE2D(_SampleTexture2D_4a4e932e2304493fb47c99c2e99c25b2_Texture_1_Texture2D,
                                            sampler_SampleTexture2D_4a4e932e2304493fb47c99c2e99c25b2_Texture_1_Texture2D, uvFar);
                float4 c = lerp(a.rrra, b.rrra, b.a);
                c *= float4(0.61595475, 0.48407421, 0.67317796, 1.0);
                c *= i.color;
                clip(c.a == 0.0 ? -1.0 : 1.0);
                return max(c, 0.0);
            }
            ENDHLSL
        }
    }
}
