#ifndef HYBRID_LIT_META_PASS_INCLUDED
#define HYBRID_LIT_META_PASS_INCLUDED

// URP's Lit meta pass, used for lightmap baking, with World Space Tiling.

#include "Packages/com.unity.render-pipelines.universal/Shaders/LitMetaPass.hlsl"
#include "Packages/com.kurisu.illusion-render-pipelines/Shaders/Lit/HybridLitWorldSpaceTiling.hlsl"

Varyings HybridLitMetaVertex(Attributes input)
{
    ApplyWorldSpaceTiling(input.positionOS.xyz, input.normalOS, input.uv0);
    return UniversalVertexMeta(input);
}

#endif
