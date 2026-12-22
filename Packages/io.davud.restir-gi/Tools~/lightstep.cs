// Light step test in play mode (after setup.cs): holds the player still, settles, then turns the flashlight by a fixed
// angle once (or switches off the lights named by "off") and writes the GI at given frames after the step. The last
// one is the settled reference (lightstep.py).
// AppDomain "restirStep" = "out=<folder>,angle=15,off=,settle=300,after=1;2;4;8;16;32;64;128;256;600,signal=Denoised,pose=..."
// Files: s_####.bin (half resolution luminance, like motion.cs), meta.json. Poll AppDomain "restirStepStatus" for "done".
var d = System.AppDomain.CurrentDomain;
var args = new System.Collections.Generic.Dictionary<string, string>
{
    ["angle"] = "15", ["off"] = "", ["settle"] = "300", ["after"] = "1;2;4;8;16;32;64;128;256;600", ["signal"] = "Denoised", ["pose"] = "",
};
foreach (var pair in ((string)d.GetData("restirStep")).Split(new[] { ',' }, System.StringSplitOptions.RemoveEmptyEntries))
{
    var kv = pair.Split('=');
    args[kv[0]] = kv[1];
}
var inv = System.Globalization.CultureInfo.InvariantCulture;
string folder = args["out"];
System.IO.Directory.CreateDirectory(folder);
float angle = float.Parse(args["angle"], inv);
int settle = int.Parse(args["settle"]);
var after = System.Linq.Enumerable.ToArray(System.Linq.Enumerable.Select(args["after"].Split(';'), int.Parse));
int last = System.Linq.Enumerable.Max(after);

var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
var feature = System.Linq.Enumerable.First(UnityEngine.Resources.FindObjectsOfTypeAll<Illusion.Rendering.IllusionRendererFeature>(),
    f => typeof(Illusion.Rendering.IllusionRendererFeature).GetField("_externalRayTracedLighting", flags).GetValue(f) != null);
var lighting = typeof(Illusion.Rendering.IllusionRendererFeature).GetField("_externalRayTracedLighting", flags).GetValue(feature);
var cameras = (System.Collections.IDictionary)lighting.GetType().GetField("_cameras", flags).GetValue(lighting);
object state = null;
foreach (System.Collections.DictionaryEntry e in cameras)
    if ((string)e.Value.GetType().GetProperty("CameraName").GetValue(e.Value) == "View") state = e.Value;
if (state == null) return "no camera View";
var st = state.GetType();

var player = KIY.Scripts.Players.Player.Local;
var view = player.GetComponentInChildren<UnityEngine.Camera>();
var flashlight = player.GetComponentInChildren<KIY.Scripts.Players.PlayerFlashlight>();
var lamp = flashlight.lamp;
var position = player.transform.position;
var rotation = player.transform.rotation;
var viewRotation = view.transform.localRotation;
if (args["pose"] != "")
{
    var p = System.Linq.Enumerable.ToArray(System.Linq.Enumerable.Select(args["pose"].Split(';'), x => float.Parse(x, inv)));
    position = new UnityEngine.Vector3(p[0], p[1], p[2]);
    rotation = UnityEngine.Quaternion.Euler(0f, p[3], 0f);
    viewRotation = UnityEngine.Quaternion.Euler(p[4], 0f, 0f);
}
UnityEngine.Time.captureFramerate = 60;

int n = 0, pending = 0;
bool started = false;
UnityEngine.Vector3 lampPosition = default;
UnityEngine.Quaternion lampRotation = default;
string capture = null;

System.Action<UnityEngine.Rendering.RTHandle, string> request = (handle, path) =>
{
    var rt = handle.rt;
    bool half = rt.graphicsFormat == UnityEngine.Experimental.Rendering.GraphicsFormat.R16G16B16A16_SFloat;
    int w = rt.width, h = rt.height;
    pending++;
    UnityEngine.Rendering.AsyncGPUReadback.Request(rt, 0, req =>
    {
        try
        {
            if (req.hasError) throw new System.Exception("readback failed");
            int hw = w / 2, hh = h / 2;
            var output = new ushort[hw * hh];
            float[] f = half ? null : req.GetData<float>().ToArray();
            ushort[] hd = half ? req.GetData<ushort>().ToArray() : null;
            System.Func<int, float> lum = i => half
                ? 0.2126f * UnityEngine.Mathf.HalfToFloat(hd[i * 4]) + 0.7152f * UnityEngine.Mathf.HalfToFloat(hd[i * 4 + 1]) + 0.0722f * UnityEngine.Mathf.HalfToFloat(hd[i * 4 + 2])
                : 0.2126f * f[i * 4] + 0.7152f * f[i * 4 + 1] + 0.0722f * f[i * 4 + 2];
            for (int y = 0; y < hh; y++)
                for (int x = 0; x < hw; x++)
                {
                    int i = 2 * y * w + 2 * x;
                    output[y * hw + x] = UnityEngine.Mathf.FloatToHalf((lum(i) + lum(i + 1) + lum(i + w) + lum(i + w + 1)) * 0.25f);
                }
            var bytes = new byte[8 + output.Length * 2];
            System.BitConverter.GetBytes(hw).CopyTo(bytes, 0);
            System.BitConverter.GetBytes(hh).CopyTo(bytes, 4);
            System.Buffer.BlockCopy(output, 0, bytes, 8, output.Length * 2);
            System.IO.File.WriteAllBytes(path, bytes);
        }
        catch (System.Exception e) { UnityEngine.Debug.LogError($"light step capture {path}: {e.Message}"); }
        pending--;
    });
};

System.Action<UnityEngine.Rendering.ScriptableRenderContext, System.Collections.Generic.List<UnityEngine.Camera>> begin = null, end = null;
System.Action finish = () =>
{
    UnityEngine.Rendering.RenderPipelineManager.beginContextRendering -= begin;
    UnityEngine.Rendering.RenderPipelineManager.endContextRendering -= end;
    UnityEngine.Time.captureFramerate = 0;
    if (flashlight != null) flashlight.enabled = true;
    if (args["off"] != "")
        foreach (var l in UnityEngine.Object.FindObjectsByType<UnityEngine.Light>(UnityEngine.FindObjectsInactive.Include, UnityEngine.FindObjectsSortMode.None))
            if (l.name == args["off"]) l.enabled = true;
};
begin = (ctx, list) =>
{
    if (!list.Contains(view)) return;
    if (!UnityEngine.Application.isPlaying) { finish(); d.SetData("restirStepStatus", "stopped"); return; }
    n++;
    capture = null;
    player.transform.SetPositionAndRotation(position, rotation);
    view.transform.localRotation = viewRotation;
    // The lamp follows the view while settling, then stays put from here on.
    if (n == settle)
    {
        flashlight.enabled = false;
        lampPosition = lamp.transform.position;
        lampRotation = lamp.transform.rotation;
        started = true;
    }
    if (!started) { d.SetData("restirStepStatus", $"settling {n}"); return; }
    int k = n - settle; // frames since the step; the step happens at k = 1
    lamp.transform.SetPositionAndRotation(lampPosition, k >= 1 ? UnityEngine.Quaternion.Euler(0f, -angle, 0f) * lampRotation : lampRotation);
    if (k == 1 && args["off"] != "")
        foreach (var l in UnityEngine.Object.FindObjectsByType<UnityEngine.Light>(UnityEngine.FindObjectsSortMode.None))
            if (l.name == args["off"]) l.enabled = false;
    if (System.Array.IndexOf(after, k) >= 0 || k == 0) capture = $"s_{k:0000}.bin";
    d.SetData("restirStepStatus", $"after {k}");
    if (k > last)
    {
        if (pending > 0) return;
        finish();
        System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "meta.json"),
            "{" + $"\"angle\":{angle.ToString(inv)},\"settle\":{settle},\"after\":[{string.Join(",", after)}],\"signal\":\"{args["signal"]}\",\"relax\":\"{(string)d.GetData("restirRelax") ?? ""}\"" + "}");
        d.SetData("restirStepStatus", "done");
    }
};
end = (ctx, list) =>
{
    if (capture == null || !list.Contains(view)) return;
    request((UnityEngine.Rendering.RTHandle)st.GetProperty(args["signal"]).GetValue(state), System.IO.Path.Combine(folder, capture));
    capture = null;
};
UnityEngine.Rendering.RenderPipelineManager.beginContextRendering += begin;
UnityEngine.Rendering.RenderPipelineManager.endContextRendering += end;
d.SetData("restirStepStatus", "started");
return $"started: lamp turns {angle} deg after {settle} frames";
