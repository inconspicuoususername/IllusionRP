// This frame's light-traced samples (LightTrace.hlsl), lightSampleCount per dynamic light. Each is stored like a
// reservoir, with its light-tracing density (per area) as the weight and its light's index as the count; weight 0 is a
// ray that hit nothing.
#ifndef RESTIR_GI_LIGHT_SAMPLES_INCLUDED
#define RESTIR_GI_LIGHT_SAMPLES_INCLUDED

#include "Packages/io.davud.restir-gi/Shaders/Reservoir.hlsl"

// Writable in every program that declares it: a name keeps its register across programs.
RWStructuredBuffer<uint4> _ReSTIRGILightSamples;

void ReSTIRGIStoreLightSample(uint index, ReSTIRGIReservoir s)
{
    uint4 a, b, c;
    ReSTIRGIPackReservoir(s, a, b, c);
    _ReSTIRGILightSamples[3 * index] = a;
    _ReSTIRGILightSamples[3 * index + 1] = b;
    _ReSTIRGILightSamples[3 * index + 2] = c;
}

ReSTIRGIReservoir ReSTIRGILoadLightSample(uint index)
{
    return ReSTIRGIUnpackReservoir(_ReSTIRGILightSamples[3 * index], _ReSTIRGILightSamples[3 * index + 1], _ReSTIRGILightSamples[3 * index + 2]);
}

// The density, per solid angle at a surface, of picking a sample point as a light-traced candidate: one light at
// random, then one of its samples at random, which has the density of tracing that light. Lights other than knownLight
// (which traced this very point, so it reaches it) are tested for visibility with a ray, like their rays would be.
float ReSTIRGILightCandidateDensity(ReSTIRGIPixelSurface s, ReSTIRGIReservoir r, int knownLight)
{
    const ReSTIRGIConstants c = _ReSTIRGIConstants[0];
    const float3 offset = s.position - r.position;
    const float distance2 = dot(offset, offset);
    const float cosine = dot(r.normal, offset) * rsqrt(max(distance2, 1e-12));
    if (cosine <= 0.0 || c.dynamicLightCount == 0)
        return 0.0;
    float area = 0.0;
    for (uint j = 0; j < c.dynamicLightCount; j++)
    {
        const ReSTIRGILight light = _ReSTIRGIDynamicLights[j];
        const float density = ReSTIRGILightTracedDensity(light, r.position, r.normal);
        if (density > 0.0 && (int(j) == knownLight || ReSTIRGISegmentVisible(light.positionType.xyz, ReSTIRGIOffsetRay(r.position, r.normal))))
            area += density;
    }
    return area / float(c.dynamicLightCount) * distance2 / cosine;
}

#endif
