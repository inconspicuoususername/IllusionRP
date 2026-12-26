using System;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;

namespace Illusion.Rendering.PRTGI
{
    /// <summary>
    /// Empty PRT bindings, for cameras and moments without PRT lighting. Shaders that declare the textures need them bound.
    /// </summary>
    internal sealed class PRTNeutralPublication : IDisposable
    {
        private readonly Texture3D _coefficientTexture, _visibilityTexture;
        private readonly RTHandle _coefficients, _visibility;
        private readonly GraphicsBuffer _layout;

        internal PRTNeutralPublication()
        {
            // One probe: nine coefficients in depth.
            _coefficientTexture = CreateEmpty(9, GraphicsFormat.R16G16B16A16_SFloat, 8, "PRT neutral SH");
            _visibilityTexture = CreateEmpty(1, GraphicsFormat.R8_UNorm, 1, "PRT neutral visibility");
            _coefficients = RTHandles.Alloc(_coefficientTexture);
            _visibility = RTHandles.Alloc(_visibilityTexture);
            _layout = PRTLayoutConstants.Allocate();
            _layout.SetData(new PRTLayoutConstants[1]);
        }

        private static Texture3D CreateEmpty(int depth, GraphicsFormat format, int bytesPerTexel, string name)
        {
            var texture = new Texture3D(1, 1, depth, format, TextureCreationFlags.None)
            {
                name = name,
                hideFlags = HideFlags.HideAndDontSave,
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp
            };
            texture.SetPixelData(new byte[depth * bytesPerTexel], 0);
            texture.Apply(false, true);
            return texture;
        }

        private sealed class NeutralData { internal GraphicsBuffer Layout; }

        internal void Record(RenderGraph graph, ContextContainer frameData)
        {
            var bindings = new PRTShaderBindings
            {
                Coefficients = graph.ImportTexture(_coefficients), Visibility = graph.ImportTexture(_visibility),
                Layout = graph.ImportBuffer(_layout), LayoutBuffer = _layout
            };
            frameData.GetOrCreate<PRTShaderResources>().Bindings = bindings;
            using var builder = graph.AddUnsafePass<NeutralData>("PRT empty camera publication", out var bind);
            bind.Layout = _layout;
            bindings.DeclareReads(builder);
            builder.SetGlobalTextureAfterPass(bindings.Coefficients, PRTShaderBindings.CoefficientsId);
            builder.SetGlobalTextureAfterPass(bindings.Visibility, PRTShaderBindings.VisibilityId);
            builder.AllowGlobalStateModification(true);
            builder.AllowPassCulling(false);
            builder.SetRenderFunc(static (NeutralData pass, UnsafeGraphContext context) =>
            {
                var command = CommandBufferHelpers.GetNativeCommandBuffer(context.cmd);
                command.SetGlobalConstantBuffer(pass.Layout, PRTLayoutConstants.ShaderId, 0, PRTLayoutConstants.Stride);
                command.SetGlobalFloat("_coefficientVoxelGridSize", 0);
            });
        }

        public void Dispose()
        {
            _coefficients.Release();
            _visibility.Release();
            CoreUtils.Destroy(_coefficientTexture);
            CoreUtils.Destroy(_visibilityTexture);
            _layout.Dispose();
        }
    }
}
