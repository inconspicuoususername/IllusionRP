// ReSTIR GI's per-camera state: accumulated frames and why the accumulation last restarted.
var feature = System.Linq.Enumerable.FirstOrDefault(UnityEngine.Resources.FindObjectsOfTypeAll<Illusion.Rendering.IllusionRendererFeature>(),
    f => typeof(Illusion.Rendering.IllusionRendererFeature).GetField("_externalRayTracedLighting", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(f) != null);
if (feature == null) return "no ReSTIR GI";
var lighting = typeof(Illusion.Rendering.IllusionRendererFeature).GetField("_externalRayTracedLighting", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(feature);
var cameras = (System.Collections.IDictionary)lighting.GetType().GetField("_cameras", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(lighting);
var sb = new System.Text.StringBuilder();
foreach (System.Collections.DictionaryEntry e in cameras)
{
    var s = e.Value; var t = s.GetType();
    sb.Append($"{t.GetProperty("CameraName").GetValue(s)}: {t.GetProperty("AccumulatedFrames").GetValue(s)} frames, last restart {t.GetProperty("LastRestart").GetValue(s)}; ");
}
return sb.ToString();
