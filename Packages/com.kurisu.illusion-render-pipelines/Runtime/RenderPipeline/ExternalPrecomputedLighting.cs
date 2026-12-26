using System;
using UnityEngine.Rendering.Universal;

namespace Illusion.Rendering
{
    // Lets another package provide PRT global illumination. IllusionRP owns how lighting is looked up: the lit shaders, SSGI and
    // the fog read PRTShaderBindings with ShaderLibrary/PrecomputeRadianceTransfer/EvaluateProbeVolume.hlsl. The implementation
    // owns the probes: placing, baking and relighting them, and publishing the bindings for every camera. Without one,
    // PRTNeutralPass publishes empty bindings, and every consumer uses its next source of indirect light.
    internal interface IPrecomputedLighting : IDisposable
    {
        // Whether there are baked probes to light the scene with. Consumers skip PRT while there aren't.
        bool HasLighting { get; }

        // Once per camera, also while HasLighting is false. The passes must publish PRTShaderResources either way, before
        // anything is shaded.
        void EnqueuePasses(ScriptableRenderer renderer, bool fragmentShadowBias);
    }

    internal static class ExternalPrecomputedLighting
    {
        // Called by the renderer feature when it creates its passes.
        internal static Func<IllusionRendererData, IPrecomputedLighting> Factory { get; private set; }

        public static void Register(Func<IllusionRendererData, IPrecomputedLighting> factory) => Factory = factory;
    }
}
