using System;
using Illusion.Rendering.PathTracing;
using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace Illusion.Rendering
{
    // Lets another package render the ray traced indirect lighting in place of the built-in ray traced GI. It writes the same
    // outputs the lit shaders read (_IndirectDiffuseTexture), and while it's active for a camera neither the built-in ray
    // traced GI nor SSGI runs there.
    internal interface IExternalRayTracedLighting : IDisposable
    {
        // Whether it renders this camera's indirect lighting this frame.
        bool IsActive(Camera camera);

        // Before culling, while the acceleration structure can still take skinned renderers.
        void UpdateScene(Camera camera);

        void EnqueuePasses(ScriptableRenderer renderer, Camera camera);

        // Once per frame: drops per-camera state of cameras that stopped rendering.
        void ReleaseUnused();
    }

    internal static class ExternalRayTracedLighting
    {
        // Called by the renderer feature when it creates its ray tracing passes, with what an implementation traces against.
        internal static Func<IllusionRendererData, PathTracingSharedScene, IExternalRayTracedLighting> Factory { get; private set; }

        public static void Register(Func<IllusionRendererData, PathTracingSharedScene, IExternalRayTracedLighting> factory) => Factory = factory;
    }
}
