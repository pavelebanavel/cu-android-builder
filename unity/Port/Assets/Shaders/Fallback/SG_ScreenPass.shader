// Stand-in for Shader Graphs/ScreenPass: a full-screen overlay. Drawing nothing is safer than drawing
// a noise texture across the whole frame.
Shader "Shader Graphs/ScreenPass"
{
    Properties
    {
        _Pain ("_Pain", Float) = 0
        _BloodAmount ("_BloodAmount", Float) = 0
        _Consciousness ("_Consciousness", Float) = 0
        _Stamina ("_Stamina", Float) = 0
        _ScreenIce ("_ScreenIce", 2D) = "white" {}
        _FrostAmount ("_FrostAmount", Float) = 0
        _OverheatAmount ("_OverheatAmount", Float) = 0
        _BadFocusAmount ("_BadFocusAmount", Float) = 0
        _InsanityFX ("_InsanityFX", Float) = 0
        _BrightMult ("_BrightMult", Float) = 0
        _PlayerPos ("_PlayerPos", Vector) = (0,0,0,0)
        _LowOxyAmt ("_LowOxyAmt", Float) = 0
        _Dirtyness ("_Dirtyness", Float) = 0
        _SaturationMult ("_SaturationMult", Float) = 0
        _Brightness ("_Brightness", Float) = 0
        _PosterizeSteps ("_PosterizeSteps", Float) = 0
        _NightVisAmount ("_NightVisAmount", Float) = 0
        _SampleTexture2D_fc488d78c9744ac29c325d344d9e3721_Texture_1_Texture2D ("_SampleTexture2D_fc488d78c9744ac29c325d344d9e3721_Texture_1_Texture2D", 2D) = "white" {}
        _SampleTexture2D_5036a882258e4124b12b278d514899ab_Texture_1_Texture2D ("_SampleTexture2D_5036a882258e4124b12b278d514899ab_Texture_1_Texture2D", 2D) = "white" {}
        _SampleTexture2D_f02d86d5227d471aa3b32755fd86122e_Texture_1_Texture2D ("_SampleTexture2D_f02d86d5227d471aa3b32755fd86122e_Texture_1_Texture2D", 2D) = "white" {}
        _SampleTexture2D_7c233926384f459ea956215906aed791_Texture_1_Texture2D ("_SampleTexture2D_7c233926384f459ea956215906aed791_Texture_1_Texture2D", 2D) = "white" {}
        _SampleTexture2D_7208f093b39a4b4bbcd5a9d0c30e47c2_Texture_1_Texture2D ("_SampleTexture2D_7208f093b39a4b4bbcd5a9d0c30e47c2_Texture_1_Texture2D", 2D) = "white" {}
        _SampleTexture2D_6f4676ee6a194673957ea638ac6e3bc9_Texture_1_Texture2D ("_SampleTexture2D_6f4676ee6a194673957ea638ac6e3bc9_Texture_1_Texture2D", 2D) = "white" {}
    }
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "Queue" = "Transparent" }
        ZWrite Off ZTest Always Cull Off Blend SrcAlpha OneMinusSrcAlpha
        Pass
        {
            Name "Pass"
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            struct Attributes { float4 positionOS : POSITION; float2 uv : TEXCOORD0; };
            struct Varyings { float4 positionCS : SV_POSITION; };
            Varyings vert(Attributes v) { Varyings o; o.positionCS = TransformObjectToHClip(v.positionOS.xyz); return o; }
            half4 frag(Varyings i) : SV_Target { return half4(0, 0, 0, 0); }
            ENDHLSL
        }
    }
}
