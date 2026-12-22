// One cosine-distributed ray per pixel, showing what it hits. Checks the path from the screen through the scene's material
// evaluators.
#ifndef RESTIR_GI_HIT_DEBUG_INCLUDED
#define RESTIR_GI_HIT_DEBUG_INCLUDED

#define USE_RAY_QUERY 1
#include "Packages/com.kurisu.illusion-render-pipelines/ShaderLibrary/PathTracing/Inline/PathTracingInline.hlsl"
#include "Packages/io.davud.restir-gi/Shaders/Common.hlsl"
#include "Packages/io.davud.restir-gi/Shaders/Lights.hlsl"

RWTexture2D<float4> _ReSTIRGIDebugOutput;
Texture2D<float2> _ReSTIRGIExposure;

// Matches ReSTIRGIDebugView.
#define RESTIR_GI_DEBUG_HIT_ALBEDO 1
#define RESTIR_GI_DEBUG_HIT_NORMAL 2
#define RESTIR_GI_DEBUG_HIT_DISTANCE 3
#define RESTIR_GI_DEBUG_HIT_EMISSION 4
#define RESTIR_GI_DEBUG_SURFACE_DIRECT_DIFFUSE 5

void ReSTIRGIHitDebug(uint2 pixel)
{
    const ReSTIRGIConstants c = _ReSTIRGIConstants[0];
    const ReSTIRGISurface surface = ReSTIRGILoadSurface(pixel);
    if (!surface.valid)
    {
        _ReSTIRGIDebugOutput[pixel] = 0.0;
        return;
    }

    if (c.debugView == RESTIR_GI_DEBUG_SURFACE_DIRECT_DIFFUSE)
    {
        // The surface's albedo, from a ray from the camera to it.
        RayDesc view;
        view.Origin = c.cameraPosition.xyz;
        view.Direction = normalize(surface.position - c.cameraPosition.xyz);
        view.TMin = 0.0;
        view.TMax = surface.viewDistance * 1.01 + c.rayBias;
        IllusionPathPayload viewPayload = PathTracingCreatePayload(PT_RAY_SCATTER, 0, 0.0, 0.0);
        PathTracingInlineHit viewHit;
        float3 albedo = 0.0;
        if (PathTracingInlineTraceHit(_ReSTIRGIScene, RAY_FLAG_NONE, PT_INSTANCE_SCENE, view, viewPayload, viewHit))
        {
            PathTracingInlineShadeHit(_ReSTIRGIScene, viewHit, view, viewPayload);
            if (viewPayload.hitT != PT_NO_SURFACE_T)
                albedo = PathTracingUnpackHalf4(viewPayload.diffuseOpacity).rgb;
        }
        const float3 irradiance = ReSTIRGIDirectIrradiance(surface.position, surface.normal, surface.normal);
        _ReSTIRGIDebugOutput[pixel] = float4(albedo / RESTIR_GI_PI * irradiance * _ReSTIRGIExposure.Load(int3(0, 0, 0)).x, 1.0);
        return;
    }

    ReSTIRGIRandom random = ReSTIRGIInitRandom(pixel, c.frame, 0);
    const float2 u = float2(ReSTIRGINextFloat(random), ReSTIRGINextFloat(random));
    RayDesc ray;
    ray.Origin = ReSTIRGIRayOrigin(surface);
    ray.Direction = ReSTIRGISampleCosine(surface.normal, u);
    ray.TMin = 0.0;
    ray.TMax = 1e4;

    IllusionPathPayload payload = PathTracingCreatePayload(PT_RAY_SCATTER, random.state, 0.0, 0.0);
    PathTracingInlineHit hit;
    float3 result = float3(0.0, 0.0, 0.25); // misses show dark blue
    if (PathTracingInlineTraceHit(_ReSTIRGIScene, RAY_FLAG_NONE, PT_INSTANCE_SCENE, ray, payload, hit))
    {
        PathTracingInlineShadeHit(_ReSTIRGIScene, hit, ray, payload);
        if (payload.hitT == PT_NO_SURFACE_T)
            result = float3(1.0, 0.0, 1.0); // hit geometry without a material evaluator
        else if (c.debugView == RESTIR_GI_DEBUG_HIT_ALBEDO)
            result = PathTracingUnpackHalf4(payload.diffuseOpacity).rgb;
        else if (c.debugView == RESTIR_GI_DEBUG_HIT_NORMAL)
            result = PathTracingUnpackNormal(payload.normalShading) * 0.5 + 0.5;
        else if (c.debugView == RESTIR_GI_DEBUG_HIT_DISTANCE)
            result = hit.t / (1.0 + hit.t);
        else
            result = PathTracingUnpackHalf4(payload.emissionMetallic).rgb;
    }
    _ReSTIRGIDebugOutput[pixel] = float4(result, 1.0);
}

#endif
