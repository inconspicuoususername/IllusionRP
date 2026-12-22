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
        SurfaceDirectDiffuse,
        // Each pixel's temporal history: red for none, green at the history length. Dark blue without a surface.
        TemporalConfidence,
        JacobianHeatmap,
        // The denoiser's confidence from changes in reused light: white keeps history, black drops it.
        LightChange
    }

    public enum ReSTIRGIMisWeights
    {
        // Unbiased. Costs two visibility rays per reused reservoir.
        Pairwise,
        // Weights by confidence alone: one visibility ray per reused reservoir, biased where neighbours see differently.
        Constant
    }

    [Serializable]
    public sealed class ReSTIRGIMisWeightsParameter : VolumeParameter<ReSTIRGIMisWeights>
    {
        public ReSTIRGIMisWeightsParameter(ReSTIRGIMisWeights value, bool overrideState = false) : base(value, overrideState) { }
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

        // Reuse of last frame's samples at the same surface.
        public BoolParameter temporalReuse = new(true);

        // How much of last frame's samples count against a new one, in initial samples. Longer is less noisy and slower
        // to follow changes in lighting.
        public ClampedIntParameter historyLength = new(20, 1, 64);

        // Neighbouring pixels whose samples each pixel reuses, and how far away they're picked, in pixels.
        public ClampedIntParameter spatialSamples = new(2, 0, 8);
        public ClampedFloatParameter spatialRadius = new(16.0f, 1.0f, 64.0f);

        // How reused samples are weighted against each other.
        public ReSTIRGIMisWeightsParameter misWeights = new(ReSTIRGIMisWeights.Pairwise);

        // Temporal reuse reads a shuffled neighbour of the reprojected pixel (Wyman and Panteleev 2023), so neighbouring
        // pixels don't share history samples. A little more noise per frame, much less correlation between frames, which
        // the denoiser averages better.
        public BoolParameter permutationSampling = new(true);

        // Rays traced from each dynamic light per frame. What they hit becomes candidates for the pixels, so light where
        // the flashlight just landed is found at once. 0 turns it off.
        public ClampedIntParameter lightTracedRays = new(4096, 0, 16384);

        // Light-traced candidates each pixel offers next to its own ray (one visibility ray each).
        public ClampedIntParameter lightCandidates = new(1, 0, 4);

        // Pixels that just came into view (no temporal history) take this many times the candidates, of both kinds.
        public ClampedIntParameter disocclusionBoost = new(4, 1, 16);

        // Relights reused samples with this frame's dynamic lights, drops history where static lights changed or code
        // invalidated it, and tells the denoiser. Off only to compare against.
        public BoolParameter changeHandling = new(true);

        // How fast the denoiser's history is dropped where reused light changed (a moving flashlight): its confidence is
        // 1 minus this times the relative change. 0 never drops it.
        public ClampedFloatParameter changeSensitivity = new(16.0f, 0.0f, 32.0f);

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
