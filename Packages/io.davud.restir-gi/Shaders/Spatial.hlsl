// Spatial reuse and shading: each pixel's temporal reservoir combined with those of a few neighbours, then the chosen
// sample's contribution is the pixel's GI. Writes the estimate, the denoiser's inputs and, with accumulation on, the
// running mean that measurements use as the reference.
#ifndef RESTIR_GI_SPATIAL_INCLUDED
#define RESTIR_GI_SPATIAL_INCLUDED

#define USE_RAY_QUERY 1
#include "Packages/com.kurisu.illusion-render-pipelines/ShaderLibrary/PathTracing/Inline/PathTracingInline.hlsl"
#include "Packages/io.davud.restir-gi/Shaders/Common.hlsl"
#include "Packages/io.davud.restir-gi/Shaders/Lights.hlsl"
#include "Packages/io.davud.restir-gi/Shaders/Reservoir.hlsl"
#define NRD_HEADER_ONLY
#include "Packages/com.kurisu.illusion-render-pipelines/ShaderLibrary/NRD/NRD.hlsli"

#define RESTIR_GI_MAX_SPATIAL_SAMPLES 8

// Written by the earlier passes. Declared writable like there: a name keeps its register across programs.
RWTexture2D<uint4> _ReSTIRGITemporalA;
RWTexture2D<uint4> _ReSTIRGITemporalB;
RWTexture2D<uint4> _ReSTIRGISurface;

// This frame's estimate, not exposed. a: distance to the sample, 0 without one.
RWTexture2D<float4> _ReSTIRGIRadiance;
RWTexture2D<float4> _ReSTIRGIAccumulation;
// What the lit shaders read: exposed.
RWTexture2D<float4> _ReSTIRGIOutput;
RWTexture2D<float4> _ReSTIRGIDebugOutput;
Texture2D<float2> _ReSTIRGIExposure;

// The denoiser's (NRD RELAX) inputs: view-space z, normal and roughness, motion and the packed signal.
RWTexture2D<float> _ReSTIRGIViewZ;
RWTexture2D<float4> _ReSTIRGINormalRoughness;
RWTexture2D<float4> _ReSTIRGIMotionVectors;
RWTexture2D<float4> _ReSTIRGIDenoiserInput;
Texture2D<float2> _ReSTIRGIMotion;
// Written by the temporal pass: how much each pixel's reused light changed. Becomes NRD's confidence (1 keeps history).
RWTexture2D<float> _ReSTIRGIChange;
RWTexture2D<float> _ReSTIRGIConfidence;

// The change around a pixel: each pixel's history sample is a random one, so one pixel alone is noisy.
float ReSTIRGIGatherChange(int2 pixel)
{
    const ReSTIRGIConstants c = _ReSTIRGIConstants[0];
    float sum = 0.0;
    float count = 0.0;
    for (int y = -1; y <= 1; y++)
        for (int x = -1; x <= 1; x++)
        {
            const int2 p = pixel + int2(x, y) * 3;
            if (any(p < 0) || any(p >= int2(c.size)))
                continue;
            sum += _ReSTIRGIChange[p];
            count += 1.0;
        }
    return sum / max(count, 1.0);
}

ReSTIRGIReservoir ReSTIRGILoadTemporal(int2 pixel, float historyLength)
{
    ReSTIRGIReservoir r = ReSTIRGIUnpackReservoir(_ReSTIRGITemporalA[pixel], _ReSTIRGITemporalB[pixel]);
    r.count = min(r.count, historyLength);
    return r;
}

struct ReSTIRGIReuseResult
{
    ReSTIRGIReservoir reservoir;
    float jacobianAverage;
};

ReSTIRGIReuseResult ReSTIRGISpatialReuse(uint2 pixel, ReSTIRGIPixelSurface surface, ReSTIRGIReservoir canonical)
{
    const ReSTIRGIConstants c = _ReSTIRGIConstants[0];
    ReSTIRGIRandom random = ReSTIRGIInitRandom(pixel, c.frame, 4);
    const float viewDistance = distance(surface.position, c.cameraPosition.xyz);

    // Neighbours are chosen from the surfaces alone, before looking at their samples.
    int2 neighbours[RESTIR_GI_MAX_SPATIAL_SAMPLES];
    uint k = 0;
    const uint attempts = min(c.spatialSamples, RESTIR_GI_MAX_SPATIAL_SAMPLES);
    for (uint i = 0; i < attempts; i++)
    {
        const float radius = c.spatialRadius * sqrt(ReSTIRGINextFloat(random));
        const float angle = 2.0 * RESTIR_GI_PI * ReSTIRGINextFloat(random);
        const int2 candidate = int2(floor(float2(pixel) + 0.5 + radius * float2(cos(angle), sin(angle))));
        if (any(candidate < 0) || any(candidate >= int2(c.size)) || all(candidate == int2(pixel)))
            continue;
        if (ReSTIRGISimilarSurface(surface, ReSTIRGIUnpackSurface(_ReSTIRGISurface[candidate]), viewDistance))
            neighbours[k++] = candidate;
    }
    if (k == 0)
    {
        ReSTIRGIReuseResult r;
        r.reservoir = canonical;
        r.jacobianAverage = 0;
        return r;
    }

    float total = canonical.count;
    for (uint n = 0; n < k; n++)
        total += ReSTIRGILoadTemporal(neighbours[n], c.historyLength).count;

    const bool pairwise = c.misWeights == RESTIR_GI_WEIGHTS_PAIRWISE;
    const bool canonicalHasSample = ReSTIRGIHasSample(canonical);
    // The canonical sample is visible from this surface: the temporal pass tested it, or it was traced from here.
    const float canonicalAtCanonical = canonicalHasSample ? ReSTIRGITarget(surface, canonical, false) : 0.0;
    float canonicalMisWeight = pairwise ? 0.0 : canonical.count / total;
    ReSTIRGIResampler resampler = ReSTIRGIBeginResampling();
    
    float heatSum = 0;
    uint heatSamples = 0;
    for (uint j = 0; j < k; j++)
    {
        const ReSTIRGIPixelSurface neighbourSurface = ReSTIRGIUnpackSurface(_ReSTIRGISurface[neighbours[j]]);
        const ReSTIRGIReservoir neighbour = ReSTIRGILoadTemporal(neighbours[j], c.historyLength);
        if (pairwise && canonicalHasSample)
        {
            const float atNeighbour = ReSTIRGITarget(neighbourSurface, canonical, true) * ReSTIRGIJacobian(surface.position, neighbourSurface.position, canonical);
            canonicalMisWeight += ReSTIRGIPairwiseCanonicalWeight(canonicalAtCanonical, atNeighbour, neighbour.count, canonical.count, k, total);
        }
        if (!ReSTIRGIHasSample(neighbour))
            continue;
        // Like the canonical one, the neighbour's sample is visible from its own surface.
        const float jacobian = ReSTIRGIJacobian(neighbourSurface.position, surface.position, neighbour);
        
        if (jacobian > 0.0)
        {
            heatSum += abs(log2(jacobian));
            heatSamples++;
        }
        
        const float atCanonical = jacobian > 0.0 ? ReSTIRGITarget(surface, neighbour, true) : 0.0;
        float misWeight = neighbour.count / total;
        if (pairwise)
            misWeight = ReSTIRGIPairwiseNeighbourWeight(
                ReSTIRGITarget(neighbourSurface, neighbour, false), 
                atCanonical * jacobian,
                neighbour.count, 
                canonical.count, 
                k, 
                total
            );
        ReSTIRGIOffer(resampler, neighbour, atCanonical, misWeight, neighbour.weight * jacobian, random);
    }

    if (canonicalHasSample)
        ReSTIRGIOffer(resampler, canonical, canonicalAtCanonical, canonicalMisWeight, canonical.weight, random);
    
    ReSTIRGIReuseResult r;
    r.reservoir = ReSTIRGIEndResampling(resampler, total);
    r.jacobianAverage = heatSamples > 0 ? heatSum / heatSamples : -1.0;
    return r;
}

// ENTRY
void ReSTIRGISpatial(uint2 pixel)
{
    const ReSTIRGIConstants c = _ReSTIRGIConstants[0];
    const ReSTIRGIPixelSurface surface = ReSTIRGIUnpackSurface(_ReSTIRGISurface[pixel]);
    const ReSTIRGIReservoir temporal = ReSTIRGILoadTemporal(pixel, c.historyLength);
    ReSTIRGIReservoir reservoir = temporal;
    float jacobianAvg = 0;
    
    if (surface.valid && c.spatialSamples > 0)
    {
        const ReSTIRGIReuseResult reuse = ReSTIRGISpatialReuse(pixel, surface, reservoir);
        reservoir = reuse.reservoir;
        jacobianAvg = reuse.jacobianAverage;
    }

    // The integrand is the radiance times the cosine over pi; the reservoir's weight stands in for one over its density.
    float3 estimate = 0.0;
    float hitDistance = 0.0;
    if (surface.valid && ReSTIRGIHasSample(reservoir))
    {
        const float3 offset = reservoir.position - surface.position;
        hitDistance = length(offset);
        const float cosine = saturate(dot(surface.normal, offset / max(hitDistance, 1e-6)));
        estimate = reservoir.radiance * cosine / RESTIR_GI_PI * reservoir.weight;
    }
    _ReSTIRGIRadiance[pixel] = float4(estimate, hitDistance);

    if (c.debugView == RESTIR_GI_DEBUG_TEMPORAL_CONFIDENCE)
    {
        // Green at the history cap, red for a fresh pixel, blue without a surface.
        const float t = surface.valid ? saturate((temporal.count - 1.0) / max(float(c.historyLength) - 1.0, 1.0)) : 0.0;
        _ReSTIRGIDebugOutput[pixel] = surface.valid ? float4(1.0 - t, t, 0.0, 1.0) : float4(0.0, 0.0, 0.3, 1.0);
    }
    
    if (c.debugView == RESTIR_GI_DEBUG_JACOBIAN_HEATMAP)
    {
        const float factor = saturate(jacobianAvg / RESTIR_GI_JACOBIAN_HEAT_MAX);
        const float3 color = jacobianAvg < 0.0 ? 0.0 : float3(saturate(2.0 * factor), saturate(2.0 - 2.0 * factor), 0.0);
        _ReSTIRGIDebugOutput[pixel] = surface.valid ? float4(color, 1.0f) : float4(0,0,0,0); 
    }

    if (c.denoise != 0)
    {
        // Unity's view space looks down -z. Pixels without a surface sit beyond the denoising range.
        const ReSTIRGISurface view = ReSTIRGILoadSurface(pixel);
        _ReSTIRGIViewZ[pixel] = view.valid ? -view.viewDepth : -2.0 * c.cameraForwardRange.w;
        _ReSTIRGINormalRoughness[pixel] = NRD_FrontEnd_PackNormalAndRoughness(view.valid ? view.normal : float3(0.0, 0.0, 1.0), 1.0, 0.0);
        _ReSTIRGIMotionVectors[pixel] = float4(_ReSTIRGIMotion.Load(int3(pixel, 0)), 0.0, 0.0);
        _ReSTIRGIDenoiserInput[pixel] = RELAX_FrontEnd_PackRadianceAndHitDist(estimate, hitDistance, true);
        _ReSTIRGIConfidence[pixel] = saturate(1.0 - c.changeSensitivity * ReSTIRGIGatherChange(pixel));
    }
    if (c.debugView == RESTIR_GI_DEBUG_LIGHT_CHANGE)
    {
        const float confidence = saturate(1.0 - c.changeSensitivity * ReSTIRGIGatherChange(pixel));
        _ReSTIRGIDebugOutput[pixel] = surface.valid ? float4(confidence.xxx, 1.0) : float4(0.0, 0.0, 0.3, 1.0);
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
