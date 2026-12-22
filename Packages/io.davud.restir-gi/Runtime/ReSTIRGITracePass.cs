// Traces ReSTIR GI's paths and publishes the indirect diffuse the lit shaders read. With a debug view on, it traces the hit
// debug program instead and the indirect diffuse is black.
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
        public const int Stride = 144;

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
        public uint Padding0, Padding1, Padding2;
    }

    internal sealed class ReSTIRGITracePass : ScriptableRenderPass, IDisposable
    {
        private const float RayBias = 0.001f;
        // NRD's own default (RELAX) caps this further.
        private const int MaxDenoiserFrames = 64;

        private readonly IllusionRendererData _rendererData;
        private readonly ReSTIRGILighting _lighting;
        private readonly PathTracingInlineDispatcher _sample = new();
        private readonly PathTracingInlineDispatcher _hitDebug = new();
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
            internal PathTracingInlineDispatcher Dispatch;
            internal bool Debug;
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
            internal TextureHandle ViewZ;
            internal TextureHandle NormalRoughness;
            internal TextureHandle MotionVectors;
            internal TextureHandle DenoiserInput;
            internal TextureHandle Confidence;
            internal bool ClearConfidence;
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
            var dispatch = debug ? _hitDebug : _sample;
            if (_rendererData.DepthPyramidRT == null || !resourceData.cameraNormalsTexture.IsValid()
                || !Prepare(camera, dispatch, debug ? ReSTIRGIPrograms.HitDebug : ReSTIRGIPrograms.Sample, out var world))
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
            bool accumulate = settings.accumulate.value && !debug;
            bool denoise = !debug && !accumulate && settings.denoiser.value != ReSTIRGIDenoiser.None && _lighting.Denoiser is { IsAvailable: true } && _composite;
            state.EnsureDenoiserTargets(denoise);
            state.EnsureCaptureTargets(ReSTIRGILighting.Capture);
            int accumulated = state.Accumulate(accumulate,
                HashCode.Combine(camera.worldToCameraMatrix, camera.nonJitteredProjectionMatrix, width, height), lights.Hash,
                settings.bounces.value, world.Scene.TransformsChanged);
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
                Denoise = denoise ? 1u : 0u
            };
            bool screenMotion = resourceData.motionVectorColor.IsValid();
            var exposure = renderGraph.ImportTexture(_rendererData.GetExposureTexture());
            var output = renderGraph.ImportTexture(state.Output);
            var indirectDiffuse = output;

            using (var builder = renderGraph.AddUnsafePass<PassData>("ReSTIR GI Trace", out var passData, profilingSampler))
            {
                passData.World = world;
                passData.Lights = lights;
                passData.Dispatch = dispatch;
                passData.Debug = debug;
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
                if (denoise)
                {
                    passData.ViewZ = renderGraph.ImportTexture(state.ViewZ);
                    passData.NormalRoughness = renderGraph.ImportTexture(state.NormalRoughness);
                    passData.MotionVectors = renderGraph.ImportTexture(state.MotionVectors);
                    passData.DenoiserInput = renderGraph.ImportTexture(state.DenoiserInput);
                    passData.Confidence = renderGraph.ImportTexture(state.Confidence);
                    passData.ClearConfidence = state.ConfidenceNeedsClear;
                    state.ConfidenceNeedsClear = false;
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
                    indirectDiffuse = renderGraph.ImportTexture(_rendererData.GetBlackTextureRT());
                }
                builder.AllowPassCulling(false);
                builder.AllowGlobalStateModification(true);
                builder.SetRenderFunc(static (PassData data, UnsafeGraphContext context) => Trace(CommandBufferHelpers.GetNativeCommandBuffer(context.cmd), data));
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
            if (data.ClearConfidence)
            {
                cmd.SetRenderTarget(data.Confidence);
                cmd.ClearRenderTarget(false, true, Color.white);
            }
            var target = data.Dispatch.Target;
            data.World.BindInline(cmd, target);
            target.SetAccelerationStructure(cmd, ShaderIDs._ReSTIRGIScene, data.World.Scene.AccelerationStructure);
            target.SetBuffer(cmd, ShaderIDs._ReSTIRGIConstants, data.Constants);
            target.SetTexture(cmd, ShaderIDs._ReSTIRGIDepth, data.Depth);
            target.SetTexture(cmd, ShaderIDs._ReSTIRGINormals, data.Normals);
            target.SetBuffer(cmd, ShaderIDs._ReSTIRGILights, data.Lights.Buffer);
            target.SetTexture(cmd, ShaderIDs._ReSTIRGICookies, data.Lights.Cookies);
            target.SetTexture(cmd, ShaderIDs._ReSTIRGIExposure, data.Exposure);
            if (data.Debug)
                target.SetTexture(cmd, ShaderIDs._ReSTIRGIDebugOutput, data.DebugOutput);
            else
            {
                target.SetTexture(cmd, ShaderIDs._ReSTIRGIRadiance, data.Radiance);
                target.SetTexture(cmd, ShaderIDs._ReSTIRGIAccumulation, data.Accumulation);
                target.SetTexture(cmd, ShaderIDs._ReSTIRGIOutput, data.Output);
                target.SetTexture(cmd, ShaderIDs._ReSTIRGIMotion, data.Motion);
                // Unused without the denoiser, but every binding needs a texture.
                target.SetTexture(cmd, ShaderIDs._ReSTIRGIViewZ, data.Denoise ? data.ViewZ : data.Accumulation);
                target.SetTexture(cmd, ShaderIDs._ReSTIRGINormalRoughness, data.Denoise ? data.NormalRoughness : data.Accumulation);
                target.SetTexture(cmd, ShaderIDs._ReSTIRGIMotionVectors, data.Denoise ? data.MotionVectors : data.Accumulation);
                target.SetTexture(cmd, ShaderIDs._ReSTIRGIDenoiserInput, data.Denoise ? data.DenoiserInput : data.Accumulation);
            }
            data.Dispatch.Dispatch(cmd, data.Width, data.Height);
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

        // Updates the ray tracing scene and readies a program. False while it isn't generated or still builds.
        private bool Prepare(Camera camera, PathTracingInlineDispatcher dispatch, string programName, out PathTracingWorld world)
        {
            world = _lighting.UpdateScene(camera);
            try
            {
                var program = PathTracingInlineRegistry.Instance ? PathTracingInlineRegistry.Instance.Find(programName) : null;
                if (program == null)
                    throw new InvalidOperationException($"its program {programName} isn't generated: run Tools/IllusionRP/Generate Inline Evaluators.");
                dispatch.SetProgram(program);
                world.UpdateInline();
                if (!world.Inline.IsReady)
                    throw new InvalidOperationException("the inline scene records are unavailable.");
                bool ready = dispatch.Prepare() == PathTracingInlineReadiness.Ready;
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
            _hitDebug.Dispose();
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
            public static readonly int _ReSTIRGISize = Shader.PropertyToID("_ReSTIRGISize");
        }
    }
}
