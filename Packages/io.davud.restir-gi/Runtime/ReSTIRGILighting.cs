// What IllusionRP's renderer feature talks to: decides when ReSTIR GI runs and enqueues its passes.
using System.Collections.Generic;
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
        private readonly ReSTIRGICapturePass _capture;
        private readonly Dictionary<EntityId, ReSTIRGICamera> _cameras = new();
        private readonly List<EntityId> _expired = new();

        // Cameras that haven't rendered for this many frames lose their state.
        private const int CameraTimeoutFrames = 60;

        public ReSTIRGILights Lights { get; } = new();

        // NRD, through IllusionRP's denoiser backend; null when none is registered.
        public IRayTracedGIDenoiser Denoiser { get; } = RayTracedGIDenoiserLoader.Create();

        // While on, each camera keeps copies of its debug view and of its colour after opaques (ReSTIRGICamera.Capture*),
        // for measurement scripts.
        public static bool Capture;

        public ReSTIRGILighting(IllusionRendererData rendererData, PathTracingSharedScene scene)
        {
            _rendererData = rendererData;
            _scene = scene;
            _trace = new ReSTIRGITracePass(rendererData, this);
            _debug = new ReSTIRGIDebugPass(_trace);
            _capture = new ReSTIRGICapturePass(this);
        }

        public bool IsActive(Camera camera)
        {
            var settings = VolumeManager.instance.stack.GetComponent<ReSTIRGISettings>();
            return settings != null && settings.enable.value && ReSTIRGIPrograms.AreAvailable();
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
            if (Capture)
                renderer.EnqueuePass(_capture);
        }

        public ReSTIRGICamera GetCamera(Camera camera)
        {
            if (!_cameras.TryGetValue(camera.GetEntityId(), out var state))
                _cameras.Add(camera.GetEntityId(), state = new ReSTIRGICamera());
            // Light changes and invalidations apply to the frame they happen in, so a camera that skipped a frame missed them.
            if (state.LastUsedFrame != Time.frameCount && state.LastUsedFrame != Time.frameCount - 1)
                state.HistoryValid = false;
            state.LastUsedFrame = Time.frameCount;
            state.CameraName = camera.name;
            return state;
        }

        public void ReleaseUnused()
        {
            foreach (var pair in _cameras)
                if (Time.frameCount - pair.Value.LastUsedFrame > CameraTimeoutFrames)
                    _expired.Add(pair.Key);
            foreach (var id in _expired)
            {
                _cameras[id].Dispose();
                _cameras.Remove(id);
                Denoiser?.Release(id);
            }
            _expired.Clear();
        }

        public void Dispose()
        {
            _trace.Dispose();
            _debug.Dispose();
            _capture.Dispose();
            Lights.Dispose();
            Denoiser?.Dispose();
            foreach (var state in _cameras.Values)
                state.Dispose();
            _cameras.Clear();
        }
    }
}
