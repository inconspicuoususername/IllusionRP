#ifndef PRT_PROBE_VISIBILITY_INCLUDED
#define PRT_PROBE_VISIBILITY_INCLUDED

#include "Packages/com.kurisu.illusion-render-pipelines/ShaderLibrary/PrecomputeRadianceTransfer/ProbeVolume.hlsl"

// Baked answer to "which of the eight probes around me can I see?", so that light doesn't blend through walls.
// One byte per voxel; the bits follow PRTCornerOffset. The layout is described in PRTVisibilityGrid.cs.
// Stored as 0..1 because Unity can't create integer textures from the CPU.
Texture3D<float> _prtProbeVisibility;

bool PRTHasProbeVisibility()
{
    return _prtVisibilitySubdivision > 0u;
}

// Where to look up lighting for a surface point: one voxel off the surface. A voxel that contains a thin wall could
// belong to either side of it, and this makes sure to ask one on the side the surface faces.
float3 PRTVisibilitySamplePosition(float3 positionWS, float3 normalWS)
{
    return PRTHasProbeVisibility() ? positionWS + normalWS * (_prtGridSpacing / float(_prtVisibilitySubdivision)) : positionWS;
}

// How much of each corner probe can be seen from a point, blended between the closest voxels so that edges stay soft.
// A close voxel can lie in the next room, as rooms meet at walls thinner than a voxel. It then has no probe in common
// with the voxel the point is in, and is left out.
// Returns false when no probe can be seen, for example inside a wall.
bool PRTGetCornerVisibility(float3 node, int3 cell, out float visibility[8])
{
    uint corner;
    [unroll]
    for (corner = 0; corner < 8u; corner++)
        visibility[corner] = 0;

    int subdivision = int(_prtVisibilitySubdivision);
    float3 position = node * float(subdivision) - 0.5;
    int3 first = int3(floor(position));
    float3 rate = position - float3(first);
    uint voxelBits[8];
    float voxelWeights[8];
    uint ownBits = 0;
    float ownWeight = 0;
    uint neighbor;
    [unroll]
    for (neighbor = 0; neighbor < 8u; neighbor++)
    {
        int3 voxel = first + PRTCornerOffset(neighbor);
        voxelBits[neighbor] = 0;
        voxelWeights[neighbor] = PRTCornerWeight(neighbor, rate);
        // The bits of a voxel in another cell are about other probes.
        if (any(voxel < cell * subdivision) || any(voxel >= (cell + 1) * subdivision))
            continue;
        // Voxels inside a wall see nothing and have no bits.
        uint bits = uint(_prtProbeVisibility.Load(int4(voxel, 0)) * 255.0 + 0.5);
        voxelBits[neighbor] = bits;
        if (bits != 0u && voxelWeights[neighbor] > ownWeight)
        {
            ownBits = bits;
            ownWeight = voxelWeights[neighbor];
        }
    }
    float total = 0;
    [unroll]
    for (neighbor = 0; neighbor < 8u; neighbor++)
    {
        float weight = (voxelBits[neighbor] & ownBits) != 0u ? voxelWeights[neighbor] : 0.0;
        total += weight;
        [unroll]
        for (corner = 0; corner < 8u; corner++)
            visibility[corner] += weight * float((voxelBits[neighbor] >> corner) & 1u);
    }
    if (total <= 1e-4)
        return false;
    [unroll]
    for (corner = 0; corner < 8u; corner++)
        visibility[corner] /= total;
    return true;
}

// Leaves out probes behind the surface. One can be visible through a doorway, but its light can't reach the front of the
// wall. The weight fades in over a tenth of a cell so that slanted surfaces get no steps, and never drops to zero so that
// something is left where only such probes are visible. A zero normal, for points in the air, keeps all probes alike.
void PRTRejectProbesBehindSurface(float3 surfaceNode, float3 normalWS, int3 cell, inout float visibility[8])
{
    [unroll]
    for (uint corner = 0; corner < 8u; corner++)
    {
        float height = dot(float3(cell + PRTCornerOffset(corner)) - surfaceNode, normalWS);
        visibility[corner] *= clamp(height * 10.0, 1e-3, 1.0);
    }
}

#endif
