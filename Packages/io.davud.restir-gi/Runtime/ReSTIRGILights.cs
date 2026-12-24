// The punctual lights ReSTIR GI evaluates at its hits: point, spot and directional, with spot cookies. Static lights
// are cached in reused samples, and a change to one (or ReSTIRGIInvalidation.Invalidate(Light)) drops the history it
// lit. Dynamic lights (ReSTIRGIDynamicLight) are evaluated live every frame.
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace ReSTIRGI
{
    // Matches ReSTIRGILight in Shaders/Lights.hlsl.
    [StructLayout(LayoutKind.Sequential)]
    internal struct ReSTIRGILight
    {
        public const int Stride = 96;
        public const float PointType = 0.0f, SpotType = 1.0f, DirectionalType = 2.0f;

        // w: PointType, SpotType or DirectionalType.
        public Vector4 PositionType;
        // xyz: where the light points; w: range.
        public Vector4 DirectionRange;
        // rgb: colour times intensity, times pi (irradiance at unit distance, as IllusionRP's path tracer uses); w: cookie slice or -1.
        public Vector4 ColorCookie;
        // x, y: URP's spot attenuation (saturate(dot * x + y), squared); z: tan of half the outer angle, for the cookie.
        public Vector4 Spot;
        public Vector4 Right;
        public Vector4 Up;
    }

    internal sealed class ReSTIRGILights : IDisposable
    {
        public const int MaxLights = 64;
        public const int MaxDynamicLights = 8;
        // Entries, two per changed light (before and after). More changes than fit drop all history instead.
        public const int MaxChangedLights = 32;
        public const int MaxCookies = 8;
        private const int CookieSize = 256;

        private readonly List<Light> _found = new();
        private readonly List<Texture> _cookies = new();
        private readonly List<Texture> _copiedCookies = new();
        private readonly ReSTIRGILight[] _upload = new ReSTIRGILight[MaxLights];
        private readonly ReSTIRGILight[] _dynamicUpload = new ReSTIRGILight[MaxDynamicLights];
        private readonly ReSTIRGILight[] _previousDynamicUpload = new ReSTIRGILight[MaxDynamicLights];
        private readonly ReSTIRGILight[] _changedUpload = new ReSTIRGILight[MaxChangedLights];
        // Static lights as uploaded last frame and this frame, by light.
        private Dictionary<EntityId, ReSTIRGILight> _previousStatic = new();
        private Dictionary<EntityId, ReSTIRGILight> _currentStatic = new();
        private int _collectedFrame = -1;
        private bool _reportedOverflow;

        public GraphicsBuffer Buffer { get; } = new(GraphicsBuffer.Target.Structured, MaxLights, ReSTIRGILight.Stride) { name = "ReSTIRGILights" };
        public GraphicsBuffer DynamicBuffer { get; } = new(GraphicsBuffer.Target.Structured, MaxDynamicLights, ReSTIRGILight.Stride) { name = "ReSTIRGIDynamicLights" };
        public GraphicsBuffer PreviousDynamicBuffer { get; } = new(GraphicsBuffer.Target.Structured, MaxDynamicLights, ReSTIRGILight.Stride) { name = "ReSTIRGIPreviousDynamicLights" };
        public GraphicsBuffer ChangedBuffer { get; } = new(GraphicsBuffer.Target.Structured, MaxChangedLights, ReSTIRGILight.Stride) { name = "ReSTIRGIChangedLights" };
        // This frame's invalidated boxes (ReSTIRGIInvalidation): min and max corners.
        public GraphicsBuffer InvalidationBuffer { get; } = new(GraphicsBuffer.Target.Structured, 2 * ReSTIRGIInvalidation.MaxBoxes, 16) { name = "ReSTIRGIInvalidations" };
        private readonly Vector4[] _invalidationUpload = new Vector4[2 * ReSTIRGIInvalidation.MaxBoxes];

        // One slice per distinct cookie texture, resampled to CookieSize.
        public RenderTexture Cookies { get; }

        // Static lights.
        public int Count { get; private set; }
        public int DynamicCount { get; private set; }
        public int PreviousDynamicCount { get; private set; }
        // Entries in ChangedBuffer this frame.
        public int ChangedCount { get; private set; }
        // More static lights changed this frame than ChangedBuffer holds: all history is stale.
        public bool ChangedOverflow { get; private set; }
        public int InvalidationCount { get; private set; }

        public ReSTIRGILights()
        {
            Cookies = new RenderTexture(new RenderTextureDescriptor(CookieSize, CookieSize, GraphicsFormat.R8G8B8A8_UNorm, 0)
            {
                dimension = TextureDimension.Tex2DArray,
                volumeDepth = MaxCookies
            })
            {
                name = "ReSTIRGICookies",
                // Unity destroys unflagged textures on a scene load, while the renderer still holds this one.
                hideFlags = HideFlags.HideAndDontSave
            };
            Cookies.Create();
        }

        // Changes whenever anything the GPU list holds does.
        public int Hash { get; private set; }

        // Once per frame: finds the lights, compares the static ones with last frame and fills the uploads. Upload then
        // writes them on a command buffer.
        public void Collect()
        {
            if (_collectedFrame == Time.frameCount)
                return;
            _collectedFrame = Time.frameCount;
            Array.Copy(_dynamicUpload, _previousDynamicUpload, DynamicCount);
            PreviousDynamicCount = DynamicCount;
            (_previousStatic, _currentStatic) = (_currentStatic, _previousStatic);
            _currentStatic.Clear();
            _found.Clear();
            _found.AddRange(Object.FindObjectsByType<Light>(FindObjectsInactive.Exclude, FindObjectsSortMode.None));
            _found.Sort((a, b) => a.GetEntityId().CompareTo(b.GetEntityId()));
            _cookies.Clear();
            Count = DynamicCount = ChangedCount = 0;
            ChangedOverflow = false;
            int hash = 17;
            var forced = ReSTIRGIInvalidation.TakeLights();
            foreach (var light in _found)
            {
                if (!light.isActiveAndEnabled || light.intensity <= 0.0f || light.type is not (LightType.Point or LightType.Spot or LightType.Directional))
                    continue;
                var item = Convert(light);
                hash = HashCode.Combine(hash, item.PositionType, item.DirectionRange, item.ColorCookie, item.Spot, item.Right);
                if (light.TryGetComponent(out ReSTIRGIDynamicLight label) && label.isActiveAndEnabled)
                {
                    if (DynamicCount < MaxDynamicLights)
                        _dynamicUpload[DynamicCount++] = item;
                    else
                        ReportOverflow($"ReSTIR GI evaluates only the first {MaxDynamicLights} dynamic lights.");
                    continue;
                }
                if (Count == MaxLights)
                {
                    ReportOverflow($"ReSTIR GI evaluates only the first {MaxLights} static lights.");
                    continue;
                }
                _upload[Count++] = item;
                var id = light.GetEntityId();
                _currentStatic[id] = item;
                bool known = _previousStatic.TryGetValue(id, out var before);
                if (!known)
                    AddChanged(item);
                else if (!Same(before, item))
                {
                    AddChanged(before);
                    AddChanged(item);
                }
                else if (forced.Contains(id))
                    AddChanged(item);
            }
            // Static lights that were there last frame and aren't now: switched off, removed, or labelled dynamic.
            foreach (var pair in _previousStatic)
                if (!_currentStatic.ContainsKey(pair.Key))
                    AddChanged(pair.Value);
            Hash = HashCode.Combine(hash, Count, DynamicCount);

            var boxes = ReSTIRGIInvalidation.TakeBoxes();
            InvalidationCount = boxes.Count;
            for (int i = 0; i < boxes.Count; i++)
            {
                _invalidationUpload[2 * i] = boxes[i].min;
                _invalidationUpload[2 * i + 1] = boxes[i].max;
            }
        }

        private void AddChanged(ReSTIRGILight item)
        {
            if (ChangedCount < MaxChangedLights)
                _changedUpload[ChangedCount++] = item;
            else
                ChangedOverflow = true;
        }

        private static bool Same(ReSTIRGILight a, ReSTIRGILight b)
        {
            return a.PositionType == b.PositionType && a.DirectionRange == b.DirectionRange && a.ColorCookie == b.ColorCookie
                && a.Spot == b.Spot && a.Right == b.Right && a.Up == b.Up;
        }

        private void ReportOverflow(string message)
        {
            if (!_reportedOverflow)
                Debug.LogWarning(message);
            _reportedOverflow = true;
        }

        public void Upload(CommandBuffer cmd)
        {
            if (Count > 0)
                cmd.SetBufferData(Buffer, _upload, 0, 0, Count);
            if (DynamicCount > 0)
                cmd.SetBufferData(DynamicBuffer, _dynamicUpload, 0, 0, DynamicCount);
            if (PreviousDynamicCount > 0)
                cmd.SetBufferData(PreviousDynamicBuffer, _previousDynamicUpload, 0, 0, PreviousDynamicCount);
            if (ChangedCount > 0)
                cmd.SetBufferData(ChangedBuffer, _changedUpload, 0, 0, ChangedCount);
            if (InvalidationCount > 0)
                cmd.SetBufferData(InvalidationBuffer, _invalidationUpload, 0, 0, 2 * InvalidationCount);
            for (int i = 0; i < _cookies.Count; i++)
            {
                if (i < _copiedCookies.Count && _copiedCookies[i] == _cookies[i])
                    continue;
                cmd.Blit(_cookies[i], Cookies, 0, i);
                if (i < _copiedCookies.Count) _copiedCookies[i] = _cookies[i];
                else _copiedCookies.Add(_cookies[i]);
            }
        }

        private ReSTIRGILight Convert(Light light)
        {
            var transform = light.transform;
            Vector3 position = transform.position, forward = transform.forward;
            Color color = light.color.linear * light.intensity;
            if (GraphicsSettings.lightsUseColorTemperature && light.useColorTemperature)
                color *= Mathf.CorrelatedColorTemperatureToRGB(light.colorTemperature);
            float type = light.type == LightType.Directional ? ReSTIRGILight.DirectionalType : light.type == LightType.Spot ? ReSTIRGILight.SpotType : ReSTIRGILight.PointType;
            var item = new ReSTIRGILight
            {
                PositionType = new Vector4(position.x, position.y, position.z, type),
                DirectionRange = new Vector4(forward.x, forward.y, forward.z, light.range),
                ColorCookie = new Vector4(color.r * Mathf.PI, color.g * Mathf.PI, color.b * Mathf.PI, -1.0f),
                Right = transform.right,
                Up = transform.up
            };
            if (light.type == LightType.Spot)
            {
                float halfOuter = 0.5f * light.spotAngle * Mathf.Deg2Rad;
                float cosOuter = Mathf.Cos(halfOuter);
                float cosInner = Mathf.Cos(0.5f * light.innerSpotAngle * Mathf.Deg2Rad);
                float scale = 1.0f / Mathf.Max(cosInner - cosOuter, 1e-4f);
                item.Spot = new Vector4(scale, -cosOuter * scale, Mathf.Tan(halfOuter), 0.0f);
                if (light.cookie && light.cookie.dimension == TextureDimension.Tex2D)
                    item.ColorCookie.w = CookieSlice(light.cookie);
            }
            return item;
        }

        private int CookieSlice(Texture cookie)
        {
            int slice = _cookies.IndexOf(cookie);
            if (slice >= 0) return slice;
            if (_cookies.Count == MaxCookies) return -1;
            _cookies.Add(cookie);
            return _cookies.Count - 1;
        }

        public void Dispose()
        {
            Buffer.Dispose();
            DynamicBuffer.Dispose();
            PreviousDynamicBuffer.Dispose();
            ChangedBuffer.Dispose();
            InvalidationBuffer.Dispose();
            Cookies.Release();
            Object.DestroyImmediate(Cookies);
        }
    }
}
