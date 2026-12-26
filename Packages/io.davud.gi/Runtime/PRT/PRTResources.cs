using UnityEngine;
using UnityEngine.Rendering;

namespace Illusion.Rendering.PRTGI
{
    /// <summary>
    /// The shaders PRT needs, in an asset under Resources so that builds include them.
    /// </summary>
    internal sealed class PRTResources : ScriptableObject
    {
        public ComputeShader brickRelight;
        public ComputeShader probeRelight;

        [Header("Debug views")]
        public Shader probeDebug;
        public Shader cascadeDebug;
#if UNITY_EDITOR
        [Header("Baking, editor only")]
        public RayTracingShader bakeTrace;
        public ComputeShader reflectionProbeSample;
#endif

        private static PRTResources _instance;

        public static PRTResources Instance => _instance ? _instance : _instance = Resources.Load<PRTResources>(nameof(PRTResources));
    }
}
