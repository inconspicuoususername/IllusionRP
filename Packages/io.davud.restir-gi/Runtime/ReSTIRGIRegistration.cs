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
