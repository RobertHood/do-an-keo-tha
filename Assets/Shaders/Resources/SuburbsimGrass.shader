// Grass blades for GrassField: cheap unlit-style lighting (main light + ambient + main light shadows),
// wind sway, and blades that shrink into the ground away from the grass center so the patch has no visible edge.
// Mesh data (built by GrassField):
//   uv0.xy  = blade root position (object space x, z; root is on y = 0)
//   color.r = 0 at the root, 1 at the tip
//   color.g = random tint, color.b = random wind phase, color.a = 1 for detail tufts (fade out sooner)
Shader "Suburbsim/Grass"
{
    Properties
    {
        _BaseColor ("Root Color", Color) = (0.20, 0.34, 0.12, 1)
        _TipColor ("Tip Color", Color) = (0.56, 0.70, 0.30, 1)
        [NoScaleOffset] _GroundMap ("Ground Map (its average color tints the blades)", 2D) = "white" {}
        _GroundBlend ("Ground Color Blend", Range(0, 1)) = 0.55
        _WindStrength ("Wind Strength", Float) = 0.07
        _WindSpeed ("Wind Speed", Float) = 1.7
        _GrassCenter ("Grass Center (xz)", Vector) = (0, 0, 0, 0)
        _FadeStart ("Fade Start", Float) = 24
        _FadeEnd ("Fade End", Float) = 32
        _DetailStart ("Detail Fade Start", Float) = 10
        _DetailEnd ("Detail Fade End", Float) = 14
    }

    SubShader
    {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" "Queue" = "Geometry" }

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

        CBUFFER_START(UnityPerMaterial)
            half4 _BaseColor;
            half4 _TipColor;
            half _GroundBlend;
            float _WindStrength;
            float _WindSpeed;
            float4 _GrassCenter;
            float _FadeStart;
            float _FadeEnd;
            float _DetailStart;
            float _DetailEnd;
        CBUFFER_END

        struct Attributes
        {
            float4 positionOS : POSITION;
            half4 color : COLOR;
            float2 uv : TEXCOORD0;
        };

        // World position of the vertex after fading and wind; height01 = 0 root .. 1 tip
        float3 GrassPositionWS(Attributes v)
        {
            float height01 = v.color.r;
            float3 rootWS = TransformObjectToWorld(float3(v.uv.x, 0.0, v.uv.y));
            float3 posWS = TransformObjectToWorld(v.positionOS.xyz);

            float dist = distance(rootWS.xz, _GrassCenter.xy);
            float fade = 1.0 - smoothstep(_FadeStart, _FadeEnd, dist);
            fade *= lerp(1.0, 1.0 - smoothstep(_DetailStart, _DetailEnd, dist), step(0.5, v.color.a));
            posWS = rootWS + (posWS - rootWS) * fade;

            float phase = v.color.b * 6.2831853;
            float t = _Time.y * _WindSpeed;
            float wave = sin(t + rootWS.x * 0.35 + rootWS.z * 0.22 + phase) + 0.45 * sin(t * 2.3 + rootWS.z * 0.6 + phase);
            posWS.xz += float2(0.8, 0.45) * (wave * _WindStrength * height01 * height01 * fade);
            return posWS;
        }
        ENDHLSL

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }
            Cull Off

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile_fog

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            TEXTURE2D(_GroundMap);
            SAMPLER(sampler_GroundMap);

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                half3 color : TEXCOORD1;
                half fogFactor : TEXCOORD2;
            };

            Varyings vert(Attributes v)
            {
                Varyings o;
                float3 posWS = GrassPositionWS(v);
                o.positionWS = posWS;
                o.positionCS = TransformWorldToHClip(posWS);
                o.fogFactor = ComputeFogFactor(o.positionCS.z);

                // Average color of the ground texture (smallest mip), so the blades match the lawn under them
                half3 ground = SAMPLE_TEXTURE2D_LOD(_GroundMap, sampler_GroundMap, float2(0.5, 0.5), 12).rgb;
                half3 root = lerp(_BaseColor.rgb, ground * 0.8, _GroundBlend);
                half3 tip = lerp(_TipColor.rgb, ground * 1.35, _GroundBlend * 0.5);
                half h = v.color.r;
                o.color = lerp(root, tip, h * h) * lerp(0.82, 1.15, v.color.g);
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                Light light = GetMainLight(TransformWorldToShadowCoord(i.positionWS));
                half3 normal = half3(0, 1, 0); // Lit like the ground under it
                half wrap = saturate(dot(normal, light.direction)) * 0.6 + 0.4;
                half3 lit = i.color * (light.color * (wrap * light.shadowAttenuation) + SampleSH(normal));
                lit = MixFog(lit, i.fogFactor);
                return half4(lit, 1);
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }
            Cull Off
            ZWrite On
            ColorMask R

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag

            float4 vert(Attributes v) : SV_POSITION
            {
                return TransformWorldToHClip(GrassPositionWS(v));
            }

            half frag() : SV_Target
            {
                return 0;
            }
            ENDHLSL
        }
    }

    Fallback Off
}
