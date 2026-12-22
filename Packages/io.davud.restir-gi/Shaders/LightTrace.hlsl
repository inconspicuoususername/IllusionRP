// Light-traced samples (a ray traced RSM): rays from each dynamic light, uniform over its cone, and the light leaving
// what they hit, shaded like a path hit. The pixels pick from these as extra initial candidates (Sample.hlsl), so light
// at a place the flashlight only just reached is found at once instead of by chance.
#ifndef RESTIR_GI_LIGHT_TRACE_INCLUDED
#define RESTIR_GI_LIGHT_TRACE_INCLUDED

#define USE_RAY_QUERY 1
#include "Packages/com.kurisu.illusion-render-pipelines/ShaderLibrary/PathTracing/Inline/PathTracingInline.hlsl"
#include "Packages/io.davud.restir-gi/Shaders/Common.hlsl"
#include "Packages/io.davud.restir-gi/Shaders/Lights.hlsl"
#include "Packages/io.davud.restir-gi/Shaders/Reservoir.hlsl"
#include "Packages/io.davud.restir-gi/Shaders/Path.hlsl"
#include "Packages/io.davud.restir-gi/Shaders/LightSamples.hlsl"

// ENTRY
void ReSTIRGILightTrace(uint2 id)
{
    // id.x: the sample; id.y: the dynamic light.
    const ReSTIRGIConstants c = _ReSTIRGIConstants[0];
    ReSTIRGIReservoir s = ReSTIRGIEmptyReservoir();
    const ReSTIRGILight light = _ReSTIRGIDynamicLights[id.y];
    const float coneCos = ReSTIRGILightConeCos(light);
    if (coneCos <= 1.0)
    {
        ReSTIRGIRandom random = ReSTIRGIInitRandom(id, c.frame, 5);
        RayDesc ray;
        ray.Origin = light.positionType.xyz;
        ray.Direction = ReSTIRGISampleCone(light.directionRange.xyz, coneCos, float2(ReSTIRGINextFloat(random), ReSTIRGINextFloat(random)));
        ray.TMin = 0.0;
        ray.TMax = light.directionRange.w;
        ReSTIRGIHit hit;
        float3 radiance, live, staticLight;
        if (ReSTIRGITracePath(ray, random, hit, radiance, live, staticLight))
        {
            s.position = hit.position;
            s.normal = hit.faceNormal;
            s.shadingNormal = hit.normal;
            s.albedo = hit.albedo;
            s.radiance = radiance;
            s.live = live;
            s.staticLight = staticLight;
            s.weight = ReSTIRGIConePdf(coneCos) * dot(hit.faceNormal, -ray.Direction) / (hit.t * hit.t);
            s.count = float(id.y);
        }
    }
    ReSTIRGIStoreLightSample(id.y * c.lightSampleCount + id.x, s);
}

#endif
