// Runs a list of measurements in play mode, one after another: for each, applies settings (keys as in restir_on.cs, with
// accumulate on), lets the reservoir history settle for 120 frames, restarts the accumulation and writes it at N frames
// like snapshot.cs. AppDomain "restirSweep" = "<settings>#<frames>#<path>;..." for camera "View".
// Poll AppDomain "restirSweepStatus" until it says "done". Needs a still view.
var d = System.AppDomain.CurrentDomain;
var jobs = ((string)d.GetData("restirSweep")).Split(new[] { ';' }, System.StringSplitOptions.RemoveEmptyEntries);
var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
var feature = System.Linq.Enumerable.First(UnityEngine.Resources.FindObjectsOfTypeAll<Illusion.Rendering.IllusionRendererFeature>(),
    f => typeof(Illusion.Rendering.IllusionRendererFeature).GetField("_externalRayTracedLighting", flags).GetValue(f) != null);
var lighting = typeof(Illusion.Rendering.IllusionRendererFeature).GetField("_externalRayTracedLighting", flags).GetValue(feature);
var cameras = (System.Collections.IDictionary)lighting.GetType().GetField("_cameras", flags).GetValue(lighting);
object state = null;
foreach (System.Collections.DictionaryEntry e in cameras)
    if ((string)e.Value.GetType().GetProperty("CameraName").GetValue(e.Value) == "View") state = e.Value;
if (state == null) return "no camera View";
var t = state.GetType();
ReSTIRGI.ReSTIRGISettings s = null;
foreach (var v in UnityEngine.Object.FindObjectsByType<UnityEngine.Rendering.Volume>(UnityEngine.FindObjectsSortMode.None))
    if (v.isGlobal && (v.HasInstantiatedProfile() ? v.profile : v.sharedProfile) is { } vp && vp.Has<ReSTIRGI.ReSTIRGISettings>())
    { v.profile.TryGet(out s); break; }
if (s == null) return "no global volume with ReSTIR GI settings";

System.Action<string> apply = settings =>
{
    foreach (var pair in settings.Split(new[] { ',' }, System.StringSplitOptions.RemoveEmptyEntries))
    {
        var kv = pair.Split('=');
        switch (kv[0])
        {
            case "bounces": s.bounces.Override(int.Parse(kv[1])); break;
            case "temporal": s.temporalReuse.Override(kv[1] == "1"); break;
            case "history": s.historyLength.Override(int.Parse(kv[1])); break;
            case "spatial": s.spatialSamples.Override(int.Parse(kv[1])); break;
            case "radius": s.spatialRadius.Override(float.Parse(kv[1], System.Globalization.CultureInfo.InvariantCulture)); break;
            case "weights": s.misWeights.Override((ReSTIRGI.ReSTIRGIMisWeights)System.Enum.Parse(typeof(ReSTIRGI.ReSTIRGIMisWeights), kv[1])); break;
            case "permutation": s.permutationSampling.Override(kv[1] == "1"); break;
            case "lightRays": s.lightTracedRays.Override(int.Parse(kv[1])); break;
            case "lightCandidates": s.lightCandidates.Override(int.Parse(kv[1])); break;
            case "boost": s.disocclusionBoost.Override(int.Parse(kv[1])); break;
            case "change": s.changeHandling.Override(kv[1] == "1"); break;
            default: throw new System.ArgumentException("unknown key " + kv[0]);
        }
    }
};

int job = -1, phaseStart = 0, phase = 0;
UnityEditor.EditorApplication.CallbackFunction cb = null;
cb = () =>
{
    if (!UnityEngine.Application.isPlaying) { UnityEditor.EditorApplication.update -= cb; d.SetData("restirSweepStatus", "stopped"); return; }
    int frame = UnityEngine.Time.frameCount;
    if (phase == 0)
    {
        if (++job >= jobs.Length) { UnityEditor.EditorApplication.update -= cb; d.SetData("restirSweepStatus", "done"); return; }
        apply(jobs[job].Split('#')[0]);
        s.accumulate.Override(false);
        phase = 1; phaseStart = frame;
        d.SetData("restirSweepStatus", $"job {job}: settling");
    }
    else if (phase == 1)
    {
        if (frame - phaseStart < 120) return;
        s.accumulate.Override(true);
        phase = 2;
    }
    else if (phase == 2)
    {
        var parts = jobs[job].Split('#');
        int frames = (int)t.GetProperty("AccumulatedFrames").GetValue(state);
        d.SetData("restirSweepStatus", $"job {job}: accumulating {frames}");
        if (frames < int.Parse(parts[1])) return;
        phase = 3;
        var rt = ((UnityEngine.Rendering.RTHandle)t.GetProperty("Accumulation").GetValue(state)).rt;
        int w = rt.width, h = rt.height;
        UnityEngine.Rendering.AsyncGPUReadback.Request(rt, 0, req =>
        {
            try
            {
                if (req.hasError) throw new System.Exception("readback failed");
                var data = req.GetData<float>().ToArray();
                var bytes = new byte[8 + data.Length * 4];
                System.BitConverter.GetBytes(w).CopyTo(bytes, 0);
                System.BitConverter.GetBytes(h).CopyTo(bytes, 4);
                System.Buffer.BlockCopy(data, 0, bytes, 8, data.Length * 4);
                System.IO.File.WriteAllBytes(parts[2], bytes);
            }
            catch (System.Exception e) { UnityEngine.Debug.LogError($"sweep job {job}: {e.Message}"); }
            phase = 0;
        });
    }
};
UnityEditor.EditorApplication.update += cb;
return $"started {jobs.Length} jobs";
