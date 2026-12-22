// Writes one of ReSTIR GI's per-camera textures (Radiance, Accumulation or Output) of the named camera as
// [int width, int height, float32 RGBA...] to a file. AppDomain "restirReadback" = "<camera>|<texture>|<path>".
// Poll AppDomain "restirReadbackStatus" until it says "written".
var d = System.AppDomain.CurrentDomain;
var parts = ((string)d.GetData("restirReadback")).Split('|');
var feature = System.Linq.Enumerable.FirstOrDefault(UnityEngine.Resources.FindObjectsOfTypeAll<Illusion.Rendering.IllusionRendererFeature>(),
    f => typeof(Illusion.Rendering.IllusionRendererFeature).GetField("_externalRayTracedLighting", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(f) != null);
var lighting = typeof(Illusion.Rendering.IllusionRendererFeature).GetField("_externalRayTracedLighting", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(feature);
var cameras = (System.Collections.IDictionary)lighting.GetType().GetField("_cameras", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(lighting);
foreach (System.Collections.DictionaryEntry e in cameras)
{
    var s = e.Value; var t = s.GetType();
    if ((string)t.GetProperty("CameraName").GetValue(s) != parts[0]) continue;
    var rt = ((UnityEngine.Rendering.RTHandle)t.GetProperty(parts[1]).GetValue(s)).rt;
    int w = rt.width, h = rt.height, frames = (int)t.GetProperty("AccumulatedFrames").GetValue(s);
    d.SetData("restirReadbackStatus", "pending");
    UnityEngine.Rendering.AsyncGPUReadback.Request(rt, 0, req =>
    {
        if (req.hasError) { d.SetData("restirReadbackStatus", "error"); return; }
        var data = req.GetData<float>().ToArray();
        var bytes = new byte[8 + data.Length * 4];
        System.BitConverter.GetBytes(w).CopyTo(bytes, 0);
        System.BitConverter.GetBytes(h).CopyTo(bytes, 4);
        System.Buffer.BlockCopy(data, 0, bytes, 8, data.Length * 4);
        System.IO.File.WriteAllBytes(parts[2], bytes);
        d.SetData("restirReadbackStatus", "written");
    });
    return $"requested {parts[1]} {w}x{h}, {frames} frames accumulated";
}
return "no camera " + parts[0];
