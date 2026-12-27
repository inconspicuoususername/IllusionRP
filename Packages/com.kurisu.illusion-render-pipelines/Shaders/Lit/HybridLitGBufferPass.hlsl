#ifndef HYBRID_LIT_DEFERRED_GBUFFER_PASS_INCLUDED
#define HYBRID_LIT_DEFERRED_GBUFFER_PASS_INCLUDED

// URP's Lit GBuffer pass with World Space Tiling. The Forward GBuffer pass is in HybridLitForwardGBufferPass.hlsl.

#include "Packages/com.unity.render-pipelines.universal/Shaders/LitGBufferPass.hlsl"
#include "Packages/com.kurisu.illusion-render-pipelines/Shaders/Lit/HybridLitWorldSpaceTiling.hlsl"

Varyings HybridLitGBufferVertex(Attributes input)
{
    UNITY_SETUP_INSTANCE_ID(input);
    ApplyWorldSpaceTiling(input.positionOS.xyz, input.normalOS, input.texcoord, input.tangentOS);
    return LitGBufferPassVertex(input);
}

#endif
