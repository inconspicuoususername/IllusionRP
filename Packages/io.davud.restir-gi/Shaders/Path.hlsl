// Paths: the first surface along a ray, shaded by its material, and the light leaving a hit back along the ray that found
// it (its emission, the direct light of every punctual light, then more diffuse bounces). Shared by the pixels' initial
// samples and the light-traced samples.
#ifndef RESTIR_GI_PATH_INCLUDED
#define RESTIR_GI_PATH_INCLUDED

#include "Packages/io.davud.restir-gi/Shaders/Common.hlsl"
#include "Packages/io.davud.restir-gi/Shaders/Lights.hlsl"
#include "Packages/io.davud.restir-gi/Shaders/Reservoir.hlsl"

struct ReSTIRGIHit
{
    float3 position;
    // Facing the incoming ray.
    float3 normal;
    float3 faceNormal;
    float3 albedo;
    float3 emission;
    float t;
};

// The first surface along a ray, shaded by its material. False on a miss or a surface without a material evaluator.
bool ReSTIRGITrace(RayDesc ray, uint seed, out ReSTIRGIHit hit)
{
    hit = (ReSTIRGIHit)0;
    IllusionPathPayload payload = PathTracingCreatePayload(PT_RAY_SCATTER, seed, 0.0, 0.0);
    PathTracingInlineHit inlineHit;
    if (!PathTracingInlineTraceHit(_ReSTIRGIScene, RAY_FLAG_NONE, PT_INSTANCE_SCENE, ray, payload, inlineHit))
        return false;
    PathTracingInlineShadeHit(_ReSTIRGIScene, inlineHit, ray, payload);
    if (payload.hitT == PT_NO_SURFACE_T)
        return false;
    hit.t = inlineHit.t;
    hit.position = ray.Origin + ray.Direction * inlineHit.t;
    const float3 face = PathTracingUnpackNormal(payload.normalFace);
    hit.faceNormal = dot(face, ray.Direction) < 0.0 ? face : -face;
    const float3 shading = PathTracingUnpackNormal(payload.normalShading);
    hit.normal = dot(shading, hit.faceNormal) < 0.0 ? -shading : shading;
    hit.albedo = PathTracingUnpackHalf4(payload.diffuseOpacity).rgb;
    hit.emission = PathTracingUnpackHalf4(payload.emissionMetallic).rgb;
    return true;
}

// The light leaving a hit back along the ray that found it, following up to maxBounces - 1 more diffuse bounces. Hits
// are Lambertian for now. live and staticLight are the parts that are the dynamic and the static lights' direct light
// at this hit.
float3 ReSTIRGIShadePath(ReSTIRGIHit hit, inout ReSTIRGIRandom random, out float3 live, out float3 staticLight)
{
    const uint maxBounces = _ReSTIRGIConstants[0].maxBounces;
    float3 radiance = 0.0;
    float3 throughput = 1.0;
    live = 0.0;
    staticLight = 0.0;
    for (uint bounce = 0; ; bounce++)
    {
        // At the first hit, from the albedo and normals as the sample stores them, so relighting it later (ReSTIRGIRelight,
        // ReSTIRGIReshadeStatic) gives exactly the same light while nothing moves.
        float3 albedo = hit.albedo;
        float3 normal = hit.normal;
        float3 faceNormal = hit.faceNormal;
        if (bounce == 0)
        {
            albedo = ReSTIRGIQuantizeUnorm8(hit.albedo);
            normal = ReSTIRGIUnpackNormal(ReSTIRGIPackNormal(hit.normal));
            faceNormal = ReSTIRGIUnpackNormal(ReSTIRGIPackNormal(hit.faceNormal));
        }
        const float3 dynamicLight = albedo / RESTIR_GI_PI * ReSTIRGIDynamicIrradiance(hit.position, normal, faceNormal, false);
        const float3 staticDirect = albedo / RESTIR_GI_PI * ReSTIRGIStaticIrradiance(hit.position, normal, faceNormal);
        if (bounce == 0)
        {
            live = dynamicLight;
            staticLight = staticDirect;
        }
        radiance += throughput * (hit.emission + staticDirect + dynamicLight);
        // Cosine sampling of a Lambertian surface: the BRDF times the cosine over the density is the albedo.
        throughput *= hit.albedo;
        if (bounce + 1 >= maxBounces || !any(throughput > 0.0))
            break;
        RayDesc ray;
        ray.Origin = ReSTIRGIOffsetRay(hit.position, hit.faceNormal);
        ray.Direction = ReSTIRGISampleCosine(hit.normal, float2(ReSTIRGINextFloat(random), ReSTIRGINextFloat(random)));
        ray.TMin = 0.0;
        ray.TMax = 1e4;
        if (!ReSTIRGITrace(ray, random.state, hit))
            break;
    }
    return radiance;
}

// Light arriving along a ray: its first hit and what leaves it (ReSTIRGIShadePath). False when the ray finds no surface.
bool ReSTIRGITracePath(RayDesc ray, inout ReSTIRGIRandom random, out ReSTIRGIHit firstHit, out float3 radiance, out float3 live, out float3 staticLight)
{
    radiance = 0.0;
    live = 0.0;
    staticLight = 0.0;
    if (!ReSTIRGITrace(ray, random.state, firstHit))
        return false;
    radiance = ReSTIRGIShadePath(firstHit, random, live, staticLight);
    return true;
}

#endif
