#ifndef RESTIR_GI_CONSTANTS_INCLUDED
#define RESTIR_GI_CONSTANTS_INCLUDED

#define RESTIR_GI_PI 3.14159265359

// Matches ReSTIRGIDebugView.
#define RESTIR_GI_DEBUG_HIT_ALBEDO 1
#define RESTIR_GI_DEBUG_HIT_NORMAL 2
#define RESTIR_GI_DEBUG_HIT_DISTANCE 3
#define RESTIR_GI_DEBUG_HIT_EMISSION 4
#define RESTIR_GI_DEBUG_SURFACE_DIRECT_DIFFUSE 5
#define RESTIR_GI_DEBUG_TEMPORAL_CONFIDENCE 6
#define RESTIR_GI_DEBUG_JACOBIAN_HEATMAP 7
#define RESTIR_GI_DEBUG_LIGHT_CHANGE 8

#define RESTIR_GI_JACOBIAN_HEAT_MAX 2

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
    // Dynamic lights this frame and last frame.
    uint dynamicLightCount;
    uint previousDynamicLightCount;
    // Static lights that changed this frame (two entries each: before and after), and invalidated boxes.
    uint changedLightCount;
    uint invalidationCount;
    // How fast the denoiser's history drops with the change of reused light: confidence = 1 - this x change.
    float changeSensitivity;
    // Whether reused samples are relit and dropped on changes (ReSTIRGISettings.changeHandling).
    uint changeHandling;
    // Light-traced samples per dynamic light (LightTrace.hlsl), and how many of them each pixel offers as candidates.
    uint lightSampleCount;
    uint lightCandidates;
    // Candidates of each kind a pixel without history takes, as a multiple.
    uint disocclusionBoost;
    uint padding;
};

#endif