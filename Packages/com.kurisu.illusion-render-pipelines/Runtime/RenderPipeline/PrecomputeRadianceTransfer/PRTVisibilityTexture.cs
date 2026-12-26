using System;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace Illusion.Rendering.PRTGI
{
    /// <summary>
    /// GPU copy of the baked probe visibility: one byte per voxel. See <see cref="PRTVisibilityGrid"/>.
    /// </summary>
    internal sealed class PRTVisibilityTexture : IDisposable
    {
        public static readonly int ShaderId = Shader.PropertyToID("_prtProbeVisibility");

        private readonly Texture3D _texture;
        public RTHandle Handle { get; }
        public long Bytes { get; }

        /// <summary>
        /// A single empty voxel, for shaders that need the texture bound while there is nothing to look up.
        /// </summary>
        public PRTVisibilityTexture() : this(Vector3Int.one, new byte[1]) { }

        public PRTVisibilityTexture(PRTVisibilityGrid grid, byte[] visibility) : this(grid.Size, visibility) { }

        private PRTVisibilityTexture(Vector3Int size, byte[] visibility)
        {
            // Unity can't create an integer texture from the CPU, so the shader turns 0..1 back into the byte.
            _texture = new Texture3D(size.x, size.y, size.z, GraphicsFormat.R8_UNorm, TextureCreationFlags.None)
            {
                name = "PRT Probe Visibility",
                hideFlags = HideFlags.HideAndDontSave,
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp
            };
            _texture.SetPixelData(visibility, 0);
            _texture.Apply(false, true);
            Handle = RTHandles.Alloc(_texture);
            Bytes = visibility.Length;
        }

        public void Dispose()
        {
            Handle.Release();
            CoreUtils.Destroy(_texture);
        }
    }
}
