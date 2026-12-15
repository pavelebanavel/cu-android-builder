// Stand-in for Shader Graphs/Limb: the original ShaderGraph is not on disk, so this samples the
// material's main texture and tints it. Properties are kept so the game's materials load.
Shader "Shader Graphs/Limb"
{
    Properties
    {
        _MainTex ("_MainTex", 2D) = "white" {}
        _NormalMap ("_NormalMap", 2D) = "white" {}
        _SkinDamage ("_SkinDamage", Float) = 0
        _RandomSeed ("_RandomSeed", Float) = 0
        _BloodDark ("_BloodDark", Color) = (1,1,1,1)
        _BloodLight ("_BloodLight", Color) = (1,1,1,1)
        _MuscleDamage ("_MuscleDamage", Float) = 0
        _InfectionPercent ("_InfectionPercent", Float) = 0
        _BloodOverlay ("_BloodOverlay", Float) = 0
        _SnowAmount ("_SnowAmount", Float) = 0
        _Dirtyness ("_Dirtyness", Float) = 0
        _Wetness ("_Wetness", Float) = 0
        _Pain ("_Pain", Float) = 0
        _OverlayTex ("_OverlayTex", 2D) = "white" {}
        _OverlayVis ("_OverlayVis", Float) = 0
        _SampleTexture2D_e790f639f30e4348add2107bda1c0181_Texture_1_Texture2D ("_SampleTexture2D_e790f639f30e4348add2107bda1c0181_Texture_1_Texture2D", 2D) = "white" {}
        _SampleTexture2D_722a3646334c45d58299ef3dd9fd21be_Texture_1_Texture2D ("_SampleTexture2D_722a3646334c45d58299ef3dd9fd21be_Texture_1_Texture2D", 2D) = "white" {}
        _SampleTexture2D_2b1c14afc7804182bca65b5e1d40c654_Texture_1_Texture2D ("_SampleTexture2D_2b1c14afc7804182bca65b5e1d40c654_Texture_1_Texture2D", 2D) = "white" {}
        _SampleTexture2D_b18c07c6f1ad40fbb83aa524debfc19c_Texture_1_Texture2D ("_SampleTexture2D_b18c07c6f1ad40fbb83aa524debfc19c_Texture_1_Texture2D", 2D) = "white" {}
        _SampleTexture2D_7c98fa358cda470586a331202c5ca577_Texture_1_Texture2D ("_SampleTexture2D_7c98fa358cda470586a331202c5ca577_Texture_1_Texture2D", 2D) = "white" {}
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
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            struct Attributes { float4 positionOS : POSITION; float2 uv : TEXCOORD0; float4 color : COLOR; };
            struct Varyings { float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; float4 color : COLOR; };
            TEXTURE2D(_MainTex); SAMPLER(sampler_MainTex); float4 _MainTex_ST;
            float _SkinDamage;
            float _RandomSeed;
            float4 _BloodDark;
            float4 _BloodLight;
            float _MuscleDamage;
            float _InfectionPercent;
            float _BloodOverlay;
            float _SnowAmount;
            float _Dirtyness;
            float _Wetness;
            float _Pain;
            float _OverlayVis;
            Varyings vert(Attributes v)
            {
                Varyings o;
                o.positionCS = TransformObjectToHClip(v.positionOS.xyz);
                o.uv = TRANSFORM_TEX(v.uv, _MainTex);
                o.color = v.color;
                return o;
            }
            half4 frag(Varyings i) : SV_Target
            {
                half4 c = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, i.uv);
                return c * i.color;
            }
            ENDHLSL
        }
    }
}
