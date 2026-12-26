using System;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace Illusion.Rendering.PRTGI
{
    /// <summary>
    /// Publishes empty PRT bindings while no package provides PRT global illumination.
    /// </summary>
    internal sealed class PRTNeutralPass : ScriptableRenderPass, IDisposable
    {
        private readonly PRTNeutralPublication _publication = new();

        internal PRTNeutralPass()
        {
            profilingSampler = new ProfilingSampler("PRT Neutral");
            renderPassEvent = IllusionRenderPassEvent.PrecomputedRadianceTransferRelightPass;
        }

        public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
        {
            _publication.Record(renderGraph, frameData);
        }

        public void Dispose() => _publication.Dispose();
    }
}
