// Reservoirs and the reconnection shift that resampling (GRIS) moves them between pixels with. A sample is the point
// a pixel's ray hit (x2), its normal there and the radiance leaving it. Hits are Lambertian, so that radiance doesn't
// depend on which pixel looks at the point, and a sample moves to another pixel by reconnecting to the same x2.
#ifndef RESTIR_GI_RESERVOIR_INCLUDED
#define RESTIR_GI_RESERVOIR_INCLUDED

#include "Packages/io.davud.restir-gi/Shaders/Common.hlsl"
#include "Packages/io.davud.restir-gi/Shaders/Lights.hlsl"

#define RESTIR_GI_WEIGHTS_PAIRWISE 0
#define RESTIR_GI_WEIGHTS_CONSTANT 1

struct ReSTIRGIReservoir
{
    float3 position;
    // Geometric normal at the sample, on the side its ray came from.
    float3 normal;
    // Radiance leaving the sample toward the pixel. Includes live.
    float3 radiance;
    // Unbiased contribution weight: the sample's contribution is the integrand times this.
    float weight;
    // Confidence: how many initial samples it stands for.
    float count;
    // The dynamic lights' direct light leaving the sample, re-evaluated every frame, and the static lights' direct
    // light, re-evaluated when one of them changes. The rest (emission, further bounces) is cached. Both are computed
    // from the shading normal and albedo as stored here.
    float3 live;
    float3 staticLight;
    float3 shadingNormal;
    float3 albedo;
};

ReSTIRGIReservoir ReSTIRGIEmptyReservoir()
{
    ReSTIRGIReservoir r = (ReSTIRGIReservoir)0;
    r.normal = float3(0.0, 0.0, 1.0);
    r.shadingNormal = float3(0.0, 0.0, 1.0);
    return r;
}

bool ReSTIRGIHasSample(ReSTIRGIReservoir r)
{
    return r.weight > 0.0;
}

// Octahedral normal encoding, 16 bits per axis. Never all ones, which marks a pixel without a surface.
uint ReSTIRGIPackNormal(float3 n)
{
    n /= abs(n.x) + abs(n.y) + abs(n.z);
    const float2 signs = float2(n.x >= 0.0 ? 1.0 : -1.0, n.y >= 0.0 ? 1.0 : -1.0);
    const float2 e = n.z >= 0.0 ? n.xy : (1.0 - abs(n.yx)) * signs;
    const uint2 q = uint2(round(saturate(e * 0.5 + 0.5) * 65534.0));
    return q.x | (q.y << 16);
}

float3 ReSTIRGIUnpackNormal(uint packed)
{
    const float2 e = float2(packed & 0xFFFF, packed >> 16) / 65534.0 * 2.0 - 1.0;
    float3 n = float3(e, 1.0 - abs(e.x) - abs(e.y));
    const float t = saturate(-n.z);
    n.x += n.x >= 0.0 ? -t : t;
    n.y += n.y >= 0.0 ? -t : t;
    return normalize(n);
}

// Three textures per reservoir. a: position and weight as float bits; b: radiance and count as halves, the normal and
// the shading normal; c: live and static light as halves, albedo as 8-bit unorm. Resampling only needs a and b.
void ReSTIRGIPackReservoir(ReSTIRGIReservoir r, out uint4 a, out uint4 b, out uint4 c)
{
    a = uint4(asuint(r.position), asuint(r.weight));
    b = uint4(f32tof16(r.radiance.r) | (f32tof16(r.radiance.g) << 16), f32tof16(r.radiance.b) | (f32tof16(r.count) << 16),
        ReSTIRGIPackNormal(r.normal), ReSTIRGIPackNormal(r.shadingNormal));
    const uint3 albedo = uint3(round(saturate(r.albedo) * 255.0));
    c = uint4(f32tof16(r.live.r) | (f32tof16(r.live.g) << 16), f32tof16(r.live.b) | (f32tof16(r.staticLight.r) << 16),
        albedo.r | (albedo.g << 8) | (albedo.b << 16), f32tof16(r.staticLight.g) | (f32tof16(r.staticLight.b) << 16));
}

ReSTIRGIReservoir ReSTIRGIUnpackReservoir(uint4 a, uint4 b)
{
    ReSTIRGIReservoir r = ReSTIRGIEmptyReservoir();
    r.position = asfloat(a.xyz);
    r.weight = asfloat(a.w);
    r.radiance = float3(f16tof32(b.x), f16tof32(b.x >> 16), f16tof32(b.y));
    r.count = f16tof32(b.y >> 16);
    r.normal = ReSTIRGIUnpackNormal(b.z);
    r.shadingNormal = ReSTIRGIUnpackNormal(b.w);
    return r;
}

ReSTIRGIReservoir ReSTIRGIUnpackReservoir(uint4 a, uint4 b, uint4 c)
{
    ReSTIRGIReservoir r = ReSTIRGIUnpackReservoir(a, b);
    r.live = float3(f16tof32(c.x), f16tof32(c.x >> 16), f16tof32(c.y));
    r.staticLight = float3(f16tof32(c.y >> 16), f16tof32(c.w), f16tof32(c.w >> 16));
    r.albedo = float3(c.z & 0xFF, (c.z >> 8) & 0xFF, (c.z >> 16) & 0xFF) / 255.0;
    return r;
}

// The sample with its static lights' part evaluated for this frame's static lights.
ReSTIRGIReservoir ReSTIRGIReshadeStatic(ReSTIRGIReservoir r)
{
    const float3 staticLight = r.albedo / RESTIR_GI_PI * ReSTIRGIStaticIrradiance(r.position, r.shadingNormal, r.normal);
    r.radiance = max(r.radiance - r.staticLight, 0.0) + staticLight;
    r.staticLight = staticLight;
    return r;
}

// The sample with its live part evaluated for this frame's dynamic lights, or last frame's.
ReSTIRGIReservoir ReSTIRGIRelight(ReSTIRGIReservoir r, bool previous)
{
    const float3 live = r.albedo / RESTIR_GI_PI * ReSTIRGIDynamicIrradiance(r.position, r.shadingNormal, r.normal, previous);
    r.radiance = max(r.radiance - r.live, 0.0) + live;
    r.live = live;
    return r;
}

// A pixel's visible surface as resampling needs it, kept for the next frame's temporal reuse.
struct ReSTIRGIPixelSurface
{
    float3 position;
    float3 normal;
    bool valid;
};

uint4 ReSTIRGIPackSurface(ReSTIRGIPixelSurface s)
{
    return s.valid ? uint4(asuint(s.position), ReSTIRGIPackNormal(s.normal)) : uint4(0, 0, 0, 0xFFFFFFFFu);
}

ReSTIRGIPixelSurface ReSTIRGIUnpackSurface(uint4 packed)
{
    ReSTIRGIPixelSurface s;
    s.valid = packed.w != 0xFFFFFFFFu;
    s.position = asfloat(packed.xyz);
    s.normal = s.valid ? ReSTIRGIUnpackNormal(packed.w) : float3(0.0, 0.0, 1.0);
    return s;
}

// Whether two pixels' surfaces are alike enough to share samples: close to the same plane and facing the same way.
bool ReSTIRGISimilarSurface(ReSTIRGIPixelSurface a, ReSTIRGIPixelSurface b, float viewDistance)
{
    return b.valid && abs(dot(a.normal, b.position - a.position)) < 0.02 * viewDistance && dot(a.normal, b.normal) > 0.9;
}

float ReSTIRGILuminance(float3 c)
{
    return dot(c, float3(0.2126, 0.7152, 0.0722));
}

// Whether nothing is between two points, as the pixels' own rays see the scene (the scene mask, not the shadow mask the
// lights use); transmissive surfaces block, since a path ray stops at them.
bool ReSTIRGISegmentVisible(float3 origin, float3 target)
{
    const float3 offset = target - origin;
    const float distance = length(offset);
    if (distance <= 0.0)
        return false;
    RayDesc ray;
    ray.Origin = origin;
    ray.Direction = offset / distance;
    ray.TMin = 0.0;
    ray.TMax = distance;
    IllusionPathPayload payload = PathTracingCreatePayload(PT_RAY_VISIBILITY, 0, 0.0, 0.0);
    payload.hitT = 0.0;
    payload.diffuseOpacity = PathTracingPackHalf4(float4(1.0, 1.0, 1.0, 0.0));
    // Every layer blocks (visibility rays skip surfaces outside these layers).
    payload.parameters.x = 0xFFFFFFFFu;
    PathTracingInlineHit hit;
    const uint flags = RAY_FLAG_ACCEPT_FIRST_HIT_AND_END_SEARCH | PathTracingShadowRayFlags(payload.parameters.x);
    if (PathTracingInlineTraceHit(_ReSTIRGIScene, flags, PT_INSTANCE_SCENE, ray, payload, hit))
        return false;
    return all(PathTracingUnpackHalf4(payload.diffuseOpacity).rgb >= 0.999);
}

// Whether a sample point is visible from a surface point. Leaves from above the surface toward the sample's side, so a
// pixel always sees its own samples.
bool ReSTIRGIVisible(ReSTIRGIPixelSurface s, ReSTIRGIReservoir r)
{
    return ReSTIRGISegmentVisible(ReSTIRGIOffsetRay(s.position, s.normal), ReSTIRGIOffsetRay(r.position, r.normal));
}

// The target function of a sample at a surface: the luminance of what it contributes, without the 1/pi. Zero below the
// surface, behind the sample's face, and, when visibility is asked for, when something is in between.
float ReSTIRGITarget(ReSTIRGIPixelSurface s, ReSTIRGIReservoir r, bool testVisibility)
{
    const float3 offset = r.position - s.position;
    const float distance2 = dot(offset, offset);
    if (distance2 <= 1e-8)
        return 0.0;
    const float3 direction = offset * rsqrt(distance2);
    const float cosine = dot(s.normal, direction);
    if (cosine <= 0.0 || dot(r.normal, -direction) <= 0.0)
        return 0.0;
    const float value = ReSTIRGILuminance(r.radiance) * cosine;
    if (value <= 0.0 || (testVisibility && !ReSTIRGIVisible(s, r)))
        return 0.0;
    return value;
}

// The reconnection shift's Jacobian from the sample's solid angle at one surface to its solid angle at another:
// (cos at the sample toward "to" / distance to "to" squared) over the same toward "from". Zero when invalid.
float ReSTIRGIJacobian(float3 from, float3 to, ReSTIRGIReservoir r)
{
    const float3 toFrom = from - r.position;
    const float3 toTo = to - r.position;
    const float d2From = dot(toFrom, toFrom);
    const float d2To = dot(toTo, toTo);
    const float cosFrom = dot(r.normal, toFrom) * rsqrt(max(d2From, 1e-12));
    const float cosTo = dot(r.normal, toTo) * rsqrt(max(d2To, 1e-12));
    if (cosFrom <= 0.0 || cosTo <= 0.0 || d2To <= 1e-8)
        return 0.0;
    return (cosTo * d2From) / (cosFrom * d2To);
}

// Streaming resampling into a destination pixel's reservoir.
struct ReSTIRGIResampler
{
    ReSTIRGIReservoir selected;
    // The selected sample's target at the destination.
    float selectedTarget;
    float weightSum;
    float count;
};

ReSTIRGIResampler ReSTIRGIBeginResampling()
{
    ReSTIRGIResampler s;
    s.selected = ReSTIRGIEmptyReservoir();
    s.selectedTarget = 0.0;
    s.weightSum = 0.0;
    s.count = 0.0;
    return s;
}

// Offers a candidate already shifted to the destination: its target there, its MIS weight and its weight times the
// Jacobian of the shift.
void ReSTIRGIOffer(inout ReSTIRGIResampler s, ReSTIRGIReservoir candidate, float target, float misWeight, float shiftedWeight, inout ReSTIRGIRandom random)
{
    const float w = misWeight * target * shiftedWeight;
    if (!(w > 0.0) || isinf(w))
        return;
    s.weightSum += w;
    if (ReSTIRGINextFloat(random) * s.weightSum < w)
    {
        s.selected = candidate;
        s.selectedTarget = target;
    }
}

ReSTIRGIReservoir ReSTIRGIEndResampling(ReSTIRGIResampler s, float count)
{
    ReSTIRGIReservoir r = s.selected;
    r.weight = s.selectedTarget > 0.0 ? s.weightSum / s.selectedTarget : 0.0;
    r.count = count;
    return r;
}

// Pairwise MIS (generalised to confidences) between the canonical reservoir and one of k neighbours. Each pair gets the
// share (c_i + c_c / k) / total of the weight and splits it by the balance heuristic between the neighbour (confidence
// c_i) and the canonical (c_c / k). Weights over all domains sum to one, so the result is unbiased.
//   neighbourAtNeighbour: the neighbour's target of its own sample; canonicalAtNeighbourSample: the canonical's target
//   of the neighbour's sample times the Jacobian into the canonical.
float ReSTIRGIPairwiseNeighbourWeight(float neighbourAtNeighbour, float canonicalAtNeighbourSample, float neighbourCount, float canonicalCount, float k, float total)
{
    const float a = neighbourCount * neighbourAtNeighbour;
    const float b = canonicalCount / k * canonicalAtNeighbourSample;
    return a + b > 0.0 ? (neighbourCount + canonicalCount / k) / total * a / (a + b) : 0.0;
}

//   canonicalAtCanonical: the canonical's target of its own sample; neighbourAtCanonicalSample: the neighbour's target of
//   the canonical sample times the Jacobian into the neighbour. Sum this over the neighbours.
float ReSTIRGIPairwiseCanonicalWeight(float canonicalAtCanonical, float neighbourAtCanonicalSample, float neighbourCount, float canonicalCount, float k, float total)
{
    const float a = canonicalCount / k * canonicalAtCanonical;
    const float b = neighbourCount * neighbourAtCanonicalSample;
    return a + b > 0.0 ? (neighbourCount + canonicalCount / k) / total * a / (a + b) : 0.0;
}

#endif
