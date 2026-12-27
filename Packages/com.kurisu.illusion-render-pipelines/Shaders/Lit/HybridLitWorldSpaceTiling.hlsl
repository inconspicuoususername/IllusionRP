#ifndef HYBRID_LIT_WORLD_SPACE_TILING_INCLUDED
#define HYBRID_LIT_WORLD_SPACE_TILING_INCLUDED

// World Space Tiling (_WORLD_SPACE_TILING): textures are placed by world position instead of by the mesh's UVs,
// so neighbouring pieces continue each other's pattern. One UV unit is one meter before the material's Tiling.
//
// Each vertex is projected along the world axis its normal is closest to. All vertices of a triangle must pick the
// same axis, so this is meant for flat, hard-edged surfaces such as walls and floors.

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

// Two axes this close count as equal, and the order below decides. Without it, rounding could make
// the vertices of a surface at exactly 45 degrees pick different axes.
#define WORLD_SPACE_TILING_AXIS_TOLERANCE 0.01

// The bitangent points along +V for every projection below, in Unity's tangent convention.
#define WORLD_SPACE_TILING_TANGENT_SIGN -1.0

// Returns the UV at a world position, and the world direction in which U grows along the surface.
// U is flipped by the side the surface faces, so textures are never mirrored.
float2 GetWorldSpaceTilingUV(float3 positionWS, float3 normalWS, out float3 tangentWS)
{
    float3 weight = abs(normalWS);
    float2 uv;

    if (weight.y + WORLD_SPACE_TILING_AXIS_TOLERANCE >= max(weight.x, weight.z)) // Floors and ceilings
    {
        float side = normalWS.y < 0.0 ? -1.0 : 1.0;
        uv = float2(side * positionWS.x, positionWS.z);
        tangentWS = float3(side, 0.0, 0.0);
    }
    else if (weight.x + WORLD_SPACE_TILING_AXIS_TOLERANCE >= weight.z) // Walls facing along X
    {
        float side = normalWS.x < 0.0 ? -1.0 : 1.0;
        uv = float2(side * positionWS.z, positionWS.y);
        tangentWS = float3(0.0, 0.0, side);
    }
    else // Walls facing along Z
    {
        float side = normalWS.z < 0.0 ? 1.0 : -1.0;
        uv = float2(side * positionWS.x, positionWS.y);
        tangentWS = float3(side, 0.0, 0.0);
    }

    // On a surface that isn't aligned with the axis, the tangent still has to lie in the surface.
    tangentWS = normalize(tangentWS - normalWS * dot(normalWS, tangentWS));
    return uv;
}

// The functions below replace a vertex's UV (and tangent) before a vertex shader uses them. They do nothing when
// World Space Tiling is off. Call UNITY_SETUP_INSTANCE_ID first, because they need the object's matrices.
void ApplyWorldSpaceTiling(float3 positionOS, float3 normalOS, inout float2 texcoord)
{
#if defined(_WORLD_SPACE_TILING)
    float3 unusedTangentWS;
    texcoord = GetWorldSpaceTilingUV(TransformObjectToWorld(positionOS), TransformObjectToWorldNormal(normalOS), unusedTangentWS);
#endif
}

void ApplyWorldSpaceTiling(float3 positionOS, float3 normalOS, inout float2 texcoord, inout float4 tangentOS)
{
#if defined(_WORLD_SPACE_TILING)
    float3 tangentWS;
    texcoord = GetWorldSpaceTilingUV(TransformObjectToWorld(positionOS), TransformObjectToWorldNormal(normalOS), tangentWS);
    // Vertex shaders multiply the sign by GetOddNegativeScale(), so it is applied here once to cancel out.
    tangentOS = float4(TransformWorldToObjectDir(tangentWS), WORLD_SPACE_TILING_TANGENT_SIGN * GetOddNegativeScale());
#endif
}

#endif
