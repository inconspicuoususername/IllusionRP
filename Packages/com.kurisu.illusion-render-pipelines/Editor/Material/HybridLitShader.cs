using System;
using UnityEditor;
using UnityEditor.Rendering;
using UnityEditor.Rendering.Universal.ShaderGUI;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace Illusion.Rendering.Editor
{
    /// <summary>
    /// Class for shader GUI for Hybrid Lit shader in IllusionRP.
    /// </summary>
    public class HybridLitShader : BaseShaderGUI
    {
        private struct LitHybridProperties
        {
            public readonly MaterialProperty OrderIndependentProp;

            public readonly MaterialProperty ScreenSpaceReflectionsProp;

            public readonly MaterialProperty ScreenSpaceAmbientOcclusionProp;

            public readonly MaterialProperty WorldSpaceTilingProp;

            public readonly MaterialProperty DetailSmoothnessScaleProp;

            public LitHybridProperties(MaterialProperty[] properties)
            {
                OrderIndependentProp = FindProperty("_OrderIndependent", properties, false);

                ScreenSpaceReflectionsProp = FindProperty("_ScreenSpaceReflections", properties, false);

                ScreenSpaceAmbientOcclusionProp = FindProperty("_ScreenSpaceAmbientOcclusion", properties, false);

                WorldSpaceTilingProp = FindProperty("_WorldSpaceTiling", properties, false);

                DetailSmoothnessScaleProp = FindProperty("_DetailSmoothnessScale", properties, false);
            }
        }

        private new static class Styles
        {
            public static readonly GUIContent OrderIndependentText =
                EditorGUIUtility.TrTextContent("Order Independent Transparency",
                    "When enabled, the transparent Material will be drawn after accumulation and no need to set render queue order.");

            public static readonly GUIContent ScreenSpaceReflectionsText =
                EditorGUIUtility.TrTextContent("Screen Space Reflections",
                    "When enabled, the Material will sample screen space reflections.");

            public static readonly GUIContent ScreenSpaceAmbientOcclusionText =
                EditorGUIUtility.TrTextContent("Screen Space Ambient Occlusion",
                    "When enabled, the Material will receive screen space ambient occlusion.");

            public static readonly GUIContent WorldSpaceTilingText =
                EditorGUIUtility.TrTextContent("World Space Tiling",
                    "When enabled, textures are placed by world position instead of by the mesh's UVs, so neighbouring pieces line up. A Tiling of 1 repeats the textures every meter. Meant for flat, hard-edged objects that don't move.");

            public static readonly GUIContent DetailSmoothnessText =
                EditorGUIUtility.TrTextContent("Smoothness",
                    "How strongly the alpha of the detail Base Map changes smoothness. Alpha above 0.5 makes the surface smoother and alpha below 0.5 makes it rougher. Negative values do the opposite.");

            public static readonly GUIContent DetailSmoothnessNoAlphaText =
                EditorGUIUtility.TrTextContent("Smoothness reads the alpha of the detail Base Map, and this texture has none. For a grayscale texture, set Alpha Source to From Gray Scale in its import settings.");
        }

        private static readonly string[] WorkflowModeNames = Enum.GetNames(typeof(LitGUI.WorkflowMode));

        private LitGUI.LitProperties _litProperties;

        private LitDetailGUI.LitProperties _litDetailProperties;

        private LitHybridProperties _litHybridProperties;

        public override void FillAdditionalFoldouts(MaterialHeaderScopeList materialScopesList)
        {
            materialScopesList.RegisterHeaderScope(LitDetailGUI.Styles.detailInputs, Expandable.Details, _ => DrawDetailInputs());
        }

        private void DrawDetailInputs()
        {
            LitDetailGUI.DoDetailArea(_litDetailProperties, materialEditor);

            MaterialProperty smoothnessScale = _litHybridProperties.DetailSmoothnessScaleProp;
            Texture detailMap = _litDetailProperties.detailAlbedoMap?.textureValue;
            if (smoothnessScale == null || detailMap == null)
                return;

            materialEditor.ShaderProperty(smoothnessScale, Styles.DetailSmoothnessText);
            if (smoothnessScale.floatValue != 0.0f && !GraphicsFormatUtility.HasAlphaChannel(detailMap.graphicsFormat))
                EditorGUILayout.HelpBox(Styles.DetailSmoothnessNoAlphaText.text, MessageType.Warning, true);
        }

        // collect properties from the material properties
        public override void FindProperties(MaterialProperty[] properties)
        {
            base.FindProperties(properties);
            _litProperties = new LitGUI.LitProperties(properties);
            _litDetailProperties = new LitDetailGUI.LitProperties(properties);
            _litHybridProperties = new LitHybridProperties(properties);
        }

        // material changed check
        public override void ValidateMaterial(Material material)
        {
            SetMaterialKeywords(material, SetMaterialKeywords, LitDetailGUI.SetMaterialKeywords);
        }

        private void SetMaterialKeywords(Material material)
        {
            LitGUI.SetMaterialKeywords(material);

            HybridLitMaterialState.SynchronizePasses(material);

            if (material.HasProperty(IllusionShaderProperties.WorldSpaceTiling))
            {
                CoreUtils.SetKeyword(material, IllusionShaderKeywords._WORLD_SPACE_TILING,
                    material.GetFloat(IllusionShaderProperties.WorldSpaceTiling) > 0.5f);
            }

            int stencilRefDepth = 0;
            int stencilWriteMaskDepth = (int)IllusionStencilUsage.ForwardGBufferWriteMask;

            if (material.HasProperty(IllusionShaderProperties.ScreenSpaceReflections))
            {
                var receiveSSR = Mathf.Approximately(material.GetFloat(IllusionShaderProperties.ScreenSpaceReflections), 1.0f);
                if (receiveSSR)
                {
                    stencilRefDepth |= (int)IllusionStencilUsage.TraceReflectionRay;
                }
            }

            if (material.HasProperty(IllusionShaderProperties.ScreenSpaceAmbientOcclusion))
            {
                bool receiveSSAO = Mathf.Approximately(material.GetFloat(IllusionShaderProperties.ScreenSpaceAmbientOcclusion), 1.0f);
                if (!receiveSSAO)
                {
                    stencilRefDepth |= (int)IllusionStencilUsage.NotReceiveAmbientOcclusion;
                }
            }

            if (material.HasProperty(IllusionShaderProperties.StencilRefDepth) && material.HasProperty(IllusionShaderProperties.StencilWriteMaskDepth))
            {
                material.SetInt(IllusionShaderProperties.StencilRefDepth, stencilRefDepth);
                material.SetInt(IllusionShaderProperties.StencilWriteMaskDepth, stencilWriteMaskDepth);
            }
        }

        // material main surface options
        public override void DrawSurfaceOptions(Material material)
        {
            // Use default labelWidth
            EditorGUIUtility.labelWidth = 0f;

            if (_litProperties.workflowMode != null)
                DoPopup(LitGUI.Styles.workflowModeText, _litProperties.workflowMode, WorkflowModeNames);

            base.DrawSurfaceOptions(material);
        }

        // material main surface inputs
        public override void DrawSurfaceInputs(Material material)
        {
            base.DrawSurfaceInputs(material);
            LitGUI.Inputs(_litProperties, materialEditor, material);
            DrawEmissionProperties(material, true);
            DrawFloatToggleProperty(Styles.WorldSpaceTilingText, _litHybridProperties.WorldSpaceTilingProp);
            DrawTileOffset(materialEditor, baseMapProp);
        }

        // material main advanced options
        public override void DrawAdvancedOptions(Material material)
        {
            if (_litProperties.highlights != null)
            {
                materialEditor.ShaderProperty(_litProperties.highlights, LitGUI.Styles.highlightsText);
            }

            if (_litProperties.reflections != null)
            {
                materialEditor.ShaderProperty(_litProperties.reflections, LitGUI.Styles.reflectionsText);
            }

            bool showQueueControl = true;
            if (surfaceTypeProp != null && (SurfaceType)surfaceTypeProp.floatValue == SurfaceType.Transparent)
            {
                if (_litHybridProperties.OrderIndependentProp != null)
                {
                    materialEditor.ShaderProperty(_litHybridProperties.OrderIndependentProp, Styles.OrderIndependentText);
                    if (Mathf.Approximately(_litHybridProperties.OrderIndependentProp.floatValue, 1))
                    {
                        showQueueControl = false;
                    }
                }
            }

            DrawFloatToggleProperty(Styles.ScreenSpaceReflectionsText, _litHybridProperties.ScreenSpaceReflectionsProp);

            DrawFloatToggleProperty(Styles.ScreenSpaceAmbientOcclusionText, _litHybridProperties.ScreenSpaceAmbientOcclusionProp);

            if (showQueueControl)
            {
                // Only draw the sorting priority field if queue control is set to "auto"
                bool autoQueueControl = GetAutomaticQueueControlSetting(material);
                if (autoQueueControl)
                    DrawQueueOffsetField();
            }
            materialEditor.EnableInstancingField();
        }
    }

    internal static class WaterReflectionModeMaterialState
    {
        private const string LegacyKeyword = "_WATER_REFLECTION_LEGACY";
        private const string WaterSsrDataPass = "WaterSSRData";

        internal static void Synchronize(Material material)
        {
            if (material == null || !material.HasProperty(IllusionShaderProperties.WaterReflectionMode))
                return;

            bool useLegacyReflection = material.GetFloat(IllusionShaderProperties.WaterReflectionMode) > 0.5f;
            if (material.IsKeywordEnabled(LegacyKeyword) != useLegacyReflection)
                CoreUtils.SetKeyword(material, LegacyKeyword, useLegacyReflection);

            bool enableWaterSsrData = !useLegacyReflection;
            if (material.GetShaderPassEnabled(WaterSsrDataPass) != enableWaterSsrData)
                material.SetShaderPassEnabled(WaterSsrDataPass, enableWaterSsrData);
        }
    }

    internal sealed class WaterReflectionModeDrawer : MaterialPropertyDrawer
    {
        private static readonly string[] ModeNames = { "Screen Space", "Legacy" };

        private static readonly GUIContent Label = new(
            "Water Reflection Mode",
            "Uses the reflection implementation provided by the Water shader.");

        public override void OnGUI(Rect position, MaterialProperty prop, string label, MaterialEditor editor)
        {
            int mode = Mathf.Clamp(Mathf.RoundToInt(prop.floatValue), 0, ModeNames.Length - 1);

            EditorGUI.BeginChangeCheck();
            EditorGUI.showMixedValue = prop.hasMixedValue;
            Rect popupPosition = EditorGUI.PrefixLabel(position, Label);
            mode = EditorGUI.Popup(popupPosition, mode, ModeNames);
            EditorGUI.showMixedValue = false;

            if (EditorGUI.EndChangeCheck())
            {
                editor.RegisterPropertyChangeUndo(Label.text);
                prop.floatValue = mode;
            }

            foreach (UnityEngine.Object target in editor.targets)
            {
                if (target is Material material)
                    WaterReflectionModeMaterialState.Synchronize(material);
            }
        }
    }
}
