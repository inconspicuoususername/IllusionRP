// Direct light from the punctual lights (point, spot, directional) at a surface point, each with its own shadow ray.
// Static lights are cached in reused samples; dynamic ones (ReSTIRGIDynamicLight) are evaluated live every frame.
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
StructuredBuffer<ReSTIRGILight> _ReSTIRGIDynamicLights;
// Last frame's dynamic lights, for resampling weights in last frame's domain.
StructuredBuffer<ReSTIRGILight> _ReSTIRGIPreviousDynamicLights;
// Static lights that changed this frame, as they were and as they are: history lit by them is dropped.
StructuredBuffer<ReSTIRGILight> _ReSTIRGIChangedLights;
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

// The shadowed irradiance of one light on a point. Rays leave from above the face the normal is on.
float3 ReSTIRGIShadowedIrradiance(ReSTIRGILight light, float3 position, float3 normal, float3 origin)
{
    float3 toLight;
    float lightDistance;
    const float3 unshadowed = ReSTIRGILightIrradiance(light, position, normal, toLight, lightDistance);
    return any(unshadowed > 0.0) ? unshadowed * ReSTIRGIVisibility(origin, toLight, lightDistance) : 0.0;
}

// The shadowed irradiance of the static lights on a point.
float3 ReSTIRGIStaticIrradiance(float3 position, float3 normal, float3 faceNormal)
{
    const uint count = _ReSTIRGIConstants[0].lightCount;
    const float3 origin = ReSTIRGIOffsetRay(position, faceNormal);
    float3 irradiance = 0.0;
    for (uint i = 0; i < count; i++)
        irradiance += ReSTIRGIShadowedIrradiance(_ReSTIRGILights[i], position, normal, origin);
    return irradiance;
}

// The shadowed irradiance of the dynamic lights on a point, this frame's or last frame's.
float3 ReSTIRGIDynamicIrradiance(float3 position, float3 normal, float3 faceNormal, bool previous)
{
    const ReSTIRGIConstants c = _ReSTIRGIConstants[0];
    const uint count = previous ? c.previousDynamicLightCount : c.dynamicLightCount;
    const float3 origin = ReSTIRGIOffsetRay(position, faceNormal);
    float3 irradiance = 0.0;
    for (uint i = 0; i < count; i++)
    {
        // No ternary on structs in HLSL.
        ReSTIRGILight light = _ReSTIRGIDynamicLights[i];
        if (previous)
            light = _ReSTIRGIPreviousDynamicLights[i];
        irradiance += ReSTIRGIShadowedIrradiance(light, position, normal, origin);
    }
    return irradiance;
}

float3 ReSTIRGIDirectIrradiance(float3 position, float3 normal, float3 faceNormal)
{
    return ReSTIRGIStaticIrradiance(position, normal, faceNormal) + ReSTIRGIDynamicIrradiance(position, normal, faceNormal, false);
}

// Light tracing (LightTrace.hlsl) sends rays uniformly over a light's cone: a spot's outer cone, a point light's sphere.
// Directional lights aren't light-traced. The cosine of the cone's half angle; above 1 means none.
float ReSTIRGILightConeCos(ReSTIRGILight light)
{
    if (light.positionType.w > 1.5)
        return 2.0;
    return light.positionType.w > 0.5 ? rsqrt(1.0 + light.spot.z * light.spot.z) : -1.0;
}

// The density of a light-traced direction, per solid angle.
float ReSTIRGIConePdf(float coneCos)
{
    return 1.0 / (2.0 * RESTIR_GI_PI * (1.0 - coneCos));
}

float3 ReSTIRGISampleCone(float3 axis, float coneCos, float2 u)
{
    const float cosTheta = 1.0 - u.x * (1.0 - coneCos);
    const float sinTheta = sqrt(max(0.0, 1.0 - cosTheta * cosTheta));
    const float phi = 2.0 * RESTIR_GI_PI * u.y;
    const float3 tangent = normalize(abs(axis.y) < 0.999 ? cross(axis, float3(0, 1, 0)) : cross(axis, float3(1, 0, 0)));
    const float3 bitangent = cross(axis, tangent);
    return normalize(tangent * (sinTheta * cos(phi)) + bitangent * (sinTheta * sin(phi)) + axis * cosTheta);
}

// The area density with which tracing a light finds a point whose face (normal) looks toward it, before visibility:
// the direction's density times the cosine at the point over the distance squared. 0 outside the cone or range.
float ReSTIRGILightTracedDensity(ReSTIRGILight light, float3 position, float3 faceNormal)
{
    const float coneCos = ReSTIRGILightConeCos(light);
    if (coneCos > 1.0)
        return 0.0;
    const float3 offset = position - light.positionType.xyz;
    const float distance2 = dot(offset, offset);
    if (distance2 <= 1e-8 || distance2 >= light.directionRange.w * light.directionRange.w)
        return 0.0;
    const float3 direction = offset * rsqrt(distance2);
    const float cosine = dot(faceNormal, -direction);
    if (cosine <= 0.0 || (light.positionType.w > 0.5 && dot(direction, light.directionRange.xyz) < coneCos))
        return 0.0;
    return ReSTIRGIConePdf(coneCos) * cosine / distance2;
}

// Whether a static light that changed this frame reaches (or reached) a point, shadows aside: in range, inside the
// cone and in front of the surface. Samples there were lit differently than now.
bool ReSTIRGIChangedLightReaches(float3 position, float3 normal)
{
    const uint count = _ReSTIRGIConstants[0].changedLightCount;
    for (uint i = 0; i < count; i++)
    {
        float3 toLight;
        float lightDistance;
        if (any(ReSTIRGILightIrradiance(_ReSTIRGIChangedLights[i], position, normal, toLight, lightDistance) > 0.0))
            return true;
    }
    return false;
}

#endif
