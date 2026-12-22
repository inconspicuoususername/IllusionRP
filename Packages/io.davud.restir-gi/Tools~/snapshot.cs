// Restarts the reference accumulation of the named camera and writes it as soon as it holds N frames, like readback.cs.
// AppDomain "restirSnapshot" = "<camera>|<frames>|<path>". Poll AppDomain "restirSnapshotStatus" until "written <n>".
// Needs ReSTIR GI on with accumulate=1 and a still view.
var d = System.AppDomain.CurrentDomain;
var parts = ((string)d.GetData("restirSnapshot")).Split('|');
int target = int.Parse(parts[1]);
var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
var feature = System.Linq.Enumerable.First(UnityEngine.Resources.FindObjectsOfTypeAll<Illusion.Rendering.IllusionRendererFeature>(),
    f => typeof(Illusion.Rendering.IllusionRendererFeature).GetField("_externalRayTracedLighting", flags).GetValue(f) != null);
var lighting = typeof(Illusion.Rendering.IllusionRendererFeature).GetField("_externalRayTracedLighting", flags).GetValue(feature);
var cameras = (System.Collections.IDictionary)lighting.GetType().GetField("_cameras", flags).GetValue(lighting);
object state = null;
foreach (System.Collections.DictionaryEntry e in cameras)
    if ((string)e.Value.GetType().GetProperty("CameraName").GetValue(e.Value) == parts[0]) state = e.Value;
if (state == null) return "no camera " + parts[0];
var t = state.GetType();
UnityEngine.Rendering.VolumeProfile profile = null;
foreach (var v in UnityEngine.Object.FindObjectsByType<UnityEngine.Rendering.Volume>()) if (v.isGlobal) { profile = v.profile; break; }
profile.TryGet<ReSTIRGI.ReSTIRGISettings>(out var settings);
settings.accumulate.Override(false);
d.SetData("restirSnapshotStatus", "restarting");
int start = UnityEngine.Time.frameCount;
UnityEditor.EditorApplication.CallbackFunction cb = null;
cb = () =>
{
    if (!UnityEngine.Application.isPlaying) { UnityEditor.EditorApplication.update -= cb; return; }
    if (UnityEngine.Time.frameCount - start < 2) return;
    settings.accumulate.Override(true);
    int frames = (int)t.GetProperty("AccumulatedFrames").GetValue(state);
    d.SetData("restirSnapshotStatus", "accumulating " + frames);
    if (frames < target) return;
    UnityEditor.EditorApplication.update -= cb;
    var rt = ((UnityEngine.Rendering.RTHandle)t.GetProperty("Accumulation").GetValue(state)).rt;
    int w = rt.width, h = rt.height;
    UnityEngine.Rendering.AsyncGPUReadback.Request(rt, 0, req =>
    {
        if (req.hasError) { d.SetData("restirSnapshotStatus", "error"); return; }
        var data = req.GetData<float>().ToArray();
        var bytes = new byte[8 + data.Length * 4];
        System.BitConverter.GetBytes(w).CopyTo(bytes, 0);
        System.BitConverter.GetBytes(h).CopyTo(bytes, 4);
        System.Buffer.BlockCopy(data, 0, bytes, 8, data.Length * 4);
        System.IO.File.WriteAllBytes(parts[2], bytes);
        d.SetData("restirSnapshotStatus", "written " + frames);
    });
};
UnityEditor.EditorApplication.update += cb;
return "started";
