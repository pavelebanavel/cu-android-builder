// Stand-in for Shader Graphs/BonusPass: a URP full-screen blit. The effect is gone, the frame is intact.
Shader "Shader Graphs/BonusPass"
{
    Properties
    {
        _BlurIntensity ("_BlurIntensity", Float) = 0
        _HungerIntensity ("_HungerIntensity", Float) = 0
        _WaterAmount ("_WaterAmount", Float) = 0
        _DropletAmount ("_DropletAmount", Float) = 0
        _DropletNoise ("_DropletNoise", Float) = 0
        _DropletColor ("_DropletColor", Color) = (1,1,1,1)
        _SicknessAmount ("_SicknessAmount", Float) = 0
        _Insanity ("_Insanity", Float) = 0
        _SampleTexture2D_9ff60a9ed66a4839992ec5a55556a386_Texture_1_Texture2D ("_SampleTexture2D_9ff60a9ed66a4839992ec5a55556a386_Texture_1_Texture2D", 2D) = "white" {}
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
            float _BlurIntensity;
            float _HungerIntensity;
            float _WaterAmount;
            float _DropletAmount;
            float _DropletNoise;
            float4 _DropletColor;
            float _SicknessAmount;
            float _Insanity;
            ENDHLSL
        }
    }
}
