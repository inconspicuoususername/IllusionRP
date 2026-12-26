using UnityEngine.Rendering.Universal;

namespace Illusion.Rendering.PRTGI
{
    /// <summary>
    /// Provides PRT global illumination to IllusionRP's renderer feature.
    /// </summary>
    internal sealed class PRTLighting : IPrecomputedLighting
    {
        private readonly PRTRelightPass _relightPass;
#if DEVELOPMENT_BUILD || UNITY_EDITOR
        private readonly IllusionRendererData _rendererData;
        private readonly PRTCascadeDebugPass _cascadeDebugPass = new();
#endif

        public PRTLighting(IllusionRendererData rendererData)
        {
            _relightPass = new PRTRelightPass(rendererData);
#if DEVELOPMENT_BUILD || UNITY_EDITOR
            _rendererData = rendererData;
#endif
        }

        public bool HasLighting => PRTVolumeManager.ProbeVolume && PRTVolumeManager.ProbeVolume.IsActivate();

        public void EnqueuePasses(ScriptableRenderer renderer, bool fragmentShadowBias)
        {
            _relightPass.FragmentShadowBias = fragmentShadowBias;
            renderer.EnqueuePass(_relightPass);
#if DEVELOPMENT_BUILD || UNITY_EDITOR
            if (IllusionRuntimeRenderingConfig.Get().EnablePRTCascadesDebug && _rendererData.SampleProbeVolumes)
                renderer.EnqueuePass(_cascadeDebugPass);
#endif
        }

        public void Dispose()
        {
            _relightPass.Dispose();
#if DEVELOPMENT_BUILD || UNITY_EDITOR
            _cascadeDebugPass.Dispose();
#endif
        }
    }
}
