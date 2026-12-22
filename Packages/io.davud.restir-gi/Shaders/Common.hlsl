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
    uint lightCount;
    // Surfaces a path visits after the visible one: 1 is one bounce of light.
    uint maxBounces;
    // Frames already in the reference accumulation; 0 restarts it.
    uint accumulatedFrames;
    // Whether the output is the reference accumulation instead of this frame's estimate.
    uint accumulate;
    // xyz: the camera's forward axis; w: the distance beyond which the denoiser ignores pixels.
    float4 cameraForwardRange;
    // Whether to write the denoiser's inputs.
    uint denoise;
    // Reuse: whether temporal reuse runs, spatial neighbours per pixel and their radius in pixels.
    uint temporalReuse;
    uint spatialSamples;
    float spatialRadius;
    // Confidence cap of the temporal history, in initial samples.
    uint historyLength;
    // RESTIR_GI_WEIGHTS_*.
    uint misWeights;
    // Whether temporal reuse reads a permuted neighbour of the reprojected pixel instead of the pixel itself.
    uint permutation;
    // Whether last frame's reservoirs and surfaces are usable.
    uint historyValid;
    uint2 size;
    uint2 padding;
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
