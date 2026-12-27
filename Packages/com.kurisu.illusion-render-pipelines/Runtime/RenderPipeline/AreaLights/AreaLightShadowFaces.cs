using UnityEngine;

namespace Illusion.Rendering.AreaLights
{
    /// <summary>
    /// Layout of the five shadow maps that cover everything in front of a rectangle light, like a point light's cube
    /// map without the face behind the light. All five share the light's center as their viewpoint.
    /// </summary>
    /// <remarks>
    /// Each map shows its 90 degree face plus a border. Filtering a pixel near the edge of a face reads into that border
    /// instead of into the next light's map. Lighting never uses the border itself: it picks the face a point belongs to.
    /// </remarks>
    // Keep the face order in sync with SelectAreaLightShadowFace in AreaLightShadowFaces.hlsl.
    internal static class AreaLightShadowFaces
    {
        public const int Count = 5;

        public const float FaceAngle = 90.0f;

        // Every blur pass reads 4 pixels to each side of the half resolution blurred map, so 8 pixels of the full one.
        private const int BorderPixelsPerBlurPass = 8;

        // At least half of the map's width stays available to the face itself.
        private const float MaxBorderFraction = 0.25f;

        // PCSS filters with a kernel that depends on the scene, so it gets a fixed share of the map.
        private const float PcssBorderFraction = 0.125f;

        // Rotations in the light's own space, where z points out of the emitting side.
        private static readonly Quaternion[] Rotations =
        {
            Quaternion.identity,
            Quaternion.LookRotation(Vector3.right, Vector3.up),
            Quaternion.LookRotation(Vector3.left, Vector3.up),
            Quaternion.LookRotation(Vector3.up, Vector3.back),
            Quaternion.LookRotation(Vector3.down, Vector3.forward),
        };

        /// <summary>
        /// Local to world matrix of one face's view, placed at the center of the light.
        /// </summary>
        public static Matrix4x4 GetLocalToWorld(Vector3 lightPosition, Quaternion lightRotation, int face)
        {
            return Matrix4x4.TRS(lightPosition, lightRotation * Rotations[face], Vector3.one);
        }

        /// <summary>
        /// Width in pixels of the border on each side of a face.
        /// </summary>
        public static float GetBorder(float resolution, bool blurred, int extraBlurPasses)
        {
            // The conversion to blurred moments is a blur pass of its own.
            float border = blurred ? BorderPixelsPerBlurPass * (extraBlurPasses + 1) : resolution * PcssBorderFraction;
            return Mathf.Min(border, resolution * MaxBorderFraction);
        }

        /// <summary>
        /// Degrees to add to <see cref="FaceAngle"/> so that the map also covers the border.
        /// </summary>
        public static float GetBorderAngle(float resolution, float border)
        {
            float halfFace = Mathf.Tan(FaceAngle * 0.5f * Mathf.Deg2Rad);
            float halfMap = halfFace * resolution / (resolution - 2.0f * border);
            return 2.0f * Mathf.Atan(halfMap) * Mathf.Rad2Deg - FaceAngle;
        }
    }
}
