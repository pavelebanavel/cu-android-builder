// Stand-in for Shader Graphs/DamageScreen: a URP full-screen blit. The effect is gone, the frame is intact.
Shader "Shader Graphs/DamageScreen"
{
    Properties
    {
        _DirectionMult ("_DirectionMult", Float) = 0
        _Pos ("_Pos", Vector) = (0,0,0,0)
        _EyeDamage ("_EyeDamage", Float) = 0
        _BrainDamage ("_BrainDamage", Float) = 0
        _BrainTex ("_BrainTex", 2D) = "white" {}
        _RadAmount ("_RadAmount", Float) = 0
        _RadTex ("_RadTex", 2D) = "white" {}
        _Bloodloss ("_Bloodloss", Float) = 0
    }
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" }
        ZWrite Off ZTest Always Cull Off
        Pass
        {
            Name "Pass"
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment FragBilinear
            // Core.hlsl first: it pulls in TextureXR.hlsl, where TEXTURE2D_X lives
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"
            float _DirectionMult;
            float4 _Pos;
            float _EyeDamage;
            float _BrainDamage;
            float _RadAmount;
            float _Bloodloss;
            ENDHLSL
        }
    }
}
