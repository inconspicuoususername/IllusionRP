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
RWTexture2D<uint4> _ReSTIRGISurface;
Texture2D<uint4> _ReSTIRGIPreviousA;
Texture2D<uint4> _ReSTIRGIPreviousB;
Texture2D<uint4> _ReSTIRGIPreviousSurface;
// URP's motion vectors: this frame's uv minus last frame's.
Texture2D<float2> _ReSTIRGIMotion;
RWTexture2D<uint4> _ReSTIRGITemporalA;
RWTexture2D<uint4> _ReSTIRGITemporalB;

// Permutation sampling (Wyman and Panteleev 2023): every pixel reads a neighbour's history instead of its own, through a
// per-frame permutation of 4x4 tiles, so neighbouring pixels stop sharing the same history samples.
int2 ReSTIRGIPermute(int2 pixel, uint frame)
{
    ReSTIRGIRandom random = ReSTIRGIInitRandom(uint2(0, 0), frame, 3);
    const uint bits = uint(ReSTIRGINextFloat(random) * 16.0);
    const int2 offset = int2(bits & 3, (bits >> 2) & 3);
    return ((pixel + offset) ^ 3) - offset;
}

// ENTRY
void ReSTIRGITemporal(uint2 pixel)
{
    const ReSTIRGIConstants c = _ReSTIRGIConstants[0];
    const ReSTIRGIPixelSurface surface = ReSTIRGIUnpackSurface(_ReSTIRGISurface[pixel]);
    const ReSTIRGIReservoir canonical = ReSTIRGIUnpackReservoir(_ReSTIRGIInitialA[pixel], _ReSTIRGIInitialB[pixel]);
    ReSTIRGIReservoir result = canonical;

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
            ReSTIRGIReservoir previous = ReSTIRGIUnpackReservoir(_ReSTIRGIPreviousA[previousPixel], _ReSTIRGIPreviousB[previousPixel]);
            previous.count = min(previous.count, float(c.historyLength));
            const float total = canonical.count + previous.count;
            const bool pairwise = c.misWeights == RESTIR_GI_WEIGHTS_PAIRWISE;
            ReSTIRGIRandom random = ReSTIRGIInitRandom(pixel, c.frame, 2);
            ReSTIRGIResampler resampler = ReSTIRGIBeginResampling();

            // The canonical sample was traced from this surface, so it's visible from it.
            if (ReSTIRGIHasSample(canonical))
            {
                const float atCanonical = ReSTIRGITarget(surface, canonical, false);
                float misWeight = canonical.count / total;
                if (pairwise)
                {
                    const float atPrevious = ReSTIRGITarget(previousSurface, canonical, true) * ReSTIRGIJacobian(surface.position, previousSurface.position, canonical);
                    misWeight = ReSTIRGIPairwiseCanonicalWeight(atCanonical, atPrevious, previous.count, canonical.count, 1.0, total);
                }
                ReSTIRGIOffer(resampler, canonical, atCanonical, misWeight, canonical.weight, random);
            }
            // Last frame's sample was visible from last frame's surface when it was chosen.
            if (ReSTIRGIHasSample(previous))
            {
                const float jacobian = ReSTIRGIJacobian(previousSurface.position, surface.position, previous);
                const float atCanonical = jacobian > 0.0 ? ReSTIRGITarget(surface, previous, true) : 0.0;
                float misWeight = previous.count / total;
                if (pairwise)
                    misWeight = ReSTIRGIPairwiseNeighbourWeight(ReSTIRGITarget(previousSurface, previous, false), atCanonical * jacobian,
                        previous.count, canonical.count, 1.0, total);
                ReSTIRGIOffer(resampler, previous, atCanonical, misWeight, previous.weight * jacobian, random);
            }
            result = ReSTIRGIEndResampling(resampler, min(total, float(c.historyLength)));
        }
    }

    uint4 a, b;
    ReSTIRGIPackReservoir(result, a, b);
    _ReSTIRGITemporalA[pixel] = a;
    _ReSTIRGITemporalB[pixel] = b;
}

#endif
