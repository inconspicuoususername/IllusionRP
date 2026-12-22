// Temporal reuse: each pixel's initial reservoir combined with last frame's temporal reservoir at the reprojected pixel.
// Its output is both the spatial pass's input and next frame's history; nothing else becomes history.
#ifndef RESTIR_GI_TEMPORAL_INCLUDED
#define RESTIR_GI_TEMPORAL_INCLUDED

#define USE_RAY_QUERY 1
#include "Packages/com.kurisu.illusion-render-pipelines/ShaderLibrary/PathTracing/Inline/PathTracingInline.hlsl"
#include "Packages/io.davud.restir-gi/Shaders/Common.hlsl"
#include "Packages/io.davud.restir-gi/Shaders/Lights.hlsl"
#include "Packages/io.davud.restir-gi/Shaders/Reservoir.hlsl"

// Written by the sample pass. Declared writable like there: a name keeps its register across programs.
RWTexture2D<uint4> _ReSTIRGIInitialA;
RWTexture2D<uint4> _ReSTIRGIInitialB;
RWTexture2D<uint4> _ReSTIRGIInitialC;
RWTexture2D<uint4> _ReSTIRGISurface;
Texture2D<uint4> _ReSTIRGIPreviousA;
Texture2D<uint4> _ReSTIRGIPreviousB;
Texture2D<uint4> _ReSTIRGIPreviousC;
Texture2D<uint4> _ReSTIRGIPreviousSurface;
// URP's motion vectors: this frame's uv minus last frame's.
Texture2D<float2> _ReSTIRGIMotion;
RWTexture2D<uint4> _ReSTIRGITemporalA;
RWTexture2D<uint4> _ReSTIRGITemporalB;
RWTexture2D<uint4> _ReSTIRGITemporalC;
// How much the light of the reused sample changed since last frame, relative to its radiance; 1 when the history was
// dropped. The spatial pass turns it into the denoiser's confidence.
RWTexture2D<float> _ReSTIRGIChange;

// Permutation sampling (Wyman and Panteleev 2023): every pixel reads a neighbour's history instead of its own, through a
// per-frame permutation of 4x4 tiles, so neighbouring pixels stop sharing the same history samples.
int2 ReSTIRGIPermute(int2 pixel, uint frame)
{
    ReSTIRGIRandom random = ReSTIRGIInitRandom(uint2(0, 0), frame, 3);
    const uint bits = uint(ReSTIRGINextFloat(random) * 16.0);
    const int2 offset = int2(bits & 3, (bits >> 2) & 3);
    return ((pixel + offset) ^ 3) - offset;
}

// Whether a history sample can't be trusted at all: its pixel or its hit is in an invalidated box.
bool ReSTIRGIInvalid(ReSTIRGIPixelSurface surface, ReSTIRGIReservoir previous)
{
    return ReSTIRGIInvalidated(surface.position) || (ReSTIRGIHasSample(previous) && ReSTIRGIInvalidated(previous.position));
}

// ENTRY
void ReSTIRGITemporal(uint2 pixel)
{
    const ReSTIRGIConstants c = _ReSTIRGIConstants[0];
    const ReSTIRGIPixelSurface surface = ReSTIRGIUnpackSurface(_ReSTIRGISurface[pixel]);
    const ReSTIRGIReservoir canonical = ReSTIRGIUnpackReservoir(_ReSTIRGIInitialA[pixel], _ReSTIRGIInitialB[pixel], _ReSTIRGIInitialC[pixel]);
    ReSTIRGIReservoir result = canonical;
    float change = 0.0;

    if (surface.valid && c.temporalReuse != 0 && c.historyValid != 0)
    {
        const float2 motion = _ReSTIRGIMotion.Load(int3(pixel, 0));
        int2 previousPixel = int2(floor(float2(pixel) + 0.5 - motion * float2(c.size)));
        if (c.permutation != 0)
            previousPixel = ReSTIRGIPermute(previousPixel, c.frame);
        const bool inside = all(previousPixel >= 0) && all(previousPixel < int2(c.size));
        const ReSTIRGIPixelSurface previousSurface = ReSTIRGIUnpackSurface(inside ? _ReSTIRGIPreviousSurface[previousPixel] : uint4(0, 0, 0, 0xFFFFFFFFu));
        if (ReSTIRGISimilarSurface(surface, previousSurface, distance(surface.position, c.cameraPosition.xyz)))
        {
            // As it was last frame, and with this frame's dynamic lights.
            ReSTIRGIReservoir before = ReSTIRGIUnpackReservoir(_ReSTIRGIPreviousA[previousPixel], _ReSTIRGIPreviousB[previousPixel], _ReSTIRGIPreviousC[previousPixel]);
            before.count = min(before.count, float(c.historyLength));
            const bool dynamicLights = c.changeHandling != 0 && c.dynamicLightCount + c.previousDynamicLightCount > 0;
            if (c.changeHandling != 0 && ReSTIRGIInvalid(surface, before))
                change = 1.0;
            else
            {
                // Relit for this frame: the dynamic lights always, the static ones when one that reaches the hit changed.
                // Light further along the path stays as it was.
                ReSTIRGIReservoir previous = before;
                if (dynamicLights && ReSTIRGIHasSample(before))
                    previous = ReSTIRGIRelight(previous, false);
                if (c.changeHandling != 0 && ReSTIRGIHasSample(before) && ReSTIRGIChangedLightReaches(before.position, before.shadingNormal))
                    previous = ReSTIRGIReshadeStatic(previous);
                const float level = max(ReSTIRGILuminance(previous.radiance), ReSTIRGILuminance(before.radiance));
                change = level > 0.0 ? saturate(abs(ReSTIRGILuminance(previous.radiance) - ReSTIRGILuminance(before.radiance)) / level) : 0.0;

                const float total = canonical.count + previous.count;
                const bool pairwise = c.misWeights == RESTIR_GI_WEIGHTS_PAIRWISE;
                ReSTIRGIRandom random = ReSTIRGIInitRandom(pixel, c.frame, 2);
                ReSTIRGIResampler resampler = ReSTIRGIBeginResampling();

                // The canonical sample was traced from this surface, so it's visible from it. Its MIS weight compares it with
                // what last frame's pixel would have made of it under last frame's dynamic lights.
                if (ReSTIRGIHasSample(canonical))
                {
                    const float atCanonical = ReSTIRGITarget(surface, canonical, false);
                    float misWeight = canonical.count / total;
                    if (pairwise)
                    {
                        ReSTIRGIReservoir canonicalBefore = canonical;
                        if (dynamicLights)
                            canonicalBefore = ReSTIRGIRelight(canonical, true);
                        const float atPrevious = ReSTIRGITarget(previousSurface, canonicalBefore, true) * ReSTIRGIJacobian(surface.position, previousSurface.position, canonical);
                        misWeight = ReSTIRGIPairwiseCanonicalWeight(atCanonical, atPrevious, previous.count, canonical.count, 1.0, total);
                    }
                    ReSTIRGIOffer(resampler, canonical, atCanonical, misWeight, canonical.weight, random);
                }
                // Last frame's sample was visible from last frame's surface when it was chosen. Its target there is last
                // frame's, the one its weight was made with.
                if (ReSTIRGIHasSample(previous))
                {
                    const float jacobian = ReSTIRGIJacobian(previousSurface.position, surface.position, previous);
                    const float atCanonical = jacobian > 0.0 ? ReSTIRGITarget(surface, previous, true) : 0.0;
                    float misWeight = previous.count / total;
                    if (pairwise)
                        misWeight = ReSTIRGIPairwiseNeighbourWeight(ReSTIRGITarget(previousSurface, before, false), atCanonical * jacobian,
                            previous.count, canonical.count, 1.0, total);
                    ReSTIRGIOffer(resampler, previous, atCanonical, misWeight, previous.weight * jacobian, random);
                }
                result = ReSTIRGIEndResampling(resampler, min(total, float(c.historyLength)));
            }
        }
    }

    uint4 a, b, rc;
    ReSTIRGIPackReservoir(result, a, b, rc);
    _ReSTIRGITemporalA[pixel] = a;
    _ReSTIRGITemporalB[pixel] = b;
    _ReSTIRGITemporalC[pixel] = rc;
    _ReSTIRGIChange[pixel] = change;
}

#endif
