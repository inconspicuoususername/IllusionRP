#ifndef PRT_WORLD_LIGHTING_INCLUDED
#define PRT_WORLD_LIGHTING_INCLUDED

#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/CommonLighting.hlsl"
#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/AreaLighting.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/RealtimeLights.hlsl"
#include "Packages/com.kurisu.illusion-render-pipelines/ShaderLibrary/Shadow/ShadowReceiverBias.hlsl"
#include "Packages/com.kurisu.illusion-render-pipelines/ShaderLibrary/AreaLight/AreaLightFade.hlsl"
#include "Packages/com.kurisu.illusion-render-pipelines/ShaderLibrary/AreaLight/EVSMSampling.hlsl"

// Values of PRTWorldLight.positionType.w, matching PRTWorldLightType in C#.
#define PRT_WORLD_LIGHT_DIRECTIONAL 0
#define PRT_WORLD_LIGHT_POINT 1
#define PRT_WORLD_LIGHT_SPOT 2
#define PRT_WORLD_LIGHT_RECTANGLE 3

// Keep in sync with PRTShadowFaceSource in PRTRelightLightingSnapshot.cs.
#define PRT_SHADOW_FACE_MAIN_LIGHT 1
#define PRT_SHADOW_FACE_ADDITIONAL_LIGHT 2
#define PRT_SHADOW_FACE_AREA_LIGHT_CONE 3
#define PRT_SHADOW_FACE_AREA_LIGHT_FACE 4

struct PRTWorldLight
{
    float4 positionType;
    float4 directionRange;
    float4 colorShadowStrength;
    float4 attenuation;
    float4 rightHalfWidth;
    float4 upHalfHeight;
    uint renderingLayers;
    uint objectLayers;
    uint cacheOffset;
    uint visibilityEpoch;
    uint faceOffset;
    uint faceCount;
    uint padding;
    uint flags;
};

struct PRTWorldShadowFace
{
    float4x4 worldToShadow;
    float4 atlasRect;
    float4 sphere;
    float4 receiverBias;
    float4 evsmParams;
    uint source;
    uint slice;
    uint face;
    uint padding;
};

StructuredBuffer<PRTWorldLight> _PRTWorldLights;
StructuredBuffer<PRTWorldShadowFace> _PRTWorldShadowFaces;
// Cached visibility per shadowed light and surfel: unorm8 shadow | 24-bit light visibility epoch << 8. Epoch 0 is empty.
RWStructuredBuffer<uint> _PRTWorldShadowCache;
RWStructuredBuffer<uint> _PRTWorldLightingStats;
Texture2D<float> _PRTWorldMainShadows;
Texture2D<float> _PRTWorldAdditionalShadows;
Texture2D _PRTWorldAreaLightShadows;
uint _PRTWorldLightCount;
uint _PRTWorldSurfelCount;
uint _PRTWorldStatsEnabled;

void PRTWorldStat(uint index)
{
    if (_PRTWorldStatsEnabled != 0)
        InterlockedAdd(_PRTWorldLightingStats[index], 1);
}

bool PRTWorldSampleFace(PRTWorldShadowFace face, float3 positionWS, float3 normalWS, float distanceScale, out float visibility)
{
    visibility = 0;
    if (face.sphere.w > 0 && dot(positionWS - face.sphere.xyz, positionWS - face.sphere.xyz) >= face.sphere.w)
        return false;
    if (face.receiverBias.z != 0)
    {
        positionWS += EvalShadow_NormalBiasProj(face.receiverBias.x, 1.0, normalWS,
            face.receiverBias.y != 0 ? distanceScale : 1.0);
    }
    float4 projected = mul(face.worldToShadow, float4(positionWS, 1));
    if (!all(isfinite(projected)) || projected.w <= 0) return false;
    float3 coord = projected.xyz / projected.w;
    bool outsideRect = any(coord.xy < face.atlasRect.xy) || any(coord.xy > face.atlasRect.zw);
    if (face.source == PRT_SHADOW_FACE_AREA_LIGHT_FACE)
    {
        // Another of the light's faces shows this point. Depth isn't tested: in front of the near plane nothing can
        // cast a shadow, and the moments return lit there.
        if (outsideRect) return false;
    }
    else if (outsideRect || coord.z <= 0 || coord.z >= 1)
    {
        return face.source == PRT_SHADOW_FACE_AREA_LIGHT_CONE; // Outside its cone an area light is dark, not unknown.
    }

    if (face.source == PRT_SHADOW_FACE_MAIN_LIGHT)
        visibility = _PRTWorldMainShadows.SampleCmpLevelZero(sampler_LinearClampCompare, coord.xy, coord.z);
    else if (face.source == PRT_SHADOW_FACE_ADDITIONAL_LIGHT)
        visibility = _PRTWorldAdditionalShadows.SampleCmpLevelZero(sampler_LinearClampCompare, coord.xy, coord.z);
    else if (face.source == PRT_SHADOW_FACE_AREA_LIGHT_CONE || face.source == PRT_SHADOW_FACE_AREA_LIGHT_FACE)
    {
        visibility = SampleShadow_EVSM_1tap(coord, face.evsmParams.y, face.evsmParams.z, face.evsmParams.xx,
            false, _PRTWorldAreaLightShadows, sampler_LinearClamp);
        if (face.source == PRT_SHADOW_FACE_AREA_LIGHT_CONE)
            visibility *= AreaLightShadowFadeAtlas(coord.xy, face.atlasRect.xy, face.atlasRect.zw - face.atlasRect.xy);
    }
    else
        visibility = FLT_INF;
    return isfinite(visibility);
}

float PRTWorldVisibility(PRTWorldLight light, uint surfelIndex, float3 positionWS, float3 normalWS, float lightDistance)
{
    PRTWorldStat(0);
    uint index = light.cacheOffset + surfelIndex;
    for (uint i = 0; i < light.faceCount; i++)
    {
        PRTWorldShadowFace face = _PRTWorldShadowFaces[light.faceOffset + i];
        float visibility;
        if (!PRTWorldSampleFace(face, positionWS, normalWS, lightDistance, visibility)) continue;
        visibility = saturate(visibility);
        _PRTWorldShadowCache[index] = (light.visibilityEpoch << 8) | uint(round(visibility * 255.0));
        PRTWorldStat(4);
        return visibility;
    }
    PRTWorldStat(2);
    uint entry = _PRTWorldShadowCache[index];
    if ((entry >> 8) == light.visibilityEpoch)
    {
        PRTWorldStat(1);
        return float(entry & 0xFFu) / 255.0;
    }
    PRTWorldStat(3);
    return 1;
}

// Diffuse light from a rectangle, without shadows, cookies or barn doors. Matches the Lambert diffuse of
// EvaluateBSDF_Area in AreaLightEvaluation.hlsl, so bounced and direct light agree in brightness.
float3 EvaluatePRTWorldRectangle(PRTWorldLight light, float3 toLight, float3 normal)
{
    // float3 toLight = light.positionType.xyz - position;
    // The light only shines along its forward axis; directionRange.xyz points the other way.
    if (dot(toLight, light.directionRange.xyz) <= 0) return 0;

    float halfWidth = light.rightHalfWidth.w;
    float halfHeight = light.upHalfHeight.w;
    float attenuation = PillowWindowing(toLight, light.rightHalfWidth.xyz, light.upHalfHeight.xyz,
        halfWidth, halfHeight, light.attenuation.x, light.attenuation.y);
    if (attenuation <= 0) return 0;

    // Corners relative to the surface point, in a frame whose z axis is the surface normal.
    float3x3 frame = GetLocalFrame(normal);
    float3 center = mul(frame, toLight);
    float3 right = mul(frame, light.rightHalfWidth.xyz) * halfWidth;
    float3 up = mul(frame, light.upHalfHeight.xyz) * halfHeight;
    float4x3 corners;
    corners[0] = center - right - up;
    corners[1] = center - right + up;
    corners[2] = center + right + up;
    corners[3] = center + right - up;

    float3 formFactor;
    // URP's direct lighting leaves out Lambert's 1/PI, so the normalized irradiance is scaled up by PI to match.
    return light.colorShadowStrength.rgb * (PolygonIrradiance(corners, formFactor) * attenuation * PI);
}

float3 EvaluatePRTWorldLighting(float3 position, float3 normal, uint renderingLayerMask, uint objectLayerMask, uint surfelIndex)
{
    float3 lighting = 0;
    for (uint i = 0; i < _PRTWorldLightCount; i++)
    {
        PRTWorldLight light = _PRTWorldLights[i];
        if ((objectLayerMask & light.objectLayers) == 0) continue;
        
        if ((light.flags & 4u) != 0 && (renderingLayerMask & light.renderingLayers) == 0) continue;
        
        float3 lightingIn;
        
        bool directional = light.positionType.w == PRT_WORLD_LIGHT_DIRECTIONAL;
        float3 lightVector = directional ? light.directionRange.xyz : light.positionType.xyz - position;
        float distanceSqr = max(dot(lightVector, lightVector), HALF_MIN_SQRT);
        
        if (light.positionType.w == PRT_WORLD_LIGHT_RECTANGLE)
        {
            lightingIn = EvaluatePRTWorldRectangle(light, lightVector, normal);
        } else
        {
            float3 direction = lightVector * rsqrt(distanceSqr);
            float attenuation = directional ? 1 : DistanceAttenuation(distanceSqr, light.attenuation.xy);
            if (light.positionType.w == PRT_WORLD_LIGHT_SPOT) attenuation *= AngleAttenuation(light.directionRange.xyz, direction, light.attenuation.zw);
            float cosine = saturate(dot(normal, direction));
            if (cosine <= 0 || attenuation <= 0) continue;
            lightingIn = light.colorShadowStrength.rgb * (cosine * attenuation);
        }
        
        float visibility = 1;
        if ((light.flags & 1u) != 0)
        {
            visibility = PRTWorldVisibility(light, surfelIndex, position, normal, sqrt(distanceSqr));
            visibility = lerp(1, visibility, saturate(light.colorShadowStrength.w));
        }
        
        lighting += lightingIn * visibility;
    }
    return lighting;
}

#endif
