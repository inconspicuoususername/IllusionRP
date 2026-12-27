using System;
using System.Collections.Generic;
using Illusion.Rendering.AreaLights;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;

namespace Illusion.Rendering.PRTGI
{
    internal sealed class PRTWorldLightCollector
    {
        private readonly Dictionary<EntityId, (int hash, uint epoch)> _epochs = new();
        private readonly HashSet<EntityId> _reportedCookies = new();
        private uint _nextEpoch;

        internal PRTRelightLightingSnapshot Capture(PRTProbeVolumeAsset asset, bool enableShadows, bool fragmentBias)
        {
            var bounds = asset.GeometryBounds;
            var sceneLights = Object.FindObjectsByType<Light>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
            var lights = new List<PRTWorldLightSnapshot>();
            var pipeline = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
            bool useLayers = pipeline && pipeline.useRenderingLayers;
            foreach (var light in sceneLights)
            {
                if (!light.isActiveAndEnabled || !light.gameObject.scene.IsValid()) continue;
                if (light.type == LightType.Rectangle)
                {
                    if (TryCaptureRectangle(light, enableShadows, useLayers, out var rectangle) && rectangle.Gpu.Reaches(bounds))
                        lights.Add(rectangle);
                    continue;
                }
                if (light.type != LightType.Directional && light.type != LightType.Point && light.type != LightType.Spot) continue;
                if (light.type != LightType.Directional && (light.range <= 0 || bounds.SqrDistance(light.transform.position) > light.range * light.range)) continue;
                if (light.cookie && _reportedCookies.Add(light.GetEntityId()))
                    IllusionLog.Warning($"PRT: World relight does not evaluate the cookie on '{light.name}'.", light);
                var matrix = Matrix4x4.TRS(light.transform.position, light.transform.rotation, Vector3.one);
                UniversalRenderPipeline.GetLightAttenuationAndSpotDirection(light.type, light.range, matrix,
                    light.spotAngle, light.innerSpotAngle, out var attenuation, out _);
                uint renderingLayers = uint.MaxValue;
                uint shadowLayers = uint.MaxValue;
                bool hasData = light.TryGetComponent(out UniversalAdditionalLightData additional);
                if (useLayers)
                {
                    renderingLayers = hasData ? additional.renderingLayers : unchecked((uint)light.renderingLayerMask);
                    shadowLayers = hasData && additional.customShadowLayers ? additional.shadowRenderingLayers : renderingLayers;
                }
                Color color = FinalColor(light) * light.bounceIntensity;
                float biasScale = 1;
                if (pipeline.supportsSoftShadows && light.shadows == LightShadows.Soft)
                {
                    var quality = hasData ? additional.softShadowQuality : SoftShadowQuality.Medium;
                    biasScale = quality == SoftShadowQuality.High ? 3.5f : quality == SoftShadowQuality.Low ? 1.5f : 2.5f;
                }
                Vector3 position = light.transform.position;
                Vector3 direction = -light.transform.forward;
                lights.Add(new PRTWorldLightSnapshot
                {
                    Source = light,
                    LightId = light.GetEntityId(),
                    LocalToWorld = matrix,
                    ShadowLayers = shadowLayers,
                    ShadowNear = light.shadowNearPlane,
                    DepthBias = (hasData && !additional.usePipelineSettings ? light.shadowBias : pipeline.shadowDepthBias) * biasScale,
                    NormalBias = (hasData && !additional.usePipelineSettings ? light.shadowNormalBias : pipeline.shadowNormalBias) * biasScale,
                    SpotAngle = light.spotAngle,
                    CastsShadows = ShouldUseShadows(light, enableShadows),
                    Gpu = new PRTWorldLightGpu
                    {
                        PositionType = new Vector4(position.x, position.y, position.z, Type(light.type)),
                        DirectionRange = new Vector4(direction.x, direction.y, direction.z, light.range),
                        ColorShadowStrength = new Vector4(color.r, color.g, color.b, light.shadowStrength),
                        Attenuation = attenuation,
                        RenderingLayers = renderingLayers,
                        ObjectLayers = unchecked((uint)light.cullingMask),
                        Flags = GetFlags(light, enableShadows, useLayers)
                    }
                });
            }
            lights.Sort(static (a, b) => a.LightId.CompareTo(b.LightId));
            for (int i = 0; i < lights.Count; i++)
            {
                var item = lights[i];
                var id = item.LightId;
                int shadowHash = HashCode.Combine(fragmentBias, item.LocalToWorld, item.ShadowLayers,
                    item.Gpu.ObjectLayers, item.ShadowNear, item.DepthBias, item.NormalBias,
                    HashCode.Combine(item.Gpu.PositionType.w, item.SpotAngle, item.Gpu.DirectionRange.w, item.CastsShadows, item.Gpu.RightHalfWidth.w, item.Gpu.UpHalfHeight.w));
                if (!_epochs.TryGetValue(id, out var previous) || previous.hash != shadowHash)
                {
                    // Cached visibility stores 24 epoch bits and reserves 0 for empty entries.
                    _nextEpoch = (_nextEpoch + 1) & 0xFFFFFFu;
                    if (_nextEpoch == 0) _nextEpoch = 1;
                    previous = (shadowHash, _nextEpoch);
                    _epochs[id] = previous;
                }
                item.Gpu.VisibilityEpoch = previous.epoch;
                lights[i] = item;
            }
            float sceneTime = Application.isPlaying ? Time.time : Time.realtimeSinceStartup;
            return new PRTRelightLightingSnapshot(sceneTime, lights.ToArray());
        }

        /// <summary>
        /// Captures a rectangle area light. It never casts shadows here: PRT only reads URP's shadow maps, and area
        /// shadows live in a separate per-camera atlas. Barn doors are ignored as well.
        /// </summary>
        /// <returns>False when the light adds no diffuse light.</returns>
        private bool TryCaptureRectangle(Light light, bool enableShadows, bool useLayers, out PRTWorldLightSnapshot snapshot)
        {
            snapshot = default;
            bool hasAreaData = light.TryGetComponent(out IllusionAdditionalLightData areaData);
            float dimmer = !hasAreaData ? 1 : areaData.affectDiffuse ? areaData.lightDimmer : 0;
            if (light.range <= 0 || dimmer <= 0) return false;
            if (hasAreaData && areaData.areaLightCookie && _reportedCookies.Add(light.GetEntityId()))
                IllusionLog.Warning($"PRT: World relight does not evaluate the cookie on '{light.name}'.", light);

            uint renderingLayers = uint.MaxValue;
            if (useLayers)
            {
                renderingLayers = light.TryGetComponent(out UniversalAdditionalLightData additional)
                    ? additional.renderingLayers : unchecked((uint)light.renderingLayerMask);
            }

            var transform = light.transform;
            Vector3 position = transform.position, direction = -transform.forward, right = transform.right, up = transform.up;
            Vector2 halfSize = light.areaSize * 0.5f;
            Color color = FinalColor(light) * (light.bounceIntensity * dimmer);
            AreaLightManager.GetRangeAttenuation(light.range, !hasAreaData || areaData.applyRangeAttenuation,
                out float rangeScale, out float rangeBias);
            snapshot = new PRTWorldLightSnapshot
            {
                Source = light,
                LightId = light.GetEntityId(),
                LocalToWorld = Matrix4x4.TRS(position, transform.rotation, Vector3.one),
                CastsShadows = ShouldUseShadows(light, enableShadows),
                Gpu = new PRTWorldLightGpu
                {
                    PositionType = new Vector4(position.x, position.y, position.z, PRTWorldLightType.Rectangle),
                    DirectionRange = new Vector4(direction.x, direction.y, direction.z, light.range),
                    ColorShadowStrength = new Vector4(color.r, color.g, color.b, 1),
                    Attenuation = new Vector4(rangeScale, rangeBias, 0, 0),
                    RightHalfWidth = new Vector4(right.x, right.y, right.z, halfSize.x),
                    UpHalfHeight = new Vector4(up.x, up.y, up.z, halfSize.y),
                    RenderingLayers = renderingLayers,
                    ObjectLayers = unchecked((uint)light.cullingMask),
                    Flags = GetFlags(light, enableShadows, useLayers)
                },
            };

            if (hasAreaData)
            {
                snapshot.Gpu.ColorShadowStrength.w = areaData.shadowDimmer;
                // snapshot.Gpu.EVSMParams = new Vector4(areaData.evsmExponent * log2e, areaData.evsmLightLeakBias, areaData.evsmVarianceBias, areaData.evsmBlurPasses),
                snapshot.ShadowNear = areaData.shadowNearPlane;
                // Part of what decides whether cached shadows are still valid. Five maps have no cone, so any value
                // outside the cone's range tells them apart.
                snapshot.SpotAngle = areaData.useFiveShadowMaps ? 0 : areaData.areaLightShadowCone;
            }
            return true;
        }

        private static float Type(LightType type) => type switch
        {
            LightType.Directional => PRTWorldLightType.Directional,
            LightType.Point => PRTWorldLightType.Point,
            LightType.Spot => PRTWorldLightType.Spot,
            LightType.Rectangle => PRTWorldLightType.Rectangle,
            _ => throw new ArgumentOutOfRangeException($"Attempted to use light of unknown type, {nameof(type)}", type, null)
        };

        private static PRTWorldLightGpu.PRTLightFlags GetFlags(Light light, bool enableShadows, bool useLayers)
        {
            return (enableShadows && light.shadows != LightShadows.None && light.shadowStrength > 0
                       ? PRTWorldLightGpu.PRTLightFlags.DoShadowing
                       : 0u)
                   | (useLayers ? PRTWorldLightGpu.PRTLightFlags.UsingRenderingLayers : 0u);
        }

        private static bool ShouldUseShadows(Light light, bool enableShadows)
        {
            return enableShadows && light.shadows != LightShadows.None && light.shadowStrength > 0;
        }

        private static Color FinalColor(Light light)
        {
            Color color;
            if (GraphicsSettings.lightsUseLinearIntensity)
            {
                color = light.color.linear * light.intensity;
                if (light.useColorTemperature)
                    color *= Mathf.CorrelatedColorTemperatureToRGB(light.colorTemperature);
            }
            else color = (light.color * light.intensity).linear;
            return QualitySettings.activeColorSpace == ColorSpace.Linear ? color : color.gamma;
        }
    }
}
