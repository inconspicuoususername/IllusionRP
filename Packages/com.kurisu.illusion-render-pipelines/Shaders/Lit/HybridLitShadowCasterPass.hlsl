#ifndef HYBRID_LIT_SHADOW_CASTER_PASS_INCLUDED
#define HYBRID_LIT_SHADOW_CASTER_PASS_INCLUDED

// URP's Lit shadow caster pass with World Space Tiling.

#include "Packages/com.kurisu.illusion-render-pipelines/ShaderLibrary/Shadow/Shadows.hlsl"
#include "Packages/com.unity.render-pipelines.universal/Shaders/ShadowCasterPass.hlsl"
#include "Packages/com.kurisu.illusion-render-pipelines/Shaders/Lit/HybridLitWorldSpaceTiling.hlsl"

Varyings HybridLitShadowCasterVertex(Attributes input)
{
    UNITY_SETUP_INSTANCE_ID(input);
    ApplyWorldSpaceTiling(input.positionOS.xyz, input.normalOS, input.texcoord);
    return ShadowPassVertex(input);
}

#endif
