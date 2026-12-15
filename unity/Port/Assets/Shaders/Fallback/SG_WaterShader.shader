// Stand-in for Shader Graphs/WaterShader: the original ShaderGraph is not on disk, so this samples the
// material's main texture and tints it. Properties are kept so the game's materials load.
Shader "Shader Graphs/WaterShader"
{
    Properties
    {
        _ReflecHeight ("_ReflecHeight", Float) = 0
        _SampleTexture2D_b09e3456ac1444539b53e06208e61251_Texture_1_Texture2D ("_SampleTexture2D_b09e3456ac1444539b53e06208e61251_Texture_1_Texture2D", 2D) = "white" {}
        _SampleTexture2D_e7896186ac794a1fa26e453638d2716d_Texture_1_Texture2D ("_SampleTexture2D_e7896186ac794a1fa26e453638d2716d_Texture_1_Texture2D", 2D) = "white" {}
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
            float _ReflecHeight;
            TEXTURE2D(_SampleTexture2D_b09e3456ac1444539b53e06208e61251_Texture_1_Texture2D); SAMPLER(sampler_SampleTexture2D_b09e3456ac1444539b53e06208e61251_Texture_1_Texture2D); float4 _SampleTexture2D_b09e3456ac1444539b53e06208e61251_Texture_1_Texture2D_ST;
            Varyings vert(Attributes v)
            {
                Varyings o;
                o.positionCS = TransformObjectToHClip(v.positionOS.xyz);
                o.uv = TRANSFORM_TEX(v.uv, _SampleTexture2D_b09e3456ac1444539b53e06208e61251_Texture_1_Texture2D);
                o.color = v.color;
                return o;
            }
            half4 frag(Varyings i) : SV_Target
            {
                half4 c = SAMPLE_TEXTURE2D(_SampleTexture2D_b09e3456ac1444539b53e06208e61251_Texture_1_Texture2D, sampler_SampleTexture2D_b09e3456ac1444539b53e06208e61251_Texture_1_Texture2D, i.uv);
                return c * i.color;
            }
            ENDHLSL
        }
    }
}
