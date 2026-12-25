// Registers ReSTIR GI with IllusionRP's renderer feature and declares its ray query programs.
using Illusion.Rendering;
using Illusion.Rendering.PathTracing;
using UnityEngine;

// Compiled by Tools/IllusionRP/Generate Inline Evaluators, with the scene's material evaluators in.
[assembly: PathTracingInlineProgram(ReSTIRGI.ReSTIRGIPrograms.LightTrace, "Packages/io.davud.restir-gi/Shaders/LightTrace.hlsl", "ReSTIRGILightTrace")]
[assembly: PathTracingInlineProgram(ReSTIRGI.ReSTIRGIPrograms.Sample, "Packages/io.davud.restir-gi/Shaders/Sample.hlsl", "ReSTIRGISample")]
[assembly: PathTracingInlineProgram(ReSTIRGI.ReSTIRGIPrograms.Temporal, "Packages/io.davud.restir-gi/Shaders/Temporal.hlsl", "ReSTIRGITemporal")]
[assembly: PathTracingInlineProgram(ReSTIRGI.ReSTIRGIPrograms.Spatial, "Packages/io.davud.restir-gi/Shaders/Spatial.hlsl", "ReSTIRGISpatial")]
[assembly: PathTracingInlineProgram(ReSTIRGI.ReSTIRGIPrograms.HitDebug, "Packages/io.davud.restir-gi/Shaders/HitDebug.hlsl", "ReSTIRGIHitDebug")]

namespace ReSTIRGI
{
    internal static class ReSTIRGIPrograms
    {
        public const string Sample = "ReSTIRGI.Sample";
        public const string Temporal = "ReSTIRGI.Temporal";
        public const string Spatial = "ReSTIRGI.Spatial";
        public const string HitDebug = "ReSTIRGI.HitDebug";
        public const string LightTrace = "ReSTIRGI.LightTrace";

        // What every frame needs. HitDebug is only for its debug views.
        private static readonly string[] Required = { LightTrace, Sample, Temporal, Spatial };

        private static string _reportedProblem;

        // Whether this machine can run the programs at all. While it can't, ReSTIR GI must not claim cameras: that would
        // switch off SSGI and the built-in ray traced GI, which can still run. The reason is logged once.
        public static bool AreAvailable()
        {
            string problem = FindProblem();
            if (problem != null && problem != _reportedProblem)
                Debug.LogWarning("ReSTIR GI is off, other indirect lighting is used instead: " + problem);
            _reportedProblem = problem;
            return problem == null;
        }

        private static string FindProblem()
        {
            if (PathTracingInlineDispatchBackend.Factory == null)
                return "no ray query backend is registered (UnityRHI on Direct3D 12, io.davud.vulkan-rt on Vulkan).";
            var registry = PathTracingInlineRegistry.Instance;
            foreach (string name in Required)
                if (!registry || registry.Find(name) == null)
                    return $"its program {name} isn't generated. Run Tools/IllusionRP/Generate Inline Evaluators.";
            return null;
        }
    }

#if UNITY_EDITOR
    [UnityEditor.InitializeOnLoad]
#endif
    internal static class ReSTIRGIRegistration
    {
        static ReSTIRGIRegistration() => Register();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Register()
        {
            ExternalRayTracedLighting.Register((rendererData, scene) => new ReSTIRGILighting(rendererData, scene));
        }
    }
}
