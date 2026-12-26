// Runs converge jobs back to back: "dir/name/mode/frames;...", from AppDomain "kiyQueue". Each restarts the accumulation,
// sets the resampling mode (denoiser None) on the volume's runtime profile copy, waits, and writes float32 RGBA results.
var d = System.AppDomain.CurrentDomain;
var jobs = new System.Collections.Generic.Queue<string[]>();
foreach (var j in ((string)d.GetData("kiyQueue")).Split(';')) jobs.Enqueue(j.Split('/'));
var t = System.Type.GetType("Illusion.Rendering.RayTracedGlobalIllumination, Illusion.RenderPipelines");
UnityEngine.Rendering.VolumeProfile prof = null;
foreach (var v in UnityEngine.Object.FindObjectsByType<UnityEngine.Rendering.Volume>(UnityEngine.FindObjectsSortMode.None)) if (v.sharedProfile != null && v.sharedProfile.Has(t)) prof = v.profile;
UnityEngine.Rendering.VolumeComponent comp; prof.TryGet(t, out comp);
void Set(string n, string value) { var p = t.GetField(n).GetValue(comp); var vp = p.GetType().GetProperty("value"); vp.SetValue(p, System.Enum.Parse(vp.PropertyType, value)); }
var cfg = Illusion.Rendering.IllusionRuntimeRenderingConfig.Get();
cfg.RayTracedGlobalIlluminationDebugView = Illusion.Rendering.RayTracedGIDebugView.None;
Set("denoiser", "None");
var asset = UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline as UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset;
var rendererData = typeof(UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset).GetField("m_RendererDataList", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(asset) as UnityEngine.Rendering.Universal.ScriptableRendererData[];
object pass = null;
foreach (var f in rendererData[0].rendererFeatures) { var fi = f.GetType().GetField("_rayTracedGlobalIlluminationPass", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic); if (fi != null) pass = fi.GetValue(f); }
var dict = pass.GetType().GetField("_contexts", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(pass) as System.Collections.IDictionary;
var log = new System.Collections.Generic.List<string>(); d.SetData("kiyQueueLog", log);
string root = "/tmp/claude-1000/s/568808769111/scratchpad/conv/";
string[] job = null; int phase = 0, mark = 0, last = -1;
UnityEditor.EditorApplication.CallbackFunction cb = null;
cb = () => { int fr = UnityEngine.Time.frameCount; if (fr == last) return; last = fr;
  if (!UnityEngine.Application.isPlaying) { UnityEditor.EditorApplication.update -= cb; return; }
  object ctx = null; foreach (System.Collections.DictionaryEntry e in dict) ctx = e.Value;
  if (job == null) { if (jobs.Count == 0) { UnityEditor.EditorApplication.update -= cb; log.Add("all done"); return; }
    job = jobs.Dequeue(); Set("resamplingMode", job[2]);
    // Optional fifth field: name=value pairs, comma-separated, for bool and float parameters.
    if (job.Length > 4) foreach (var kv in job[4].Split(',')) { var parts = kv.Split('='); var p = t.GetField(parts[0]).GetValue(comp);
      if (p is UnityEngine.Rendering.BoolParameter b) b.value = bool.Parse(parts[1]);
      else if (p is UnityEngine.Rendering.FloatParameter fp) fp.value = float.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture);
      else if (p is UnityEngine.Rendering.IntParameter ip) ip.value = int.Parse(parts[1]);
      else { var vp = p.GetType().GetProperty("value"); vp.SetValue(p, System.Enum.Parse(vp.PropertyType, parts[1])); } } cfg.EnableRayTracedGlobalIlluminationAccumulation = false; phase = 0; mark = fr; return; }
  if (phase == 0 && fr - mark >= 3) { cfg.EnableRayTracedGlobalIlluminationAccumulation = true; phase = 1; mark = fr; return; }
  if (phase == 1 && fr - mark >= int.Parse(job[3])) {
    int accumulated = (int)ctx.GetType().GetProperty("AccumulatedFrames").GetValue(ctx);
    string dir = root + job[0] + "/"; System.IO.Directory.CreateDirectory(dir); string name = job[1]; var current = job;
    foreach (var tex in new[] { "Accumulation", "SpecularAccumulation" }) {
      var rt = (ctx.GetType().GetProperty(tex).GetValue(ctx) as UnityEngine.Rendering.RTHandle).rt; int w = rt.width, h = rt.height;
      string file = dir + name + (tex == "Accumulation" ? "_diffuse.bin" : "_specular.bin");
      UnityEngine.Rendering.AsyncGPUReadback.Request(rt, 0, req => { if (req.hasError) { log.Add(file + " error"); return; }
        var data = req.GetData<float>().ToArray(); var bytes = new byte[8 + data.Length * 4];
        System.BitConverter.GetBytes(w).CopyTo(bytes, 0); System.BitConverter.GetBytes(h).CopyTo(bytes, 4);
        System.Buffer.BlockCopy(data, 0, bytes, 8, data.Length * 4); System.IO.File.WriteAllBytes(file, bytes); }); }
    log.Add($"{job[0]}/{name} mode={job[2]} accumulated={accumulated}"); job = null; } };
UnityEditor.EditorApplication.update += cb;
return jobs.Count;
