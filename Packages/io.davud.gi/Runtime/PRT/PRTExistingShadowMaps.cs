using System;
using System.Collections.Generic;
using Illusion.Rendering.AreaLights;
using Illusion.Rendering.Shadows;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace Illusion.Rendering.PRTGI
{
    internal static class PRTExistingShadowMaps
    {
        internal static void Append(PRTWorldLightSnapshot light, PRTRelightLightingSnapshot current, ContextContainer frameData,
            RenderGraph graph, bool fragmentBias, List<PRTShadowFaceGpu> output)
        {
            bool sameEpoch = false;
            foreach (var candidate in current.Lights)
                if (candidate.LightId == light.LightId && candidate.Gpu.VisibilityEpoch == light.Gpu.VisibilityEpoch)
                    sameEpoch = true;
            if (!sameEpoch || !light.Source) return;
            var camera = frameData.Get<UniversalCameraData>();
            var lightData = frameData.Get<UniversalLightData>();
            var resources = frameData.Get<UniversalResourceData>();
            var shadowData = frameData.Get<UniversalShadowData>();
            var areaShadowData = frameData.Get<AreaLightFrameData>();
            
            int visibleIndex = -1;
            for (int i = 0; i < lightData.visibleLights.Length; i++)
                if (lightData.visibleLights[i].light == light.Source) { visibleIndex = i; break; }
            
            if (visibleIndex < 0) return;
            if (visibleIndex == lightData.mainLightIndex && resources.mainShadowsTexture.IsValid())
            {
                var pass = UniversalRenderingUtility.GetMainLightShadowCasterPass(camera, shadowData);
                if (pass == null || pass.IsEmptyShadowmap) return;
                int count = pass.CascadeCount;
                var slices = pass.CascadeSlices;
                var desc = graph.GetTextureDesc(resources.mainShadowsTexture);
                for (int i = 0; i < count; i++)
                {
                    var sphere = slices[i].splitData.cullingSphere;
                    sphere.w *= sphere.w;
                    if (sphere.w <= 0) continue;
                    var face = Face(slices[i], desc.width, desc.height, sphere, PRTShadowFaceSource.MainLight, (uint)i);
                    if (fragmentBias)
                    {
                        var visible = lightData.visibleLights[visibleIndex];
                        face.ReceiverBias = ShadowReceiverData.GetBias(visible.light,
                            slices[i].projectionMatrix, slices[i].resolution, false);
                    }
                    output.Add(face);
                }
            }
            else if (areaShadowData.ShadowAtlas.IsValid() && lightData.visibleLights[visibleIndex].light.type == LightType.Rectangle)
            {
                AppendAreaLight(areaShadowData, visibleIndex, output);
            }
            else if (resources.additionalShadowsTexture.IsValid())
            {
                var pass = UniversalRenderingUtility.GetAdditionalLightsShadowCasterPass(camera, shadowData);
                if (pass == null || pass.IsEmptyShadowmap) return;
                var mapping = pass.VisibleLightIndexToAdditionalLightIndex;
                var casting = pass.VisibleLightIndexToIsCastingShadows;
                if (visibleIndex >= mapping.Length || visibleIndex >= casting.Length || !casting[visibleIndex]) return;
                int index = mapping[visibleIndex];
                var parameters = pass.AdditionalLightIndexToShadowParams;
                if (index < 0 || index >= parameters.Length || parameters[index].x <= 0 || parameters[index].w < 0) return;
                var matrices = pass.ShadowSliceIndexToWorldShadowMatrix;
                var slices = pass.ShadowSlices;
                int first = (int)parameters[index].w;
                int count = light.Gpu.PositionType.w == 1 ? 6 : 1;
                if (first + count > slices.Length || first + count > matrices.Length) return;
                var desc = graph.GetTextureDesc(resources.additionalShadowsTexture);
                for (int i = 0; i < count; i++)
                {
                    var face = Face(slices[first + i], desc.width, desc.height, new Vector4(0, 0, 0, -1), PRTShadowFaceSource.AdditionalLight, (uint)i);
                    face.WorldToShadow = matrices[first + i];
                    if (fragmentBias)
                    {
                        var visible = lightData.visibleLights[visibleIndex];
                        face.ReceiverBias = ShadowReceiverData.GetBias(visible.light,
                            slices[first + i].projectionMatrix, slices[first + i].resolution, true);
                    }
                    output.Add(face);
                }
            }
        }

        // One face for a light with a single map, five for one that covers everything in front of it.
        private static void AppendAreaLight(AreaLightFrameData areaShadowData, int visibleIndex, List<PRTShadowFaceGpu> output)
        {
            for (int i = 0; i < areaShadowData.ShadowRequestCount; i++)
            {
                ref readonly var request = ref areaShadowData.ShadowRequests[i];
                if (request.lightIndex != visibleIndex) continue;

                if (!areaShadowData.Atlas.HasBlurredEVSM())
                {
                    Debug.LogWarning("Atlas does not have blurredEVSM (high quality). PRT will not render indirect shadows.");
                    return;
                }

                output.Add(AreaLightFace(request, areaShadowData.Atlas));
            }
        }

        private static PRTShadowFaceGpu AreaLightFace(in HDShadowRequest request, AreaLightShadowAtlas atlas)
        {
            Rect tile = request.dynamicAtlasViewport;
            float width = atlas.width, height = atlas.height;

            // Maps the projection's -1..1 to 0..1, and that to this map's place in the atlas.
            const float remap = 0.5f;
            var ndcToTile = Matrix4x4.TRS(new Vector3(remap, remap, 0), Quaternion.identity, new Vector3(remap, remap, 1));
            var tileToAtlas = Matrix4x4.TRS(new Vector3(tile.x / width, tile.y / height, 0), Quaternion.identity,
                new Vector3(tile.width / width, tile.height / height, 1));
            var gpuProjection = HDShadowUtils.GetGPUProjectionMatrix(
                request.cullingSplit.projection, invertY: false, reverseZ: SystemInfo.usesReversedZBuffer);

            // Pixels at the edge that the blur spoils. Slightly less than the whole border for five maps, so that
            // neighbouring faces overlap by a pixel and no surfel falls between them.
            bool singleMap = request.faceCount == 1;
            float insetMin = singleMap ? 1 + Math.Min(4, request.evsmParams.w) * 4.0f : request.faceBorder - 1;
            float insetMax = singleMap ? insetMin * 0.5f : insetMin;

            return new PRTShadowFaceGpu
            {
                WorldToShadow = tileToAtlas * ndcToTile * gpuProjection * request.cullingSplit.view,
                AtlasRect = new Vector4((tile.xMin + insetMin) / width, (tile.yMin + insetMin) / height,
                    (tile.xMax - insetMax) / width, (tile.yMax - insetMax) / height),
                EVSMParams = request.evsmParams,
                Sphere = new Vector4(0, 0, 0, -1),
                Source = singleMap ? PRTShadowFaceSource.AreaLightCone : PRTShadowFaceSource.AreaLightFace,
                Face = (uint)request.cullingSplit.splitIndex
            };
        }

        private static PRTShadowFaceGpu Face(ShadowSliceData slice, int width, int height,
            Vector4 sphere, uint source, uint face)
        {
            return new PRTShadowFaceGpu
            {
                WorldToShadow = slice.shadowTransform,
                AtlasRect = new Vector4((slice.offsetX + 0.5f) / width, (slice.offsetY + 0.5f) / height,
                    (slice.offsetX + slice.resolution - 0.5f) / width, (slice.offsetY + slice.resolution - 0.5f) / height),
                Sphere = sphere, Source = source, Face = face
            };
        }
    }
}
