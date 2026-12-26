using Illusion.Rendering.PRTGI;
using UnityEngine;

namespace Illusion.Rendering.Editor
{
    /// <summary>
    /// How the bake's probe visibility rays are laid out for the GPU, shared by the D3D12 and Vulkan tracers.
    /// Matches PRTBakeVisibility.hlsl.
    /// </summary>
    internal static class PRTBakeVisibilityLayout
    {
        public const int DispatchWidth = 1024;

        // Up to 14 rays per voxel, so under a million per dispatch.
        public const int VoxelsPerBatch = 1 << 16;

        public static int DispatchHeight(int voxelCount) => (voxelCount + DispatchWidth - 1) / DispatchWidth;

        // World position of the first probe, and the size of a voxel in w.
        public static Vector4 Origin(PRTVisibilityGrid grid)
        {
            PRTProbeGrid probes = grid.Probes;
            Vector3 origin = probes.origin + (Vector3)probes.min * probes.spacing;
            return new Vector4(origin.x, origin.y, origin.z, probes.spacing / grid.Subdivision);
        }

        // Probes along each axis, and voxels per probe cell in w.
        public static Vector4 ProbeCount(PRTVisibilityGrid grid) =>
            new(grid.Probes.count.x, grid.Probes.count.y, grid.Probes.count.z, grid.Subdivision);
    }
}
