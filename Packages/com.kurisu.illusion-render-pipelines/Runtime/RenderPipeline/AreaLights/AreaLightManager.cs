using System;
using Unity.Collections.LowLevel.Unsafe;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Illusion.Rendering.AreaLights
{
    // Reference: UnityEngine.Rendering.HighDefinition.HDUtils (distance fade helpers)
    internal static class HDUtils
    {
        internal static void GetScaleAndBiasForLinearDistanceFade(float fadeDistance, out float scale, out float bias)
        {
            // Fade with distance calculation is just a linear fade from 90% of fade distance to fade distance. 90% arbitrarily chosen but should work well enough.
            float distanceFadeNear = 0.9f * fadeDistance;
            scale = 1.0f / (fadeDistance - distanceFadeNear);
            bias = -distanceFadeNear / (fadeDistance - distanceFadeNear);
        }

        /// <summary>
        /// Compute the linear fade distance
        /// </summary>
        /// <param name="distanceToCamera">Distance from the object to fade from the camera</param>
        /// <param name="fadeDistance">Distance at witch the object is totally faded</param>
        /// <returns>Computed fade factor</returns>
        internal static float ComputeLinearDistanceFade(float distanceToCamera, float fadeDistance)
        {
            float scale;
            float bias;
            GetScaleAndBiasForLinearDistanceFade(fadeDistance, out scale, out bias);

            return 1.0f - Mathf.Clamp01(distanceToCamera * scale + bias);
        }
    }

    /// <summary>
    /// Builds the per camera rectangle light and shadow request data consumed by the area light shaders.
    /// </summary>
    // Reference: HDGpuLightsBuilder (Jobs.cs ConvertLightToGPUFormat) + HDShadowManager request / GPU data preparation
    internal sealed class AreaLightManager : IDisposable
    {
        public const int k_MaxAreaLights = 16;
        // Enough for every light to use five shadow maps.
        public const int k_MaxShadowRequests = k_MaxAreaLights * AreaLightShadowFaces.Count;

        readonly AreaLightData[] m_LightDatas = new AreaLightData[k_MaxAreaLights];
        readonly HDShadowRequest[] m_ShadowRequests = new HDShadowRequest[k_MaxShadowRequests];
        readonly IllusionAdditionalLightData[] m_ShadowRequestLightDatas = new IllusionAdditionalLightData[k_MaxShadowRequests];
        readonly HDShadowData[] m_ShadowDatas = new HDShadowData[k_MaxShadowRequests];
        readonly Texture[] m_LightCookies = new Texture[k_MaxAreaLights];

        ComputeBuffer m_LightDataBuffer;
        ComputeBuffer m_ShadowDataBuffer;

        public readonly AreaLightShadowAtlas atlas = new();

        public ShaderVariablesAreaLights shaderVariables;

        public int lightCount { get; private set; }
        public int shadowRequestCount { get; private set; }
        public bool hasCookies { get; private set; }
        public HDShadowRequest[] shadowRequests => m_ShadowRequests;
        public AreaLightData[] lightDatas => m_LightDatas;
        public HDShadowData[] shadowDatas => m_ShadowDatas;
        public ComputeBuffer lightDataBuffer => m_LightDataBuffer;
        public ComputeBuffer shadowDataBuffer => m_ShadowDataBuffer;

        public AreaLightManager()
        {
            m_LightDataBuffer = new ComputeBuffer(k_MaxAreaLights, UnsafeUtility.SizeOf<AreaLightData>());
            m_ShadowDataBuffer = new ComputeBuffer(k_MaxShadowRequests, UnsafeUtility.SizeOf<HDShadowData>());
        }

        public void Dispose()
        {
            CoreUtils.SafeRelease(m_LightDataBuffer);
            CoreUtils.SafeRelease(m_ShadowDataBuffer);
            m_LightDataBuffer = null;
            m_ShadowDataBuffer = null;
        }

        public void Clear()
        {
            lightCount = 0;
            shadowRequestCount = 0;
            atlas.ClearRequests();
            hasCookies = false;
            Array.Clear(m_LightCookies, 0, m_LightCookies.Length);
            shaderVariables._AreaLightCount = 0;
        }

        private static Vector3 GetLightColor(in VisibleLight light) => new Vector3(light.finalColor.r, light.finalColor.g, light.finalColor.b);

        private static uint GetLightLayer(Light light)
        {
            if (light.TryGetComponent(out UniversalAdditionalLightData additionalLightData))
                return additionalLightData.renderingLayers;
            return unchecked((uint)light.renderingLayerMask);
        }

        // URP style: the additional data component is created on demand.
        private static IllusionAdditionalLightData GetOrAddAdditionalLightData(Light light)
        {
            if (!light.TryGetComponent(out IllusionAdditionalLightData additionalLightData))
                additionalLightData = light.gameObject.AddComponent<IllusionAdditionalLightData>();
            return additionalLightData;
        }

        // Buffer uploads happen on the command buffer of the globals pass, never inside a native render pass.
        public void UploadBuffers(CommandBuffer cmd)
        {
            if (lightCount > 0)
                cmd.SetBufferData(m_LightDataBuffer, m_LightDatas, 0, 0, lightCount);
            if (shadowRequestCount > 0)
                cmd.SetBufferData(m_ShadowDataBuffer, m_ShadowDatas, 0, 0, shadowRequestCount);
        }

        public void PrepareLights(UniversalCameraData cameraData, UniversalLightData lightData, AreaLighting settings,
            HDAreaShadowFilteringQuality areaShadowFilteringQuality, bool supportsShadows, AreaLightCookieManager cookieManager)
        {
            Clear();

            int atlasResolution = (int)settings.shadowAtlasResolution.value;
            var blurAlgorithm = areaShadowFilteringQuality == HDAreaShadowFilteringQuality.High
                ? AreaLightShadowAtlas.BlurAlgorithm.None
                : AreaLightShadowAtlas.BlurAlgorithm.EVSM;
            atlas.InitAtlas(atlasResolution, atlasResolution, settings.shadowAtlasDepthBits.value, blurAlgorithm, "Area Light Shadow Map Atlas");

            int maxShadowResolution = Mathf.Min((int)settings.maxShadowResolution.value, atlasResolution);
            int maxShadowRequests = Mathf.Min(settings.maxShadowRequests.value, k_MaxShadowRequests);
            Vector3 cameraPos = cameraData.worldSpaceCameraPos;
            bool usesReversedZBuffer = SystemInfo.usesReversedZBuffer;
            var visibleLights = lightData.visibleLights;

            if (cookieManager != null)
            {
                for (int lightIndex = 0; lightIndex < visibleLights.Length; lightIndex++)
                {
                    VisibleLight visibleLight = visibleLights[lightIndex];
                    if (visibleLight.lightType != LightType.Rectangle || !visibleLight.light)
                        continue;

                    cookieManager.ReserveSpace(GetOrAddAdditionalLightData(visibleLight.light).areaLightCookie);
                }

                cookieManager.LayoutIfNeeded();
            }

            for (int lightIndex = 0; lightIndex < visibleLights.Length; lightIndex++)
            {
                VisibleLight visibleLight = visibleLights[lightIndex];
                if (visibleLight.lightType != LightType.Rectangle)
                    continue;

                Light light = visibleLight.light;
                if (!light)
                    continue;

                if (lightCount >= k_MaxAreaLights)
                    break;

                IllusionAdditionalLightData lightRenderData = GetOrAddAdditionalLightData(light);
                float distanceToCamera = (visibleLight.GetPosition() - cameraPos).magnitude;
                float lightDistanceFade = HDUtils.ComputeLinearDistanceFade(distanceToCamera, lightRenderData.fadeDistance);

                bool contributesToLighting = (lightRenderData.lightDimmer > 0) && (lightRenderData.affectDiffuse || lightRenderData.affectSpecular);
                contributesToLighting = contributesToLighting && (lightDistanceFade > 0);
                if (!contributesToLighting)
                    continue;

                AreaLightData gpuLightData = default;
                ConvertLightToGPUFormat(light, visibleLight, lightRenderData, lightDistanceFade, distanceToCamera, ref gpuLightData);

                Texture cookie = lightRenderData.areaLightCookie;
                if (cookieManager != null && cookie != null
                    && cookie.width >= AreaLightCookieManager.k_MinCookieSize && cookie.height >= AreaLightCookieManager.k_MinCookieSize)
                {
                    gpuLightData.cookieMode = CookieMode.Clamp;
                    m_LightCookies[lightCount] = cookie;
                    hasCookies = true;
                }

                if (supportsShadows && light.shadows != LightShadows.None)
                {
                    int faceCount = GetShadowFaceCount(light, lightRenderData, maxShadowRequests - shadowRequestCount);
                    if (faceCount > 0)
                    {
                        gpuLightData.shadowIndex = shadowRequestCount;
                        gpuLightData.shadowFaceCount = faceCount;
                        ReserveShadowRequests(lightIndex, lightRenderData, faceCount, maxShadowResolution);
                    }
                }

                m_LightDatas[lightCount++] = gpuLightData;
            }

            // Assign a position to all the shadows in the atlas, and scale shadows if needed
            atlas.Layout();

            for (int requestIndex = 0; requestIndex < shadowRequestCount; requestIndex++)
            {
                ref HDShadowRequest shadowRequest = ref m_ShadowRequests[requestIndex];
                IllusionAdditionalLightData lightRenderData = m_ShadowRequestLightDatas[requestIndex];
                VisibleLight visibleLight = visibleLights[shadowRequest.lightIndex];

                shadowRequest.dynamicAtlasViewport = atlas.GetViewport(requestIndex);
                Vector2 viewportSize = shadowRequest.dynamicAtlasViewport.size;
                bool singleMap = shadowRequest.faceCount == 1;
                // The five maps already see everything in front of the light from its center.
                float forwardOffset = singleMap
                    ? IllusionAdditionalLightData.GetAreaLightOffsetForShadows(visibleLight.areaSize, lightRenderData.areaLightShadowCone)
                    : 0.0f;

                Matrix4x4 view;
                Matrix4x4 deviceProjectionYFlip;
                Matrix4x4 projection;
                Matrix4x4 invViewProjection;
                Vector4 deviceProjection;
                ShadowSplitData splitData;

                if (singleMap)
                {
                    HDShadowUtils.ExtractRectangleAreaLightData(visibleLight, forwardOffset, lightRenderData.areaLightShadowCone,
                        lightRenderData.shadowNearPlane, visibleLight.areaSize, viewportSize, lightRenderData.normalBias, usesReversedZBuffer,
                        out view, out invViewProjection, out projection,
                        out deviceProjection, out deviceProjectionYFlip,
                        out splitData);
                }
                else
                {
                    shadowRequest.faceBorder = AreaLightShadowFaces.GetBorder(viewportSize.x, atlas.HasBlurredEVSM(), lightRenderData.evsmBlurPasses);
                    HDShadowUtils.ExtractAreaLightFaceData(visibleLight, shadowRequest.cullingSplit.splitIndex,
                        lightRenderData.shadowNearPlane, viewportSize.x, shadowRequest.faceBorder, usesReversedZBuffer,
                        out view, out invViewProjection, out projection,
                        out deviceProjection, out deviceProjectionYFlip,
                        out splitData);
                }

                ref HDShadowCullingSplit hdSplit = ref shadowRequest.cullingSplit;
                hdSplit.view = view;
                hdSplit.deviceProjectionMatrix = default;
                hdSplit.deviceProjectionYFlip = deviceProjectionYFlip;
                hdSplit.projection = projection;
                hdSplit.invViewProjection = invViewProjection;
                hdSplit.deviceProjection = deviceProjection;
                hdSplit.cullingSphere = splitData.cullingSphere;
                hdSplit.viewportSize = viewportSize;
                hdSplit.forwardOffset = forwardOffset;
                shadowRequest.splitData = splitData;

                HDGpuLightsBuilder.SetAreaRequestSettings(ref shadowRequest, visibleLight, forwardOffset, cameraPos,
                    invViewProjection, projection, viewportSize, shadowRequest.lightIndex,
                    areaShadowFilteringQuality, lightRenderData, 0);

                m_ShadowDatas[requestIndex] = atlas.CreateShadowData(ref shadowRequest);
            }

            shaderVariables._AreaLightCount = lightCount;
            shaderVariables._AreaShadowAtlasSize = new Vector4(atlas.width, atlas.height, 1.0f / atlas.width, 1.0f / atlas.height);
            shaderVariables._CachedAreaShadowAtlasSize = shaderVariables._AreaShadowAtlasSize;
            shaderVariables._CookieAtlasSize = cookieManager != null ? cookieManager.GetCookieAtlasSize() : Vector4.zero;
            shaderVariables._CookieAtlasData = cookieManager != null ? cookieManager.GetCookieAtlasDatas() : Vector4.zero;
        }

        // Five maps only when all of them fit: a light missing some would be unshadowed in those directions.
        private static int GetShadowFaceCount(Light light, IllusionAdditionalLightData lightRenderData, int availableRequests)
        {
            if (!lightRenderData.useFiveShadowMaps)
                return Mathf.Min(1, availableRequests);
            if (availableRequests >= AreaLightShadowFaces.Count)
                return AreaLightShadowFaces.Count;

            IllusionLog.WarningOnce("AreaLightShadowMapBudget", $"Area Lights: Not enough shadow maps left for the five of '{light.name}', it uses its shadow cone instead. Raise Max Shadow Requests on the Area Lighting volume.");
            return Mathf.Min(1, availableRequests);
        }

        private void ReserveShadowRequests(int lightIndex, IllusionAdditionalLightData lightRenderData, int faceCount, int maxShadowResolution)
        {
            int resolution = Mathf.Min(lightRenderData.shadowResolution, maxShadowResolution);
            for (int face = 0; face < faceCount; face++)
            {
                int requestIndex = atlas.ReserveResolution(new Vector2(resolution, resolution));
                ref HDShadowRequest shadowRequest = ref m_ShadowRequests[requestIndex];
                shadowRequest.InitDefault();
                shadowRequest.lightIndex = lightIndex;
                shadowRequest.faceCount = faceCount;
                shadowRequest.cullingSplit.splitIndex = face;
                m_ShadowRequestLightDatas[requestIndex] = lightRenderData;
                shadowRequestCount++;
            }
        }

        // Runs before UploadBuffers on the same command buffer, the atlas blits need a command buffer outside native render passes.
        public void FetchCookies(CommandBuffer cmd, AreaLightCookieManager cookieManager)
        {
            for (int i = 0; i < lightCount; i++)
            {
                if (m_LightCookies[i] != null)
                    m_LightDatas[i].cookieScaleOffset = cookieManager.FetchAreaCookie(cmd, m_LightCookies[i]);
            }
        }

        /// <summary>
        /// Computes the scale and bias that the shaders' PillowWindowing uses to fade a rectangle light over its range.
        /// </summary>
        /// <param name="fade">False keeps the light at full strength up to its range, where it cuts off.</param>
        internal static void GetRangeAttenuation(float range, bool fade, out float scale, out float bias)
        {
            if (fade)
            {
                scale = 1.0f / (range * range);
                bias = 1.0f;
                return;
            }

            // Solve f(x) = b - (a * x)^2 where x = (d/r)^2.
            // f(0) = huge -> b = huge.
            // f(1) = 0    -> huge - a^2 = 0 -> a = sqrt(huge).
            const float hugeValue = 16777216.0f;
            const float sqrtHuge = 4096.0f;
            scale = sqrtHuge / (range * range);
            bias = hugeValue;
        }

        // Reference: HDGpuLightsBuilder.CreateGpuLightDataJob.ConvertLightToGPUFormat, rectangle light path
        private static void ConvertLightToGPUFormat(Light light, in VisibleLight visibleLight, IllusionAdditionalLightData lightRenderData,
            float lightDistanceFade, float distanceToCamera, ref AreaLightData lightData)
        {
            lightData.lightLayers = GetLightLayer(light);
            lightData.lightType = GPULightType.Rectangle;

            var visibleLightAxisAndPosition = visibleLight.GetAxisAndPosition();
            lightData.positionRWS = visibleLightAxisAndPosition.Position;
            lightData.range = visibleLight.range;

            GetRangeAttenuation(visibleLight.range, lightRenderData.applyRangeAttenuation,
                out lightData.rangeAttenuationScale, out lightData.rangeAttenuationBias);

            float shapeWidthVal = visibleLight.areaSize.x;
            float shapeHeightVal = visibleLight.areaSize.y;

            lightData.color = GetLightColor(visibleLight);
            lightData.forward = visibleLightAxisAndPosition.Forward;
            lightData.up = visibleLightAxisAndPosition.Up;
            lightData.right = visibleLightAxisAndPosition.Right;

            float shapeRadiusVal = lightRenderData.shapeRadius;

            lightData.size = new Vector4(shapeWidthVal, shapeHeightVal, Mathf.Cos(lightRenderData.barnDoorAngle * Mathf.PI / 180.0f), lightRenderData.barnDoorLength);

            var lightDimmerVal = lightRenderData.lightDimmer;
            lightData.diffuseDimmer = lightDistanceFade * (lightRenderData.affectDiffuse ? lightDimmerVal : 0);
            lightData.specularDimmer = lightDistanceFade * (lightRenderData.affectSpecular ? lightDimmerVal : 0);

            lightData.cookieMode = CookieMode.None;
            lightData.shadowIndex = -1;
            lightData.shadowFaceCount = 0;

            var lightsShadowFadeDistance = lightRenderData.shadowFadeDistance;
            var shadowDimmerVal = lightRenderData.shadowDimmer;
            float shadowDistanceFade = HDUtils.ComputeLinearDistanceFade(distanceToCamera, lightsShadowFadeDistance);
            lightData.shadowDimmer = shadowDistanceFade * shadowDimmerVal;

            // We want to have a colored penumbra if the flag is on and the color is not gray
            var shadowTintVal = lightRenderData.shadowTint;
            bool penumbraTintVal = lightRenderData.penumbraTint && ((shadowTintVal.r != shadowTintVal.g) || (shadowTintVal.g != shadowTintVal.b));
            lightData.penumbraTint = penumbraTintVal ? 1.0f : 0.0f;
            if (penumbraTintVal)
                lightData.shadowTint = new Vector3(Mathf.Pow(shadowTintVal.r, 2.2f), Mathf.Pow(shadowTintVal.g, 2.2f), Mathf.Pow(shadowTintVal.b, 2.2f));
            else
                lightData.shadowTint = new Vector3(shadowTintVal.r, shadowTintVal.g, shadowTintVal.b);

            //Value of max smoothness is derived from Radius. Formula results from eyeballing. Radius of 0 results in 1 and radius of 2.5 results in 0.
            float maxSmoothness = Mathf.Clamp01(1.1725f / (1.01f + Mathf.Pow(1.0f * (shapeRadiusVal + 0.1f), 2f)) - 0.15f);
            // Value of max smoothness is from artists point of view, need to convert from perceptual smoothness to roughness
            lightData.minRoughness = (1.0f - maxSmoothness) * (1.0f - maxSmoothness);

            // use -1 to say that we don't use shadow mask
            lightData.shadowMaskSelector = Vector4.zero;
            lightData.shadowMaskSelector.x = -1.0f;
            lightData.nonLightMappedOnly = 0;
        }
    }
}
