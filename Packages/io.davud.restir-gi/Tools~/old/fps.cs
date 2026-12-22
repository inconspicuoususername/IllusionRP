// Sets light change sensitivity (AppDomain "kiySens") on the live profile and averages frame time over 300 frames.
var d = System.AppDomain.CurrentDomain;
float sens = (float)d.GetData("kiySens");
var t = System.Type.GetType("Illusion.Rendering.RayTracedGlobalIllumination, Illusion.RenderPipelines");
UnityEngine.Rendering.VolumeProfile prof = null;
foreach (var v in UnityEngine.Object.FindObjectsByType<UnityEngine.Rendering.Volume>(UnityEngine.FindObjectsSortMode.None)) if (v.sharedProfile != null && v.sharedProfile.Has(t)) prof = v.sharedProfile;
UnityEngine.Rendering.VolumeComponent comp; prof.TryGet(t, out comp);
((UnityEngine.Rendering.ClampedFloatParameter)t.GetField("lightChangeSensitivity").GetValue(comp)).value = sens;
var res = new double[2]; d.SetData("kiyFps", res);
int start = UnityEngine.Time.frameCount, last = -1; var sw = new System.Diagnostics.Stopwatch();
UnityEditor.EditorApplication.CallbackFunction cb = null;
cb = () => { int fr = UnityEngine.Time.frameCount; if (fr == last) return; last = fr; int k = fr - start;
  if (k == 60) sw.Start(); if (k == 360) { sw.Stop(); res[0] = sw.Elapsed.TotalMilliseconds / 300.0; res[1] = 1; UnityEditor.EditorApplication.update -= cb; } };
UnityEditor.EditorApplication.update += cb;
return sens;
