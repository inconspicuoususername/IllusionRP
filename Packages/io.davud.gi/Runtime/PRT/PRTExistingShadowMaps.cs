using System;
using System.Collections.Generic;
using System.Linq;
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
                    var face = Face(slices[i], desc.width, desc.height, sphere, 1, (uint)i);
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
                var atlas = areaShadowData.Atlas;
                HDShadowRequest? request = null;

                for (int i = 0; i < areaShadowData.ShadowRequestCount; i++)
                {
                    var req = areaShadowData.ShadowRequests[i];
                    if (req.lightIndex == visibleIndex)
                    {
                        request = req;
                        break;
                    }
                }
                
                if (request == null)
                {
                    // Debug.LogWarning($"Area light shadow request not found for index ${visibleIndex}");
                    return;
                }

                if (!atlas.HasBlurredEVSM())
                {
                    Debug.LogWarning("Atlas does not have blurredEVSM (high quality). PRT will not render indirect shadows.");
                    return;
                }

                var shadowRequest = request.Value;
                var atlasTileViewport = shadowRequest.dynamicAtlasViewport;

                var tileOffsetX =
                    atlasTileViewport.x;
                var tileOffsetY =
                    atlasTileViewport.y;

                var tileW = atlasTileViewport.width;
                var tileH = atlasTileViewport.height;

                var tileRectInset = (1 + Math.Min(4, shadowRequest.evsmParams.w) * 4.0f);

                var atlasWidth = areaShadowData.Atlas.width;
                var atlasHeight = areaShadowData.Atlas.height;
                
                // create shadow transform
                var tileScaleFactorX = atlasTileViewport.width / atlasWidth;
                var tileScaleFactorY = atlasTileViewport.height / atlasHeight;

                var tileOffsetFactorX = atlasTileViewport.x / atlasWidth;
                var tileOffsetFactorY =  atlasTileViewport.y / atlasHeight;

                var remapCoef = 0.5f; //coef that remaps -1..1 to 0..1

                var ndcTile = Matrix4x4.TRS(
                    new Vector3(remapCoef, remapCoef, 0),
                    Quaternion.identity,
                    new Vector3(remapCoef, remapCoef, 1)
                );
                
                // transform rotate scale mat4
                var tileAtlas = Matrix4x4.TRS(
                    new Vector3(tileOffsetFactorX, tileOffsetFactorY, 0),
                    Quaternion.identity,
                    new Vector3(tileScaleFactorX, tileScaleFactorY, 1)
                );
                
                var split = shadowRequest.cullingSplit;
                var gpuProjection = HDShadowUtils.GetGPUProjectionMatrix(
                    split.projection, invertY: false, reverseZ: SystemInfo.usesReversedZBuffer);
                var view = split.view;
                
                var shadowFace = new PRTShadowFaceGpu
                {
                    WorldToShadow = tileAtlas * ndcTile * gpuProjection * view,
                    AtlasRect = new Vector4(
                        (tileOffsetX + tileRectInset) / atlasWidth, 
                        (tileOffsetY + tileRectInset) / atlasHeight,
                        (tileOffsetX + tileW - tileRectInset  * 0.5f) / atlasWidth, 
                        (tileOffsetY + tileH - tileRectInset  * 0.5f) / atlasHeight
                    ),
                    EVSMParams = shadowRequest.evsmParams,
                    Sphere =  new Vector4(0, 0, 0, -1), 
                    Source = 3, 
                    Face = 0
                };
                output.Add(shadowFace);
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
                    var face = Face(slices[first + i], desc.width, desc.height, new Vector4(0, 0, 0, -1), 2, (uint)i);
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
