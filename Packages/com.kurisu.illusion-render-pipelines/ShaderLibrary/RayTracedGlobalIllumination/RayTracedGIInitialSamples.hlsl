#ifndef ILLUSION_RAY_TRACED_GI_INITIAL_SAMPLES_INCLUDED
#define ILLUSION_RAY_TRACED_GI_INITIAL_SAMPLES_INCLUDED

// Generates the initial ReSTIR GI sample of every receiver pixel: a ray from the receiver's lobes reaches a secondary
// surface, which path tracing lights through its own material model and light sampling. With
// RAY_TRACED_GI_RADIANCE_CACHE, eligible hits take their radiance from the radiance cache and the others continue the
// path. With RAY_TRACED_GI_SKIP_TRANSMISSION, GI rays pass through every surface that transmits shadows.

#include "Packages/com.kurisu.illusion-render-pipelines/ShaderLibrary/PathTracing/PathTracingRayGenConfig.hlsl"
#include "Packages/com.kurisu.illusion-render-pipelines/ShaderLibrary/PathTracing/RTXPT/PathTracer/Config.h"
#include "Packages/com.kurisu.illusion-render-pipelines/ShaderLibrary/PathTracing/RTXPT/PathTracer/PathTracerTypes.hlsli"
#include "Packages/com.kurisu.illusion-render-pipelines/ShaderLibrary/PathTracing/RTXPT/PathTracerBridgeUnity.hlsli"
#include "Packages/com.kurisu.illusion-render-pipelines/ShaderLibrary/PathTracing/RTXPT/PathTracer/PathTracer.hlsli"

#include "Packages/com.kurisu.illusion-render-pipelines/ShaderLibrary/RayTracedGlobalIllumination/RayTracedGIReceiver.hlsl"
#include "Packages/com.kurisu.illusion-render-pipelines/ShaderLibrary/RayTracedGlobalIllumination/RayTracedGISecondarySurface.hlsl"
#define RTXDI_GI_RESERVOIR_BUFFER u_GIReservoirs
#include "Packages/com.kurisu.illusion-render-pipelines/ShaderLibrary/RTXDI/Include/Rtxdi/GI/Reservoir.hlsli"
#include "Packages/com.kurisu.illusion-render-pipelines/ShaderLibrary/RTXDI/Include/Rtxdi/Utils/RandomSamplerState.hlsli"
#include "Packages/com.kurisu.illusion-render-pipelines/ShaderLibrary/RayTracedGlobalIllumination/RayTracedGIReceiverSampling.hlsl"
#if defined(RAY_TRACED_GI_RADIANCE_CACHE)
#define SHARC_QUERY 1
#include "Packages/com.kurisu.illusion-render-pipelines/ShaderLibrary/RayTracedGlobalIllumination/RayTracedGIRadianceCache.hlsl"
#endif

#define g_GIConst (t_RayTracedGIConstants[0])

#include "Packages/com.kurisu.illusion-render-pipelines/ShaderLibrary/RayTracedGlobalIllumination/RayTracedGILights.hlsl"

// How much the direct light changed at each pixel's traced specular hit: x, signed, and y, the larger of both. Zero for
// pixels that resample their specular.
RWTexture2D<float2> u_SpecularLightChange;

struct SecondarySample
{
    float3 position;
    float3 normal;
    float3 radiance;
    bool environment;
};

void BeginSecondarySample(uint2 pixel, RayTracedGIReceiver receiver, float3 direction, out PathState path, out SecondarySample secondary)
{
    const float coneSpread = g_GIConst.view.pixelConeSpreadAngle;
    path = PathTracer::EmptyPathInitialize(pixel, coneSpread);
    path.setVertexIndex(1);
    path.setDeltaOnlyPath(false);
    path.setCounter(PackedCounters::DiffuseBounces, 1);
    path.SetOrigin(RayTracedGIRayOrigin(receiver.positionWS, receiver.normalWS, receiver.viewDepth, g_GIConst.view));
    path.SetDir(direction);
    path.rayCone = RayCone::make(g_GIConst.view.pixelConeWidth + receiver.viewDepth * coneSpread, coneSpread);

    secondary.position = path.GetOrigin() + direction * g_GIConst.view.environmentDistance;
    secondary.normal = -direction;
    secondary.radiance = 0.0;
    secondary.environment = true;
}

IllusionPathPayload CreateSecondaryPayload(PathState path)
{
    IllusionPathPayload payload = PathTracingCreatePayload(PT_RAY_SCATTER,
        Hash32Combine(path.GetId(), Bridge::getSampleIndex() * 0x9E3779B9u + path.getVertexIndex()),
        path.rayCone.getWidth(), path.rayCone.getSpreadAngle());
#if defined(RAY_TRACED_GI_SKIP_TRANSMISSION)
    PathTracingMarkSkipTransmission(payload);
#endif
    return payload;
}

RayDesc SecondaryRay(PathState path)
{
    RayDesc ray = path.getScatterRay().toRayDesc();
    ray.TMin = 0.0;
    ray.TMax = kMaxRayTravel;
    return ray;
}

// Raster lighting gives the receiver no environment term, so the lighting environment counts in full, without the
// directional discs that raster lights directly.
void HandleFirstBounceMiss(inout PathState path, float3 direction)
{
    EnvMap envMap = Bridge::CreateEnvMap();
    path.SetL(path.GetL() + float4(envMap.EvalLocal(envMap.ToLocal(direction), 0), 0));
    path.terminate();
}

// Raster lights the receiver directly from the emitters of its lights.
void PrepareSecondaryHit(inout IllusionPathPayload payload, RayDesc ray, bool firstBounce, inout SecondarySample secondary)
{
    if (!firstBounce)
        return;
    if (PathTracingHasSurfaceFlag(payload, PT_SURFACE_LIGHT_EMITTER))
        payload.emissionMetallic = PathTracingPackHalf4(float4(0.0, 0.0, 0.0, PathTracingUnpackHalf4(payload.emissionMetallic).a));
    if (PathTracingGetFamily(payload) == PT_FAMILY_OVERLAY)
        return;
    const float3 faceNormal = PathTracingUnpackNormal(payload.normalFace);
    secondary.position = ray.Origin + ray.Direction * payload.hitT;
    secondary.normal = dot(faceNormal, ray.Direction) < 0.0 ? faceNormal : -faceNormal;
    secondary.environment = false;
}

// Clamps the luminance of the sample relative to the radiance that exposure maps to middle gray, so that resampling
// does not spread fireflies.
float3 SecondaryRadiance(PathState path, PathTracer::WorkingContext workingContext)
{
    float3 radiance = path.GetL().rgb;
    float maxRadiance = g_GIConst.radianceClamp * workingContext.PtConsts.preExposedGrayLuminance;
    float luminance = dot(radiance, float3(0.2126, 0.7152, 0.0722));
    if (maxRadiance > 0.0 && luminance > maxRadiance)
        radiance *= maxRadiance / luminance;
    return radiance;
}

#define RAY_TRACED_GI_SAMPLE_NONE 0u
#define RAY_TRACED_GI_SAMPLE_BELOW_SURFACE 1u
#define RAY_TRACED_GI_SAMPLE_TRACED 2u

// The traced specular sample, if any, goes into the record's unused material fields: radiance times the lobe weight, and the
// hit distance.
void StoreInitialSample(uint2 reservoirPosition, uint kind, SecondarySample secondary, float pdf, float4 tracedSpecular)
{
    const RTXDI_GIParameters restirGI = g_GIConst.restirGI;
    SecondaryGBufferData record = (SecondaryGBufferData)0;
    RTXDI_GIReservoir reservoir = RTXDI_EmptyGIReservoir();
    if (kind == RAY_TRACED_GI_SAMPLE_TRACED)
    {
        uint flags = secondary.environment ? kSecondaryGBuffer_IsEnvironmentMap : 0u;
        record.worldPos = secondary.position;
        record.normal = ndirToOctUnorm32(secondary.normal);
        record.throughputAndFlags = Pack_R16G16B16A16_FLOAT(float4(1.0, 1.0, 1.0, 0.0));
        record.throughputAndFlags.y |= flags << 16;
        record.emission = secondary.radiance;
        record.pdf = pdf;
        reservoir = RTXDI_MakeGIReservoir(secondary.position, secondary.normal, secondary.radiance, pdf);
    }
    else if (kind == RAY_TRACED_GI_SAMPLE_BELOW_SURFACE)
    {
        // A reflection below the surface contributes nothing, but it still counts as a sample, so that resampling
        // averages over every sample the lobes generate.
        reservoir = RTXDI_MakeGIReservoir(secondary.position, secondary.normal, 0.0, 0.0);
    }
    const uint2 packedSpecular = Pack_R16G16B16A16_FLOAT(min(tracedSpecular, 65000.0));
    record.diffuseAlbedo = packedSpecular.x;
    record.specularAndRoughness = packedSpecular.y;
    u_SecondaryGBuffer[RTXDI_ReservoirPositionToPointer(restirGI.reservoirBufferParams, reservoirPosition, 0)] = record;
    RTXDI_StoreGIReservoir(reservoir, restirGI.reservoirBufferParams, reservoirPosition, restirGI.bufferIndices.secondarySurfaceReSTIRDIOutputBufferIndex);
}

// Whether the reservoirs sample the specular lobe, rather than a separate ray.
bool ResampledSpecular(RayTracedGIReceiver receiver)
{
    return g_GIConst.specular != 0 && !RayTracedGITracesSpecular(receiver.perceptualRoughness);
}

bool SampleInitialRay(uint2 pixel, out RayTracedGIReceiver receiver, out float3 direction, out float pdf, out float lobeRoughness)
{
    receiver = LoadRayTracedGIReceiver(pixel, g_GIConst.view);
    direction = 0.0;
    pdf = 0.0;
    lobeRoughness = 0.0;
    if (!receiver.valid)
        return false;
    RTXDI_RandomSamplerState rng = RTXDI_InitRandomSampler(pixel, g_GIConst.runtimeParams.frameIndex, RTXDI_GI_GENERATE_INITIAL_SAMPLES_RANDOM_SEED);
    direction = SampleReceiverLobes(rng, receiver, ResampledSpecular(receiver), pdf, lobeRoughness);
    return true;
}

SecondarySample BelowSurfaceSample(RayTracedGIReceiver receiver, float3 direction)
{
    SecondarySample secondary = (SecondarySample)0;
    secondary.position = receiver.positionWS + direction * g_GIConst.view.environmentDistance;
    secondary.normal = -direction;
    return secondary;
}

#if USE_RAY_QUERY

SecondarySample TraceSecondarySample(uint2 pixel, RayTracedGIReceiver receiver, float3 direction, float lobeRoughness)
{
    PathState path;
    SecondarySample secondary;
    BeginSecondarySample(pixel, receiver, direction, path, secondary);
    PathTracer::WorkingContext workingContext = GetWorkingContext();
    RayDesc ray = SecondaryRay(path);
    IllusionPathPayload payload = CreateSecondaryPayload(path);
    uint rayFlags = RAY_FLAG_NONE;
    uint instanceMask = PT_INSTANCE_SCENE;
    bool visibility = false;
    PathTracer::SurfaceHit surface = (PathTracer::SurfaceHit)0;
    PathTracer::NEEVisibility nee = (PathTracer::NEEVisibility)0;

    [loop]
    while (true)
    {
        PathTracingInlineHit hit;
        const bool hitFound = PathTracingInlineTraceHit(SceneBVH, rayFlags, instanceMask, ray, payload, hit);
        if (visibility)
        {
            PathTracer::ConsumeNEEVisibility(nee, Bridge::visibilityTransmission(payload), surface.preScatterPath, surface.shadingData,
                surface.bsdf, surface.uniformSG, workingContext);
        }
        else
        {
            if (!hitFound)
            {
                HandleFirstBounceMiss(path, ray.Direction);
                break;
            }
            payload = CreateSecondaryPayload(path);
            PathTracingInlineShadeHit(SceneBVH, hit, ray, payload);
            if (payload.hitT == PT_NO_SURFACE_T)
            {
                PathTracer::HandleDiagnosticHit(path, ray.Origin, ray.Direction, workingContext);
                break;
            }
            secondary = (SecondarySample)0;
            PrepareSecondaryHit(payload, ray, true, secondary);
            if (!PathTracer::BeginSurfaceHit(path, ray.Origin, ray.Direction, payload.hitT, payload, workingContext, surface))
                break;
            if (!PathTracer::BeginSurfaceNEE(surface, workingContext, nee))
            {
                PathTracer::FinishSurfaceHit(path, surface, nee.result, workingContext);
                break;
            }
            visibility = true;
        }

        if (!PathTracer::NextSurfaceVisibilityRay(surface, nee, workingContext, ray, payload))
        {
            PathTracer::FinishSurfaceHit(path, surface, nee.result, workingContext);
            break;
        }
        rayFlags = Bridge::visibilityRayFlags(payload);
        instanceMask = PT_INSTANCE_SHADOW;
    }
    secondary.radiance = SecondaryRadiance(path, workingContext);
    return secondary;
}

#else

SecondarySample TraceSecondarySample(uint2 pixel, RayTracedGIReceiver receiver, float3 direction, float lobeRoughness)
{
    PathTracer::WorkingContext workingContext = GetWorkingContext();
    PathState path;
    SecondarySample secondary;
    BeginSecondarySample(pixel, receiver, direction, path, secondary);
#if defined(RAY_TRACED_GI_RADIANCE_CACHE)
    // The spread estimate: the perceptual roughness of every specular lobe on the path, plus one for every diffuse lobe.
    float pathRoughness = lobeRoughness;
    uint diffuseBounces = 0;
    float hitRoughness = 0.0;
#endif
    RayDesc ray = (RayDesc)0;
    IllusionPathPayload payload = (IllusionPathPayload)0;
    uint rayFlags = RAY_FLAG_NONE;
    uint instanceMask = PT_INSTANCE_SCENE;
    bool visibility = false;
    PathTracer::SurfaceHit surface = (PathTracer::SurfaceHit)0;
    PathTracer::NEEVisibility nee = (PathTracer::NEEVisibility)0;

    [loop]
    while (path.isActive() || visibility)
    {
        if (!visibility)
        {
            ray = SecondaryRay(path);
            payload = CreateSecondaryPayload(path);
            rayFlags = RAY_FLAG_NONE;
            instanceMask = PT_INSTANCE_SCENE;
        }
        PathTracingInlineHit hit;
        const bool hitFound = PathTracingInlineTraceHit(SceneBVH, rayFlags, instanceMask, ray, payload, hit);
        bool surfaceDone = false;
        if (visibility)
        {
            PathTracer::ConsumeNEEVisibility(nee, Bridge::visibilityTransmission(payload), surface.preScatterPath, surface.shadingData,
                surface.bsdf, surface.uniformSG, workingContext);
        }
        else
        {
            const bool firstBounce = path.getVertexIndex() == 1;
            if (hitFound)
                PathTracingInlineShadeHit(SceneBVH, hit, ray, payload, path.isTerminatingAtNextBounce(), 1);
            if (payload.hitT == PT_NO_SURFACE_T)
            {
                PathTracer::HandleDiagnosticHit(path, ray.Origin, ray.Direction, workingContext);
            }
            else if (payload.hitT < 0.0)
            {
                if (firstBounce)
                    HandleFirstBounceMiss(path, ray.Direction);
                else
                    PathTracer::HandleMiss(path, ray.Origin, ray.Direction, kMaxRayTravel, workingContext);
            }
            else
            {
                PrepareSecondaryHit(payload, ray, firstBounce, secondary);
                if (PathTracingGetFamily(payload) == PT_FAMILY_OVERLAY)
                {
                    PathTracer::HandleOverlayHit(path, ray.Origin, ray.Direction, payload.hitT, payload, workingContext);
                    continue;
                }
#if defined(RAY_TRACED_GI_RADIANCE_CACHE)
                // Emissive hits stay path tracing vertices, so that their emission keeps its weight against light sampling.
                // So does the sample's own hit: its direct light is traced, where the cache would lag behind a moving
                // light and blur its edge over a voxel.
                const float3 faceNormal = PathTracingUnpackNormal(payload.normalFace);
                const float3 hitPosition = ray.Origin + ray.Direction * payload.hitT;
                const float3 hitNormal = dot(faceNormal, ray.Direction) < 0.0 ? faceNormal : -faceNormal;
                float3 cachedRadiance;
                if (!firstBounce
                    && !any(PathTracingUnpackHalf4(payload.emissionMetallic).rgb > 0.0)
                    && !PathTracingHasSurfaceFlag(payload, PT_SURFACE_LIGHT_EMITTER)
                    && RayTracedGIQueryCache(hitPosition, hitNormal, payload.hitT, pathRoughness, cachedRadiance))
                {
                    path.SetL(path.GetL() + float4(path.GetThp() * cachedRadiance, 0.0));
                    path.terminate();
                    break;
                }
                diffuseBounces = path.getCounter(PackedCounters::DiffuseBounces);
                hitRoughness = PathTracingUnpackHalf4(payload.specularRoughness).a;
#endif
                surfaceDone = !PathTracer::BeginSurfaceHit(path, ray.Origin, ray.Direction, payload.hitT, payload, workingContext, surface);
                if (!surfaceDone)
                {
                    visibility = PathTracer::BeginSurfaceNEE(surface, workingContext, nee);
                    if (!visibility)
                    {
                        PathTracer::FinishSurfaceHit(path, surface, nee.result, workingContext);
                        surfaceDone = true;
                    }
                }
            }
        }
        if (visibility)
        {
            if (PathTracer::NextSurfaceVisibilityRay(surface, nee, workingContext, ray, payload))
            {
                rayFlags = Bridge::visibilityRayFlags(payload);
                instanceMask = PT_INSTANCE_SHADOW;
                continue;
            }
            PathTracer::FinishSurfaceHit(path, surface, nee.result, workingContext);
            visibility = false;
            surfaceDone = true;
        }
#if defined(RAY_TRACED_GI_RADIANCE_CACHE)
        if (surfaceDone)
            pathRoughness += path.getCounter(PackedCounters::DiffuseBounces) != diffuseBounces ? 1.0 : hitRoughness;
#endif
    }
    secondary.radiance = SecondaryRadiance(path, workingContext);
    return secondary;
}

#endif

#define RAY_TRACED_GI_FOOTPRINT_RANDOM_SEED 31
#define RAY_TRACED_GI_SPECULAR_RANDOM_SEED 37

bool FootprintLightEnabled()
{
    return g_GIConst.footprintLightAxisCos.w < 1.0;
}

// The distance from the footprint light to the first surface along a direction, or a negative value.
float TraceFootprintLight(float3 direction, float maxDistance)
{
    RayDesc ray;
    ray.Origin = g_GIConst.footprintLightPositionRange.xyz;
    ray.Direction = direction;
    ray.TMin = 0.0;
    ray.TMax = maxDistance;
    IllusionPathPayload payload = PathTracingCreatePayload(PT_RAY_SCATTER, 0, 0.0, 0.0);
    PathTracingInlineHit hit;
    return PathTracingInlineTraceHit(SceneBVH, RAY_FLAG_NONE, PT_INSTANCE_SHADOW, ray, payload, hit) ? hit.t : -1.0;
}

float FootprintDistanceTolerance(float rayLength)
{
    return g_GIConst.view.rayBias + rayLength * 1e-3;
}

// The solid angle density, at the ray origin, with which footprint sampling reaches a secondary surface: the light
// picks a direction uniformly in its cone and takes the first surface along it.
float FootprintPdf(float3 origin, SecondarySample secondary, bool traceVisibility)
{
    if (secondary.environment)
        return 0.0;
    const float3 lightPosition = g_GIConst.footprintLightPositionRange.xyz;
    const float cosCone = g_GIConst.footprintLightAxisCos.w;
    const float3 fromLight = secondary.position - lightPosition;
    const float lightDistance = length(fromLight);
    if (lightDistance <= 0.0 || lightDistance > g_GIConst.footprintLightPositionRange.w)
        return 0.0;
    const float3 lightDirection = fromLight / lightDistance;
    if (dot(lightDirection, g_GIConst.footprintLightAxisCos.xyz) < cosCone)
        return 0.0;
    if (traceVisibility && TraceFootprintLight(lightDirection, lightDistance - FootprintDistanceTolerance(lightDistance)) >= 0.0)
        return 0.0;
    const float3 toOrigin = origin - secondary.position;
    const float originDistance2 = dot(toOrigin, toOrigin);
    const float cosOrigin = abs(dot(secondary.normal, toOrigin)) / sqrt(max(originDistance2, 1e-12));
    const float areaPdf = abs(dot(secondary.normal, lightDirection)) / (2.0 * RTXDI_GI_PI * (1.0 - cosCone) * lightDistance * lightDistance);
    return areaPdf * originDistance2 / max(cosOrigin, 1e-4);
}

// What resampling ranks a candidate by: the radiance that arrives, weighted by the receiver's cosine.
float InitialSampleTarget(RayTracedGIReceiver receiver, float3 direction, SecondarySample secondary)
{
    return dot(secondary.radiance, float3(0.2126, 0.7152, 0.0722)) * saturate(dot(receiver.normalWS, direction));
}

// A bounce off a spot light's small bright footprint is rarely found by a ray from the receiver's lobes. So a second
// candidate aims at a point the light reaches, both candidates are weighted by the balance heuristic of the two
// strategies, and one of them becomes the initial sample.
void GenerateInitialSample(uint2 reservoirPosition)
{
    const uint2 viewport = uint2(g_GIConst.view.viewportSize);
    const uint dispatchWidth = g_GIConst.runtimeParams.activeCheckerboardField != 0 ? (viewport.x + 1) / 2 : viewport.x;
    if (reservoirPosition.x >= dispatchWidth || reservoirPosition.y >= viewport.y)
        return;

    const uint2 pixel = RTXDI_ReservoirPosToPixelPos(reservoirPosition, g_GIConst.runtimeParams.activeCheckerboardField);
    RayTracedGIReceiver receiver;
    float3 lobeDirection;
    float lobePdf;
    float lobeRoughness;
    if (!SampleInitialRay(pixel, receiver, lobeDirection, lobePdf, lobeRoughness))
    {
        StoreInitialSample(reservoirPosition, RAY_TRACED_GI_SAMPLE_NONE, (SecondarySample)0, 0.0, 0.0);
        u_SpecularLightChange[reservoirPosition] = 0.0;
        return;
    }

    const bool footprint = FootprintLightEnabled();
    const float3 origin = RayTracedGIRayOrigin(receiver.positionWS, receiver.normalWS, receiver.viewDepth, g_GIConst.view);
    RTXDI_RandomSamplerState rng = RTXDI_InitRandomSampler(pixel, g_GIConst.runtimeParams.frameIndex, RAY_TRACED_GI_FOOTPRINT_RANDOM_SEED);

    // The second candidate: a direction towards the first surface along a direction in the light's cone.
    float3 footprintDirection = 0.0;
    float footprintDistance = -1.0;
    if (footprint)
    {
        const float cosCone = g_GIConst.footprintLightAxisCos.w;
        const float3 axis = g_GIConst.footprintLightAxisCos.xyz;
        const float cosTheta = 1.0 - RTXDI_GetNextRandom(rng) * (1.0 - cosCone);
        const float sinTheta = sqrt(saturate(1.0 - cosTheta * cosTheta));
        const float phi = 2.0 * RTXDI_GI_PI * RTXDI_GetNextRandom(rng);
        const float3 tangent = normalize(abs(axis.y) < 0.99 ? cross(axis, float3(0.0, 1.0, 0.0)) : cross(axis, float3(1.0, 0.0, 0.0)));
        const float3 lightDirection = normalize(axis * cosTheta + (tangent * cos(phi) + cross(axis, tangent) * sin(phi)) * sinTheta);
        const float lightDistance = TraceFootprintLight(lightDirection, g_GIConst.footprintLightPositionRange.w);
        if (lightDistance > 0.0)
        {
            const float3 toPoint = g_GIConst.footprintLightPositionRange.xyz + lightDirection * lightDistance - origin;
            footprintDistance = length(toPoint);
            footprintDirection = toPoint / max(footprintDistance, 1e-6);
            if (footprintDistance <= FootprintDistanceTolerance(footprintDistance) || dot(receiver.normalWS, footprintDirection) <= 0.0)
                footprintDistance = -1.0;
        }
    }

    SecondarySample chosen = BelowSurfaceSample(receiver, lobeDirection);
    uint chosenKind = RAY_TRACED_GI_SAMPLE_BELOW_SURFACE;
    float chosenTarget = 0.0;
    float chosenPdf = 0.0;
    float weightSum = 0.0;
    [loop]
    for (uint candidate = 0; candidate < 2; candidate++)
    {
        const bool lobe = candidate == 0;
        if (lobe ? !(lobePdf > 0.0) : footprintDistance < 0.0)
            continue;
        const float3 direction = lobe ? lobeDirection : footprintDirection;
        const SecondarySample secondary = TraceSecondarySample(pixel, receiver, direction, lobe ? lobeRoughness : 1.0);
        float pdf = lobePdf;
        if (!lobe)
        {
            // The candidate only counts when the receiver sees the point the light reached.
            if (secondary.environment || abs(distance(secondary.position, origin) - footprintDistance) > FootprintDistanceTolerance(footprintDistance))
                continue;
            pdf = ReceiverLobesPdf(receiver, ResampledSpecular(receiver), direction) + FootprintPdf(origin, secondary, false);
        }
        else if (footprint)
        {
            pdf += FootprintPdf(origin, secondary, true);
        }
        const float target = InitialSampleTarget(receiver, direction, secondary);
        const float weight = pdf > 0.0 ? target / pdf : 0.0;
        weightSum += weight;
        // Without a contribution the lobe candidate is kept, as it is without a footprint light.
        if (lobe || RTXDI_GetNextRandom(rng) * weightSum < weight)
        {
            chosen = secondary;
            chosenKind = RAY_TRACED_GI_SAMPLE_TRACED;
            chosenTarget = target;
            chosenPdf = pdf;
        }
    }
    // The density of the chosen candidate among both, which the lobe density is on its own.
    if (footprint && chosenTarget > 0.0)
        chosenPdf = chosenTarget / weightSum;

    // A glossy lobe is too narrow for neighbors' and earlier frames' samples to fit it, so it is traced on its own.
    float4 tracedSpecular = 0.0;
    float2 specularChange = 0.0;
    if (RayTracedGITracesSpecular(receiver.perceptualRoughness))
    {
        RTXDI_RandomSamplerState specularRng = RTXDI_InitRandomSampler(pixel, g_GIConst.runtimeParams.frameIndex, RAY_TRACED_GI_SPECULAR_RANDOM_SEED);
        float weight;
        const float3 direction = SampleSpecularLobe(specularRng, receiver, weight);
        if (weight > 0.0)
        {
            const SecondarySample secondary = TraceSecondarySample(pixel, receiver, direction, max(receiver.perceptualRoughness, kMinRoughness));
            tracedSpecular = float4(secondary.radiance * weight, distance(secondary.position, origin));
            // A fresh ray each frame needs no relighting, but the denoiser's specular history still holds the old light.
            if (!secondary.environment)
            {
                float3 before, after;
                specularChange = RayTracedGIDirectLight(secondary.position, secondary.normal, before, after);
            }
        }
    }
    u_SpecularLightChange[reservoirPosition] = specularChange;
    StoreInitialSample(reservoirPosition, chosenKind, chosen, chosenPdf, tracedSpecular);
}

#if USE_RAY_QUERY
void RayTracedGIInitialSamples(uint2 reservoirPosition) { GenerateInitialSample(reservoirPosition); }
#else
void RayGen_InitialSamples(uint2 reservoirPosition) { GenerateInitialSample(reservoirPosition); }
#endif

#endif
