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

        private static RTHandle Allocate(int width, int height, string name)
        {
            return RTHandles.Alloc(width, height, colorFormat: GraphicsFormat.R32G32B32A32_SFloat, enableRandomWrite: true, name: name);
        }

        private void Release()
        {
            Radiance?.Release();
            Accumulation?.Release();
            Output?.Release();
            Radiance = Accumulation = Output = null;
        }

        public void Dispose() => Release();
    }
}
