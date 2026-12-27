#ifndef HYBRID_LIT_DEPTH_ONLY_PASS_INCLUDED
#define HYBRID_LIT_DEPTH_ONLY_PASS_INCLUDED

// URP's Lit depth-only pass with World Space Tiling.

#include "Packages/com.unity.render-pipelines.universal/Shaders/DepthOnlyPass.hlsl"
#include "Packages/com.kurisu.illusion-render-pipelines/Shaders/Lit/HybridLitWorldSpaceTiling.hlsl"

// Depth only needs UVs to clip, and URP's vertex input has no normal to pick the projection axis with.
#if defined(_WORLD_SPACE_TILING) && defined(_ALPHATEST_ON)
#define DEPTH_ONLY_NEEDS_WORLD_SPACE_TILING
#endif

struct HybridLitDepthOnlyAttributes
{
    Attributes base;
#if defined(DEPTH_ONLY_NEEDS_WORLD_SPACE_TILING)
    float3 tilingNormalOS : NORMAL;
#endif
};

Varyings HybridLitDepthOnlyVertex(HybridLitDepthOnlyAttributes input)
{
#if defined(DEPTH_ONLY_NEEDS_WORLD_SPACE_TILING)
    UNITY_SETUP_INSTANCE_ID(input.base);
    ApplyWorldSpaceTiling(input.base.position.xyz, input.tilingNormalOS, input.base.texcoord);
#endif
    return DepthOnlyVertex(input.base);
}

#endif
