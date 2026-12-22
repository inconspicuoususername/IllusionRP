// What IllusionRP's renderer feature talks to: decides when ReSTIR GI runs and enqueues its passes.
using Illusion.Rendering;
using Illusion.Rendering.PathTracing;
using Illusion.Rendering.Shadows;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace ReSTIRGI
{
    internal sealed class ReSTIRGILighting : IExternalRayTracedLighting
    {
        private readonly IllusionRendererData _rendererData;
        private readonly PathTracingSharedScene _scene;
        private readonly ReSTIRGITracePass _trace;
        private readonly ReSTIRGIDebugPass _debug;

        public ReSTIRGILighting(IllusionRendererData rendererData, PathTracingSharedScene scene)
        {
            _rendererData = rendererData;
            _scene = scene;
            _trace = new ReSTIRGITracePass(rendererData, this);
            _debug = new ReSTIRGIDebugPass(_trace);
        }

        public bool IsActive(Camera camera)
        {
            var settings = VolumeManager.instance.stack.GetComponent<ReSTIRGISettings>();
            return settings != null && settings.enable.value;
        }

        // The ray tracing scene for this camera. Layers and the sun's angular size come from IllusionRP's Path Tracing volume.
        public PathTracingWorld UpdateScene(Camera camera)
        {
            var settings = VolumeManager.instance.stack.GetComponent<Illusion.Rendering.PathTracing.PathTracing>();
            var perObjectSelector = _rendererData.AdditionalDirectionalPerObjectShadows
                && camera.TryGetComponent(out PerObjectShadowLightSource selector) && selector.isActiveAndEnabled ? selector.Source : null;
            return _scene.Update(camera, settings.layerMask.value, settings.directionalAngularDiameter.value, perObjectSelector,
                _rendererData.PerObjectShadowRenderingLayer, false);
        }

        void IExternalRayTracedLighting.UpdateScene(Camera camera) => UpdateScene(camera);

        public void EnqueuePasses(ScriptableRenderer renderer, Camera camera)
        {
            renderer.EnqueuePass(_trace);
            var settings = VolumeManager.instance.stack.GetComponent<ReSTIRGISettings>();
            if (settings.debugView.value != ReSTIRGIDebugView.None)
                renderer.EnqueuePass(_debug);
        }

        public void ReleaseUnused()
        {
        }

        public void Dispose()
        {
            _trace.Dispose();
            _debug.Dispose();
        }
    }
}
