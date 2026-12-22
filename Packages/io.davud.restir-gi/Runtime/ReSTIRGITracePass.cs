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
        public const int Stride = 112;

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
    }

    internal sealed class ReSTIRGITracePass : ScriptableRenderPass, IDisposable
    {
        private const float RayBias = 0.001f;

        private readonly IllusionRendererData _rendererData;
        private readonly ReSTIRGILighting _lighting;
        private readonly PathTracingInlineDispatcher _sample = new();
        private readonly PathTracingInlineDispatcher _hitDebug = new();
        private readonly GraphicsBuffer _constants = new(GraphicsBuffer.Target.Structured, 1, ReSTIRGIConstants.Stride) { name = "ReSTIRGIConstants" };
        private readonly ReSTIRGIConstants[] _constantsUpload = new ReSTIRGIConstants[1];
        private string _failure;

        // The debug view's image this frame, for ReSTIRGIDebugPass.
        public TextureHandle DebugOutput { get; private set; }

        private sealed class PassData
        {
            internal PathTracingWorld World;
            internal ReSTIRGILights Lights;
            internal PathTracingInlineDispatcher Dispatch;
            internal bool Debug;
            internal GraphicsBuffer Constants;
            internal ReSTIRGIConstants[] ConstantsUpload;
            internal TextureHandle Depth;
            internal TextureHandle Normals;
            internal TextureHandle Exposure;
            internal TextureHandle Radiance;
            internal TextureHandle Accumulation;
            internal TextureHandle Output;
            internal TextureHandle DebugOutput;
            internal int Frame;
            internal int Width;
            internal int Height;
        }

        public ReSTIRGITracePass(IllusionRendererData rendererData, ReSTIRGILighting lighting)
        {
            _rendererData = rendererData;
            _lighting = lighting;
            renderPassEvent = IllusionRenderPassEvent.ScreenSpaceGlobalIlluminationPass;
            profilingSampler = new ProfilingSampler("ReSTIR GI Trace");
            ConfigureInput(ScriptableRenderPassInput.Depth | ScriptableRenderPassInput.Normal);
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
            int accumulated = state.Accumulate(settings.accumulate.value && !debug,
                HashCode.Combine(camera.worldToCameraMatrix, camera.nonJitteredProjectionMatrix, width, height), lights.Hash,
                settings.bounces.value, world.Scene.TransformsChanged);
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
                Accumulate = settings.accumulate.value ? 1u : 0u
            };

            using var builder = renderGraph.AddUnsafePass<PassData>("ReSTIR GI Trace", out var passData, profilingSampler);
            passData.World = world;
            passData.Lights = lights;
            passData.Dispatch = dispatch;
            passData.Debug = debug;
            passData.Constants = _constants;
            passData.ConstantsUpload = _constantsUpload;
            passData.Depth = renderGraph.ImportTexture(_rendererData.DepthPyramidRT);
            passData.Normals = resourceData.cameraNormalsTexture;
            passData.Exposure = renderGraph.ImportTexture(_rendererData.GetExposureTexture());
            passData.Radiance = renderGraph.ImportTexture(state.Radiance);
            passData.Accumulation = renderGraph.ImportTexture(state.Accumulation);
            passData.Output = renderGraph.ImportTexture(state.Output);
            passData.Frame = PathTracingFrame.Index;
            passData.Width = width;
            passData.Height = height;
            builder.UseTexture(passData.Depth);
            builder.UseTexture(passData.Normals);
            builder.UseTexture(passData.Exposure);
            builder.UseTexture(passData.Radiance, AccessFlags.Write);
            builder.UseTexture(passData.Accumulation, AccessFlags.ReadWrite);
            builder.UseTexture(passData.Output, AccessFlags.Write);

            var indirectDiffuse = passData.Output;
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
                builder.UseTexture(indirectDiffuse);
            }
            builder.SetGlobalTextureAfterPass(indirectDiffuse, ShaderIDs._IndirectDiffuseTexture);
            builder.AllowPassCulling(false);
            builder.AllowGlobalStateModification(true);

            builder.SetRenderFunc(static (PassData data, UnsafeGraphContext context) =>
            {
                var cmd = CommandBufferHelpers.GetNativeCommandBuffer(context.cmd);
                data.World.Build(cmd, data.Frame);
                data.World.CopyDeformedVertices(cmd);
                data.Lights.Upload(cmd);
                cmd.SetBufferData(data.Constants, data.ConstantsUpload);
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
                }
                data.Dispatch.Dispatch(cmd, data.Width, data.Height);
            });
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
        }
    }
}
