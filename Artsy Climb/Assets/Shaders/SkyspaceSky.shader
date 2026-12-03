// Procedural sky for the skyspace: gradient, sun disc and twinkling stars.
// Colours, sun direction and star visibility come from TimeOfDayController
// (global _TOD_* values). Assign a material with this shader as the Skybox in
// Lighting > Environment. Only pixels seen through the oculus are drawn, so it's cheap.
// Single-pass instanced / multiview ready for Quest.
Shader "Skyspace/Sky"
{
    Properties
    {
        _HorizonFalloff ("Horizon falloff", Range(0.2, 8)) = 2
        _SunSize ("Sun size (degrees)", Range(0.1, 10)) = 1.5
        _SunGlow ("Sun glow", Range(0, 2)) = 0.4
        _StarDensity ("Star grid density", Range(20, 400)) = 140
        _StarChance ("Star chance per cell", Range(0, 1)) = 0.2
        _StarSize ("Star size", Range(0.01, 0.5)) = 0.12
        _StarBrightness ("Star brightness", Range(0, 8)) = 2
        _TwinkleSpeed ("Twinkle speed", Range(0, 10)) = 2
    }
    SubShader
    {
        Tags { "Queue"="Background" "RenderType"="Background" "PreviewType"="Skybox" "RenderPipeline"="UniversalPipeline" }
        Cull Off
        ZWrite Off

        Pass
        {
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float _HorizonFalloff, _SunSize, _SunGlow;
                float _StarDensity, _StarChance, _StarSize, _StarBrightness, _TwinkleSpeed;
            CBUFFER_END

            // Globals set by TimeOfDayController.
            float4 _TOD_SkyTop;
            float4 _TOD_SkyHorizon;
            float4 _TOD_SunDir;    // xyz: direction towards the sun
            float4 _TOD_SunColor;
            float  _TOD_Stars;

            struct Attributes
            {
                float4 positionOS : POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 dir : TEXCOORD0;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings vert(Attributes v)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.positionCS = TransformObjectToHClip(v.positionOS.xyz);
                o.dir = v.positionOS.xyz;
                return o;
            }

            float3 Hash33(float3 p3)
            {
                p3 = frac(p3 * float3(0.1031, 0.1030, 0.0973));
                p3 += dot(p3, p3.yxz + 33.33);
                return frac((p3.xxy + p3.yxx) * p3.zyx);
            }

            float Stars(float3 d)
            {
                // Split the sphere into a 3D grid; each cell may hold one star.
                float3 p = d * _StarDensity;
                float3 cell = floor(p);
                float3 h = Hash33(cell);

                // Random point inside the cell, pushed onto the sphere so every star is round.
                float3 starPos = normalize(cell + 0.25 + 0.5 * h) * _StarDensity;
                float dist = length(p - starPos);

                float present = step(1.0 - _StarChance, frac(h.x * 17.13 + h.y * 3.71));
                float size = _StarSize * (0.5 + h.y);
                float brightness = 0.3 + 0.7 * h.z * h.z;
                float twinkle = 0.75 + 0.25 * sin(_Time.y * _TwinkleSpeed + h.z * 6.2832);
                float horizonFade = saturate(d.y * 4.0);

                return present * brightness * twinkle * horizonFade * saturate(1.0 - dist / size);
            }

            half4 frag(Varyings i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                float3 d = normalize(i.dir);

                float up = saturate(d.y);
                float3 col = lerp(_TOD_SkyHorizon.rgb, _TOD_SkyTop.rgb, pow(up, 1.0 / _HorizonFalloff));

                float cosAngle = dot(d, normalize(_TOD_SunDir.xyz));
                float sunCos = cos(radians(_SunSize));
                float disc = smoothstep(sunCos, lerp(sunCos, 1.0, 0.3), cosAngle);
                float glow = pow(saturate(cosAngle), 64.0) * _SunGlow;
                col += _TOD_SunColor.rgb * (disc + glow);

                col += Stars(d) * _StarBrightness * _TOD_Stars;
                return half4(col, 1.0);
            }
            ENDHLSL
        }
    }
}
