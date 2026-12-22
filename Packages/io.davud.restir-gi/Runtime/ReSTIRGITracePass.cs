// Runs ReSTIR GI's programs (initial samples, temporal reuse, spatial reuse and shading) and publishes the indirect diffuse
// the lit shaders read. With a hit debug view on, it traces the hit debug program instead and the indirect diffuse is black.
using System;
using System.Runtime.InteropServices;
using Illusion.Rendering;
using Illusion.Rendering.PathTracing;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace ReSTIRGI
{
    // Matches ReSTIRGIConstants in Shaders/Common.hlsl.
    [StructLayout(LayoutKind.Sequential)]
    internal struct ReSTIRGIConstants
    {
        public const int Stride = 208;

        // From pixel coordinates and device depth to a camera-relative world position.
        public Matrix4x4 TexelToWorld;
        public Vector4 CameraPosition;
        public float FarDepth;
        public float RayBias;
        public uint DebugView;
        public uint Frame;
        public uint LightCount;
        public uint MaxBounces;
        public uint AccumulatedFrames;
        public uint Accumulate;
        // xyz: the camera's forward axis; w: the denoising range.
        public Vector4 CameraForwardRange;
        public uint Denoise;
        public uint TemporalReuse;
        public uint SpatialSamples;
        public float SpatialRadius;
        public uint HistoryLength;
        public uint MisWeights;
        public uint Permutation;
        public uint HistoryValid;
        public uint Width, Height;
        public uint DynamicLightCount;
        public uint PreviousDynamicLightCount;
        public uint ChangedLightCount;
        public uint InvalidationCount;
        public float ChangeSensitivity;
        public uint ChangeHandling;
        public uint LightSampleCount;
        public uint LightCandidates;
        public uint DisocclusionBoost;
        public uint Padding0;
    }

    internal sealed class ReSTIRGITracePass : ScriptableRenderPass, IDisposable
    {
        private const float RayBias = 0.001f;
        // NRD's own default (RELAX) caps this further.
        private const int MaxDenoiserFrames = 64;

        private readonly IllusionRendererData _rendererData;
        private readonly ReSTIRGILighting _lighting;
        private readonly PathTracingInlineDispatcher _sample = new();
        private readonly PathTracingInlineDispatcher _temporal = new();
        private readonly PathTracingInlineDispatcher _spatial = new();
        private readonly PathTracingInlineDispatcher _hitDebug = new();
        private readonly PathTracingInlineDispatcher _lightTrace = new();
        // Light-traced samples, three entries each (Shaders/LightSamples.hlsl).
        private GraphicsBuffer _lightSamples;
        private readonly GraphicsBuffer _constants = new(GraphicsBuffer.Target.Structured, 1, ReSTIRGIConstants.Stride) { name = "ReSTIRGIConstants" };
        private readonly ReSTIRGIConstants[] _constantsUpload = new ReSTIRGIConstants[1];
        private readonly ComputeShader _composite = Resources.Load<ComputeShader>("ReSTIRGIComposite");
        private string _failure;

        // The debug view's image this frame, for ReSTIRGIDebugPass.
        public TextureHandle DebugOutput { get; private set; }

        private sealed class PassData
        {
            internal PathTracingWorld World;
            internal ReSTIRGILights Lights;
            internal PathTracingInlineDispatcher Sample;
            internal PathTracingInlineDispatcher Temporal;
            internal PathTracingInlineDispatcher Spatial;
            internal PathTracingInlineDispatcher HitDebug;
            internal PathTracingInlineDispatcher LightTrace;
            internal GraphicsBuffer LightSamples;
            internal int LightSampleCount;
            internal bool HitView;
            internal bool Denoise;
            internal GraphicsBuffer Constants;
            internal ReSTIRGIConstants[] ConstantsUpload;
            internal TextureHandle Depth;
            internal TextureHandle Normals;
            internal TextureHandle Motion;
            internal TextureHandle Exposure;
            internal TextureHandle Radiance;
            internal TextureHandle Accumulation;
            internal TextureHandle Output;
            internal TextureHandle DebugOutput;
            internal TextureHandle InitialA;
            internal TextureHandle InitialB;
            internal TextureHandle InitialC;
            internal TextureHandle TemporalA;
            internal TextureHandle TemporalB;
            internal TextureHandle TemporalC;
            internal TextureHandle Surface;
            internal TextureHandle PreviousA;
            internal TextureHandle PreviousB;
            internal TextureHandle PreviousC;
            internal TextureHandle PreviousSurface;
            internal TextureHandle Change;
            internal TextureHandle ViewZ;
            internal TextureHandle NormalRoughness;
            internal TextureHandle MotionVectors;
            internal TextureHandle DenoiserInput;
            internal TextureHandle Confidence;
            internal int Frame;
            internal int Width;
            internal int Height;
        }

        private sealed class CompositePassData
        {
            internal ComputeShader Shader;
            internal TextureHandle Denoised;
            internal TextureHandle Exposure;
            internal TextureHandle Output;
            internal int Width;
            internal int Height;
        }

        private sealed class CopyPassData
        {
            internal TextureHandle Source;
            internal TextureHandle Destination;
        }

        public ReSTIRGITracePass(IllusionRendererData rendererData, ReSTIRGILighting lighting)
        {
            _rendererData = rendererData;
            _lighting = lighting;
            renderPassEvent = IllusionRenderPassEvent.ScreenSpaceGlobalIlluminationPass;
            profilingSampler = new ProfilingSampler("ReSTIR GI Trace");
            ConfigureInput(ScriptableRenderPassInput.Depth | ScriptableRenderPassInput.Normal | ScriptableRenderPassInput.Motion);
        }

        public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
        {
            DebugOutput = TextureHandle.nullHandle;
            var cameraData = frameData.Get<UniversalCameraData>();
            var resourceData = frameData.Get<UniversalResourceData>();
            var camera = cameraData.camera;
            var settings = VolumeManager.instance.stack.GetComponent<ReSTIRGISettings>();
            bool debug = settings.debugView.value != ReSTIRGIDebugView.None;
            bool hitView = IsHitView(settings.debugView.value);
            if (_rendererData.DepthPyramidRT == null || !resourceData.cameraNormalsTexture.IsValid() || !Prepare(camera, hitView, out var world))
            {
                _rendererData.SampleRayTracedIndirectDiffuse = false;
                return;
            }

            int width = cameraData.cameraTargetDescriptor.width;
            int height = cameraData.cameraTargetDescriptor.height;
            var lights = _lighting.Lights;
            lights.Collect();
            var state = _lighting.GetCamera(camera);
            state.EnsureTargets(width, height);
            bool accumulate = settings.accumulate.value && !hitView;
            int lightSamples = lights.DynamicCount > 0 ? settings.lightTracedRays.value : 0;
            EnsureLightSamples(lights.DynamicCount * lightSamples);
            bool denoise = !hitView && !accumulate && settings.denoiser.value != ReSTIRGIDenoiser.None && _lighting.Denoiser is { IsAvailable: true } && _composite;
            state.EnsureDenoiserTargets(denoise);
            state.EnsureCaptureTargets(ReSTIRGILighting.Capture);
            int accumulated = state.Accumulate(accumulate,
                HashCode.Combine(camera.worldToCameraMatrix, camera.nonJitteredProjectionMatrix, width, height), lights.Hash,
                HashCode.Combine(settings.bounces.value, settings.temporalReuse.value, settings.historyLength.value, settings.spatialSamples.value,
                    settings.spatialRadius.value, settings.misWeights.value, settings.permutationSampling.value,
                    HashCode.Combine(settings.lightTracedRays.value, settings.lightCandidates.value, settings.changeHandling.value,
                        settings.disocclusionBoost.value)), world.Scene.TransformsChanged);
            // The hit views skip the pipeline, so the history goes stale. More light changes than fit in the list
            // could be anywhere.
            if (hitView || lights.ChangedOverflow)
                state.HistoryValid = false;
            Vector3 forward = camera.transform.forward;
            _constantsUpload[0] = new ReSTIRGIConstants
            {
                TexelToWorld = TexelToWorld(cameraData.GetViewMatrix(), cameraData.GetProjectionMatrix(), width, height),
                CameraPosition = camera.transform.position,
                FarDepth = SystemInfo.usesReversedZBuffer ? 0.0f : 1.0f,
                RayBias = _rendererData.ScaleWorldDistance(RayBias),
                DebugView = (uint)settings.debugView.value,
                Frame = (uint)PathTracingFrame.Index,
                LightCount = (uint)lights.Count,
                MaxBounces = (uint)settings.bounces.value,
                AccumulatedFrames = (uint)accumulated,
                Accumulate = accumulate ? 1u : 0u,
                CameraForwardRange = new Vector4(forward.x, forward.y, forward.z, camera.farClipPlane),
                Denoise = denoise ? 1u : 0u,
                TemporalReuse = settings.temporalReuse.value ? 1u : 0u,
                SpatialSamples = (uint)settings.spatialSamples.value,
                SpatialRadius = settings.spatialRadius.value,
                HistoryLength = (uint)settings.historyLength.value,
                MisWeights = (uint)settings.misWeights.value,
                Permutation = settings.permutationSampling.value ? 1u : 0u,
                HistoryValid = state.HistoryValid ? 1u : 0u,
                Width = (uint)width,
                Height = (uint)height,
                DynamicLightCount = (uint)lights.DynamicCount,
                PreviousDynamicLightCount = (uint)lights.PreviousDynamicCount,
                ChangedLightCount = (uint)lights.ChangedCount,
                InvalidationCount = (uint)lights.InvalidationCount,
                ChangeSensitivity = settings.changeSensitivity.value,
                ChangeHandling = settings.changeHandling.value ? 1u : 0u,
                LightSampleCount = (uint)lightSamples,
                LightCandidates = (uint)settings.lightCandidates.value,
                DisocclusionBoost = (uint)settings.disocclusionBoost.value
            };
            bool screenMotion = resourceData.motionVectorColor.IsValid();
            var exposure = renderGraph.ImportTexture(_rendererData.GetExposureTexture());
            var output = renderGraph.ImportTexture(state.Output);
            var indirectDiffuse = output;

            using (var builder = renderGraph.AddUnsafePass<PassData>("ReSTIR GI Trace", out var passData, profilingSampler))
            {
                passData.World = world;
                passData.Lights = lights;
                passData.Sample = _sample;
                passData.Temporal = _temporal;
                passData.Spatial = _spatial;
                passData.HitDebug = _hitDebug;
                passData.LightTrace = _lightTrace;
                passData.LightSamples = _lightSamples;
                passData.LightSampleCount = lightSamples;
                passData.HitView = hitView;
                passData.Denoise = denoise;
                passData.Constants = _constants;
                passData.ConstantsUpload = _constantsUpload;
                passData.Depth = renderGraph.ImportTexture(_rendererData.DepthPyramidRT);
                passData.Normals = resourceData.cameraNormalsTexture;
                passData.Motion = screenMotion ? resourceData.motionVectorColor : renderGraph.ImportTexture(_rendererData.GetBlackTextureRT());
                passData.Exposure = exposure;
                passData.Radiance = renderGraph.ImportTexture(state.Radiance);
                passData.Accumulation = renderGraph.ImportTexture(state.Accumulation);
                passData.Output = output;
                passData.Frame = PathTracingFrame.Index;
                passData.Width = width;
                passData.Height = height;
                builder.UseTexture(passData.Depth);
                builder.UseTexture(passData.Normals);
                builder.UseTexture(passData.Motion);
                builder.UseTexture(passData.Exposure);
                builder.UseTexture(passData.Radiance, AccessFlags.Write);
                builder.UseTexture(passData.Accumulation, AccessFlags.ReadWrite);
                builder.UseTexture(passData.Output, AccessFlags.Write);
                if (!hitView)
                {
                    passData.InitialA = renderGraph.ImportTexture(state.InitialA);
                    passData.InitialB = renderGraph.ImportTexture(state.InitialB);
                    passData.InitialC = renderGraph.ImportTexture(state.InitialC);
                    passData.TemporalA = renderGraph.ImportTexture(state.TemporalA);
                    passData.TemporalB = renderGraph.ImportTexture(state.TemporalB);
                    passData.TemporalC = renderGraph.ImportTexture(state.TemporalC);
                    passData.Surface = renderGraph.ImportTexture(state.Surface);
                    passData.PreviousA = renderGraph.ImportTexture(state.PreviousA);
                    passData.PreviousB = renderGraph.ImportTexture(state.PreviousB);
                    passData.PreviousC = renderGraph.ImportTexture(state.PreviousC);
                    passData.PreviousSurface = renderGraph.ImportTexture(state.PreviousSurface);
                    passData.Change = renderGraph.ImportTexture(state.Change);
                    builder.UseTexture(passData.InitialA, AccessFlags.ReadWrite);
                    builder.UseTexture(passData.InitialB, AccessFlags.ReadWrite);
                    builder.UseTexture(passData.InitialC, AccessFlags.ReadWrite);
                    builder.UseTexture(passData.TemporalA, AccessFlags.ReadWrite);
                    builder.UseTexture(passData.TemporalB, AccessFlags.ReadWrite);
                    builder.UseTexture(passData.TemporalC, AccessFlags.ReadWrite);
                    builder.UseTexture(passData.Surface, AccessFlags.ReadWrite);
                    builder.UseTexture(passData.Change, AccessFlags.ReadWrite);
                    builder.UseTexture(passData.PreviousA);
                    builder.UseTexture(passData.PreviousB);
                    builder.UseTexture(passData.PreviousC);
                    builder.UseTexture(passData.PreviousSurface);
                }
                if (denoise)
                {
                    passData.ViewZ = renderGraph.ImportTexture(state.ViewZ);
                    passData.NormalRoughness = renderGraph.ImportTexture(state.NormalRoughness);
                    passData.MotionVectors = renderGraph.ImportTexture(state.MotionVectors);
                    passData.DenoiserInput = renderGraph.ImportTexture(state.DenoiserInput);
                    passData.Confidence = renderGraph.ImportTexture(state.Confidence);
                    builder.UseTexture(passData.ViewZ, AccessFlags.Write);
                    builder.UseTexture(passData.NormalRoughness, AccessFlags.Write);
                    builder.UseTexture(passData.MotionVectors, AccessFlags.Write);
                    builder.UseTexture(passData.DenoiserInput, AccessFlags.Write);
                    builder.UseTexture(passData.Confidence, AccessFlags.Write);
                }
                if (debug)
                {
                    passData.DebugOutput = DebugOutput = renderGraph.CreateTexture(new TextureDesc(width, height)
                    {
                        colorFormat = GraphicsFormat.R16G16B16A16_SFloat,
                        enableRandomWrite = true,
                        name = "_ReSTIRGIDebugOutput"
                    });
                    builder.UseTexture(passData.DebugOutput, AccessFlags.Write);
                    if (hitView)
                        indirectDiffuse = renderGraph.ImportTexture(_rendererData.GetBlackTextureRT());
                }
                builder.AllowPassCulling(false);
                builder.AllowGlobalStateModification(true);
                builder.SetRenderFunc(static (PassData data, UnsafeGraphContext context) => Trace(CommandBufferHelpers.GetNativeCommandBuffer(context.cmd), data));
            }
            if (!hitView)
            {
                state.HistoryValid = true;
                state.SwapHistory();
            }

            if (denoise)
            {
                _lighting.Denoiser.Record(renderGraph, camera, new RayTracedGIDenoiserInputs
                {
                    ViewZ = state.ViewZ,
                    NormalRoughness = state.NormalRoughness,
                    MotionVectors = state.MotionVectors,
                    ScreenMotion = screenMotion,
                    Diffuse = state.DenoiserInput,
                    Output = state.Denoised,
                    WorldToView = camera.worldToCameraMatrix,
                    ViewToClip = GL.GetGPUProjectionMatrix(camera.nonJitteredProjectionMatrix, SystemInfo.graphicsUVStartsAtTop),
                    Jitter = TexelJitter(cameraData.GetProjectionMatrix(), camera.nonJitteredProjectionMatrix, new Vector2(width, height)),
                    Width = width,
                    Height = height,
                    DenoisingRange = camera.farClipPlane,
                    Denoiser = RayTracedGIDenoiser.Relax,
                    FrameIndex = (uint)PathTracingFrame.Index,
                    MaxAccumulatedFrames = MaxDenoiserFrames,
                    Confidence = state.Confidence,
                    DisableAntiFirefly = !settings.antiFirefly.value
                }, state.DenoiserHistoryInvalid);
                state.DenoiserHistoryInvalid = false;
                RecordComposite(renderGraph, renderGraph.ImportTexture(state.Denoised), exposure, output, width, height);
            }
            if (state.CaptureDebug != null && debug)
                RecordCopy(renderGraph, DebugOutput, renderGraph.ImportTexture(state.CaptureDebug));
            PublishIndirectDiffuse(renderGraph, indirectDiffuse);
        }

        private static void Trace(CommandBuffer cmd, PassData data)
        {
            data.World.Build(cmd, data.Frame);
            data.World.CopyDeformedVertices(cmd);
            data.Lights.Upload(cmd);
            cmd.SetBufferData(data.Constants, data.ConstantsUpload);
            if (data.HitView)
            {
                var hit = BindCommon(cmd, data, data.HitDebug);
                hit.SetTexture(cmd, ShaderIDs._ReSTIRGIDebugOutput, data.DebugOutput);
                data.HitDebug.Dispatch(cmd, data.Width, data.Height);
                return;
            }

            if (data.LightSampleCount > 0)
            {
                var lightTrace = BindCommon(cmd, data, data.LightTrace);
                lightTrace.SetBuffer(cmd, ShaderIDs._ReSTIRGILightSamples, data.LightSamples);
                // The generator adds this texture to keep the material samplers bound when a program reads no 2D texture.
                lightTrace.SetTexture(cmd, ShaderIDs._PathTracingInlineSamplerProbe, Texture2D.blackTexture);
                data.LightTrace.Dispatch(cmd, data.LightSampleCount, data.Lights.DynamicCount);
            }

            var sample = BindCommon(cmd, data, data.Sample);
            sample.SetBuffer(cmd, ShaderIDs._ReSTIRGILightSamples, data.LightSamples);
            sample.SetTexture(cmd, ShaderIDs._ReSTIRGIPreviousSurface, data.PreviousSurface);
            sample.SetTexture(cmd, ShaderIDs._ReSTIRGIMotion, data.Motion);
            sample.SetTexture(cmd, ShaderIDs._ReSTIRGIInitialA, data.InitialA);
            sample.SetTexture(cmd, ShaderIDs._ReSTIRGIInitialB, data.InitialB);
            sample.SetTexture(cmd, ShaderIDs._ReSTIRGIInitialC, data.InitialC);
            sample.SetTexture(cmd, ShaderIDs._ReSTIRGISurface, data.Surface);
            data.Sample.Dispatch(cmd, data.Width, data.Height);

            var temporal = BindCommon(cmd, data, data.Temporal);
            temporal.SetTexture(cmd, ShaderIDs._ReSTIRGIInitialA, data.InitialA);
            temporal.SetTexture(cmd, ShaderIDs._ReSTIRGIInitialB, data.InitialB);
            temporal.SetTexture(cmd, ShaderIDs._ReSTIRGIInitialC, data.InitialC);
            temporal.SetTexture(cmd, ShaderIDs._ReSTIRGISurface, data.Surface);
            temporal.SetTexture(cmd, ShaderIDs._ReSTIRGIPreviousA, data.PreviousA);
            temporal.SetTexture(cmd, ShaderIDs._ReSTIRGIPreviousB, data.PreviousB);
            temporal.SetTexture(cmd, ShaderIDs._ReSTIRGIPreviousC, data.PreviousC);
            temporal.SetTexture(cmd, ShaderIDs._ReSTIRGIPreviousSurface, data.PreviousSurface);
            temporal.SetTexture(cmd, ShaderIDs._ReSTIRGIMotion, data.Motion);
            temporal.SetTexture(cmd, ShaderIDs._ReSTIRGITemporalA, data.TemporalA);
            temporal.SetTexture(cmd, ShaderIDs._ReSTIRGITemporalB, data.TemporalB);
            temporal.SetTexture(cmd, ShaderIDs._ReSTIRGITemporalC, data.TemporalC);
            temporal.SetTexture(cmd, ShaderIDs._ReSTIRGIChange, data.Change);
            data.Temporal.Dispatch(cmd, data.Width, data.Height);

            var spatial = BindCommon(cmd, data, data.Spatial);
            spatial.SetTexture(cmd, ShaderIDs._ReSTIRGITemporalA, data.TemporalA);
            spatial.SetTexture(cmd, ShaderIDs._ReSTIRGITemporalB, data.TemporalB);
            spatial.SetTexture(cmd, ShaderIDs._ReSTIRGISurface, data.Surface);
            spatial.SetTexture(cmd, ShaderIDs._ReSTIRGIRadiance, data.Radiance);
            spatial.SetTexture(cmd, ShaderIDs._ReSTIRGIAccumulation, data.Accumulation);
            spatial.SetTexture(cmd, ShaderIDs._ReSTIRGIOutput, data.Output);
            spatial.SetTexture(cmd, ShaderIDs._ReSTIRGIMotion, data.Motion);
            // Unused without a debug view or the denoiser, but every binding needs a texture.
            spatial.SetTexture(cmd, ShaderIDs._ReSTIRGIDebugOutput, data.DebugOutput.IsValid() ? data.DebugOutput : data.Accumulation);
            spatial.SetTexture(cmd, ShaderIDs._ReSTIRGIViewZ, data.Denoise ? data.ViewZ : data.Accumulation);
            spatial.SetTexture(cmd, ShaderIDs._ReSTIRGINormalRoughness, data.Denoise ? data.NormalRoughness : data.Accumulation);
            spatial.SetTexture(cmd, ShaderIDs._ReSTIRGIMotionVectors, data.Denoise ? data.MotionVectors : data.Accumulation);
            spatial.SetTexture(cmd, ShaderIDs._ReSTIRGIDenoiserInput, data.Denoise ? data.DenoiserInput : data.Accumulation);
            spatial.SetTexture(cmd, ShaderIDs._ReSTIRGIChange, data.Change);
            spatial.SetTexture(cmd, ShaderIDs._ReSTIRGIConfidence, data.Denoise ? data.Confidence : data.Change);
            data.Spatial.Dispatch(cmd, data.Width, data.Height);
        }

        // What every program reads: the scene, constants, depth, normals, lights and exposure.
        private static PathTracingShaderTarget BindCommon(CommandBuffer cmd, PassData data, PathTracingInlineDispatcher dispatch)
        {
            var target = dispatch.Target;
            data.World.BindInline(cmd, target);
            target.SetAccelerationStructure(cmd, ShaderIDs._ReSTIRGIScene, data.World.Scene.AccelerationStructure);
            target.SetBuffer(cmd, ShaderIDs._ReSTIRGIConstants, data.Constants);
            target.SetTexture(cmd, ShaderIDs._ReSTIRGIDepth, data.Depth);
            target.SetTexture(cmd, ShaderIDs._ReSTIRGINormals, data.Normals);
            target.SetBuffer(cmd, ShaderIDs._ReSTIRGILights, data.Lights.Buffer);
            target.SetBuffer(cmd, ShaderIDs._ReSTIRGIDynamicLights, data.Lights.DynamicBuffer);
            target.SetBuffer(cmd, ShaderIDs._ReSTIRGIPreviousDynamicLights, data.Lights.PreviousDynamicBuffer);
            target.SetBuffer(cmd, ShaderIDs._ReSTIRGIChangedLights, data.Lights.ChangedBuffer);
            target.SetBuffer(cmd, ShaderIDs._ReSTIRGIInvalidations, data.Lights.InvalidationBuffer);
            target.SetTexture(cmd, ShaderIDs._ReSTIRGICookies, data.Lights.Cookies);
            target.SetTexture(cmd, ShaderIDs._ReSTIRGIExposure, data.Exposure);
            return target;
        }

        private void RecordComposite(RenderGraph renderGraph, TextureHandle denoised, TextureHandle exposure, TextureHandle output, int width, int height)
        {
            using var builder = renderGraph.AddComputePass<CompositePassData>("ReSTIR GI Composite", out var passData, profilingSampler);
            passData.Shader = _composite;
            passData.Denoised = denoised;
            passData.Exposure = exposure;
            passData.Output = output;
            passData.Width = width;
            passData.Height = height;
            builder.UseTexture(denoised);
            builder.UseTexture(exposure);
            builder.UseTexture(output, AccessFlags.Write);
            builder.SetRenderFunc(static (CompositePassData data, ComputeGraphContext context) =>
            {
                context.cmd.SetComputeTextureParam(data.Shader, 0, ShaderIDs._ReSTIRGIDenoised, data.Denoised);
                context.cmd.SetComputeTextureParam(data.Shader, 0, ShaderIDs._ReSTIRGIExposure, data.Exposure);
                context.cmd.SetComputeTextureParam(data.Shader, 0, ShaderIDs._ReSTIRGIOutput, data.Output);
                context.cmd.SetComputeIntParams(data.Shader, ShaderIDs._ReSTIRGISize, data.Width, data.Height);
                context.cmd.DispatchCompute(data.Shader, 0, (data.Width + 7) / 8, (data.Height + 7) / 8, 1);
            });
        }

        private static void RecordCopy(RenderGraph renderGraph, TextureHandle source, TextureHandle destination)
        {
            using var builder = renderGraph.AddUnsafePass<CopyPassData>("ReSTIR GI Capture Debug", out var passData);
            passData.Source = source;
            passData.Destination = destination;
            builder.UseTexture(source);
            builder.UseTexture(destination, AccessFlags.WriteAll);
            builder.AllowPassCulling(false);
            builder.SetRenderFunc(static (CopyPassData data, UnsafeGraphContext context) =>
                CommandBufferHelpers.GetNativeCommandBuffer(context.cmd).Blit(data.Source, data.Destination));
        }

        // A pass of its own so that the lit shaders see the texture after everything that writes it.
        private static void PublishIndirectDiffuse(RenderGraph renderGraph, TextureHandle texture)
        {
            using var builder = renderGraph.AddUnsafePass<CopyPassData>("ReSTIR GI Publish", out var passData);
            passData.Source = texture;
            builder.UseTexture(texture);
            builder.AllowPassCulling(false);
            builder.AllowGlobalStateModification(true);
            builder.SetGlobalTextureAfterPass(texture, ShaderIDs._IndirectDiffuseTexture);
            builder.SetRenderFunc(static (CopyPassData data, UnsafeGraphContext context) => { });
        }

        private static bool IsHitView(ReSTIRGIDebugView view) => view is >= ReSTIRGIDebugView.HitAlbedo and <= ReSTIRGIDebugView.SurfaceDirectDiffuse;

        // Updates the ray tracing scene and readies the programs this frame runs. False while one isn't generated or still builds.
        private bool Prepare(Camera camera, bool hitView, out PathTracingWorld world)
        {
            world = _lighting.UpdateScene(camera);
            try
            {
                world.UpdateInline();
                if (!world.Inline.IsReady)
                    throw new InvalidOperationException("the inline scene records are unavailable.");
                bool ready = hitView
                    ? Prepare(_hitDebug, ReSTIRGIPrograms.HitDebug)
                    : Prepare(_lightTrace, ReSTIRGIPrograms.LightTrace)
                      & Prepare(_sample, ReSTIRGIPrograms.Sample) 
                      & Prepare(_temporal, ReSTIRGIPrograms.Temporal) 
                      & Prepare(_spatial, ReSTIRGIPrograms.Spatial);
                _failure = null;
                return ready;
            }
            catch (Exception e)
            {
                if (_failure != e.Message)
                    Debug.LogError("ReSTIR GI is off because " + (_failure = e.Message));
                return false;
            }
        }

        private static bool Prepare(PathTracingInlineDispatcher dispatch, string programName)
        {
            var program = PathTracingInlineRegistry.Instance ? PathTracingInlineRegistry.Instance.Find(programName) : null;
            if (program == null)
                throw new InvalidOperationException($"its program {programName} isn't generated: run Tools/IllusionRP/Generate Inline Evaluators.");
            dispatch.SetProgram(program);
            return dispatch.Prepare() == PathTracingInlineReadiness.Ready;
        }

        // Room for this many light-traced samples (at least one, since the sample program always reads the buffer).
        private void EnsureLightSamples(int count)
        {
            int entries = 3 * Math.Max(count, 1);
            if (_lightSamples != null && _lightSamples.count >= entries)
                return;
            _lightSamples?.Dispose();
            _lightSamples = new GraphicsBuffer(GraphicsBuffer.Target.Structured, entries, 16) { name = "ReSTIRGILightSamples" };
        }

        // Pixel coordinates (centres at +0.5) and device depth to a world position relative to the camera, through the projection the
        // depth was rendered with, jitter included.
        private static Matrix4x4 TexelToWorld(Matrix4x4 worldToView, Matrix4x4 projection, int width, int height)
        {
            var viewToWorld = worldToView.inverse;
            viewToWorld.SetColumn(3, new Vector4(0.0f, 0.0f, 0.0f, 1.0f));
            var gpuProjection = GL.GetGPUProjectionMatrix(projection, true);
            float yFlip = SystemInfo.graphicsUVStartsAtTop ? -1.0f : 1.0f;
            var texelToClip = Matrix4x4.identity;
            texelToClip.m00 = 2.0f / width;
            texelToClip.m03 = -1.0f;
            texelToClip.m11 = 2.0f * yFlip / height;
            texelToClip.m13 = -yFlip;
            return viewToWorld * gpuProjection.inverse * texelToClip;
        }

        // The camera's jitter in pixels, as NRD wants it.
        private static Vector2 TexelJitter(Matrix4x4 projection, Matrix4x4 nonJittered, Vector2 textureSize)
        {
            float x = (projection.m02 - nonJittered.m02) * nonJittered.m32 + (projection.m03 - nonJittered.m03) * nonJittered.m33;
            float y = (projection.m12 - nonJittered.m12) * nonJittered.m32 + (projection.m13 - nonJittered.m13) * nonJittered.m33;
            float yFlip = SystemInfo.graphicsUVStartsAtTop ? -1.0f : 1.0f;
            return new Vector2(-x * textureSize.x, yFlip * y * textureSize.y) * 0.5f;
        }

        public void Dispose()
        {
            _sample.Dispose();
            _temporal.Dispose();
            _spatial.Dispose();
            _hitDebug.Dispose();
            _lightTrace.Dispose();
            _lightSamples?.Dispose();
            _constants.Dispose();
        }

        private static class ShaderIDs
        {
            public static readonly int _IndirectDiffuseTexture = Shader.PropertyToID("_IndirectDiffuseTexture");
            public static readonly int _ReSTIRGIScene = Shader.PropertyToID("_ReSTIRGIScene");
            public static readonly int _ReSTIRGIConstants = Shader.PropertyToID("_ReSTIRGIConstants");
            public static readonly int _ReSTIRGIDepth = Shader.PropertyToID("_ReSTIRGIDepth");
            public static readonly int _ReSTIRGINormals = Shader.PropertyToID("_ReSTIRGINormals");
            public static readonly int _ReSTIRGIDebugOutput = Shader.PropertyToID("_ReSTIRGIDebugOutput");
            public static readonly int _ReSTIRGILights = Shader.PropertyToID("_ReSTIRGILights");
            public static readonly int _ReSTIRGICookies = Shader.PropertyToID("_ReSTIRGICookies");
            public static readonly int _ReSTIRGIExposure = Shader.PropertyToID("_ReSTIRGIExposure");
            public static readonly int _ReSTIRGIRadiance = Shader.PropertyToID("_ReSTIRGIRadiance");
            public static readonly int _ReSTIRGIAccumulation = Shader.PropertyToID("_ReSTIRGIAccumulation");
            public static readonly int _ReSTIRGIOutput = Shader.PropertyToID("_ReSTIRGIOutput");
            public static readonly int _ReSTIRGIMotion = Shader.PropertyToID("_ReSTIRGIMotion");
            public static readonly int _ReSTIRGIViewZ = Shader.PropertyToID("_ReSTIRGIViewZ");
            public static readonly int _ReSTIRGINormalRoughness = Shader.PropertyToID("_ReSTIRGINormalRoughness");
            public static readonly int _ReSTIRGIMotionVectors = Shader.PropertyToID("_ReSTIRGIMotionVectors");
            public static readonly int _ReSTIRGIDenoiserInput = Shader.PropertyToID("_ReSTIRGIDenoiserInput");
            public static readonly int _ReSTIRGIDenoised = Shader.PropertyToID("_ReSTIRGIDenoised");
            public static readonly int _ReSTIRGIInitialA = Shader.PropertyToID("_ReSTIRGIInitialA");
            public static readonly int _ReSTIRGIInitialB = Shader.PropertyToID("_ReSTIRGIInitialB");
            public static readonly int _ReSTIRGITemporalA = Shader.PropertyToID("_ReSTIRGITemporalA");
            public static readonly int _ReSTIRGITemporalB = Shader.PropertyToID("_ReSTIRGITemporalB");
            public static readonly int _ReSTIRGISurface = Shader.PropertyToID("_ReSTIRGISurface");
            public static readonly int _ReSTIRGIPreviousA = Shader.PropertyToID("_ReSTIRGIPreviousA");
            public static readonly int _ReSTIRGIPreviousB = Shader.PropertyToID("_ReSTIRGIPreviousB");
            public static readonly int _ReSTIRGIPreviousSurface = Shader.PropertyToID("_ReSTIRGIPreviousSurface");
            public static readonly int _ReSTIRGISize = Shader.PropertyToID("_ReSTIRGISize");
            public static readonly int _ReSTIRGIInitialC = Shader.PropertyToID("_ReSTIRGIInitialC");
            public static readonly int _ReSTIRGITemporalC = Shader.PropertyToID("_ReSTIRGITemporalC");
            public static readonly int _ReSTIRGIPreviousC = Shader.PropertyToID("_ReSTIRGIPreviousC");
            public static readonly int _ReSTIRGIChange = Shader.PropertyToID("_ReSTIRGIChange");
            public static readonly int _ReSTIRGIConfidence = Shader.PropertyToID("_ReSTIRGIConfidence");
            public static readonly int _ReSTIRGIDynamicLights = Shader.PropertyToID("_ReSTIRGIDynamicLights");
            public static readonly int _ReSTIRGIPreviousDynamicLights = Shader.PropertyToID("_ReSTIRGIPreviousDynamicLights");
            public static readonly int _ReSTIRGIChangedLights = Shader.PropertyToID("_ReSTIRGIChangedLights");
            public static readonly int _ReSTIRGIInvalidations = Shader.PropertyToID("_ReSTIRGIInvalidations");
            public static readonly int _ReSTIRGILightSamples = Shader.PropertyToID("_ReSTIRGILightSamples");
            public static readonly int _PathTracingInlineSamplerProbe = Shader.PropertyToID("_PathTracingInlineSamplerProbe");
        }
    }
}
