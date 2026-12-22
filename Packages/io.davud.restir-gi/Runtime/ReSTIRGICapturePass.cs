// Copies the camera colour after opaques for measurement scripts, while ReSTIRGILighting.Capture is on.
using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace ReSTIRGI
{
    internal sealed class ReSTIRGICapturePass : ScriptableRenderPass, IDisposable
    {
        private readonly ReSTIRGILighting _lighting;

        private sealed class PassData
        {
            internal TextureHandle Source;
            internal TextureHandle Destination;
        }

        public ReSTIRGICapturePass(ReSTIRGILighting lighting)
        {
            _lighting = lighting;
            renderPassEvent = RenderPassEvent.AfterRenderingOpaques;
            profilingSampler = new ProfilingSampler("ReSTIR GI Capture");
        }

        public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
        {
            var resourceData = frameData.Get<UniversalResourceData>();
            var state = _lighting.GetCamera(frameData.Get<UniversalCameraData>().camera);
            if (state.CaptureColor == null || !resourceData.activeColorTexture.IsValid())
                return;
            using var builder = renderGraph.AddUnsafePass<PassData>("ReSTIR GI Capture", out var passData, profilingSampler);
            passData.Source = resourceData.activeColorTexture;
            passData.Destination = renderGraph.ImportTexture(state.CaptureColor);
            builder.UseTexture(passData.Source);
            builder.UseTexture(passData.Destination, AccessFlags.WriteAll);
            builder.AllowPassCulling(false);
            builder.SetRenderFunc(static (PassData data, UnsafeGraphContext context) =>
                CommandBufferHelpers.GetNativeCommandBuffer(context.cmd).Blit(data.Source, data.Destination));
        }

        public void Dispose()
        {
        }
    }
}
