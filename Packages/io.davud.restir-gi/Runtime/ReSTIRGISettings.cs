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
        // The direct diffuse light leaving the visible surface as ReSTIR GI evaluates it at hits, exposed: comparable
        // with raster lighting before tonemapping.
        SurfaceDirectDiffuse
    }

    public enum ReSTIRGIDenoiser
    {
        None,
        [UnityEngine.InspectorName("RELAX")]
        Relax
    }

    [Serializable]
    public sealed class ReSTIRGIDenoiserParameter : VolumeParameter<ReSTIRGIDenoiser>
    {
        public ReSTIRGIDenoiserParameter(ReSTIRGIDenoiser value, bool overrideState = false) : base(value, overrideState) { }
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

        // NRD. Off while accumulating: the reference is the raw estimate.
        public ReSTIRGIDenoiserParameter denoiser = new(ReSTIRGIDenoiser.Relax);

        // RELAX's firefly suppression. Rare bright samples carry real light, so it darkens the GI while they're common.
        public BoolParameter antiFirefly = new(false);

        public ReSTIRGIDebugViewParameter debugView = new(ReSTIRGIDebugView.None);
    }
}
