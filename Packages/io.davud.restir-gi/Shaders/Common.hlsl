// Inputs every ReSTIR GI program shares: constants, the screen's depth and normals, and the ray tracing scene.
#ifndef RESTIR_GI_COMMON_INCLUDED
#define RESTIR_GI_COMMON_INCLUDED

#include "Packages/io.davud.restir-gi/Shaders/Constants.hlsl"
#include "Packages/io.davud.restir-gi/Shaders/Random.hlsl"

StructuredBuffer<ReSTIRGIConstants> _ReSTIRGIConstants;
Texture2D<float> _ReSTIRGIDepth;
Texture2D<float4> _ReSTIRGINormals;
RaytracingAccelerationStructure _ReSTIRGIScene;
// Boxes whose history is dropped this frame (ReSTIRGIInvalidation): min and max corners, two entries per box.
StructuredBuffer<float4> _ReSTIRGIInvalidations;

// The visible surface at a pixel.
struct ReSTIRGISurface
{
    float3 position;
    float3 normal;
    float viewDistance;
    // Along the camera's forward axis.
    float viewDepth;
    bool valid;
};

ReSTIRGISurface ReSTIRGILoadSurface(uint2 pixel)
{
    const ReSTIRGIConstants c = _ReSTIRGIConstants[0];
    ReSTIRGISurface surface = (ReSTIRGISurface)0;
    const float deviceDepth = _ReSTIRGIDepth.Load(int3(pixel, 0));
    if (deviceDepth == c.farDepth)
        return surface;
    const float3 normal = _ReSTIRGINormals.Load(int3(pixel, 0)).xyz;
    if (dot(normal, normal) < 1e-6)
        return surface;
    const float4 relative = mul(float4(float2(pixel) + 0.5, deviceDepth, 1.0), c.texelToWorld);
    surface.position = relative.xyz / relative.w + c.cameraPosition.xyz;
    surface.normal = normalize(normal);
    surface.viewDistance = length(relative.xyz / relative.w);
    surface.viewDepth = dot(relative.xyz / relative.w, c.cameraForwardRange.xyz);
    surface.valid = true;
    return surface;
}

// Where rays leave a surface: pushed off along the normal, more with distance from the camera to cover precision.
float3 ReSTIRGIOffsetRay(float3 position, float3 normal)
{
    const ReSTIRGIConstants c = _ReSTIRGIConstants[0];
    return position + normal * (c.rayBias + distance(position, c.cameraPosition.xyz) * 1e-4);
}

float3 ReSTIRGIRayOrigin(ReSTIRGISurface surface)
{
    return ReSTIRGIOffsetRay(surface.position, surface.normal);
}

// Cosine-weighted direction around a normal; pdf = cos / pi.
float3 ReSTIRGISampleCosine(float3 normal, float2 u)
{
    const float r = sqrt(u.x);
    const float phi = 2.0 * RESTIR_GI_PI * u.y;
    const float3 tangent = normalize(abs(normal.y) < 0.999 ? cross(normal, float3(0, 1, 0)) : cross(normal, float3(1, 0, 0)));
    const float3 bitangent = cross(normal, tangent);
    return normalize(tangent * (r * cos(phi)) + bitangent * (r * sin(phi)) + normal * sqrt(max(0.0, 1.0 - u.x)));
}

// Rounded to 8-bit unorm, as reservoirs store albedo: what's computed from a stored value must match what was
// computed before storing it, or relighting reports changes that aren't there.
float3 ReSTIRGIQuantizeUnorm8(float3 v)
{
    return round(saturate(v) * 255.0) / 255.0;
}

// Whether a point is inside one of this frame's invalidated boxes.
bool ReSTIRGIInvalidated(float3 position)
{
    const uint count = _ReSTIRGIConstants[0].invalidationCount;
    for (uint i = 0; i < count; i++)
        if (all(position >= _ReSTIRGIInvalidations[2 * i].xyz) && all(position <= _ReSTIRGIInvalidations[2 * i + 1].xyz))
            return true;
    return false;
}

#endif
