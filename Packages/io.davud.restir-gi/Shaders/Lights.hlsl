// Direct light from the punctual lights (point, spot, directional) at a surface point, each with its own shadow ray.
#ifndef RESTIR_GI_LIGHTS_INCLUDED
#define RESTIR_GI_LIGHTS_INCLUDED

#include "Packages/com.kurisu.illusion-render-pipelines/ShaderLibrary/PathTracing/PathTracingLightTargets.hlsl"
#include "Packages/io.davud.restir-gi/Shaders/Common.hlsl"

// Matches ReSTIRGILight in ReSTIRGILights.cs.
struct ReSTIRGILight
{
    // xyz: world position; w: 0 point, 1 spot, 2 directional.
    float4 positionType;
    // xyz: where the light points; w: range.
    float4 directionRange;
    // rgb: irradiance at unit distance (colour times intensity times pi); w: cookie slice or -1.
    float4 colorCookie;
    // x, y: URP's spot attenuation, saturate(cos * x + y) squared; z: tan of half the outer angle.
    float4 spot;
    float4 right;
    float4 up;
};

StructuredBuffer<ReSTIRGILight> _ReSTIRGILights;
Texture2DArray<float4> _ReSTIRGICookies;

#define RESTIR_GI_COOKIE_SIZE 256
// Directional lights are tested for shadows this far.
#define RESTIR_GI_DIRECTIONAL_DISTANCE 1e4
#define RESTIR_GI_LIGHT_MIN_DISTANCE 1e-6

// A spot's cookie where the way from the light to the point crosses it, as URP projects it over the outer cone.
float3 ReSTIRGISpotCookie(ReSTIRGILight light, float3 fromLight)
{
    const float3 local = float3(dot(fromLight, light.right.xyz), dot(fromLight, light.up.xyz), dot(fromLight, light.directionRange.xyz));
    const float2 uv = 0.5 + 0.5 * local.xy / (local.z * light.spot.z);
    const int2 texel = clamp(int2(uv * RESTIR_GI_COOKIE_SIZE), 0, RESTIR_GI_COOKIE_SIZE - 1);
    return _ReSTIRGICookies.Load(int4(texel, int(light.colorCookie.w), 0)).rgb;
}

// The light's irradiance on a point with this normal, before shadows, and the way to the light. URP's falloff: inverse
// square with a smooth window at the range, and for spots a squared ramp from the outer to the inner angle.
float3 ReSTIRGILightIrradiance(ReSTIRGILight light, float3 position, float3 normal, out float3 toLight, out float lightDistance)
{
    if (light.positionType.w > 1.5)
    {
        toLight = -light.directionRange.xyz;
        lightDistance = RESTIR_GI_DIRECTIONAL_DISTANCE;
        return light.colorCookie.rgb * saturate(dot(normal, toLight));
    }
    const float3 offset = light.positionType.xyz - position;
    const float distance2 = max(dot(offset, offset), RESTIR_GI_LIGHT_MIN_DISTANCE);
    lightDistance = sqrt(distance2);
    toLight = offset / lightDistance;
    const float cosine = dot(normal, toLight);
    const float range2 = light.directionRange.w * light.directionRange.w;
    if (cosine <= 0.0 || distance2 >= range2)
        return 0.0;
    // attenuation windowing to prevent sudden range cuts.
    const float window = saturate(1.0 - (distance2 * distance2) / (range2 * range2));
    float3 attenuation = window * window / distance2;
    if (light.positionType.w > 0.5)
    {
        const float cone = saturate(dot(-toLight, light.directionRange.xyz) * light.spot.x + light.spot.y);
        attenuation *= cone * cone;
        if (cone > 0.0 && light.colorCookie.w >= 0.0)
            attenuation *= ReSTIRGISpotCookie(light, -offset);
    }
    return light.colorCookie.rgb * attenuation * cosine;
}

// How much light gets from a ray origin to a point at this distance: 0 when blocked, a colour through transmissive
// surfaces, 1 otherwise. Casters on every shadow layer block.
float3 ReSTIRGIVisibility(float3 origin, float3 direction, float lightDistance)
{
    RayDesc ray;
    ray.Origin = origin;
    ray.Direction = direction;
    ray.TMin = 0.0;
    ray.TMax = max(lightDistance - _ReSTIRGIConstants[0].rayBias, 0.0);
    IllusionPathPayload payload = PathTracingCreatePayload(PT_RAY_VISIBILITY, 0, 0.0, 0.0);
    payload.hitT = 0.0;
    payload.diffuseOpacity = PathTracingPackHalf4(float4(1.0, 1.0, 1.0, 0.0));
    payload.parameters.x = 0xFFFFFFFFu;
    PathTracingInlineHit hit;
    const uint flags = RAY_FLAG_ACCEPT_FIRST_HIT_AND_END_SEARCH | PathTracingShadowRayFlags(payload.parameters.x);
    if (PathTracingInlineTraceHit(_ReSTIRGIScene, flags, PT_INSTANCE_SHADOW, ray, payload, hit))
        return 0.0;
    return PathTracingUnpackHalf4(payload.diffuseOpacity).rgb;
}

// The shadowed irradiance of every light on a point. Rays leave from above the face the normal is on.
float3 ReSTIRGIDirectIrradiance(float3 position, float3 normal, float3 faceNormal)
{
    const uint count = _ReSTIRGIConstants[0].lightCount;
    const float3 origin = ReSTIRGIOffsetRay(position, faceNormal);
    float3 irradiance = 0.0;
    for (uint i = 0; i < count; i++)
    {
        float3 toLight;
        float lightDistance;
        const float3 unshadowed = ReSTIRGILightIrradiance(_ReSTIRGILights[i], position, normal, toLight, lightDistance);
        if (any(unshadowed > 0.0))
            irradiance += unshadowed * ReSTIRGIVisibility(origin, toLight, lightDistance);
    }
    return irradiance;
}

#endif
