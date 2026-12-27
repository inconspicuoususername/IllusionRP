using System;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;

namespace Illusion.Rendering.PRTGI
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct PRTWorldLightGpu
    {
        internal const int Stride = 128;
        internal Vector4 PositionType;
        internal Vector4 DirectionRange;
        internal Vector4 ColorShadowStrength;
        internal Vector4 Attenuation;
        // Rectangle lights only: a unit axis of the light's surface, and half its size along that axis in w.
        internal Vector4 RightHalfWidth;
        internal Vector4 UpHalfHeight;
        internal uint RenderingLayers;
        internal uint ObjectLayers;
        internal uint CacheOffset;
        internal uint VisibilityEpoch;
        internal uint FaceOffset;
        internal uint FaceCount;
        internal uint Padding;
        internal PRTLightFlags Flags;

        /// <summary>
        /// Farthest distance from the light's position that it can light. A rectangle's range starts at its surface.
        /// </summary>
        internal readonly float Reach => DirectionRange.w + new Vector2(RightHalfWidth.w, UpHalfHeight.w).magnitude;

        /// <summary>
        /// Whether the light can reach any point inside the bounds.
        /// </summary>
        internal readonly bool Reaches(Bounds bounds) =>
            PositionType.w == PRTWorldLightType.Directional || bounds.SqrDistance(PositionType) <= Reach * Reach;
        
        [Flags]
        internal enum PRTLightFlags : uint
        {
            None,
            DoShadowing = 1 << 0,
            UsingRenderingLayers = 1 << 2,
        }
    }

    // Values of PRTWorldLightGpu.PositionType.w, matching PRT_WORLD_LIGHT_* in WorldLighting.hlsl.
    internal static class PRTWorldLightType
    {
        internal const float Directional = 0;
        internal const float Point = 1;
        internal const float Spot = 2;
        internal const float Rectangle = 3;
    }

    // Which shadow texture a face is in. Keep in sync with PRT_SHADOW_FACE_* in WorldLighting.hlsl.
    internal static class PRTShadowFaceSource
    {
        internal const uint MainLight = 1;
        internal const uint AdditionalLight = 2;
        /// <summary>An area light's only map. Points outside its cone are in shadow.</summary>
        internal const uint AreaLightCone = 3;
        /// <summary>One of an area light's five maps. Points outside it are in one of the other four.</summary>
        internal const uint AreaLightFace = 4;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct PRTShadowFaceGpu
    {
        internal const int Stride = 144;
        internal Matrix4x4 WorldToShadow;
        internal Vector4 AtlasRect;
        internal Vector4 Sphere;
        internal Vector4 ReceiverBias;
        internal Vector4 EVSMParams;
        internal uint Source;
        internal uint Slice;
        internal uint Face;
        internal uint Padding;
    }

    [StructLayout(LayoutKind.Sequential)]
    // unorm8 visibility | 24-bit light visibility epoch << 8; epoch 0 marks an empty entry.
    internal struct PRTWorldShadowCacheEntry
    {
        internal const int Stride = 4;
        internal uint Packed;
    }

    internal struct PRTWorldLightSnapshot
    {
        internal Light Source;
        internal EntityId LightId;
        internal PRTWorldLightGpu Gpu;
        internal Matrix4x4 LocalToWorld;
        internal uint ShadowLayers;
        internal float ShadowNear;
        internal float DepthBias;
        internal float NormalBias;
        internal float SpotAngle;
        internal bool CastsShadows;
    }

    internal sealed class PRTRelightLightingSnapshot
    {
        internal readonly float SceneTime;
        internal readonly PRTWorldLightSnapshot[] Lights;

        internal PRTRelightLightingSnapshot(float sceneTime, PRTWorldLightSnapshot[] lights)
        {
            SceneTime = sceneTime;
            Lights = lights;
        }
    }

    internal struct PRTWorldLightingResources
    {
        internal GraphicsBuffer LightBuffer;
        internal GraphicsBuffer ShadowCacheBuffer;
        internal GraphicsBuffer ShadowFaceBuffer;
        internal GraphicsBuffer StatsBuffer;
        internal BufferHandle LightHandle;
        internal BufferHandle ShadowCacheHandle;
        internal BufferHandle ShadowFaceHandle;
        internal BufferHandle StatsHandle;
        internal TextureHandle MainShadowTexture;
        internal TextureHandle AdditionalShadowTexture;
        internal TextureHandle AreaLightShadowTexture;
        internal uint LightCount;
        internal uint SurfelCount;
        internal uint PreviewCacheOffset;
        internal bool CollectStats;
    }
}
