// Shows the selected debug view over the final image.
using System;
using Illusion.Rendering;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace ReSTIRGI
{
    internal sealed class ReSTIRGIDebugPass : ScriptableRenderPass, IDisposable
    {
        private readonly ReSTIRGITracePass _trace;
        private readonly Material _copy;

        private sealed class PassData
        {
            internal TextureHandle Source;
            internal Material Copy;
        }

        public ReSTIRGIDebugPass(ReSTIRGITracePass trace)
        {
            _trace = trace;
            _copy = CoreUtils.CreateEngineMaterial("Hidden/Universal/CoreBlit");
            renderPassEvent = IllusionRenderPassEvent.FullScreenDebugPass;
            profilingSampler = new ProfilingSampler("ReSTIR GI Debug View");
        }

        public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
        {
            var resourceData = frameData.Get<UniversalResourceData>();
            if (!_trace.DebugOutput.IsValid() || !resourceData.activeColorTexture.IsValid() || !_copy)
                return;
            using var builder = renderGraph.AddRasterRenderPass<PassData>("ReSTIR GI Debug View", out var passData, profilingSampler);
            passData.Source = _trace.DebugOutput;
            passData.Copy = _copy;
            builder.UseTexture(passData.Source);
            builder.SetRenderAttachment(resourceData.activeColorTexture, 0);
            builder.AllowPassCulling(false);
            builder.SetRenderFunc(static (PassData data, RasterGraphContext context) =>
                Blitter.BlitTexture(context.cmd, data.Source, new Vector4(1, 1, 0, 0), data.Copy, 0));
        }

        public void Dispose()
        {
            CoreUtils.Destroy(_copy);
        }
    }
}
