// Flat ground grid of the grid mode (ViewportEnvironmentMode), Blender style:
// - thin lines every 1 m, stronger lines every _MajorStep m, drawn from world XZ so they stay put as the quad follows
//   the camera;
// - the two horizontal axes through the origin: X (East-West) red, Z (North-South) green. No vertical axis;
// - lines keep a constant pixel width and are anti-aliased with fwidth; a line set fades out before its cells get
//   too small on screen, so far away there is no moire;
// - everything fades out with the horizontal distance from the camera (_Fade: camera x, z, fade start, fade end).
// Transparent, no depth write: models hide the grid behind them; the plot outline draws over it.
Shader "Suburbsim/Viewport Grid"
{
    Properties
    {
        _MinorColor ("Minor Lines (1 m)", Color) = (1, 1, 1, 0.10)
        _MajorColor ("Major Lines", Color) = (1, 1, 1, 0.22)
        _AxisXColor ("X Axis (East-West)", Color) = (0.85, 0.36, 0.36, 0.9)
        _AxisZColor ("Z Axis (North-South)", Color) = (0.5, 0.71, 0.29, 0.9)
        _MajorStep ("Major Step (m)", Float) = 5
        _Fade ("Fade (camera x, z, start, end)", Vector) = (0, 0, 100, 300)
    }

    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent-50" "RenderPipeline" = "UniversalPipeline" "IgnoreProjector" = "True" }

        Pass
        {
            Name "Grid"
            Tags { "LightMode" = "UniversalForward" }
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            ZTest LEqual
            Cull Off

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _MinorColor;
                half4 _MajorColor;
                half4 _AxisXColor;
                half4 _AxisZColor;
                float _MajorStep;
                float4 _Fade;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
            };

            Varyings vert(Attributes input)
            {
                Varyings o;
                o.positionWS = TransformObjectToWorld(input.positionOS.xyz);
                o.positionCS = TransformWorldToHClip(o.positionWS);
                return o;
            }

            // Coverage (0..1) of grid lines width pixels wide, for a coordinate measured in cells
            float GridLines(float2 coord, float width)
            {
                float2 d = max(fwidth(coord), 1e-5);
                float2 dist = abs(frac(coord - 0.5) - 0.5) / d; // Pixels to the nearest line
                return 1.0 - saturate(min(dist.x, dist.y) - (width * 0.5 - 0.5));
            }

            // 1 while a cell is big on screen, fading to 0 as it shrinks towards a few pixels
            float CellFade(float2 coord)
            {
                float2 d = fwidth(coord); // Cells per pixel
                return 1.0 - saturate((max(d.x, d.y) - 0.12) / 0.18);
            }

            // Coverage of a single line along value = 0
            float AxisLine(float value, float width)
            {
                float dist = abs(value) / max(fwidth(value), 1e-5);
                return 1.0 - saturate(dist - (width * 0.5 - 0.5));
            }

            half4 Over(half4 below, half3 color, half alpha)
            {
                half a = alpha + below.a * (1.0h - alpha);
                half3 rgb = a > 0.0h ? (color * alpha + below.rgb * below.a * (1.0h - alpha)) / a : color;
                return half4(rgb, a);
            }

            half4 frag(Varyings input) : SV_Target
            {
                float2 xz = input.positionWS.xz;
                float2 majorCoord = xz / max(_MajorStep, 1.0);

                half minor = GridLines(xz, 1.0) * CellFade(xz);
                half major = GridLines(majorCoord, 1.5) * CellFade(majorCoord);
                half axisX = AxisLine(xz.y, 2.0); // The X axis runs along z = 0
                half axisZ = AxisLine(xz.x, 2.0); // The Z axis runs along x = 0

                half4 c = half4(_MinorColor.rgb, 0.0h);
                c = Over(c, _MinorColor.rgb, _MinorColor.a * minor);
                c = Over(c, _MajorColor.rgb, _MajorColor.a * major);
                c = Over(c, _AxisXColor.rgb, _AxisXColor.a * axisX);
                c = Over(c, _AxisZColor.rgb, _AxisZColor.a * axisZ);

                float distance = length(xz - _Fade.xy);
                c.a *= 1.0 - smoothstep(_Fade.z, _Fade.w, distance);
                return c;
            }
            ENDHLSL
        }
    }
}
