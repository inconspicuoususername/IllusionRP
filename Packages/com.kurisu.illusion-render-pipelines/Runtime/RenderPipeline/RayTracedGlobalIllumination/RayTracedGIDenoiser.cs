using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;

namespace Illusion.Rendering
{
    internal struct RayTracedGIDenoiserInputs
    {
        public RTHandle ViewZ;
        public RTHandle NormalRoughness;
        public RTHandle MotionVectors;
        public bool ScreenMotion;
        public RTHandle Diffuse;
        public RTHandle Output;
        public RTHandle Specular;
        public RTHandle SpecularOutput;
        public Matrix4x4 WorldToView;
        public Matrix4x4 ViewToClip;
        public Vector2 Jitter;
        public int Width;
        public int Height;
        public float DenoisingRange;
        public RayTracedGIDenoiser Denoiser;
        public bool Checkerboard;
        public uint FrameIndex;
        /// <summary>
        /// The most frames the denoiser accumulates. Fewer while lights change.
        /// </summary>
        public int MaxAccumulatedFrames;
        /// <summary>
        /// The share of that history each pixel keeps, for a denoiser with <see cref="IRayTracedGIDenoiser.UsesConfidence"/>.
        /// </summary>
        public RTHandle Confidence;
        /// <summary>
        /// The same for the specular signal.
        /// </summary>
        public RTHandle SpecularConfidence;
        /// <summary>
        /// Where NRD draws its validation layer, or null.
        /// </summary>
        public RTHandle Validation;
        /// <summary>
        /// Whether RELAX suppresses fireflies. They carry energy, so it darkens a signal with rare bright samples.
        /// </summary>
        public bool DisableAntiFirefly;
    }

    internal interface IRayTracedGIDenoiser : IDisposable
    {
        bool IsAvailable { get; }

        bool UsesConfidence { get; }

        void Record(RenderGraph renderGraph, Camera camera, in RayTracedGIDenoiserInputs inputs, bool resetHistory);

        void Release(EntityId cameraId, bool gpuCompleted = false);
    }

    internal static class RayTracedGIDenoiserLoader
    {
        private static Func<IRayTracedGIDenoiser> _factory;

        internal static void Register(Func<IRayTracedGIDenoiser> factory) => _factory = factory;

        public static IRayTracedGIDenoiser Create() => _factory?.Invoke();
    }
}
