// Inputs every ReSTIR GI program shares: constants, the screen's depth and normals, and the ray tracing scene.
#ifndef RESTIR_GI_COMMON_INCLUDED
#define RESTIR_GI_COMMON_INCLUDED

// Matches ReSTIRGIConstants in ReSTIRGITracePass.cs.
struct ReSTIRGIConstants
{
    // From pixel coordinates and device depth to a camera-relative world position. Applied as mul(float4, matrix).
    float4x4 texelToWorld;
    float4 cameraPosition;
    float farDepth;
    float rayBias;
    uint debugView;
    uint frame;
};

StructuredBuffer<ReSTIRGIConstants> _ReSTIRGIConstants;
Texture2D<float> _ReSTIRGIDepth;
Texture2D<float4> _ReSTIRGINormals;
RaytracingAccelerationStructure _ReSTIRGIScene;

#define RESTIR_GI_PI 3.14159265359

// The visible surface at a pixel.
struct ReSTIRGISurface
{
    float3 position;
    float3 normal;
    float viewDistance;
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
    surface.valid = true;
    return surface;
}

// Where rays leave the surface: pushed off along the normal, more with distance to cover depth precision.
float3 ReSTIRGIRayOrigin(ReSTIRGISurface surface)
{
    return surface.position + surface.normal * (_ReSTIRGIConstants[0].rayBias + surface.viewDistance * 1e-4);
}

// PCG: one random uint per call, seeded per pixel and frame.
struct ReSTIRGIRandom
{
    uint state;
};

ReSTIRGIRandom ReSTIRGIInitRandom(uint2 pixel, uint frame, uint stream)
{
    ReSTIRGIRandom random;
    random.state = pixel.x * 73856093u ^ pixel.y * 19349663u ^ frame * 83492791u ^ stream * 2654435761u;
    return random;
}

float ReSTIRGINextFloat(inout ReSTIRGIRandom random)
{
    random.state = random.state * 747796405u + 2891336453u;
    uint word = ((random.state >> ((random.state >> 28u) + 4u)) ^ random.state) * 277803737u;
    word = (word >> 22u) ^ word;
    return (word >> 8) * (1.0 / 16777216.0);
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

#endif
