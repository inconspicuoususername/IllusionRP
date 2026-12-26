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

        // Reservoirs (three textures each, see Shaders/Reservoir.hlsl) and the pixels' surfaces. Temporal reservoirs and
        // surfaces have two copies, this frame's and last frame's, swapped every frame.
        public RTHandle InitialA { get; private set; }
        public RTHandle InitialB { get; private set; }
        public RTHandle InitialC { get; private set; }
        private readonly RTHandle[] _temporalA = new RTHandle[2];
        private readonly RTHandle[] _temporalB = new RTHandle[2];
        private readonly RTHandle[] _temporalC = new RTHandle[2];
        private readonly RTHandle[] _surface = new RTHandle[2];
        private int _current;

        public RTHandle TemporalA => _temporalA[_current];
        public RTHandle TemporalB => _temporalB[_current];
        public RTHandle TemporalC => _temporalC[_current];
        public RTHandle Surface => _surface[_current];
        public RTHandle PreviousA => _temporalA[1 - _current];
        public RTHandle PreviousB => _temporalB[1 - _current];
        public RTHandle PreviousC => _temporalC[1 - _current];
        public RTHandle PreviousSurface => _surface[1 - _current];

        // How much each pixel's reused light changed this frame (Shaders/Temporal.hlsl).
        public RTHandle Change { get; private set; }

        // Whether last frame's temporal reservoirs and surfaces hold this camera's last frame.
        public bool HistoryValid { get; set; }

        // Makes this frame's history last frame's.
        public void SwapHistory() => _current = 1 - _current;

        // The denoiser's inputs and output, while it runs.
        public RTHandle ViewZ { get; private set; }
        public RTHandle NormalRoughness { get; private set; }
        public RTHandle MotionVectors { get; private set; }
        public RTHandle DenoiserInput { get; private set; }
        public RTHandle Denoised { get; private set; }
        // Written by the spatial pass from Change: 1 keeps the denoiser's history, 0 drops it.
        public RTHandle Confidence { get; private set; }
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
            InitialA = Allocate(width, height, "ReSTIRGIInitialA", GraphicsFormat.R32G32B32A32_UInt);
            InitialB = Allocate(width, height, "ReSTIRGIInitialB", GraphicsFormat.R32G32B32A32_UInt);
            InitialC = Allocate(width, height, "ReSTIRGIInitialC", GraphicsFormat.R32G32B32A32_UInt);
            Change = Allocate(width, height, "ReSTIRGIChange", GraphicsFormat.R16_SFloat);
            for (int i = 0; i < 2; i++)
            {
                _temporalA[i] = Allocate(width, height, "ReSTIRGITemporalA" + i, GraphicsFormat.R32G32B32A32_UInt);
                _temporalB[i] = Allocate(width, height, "ReSTIRGITemporalB" + i, GraphicsFormat.R32G32B32A32_UInt);
                _temporalC[i] = Allocate(width, height, "ReSTIRGITemporalC" + i, GraphicsFormat.R32G32B32A32_UInt);
                _surface[i] = Allocate(width, height, "ReSTIRGISurface" + i, GraphicsFormat.R32G32B32A32_UInt);
            }
            HistoryValid = false;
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
            InitialA?.Release();
            InitialB?.Release();
            InitialC?.Release();
            Change?.Release();
            InitialA = InitialB = InitialC = Change = null;
            for (int i = 0; i < 2; i++)
            {
                _temporalA[i]?.Release();
                _temporalB[i]?.Release();
                _temporalC[i]?.Release();
                _surface[i]?.Release();
                _temporalA[i] = _temporalB[i] = _temporalC[i] = _surface[i] = null;
            }
            HistoryValid = false;
            ReleaseDenoiserTargets();
            EnsureCaptureTargets(false);
        }

        public void Dispose() => Release();
    }
}
