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
        HitEmission,
        // The direct diffuse light at the visible surface as ReSTIR GI evaluates it at hits (albedo of 1), to compare with
        // raster lighting.
        SurfaceDirectLight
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

        // Surfaces a path visits after the visible one. 1 is a single bounce of light.
        public ClampedIntParameter bounces = new(1, 1, 8);

        // Converges the GI while the view, the scene, the lights and these settings stay the same: the reference that
        // measurements compare against. Not for play.
        public BoolParameter accumulate = new(false);

        public ReSTIRGIDebugViewParameter debugView = new(ReSTIRGIDebugView.None);
    }
}
