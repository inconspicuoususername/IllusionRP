#ifndef PRT_BAKE_VISIBILITY_INCLUDED
#define PRT_BAKE_VISIBILITY_INCLUDED

// Layout of the rays that find out which probes each voxel can see. Shared by the D3D12 and inline bakes, which only
// differ in how they trace. Matches PRTBakeVisibilityLayout.cs; voxels are ordered like the texture they end up in.

#define PRT_BAKE_VISIBILITY_DISPATCH_WIDTH 1024
#define PRT_BAKE_VISIBILITY_BITS 14

RWStructuredBuffer<uint> _PRTBakeVisibilityBits;
float4 _PRTBakeVisibilityOrigin;     // position of the first probe, voxel size
float4 _PRTBakeVisibilityProbeCount; // probes per axis, voxels per cell and axis
uint _PRTBakeVisibilityFirstVoxel;
uint _PRTBakeVisibilityVoxelCount;

struct PRTBakeVisibilityVoxel
{
    int3 coordinate;
    int3 cell;
    float3 center;
};

PRTBakeVisibilityVoxel PRTBakeGetVisibilityVoxel(uint index)
{
    int3 probes = int3(_PRTBakeVisibilityProbeCount.xyz);
    int subdivision = int(_PRTBakeVisibilityProbeCount.w);
    int3 size = max(probes - 1, 1) * subdivision;
    int voxel = int(index);
    int3 coordinate = int3(voxel % size.x, voxel / size.x % size.y, voxel / (size.x * size.y));

    PRTBakeVisibilityVoxel result;
    result.coordinate = coordinate;
    result.cell = coordinate / subdivision;
    result.center = _PRTBakeVisibilityOrigin.xyz + (float3(coordinate) + 0.5) * _PRTBakeVisibilityOrigin.w;
    return result;
}

// Index of the probe at one corner of a cell, or -1 past the end of the grid.
int PRTBakeGetCornerProbe(int3 cell, uint corner)
{
    int3 probes = int3(_PRTBakeVisibilityProbeCount.xyz);
    int3 probe = cell + PRTCornerOffset(corner);
    return any(probe >= probes) ? -1 : (probe.x * probes.y + probe.y) * probes.z + probe.z;
}

// Where the ray for one bit of a voxel ends: the eight probes around it, then the neighboring voxels in the order -x, +x, -y,
// +y, -z, +z. False when there is nothing there because the grid ends.
bool PRTBakeGetVisibilityTarget(PRTBakeVisibilityVoxel voxel, uint bit, out float3 target)
{
    target = voxel.center;
    if (bit < 8u)
    {
        int probe = PRTBakeGetCornerProbe(voxel.cell, bit);
        if (probe < 0)
            return false;
        target = _PRTBakeProbes[probe].xyz;
        return true;
    }
    uint axis = (bit - 8u) / 2u;
    int3 step = int3(axis == 0u, axis == 1u, axis == 2u) * ((bit & 1u) != 0u ? 1 : -1);
    int3 neighbor = voxel.coordinate + step;
    int3 size = max(int3(_PRTBakeVisibilityProbeCount.xyz) - 1, 1) * int(_PRTBakeVisibilityProbeCount.w);
    target += float3(step) * _PRTBakeVisibilityOrigin.w;
    return all(neighbor >= 0) && all(neighbor < size);
}

#endif
