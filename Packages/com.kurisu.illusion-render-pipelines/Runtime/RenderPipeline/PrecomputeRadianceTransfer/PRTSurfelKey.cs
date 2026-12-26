using System;
using UnityEngine;

namespace Illusion.Rendering.PRTGI
{
    /// <summary>
    /// Identifies a spot on a surface across sectors: the merge cell it lies in and the axis it faces, which tells the two
    /// sides of a thin wall apart.
    /// </summary>
    internal readonly struct PRTSurfelKey : IEquatable<PRTSurfelKey>
    {
        public readonly Vector3Int Cell;
        public readonly int Direction;

        public PRTSurfelKey(Vector3 position, Vector3 normal, float mergeDistance)
        {
            Cell = new Vector3Int(Mathf.RoundToInt(position.x / mergeDistance), Mathf.RoundToInt(position.y / mergeDistance),
                Mathf.RoundToInt(position.z / mergeDistance));
            Direction = DominantAxis(normal);
        }

        /// <summary>
        /// The axis a normal is closest to: +x, -x, +y, -y, +z, -z as 0 to 5.
        /// </summary>
        public static int DominantAxis(Vector3 normal)
        {
            Vector3 size = new(Mathf.Abs(normal.x), Mathf.Abs(normal.y), Mathf.Abs(normal.z));
            return size.x >= size.y && size.x >= size.z ? (normal.x >= 0 ? 0 : 1) :
                size.y >= size.z ? (normal.y >= 0 ? 2 : 3) : (normal.z >= 0 ? 4 : 5);
        }

        public bool Equals(PRTSurfelKey other) => Cell == other.Cell && Direction == other.Direction;
        public override bool Equals(object obj) => obj is PRTSurfelKey other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(Cell, Direction);
    }
}
