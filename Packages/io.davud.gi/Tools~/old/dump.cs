// Dumps one frame's initial samples (secondary surface buffer) and the instrumented all-light irradiance at each hit
// (the specular light change texture) into scratchpad/nee/<AppDomain "kiyDumpName">.
var d = System.AppDomain.CurrentDomain; string name = (string)d.GetData("kiyDumpName");
var asset = UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline as UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset;
var rendererData = typeof(UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset).GetField("m_RendererDataList", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(asset) as UnityEngine.Rendering.Universal.ScriptableRendererData[];
object pass = null;
foreach (var f in rendererData[0].rendererFeatures) { var fi = f.GetType().GetField("_rayTracedGlobalIlluminationPass", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic); if (fi != null) pass = fi.GetValue(f); }
var dict = pass.GetType().GetField("_contexts", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(pass) as System.Collections.IDictionary;
object ctx = null; foreach (System.Collections.DictionaryEntry e in dict) ctx = e.Value;
var buf = ctx.GetType().GetProperty("SecondarySurfaces").GetValue(ctx) as UnityEngine.GraphicsBuffer;
var tex = (ctx.GetType().GetProperty("SpecularLightChange").GetValue(ctx) as UnityEngine.Rendering.RTHandle).rt;
var rp = ctx.GetType().GetProperty("ReservoirParameters").GetValue(ctx);
string dir = "/tmp/claude-1000/s/349621893883/scratchpad/nee/";
System.IO.File.WriteAllLines(dir + name + "_meta.txt", new[] { $"width {tex.width}", $"height {tex.height}", $"rowpitch {rp.GetType().GetField("ReservoirBlockRowPitch").GetValue(rp)}", $"arraypitch {rp.GetType().GetField("ReservoirArrayPitch").GetValue(rp)}" });
var st = new System.Collections.Generic.Dictionary<string, int>(); d.SetData("kiyDump", st);
UnityEngine.Rendering.AsyncGPUReadback.Request(buf, req => { if (!req.hasError) { System.IO.File.WriteAllBytes(dir + name + "_secondary.bin", req.GetData<byte>().ToArray()); st["s"] = 1; } });
UnityEngine.Rendering.AsyncGPUReadback.Request(tex, 0, req => { if (!req.hasError) { System.IO.File.WriteAllBytes(dir + name + "_all.bin", req.GetData<byte>().ToArray()); st["a"] = 1; } });
return name;
