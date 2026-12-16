// Distant mountains for MountainRing: vertex colors, simple main light + ambient, no textures, no shadows.
// Mesh data (built by MountainRing):
//   color.rgb = ground color (forest / highland / rock)
//   color.a   = extra distance haze (0 = none, 1 = fully the haze color)
// The scene fog is applied like on the ground, so the foot of the mountains fades exactly as much as the ground next
// to it (no seam), but it is capped at _MaxFog so the far ranges keep their shape instead of vanishing.
Shader "Suburbsim/Mountains"
{
    Properties
    {
        _HazeColor ("Haze Color", Color) = (0.76, 0.83, 0.92, 1)
        _LightStrength ("Light Strength", Range(0, 2)) = 1
        _MaxFog ("Max Fog", Range(0, 1)) = 0.5
    }

    SubShader
    {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" "Queue" = "Geometry" }

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

        CBUFFER_START(UnityPerMaterial)
            half4 _HazeColor;
            half _LightStrength;
            half _MaxFog;
        CBUFFER_END
        ENDHLSL

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }
            Cull Back

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_fog

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                half4 color : COLOR;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                half3 normalWS : TEXCOORD0;
                half4 color : TEXCOORD1;
                half fogFactor : TEXCOORD2;
            };

            Varyings vert(Attributes v)
            {
                Varyings o;
                o.positionCS = TransformObjectToHClip(v.positionOS.xyz);
                o.normalWS = TransformObjectToWorldNormal(v.normalOS);
                o.color = v.color;
                o.fogFactor = ComputeFogFactor(o.positionCS.z);
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                half3 n = normalize(i.normalWS);
                Light light = GetMainLight();
                half ndl = saturate(dot(n, light.direction));
                // Only the sun's direction and hue: the vertex colors set the brightness, so a strong sun doesn't
                // bleach the far slopes (they are lit 0.55x..1.2x of their color, plus a little sky light)
                half3 tint = light.color / max(max(light.color.r, light.color.g), max(light.color.b, 0.001h));
                half3 lit = i.color.rgb * (tint * (0.55h + 0.65h * ndl) * _LightStrength + SampleSH(n) * 0.15h);
                lit = lerp(lit, _HazeColor.rgb, i.color.a);

                // How much of the surface shows through the fog (1 = no fog, also when fog is off), capped
                half visible = MixFogColor(half3(1, 1, 1), half3(0, 0, 0), i.fogFactor).r;
                visible = max(visible, 1.0h - _MaxFog);
                lit = lerp(unity_FogColor.rgb, lit, visible);
                return half4(lit, 1);
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }
            ZWrite On
            ColorMask R

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag

            float4 vert(float4 positionOS : POSITION) : SV_POSITION
            {
                return TransformObjectToHClip(positionOS.xyz);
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
