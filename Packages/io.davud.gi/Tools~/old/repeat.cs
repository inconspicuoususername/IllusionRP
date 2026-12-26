// Reads back the light change every 20 frames, 10 times, and records the share of samples reporting a full loss.
var d = System.AppDomain.CurrentDomain;
var asset = UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline as UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset;
var rendererData = typeof(UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset).GetField("m_RendererDataList", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(asset) as UnityEngine.Rendering.Universal.ScriptableRendererData[];
object pass = null;
foreach (var f in rendererData[0].rendererFeatures) { var fi = f.GetType().GetField("_rayTracedGlobalIlluminationPass", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic); if (fi != null) pass = fi.GetValue(f); }
var dict = pass.GetType().GetField("_contexts", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(pass) as System.Collections.IDictionary;
var log = new System.Collections.Generic.List<string>(); d.SetData("kiyRepeat", log);
int start = UnityEngine.Time.frameCount, last = -1, taken = 0;
UnityEditor.EditorApplication.CallbackFunction cb = null;
cb = () => { int fr = UnityEngine.Time.frameCount; if (fr == last) return; last = fr;
  if (taken >= 10 || !UnityEngine.Application.isPlaying) { UnityEditor.EditorApplication.update -= cb; return; }
  if ((fr - start) % 20 != 0) return; taken++;
  foreach (System.Collections.DictionaryEntry e in dict) { var ctx = e.Value;
    var lc = (ctx.GetType().GetProperty("LightChange").GetValue(ctx) as UnityEngine.Rendering.RTHandle).rt;
    int frame = fr;
    UnityEngine.Rendering.AsyncGPUReadback.Request(lc, 0, req => { if (req.hasError) return; var l = req.GetData<ushort>(); int n = l.Length / 2, nz = 0;
      for (int i = 0; i < n; i++) if (l[2*i] != 0 && l[2*i] != 0x8000) nz++; log.Add($"{frame}: {100.0 * nz / n:F3}%"); }); } };
UnityEditor.EditorApplication.update += cb;
return start;
