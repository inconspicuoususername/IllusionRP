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
        /// <see cref="Change"/> without the motion of <see cref="BrightestSpot"/>.
        /// </summary>
        public float ChangeExceptSpotMotion { get; private set; }
        /// <summary>
        /// Where <see cref="BrightestSpot"/> was in the previous frame.
        /// </summary>
        public Vector3 SpotPreviousPosition { get; private set; }
        public Vector3 SpotPreviousForward { get; private set; }
        private readonly float[] _spotTurns = new float[8];
        private int _spotTurn;
        private EntityId _spotTurnLight;

        /// <summary>
        /// How far <see cref="BrightestSpot"/> turned over the last frames, in degrees.
        /// </summary>
        public float SpotSweep(int frames)
        {
            float sweep = 0.0f;
            for (int i = 0; i < Mathf.Min(frames, _spotTurns.Length); i++)
                sweep += _spotTurns[(_spotTurn - i + _spotTurns.Length) % _spotTurns.Length];
            return sweep;
        }
        /// <summary>
        /// The spot light with the highest intensity, or null.
        /// </summary>
        public Light BrightestSpot { get; private set; }
        private readonly Dictionary<EntityId, LightState> _states = new();
        private readonly List<EntityId> _staleStates = new();
        private int _trackedFrame = -1;

        private struct LightState
        {
            public Vector3 Position, Forward, PreviousPosition, PreviousForward;
            public Color Color;
            public float Motion;
            public int Frame;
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
            if (track) Change = 0.0f;
            float fade = 0.0f;
            foreach (var light in _sceneLights)
            {
                if (!light.isActiveAndEnabled || light.intensity <= 0)
                    continue;
                if (track) Change = Mathf.Max(Change, Track(light, ref fade));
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
            foreach (var id in _staleStates) _states.Remove(id);
            if (_staleStates.Count > 0 && _trackedFrame >= 0) Change = fade = 1.0f;
            _staleStates.Clear();
            ChangeExceptSpotMotion = fade;
            EntityId spot = BrightestSpot ? BrightestSpot.GetEntityId() : default;
            foreach (var state in _states)
            {
                if (BrightestSpot && state.Key == spot)
                {
                    SpotPreviousPosition = state.Value.PreviousPosition;
                    SpotPreviousForward = state.Value.PreviousForward;
                }
                else
                {
                    ChangeExceptSpotMotion = Mathf.Max(ChangeExceptSpotMotion, state.Value.Motion);
                }
            }
            if (spot != _spotTurnLight)
                System.Array.Clear(_spotTurns, 0, _spotTurns.Length);
            _spotTurnLight = spot;
            _spotTurn = (_spotTurn + 1) % _spotTurns.Length;
            _spotTurns[_spotTurn] = BrightestSpot ? Vector3.Angle(SpotPreviousForward, BrightestSpot.transform.forward) : 0.0f;
            _trackedFrame = Time.frameCount;
        }

        // A spot's footprint is as wide as its cone, so a turn counts relative to the cone angle; a move counts relative
        // to a quarter of the range.
        private float Track(Light light, ref float maxFade)
        {
            var transform = light.transform;
            var state = new LightState
            {
                Position = transform.position, Forward = transform.forward,
                PreviousPosition = transform.position, PreviousForward = transform.forward,
                Color = light.color * light.intensity, Frame = Time.frameCount
            };
            float change = _trackedFrame >= 0 ? 1.0f : 0.0f;
            if (_states.TryGetValue(light.GetEntityId(), out var previous))
            {
                float move = light.type == LightType.Directional ? 0.0f
                    : Vector3.Distance(previous.Position, state.Position) / Mathf.Max(light.range * 0.25f, 1e-3f);
                float turn = light.type == LightType.Point ? 0.0f
                    : Vector3.Angle(previous.Forward, state.Forward) / (light.type == LightType.Spot ? Mathf.Max(light.spotAngle, 1.0f) : 90.0f);
                Color difference = previous.Color - state.Color;
                float brightest = Mathf.Max(previous.Color.maxColorComponent, state.Color.maxColorComponent);
                float fade = brightest > 0.0f
                    ? Mathf.Max(Mathf.Abs(difference.r), Mathf.Abs(difference.g), Mathf.Abs(difference.b)) / brightest : 0.0f;
                change = Mathf.Min(1.0f, Mathf.Max(move, turn, fade));
                state.PreviousPosition = previous.Position;
                state.PreviousForward = previous.Forward;
                state.Motion = Mathf.Min(1.0f, Mathf.Max(move, turn));
                maxFade = Mathf.Max(maxFade, Mathf.Min(1.0f, fade));
            }
            else
            {
                maxFade = Mathf.Max(maxFade, change);
            }
            _states[light.GetEntityId()] = state;
            return change;
        }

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
