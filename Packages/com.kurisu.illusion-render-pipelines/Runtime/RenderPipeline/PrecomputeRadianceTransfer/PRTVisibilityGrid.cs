using System.Collections.Generic;
using UnityEngine;

namespace Illusion.Rendering.PRTGI
{
    /// <summary>
    /// The small voxels that remember which probes can be seen from where, so that light doesn't blend through walls.
    /// Every cell between eight probes is cut into the same number of voxels along each axis. A voxel stores one bit per
    /// corner of its cell, set when nothing blocks the line from the voxel's center to that probe. A voxel that sees none of
    /// them borrows from its neighbors.
    /// </summary>
    internal readonly struct PRTVisibilityGrid
    {
        public const int MaxSubdivision = 12;
        private const int CornerCount = 8;

        public PRTProbeGrid Probes { get; }
        public int Subdivision { get; }

        /// <summary>
        /// Number of voxels along each axis. A grid with a single probe along an axis still has one cell there.
        /// </summary>
        public Vector3Int Size { get; }
        public int VoxelCount => checked(Size.x * Size.y * Size.z);

        public PRTVisibilityGrid(PRTProbeGrid probes, int subdivision)
        {
            Probes = probes;
            Subdivision = subdivision;
            Size = Vector3Int.Max(probes.count - Vector3Int.one, Vector3Int.one) * subdivision;
        }

        /// <summary>
        /// Turns what the bake's rays found into the visibility to store: one byte of probe bits per voxel.
        /// </summary>
        /// <param name="traced">
        /// Per voxel, the visible corner probes in the lowest eight bits, followed by one bit for each of the six neighboring
        /// voxels (-x, +x, -y, +y, -z, +z) that nothing separates it from.
        /// </param>
        public byte[] Resolve(uint[] traced, PRTProbeMetadata[] probes)
        {
            Vector3Int cells = Size / Subdivision;
            var usable = new byte[cells.x * cells.y * cells.z];
            for (int i = 0; i < usable.Length; i++)
                usable[i] = UsableCorners(new Vector3Int(i % cells.x, i / cells.x % cells.y, i / (cells.x * cells.y)), probes);

            var visibility = new byte[traced.Length];
            for (int i = 0; i < visibility.Length; i++)
            {
                Vector3Int cell = Voxel(i) / Subdivision;
                visibility[i] = (byte)(traced[i] & usable[cell.x + cells.x * (cell.y + cells.y * cell.z)]);
            }
            FillBlindVoxels(visibility, traced);
            return visibility;
        }

        // Some places can't be seen by any of their eight probes, such as the gap between a boiler and the ceiling. They get
        // the probes of the voxels next to them instead, spreading from voxel to voxel but never through a wall.
        // Voxels inside solid objects are cut off from everything and stay empty.
        private void FillBlindVoxels(byte[] visibility, uint[] traced)
        {
            var blind = new List<int>();
            for (int i = 0; i < visibility.Length; i++)
                if (visibility[i] == 0 && traced[i] >> CornerCount != 0)
                    blind.Add(i);

            var filled = new List<(int voxel, byte bits)>();
            do
            {
                filled.Clear();
                foreach (int voxel in blind)
                {
                    byte bits = BitsFromNeighbors(voxel, visibility, traced[voxel] >> CornerCount);
                    if (bits != 0)
                        filled.Add((voxel, bits));
                }
                // Written after the whole round, so that the result doesn't depend on the order of the voxels.
                foreach ((int voxel, byte bits) in filled)
                    visibility[voxel] = bits;
                blind.RemoveAll(voxel => visibility[voxel] != 0);
            } while (filled.Count > 0);
        }

        private byte BitsFromNeighbors(int index, byte[] visibility, uint open)
        {
            Vector3Int voxel = Voxel(index);
            var strides = new Vector3Int(1, Size.x, Size.x * Size.y);
            int bits = 0;
            for (int axis = 0; axis < 3; axis++)
            {
                if ((open >> axis * 2 & 1) != 0)
                    bits |= SharedBits(visibility[index - strides[axis]], axis, voxel[axis] % Subdivision == 0, false);
                if ((open >> axis * 2 + 1 & 1) != 0)
                    bits |= SharedBits(visibility[index + strides[axis]], axis, voxel[axis] % Subdivision == Subdivision - 1, true);
            }
            return (byte)bits;
        }

        // A neighbor in the next cell has its own eight probes. Only the four between the two cells are also this voxel's,
        // and they are on the opposite side of its cell.
        private static int SharedBits(byte neighbor, int axis, bool otherCell, bool above)
        {
            if (!otherCell)
                return neighbor;
            int shift = CornerCount / 2 >> axis;
            int upperCorners = axis switch { 0 => 0xF0, 1 => 0xCC, _ => 0xAA };
            return above ? (neighbor << shift) & upperCorners : (neighbor & upperCorners) >> shift;
        }

        private Vector3Int Voxel(int index) => new(index % Size.x, index / Size.x % Size.y, index / (Size.x * Size.y));

        // Corner bits follow PRTCornerOffset in ProbeVolume.hlsl: 4 steps along x, 2 along y and 1 along z.
        private byte UsableCorners(Vector3Int cell, PRTProbeMetadata[] probes)
        {
            int mask = 0;
            for (int corner = 0; corner < CornerCount; corner++)
            {
                Vector3Int probe = cell + new Vector3Int(corner >> 2 & 1, corner >> 1 & 1, corner & 1);
                if (probe.x >= Probes.count.x || probe.y >= Probes.count.y || probe.z >= Probes.count.z)
                    continue;
                int id = (probe.x * Probes.count.y + probe.y) * Probes.count.z + probe.z;
                if (probes[id].validity >> 24 != 0)
                    mask |= 1 << corner;
            }
            return (byte)mask;
        }

        /// <summary>
        /// Whether baked visibility has the size this grid needs. No data at all is fine and means "not baked".
        /// </summary>
        public static bool Matches(PRTProbeGrid probes, int subdivision, byte[] visibility)
        {
            int length = visibility?.Length ?? 0;
            if (subdivision == 0)
                return length == 0;
            return subdivision is > 0 and <= MaxSubdivision && length == new PRTVisibilityGrid(probes, subdivision).VoxelCount;
        }
    }
}
