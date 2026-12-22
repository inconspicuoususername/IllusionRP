// Traces ReSTIR GI's rays. For now: one ray per pixel whose hit data a debug view shows, and no indirect light yet.
using System;
using System.Runtime.InteropServices;
using Illusion.Rendering;
using Illusion.Rendering.PathTracing;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace ReSTIRGI
{
    // Matches ReSTIRGIConstants in Shaders/Common.hlsl.
    [StructLayout(LayoutKind.Sequential)]
    internal struct ReSTIRGIConstants
    {
        public const int Stride = 96;

        // From pixel coordinates and device depth to a camera-relative world position.
        public Matrix4x4 TexelToWorld;
        public Vector4 CameraPosition;
        public float FarDepth;
        public float RayBias;
        public uint DebugView;
        public uint Frame;
    }

    internal sealed class ReSTIRGITracePass : ScriptableRenderPass, IDisposable
    {
        private const float RayBias = 0.001f;

        private readonly IllusionRendererData _rendererData;
        private readonly ReSTIRGILighting _lighting;
        private readonly PathTracingInlineDispatcher _hitDebug = new();
        private readonly GraphicsBuffer _constants = new(GraphicsBuffer.Target.Structured, 1, ReSTIRGIConstants.Stride) { name = "ReSTIRGIConstants" };
        private readonly ReSTIRGIConstants[] _constantsUpload = new ReSTIRGIConstants[1];
        private string _failure;

        // The debug view's image this frame, for ReSTIRGIDebugPass.
        public TextureHandle DebugOutput { get; private set; }

        private sealed class PassData
        {
            internal PathTracingWorld World;
            internal PathTracingInlineDispatcher Dispatch;
            internal GraphicsBuffer Constants;
            internal ReSTIRGIConstants[] ConstantsUpload;
            internal TextureHandle Depth;
            internal TextureHandle Normals;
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
            if (_rendererData.DepthPyramidRT == null || !resourceData.cameraNormalsTexture.IsValid() || !Prepare(camera, out var world))
            {
                _rendererData.SampleRayTracedIndirectDiffuse = false;
                return;
            }

            var settings = VolumeManager.instance.stack.GetComponent<ReSTIRGISettings>();
            int width = cameraData.cameraTargetDescriptor.width;
            int height = cameraData.cameraTargetDescriptor.height;
            _constantsUpload[0] = new ReSTIRGIConstants
            {
                TexelToWorld = TexelToWorld(cameraData.GetViewMatrix(), cameraData.GetProjectionMatrix(), width, height),
                CameraPosition = camera.transform.position,
                FarDepth = SystemInfo.usesReversedZBuffer ? 0.0f : 1.0f,
                RayBias = _rendererData.ScaleWorldDistance(RayBias),
                DebugView = (uint)settings.debugView.value,
                Frame = (uint)PathTracingFrame.Index
            };

            using var builder = renderGraph.AddUnsafePass<PassData>("ReSTIR GI Trace", out var passData, profilingSampler);
            passData.World = world;
            passData.Dispatch = _hitDebug;
            passData.Constants = _constants;
            passData.ConstantsUpload = _constantsUpload;
            passData.Depth = renderGraph.ImportTexture(_rendererData.DepthPyramidRT);
            passData.Normals = resourceData.cameraNormalsTexture;
            passData.DebugOutput = renderGraph.CreateTexture(new TextureDesc(width, height)
            {
                colorFormat = UnityEngine.Experimental.Rendering.GraphicsFormat.R16G16B16A16_SFloat,
                enableRandomWrite = true,
                name = "_ReSTIRGIDebugOutput"
            });
            passData.Frame = PathTracingFrame.Index;
            passData.Width = width;
            passData.Height = height;
            DebugOutput = passData.DebugOutput;
            builder.UseTexture(passData.Depth);
            builder.UseTexture(passData.Normals);
            builder.UseTexture(passData.DebugOutput, AccessFlags.Write);

            // No indirect light yet: the lit shaders read black.
            var indirectDiffuse = renderGraph.ImportTexture(_rendererData.GetBlackTextureRT());
            builder.UseTexture(indirectDiffuse);
            builder.SetGlobalTextureAfterPass(indirectDiffuse, ShaderIDs._IndirectDiffuseTexture);
            builder.AllowPassCulling(false);
            builder.AllowGlobalStateModification(true);

            builder.SetRenderFunc(static (PassData data, UnsafeGraphContext context) =>
            {
                var cmd = CommandBufferHelpers.GetNativeCommandBuffer(context.cmd);
                data.World.Build(cmd, data.Frame);
                data.World.CopyDeformedVertices(cmd);
                cmd.SetBufferData(data.Constants, data.ConstantsUpload);
                var target = data.Dispatch.Target;
                data.World.BindInline(cmd, target);
                target.SetAccelerationStructure(cmd, ShaderIDs._ReSTIRGIScene, data.World.Scene.AccelerationStructure);
                target.SetBuffer(cmd, ShaderIDs._ReSTIRGIConstants, data.Constants);
                target.SetTexture(cmd, ShaderIDs._ReSTIRGIDepth, data.Depth);
                target.SetTexture(cmd, ShaderIDs._ReSTIRGINormals, data.Normals);
                target.SetTexture(cmd, ShaderIDs._ReSTIRGIDebugOutput, data.DebugOutput);
                data.Dispatch.Dispatch(cmd, data.Width, data.Height);
            });
        }

        // Updates the ray tracing scene and readies the programs. False while they aren't generated or still build.
        private bool Prepare(Camera camera, out PathTracingWorld world)
        {
            world = _lighting.UpdateScene(camera);
            try
            {
                var program = PathTracingInlineRegistry.Instance ? PathTracingInlineRegistry.Instance.Find(ReSTIRGIPrograms.HitDebug) : null;
                if (program == null)
                    throw new InvalidOperationException("its programs aren't generated: run Tools/IllusionRP/Generate Inline Evaluators.");
                _hitDebug.SetProgram(program);
                world.UpdateInline();
                if (!world.Inline.IsReady)
                    throw new InvalidOperationException("the inline scene records are unavailable.");
                bool ready = _hitDebug.Prepare() == PathTracingInlineReadiness.Ready;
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
        }
    }
}
