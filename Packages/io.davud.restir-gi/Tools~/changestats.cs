// Statistics of camera "View"'s change signal and denoiser confidence this frame (Shaders/Temporal.hlsl, Spatial.hlsl).
// Run once to request, again to read the result.
var d = System.AppDomain.CurrentDomain;
var pending = (string)d.GetData("restirChangeStats");
if (pending != null && pending != "pending") { d.SetData("restirChangeStats", null); return pending; }
if (pending == "pending") return "pending";
var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
var feature = System.Linq.Enumerable.First(UnityEngine.Resources.FindObjectsOfTypeAll<Illusion.Rendering.IllusionRendererFeature>(), f => typeof(Illusion.Rendering.IllusionRendererFeature).GetField("_externalRayTracedLighting", flags).GetValue(f) != null);
var lighting = typeof(Illusion.Rendering.IllusionRendererFeature).GetField("_externalRayTracedLighting", flags).GetValue(feature);
var cams = (System.Collections.IDictionary)lighting.GetType().GetField("_cameras", flags).GetValue(lighting);
object st = null;
foreach (System.Collections.DictionaryEntry e in cams) if ((string)e.Value.GetType().GetProperty("CameraName").GetValue(e.Value) == "View") st = e.Value;
var confidence = ((UnityEngine.Rendering.RTHandle)st.GetType().GetProperty("Confidence").GetValue(st))?.rt;
var change = ((UnityEngine.Rendering.RTHandle)st.GetType().GetProperty("Change").GetValue(st)).rt;
d.SetData("restirChangeStats", "pending");
string text = "";
int left = confidence != null ? 2 : 1;
UnityEngine.Rendering.AsyncGPUReadback.Request(change, 0, req =>
{
    var a = req.GetData<ushort>();
    float sum = 0, max = 0; int nonzero = 0, over = 0;
    for (int i = 0; i < a.Length; i++) { float v = UnityEngine.Mathf.HalfToFloat(a[i]); sum += v; if (v > max) max = v; if (v > 0) nonzero++; if (v > 0.01f) over++; }
    text += $"change: mean {sum / a.Length:F5} max {max:F4} nonzero {nonzero * 100f / a.Length:F2}% over 0.01 {over * 100f / a.Length:F3}%\n";
    if (--left == 0) d.SetData("restirChangeStats", text);
});
if (confidence != null)
    UnityEngine.Rendering.AsyncGPUReadback.Request(confidence, 0, req =>
    {
        var a = req.GetData<byte>();
        float sum = 0, min = 1; int below = 0;
        for (int i = 0; i < a.Length; i++) { float v = a[i] / 255f; sum += v; if (v < min) min = v; if (v < 0.9f) below++; }
        text += $"confidence: mean {sum / a.Length:F4} min {min:F3} below 0.9 {below * 100f / a.Length:F3}%\n";
        if (--left == 0) d.SetData("restirChangeStats", text);
    });
return "requested";
