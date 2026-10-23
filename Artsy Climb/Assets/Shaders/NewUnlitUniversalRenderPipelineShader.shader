Shader "Skyspace/Dome"
{
    Properties
    {
        _FieldColor ("Field Color", Color) = (0.85, 0.35, 0.6, 1)
        _GlowColorHalo ("Glow Color Halo", Color) = (1, 1, 1, 1)
        _GlowColorRim ("Glow Color Rim", Color) = (1, 1, 1, 1)
        _RimSharpness ("Rim Sharpness", Range(0, 100)) = 0.3
        _RimAmount ("Rim Amount", Range(0, 1)) = 0.3
        _OculusSharpness ("Oculus Sharpness", Range(0, 100)) = 0.3
        _oculusAmount ("Oculus Amount", Range(0, 1)) = 0.3
    }

    SubShader
    {
        Tags { "RenderType"="Opaque" "RenderPipeline"="UniversalPipeline" }

        Pass
        {
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _FieldColor;
                half4 _GlowColorHalo;
                half4 _GlowColorRim;
                float _RimSharpness;
                float _RimAmount;
                float _OculusSharpness;
                float _oculusAmount;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 uv         : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv         : TEXCOORD0;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings vert (Attributes v)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.positionCS = TransformObjectToHClip(v.positionOS.xyz);
                o.uv = v.uv;
                return o;
            }

            half4 frag (Varyings i) : SV_Target
            {
                //Rim color
            half4 rimColor = lerp(_FieldColor, _GlowColorRim, _RimAmount);
            float t = 1 - exp(-i.uv.y * _RimSharpness);
            half4 col = lerp(rimColor, _FieldColor, t);
                
                //Oculus color
            half4 oculusColor = lerp(_GlowColorHalo, _FieldColor, _oculusAmount);
            float distToOculus = 1 - i.uv.y;    
            float halo = exp(-distToOculus * _OculusSharpness);
            col = lerp(col, oculusColor, halo);
            return col;    
            }
            ENDHLSL
        }
    }
}