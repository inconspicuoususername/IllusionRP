#ifndef ILLUSION_HYBRID_LIT_PATH_TRACING_PASS_INCLUDED
#define ILLUSION_HYBRID_LIT_PATH_TRACING_PASS_INCLUDED

#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Color.hlsl"
#include "Packages/com.kurisu.illusion-render-pipelines/ShaderLibrary/PathTracing/PathTracingLitSurface.hlsl"
#include "Packages/com.kurisu.illusion-render-pipelines/Shaders/Lit/HybridLitWorldSpaceTiling.hlsl"

#if defined(_SURFACE_TYPE_TRANSPARENT) && defined(_ALPHAPREMULTIPLY_ON)
#define HYBRID_LIT_PATH_TRACING_FILM
#endif

// Standard coverage reads the mesh's UVs, so a world-space tiled material runs its own any-hit shader instead.
#if !defined(_SMOOTHNESS_TEXTURE_ALBEDO_CHANNEL_A) && !defined(_WORLD_SPACE_TILING)
#define PATH_TRACING_STANDARD_COVERAGE PathTracingStandardCoverage(_BaseMap, _BaseMap_ST, 0, _BaseColor, _Cutoff, _ALPHATEST_ON, _SURFACE_TYPE_TRANSPARENT, _ALPHAPREMULTIPLY_ON)
#endif

// Replaces the hit's UV and tangent with the ones the vertex shaders use when World Space Tiling is on.
void ApplyWorldSpaceTiling(inout PathTracingHitContext hit)
{
#if defined(_WORLD_SPACE_TILING)
    float3 tangentWS;
    hit.vertex.texCoord0.xy = GetWorldSpaceTilingUV(hit.positionWS, hit.vertexNormalWS, tangentWS);
    hit.tangentWS = float4(tangentWS, WORLD_SPACE_TILING_TANGENT_SIGN);
#endif
}

// The ray's texture footprint is measured with the mesh's UVs. World-space tiling has one UV unit per meter instead.
void ApplyWorldSpaceTilingFootprint(PathTracingHitContext hit, IllusionPathPayload payload)
{
#if defined(_WORLD_SPACE_TILING)
    float coneWidth = abs(payload.coneWidth + payload.coneSpread * RayTCurrent());
    g_PathTracingUVFootprint = coneWidth / max(abs(dot(WorldRayDirection(), hit.faceNormalWS)), 1e-4);
#endif
}

float2 HybridLitPathTracingUV(PathTracingHitContext hit)
{
    return TRANSFORM_TEX(hit.vertex.texCoord0.xy, _BaseMap);
}

PathTracingLitSurface HybridLitPathTracingSurface(PathTracingHitContext hit)
{
    SurfaceData surfaceData;
    InitializeStandardLitSurfaceData(HybridLitPathTracingUV(hit), surfaceData);

    PathTracingLitSurface surface = PathTracingInitLitSurface();
    surface.normalWS = PathTracingTangentToWorld(surfaceData.normalTS, hit);
    surface.albedo = surfaceData.albedo;
    surface.specular = surfaceData.specular;
    surface.metallic = surfaceData.metallic;
    surface.smoothness = surfaceData.smoothness;
    surface.emission = surfaceData.emission;
    surface.alpha = surfaceData.alpha;
    surface.coatMask = surfaceData.clearCoatMask;
#if defined(HYBRID_LIT_PATH_TRACING_FILM)
    surface.specularTransmission = 1.0 - surface.alpha;
    surface.ior = PathTracingIorFromF0(Luminance(PathTracingLitF0(surface)));
    surface.thin = true;
#endif
    return surface;
}

[shader("closesthit")]
void PathTracingClosestHit(inout IllusionPathPayload payload : SV_RayPayload, AttributeData attributes : SV_IntersectionAttributes)
{
    PathTracingHitContext hit = PathTracingGetHitContext(attributes, payload);
    ApplyWorldSpaceTiling(hit);
    ApplyWorldSpaceTilingFootprint(hit, payload);
    PathTracingWriteLitSurface(payload, hit, HybridLitPathTracingSurface(hit));
}

[shader("anyhit")]
void PathTracingAnyHit(inout IllusionPathPayload payload : SV_RayPayload, AttributeData attributes : SV_IntersectionAttributes)
{
    if (!PathTracingAcceptShadowCaster(payload))
        return;
#if defined(_ALPHATEST_ON) || defined(_SURFACE_TYPE_TRANSPARENT)
#if defined(_SURFACE_TYPE_TRANSPARENT)
    if (PathTracingSkipsTransmission(payload) || PathTracingIsCulledFace())
    {
        IgnoreHit();
        return;
    }
#endif
    PathTracingHitContext hit = PathTracingGetCoverageContext(attributes, payload);
    ApplyWorldSpaceTiling(hit);
    g_PathTracingClipped = false;
    half alpha = Alpha(SampleAlbedoAlpha(HybridLitPathTracingUV(hit), TEXTURE2D_ARGS(_BaseMap, sampler_BaseMap)).a, _BaseColor, _Cutoff);
    if (g_PathTracingClipped)
    {
        IgnoreHit();
        return;
    }
    if (PathTracingGetRayKind(payload) == PT_RAY_VISIBILITY)
    {
#if defined(_SURFACE_TYPE_TRANSPARENT)
        PathTracingAccumulateShadowTransmission(payload, 1.0 - alpha);
#endif
        return;
    }
#if !defined(_SURFACE_TYPE_TRANSPARENT) || defined(HYBRID_LIT_PATH_TRACING_FILM)
    alpha = 1.0;
#endif
    if (!PathTracingAcceptCoverage(payload, alpha))
    {
        IgnoreHit();
        return;
    }

#endif
    PathTracingRecordRandomWalk(payload, attributes);
}

#endif
