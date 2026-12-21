// Override shader for the DLSS Ray Reconstruction guides. It draws every opaque renderer with its own material's properties
// and writes the albedos the frame was shaded with, and the motion of the reflection each pixel shows.
Shader "Hidden/Illusion/RayReconstructionGuides"
{
    SubShader
    {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" }

        Pass
        {
            Name "RayReconstructionGuides"
            ZWrite Off
            ZTest LEqual
            Cull [_Cull]

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma shader_feature_local_fragment _ALPHATEST_ON
            #pragma shader_feature_local_fragment _METALLICSPECGLOSSMAP
            #pragma shader_feature_local_fragment _SPECULAR_SETUP
            #pragma multi_compile_instancing

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            // The material's own properties, outside the SRP Batcher layout since they belong to other shaders.
            TEXTURE2D(_BaseMap);
            SAMPLER(sampler_BaseMap);
            TEXTURE2D(_MetallicGlossMap);
            SAMPLER(sampler_MetallicGlossMap);
            TEXTURE2D(_SpecGlossMap);
            SAMPLER(sampler_SpecGlossMap);
            float4 _BaseMap_ST;
            half4 _BaseColor;
            half4 _SpecColor;
            half _Metallic;
            half _Cutoff;

            Texture2D<float4> _RayReconstructionNormals;
            Texture2D<float4> _RayReconstructionForwardGBuffer;
            Texture2D<float2> _RayReconstructionMotion;
            // Ray traced GI's specular signal, with the hit distance in alpha.
            Texture2D<float4> _RayReconstructionSpecularHit;
            uint _RayReconstructionHasSpecularHit;

            // Below this roughness the reflection moves with its image rather than with the surface.
            static const float kSpecularMotionRoughness = 0.25;

            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float2 uv : TEXCOORD1;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            Varyings Vert(Attributes input)
            {
                Varyings output;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, output);
                output.positionWS = TransformObjectToWorld(input.positionOS.xyz);
                output.positionCS = TransformWorldToHClip(output.positionWS);
                output.uv = TRANSFORM_TEX(input.uv, _BaseMap);
                return output;
            }

            // Karis' fit of the split-sum specular term, as the DLSS Ray Reconstruction guide uses.
            half3 EnvironmentBRDF(half3 f0, half roughness, half nDotV)
            {
                const half4 c0 = half4(-1.0, -0.0275, -0.572, 0.022);
                const half4 c1 = half4(1.0, 0.0425, 1.04, -0.04);
                half4 r = roughness * c0 + c1;
                half a004 = min(r.x * r.x, exp2(-9.28 * nDotV)) * r.x + r.y;
                half2 ab = half2(-1.04, 1.04) * a004 + r.zw;
                return f0 * ab.x + ab.y;
            }

            // The motion, in URP's motion vector convention, of the mirror image a ray of this length reflects.
            float2 ReflectionMotion(float3 positionWS, float3 viewDirection, float3 normal, float3 reflectionRay)
            {
                float3 axis = normal;
                float z = dot(axis, reflectionRay);
                if (z < 0.0)
                {
                    axis = -axis;
                    z = -z;
                }
                z = max(z, 1e-5);
                float s = axis.z < 0.0 ? -1.0 : 1.0;
                float a = -1.0 / (s + axis.z);
                float b = axis.x * axis.y * a;
                float3 xAxis = float3(1.0 + s * axis.x * axis.x * a, s * b, -s * axis.x);
                float3 yAxis = float3(b, s + axis.y * axis.y * a, -axis.y);
                float3 image = float3(dot(xAxis, reflectionRay), dot(yAxis, reflectionRay), -z);
                float3 imageWS = positionWS + viewDirection * length(image);

                float4 current = mul(_NonJitteredViewProjMatrix, float4(imageWS, 1.0));
                float4 previous = mul(_PrevViewProjMatrix, float4(imageWS, 1.0));
                float2 velocity = current.xy / current.w - previous.xy / previous.w;
            #if UNITY_UV_STARTS_AT_TOP
                velocity.y = -velocity.y;
            #endif
                return velocity * 0.5;
            }

            void Frag(Varyings input, out half4 diffuseAlbedo : SV_Target0, out half4 specularAlbedo : SV_Target1,
                out float4 specularMotion : SV_Target2)
            {
                UNITY_SETUP_INSTANCE_ID(input);
                half4 base = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, input.uv) * _BaseColor;
            #if defined(_ALPHATEST_ON)
                clip(base.a - _Cutoff);
            #endif

            #if defined(_SPECULAR_SETUP)
                #if defined(_METALLICSPECGLOSSMAP)
                half3 f0 = SAMPLE_TEXTURE2D(_SpecGlossMap, sampler_SpecGlossMap, input.uv).rgb;
                #else
                half3 f0 = _SpecColor.rgb;
                #endif
                half3 diffuse = base.rgb * (1.0 - max(f0.r, max(f0.g, f0.b)));
            #else
                #if defined(_METALLICSPECGLOSSMAP)
                half metallic = SAMPLE_TEXTURE2D(_MetallicGlossMap, sampler_MetallicGlossMap, input.uv).r;
                #else
                half metallic = _Metallic;
                #endif
                half3 f0 = lerp(0.04, base.rgb, metallic);
                half3 diffuse = base.rgb * (1.0 - metallic) * 0.96;
            #endif

                int3 texel = int3(input.positionCS.xy, 0);
                float3 normal = _RayReconstructionNormals.Load(texel).xyz;
                normal = dot(normal, normal) > 1e-6 ? normalize(normal) : float3(0.0, 1.0, 0.0);
                half roughness = 1.0 - _RayReconstructionForwardGBuffer.Load(texel).r;
                float3 viewDirection = normalize(input.positionWS - GetCameraPositionWS());
                half nDotV = saturate(dot(normal, -viewDirection));

                diffuseAlbedo = half4(diffuse, 1.0);
                specularAlbedo = half4(EnvironmentBRDF(f0, roughness, nDotV), 1.0);

                // z marks a reflection motion; elsewhere the reflection moves with the surface.
                specularMotion = 0.0;
                float hitDistance = _RayReconstructionHasSpecularHit != 0 ? _RayReconstructionSpecularHit.Load(texel).a : 0.0;
                if (hitDistance > 1e-3 && roughness < kSpecularMotionRoughness)
                {
                    float3 reflectionRay = reflect(viewDirection, normal) * hitDistance;
                    specularMotion = float4(ReflectionMotion(input.positionWS, viewDirection, normal, reflectionRay), 1.0, 0.0);
                }
            }
            ENDHLSL
        }
    }
}
