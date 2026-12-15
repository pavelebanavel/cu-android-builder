// Stand-in for Shader Graphs/AberrationShader: a URP full-screen blit. The effect is gone, the frame is intact.
Shader "Shader Graphs/AberrationShader"
{
    Properties
    {
        _Intensity ("_Intensity", Float) = 0
        _Distort ("_Distort", Float) = 0
        _FlipScreen ("_FlipScreen", Float) = 0
        _SampleTexture2D_c1edee9629f647b689c61d0d9fbc9b3c_Texture_1_Texture2D ("_SampleTexture2D_c1edee9629f647b689c61d0d9fbc9b3c_Texture_1_Texture2D", 2D) = "white" {}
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
            float _Intensity;
            float _Distort;
            float _FlipScreen;
            ENDHLSL
        }
    }
}
