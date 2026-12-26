using UnityEngine;
using UnityEngine.Rendering;

namespace Illusion.Rendering.PRTGI
{
    /// <summary>
    /// Counts frames for relighting, in the editor as well as in play mode, and picks the camera that drives it.
    /// </summary>
    internal static class PRTRelightFrame
    {
        private static Camera _driver;
        private static int _playerFrame = -1;
        private static uint _lastGameTick;
        private static bool _hasGameTick;
        public static uint Index { get; private set; }
        public static bool IsDriver(Camera camera) => camera == _driver;
        static PRTRelightFrame()
        {
#if UNITY_EDITOR
            UnityEditor.EditorApplication.update += () => { if (!Application.isPlaying) Index++; };
#endif
            RenderPipelineManager.beginContextRendering += (_, cameras) =>
            {
                if (Application.isPlaying && _playerFrame != Time.frameCount)
                { _playerFrame = Time.frameCount; Index++; }
                _driver = null;
                Camera main = Camera.main;
                bool hasPrimary = main && main.isActiveAndEnabled && main.cameraType == CameraType.Game;
                foreach (var camera in cameras)
                    if (camera.cameraType == CameraType.Game && (!hasPrimary || camera == main) && !_driver) _driver = camera;
                if (_driver) { _lastGameTick = Index; _hasGameTick = true; }
                else if (!_hasGameTick || Index - _lastGameTick > 2)
                    foreach (var camera in cameras)
                        if (camera.cameraType == CameraType.SceneView) { _driver = camera; break; }
            };
        }
    }
}
