// Stand-in for Shader Graphs/RedSludgeShader: the original ShaderGraph is not on disk, so this samples the
// material's main texture and tints it. Properties are kept so the game's materials load.
Shader "Shader Graphs/RedSludgeShader"
{
    Properties
    {
        _Sludge ("_Sludge", 2D) = "white" {}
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
            TEXTURE2D(_Sludge); SAMPLER(sampler_Sludge); float4 _Sludge_ST;
            Varyings vert(Attributes v)
            {
                Varyings o;
                o.positionCS = TransformObjectToHClip(v.positionOS.xyz);
                o.uv = TRANSFORM_TEX(v.uv, _Sludge);
                o.color = v.color;
                return o;
            }
            half4 frag(Varyings i) : SV_Target
            {
                half4 c = SAMPLE_TEXTURE2D(_Sludge, sampler_Sludge, i.uv);
                return c * i.color;
            }
            ENDHLSL
        }
    }
}
