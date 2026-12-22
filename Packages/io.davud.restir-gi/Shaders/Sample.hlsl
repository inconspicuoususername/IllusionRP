// The GI estimate of each pixel: one cosine-distributed path from the visible surface. At each hit, its emission plus the
// direct light of every punctual light. No reuse yet. With accumulation on, the output is the running mean instead: the
// converged reference that measurements compare against.
#ifndef RESTIR_GI_SAMPLE_INCLUDED
#define RESTIR_GI_SAMPLE_INCLUDED

#define USE_RAY_QUERY 1
#include "Packages/com.kurisu.illusion-render-pipelines/ShaderLibrary/PathTracing/Inline/PathTracingInline.hlsl"
#include "Packages/io.davud.restir-gi/Shaders/Common.hlsl"
#include "Packages/io.davud.restir-gi/Shaders/Lights.hlsl"
#define NRD_HEADER_ONLY
#include "Packages/com.kurisu.illusion-render-pipelines/ShaderLibrary/NRD/NRD.hlsli"

// This frame's estimate, not exposed. a: distance to the first hit, 0 on a miss.
RWTexture2D<float4> _ReSTIRGIRadiance;
RWTexture2D<float4> _ReSTIRGIAccumulation;
// What the lit shaders read: exposed.
RWTexture2D<float4> _ReSTIRGIOutput;
Texture2D<float2> _ReSTIRGIExposure;

// The denoiser's (NRD RELAX) inputs: view-space z, normal and roughness, motion and the packed signal.
RWTexture2D<float> _ReSTIRGIViewZ;
RWTexture2D<float4> _ReSTIRGINormalRoughness;
RWTexture2D<float4> _ReSTIRGIMotionVectors;
RWTexture2D<float4> _ReSTIRGIDenoiserInput;
Texture2D<float2> _ReSTIRGIMotion;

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

// Light arriving along a ray, following up to maxBounces diffuse bounces. Hits are Lambertian for now.
float3 ReSTIRGITracePath(RayDesc ray, inout ReSTIRGIRandom random, out float firstHitDistance)
{
    const uint maxBounces = _ReSTIRGIConstants[0].maxBounces;
    firstHitDistance = 0.0;
    float3 radiance = 0.0;
    float3 throughput = 1.0;
    for (uint bounce = 0; bounce < maxBounces; bounce++)
    {
        ReSTIRGIHit hit;
        if (!ReSTIRGITrace(ray, random.state, hit))
            break;
        if (bounce == 0)
            firstHitDistance = hit.t;
        radiance += throughput * (hit.emission + hit.albedo / RESTIR_GI_PI * ReSTIRGIDirectIrradiance(hit.position, hit.normal, hit.faceNormal));
        // Cosine sampling of a Lambertian surface: the BRDF times the cosine over the density is the albedo.
        throughput *= hit.albedo;
        if (!any(throughput > 0.0))
            break;
        ray.Origin = ReSTIRGIOffsetRay(hit.position, hit.faceNormal);
        ray.Direction = ReSTIRGISampleCosine(hit.normal, float2(ReSTIRGINextFloat(random), ReSTIRGINextFloat(random)));
    }
    return radiance;
}

void ReSTIRGISample(uint2 pixel)
{
    const ReSTIRGIConstants c = _ReSTIRGIConstants[0];
    const ReSTIRGISurface surface = ReSTIRGILoadSurface(pixel);
    float3 estimate = 0.0;
    float hitDistance = 0.0;
    if (surface.valid)
    {
        ReSTIRGIRandom random = ReSTIRGIInitRandom(pixel, c.frame, 1);
        RayDesc ray;
        ray.Origin = ReSTIRGIRayOrigin(surface);
        ray.Direction = ReSTIRGISampleCosine(surface.normal, float2(ReSTIRGINextFloat(random), ReSTIRGINextFloat(random)));
        ray.TMin = 0.0;
        ray.TMax = 1e4;
        // With cosine sampling, the radiance along the ray estimates the irradiance over pi that the lit shaders expect.
        estimate = ReSTIRGITracePath(ray, random, hitDistance);
    }
    _ReSTIRGIRadiance[pixel] = float4(estimate, hitDistance);
    if (c.denoise != 0)
    {
        // Unity's view space looks down -z. Pixels without a surface sit beyond the denoising range.
        _ReSTIRGIViewZ[pixel] = surface.valid ? -surface.viewDepth : -2.0 * c.cameraForwardRange.w;
        _ReSTIRGINormalRoughness[pixel] = NRD_FrontEnd_PackNormalAndRoughness(surface.valid ? surface.normal : float3(0.0, 0.0, 1.0), 1.0, 0.0);
        _ReSTIRGIMotionVectors[pixel] = float4(_ReSTIRGIMotion.Load(int3(pixel, 0)), 0.0, 0.0);
        _ReSTIRGIDenoiserInput[pixel] = RELAX_FrontEnd_PackRadianceAndHitDist(estimate, hitDistance, true);
    }

    float3 result = estimate;
    if (c.accumulate != 0)
    {
        const float3 previous = _ReSTIRGIAccumulation[pixel].rgb;
        result = c.accumulatedFrames == 0 ? estimate : previous + (estimate - previous) / (c.accumulatedFrames + 1.0);
        _ReSTIRGIAccumulation[pixel] = float4(result, 1.0);
    }
    _ReSTIRGIOutput[pixel] = float4(result * _ReSTIRGIExposure.Load(int3(0, 0, 0)).x, 1.0);
}

#endif
