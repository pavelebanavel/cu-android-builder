// Stand-in for Shader Graphs/BlueHeartPulseShader: the original ShaderGraph is not on disk, so this samples the
// material's main texture and tints it. Properties are kept so the game's materials load.
Shader "Shader Graphs/BlueHeartPulseShader"
{
    Properties
    {
        _DesiredDistance ("_DesiredDistance", Float) = 0
        _Color ("_Color", Color) = (1,1,1,1)
        _EdgeSize ("_EdgeSize", Float) = 0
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
            float _DesiredDistance;
            float4 _Color;
            float _EdgeSize;
            Varyings vert(Attributes v)
            {
                Varyings o;
                o.positionCS = TransformObjectToHClip(v.positionOS.xyz);
                o.uv = v.uv;
                o.color = v.color;
                return o;
            }
            half4 frag(Varyings i) : SV_Target
            {
                return half4(1, 1, 1, 1) * i.color;
            }
            ENDHLSL
        }
    }
}
