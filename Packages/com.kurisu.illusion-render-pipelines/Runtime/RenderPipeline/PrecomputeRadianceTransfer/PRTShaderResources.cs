using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;

namespace Illusion.Rendering.PRTGI
{
    /// <summary>
    /// The published PRT lighting of a camera, read by EvaluateProbeVolume.hlsl.
    /// </summary>
    internal struct PRTShaderBindings
    {
        internal static readonly int CoefficientsId = Shader.PropertyToID("_coefficientVoxel3D");
        internal static readonly int VisibilityId = Shader.PropertyToID("_prtProbeVisibility");

        internal TextureHandle Coefficients;
        internal TextureHandle Visibility;
        internal BufferHandle Layout;
        internal GraphicsBuffer LayoutBuffer;

        internal void DeclareReads(IBaseRenderGraphBuilder builder)
        {
            builder.UseTexture(Coefficients, AccessFlags.Read);
            builder.UseTexture(Visibility, AccessFlags.Read);
            builder.UseBuffer(Layout, AccessFlags.Read);
        }

        internal void Bind(ComputeCommandBuffer command, ComputeShader shader, int kernel)
        {
            command.SetComputeTextureParam(shader, kernel, CoefficientsId, Coefficients);
            command.SetComputeTextureParam(shader, kernel, VisibilityId, Visibility);
            command.SetComputeConstantBufferParam(shader, PRTLayoutConstants.ShaderId, LayoutBuffer, 0, PRTLayoutConstants.Stride);
        }
    }

    internal sealed class PRTShaderResources : ContextItem
    {
        internal PRTShaderBindings Bindings;
        public override void Reset() => Bindings = default;
    }
}
