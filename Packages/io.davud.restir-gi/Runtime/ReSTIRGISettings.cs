// The volume settings of ReSTIR GI.
using System;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace ReSTIRGI
{
    public enum ReSTIRGIDebugView
    {
        None,
        // What one ray per pixel hits: the hit material's diffuse colour, shading normal, distance and emission.
        HitAlbedo,
        HitNormal,
        HitDistance,
        HitEmission
    }

    [Serializable]
    public sealed class ReSTIRGIDebugViewParameter : VolumeParameter<ReSTIRGIDebugView>
    {
        public ReSTIRGIDebugViewParameter(ReSTIRGIDebugView value, bool overrideState = false) : base(value, overrideState) { }
    }

    [Serializable, VolumeComponentMenu("Lighting/ReSTIR GI"), SupportedOnRenderPipeline(typeof(UniversalRenderPipelineAsset))]
    public sealed class ReSTIRGISettings : VolumeComponent
    {
        // Replaces IllusionRP's own ray traced GI and SSGI while on. Needs the renderer feature's Ray Traced Global Illumination.
        public BoolParameter enable = new(false);

        public ReSTIRGIDebugViewParameter debugView = new(ReSTIRGIDebugView.None);
    }
}
