// Moves the local player (mode from AppDomain "kiyMode": 0 still, 1 strafe, 2 turn) and reads back the RTGI light change
// and confidence 60 frames in, while still moving. Read the result with confstats.cs.
var d = System.AppDomain.CurrentDomain;
int mode = (int)d.GetData("kiyMode");
var p = KIY.Scripts.Players.Player.Local;
var cc = p.GetComponent<UnityEngine.CharacterController>();
var asset = UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline as UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset;
var rendererData = typeof(UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset).GetField("m_RendererDataList", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(asset) as UnityEngine.Rendering.Universal.ScriptableRendererData[];
object pass = null;
foreach (var f in rendererData[0].rendererFeatures) { var fi = f.GetType().GetField("_rayTracedGlobalIlluminationPass", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic); if (fi != null) pass = fi.GetValue(f); }
var dict = pass.GetType().GetField("_contexts", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(pass) as System.Collections.IDictionary;
var results = new System.Collections.Generic.Dictionary<string, object>();
d.SetData("kiyReadback", results);
int start = UnityEngine.Time.frameCount, last = -1;
UnityEditor.EditorApplication.CallbackFunction cb = null;
cb = () => {
  int fr = UnityEngine.Time.frameCount; if (fr == last) return; last = fr;
  int t = fr - start; float dt = UnityEngine.Time.deltaTime;
  if (!UnityEngine.Application.isPlaying || t > 90) { UnityEditor.EditorApplication.update -= cb; return; }
  float s = t < 45 ? 1f : -1f;
  if (mode == 1) cc.Move(p.transform.right * s * 1.5f * dt);
  if (mode == 2) p.transform.Rotate(0f, s * 60f * dt, 0f);
  if (t == 60) foreach (System.Collections.DictionaryEntry e in dict) { var ctx = e.Value;
    var conf = (ctx.GetType().GetProperty("Confidence").GetValue(ctx) as UnityEngine.Rendering.RTHandle).rt;
    var lc = (ctx.GetType().GetProperty("LightChange").GetValue(ctx) as UnityEngine.Rendering.RTHandle).rt;
    UnityEngine.Rendering.AsyncGPUReadback.Request(conf, 0, req => { if (!req.hasError) results["conf"] = req.GetData<byte>().ToArray(); });
    UnityEngine.Rendering.AsyncGPUReadback.Request(lc, 0, req => { if (!req.hasError) results["lc"] = req.GetData<ushort>().ToArray(); });
    results["w"] = conf.width; results["h"] = conf.height; }
};
UnityEditor.EditorApplication.update += cb;
return start;
