// Settings of the DLSS Ray Reconstruction upscaler, stored in the URP asset.
using UnityEngine;
using UnityEngine.Rendering;

namespace Illusion.Rendering.RayTracedGlobalIllumination.Vulkan
{
    public enum RayReconstructionQualityMode
    {
        [InspectorName("DLAA (native resolution)")]
        DLAA,
        Quality,
        Balanced,
        Performance,
        UltraPerformance
    }

    public class RayReconstructionOptions : UpscalerOptions
    {
        [SerializeField, Tooltip("The render resolution relative to the display: DLAA renders at native resolution, the others render lower and upscale.")]
        private RayReconstructionQualityMode m_Quality = RayReconstructionQualityMode.DLAA;

        [SerializeField, Tooltip("NGX render preset of Ray Reconstruction. 0 uses NVIDIA's default for the quality mode.")]
        private uint m_Preset;

        public RayReconstructionQualityMode quality
        {
            get => m_Quality;
            set => m_Quality = value;
        }

        public uint preset
        {
            get => m_Preset;
            set => m_Preset = value;
        }
    }
}
