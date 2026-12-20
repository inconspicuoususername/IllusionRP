using System;
using System.Collections.Generic;
using Illusion.Rendering.AreaLights;
using Illusion.Rendering.Shadows;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;

namespace Illusion.Rendering.PathTracing
{
    // A light in this and the previous frame. Must match RayTracedGILight in RayTracedGIApplicationBridge.hlsl.
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    internal struct TrackedLight
    {
        // w: 0 point, 1 spot, 2 directional.
        public Vector4 PositionType;
        public Vector4 DirectionRange;
        public Vector4 ColorCosOuter;
        public Vector4 PreviousPositionSoftness;
        public Vector4 PreviousDirection;
        public Vector4 PreviousColor;

        public const int Stride = 96;
    }

    internal sealed class PathTracingLightCollector
    {
        public const int MaxDirectionalLights = 16;
        private readonly List<Light> _sceneLights = new();
        private readonly List<Light> _rectangles = new();
        private readonly Dictionary<EntityId, int> _targetIndices = new();
        private readonly Comparison<Light> _byEntityId = (a, b) => a.GetEntityId().CompareTo(b.GetEntityId());
        public readonly List<PolymorphicLightInfo> Lights = new();
        public readonly List<PolymorphicLightInfoEx> LightsEx = new();
        public readonly List<EntityId> LightIds = new();
        public readonly List<PathTracingDistantLight> DistantLights = new();
        public readonly List<PathTracingLightTarget> Targets = new();
        public IReadOnlyList<Light> RectangleLights => _rectangles;
        public Light Sun { get; private set; }
        public int Hash { get; private set; }
        /// <summary>
        /// The largest share of a light's lit footprint that changed since the previous frame, from 0 to 1.
        /// </summary>
        public float Change { get; private set; }
        /// <summary>
        /// The same for the lights that <see cref="TrackedLights"/> leaves out.
        /// </summary>
        public float UntrackedChange { get; private set; }
        /// <summary>
        /// The point, spot and directional lights of this and the previous frame, each with both states. A light that went
        /// out has a black color now, and a new one had it before.
        /// </summary>
        public readonly List<TrackedLight> TrackedLights = new();
        public const int MaxTrackedLights = 32;
        /// <summary>
        /// The spot light with the highest intensity, or null.
        /// </summary>
        public Light BrightestSpot { get; private set; }
        private readonly Dictionary<EntityId, LightState> _states = new();
        private readonly List<EntityId> _staleStates = new();
        private int _trackedFrame = -1;

        private struct LightState
        {
            public Vector3 Position, Forward, Color;
            public LightType Type;
            public float Range, CosOuter, Softness;
            public int Frame;

            public bool Tracked => Type is LightType.Point or LightType.Spot or LightType.Directional;
        }
        private int _collectedFrame = -1;
        private float _collectedAngularDiameter;
        private Light _collectedPerObjectSelector;
        private uint _collectedPerObjectLayers;

        public void Collect(float directionalAngularDiameter, Light perObjectSelector, uint perObjectLayers)
        {
            if (_collectedFrame == PathTracingFrame.Index && _collectedAngularDiameter == directionalAngularDiameter
                && _collectedPerObjectSelector == perObjectSelector && _collectedPerObjectLayers == perObjectLayers)
                return;
            _collectedFrame = PathTracingFrame.Index;
            _collectedAngularDiameter = directionalAngularDiameter;
            _collectedPerObjectSelector = perObjectSelector;
            _collectedPerObjectLayers = perObjectLayers;
            _sceneLights.Clear();
            _sceneLights.AddRange(Object.FindObjectsByType<Light>(FindObjectsInactive.Exclude, FindObjectsSortMode.None));
            _sceneLights.Sort(_byEntityId);
            Lights.Clear(); LightsEx.Clear(); LightIds.Clear(); DistantLights.Clear(); _rectangles.Clear();
            Targets.Clear(); _targetIndices.Clear();
            Targets.Add(PathTracingLightTarget.Everything);
            bool renderingLayers = GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset { useRenderingLayers: true };
            Light brightest = null;
            BrightestSpot = null;
            // Once per frame: every camera of the frame sees the same change, whichever renders first.
            bool track = _trackedFrame != Time.frameCount;
            if (track)
            {
                Change = UntrackedChange = 0.0f;
                TrackedLights.Clear();
            }
            foreach (var light in _sceneLights)
            {
                if (!light.isActiveAndEnabled || light.intensity <= 0)
                    continue;
                if (track) Track(light);
                uint target = (uint)Targets.Count;
                switch (light.type)
                {
                    case LightType.Directional:
                        if (DistantLights.Count == MaxDirectionalLights)
                            throw new InvalidOperationException("Path tracing exceeds the 16-directional-light limit.");
                        AddTarget(light, renderingLayers);
                        var transform = light.transform;
                        DistantLights.Add(new PathTracingDistantLight
                        {
                            Forward = transform.forward, Right = transform.right, Up = transform.up,
                            Color = PhysicalColor(light),
                            AngularDiameter = Mathf.Max(0, directionalAngularDiameter * Mathf.Deg2Rad),
                            TargetIndex = target
                        });
                        if (!brightest || light.intensity > brightest.intensity) brightest = light;
                        break;
                    case LightType.Rectangle:
                        AddTarget(light, renderingLayers);
                        _rectangles.Add(light);
                        break;
                    case LightType.Point:
                    case LightType.Spot:
                        AddTarget(light, renderingLayers);
                        var info = ConvertPunctual(light, out var extended);
                        extended.UniqueID = target; // Debug coloring only.
                        extended.TargetIndex = target;
                        Lights.Add(info); LightsEx.Add(extended); LightIds.Add(light.GetEntityId());
                        if (light.type == LightType.Spot && (!BrightestSpot || light.intensity > BrightestSpot.intensity))
                            BrightestSpot = light;
                        break;
                }
            }
            var sun = RenderSettings.sun;
            Sun = sun && sun.isActiveAndEnabled && sun.type == LightType.Directional && sun.intensity > 0 ? sun : brightest;
            // Renderers on the per-object shadow layer also shadow the light that owns per-object shadows, as its per-object atlas does in raster.
            var perObjectSource = perObjectSelector ? perObjectSelector : Sun;
            if (perObjectLayers != 0 && PerObjectShadowLightData.IsUsableDirectional(perObjectSource)
                && _targetIndices.TryGetValue(perObjectSource.GetEntityId(), out int sourceTarget))
            {
                var target = Targets[sourceTarget];
                target.ShadowLayers |= perObjectLayers;
                Targets[sourceTarget] = target;
            }
            int hash = HashCode.Combine(Lights.Count, DistantLights.Count, Targets.Count);
            foreach (var distant in DistantLights) hash = HashCode.Combine(hash, distant);
            foreach (var target in Targets) hash = HashCode.Combine(hash, target);
            for (int i = 0; i < Lights.Count; i++) hash = HashCode.Combine(hash, LightIds[i], Lights[i], LightsEx[i]);
            foreach (var rectangle in _rectangles)
                hash = HashCode.Combine(hash, rectangle.GetEntityId(), rectangle.transform.localToWorldMatrix, rectangle.areaSize, RectangleRadiance(rectangle));
            Hash = hash;
            if (!track) return;
            // A light that went out changes all of its footprint.
            foreach (var state in _states)
                if (state.Value.Frame != Time.frameCount) _staleStates.Add(state.Key);
            foreach (var id in _staleStates)
            {
                var gone = _states[id];
                _states.Remove(id);
                if (_trackedFrame < 0) continue;
                Change = 1.0f;
                if (gone.Tracked) AddTracked(gone, gone, gone.Color);
                else UntrackedChange = 1.0f;
            }
            _staleStates.Clear();
            _trackedFrame = Time.frameCount;
        }

        // A spot's footprint is as wide as its cone, so a turn counts relative to the cone angle; a move counts relative
        // to a quarter of the range.
        private void Track(Light light)
        {
            var transform = light.transform;
            float outer = 0.5f * light.spotAngle * Mathf.Deg2Rad;
            var state = new LightState
            {
                Position = transform.position, Forward = transform.forward, Color = PhysicalColor(light),
                Type = light.type, Range = light.range, Frame = Time.frameCount,
                CosOuter = light.type == LightType.Spot ? Mathf.Cos(outer) : -1.0f,
                Softness = Mathf.Max(1e-4f, Mathf.Cos(0.5f * light.innerSpotAngle * Mathf.Deg2Rad) - Mathf.Cos(outer))
            };
            float change = _trackedFrame >= 0 ? 1.0f : 0.0f;
            bool known = _states.TryGetValue(light.GetEntityId(), out var previous);
            if (known)
            {
                float move = light.type == LightType.Directional ? 0.0f
                    : Vector3.Distance(previous.Position, state.Position) / Mathf.Max(light.range * 0.25f, 1e-3f);
                float turn = light.type == LightType.Point ? 0.0f
                    : Vector3.Angle(previous.Forward, state.Forward) / (light.type == LightType.Spot ? Mathf.Max(light.spotAngle, 1.0f) : 90.0f);
                Vector3 difference = previous.Color - state.Color;
                float brightest = Mathf.Max(MaxComponent(previous.Color), MaxComponent(state.Color));
                float fade = brightest > 0.0f
                    ? Mathf.Max(Mathf.Abs(difference.x), Mathf.Abs(difference.y), Mathf.Abs(difference.z)) / brightest : 0.0f;
                change = Mathf.Min(1.0f, Mathf.Max(move, turn, fade));
            }
            _states[light.GetEntityId()] = state;
            Change = Mathf.Max(Change, change);
            if (state.Tracked && _trackedFrame >= 0)
                AddTracked(state, known ? previous : state, known ? previous.Color : Vector3.zero);
            else
                UntrackedChange = Mathf.Max(UntrackedChange, change);
        }

        private void AddTracked(in LightState state, in LightState previous, Vector3 previousColor)
        {
            if (TrackedLights.Count == MaxTrackedLights)
            {
                UntrackedChange = Mathf.Max(UntrackedChange, state.Position != previous.Position || state.Forward != previous.Forward || state.Color != previousColor ? 1.0f : 0.0f);
                return;
            }
            float type = state.Type == LightType.Directional ? 2.0f : state.Type == LightType.Spot ? 1.0f : 0.0f;
            Vector3 color = state.Frame == Time.frameCount ? state.Color : Vector3.zero;
            TrackedLights.Add(new TrackedLight
            {
                PositionType = new Vector4(state.Position.x, state.Position.y, state.Position.z, type),
                DirectionRange = new Vector4(state.Forward.x, state.Forward.y, state.Forward.z, state.Range),
                ColorCosOuter = new Vector4(color.x, color.y, color.z, state.CosOuter),
                PreviousPositionSoftness = new Vector4(previous.Position.x, previous.Position.y, previous.Position.z, state.Softness),
                PreviousDirection = previous.Forward,
                PreviousColor = previousColor
            });
        }

        private static float MaxComponent(Vector3 v) => Mathf.Max(v.x, v.y, v.z);

        public bool HasDirectionalLights => DistantLights.Count > 0;

        public int GetTargetIndex(Light light) => _targetIndices.TryGetValue(light.GetEntityId(), out int index) ? index : 0;

        private void AddTarget(Light light, bool renderingLayers)
        {
            var target = PathTracingLightTarget.Everything;
            if (renderingLayers)
            {
                bool hasData = light.TryGetComponent(out UniversalAdditionalLightData data);
                target.RenderingLayers = hasData ? data.renderingLayers : unchecked((uint)light.renderingLayerMask);
                target.ShadowLayers = hasData && data.customShadowLayers ? data.shadowRenderingLayers : target.RenderingLayers;
            }
            _targetIndices.Add(light.GetEntityId(), Targets.Count);
            Targets.Add(target);
        }

        private static PolymorphicLightInfo ConvertPunctual(Light light, out PolymorphicLightInfoEx shaping)
        {
            float radius = light.TryGetComponent(out IllusionAdditionalLightData data) ? data.shapeRadius : 0;
            var intensity = PhysicalColor(light);
            var info = new PolymorphicLightInfo { Center = light.transform.position };
            if (radius > 0)
            {
                info.ColorTypeAndFlags = PathTracingLightPacking.TypeBits(PolymorphicLightType.Sphere);
                info.Scalars = PathTracingLightPacking.Half(radius);
                PathTracingLightPacking.PackColor(intensity / (Mathf.PI * radius * radius), ref info);
            }
            else
            {
                info.ColorTypeAndFlags = PathTracingLightPacking.TypeBits(PolymorphicLightType.Point);
                info.Direction1 = PathTracingLightPacking.PackDirection(light.transform.forward);
                info.Direction2 = PathTracingLightPacking.Halves(Mathf.PI, 0);
                PathTracingLightPacking.PackColor(intensity, ref info);
            }
            shaping = default;
            if (light.type == LightType.Spot)
            {
                float outer = 0.5f * light.spotAngle * Mathf.Deg2Rad;
                float inner = 0.5f * light.innerSpotAngle * Mathf.Deg2Rad;
                info.Direction2 = PathTracingLightPacking.Halves(outer, inner);
                info.ColorTypeAndFlags |= PathTracingLightPacking.ShapingBit;
                shaping.PrimaryAxis = PathTracingLightPacking.PackDirection(light.transform.forward);
                shaping.CosConeAngleAndSoftness = PathTracingLightPacking.Halves(Mathf.Cos(outer), Mathf.Max(0, Mathf.Cos(inner) - Mathf.Cos(outer)));
            }
            return info;
        }

        internal static Vector3 RectangleRadiance(Light light)
        {
            float dimmer = light.TryGetComponent(out IllusionAdditionalLightData data) ? data.lightDimmer : 1;
            return PhysicalColor(light) * dimmer;
        }

        internal static Vector3 PhysicalColor(Light light)
        {
            Color color = light.color.linear * light.intensity;
            if (GraphicsSettings.lightsUseColorTemperature && light.useColorTemperature)
                color *= Mathf.CorrelatedColorTemperatureToRGB(light.colorTemperature);
            return new Vector3(color.r, color.g, color.b) * Mathf.PI;
        }
    }
}
