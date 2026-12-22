// The initial sample of each pixel: one cosine-distributed path from the visible surface. At each hit, its emission plus
// the direct light of every punctual light. Written as a reservoir for reuse (Temporal.hlsl, then Spatial.hlsl, which
// shades), with the pixel's surface.
#ifndef RESTIR_GI_SAMPLE_INCLUDED
#define RESTIR_GI_SAMPLE_INCLUDED

#define USE_RAY_QUERY 1
#include "Packages/com.kurisu.illusion-render-pipelines/ShaderLibrary/PathTracing/Inline/PathTracingInline.hlsl"
#include "Packages/io.davud.restir-gi/Shaders/Common.hlsl"
#include "Packages/io.davud.restir-gi/Shaders/Lights.hlsl"
#include "Packages/io.davud.restir-gi/Shaders/Reservoir.hlsl"

// This frame's initial reservoirs (Reservoir.hlsl) and the pixels' surfaces.
RWTexture2D<uint4> _ReSTIRGIInitialA;
RWTexture2D<uint4> _ReSTIRGIInitialB;
RWTexture2D<uint4> _ReSTIRGISurface;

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

// Light arriving along a ray, following up to maxBounces diffuse bounces. Hits are Lambertian for now. False when the
// ray finds no surface.
bool ReSTIRGITracePath(RayDesc ray, inout ReSTIRGIRandom random, out ReSTIRGIHit firstHit, out float3 radiance)
{
    const uint maxBounces = _ReSTIRGIConstants[0].maxBounces;
    firstHit = (ReSTIRGIHit)0;
    radiance = 0.0;
    float3 throughput = 1.0;
    for (uint bounce = 0; bounce < maxBounces; bounce++)
    {
        ReSTIRGIHit hit;
        if (!ReSTIRGITrace(ray, random.state, hit))
            break;
        if (bounce == 0)
            firstHit = hit;
        radiance += throughput * (hit.emission + hit.albedo / RESTIR_GI_PI * ReSTIRGIDirectIrradiance(hit.position, hit.normal, hit.faceNormal));
        // Cosine sampling of a Lambertian surface: the BRDF times the cosine over the density is the albedo.
        throughput *= hit.albedo;
        if (!any(throughput > 0.0))
            break;
        ray.Origin = ReSTIRGIOffsetRay(hit.position, hit.faceNormal);
        ray.Direction = ReSTIRGISampleCosine(hit.normal, float2(ReSTIRGINextFloat(random), ReSTIRGINextFloat(random)));
    }
    return firstHit.t > 0.0;
}

// ENTRY
void ReSTIRGISample(uint2 pixel)
{
    const ReSTIRGIConstants c = _ReSTIRGIConstants[0];
    const ReSTIRGISurface surface = ReSTIRGILoadSurface(pixel);
    ReSTIRGIPixelSurface pixelSurface;
    pixelSurface.position = surface.position;
    pixelSurface.normal = surface.normal;
    pixelSurface.valid = surface.valid;
    ReSTIRGIReservoir reservoir = ReSTIRGIEmptyReservoir();
    reservoir.count = surface.valid ? 1.0 : 0.0;
    if (surface.valid)
    {
        ReSTIRGIRandom random = ReSTIRGIInitRandom(pixel, c.frame, 1);
        RayDesc ray;
        ray.Origin = ReSTIRGIRayOrigin(surface);
        ray.Direction = ReSTIRGISampleCosine(surface.normal, float2(ReSTIRGINextFloat(random), ReSTIRGINextFloat(random)));
        ray.TMin = 0.0;
        ray.TMax = 1e4;
        ReSTIRGIHit hit;
        float3 radiance;
        const float cosine = dot(surface.normal, ray.Direction);
        if (ReSTIRGITracePath(ray, random, hit, radiance) && cosine > 0.0)
        {
            reservoir.position = hit.position;
            reservoir.normal = hit.faceNormal;
            reservoir.radiance = radiance;
            // One candidate: the weight is one over its density, cos / pi.
            reservoir.weight = RESTIR_GI_PI / cosine;
        }
    }
    uint4 a, b;
    ReSTIRGIPackReservoir(reservoir, a, b);
    _ReSTIRGIInitialA[pixel] = a;
    _ReSTIRGIInitialB[pixel] = b;
    _ReSTIRGISurface[pixel] = ReSTIRGIPackSurface(pixelSurface);
}

#endif
