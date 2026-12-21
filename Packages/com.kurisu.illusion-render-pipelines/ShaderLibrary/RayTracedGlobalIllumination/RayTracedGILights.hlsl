#ifndef ILLUSION_RAY_TRACED_GI_LIGHTS_INCLUDED
#define ILLUSION_RAY_TRACED_GI_LIGHTS_INCLUDED

// The tracked lights in this and the previous frame, and how much their direct light on a surface point changed. The
// includer declares SceneBVH first.

#include "Packages/com.kurisu.illusion-render-pipelines/ShaderLibrary/PathTracing/PathTracingPayload.hlsl"
#include "Packages/com.kurisu.illusion-render-pipelines/ShaderLibrary/PathTracing/PathTracingLightTargets.hlsl"
#include "Packages/com.kurisu.illusion-render-pipelines/ShaderLibrary/RayTracedGlobalIllumination/RayTracedGIConstants.hlsl"
#include "Packages/com.kurisu.illusion-render-pipelines/ShaderLibrary/RayTracedGlobalIllumination/RayTracedGIReceiver.hlsl"

// A light in this and the previous frame. Must match TrackedLight in PathTracingLightCollector.cs.
struct RayTracedGILight
{
    // w: 0 point, 1 spot, 2 directional.
    float4 positionType;
    float4 directionRange;
    float4 colorCosOuter;
    float4 previousPositionSoftness;
    float4 previousDirection;
    float4 previousColor;
};
StructuredBuffer<RayTracedGILight> t_RayTracedGILights;

// Whether light travels between a point above a surface and a point a distance away.
bool RayTracedGILightVisible(float3 origin, float3 direction, float distance)
{
    RayDesc ray;
    ray.Origin = origin;
    ray.Direction = direction;
    ray.TMin = 0.0;
    ray.TMax = max(distance - t_RayTracedGIConstants[0].view.rayBias, 0.0);
    IllusionPathPayload payload = PathTracingCreatePayload(PT_RAY_VISIBILITY, 0, 0.0, 0.0);
    payload.hitT = 0.0;
    payload.diffuseOpacity = PathTracingPackHalf4(float4(1.0, 1.0, 1.0, 0.0));
    payload.parameters.x = 0xFFFFFFFFu;
    TraceRay(SceneBVH, RAY_FLAG_ACCEPT_FIRST_HIT_AND_END_SEARCH | RAY_FLAG_SKIP_CLOSEST_HIT_SHADER | PathTracingShadowRayFlags(payload.parameters.x), PT_INSTANCE_SHADOW, 0, 1, 0, ray, payload);
    return payload.hitT < 0.0 && any(PathTracingUnpackHalf4(payload.diffuseOpacity).rgb > 0.0);
}

// The unshadowed irradiance of one state of a light on a surface point, with the way to the light.
float3 RayTracedGILightIrradiance(RayTracedGILight light, float3 lightPosition, float3 lightDirection, float3 color,
    float3 position, float3 normal, out float3 toLight, out float lightDistance)
{
    if (light.positionType.w > 1.5)
    {
        toLight = -lightDirection;
        lightDistance = t_RayTracedGIConstants[0].view.environmentDistance;
        return color * saturate(dot(normal, toLight));
    }
    const float3 offset = lightPosition - position;
    const float distance2 = max(dot(offset, offset), 1e-6);
    lightDistance = sqrt(distance2);
    toLight = offset / lightDistance;
    const float range2 = light.directionRange.w * light.directionRange.w;
    const float window = saturate(1.0 - (distance2 * distance2) / (range2 * range2));
    float attenuation = window * window / distance2;
    if (light.positionType.w > 0.5)
        attenuation *= smoothstep(light.colorCosOuter.w, light.colorCosOuter.w + light.previousPositionSoftness.w, dot(-toLight, lightDirection));
    return color * attenuation * saturate(dot(normal, toLight));
}

// The shadowed direct irradiance of the tracked lights on a surface point, in the previous and this frame. Returns x, the
// signed change of its luminance, and y, the larger of both luminances.
float2 RayTracedGIDirectLight(float3 position, float3 normal, out float3 before, out float3 after)
{
    before = 0.0;
    after = 0.0;
    const RayTracedGIView view = t_RayTracedGIConstants[0].view;
    const uint count = t_RayTracedGIConstants[0].relightCount;
    if (count == 0)
        return 0.0;
    const float viewDepth = max(dot(position - view.cameraPosition, view.cameraForward), 0.0);
    const float3 origin = RayTracedGIRayOrigin(position, normal, viewDepth, view);
    for (uint i = 0; i < count; i++)
    {
        const RayTracedGILight light = t_RayTracedGILights[i];
        float3 toLight, toPrevious;
        float lightDistance, previousDistance;
        const float3 now = RayTracedGILightIrradiance(light, light.positionType.xyz, light.directionRange.xyz, light.colorCosOuter.rgb,
            position, normal, toLight, lightDistance);
        const float3 then = RayTracedGILightIrradiance(light, light.previousPositionSoftness.xyz, light.previousDirection.xyz, light.previousColor.rgb,
            position, normal, toPrevious, previousDistance);
        const bool lit = any(now > 0.0);
        const bool wasLit = any(then > 0.0);
        if (!lit && !wasLit)
            continue;
        const bool visible = lit && RayTracedGILightVisible(origin, toLight, lightDistance);
        // The shadow only differs when the way to the light does.
        const bool sameWay = lit && dot(toLight, toPrevious) > 0.999999 && abs(lightDistance - previousDistance) < 1e-4 * lightDistance;
        const bool wasVisible = wasLit && (sameWay ? visible : RayTracedGILightVisible(origin, toPrevious, previousDistance));
        if (visible) after += now;
        if (wasVisible) before += then;
    }
    const float3 weights = float3(0.2126, 0.7152, 0.0722);
    const float beforeLuminance = dot(before, weights);
    const float afterLuminance = dot(after, weights);
    return float2(afterLuminance - beforeLuminance, max(beforeLuminance, afterLuminance));
}

#endif
