using System.Runtime.InteropServices;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;

namespace Illusion.Rendering.PRTGI
{
    /// <summary>
    /// What the shaders need to know about the published probes. Shared with PRTProbeVolumeConstants in ProbeVolume.hlsl.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct PRTLayoutConstants
    {
        public const int MaxCascades = 4;
        public Vector4 origin;
        public int4 gridMinimum;
        public int4 gridCount;
        public int4 slotCount;
        public float spacing;
        public uint generation;
        public uint enabled;
        public uint cascadeCount;
        public Vector4 cascadeCenter;
        public int4 cascadeMinimum0, cascadeMinimum1, cascadeMinimum2, cascadeMinimum3;
        public int4 cascadeCount0, cascadeCount1, cascadeCount2, cascadeCount3;
        public uint visibilitySubdivision;
        public uint padding0, padding1, padding2;
        public const int Stride = 240;
        public static readonly int ShaderId = Shader.PropertyToID("PRTProbeVolumeConstants");

        public static GraphicsBuffer Allocate()
        {
            return new GraphicsBuffer(GraphicsBuffer.Target.Constant, 1, Stride);
        }

        public static void Bind(CommandBuffer command, ComputeShader shader, GraphicsBuffer buffer)
        {
            command.SetComputeConstantBufferParam(shader, ShaderId, buffer, 0, Stride);
        }
    }
}
