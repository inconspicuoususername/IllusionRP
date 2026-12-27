#ifndef HYBRID_LIT_MOTION_VECTORS_PASS_INCLUDED
#define HYBRID_LIT_MOTION_VECTORS_PASS_INCLUDED

// URP's object motion vectors pass with World Space Tiling. Include it with #include_with_pragmas.

// URP's file selects "vert" as the vertex shader. Renaming its function lets the one below take that name.
#define vert ObjectMotionVectorsVertex
#include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/ObjectMotionVectors.hlsl"
#undef vert

#include "Packages/com.kurisu.illusion-render-pipelines/Shaders/Lit/HybridLitWorldSpaceTiling.hlsl"

// Motion vectors only need UVs to clip, and URP's vertex input has no normal to pick the projection axis with.
#if defined(_WORLD_SPACE_TILING) && defined(_ALPHATEST_ON)
#define MOTION_VECTORS_NEED_WORLD_SPACE_TILING
#endif

struct HybridLitMotionVectorsAttributes
{
    Attributes base;
#if defined(MOTION_VECTORS_NEED_WORLD_SPACE_TILING)
    float3 tilingNormalOS : NORMAL;
#endif
};

Varyings vert(HybridLitMotionVectorsAttributes input)
{
#if defined(MOTION_VECTORS_NEED_WORLD_SPACE_TILING)
    UNITY_SETUP_INSTANCE_ID(input.base);
    ApplyWorldSpaceTiling(input.base.position.xyz, input.tilingNormalOS, input.base.uv);
#endif
    return ObjectMotionVectorsVertex(input.base);
}

#endif
