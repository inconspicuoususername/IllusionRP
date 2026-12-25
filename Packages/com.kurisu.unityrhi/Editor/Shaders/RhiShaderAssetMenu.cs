using UnityEditor;

namespace UnityRhi.EditorTools
{
    internal static class RhiShaderAssetMenu
    {
        [MenuItem("Assets/Create/UnityRHI/RHI Shader")]
        private static void CreateShaderModule() => CreateEmptyAsset("New RHI Shader.rhishader");

        [MenuItem("Assets/Create/UnityRHI/Shader Keywords")]
        private static void CreateShaderKeywords() => CreateEmptyAsset("New RHI Shader Keywords.rhikeywords");

        // Unity 6000.7 renamed the method and made the old name a compile error.
        private static void CreateEmptyAsset(string fileName)
        {
#if UNITY_6000_7_OR_NEWER
            ProjectWindowUtil.CreateAssetWithTextContent(fileName, "");
#else
            ProjectWindowUtil.CreateAssetWithContent(fileName, "");
#endif
        }
    }
}
