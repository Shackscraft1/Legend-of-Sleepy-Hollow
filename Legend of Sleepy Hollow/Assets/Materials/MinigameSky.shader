Shader "Skybox/Hollow Minigames"
{
    Properties
    {
        _Zenith("Zenith", Color) = (0.11, 0.25, 0.44, 1)
        _Horizon("Horizon", Color) = (0.62, 0.77, 0.86, 1)
        _Below("Below", Color) = (0.19, 0.28, 0.41, 1)
        _Cloud("Cirrus", Color) = (0.92, 0.88, 0.8, 1)
        _Light("Sunlight", Color) = (1, 0.67, 0.4, 1)
        _LightDirection("Sun Direction", Vector) = (0.65, 0.11, -0.75, 0)
    }
    SubShader
    {
        Tags { "Queue"="Background" "RenderType"="Background" "PreviewType"="Skybox" "RenderPipeline"="UniversalPipeline" }
        Cull Off
        ZWrite Off

        Pass
        {
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _Zenith, _Horizon, _Below, _Cloud, _Light;
                float4 _LightDirection;
            CBUFFER_END

            struct Attributes { float3 positionOS : POSITION; };
            struct Varyings { float4 positionCS : SV_POSITION; float3 direction : TEXCOORD0; };

            Varyings Vert(Attributes input)
            {
                Varyings output;
                output.positionCS = TransformObjectToHClip(input.positionOS);
                output.direction = input.positionOS;
                return output;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                float3 d = normalize(input.direction);
                float height = d.y;
                half3 sky = lerp(_Horizon.rgb, _Zenith.rgb, smoothstep(0.0, 0.88, height));
                sky = lerp(sky, _Below.rgb, smoothstep(0.02, 0.76, -height));

                float towardLight = saturate(dot(d, normalize(_LightDirection.xyz)));
                sky = lerp(sky, _Light.rgb, towardLight * towardLight * towardLight * 0.36);
                sky += _Light.rgb * smoothstep(0.9992, 0.99975, towardLight) * 0.65;

                // Two oriented waves form thin, irregular cloud banks without texture reads.
                float cloudPhase = height * 64.0 + sin(dot(d.xz, float2(4.0, 7.0)) + height * 7.0) * 2.0;
                float wisps = smoothstep(0.31, 0.72, sin(cloudPhase) * 0.6 + sin(dot(d.xz, float2(21.0, -11.0)) + height * 31.0) * 0.4);
                wisps *= smoothstep(-0.17, 0.11, height) * (1.0 - smoothstep(0.34, 0.72, height));
                return half4(lerp(sky, _Cloud.rgb, wisps * 0.3), 1);
            }
            ENDHLSL
        }
    }
}
