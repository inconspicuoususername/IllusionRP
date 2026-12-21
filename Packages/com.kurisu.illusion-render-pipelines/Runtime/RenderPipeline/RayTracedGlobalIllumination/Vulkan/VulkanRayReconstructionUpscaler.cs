// DLSS Ray Reconstruction as a URP upscaler on Vulkan: it takes TAA's place, and denoises ray traced GI together with the rest
// of the frame while it upscales.
using System;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using VulkanRT.Dlss;
#if UNITY_EDITOR
using UnityEditor;
#endif

namespace Illusion.Rendering.RayTracedGlobalIllumination.Vulkan
{
#if UNITY_EDITOR
    [InitializeOnLoad]
#endif
    internal static class RegisterRayReconstructionUpscaler
    {
        static RegisterRayReconstructionUpscaler() => Register();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Register() => UpscalerRegistry.Register<VulkanRayReconstructionUpscaler, RayReconstructionOptions>(
            RayReconstructionUpscaler.Id, RayReconstructionUpscaler.Name);
    }

    public sealed class VulkanRayReconstructionUpscaler : AbstractUpscaler
    {
        private class PassData
        {
            internal Context Context;
            internal RayReconstructionFrame Frame;
            internal TextureHandle Color;
            internal TextureHandle Output;
            internal TextureHandle MotionVectors;
            internal TextureHandle Depth;
            internal TextureHandle DiffuseAlbedo;
            internal TextureHandle SpecularAlbedo;
            internal TextureHandle NormalRoughness;
            internal TextureHandle SpecularMotionVectors;
        }

        private readonly ProfilingSampler _sampler = new("DLSS Ray Reconstruction");

        private bool _reportedFailure;

        public override string upscalerId => RayReconstructionUpscaler.Id;

        public override string name => RayReconstructionUpscaler.Name;

        public override bool isSupportedOnDevice => RayReconstruction.IsAvailable;

        public override bool isTemporal => true;

        public override bool supportsSharpening => false;

        public override bool hasQualityMode => true;

        public override IUpscalerContext CreateContext(UpscalerOptions options, Vector2Int displayResolution) =>
            RayReconstruction.IsAvailable ? new Context(options as RayReconstructionOptions, displayResolution) : null;

        // The Halton sequence NVIDIA recommends, with more phases the more the frame is upscaled.
        public override void CalculateJitter(int frameIndex, float upscaleRatio, out Vector2 jitter, out bool allowScaling)
        {
            allowScaling = false;
            if (!RayReconstructionUpscaler.IsEnabled)
            {
                jitter = Vector2.zero;
                return;
            }
            int phases = Mathf.FloorToInt(8.0f * upscaleRatio * upscaleRatio + 0.5f);
            int index = frameIndex % Mathf.Max(phases, 1) + 1;
            jitter = new Vector2(HaltonSequence.Get(index, 2) - 0.5f, HaltonSequence.Get(index, 3) - 0.5f);
        }

        public override float CalculateMipBias(Vector2Int preUpscaleResolution, Vector2Int postUpscaleResolution)
        {
            if (!RayReconstructionUpscaler.IsEnabled)
                return 0.0f;
            float x = Mathf.Log((float)preUpscaleResolution.x / postUpscaleResolution.x, 2.0f);
            float y = Mathf.Log((float)preUpscaleResolution.y / postUpscaleResolution.y, 2.0f);
            return Mathf.Min(x, y) - 1.0f;
        }

        public override UpscalerResolutionInfo GetResolutionInfo(Vector2Int displayResolution, UpscalerOptions options)
        {
            var quality = (options as RayReconstructionOptions)?.quality ?? RayReconstructionQualityMode.DLAA;
            // Switched off, nothing upscales, so the frame renders at the display resolution.
            if (!RayReconstructionUpscaler.IsEnabled)
                quality = RayReconstructionQualityMode.DLAA;
            float scale = quality switch
            {
                RayReconstructionQualityMode.Quality => 2.0f / 3.0f,
                RayReconstructionQualityMode.Balanced => 0.58f,
                RayReconstructionQualityMode.Performance => 0.5f,
                RayReconstructionQualityMode.UltraPerformance => 1.0f / 3.0f,
                _ => 1.0f
            };
            return UpscalerResolutionInfo.Fixed(new Vector2Int(
                Mathf.Max(1, Mathf.RoundToInt(displayResolution.x * scale)), Mathf.Max(1, Mathf.RoundToInt(displayResolution.y * scale))));
        }

        public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
        {
            var io = frameData.Get<UpscalingIO>();
            if (io.context is not Context context)
                return;
            // A history from before it was switched off would smear into the first frames.
            if (!RayReconstructionUpscaler.IsEnabled)
            {
                context.SkippedFrame = true;
                return;
            }
            if (!frameData.Contains<RayReconstructionGuides>())
                return;
            var guides = frameData.Get<RayReconstructionGuides>();
            if (!guides.IsValid)
                return;
            if (context.RayReconstruction.Failed)
            {
                if (!_reportedFailure)
                {
                    _reportedFailure = true;
                    IllusionLog.Error("DLSS Ray Reconstruction failed on Vulkan, see Logs/VulkanRT.log.");
                }
                return;
            }

            var desc = io.cameraColor.GetDescriptor(renderGraph);
            desc.sizeMode = TextureSizeMode.Explicit;
            desc.width = io.postUpscaleResolution.x;
            desc.height = io.postUpscaleResolution.y;
            desc.useDynamicScale = false;
            desc.useDynamicScaleExplicit = false;
            desc.format = GraphicsFormat.R16G16B16A16_SFloat;
            desc.msaaSamples = MSAASamples.None;
            desc.enableRandomWrite = true;
            desc.clearBuffer = false;
            desc.name = "_RayReconstructionOutput";
            var output = renderGraph.CreateTexture(desc);

            var options = io.options as RayReconstructionOptions;
            using (var builder = renderGraph.AddUnsafePass<PassData>("DLSS Ray Reconstruction", out var passData, _sampler))
            {
                passData.Context = context;
                passData.Frame = new RayReconstructionFrame
                {
                    renderWidth = (ushort)io.preUpscaleResolution.x,
                    renderHeight = (ushort)io.preUpscaleResolution.y,
                    outputWidth = (ushort)io.postUpscaleResolution.x,
                    outputHeight = (ushort)io.postUpscaleResolution.y,
                    quality = (options?.quality ?? RayReconstructionQualityMode.DLAA) switch
                    {
                        RayReconstructionQualityMode.Quality => RayReconstructionQuality.Quality,
                        RayReconstructionQualityMode.Balanced => RayReconstructionQuality.Balanced,
                        RayReconstructionQualityMode.Performance => RayReconstructionQuality.Performance,
                        RayReconstructionQualityMode.UltraPerformance => RayReconstructionQuality.UltraPerformance,
                        _ => RayReconstructionQuality.DLAA
                    },
                    featureFlags = RayReconstructionFlags.HDR | RayReconstructionFlags.MotionVectorsLowRes | RayReconstructionFlags.AutoExposure
                        | (io.invertedDepth ? RayReconstructionFlags.DepthInverted : RayReconstructionFlags.None),
                    preset = options?.preset ?? 0u,
                    jitter = io.subpixelJitter,
                    // The guides hold motion vectors in render pixels.
                    motionVectorScale = Vector2.one,
                    worldToView = io.viewMatrices[0],
                    viewToClip = io.projectionMatrices[0],
                    Reset = io.resetHistory || context.SkippedFrame,
                    SpecularMotion = true
                };
                passData.Color = io.cameraColor;
                passData.Output = output;
                passData.MotionVectors = guides.MotionVectors;
                passData.Depth = guides.Depth;
                passData.DiffuseAlbedo = guides.DiffuseAlbedo;
                passData.SpecularAlbedo = guides.SpecularAlbedo;
                passData.NormalRoughness = guides.NormalRoughness;
                passData.SpecularMotionVectors = guides.SpecularMotionVectors;
                builder.UseTexture(passData.Color);
                builder.UseTexture(passData.MotionVectors);
                builder.UseTexture(passData.Depth);
                builder.UseTexture(passData.DiffuseAlbedo);
                builder.UseTexture(passData.SpecularAlbedo);
                builder.UseTexture(passData.NormalRoughness);
                builder.UseTexture(passData.SpecularMotionVectors);
                builder.UseTexture(passData.Output, AccessFlags.WriteAll);
                builder.AllowPassCulling(false);
                builder.AllowGlobalStateModification(true);
                builder.SetRenderFunc(static (PassData data, UnsafeGraphContext graphContext) =>
                {
                    var frame = data.Frame;
                    var context = data.Context;
                    context.Set(ref frame, RayReconstructionTexture.Color, data.Color);
                    context.Set(ref frame, RayReconstructionTexture.Output, data.Output);
                    context.Set(ref frame, RayReconstructionTexture.MotionVectors, data.MotionVectors);
                    context.Set(ref frame, RayReconstructionTexture.Depth, data.Depth);
                    context.Set(ref frame, RayReconstructionTexture.DiffuseAlbedo, data.DiffuseAlbedo);
                    context.Set(ref frame, RayReconstructionTexture.SpecularAlbedo, data.SpecularAlbedo);
                    context.Set(ref frame, RayReconstructionTexture.NormalRoughness, data.NormalRoughness);
                    context.Set(ref frame, RayReconstructionTexture.SpecularMotionOrHitDistance, data.SpecularMotionVectors);
                    context.RayReconstruction.Evaluate(CommandBufferHelpers.GetNativeCommandBuffer(graphContext.cmd), frame);
                });
            }

            context.SkippedFrame = false;
            io.cameraColor = output;
        }

        private sealed class Context : IUpscalerContext
        {
            private readonly RenderTexture[] _sources = new RenderTexture[8];
            private readonly Vector2Int[] _sizes = new Vector2Int[8];
            private readonly IntPtr[] _natives = new IntPtr[8];
            private readonly RayReconstructionQualityMode _quality;
            private readonly uint _preset;

            public readonly RayReconstruction RayReconstruction = new();

            public bool SkippedFrame;

            public Context(RayReconstructionOptions options, Vector2Int displayResolution)
            {
                createdForDisplayResolution = displayResolution;
                _quality = options?.quality ?? RayReconstructionQualityMode.DLAA;
                _preset = options?.preset ?? 0u;
            }

            public Vector2Int createdForDisplayResolution { get; }

            public int lastUsedFrame { get; set; }

            public bool IsValidForOptions(UpscalerOptions options) =>
                options is RayReconstructionOptions typed && typed.quality == _quality && typed.preset == _preset;

            // The plugin keeps a released feature alive until the GPU is done with it.
            public void Cleanup(CommandBuffer cmd) => RayReconstruction.Dispose();

            // GetNativeTexturePtr waits for the render thread, so it only runs when the texture behind a slot changes.
            public void Set(ref RayReconstructionFrame frame, RayReconstructionTexture slot, TextureHandle handle)
            {
                int i = (int)slot;
                RTHandle rtHandle = handle;
                var texture = rtHandle.rt;
                var size = new Vector2Int(texture.width, texture.height);
                if (_sources[i] != texture || _sizes[i] != size || _natives[i] == IntPtr.Zero)
                {
                    _sources[i] = texture;
                    _sizes[i] = size;
                    _natives[i] = texture.GetNativeTexturePtr();
                }
                frame.SetTexture(slot, _natives[i]);
            }
        }
    }
}
