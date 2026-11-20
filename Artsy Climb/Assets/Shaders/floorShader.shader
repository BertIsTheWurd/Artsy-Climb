Shader "floorShader"
{
    Properties
    {
        // Shared with the dome - set by the ColorChanger
        _FieldColor ("Field Color", Color) = (0.85, 0.35, 0.6, 1)
        _GlowColorRim ("Rim Color", Color) = (1, 1, 1, 1)
        _GlowColorHalo ("Halo Color", Color) = (1, 0.8, 0.6, 1)
        _RimAmount ("Rim Glow", Range(0, 1)) = 0.5
        _oculusAmount ("Halo Glow", Range(0, 1)) = 0.5

        // Floor only
        _FloorBrightness ("Floor Brightness", Range(0, 1)) = 0.35
        _RimSpillSharpness ("Wall Spill Sharpness", Range(1, 100)) = 15
        _HaloSpillSharpness ("Centre Spill Sharpness", Range(1, 100)) = 8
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
                half4 _GlowColorRim;
                half4 _GlowColorHalo;
                float _RimAmount;
                float _oculusAmount;
                float _FloorBrightness;
                float _RimSpillSharpness;
                float _HaloSpillSharpness;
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
                // On the floor, uv.y is distance from the centre: 0 at the middle, 1 at the wall.
                // That's the reverse of the dome, so the two glows swap which one needs the "1 -".

                // Base: the field colour, as it would be reflected by the floor
                half4 col = _FieldColor;

                // Wall spill: cove light landing on the floor near the wall
                half4 rimColor = lerp(_FieldColor, _GlowColorRim, _RimAmount);
                float distToWall = 1 - i.uv.y;
                float rimSpill = exp(-distToWall * _RimSpillSharpness);
                col = lerp(col, rimColor, rimSpill);

                // Centre spill: light from the oculus falling on the middle of the floor
                half4 haloColor = lerp(_FieldColor, _GlowColorHalo, _oculusAmount);
                float haloSpill = exp(-i.uv.y * _HaloSpillSharpness);
                col = lerp(col, haloColor, haloSpill);

                // A floor reflects less light than the glowing dome, so darken everything
                col.rgb *= _FloorBrightness;

                return col;
            }
            ENDHLSL
        }
    }
}