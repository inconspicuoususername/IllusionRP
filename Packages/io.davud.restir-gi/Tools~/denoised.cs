// Writes the named camera's denoised GI (RGBA16F, unexposed) as float32 like readback.cs.
// AppDomain "restirReadback" = "<camera>|<path>". Poll AppDomain "restirReadbackStatus".
var d = System.AppDomain.CurrentDomain;
var parts = ((string)d.GetData("restirReadback")).Split('|');
var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
var feature = System.Linq.Enumerable.First(UnityEngine.Resources.FindObjectsOfTypeAll<Illusion.Rendering.IllusionRendererFeature>(), f => typeof(Illusion.Rendering.IllusionRendererFeature).GetField("_externalRayTracedLighting", flags).GetValue(f) != null);
var lighting = typeof(Illusion.Rendering.IllusionRendererFeature).GetField("_externalRayTracedLighting", flags).GetValue(feature);
var cams = (System.Collections.IDictionary)lighting.GetType().GetField("_cameras", flags).GetValue(lighting);
object st = null;
foreach (System.Collections.DictionaryEntry e in cams) if ((string)e.Value.GetType().GetProperty("CameraName").GetValue(e.Value) == parts[0]) st = e.Value;
var rt = ((UnityEngine.Rendering.RTHandle)st.GetType().GetProperty("Denoised").GetValue(st))?.rt;
if (rt == null) return "denoiser not running";
d.SetData("restirReadbackStatus", "pending");
UnityEngine.Rendering.AsyncGPUReadback.Request(rt, 0, req =>
{
    var h = req.GetData<ushort>().ToArray(); var f = new float[h.Length];
    for (int i = 0; i < h.Length; i++) f[i] = UnityEngine.Mathf.HalfToFloat(h[i]);
    var bytes = new byte[8 + f.Length * 4];
    System.BitConverter.GetBytes(rt.width).CopyTo(bytes, 0); System.BitConverter.GetBytes(rt.height).CopyTo(bytes, 4);
    System.Buffer.BlockCopy(f, 0, bytes, 8, f.Length * 4);
    System.IO.File.WriteAllBytes(parts[1], bytes);
    d.SetData("restirReadbackStatus", "written");
});
return "requested";
