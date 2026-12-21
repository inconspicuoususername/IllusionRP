using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Illusion.Rendering
{
    /// <summary>
    /// How secondary surfaces are lit.
    /// </summary>
    public enum RayTracedGIMode
    {
        Performance,
        Quality
    }

    /// <summary>
    /// How ReSTIR GI reuses samples across frames and neighboring pixels.
    /// </summary>
    public enum RayTracedGIResamplingMode
    {
        None,
        Temporal,
        Spatial,
        TemporalAndSpatial
    }

    /// <summary>
    /// How resampling corrects the bias of reusing samples from other pixels and frames.
    /// </summary>
    public enum RayTracedGIBiasCorrection
    {
        Off = 0,
        Basic = 1,
        [InspectorName("Ray Traced")]
        RayTraced = 3
    }

    /// <summary>
    /// The NRD denoiser of the indirect lighting signals, or none.
    /// </summary>
    public enum RayTracedGIDenoiser
    {
        None,
        [InspectorName("RELAX")]
        Relax,
        [InspectorName("REBLUR")]
        Reblur
    }

    public enum RayTracedGIDebugView
    {
        None,
        HashGrid,
        CacheOccupancy,
        HashCollisions,
        // NRD's validation layer: its inputs and accumulated history, in a 4x4 grid.
        DenoiserValidation,
        // The confidence NRD gets: white keeps full history, red is cut to the minimum.
        Confidence,
        SpecularConfidence,
        // The share of each reused sample's light that changed since the previous frame; red where all of it did.
        LightChange
    }

    [Serializable]
    public sealed class RayTracedGIModeParameter : VolumeParameter<RayTracedGIMode>
    {
        public RayTracedGIModeParameter(RayTracedGIMode value, bool overrideState = false)
            : base(value, overrideState) { }
    }

    [Serializable]
    public sealed class RayTracedGIDenoiserParameter : VolumeParameter<RayTracedGIDenoiser>
    {
        public RayTracedGIDenoiserParameter(RayTracedGIDenoiser value, bool overrideState = false)
            : base(value, overrideState) { }
    }

    [Serializable]
    public sealed class RayTracedGIResamplingModeParameter : VolumeParameter<RayTracedGIResamplingMode>
    {
        public RayTracedGIResamplingModeParameter(RayTracedGIResamplingMode value, bool overrideState = false)
            : base(value, overrideState) { }
    }

    [Serializable]
    public sealed class RayTracedGIBiasCorrectionParameter : VolumeParameter<RayTracedGIBiasCorrection>
    {
        public RayTracedGIBiasCorrectionParameter(RayTracedGIBiasCorrection value, bool overrideState = false)
            : base(value, overrideState) { }
    }

    /// <summary>
    /// Ray traced global illumination for raster cameras. The scene participation and directional light size follow the
    /// Path Tracing Volume.
    /// </summary>
    [Serializable]
    [SupportedOnRenderPipeline(typeof(UniversalRenderPipelineAsset))]
    [VolumeComponentMenu("Illusion/Ray Traced Global Illumination")]
    public sealed class RayTracedGlobalIllumination : VolumeComponent
    {
        /// <summary>
        /// Enable or disable Ray Traced Global Illumination.
        /// </summary>
        public BoolParameter enable = new(false, BoolParameter.DisplayType.EnumPopup);

        [Tooltip("Performance lights secondary surfaces with one light sample, for one bounce. Quality continues their paths into SHaRC's world-space radiance cache, for multiple bounces; it needs 160 MiB per camera, native 16-bit shader types and 64-bit buffer atomics.")]
        public RayTracedGIModeParameter mode = new(RayTracedGIMode.Performance);

        [Tooltip("Trace, resample and denoise at half resolution, then upsample with the depth.")]
        public BoolParameter halfResolution = new(true, BoolParameter.DisplayType.EnumPopup);

        [Tooltip("While a denoiser runs, trace and resample half of the GI pixels each frame in a checkerboard, and let the denoiser reconstruct the other half.")]
        public BoolParameter checkerboard = new(true, BoolParameter.DisplayType.EnumPopup);

        [Tooltip("Also produce indirect specular, which fills what screen space reflections miss before reflection probes do.")]
        public BoolParameter specular = new(true, BoolParameter.DisplayType.EnumPopup);

        [Tooltip("Surfaces below this perceptual roughness trace one ray from their specular lobe every frame instead of resampling it, which keeps glossy reflections from turning into blotches. Rougher surfaces resample specular together with diffuse. 0 resamples all specular.")]
        public ClampedFloatParameter specularTraceRoughness = new(0.45f, 0.0f, 1.0f);

        [Tooltip("How samples are reused across frames and neighboring pixels.")]
        public RayTracedGIResamplingModeParameter resamplingMode = new(RayTracedGIResamplingMode.TemporalAndSpatial);

        [Tooltip("Bias correction of temporal resampling.")]
        public RayTracedGIBiasCorrectionParameter temporalBiasCorrection = new(RayTracedGIBiasCorrection.RayTraced);

        [Tooltip("The number of frames a reservoir accumulates before older samples lose weight.")]
        public ClampedIntParameter maxHistoryLength = new(8, 1, 64);

        [Tooltip("Aim a second initial ray per pixel at the surfaces the brightest spot light reaches, such as a flashlight's beam. Its bounce is then found every frame instead of by chance, at the cost of about one more GI ray per pixel.")]
        public BoolParameter spotFootprintSampling = new(true);

        [Tooltip("How strongly a moving or changing light shortens history. Temporal resampling brings its samples up to date with point, spot and directional lights, and tells the denoiser how much of each pixel's light changed: a pixel's denoiser history lasts as long as a thirty-second of that light takes to change, divided by this. Other lights, and the radiance cache, shorten history everywhere. 0 leaves all history alone, which trails behind moving lights.")]
        public ClampedFloatParameter lightChangeSensitivity = new(1.0f, 0.0f, 8.0f);

        [Tooltip("The fewest frames of denoiser history a pixel keeps while its light changes. Fewer frames trail less behind a moving light and show more per-frame noise.")]
        public ClampedIntParameter lightChangeMinHistory = new(3, 1, 30);

        [Tooltip("The most frames a pixel's resampling history lasts before it restarts from fresh samples.")]
        public ClampedIntParameter maxReservoirAge = new(60, 1, 255);

        [Tooltip("Temporal resampling reads each pixel's history from a pixel shuffled within a 4x4 block, with a shuffle that changes every frame, so neighboring pixels stop carrying the same samples. NVIDIA recommends it when DLSS Ray Reconstruction denoises the result.")]
        public BoolParameter permutationSampling = new(false);

        [Tooltip("After temporal resampling, drop reservoirs far stronger than the average of their 8x8 block, so one rare bright sample does not spread into a blotch.")]
        public BoolParameter boilingFilter = new(false);

        [Tooltip("A reservoir is dropped above 10 / strength - 9 times its block's average: 41 times at 0.2, the average itself at 1.")]
        public ClampedFloatParameter boilingFilterStrength = new(0.2f, 0.01f, 1.0f);

        [Tooltip("Bias correction of spatial resampling.")]
        public RayTracedGIBiasCorrectionParameter spatialBiasCorrection = new(RayTracedGIBiasCorrection.RayTraced);

        [Tooltip("The number of neighbors spatial resampling draws per pixel.")]
        public ClampedIntParameter spatialSamples = new(2, 1, 32);

        [Tooltip("The radius in pixels within which spatial resampling draws neighbors.")]
        public ClampedFloatParameter spatialRadius = new(32.0f, 1.0f, 64.0f);

        [Tooltip("Maximum luminance of a secondary sample, relative to the radiance that exposure maps to middle gray. 0 keeps the estimate unbiased but lets rare caustic paths spread through resampling.")]
        public MinFloatParameter radianceClamp = new(100.0f, 0.0f);

        [Tooltip("The NRD denoiser of the indirect lighting. It needs the UnityRHI package on Direct3D 12, or io.davud.vulkan-rt on Vulkan.")]
        public RayTracedGIDenoiserParameter denoiser = new(RayTracedGIDenoiser.Relax);
    }
}
