// Registers PRT with IllusionRP's renderer feature and declares the ray query programs its bake uses on Vulkan.
using Illusion.Rendering;
using Illusion.Rendering.PathTracing;
using Illusion.Rendering.PRTGI;
using UnityEngine;

// Direct3D 12 bakes with PRTBakeTrace.raytrace instead.
[assembly: PathTracingInlineProgram(PRTPrograms.BakeCapture, PRTPrograms.BakeSource, "PRTBakeCapture", VulkanOnly = true)]
[assembly: PathTracingInlineProgram(PRTPrograms.BakePlacement, PRTPrograms.BakeSource, "PRTBakePlacement", VulkanOnly = true)]
[assembly: PathTracingInlineProgram(PRTPrograms.BakeVisibility, PRTPrograms.BakeSource, "PRTBakeVisibility", VulkanOnly = true)]

namespace Illusion.Rendering.PRTGI
{
    internal static class PRTPrograms
    {
        public const string BakeSource = "Packages/io.davud.gi/Shaders/PRT/PRTBakeTraceInline.hlsl";
        public const string BakeCapture = "PRT.BakeCapture";
        public const string BakePlacement = "PRT.BakePlacement";
        public const string BakeVisibility = "PRT.BakeVisibility";
    }

#if UNITY_EDITOR
    [UnityEditor.InitializeOnLoad]
#endif
    internal static class PRTRegistration
    {
        static PRTRegistration() => Register();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Register()
        {
            ExternalPrecomputedLighting.Register(rendererData => new PRTLighting(rendererData));
        }
    }
}
