// Soft additive vision cone. Unlit, transparent, no depth write, drawn from a mesh whose UVs carry
// the angular position across the fan in U (-1 at one rim, +1 at the other) and the normalised
// distance from the eye in V. Everything about the look is those two numbers.
Shader "Scientist/VisionCone"
{
    Properties
    {
        _Color ("Color", Color) = (0.35, 0.72, 1.0, 0.18)
        _Intensity ("Intensity", Range(0, 4)) = 1
        _EdgeSoftness ("Edge Softness", Range(0.01, 1)) = 0.45
        _NearFade ("Near Fade", Range(0, 0.6)) = 0.12
        _FarFade ("Far Fade", Range(0, 1)) = 0.85
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Transparent"
            "Queue" = "Transparent"
            "RenderPipeline" = "UniversalPipeline"
            "IgnoreProjector" = "True"
        }

        Pass
        {
            Name "VisionCone"
            Tags { "LightMode" = "UniversalForward" }

            // Additive: the cone brightens what is under it instead of tinting it flat, which is what
            // makes it read as light rather than as a decal.
            Blend SrcAlpha One
            ZWrite Off
            ZTest LEqual
            Cull Off

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 uv         : TEXCOORD0;
            };

            struct Varyings
            {
                float4 positionHCS : SV_POSITION;
                float2 uv          : TEXCOORD0;
            };

            CBUFFER_START(UnityPerMaterial)
                float4 _Color;
                float  _Intensity;
                float  _EdgeSoftness;
                float  _NearFade;
                float  _FarFade;
            CBUFFER_END

            Varyings vert (Attributes IN)
            {
                Varyings OUT;
                OUT.positionHCS = TransformObjectToHClip(IN.positionOS.xyz);
                OUT.uv = IN.uv;
                return OUT;
            }

            half4 frag (Varyings IN) : SV_Target
            {
                // Sides: fade out toward both rims so the cone has no hard straight edge.
                float rim = 1.0 - smoothstep(1.0 - _EdgeSoftness, 1.0, abs(IN.uv.x));

                // Length: dim at his feet and toward the far end, brightest in the middle of the
                // reach - a hard bright line at the range limit reads as a rendering error.
                float d = saturate(IN.uv.y);
                float near = smoothstep(0.0, max(_NearFade, 1e-4), d);
                float far  = 1.0 - smoothstep(1.0 - _FarFade, 1.0, d);

                float a = rim * near * far * _Color.a;
                return half4(_Color.rgb * _Intensity, a);
            }
            ENDHLSL
        }
    }

    FallBack Off
}
