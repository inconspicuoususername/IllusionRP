// Renders the guide buffers DLSS Ray Reconstruction needs while it runs as the camera's URP upscaler.
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace Illusion.Rendering
{
    public static class RayReconstructionUpscaler
    {
        public const string Id = "illusion.dlss-rr";

        public const string Name = "DLSS Ray Reconstruction";

        // Ray Reconstruction denoises the frame itself, so effects leave their noise to it while this is true.
        public static bool IsActive(ContextContainer frameData) =>
            IsEnabled && UniversalRenderingUtility.GetActiveTemporalUpscalerId(frameData) == Id;

        // Switched off in the Rendering Debugger, the upscaler stays selected but neither jitters nor runs.
        public static bool IsEnabled => IllusionRuntimeRenderingConfig.Get().EnableRayReconstruction;
    }

    /// <summary>
    /// The guides of this frame, at the render resolution. The upscaler skips Ray Reconstruction when they are missing.
    /// </summary>
    public class RayReconstructionGuides : ContextItem
    {
        public TextureHandle DiffuseAlbedo;
        public TextureHandle SpecularAlbedo;
        // World normal and perceptual roughness.
        public TextureHandle NormalRoughness;
        // Hardware depth in a color format.
        public TextureHandle Depth;
        // In render pixels, toward the previous frame.
        public TextureHandle MotionVectors;
        public TextureHandle SpecularMotionVectors;
        // Ray traced GI's specular signal with its hit distance in alpha, when it ran this frame.
        public TextureHandle SpecularHit;

        public bool IsValid => DiffuseAlbedo.IsValid();

        public override void Reset()
        {
            DiffuseAlbedo = SpecularAlbedo = NormalRoughness = Depth = MotionVectors = SpecularMotionVectors = SpecularHit = TextureHandle.nullHandle;
        }
    }

    public class RayReconstructionGuidesPass : ScriptableRenderPass
    {
        private class DrawPassData
        {
            internal RendererListHandle RendererList;
            internal TextureHandle Normals;
            internal TextureHandle ForwardGBuffer;
            internal TextureHandle Motion;
            internal TextureHandle SpecularHit;
        }

        private class GuidesPassData
        {
            internal ComputeShader Shader;
            internal int Kernel;
            internal TextureHandle Depth;
            internal TextureHandle Normals;
            internal TextureHandle ForwardGBuffer;
            internal TextureHandle Motion;
            internal TextureHandle SpecularMotionInput;
            internal TextureHandle DepthOutput;
            internal TextureHandle NormalRoughness;
            internal TextureHandle MotionVectors;
            internal TextureHandle SpecularMotionVectors;
            internal int Width;
            internal int Height;
        }

        private static readonly int Normals = Shader.PropertyToID("_RayReconstructionNormals");
        private static readonly int ForwardGBuffer = Shader.PropertyToID("_RayReconstructionForwardGBuffer");
        private static readonly int Motion = Shader.PropertyToID("_RayReconstructionMotion");
        private static readonly int SpecularHit = Shader.PropertyToID("_RayReconstructionSpecularHit");
        private static readonly int HasSpecularHit = Shader.PropertyToID("_RayReconstructionHasSpecularHit");
        private static readonly int Depth = Shader.PropertyToID("_RayReconstructionDepth");
        private static readonly int SpecularMotionInput = Shader.PropertyToID("_RayReconstructionSpecularMotionInput");
        private static readonly int DepthOutput = Shader.PropertyToID("_RayReconstructionDepthOutput");
        private static readonly int NormalRoughness = Shader.PropertyToID("_RayReconstructionNormalRoughness");
        private static readonly int MotionVectors = Shader.PropertyToID("_RayReconstructionMotionVectors");
        private static readonly int SpecularMotionVectors = Shader.PropertyToID("_RayReconstructionSpecularMotionVectors");
        private static readonly int Size = Shader.PropertyToID("_RayReconstructionSize");

        private readonly IllusionRendererData _rendererData;
        private readonly Shader _shader;
        private readonly ComputeShader _computeShader;
        private readonly int _kernel;
        private readonly List<ShaderTagId> _shaderTags = new()
        {
            new ShaderTagId("UniversalForward"),
            new ShaderTagId("UniversalForwardOnly"),
            new ShaderTagId("SRPDefaultUnlit")
        };

        public RayReconstructionGuidesPass(IllusionRendererData rendererData, Shader shader, ComputeShader computeShader)
        {
            profilingSampler = new ProfilingSampler("Ray Reconstruction Guides");
            renderPassEvent = IllusionRenderPassEvent.RayReconstructionGuidesPass;
            _rendererData = rendererData;
            _shader = shader;
            _computeShader = computeShader;
            if (computeShader) _kernel = computeShader.FindKernel("PrepareGuides");
            ConfigureInput(ScriptableRenderPassInput.Depth | ScriptableRenderPassInput.Normal | ScriptableRenderPassInput.Motion);
        }

        public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
        {
            if (!_shader || !_computeShader || !RayReconstructionUpscaler.IsActive(frameData))
                return;

            var cameraData = frameData.Get<UniversalCameraData>();
            var resourceData = frameData.Get<UniversalResourceData>();
            var renderingData = frameData.Get<UniversalRenderingData>();
            var wetData = frameData.GetOrCreate<WetSurfaceFrameData>();
            var forwardGBuffer = wetData.ModifiedForwardBuffer.IsValid()
                ? wetData.ModifiedForwardBuffer
                : wetData.ForwardBuffer.IsValid()
                    ? wetData.ForwardBuffer
                    : _rendererData.ForwardGBufferRT != null
                        ? renderGraph.ImportTexture(_rendererData.ForwardGBufferRT)
                        : TextureHandle.nullHandle;
            if (_rendererData.DepthPyramidRT == null || !forwardGBuffer.IsValid() || !resourceData.cameraNormalsTexture.IsValid()
                || !resourceData.motionVectorColor.IsValid() || !resourceData.activeDepthTexture.IsValid())
                return;

            int width = cameraData.cameraTargetDescriptor.width;
            int height = cameraData.cameraTargetDescriptor.height;
            var guides = frameData.GetOrCreate<RayReconstructionGuides>();
            guides.DiffuseAlbedo = CreateTexture(renderGraph, width, height, GraphicsFormat.R8G8B8A8_UNorm, "_RayReconstructionDiffuseAlbedo",
                new Color(0.5f, 0.5f, 0.5f, 1.0f));
            guides.SpecularAlbedo = CreateTexture(renderGraph, width, height, GraphicsFormat.R8G8B8A8_UNorm, "_RayReconstructionSpecularAlbedo",
                new Color(0.04f, 0.04f, 0.04f, 1.0f));
            var specularMotionInput = CreateTexture(renderGraph, width, height, GraphicsFormat.R16G16B16A16_SFloat,
                "_RayReconstructionSpecularMotionInput", Color.clear);

            using (var builder = renderGraph.AddRasterRenderPass<DrawPassData>("Ray Reconstruction Guides", out var passData, profilingSampler))
            {
                builder.SetRenderAttachment(guides.DiffuseAlbedo, 0);
                builder.SetRenderAttachment(guides.SpecularAlbedo, 1);
                builder.SetRenderAttachment(specularMotionInput, 2);
                builder.SetRenderAttachmentDepth(resourceData.activeDepthTexture, AccessFlags.Read);

                var drawingSettings = UniversalRenderingUtility.CreateDrawingSettings(_shaderTags, frameData, cameraData.defaultOpaqueSortFlags);
                drawingSettings.overrideShader = _shader;
                drawingSettings.overrideShaderPassIndex = 0;
                drawingSettings.perObjectData = PerObjectData.None;
                var filteringSettings = new FilteringSettings(RenderQueueRange.opaque);
                passData.RendererList = renderGraph.CreateRendererList(new RendererListParams(renderingData.cullResults, drawingSettings, filteringSettings));
                builder.UseRendererList(passData.RendererList);

                passData.Normals = resourceData.cameraNormalsTexture;
                passData.ForwardGBuffer = forwardGBuffer;
                passData.Motion = resourceData.motionVectorColor;
                passData.SpecularHit = guides.SpecularHit;
                builder.UseTexture(passData.Normals);
                builder.UseTexture(passData.ForwardGBuffer);
                builder.UseTexture(passData.Motion);
                if (passData.SpecularHit.IsValid())
                    builder.UseTexture(passData.SpecularHit);
                builder.AllowPassCulling(false);
                builder.AllowGlobalStateModification(true);

                builder.SetRenderFunc(static (DrawPassData data, RasterGraphContext context) =>
                {
                    var cmd = context.cmd;
                    cmd.SetGlobalTexture(Normals, data.Normals);
                    cmd.SetGlobalTexture(ForwardGBuffer, data.ForwardGBuffer);
                    cmd.SetGlobalTexture(Motion, data.Motion);
                    bool hasHit = data.SpecularHit.IsValid();
                    cmd.SetGlobalInteger(HasSpecularHit, hasHit ? 1 : 0);
                    if (hasHit)
                        cmd.SetGlobalTexture(SpecularHit, data.SpecularHit);
                    cmd.DrawRendererList(data.RendererList);
                });
            }

            guides.NormalRoughness = CreateTexture(renderGraph, width, height, GraphicsFormat.R16G16B16A16_SFloat, "_RayReconstructionNormalRoughness", null);
            guides.Depth = CreateTexture(renderGraph, width, height, GraphicsFormat.R32_SFloat, "_RayReconstructionDepth", null);
            guides.MotionVectors = CreateTexture(renderGraph, width, height, GraphicsFormat.R16G16_SFloat, "_RayReconstructionMotionVectors", null);
            guides.SpecularMotionVectors = CreateTexture(renderGraph, width, height, GraphicsFormat.R16G16_SFloat,
                "_RayReconstructionSpecularMotionVectors", null);

            using (var builder = renderGraph.AddComputePass<GuidesPassData>("Ray Reconstruction Guide Conversion", out var passData, profilingSampler))
            {
                passData.Shader = _computeShader;
                passData.Kernel = _kernel;
                passData.Depth = renderGraph.ImportTexture(_rendererData.DepthPyramidRT);
                passData.Normals = resourceData.cameraNormalsTexture;
                passData.ForwardGBuffer = forwardGBuffer;
                passData.Motion = resourceData.motionVectorColor;
                passData.SpecularMotionInput = specularMotionInput;
                passData.DepthOutput = guides.Depth;
                passData.NormalRoughness = guides.NormalRoughness;
                passData.MotionVectors = guides.MotionVectors;
                passData.SpecularMotionVectors = guides.SpecularMotionVectors;
                passData.Width = width;
                passData.Height = height;
                builder.UseTexture(passData.Depth);
                builder.UseTexture(passData.Normals);
                builder.UseTexture(passData.ForwardGBuffer);
                builder.UseTexture(passData.Motion);
                builder.UseTexture(passData.SpecularMotionInput);
                builder.UseTexture(passData.DepthOutput, AccessFlags.WriteAll);
                builder.UseTexture(passData.NormalRoughness, AccessFlags.WriteAll);
                builder.UseTexture(passData.MotionVectors, AccessFlags.WriteAll);
                builder.UseTexture(passData.SpecularMotionVectors, AccessFlags.WriteAll);
                builder.AllowPassCulling(false);

                builder.SetRenderFunc(static (GuidesPassData data, ComputeGraphContext context) =>
                {
                    var cmd = context.cmd;
                    int kernel = data.Kernel;
                    cmd.SetComputeTextureParam(data.Shader, kernel, Depth, data.Depth);
                    cmd.SetComputeTextureParam(data.Shader, kernel, Normals, data.Normals);
                    cmd.SetComputeTextureParam(data.Shader, kernel, ForwardGBuffer, data.ForwardGBuffer);
                    cmd.SetComputeTextureParam(data.Shader, kernel, Motion, data.Motion);
                    cmd.SetComputeTextureParam(data.Shader, kernel, SpecularMotionInput, data.SpecularMotionInput);
                    cmd.SetComputeTextureParam(data.Shader, kernel, DepthOutput, data.DepthOutput);
                    cmd.SetComputeTextureParam(data.Shader, kernel, NormalRoughness, data.NormalRoughness);
                    cmd.SetComputeTextureParam(data.Shader, kernel, MotionVectors, data.MotionVectors);
                    cmd.SetComputeTextureParam(data.Shader, kernel, SpecularMotionVectors, data.SpecularMotionVectors);
                    cmd.SetComputeIntParams(data.Shader, Size, data.Width, data.Height);
                    cmd.DispatchCompute(data.Shader, kernel, (data.Width + 7) / 8, (data.Height + 7) / 8, 1);
                });
            }
        }

        private static TextureHandle CreateTexture(RenderGraph renderGraph, int width, int height, GraphicsFormat format, string name, Color? clear)
        {
            return renderGraph.CreateTexture(new TextureDesc(width, height)
            {
                colorFormat = format,
                enableRandomWrite = !clear.HasValue,
                clearBuffer = clear.HasValue,
                clearColor = clear ?? Color.clear,
                name = name
            });
        }
    }

    /// <summary>
    /// Runs the Ray Reconstruction upscaler on renderers without URP post-processing, where URP never calls it.
    /// </summary>
    public class RayReconstructionPass : ScriptableRenderPass
    {
        public RayReconstructionPass()
        {
            renderPassEvent = IllusionRenderPassEvent.RayReconstructionPass;
        }

        public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
        {
            if (RayReconstructionUpscaler.IsActive(frameData) && frameData.Contains<RayReconstructionGuides>())
                UniversalRenderingUtility.RecordTemporalUpscalerInPlace(renderGraph, frameData);
        }
    }
}
