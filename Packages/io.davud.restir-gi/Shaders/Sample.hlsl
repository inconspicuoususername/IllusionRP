// The initial sample of each pixel, resampled from candidates of two kinds: cosine-distributed paths from the visible
// surface, and points the dynamic lights' rays reached (LightTrace.hlsl). Combined with the balance heuristic, so the
// light-traced ones can't miss light the cosine paths would find, and the reverse. Written as a reservoir for reuse
// (Temporal.hlsl, then Spatial.hlsl, which shades), with the pixel's surface.
#ifndef RESTIR_GI_SAMPLE_INCLUDED
#define RESTIR_GI_SAMPLE_INCLUDED

#define USE_RAY_QUERY 1
#include "Packages/com.kurisu.illusion-render-pipelines/ShaderLibrary/PathTracing/Inline/PathTracingInline.hlsl"
#include "Packages/io.davud.restir-gi/Shaders/Common.hlsl"
#include "Packages/io.davud.restir-gi/Shaders/Lights.hlsl"
#include "Packages/io.davud.restir-gi/Shaders/Reservoir.hlsl"
#include "Packages/io.davud.restir-gi/Shaders/Path.hlsl"
#include "Packages/io.davud.restir-gi/Shaders/LightSamples.hlsl"

// This frame's initial reservoirs (Reservoir.hlsl) and the pixels' surfaces.
RWTexture2D<uint4> _ReSTIRGIInitialA;
RWTexture2D<uint4> _ReSTIRGIInitialB;
RWTexture2D<uint4> _ReSTIRGIInitialC;
RWTexture2D<uint4> _ReSTIRGISurface;
// For the disocclusion test, like the temporal pass.
Texture2D<uint4> _ReSTIRGIPreviousSurface;
Texture2D<float2> _ReSTIRGIMotion;

// Whether the temporal pass will find history for this pixel (the same test, without the permutation).
bool ReSTIRGIHasHistory(uint2 pixel, ReSTIRGIPixelSurface surface)
{
    const ReSTIRGIConstants c = _ReSTIRGIConstants[0];
    if (c.temporalReuse == 0 || c.historyValid == 0)
        return false;
    const float2 motion = _ReSTIRGIMotion.Load(int3(pixel, 0));
    const int2 previousPixel = int2(floor(float2(pixel) + 0.5 - motion * float2(c.size)));
    if (any(previousPixel < 0) || any(previousPixel >= int2(c.size)))
        return false;
    return ReSTIRGISimilarSurface(surface, ReSTIRGIUnpackSurface(_ReSTIRGIPreviousSurface[previousPixel]), distance(surface.position, c.cameraPosition.xyz));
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
        // Pixels without history (just came into view) take more candidates of both kinds.
        const float boost = ReSTIRGIHasHistory(pixel, pixelSurface) ? 1.0 : float(c.disocclusionBoost);
        const float cosineCount = boost;
        const float lightCount = c.dynamicLightCount > 0 && c.lightSampleCount > 0 ? float(c.lightCandidates) * boost : 0.0;
        ReSTIRGIResampler resampler = ReSTIRGIBeginResampling();

        // Each candidate's weight is its target over the sum of every candidate's density for it (balance heuristic).
        for (uint i = 0; i < uint(cosineCount); i++)
        {
            RayDesc ray;
            ray.Origin = ReSTIRGIRayOrigin(surface);
            ray.Direction = ReSTIRGISampleCosine(surface.normal, float2(ReSTIRGINextFloat(random), ReSTIRGINextFloat(random)));
            ray.TMin = 0.0;
            ray.TMax = 1e4;
            ReSTIRGIHit hit;
            float3 radiance, live, staticLight;
            const float cosine = dot(surface.normal, ray.Direction);
            if (ReSTIRGITracePath(ray, random, hit, radiance, live, staticLight) && cosine > 0.0)
            {
                ReSTIRGIReservoir candidate = ReSTIRGIEmptyReservoir();
                candidate.position = hit.position;
                candidate.normal = hit.faceNormal;
                candidate.shadingNormal = hit.normal;
                candidate.albedo = hit.albedo;
                candidate.radiance = radiance;
                candidate.live = live;
                candidate.staticLight = staticLight;
                // It's the first hit along its ray, so it's visible.
                const float target = ReSTIRGITarget(pixelSurface, candidate, false);
                const float lightDensity = lightCount > 0.0 ? ReSTIRGILightCandidateDensity(pixelSurface, candidate, -1) : 0.0;
                ReSTIRGIOffer(resampler, candidate, target, 1.0, 1.0 / (cosineCount * cosine / RESTIR_GI_PI + lightCount * lightDensity), random);
            }
        }
        for (uint j = 0; j < uint(lightCount); j++)
        {
            const uint light = min(uint(ReSTIRGINextFloat(random) * c.dynamicLightCount), c.dynamicLightCount - 1);
            const uint index = min(uint(ReSTIRGINextFloat(random) * c.lightSampleCount), c.lightSampleCount - 1);
            ReSTIRGIReservoir candidate = ReSTIRGILoadLightSample(light * c.lightSampleCount + index);
            if (!(candidate.weight > 0.0))
                continue;
            const float target = ReSTIRGITarget(pixelSurface, candidate, true);
            if (target <= 0.0)
                continue;
            const float cosine = dot(surface.normal, normalize(candidate.position - surface.position));
            const float lightDensity = ReSTIRGILightCandidateDensity(pixelSurface, candidate, int(light));
            candidate.count = 1.0;
            ReSTIRGIOffer(resampler, candidate, target, 1.0, 1.0 / (cosineCount * cosine / RESTIR_GI_PI + lightCount * lightDensity), random);
        }
        reservoir = ReSTIRGIEndResampling(resampler, 1.0);
    }
    uint4 a, b, rc;
    ReSTIRGIPackReservoir(reservoir, a, b, rc);
    _ReSTIRGIInitialA[pixel] = a;
    _ReSTIRGIInitialB[pixel] = b;
    _ReSTIRGIInitialC[pixel] = rc;
    _ReSTIRGISurface[pixel] = ReSTIRGIPackSurface(pixelSurface);
}

#endif
