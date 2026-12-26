// Converges the raw RTGI (denoiser None) for the resampling mode in AppDomain "kiyConvMode" over "kiyConvFrames" frames,
// then writes the accumulated diffuse and specular as float32 RGBA to scratchpad/conv/<mode>_{diffuse,specular}.bin.
var d = System.AppDomain.CurrentDomain;
string modeName = (string)d.GetData("kiyConvMode");
int frames = (int)d.GetData("kiyConvFrames");
var t = System.Type.GetType("Illusion.Rendering.RayTracedGlobalIllumination, Illusion.RenderPipelines");
UnityEngine.Rendering.VolumeProfile prof = null;
foreach (var v in UnityEngine.Object.FindObjectsByType<UnityEngine.Rendering.Volume>(UnityEngine.FindObjectsSortMode.None)) if (v.sharedProfile != null && v.sharedProfile.Has(t)) prof = v.profile;
UnityEngine.Rendering.VolumeComponent comp; prof.TryGet(t, out comp);
object Param(string n) => t.GetField(n).GetValue(comp);
void Set(string n, string enumValue) { var p = Param(n); var vp = p.GetType().GetProperty("value"); vp.SetValue(p, System.Enum.Parse(vp.PropertyType, enumValue)); }
if (d.GetData("kiyConvSaved") == null) d.SetData("kiyConvSaved", Param("resamplingMode").GetType().GetProperty("value").GetValue(Param("resamplingMode")).ToString() + "|" + Param("denoiser").GetType().GetProperty("value").GetValue(Param("denoiser")).ToString());
Set("resamplingMode", modeName);
Set("denoiser", "None");
var cfg = Illusion.Rendering.IllusionRuntimeRenderingConfig.Get();
// Off for a few frames first: the accumulation restarts only when the view, scene or lights change, not the mode.
cfg.EnableRayTracedGlobalIlluminationAccumulation = false;
cfg.RayTracedGlobalIlluminationDebugView = Illusion.Rendering.RayTracedGIDebugView.None;
var asset = UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline as UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset;
var rendererData = typeof(UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset).GetField("m_RendererDataList", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(asset) as UnityEngine.Rendering.Universal.ScriptableRendererData[];
object pass = null;
foreach (var f in rendererData[0].rendererFeatures) { var fi = f.GetType().GetField("_rayTracedGlobalIlluminationPass", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic); if (fi != null) pass = fi.GetValue(f); }
var dict = pass.GetType().GetField("_contexts", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(pass) as System.Collections.IDictionary;
var status = new System.Collections.Generic.Dictionary<string, object>(); d.SetData("kiyConvStatus", status);
status["state"] = "running";
int start = UnityEngine.Time.frameCount, last = -1; bool requested = false;
string dir = "/tmp/claude-1000/s/568808769111/scratchpad/conv/";
UnityEditor.EditorApplication.CallbackFunction cb = null;
cb = () => { int fr = UnityEngine.Time.frameCount; if (fr == last) return; last = fr;
  if (!UnityEngine.Application.isPlaying) { UnityEditor.EditorApplication.update -= cb; return; }
  if (fr - start < 3) return;
  if (fr - start == 3) { cfg.EnableRayTracedGlobalIlluminationAccumulation = true; start += 3; return; }
  object ctx = null; foreach (System.Collections.DictionaryEntry e in dict) ctx = e.Value;
  status["accumulated"] = ctx.GetType().GetProperty("AccumulatedFrames").GetValue(ctx);
  if (requested || fr - start < frames) return;
  requested = true; UnityEditor.EditorApplication.update -= cb;
  status["final"] = ctx.GetType().GetProperty("AccumulatedFrames").GetValue(ctx);
  foreach (var name in new[] { "Accumulation", "SpecularAccumulation" }) {
    var rt = (ctx.GetType().GetProperty(name).GetValue(ctx) as UnityEngine.Rendering.RTHandle)?.rt; if (rt == null) { status[name] = "null"; continue; }
    int w = rt.width, h = rt.height; string file = dir + modeName + (name == "Accumulation" ? "_diffuse.bin" : "_specular.bin");
    UnityEngine.Rendering.AsyncGPUReadback.Request(rt, 0, req => { if (req.hasError) { status[name] = "error"; return; }
      var data = req.GetData<float>().ToArray(); var bytes = new byte[8 + data.Length * 4];
      System.BitConverter.GetBytes(w).CopyTo(bytes, 0); System.BitConverter.GetBytes(h).CopyTo(bytes, 4);
      System.Buffer.BlockCopy(data, 0, bytes, 8, data.Length * 4); System.IO.File.WriteAllBytes(file, bytes); status[name] = "written"; }); } };
UnityEditor.EditorApplication.update += cb;
return modeName;
