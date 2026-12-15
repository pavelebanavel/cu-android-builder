// Stand-in for Shader Graphs/WallHole: the original ShaderGraph is not on disk, so this samples the
// material's main texture and tints it. Properties are kept so the game's materials load.
Shader "Shader Graphs/WallHole"
{
    Properties
    {
        _MainTex ("_MainTex", 2D) = "white" {}
        _TopColor ("_TopColor", Color) = (1,1,1,1)
        _GroundColor ("_GroundColor", Color) = (1,1,1,1)
        _RainTex ("_RainTex", 2D) = "white" {}
        _RainIntensity ("_RainIntensity", Float) = 0
        _Float ("_Float", Float) = 0
        _Ground ("_Ground", 2D) = "white" {}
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
            float4 _TopColor;
            float4 _GroundColor;
            float _RainIntensity;
            float _Float;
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
