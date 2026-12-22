// What ReSTIR GI keeps per camera between frames.
using System;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace ReSTIRGI
{
    internal sealed class ReSTIRGICamera : IDisposable
    {
        // This frame's estimate, not exposed; a: distance to the first hit.
        public RTHandle Radiance { get; private set; }

        // The reference accumulation's running mean.
        public RTHandle Accumulation { get; private set; }

        // What the lit shaders read, exposed.
        public RTHandle Output { get; private set; }

        // The denoiser's inputs and output, while it runs.
        public RTHandle ViewZ { get; private set; }
        public RTHandle NormalRoughness { get; private set; }
        public RTHandle MotionVectors { get; private set; }
        public RTHandle DenoiserInput { get; private set; }
        public RTHandle Denoised { get; private set; }
        // All ones: ReSTIR GI doesn't tell NRD about changes yet (phase 3).
        public RTHandle Confidence { get; private set; }
        public bool ConfidenceNeedsClear { get; set; }
        // Whether the denoiser's history is unusable: new targets.
        public bool DenoiserHistoryInvalid { get; set; }

        // Copies for measurements, kept while ReSTIRGILighting.Capture is on: the debug view and the camera colour after opaques.
        public RTHandle CaptureDebug { get; private set; }
        public RTHandle CaptureColor { get; private set; }

        // Frames in the accumulation so far.
        public int AccumulatedFrames { get; private set; }

        public int LastUsedFrame { get; set; }

        public string CameraName { get; set; }

        private int _viewKey, _lightsKey, _settingsKey;

        public void EnsureTargets(int width, int height)
        {
            if (Radiance != null && Radiance.rt.width == width && Radiance.rt.height == height)
                return;
            Release();
            Radiance = Allocate(width, height, "ReSTIRGIRadiance");
            Accumulation = Allocate(width, height, "ReSTIRGIAccumulation");
            Output = Allocate(width, height, "ReSTIRGIOutput");
            AccumulatedFrames = 0;
        }

        public void EnsureDenoiserTargets(bool enabled)
        {
            if (enabled == (ViewZ != null) && (!enabled || ViewZ.rt.width == Radiance.rt.width && ViewZ.rt.height == Radiance.rt.height))
                return;
            ReleaseDenoiserTargets();
            if (!enabled)
                return;
            int width = Radiance.rt.width, height = Radiance.rt.height;
            ViewZ = Allocate(width, height, "ReSTIRGIViewZ", GraphicsFormat.R32_SFloat);
            NormalRoughness = Allocate(width, height, "ReSTIRGINormalRoughness", GraphicsFormat.A2B10G10R10_UNormPack32);
            MotionVectors = Allocate(width, height, "ReSTIRGIMotionVectors", GraphicsFormat.R16G16B16A16_SFloat);
            DenoiserInput = Allocate(width, height, "ReSTIRGIDenoiserInput", GraphicsFormat.R16G16B16A16_SFloat);
            Denoised = Allocate(width, height, "ReSTIRGIDenoised", GraphicsFormat.R16G16B16A16_SFloat);
            Confidence = Allocate(width, height, "ReSTIRGIConfidence", GraphicsFormat.R8_UNorm);
            ConfidenceNeedsClear = true;
            DenoiserHistoryInvalid = true;
        }

        public void EnsureCaptureTargets(bool enabled)
        {
            if (enabled == (CaptureDebug != null) && (!enabled || CaptureDebug.rt.width == Radiance.rt.width && CaptureDebug.rt.height == Radiance.rt.height))
                return;
            CaptureDebug?.Release();
            CaptureColor?.Release();
            CaptureDebug = CaptureColor = null;
            if (!enabled)
                return;
            CaptureDebug = Allocate(Radiance.rt.width, Radiance.rt.height, "ReSTIRGICaptureDebug");
            CaptureColor = Allocate(Radiance.rt.width, Radiance.rt.height, "ReSTIRGICaptureColor");
        }

        // Why the accumulation last restarted, for measurements: "view", "lights", "settings", "scene" or "off".
        public string LastRestart { get; private set; } = "off";

        // Counts this frame into the accumulation, or restarts it when anything it depends on changed. Returns the frames
        // already in it before this one.
        public int Accumulate(bool accumulate, int viewKey, int lightsKey, int settingsKey, bool sceneChanged)
        {
            string restart = !accumulate ? "off" : viewKey != _viewKey ? "view" : lightsKey != _lightsKey ? "lights"
                : settingsKey != _settingsKey ? "settings" : sceneChanged ? "scene" : null;
            _viewKey = viewKey;
            _lightsKey = lightsKey;
            _settingsKey = settingsKey;
            if (restart != null)
            {
                AccumulatedFrames = 0;
                LastRestart = restart;
            }
            return accumulate ? AccumulatedFrames++ : 0;
        }

        private static RTHandle Allocate(int width, int height, string name, GraphicsFormat format = GraphicsFormat.R32G32B32A32_SFloat)
        {
            return RTHandles.Alloc(width, height, colorFormat: format, enableRandomWrite: true, name: name);
        }

        private void ReleaseDenoiserTargets()
        {
            ViewZ?.Release();
            NormalRoughness?.Release();
            MotionVectors?.Release();
            DenoiserInput?.Release();
            Denoised?.Release();
            Confidence?.Release();
            ViewZ = NormalRoughness = MotionVectors = DenoiserInput = Denoised = Confidence = null;
        }

        private void Release()
        {
            Radiance?.Release();
            Accumulation?.Release();
            Output?.Release();
            Radiance = Accumulation = Output = null;
            ReleaseDenoiserTargets();
            EnsureCaptureTargets(false);
        }

        public void Dispose() => Release();
    }
}
