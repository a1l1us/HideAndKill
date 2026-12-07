Shader "HideAndKill/TeamOutline"
{
    Properties { _OutlineColor("Outline Color", Color) = (0,1,0,1) _OutlineWidth("Outline Width", Float) = 0.025 }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Geometry+1" }
        Pass
        {
            Name "TeamOutline"
            Tags { "LightMode"="SRPDefaultUnlit" }
            Cull Front
            ZWrite Off
            ZTest LEqual
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            float4 _OutlineColor;
            float _OutlineWidth;
            struct Attributes { float4 positionOS : POSITION; float3 normalOS : NORMAL; };
            struct Varyings { float4 positionHCS : SV_POSITION; };
            Varyings vert(Attributes input)
            {
                Varyings output;
                input.positionOS.xyz += normalize(input.normalOS) * _OutlineWidth;
                output.positionHCS = TransformObjectToHClip(input.positionOS.xyz);
                return output;
            }
            half4 frag(Varyings input) : SV_Target { return _OutlineColor; }
            ENDHLSL
        }
    }
}
