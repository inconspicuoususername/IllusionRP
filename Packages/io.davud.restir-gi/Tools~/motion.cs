// Motion test in play mode (after setup.cs): turns the local player left at a fixed rate per rendered frame and writes
// the GI of every frame, then holds each listed pose still and writes the converged GI there as the reference.
// Rotation only, so new pixels only appear at the screen edge and a pixel's age follows from the turn rate (motion.py).
// AppDomain "restirMotion" = "out=<folder>,turn=2,frames=40,settle=240,refs=8;16;24;32,refFrames=240,lamp=frozen,signal=Denoised"
//   lamp: frozen (light stays where it was at the start) or follow (the game's own aim, lag and distance scale).
//   signal: Denoised (reference: still frame after refFrames, plus ref2 60 frames later for the noise floor)
//           or Radiance (raw reuse output; reference: the accumulation at refFrames frames).
//   pose=x;y;z;yaw;pitch starts from a fixed pose instead of the current one.
// Files: m_###.bin / ref_###.bin / ref2_###.bin are half resolution luminance (int32 w, int32 h, float16 data), meta.json.
// Poll AppDomain "restirMotionStatus" until it says "done".
var d = System.AppDomain.CurrentDomain;
var args = new System.Collections.Generic.Dictionary<string, string>
{
    ["turn"] = "2", ["frames"] = "40", ["settle"] = "240", ["refs"] = "8;16;24;32", ["refFrames"] = "240",
    ["lamp"] = "frozen", ["signal"] = "Denoised", ["pose"] = "",
};
foreach (var pair in ((string)d.GetData("restirMotion")).Split(new[] { ',' }, System.StringSplitOptions.RemoveEmptyEntries))
{
    var kv = pair.Split('=');
    args[kv[0]] = kv[1];
}
var inv = System.Globalization.CultureInfo.InvariantCulture;
string folder = args["out"];
System.IO.Directory.CreateDirectory(folder);
float turn = float.Parse(args["turn"], inv);
int frames = int.Parse(args["frames"]), settle = int.Parse(args["settle"]), refFrames = int.Parse(args["refFrames"]);
var refs = System.Linq.Enumerable.ToArray(System.Linq.Enumerable.Select(args["refs"].Split(';'), int.Parse));
bool raw = args["signal"] == "Radiance";
bool frozen = args["lamp"] == "frozen";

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
// The global volume whose profile has the GI settings; v.profile gives a runtime copy, so the asset stays as it is.
ReSTIRGI.ReSTIRGISettings s = null;
foreach (var v in UnityEngine.Object.FindObjectsByType<UnityEngine.Rendering.Volume>(UnityEngine.FindObjectsSortMode.None))
    if (v.isGlobal && (v.HasInstantiatedProfile() ? v.profile : v.sharedProfile) is { } vp && vp.Has<ReSTIRGI.ReSTIRGISettings>())
    { v.profile.TryGet(out s); break; }
if (s == null) return "no global volume with ReSTIR GI settings";

var player = KIY.Scripts.Players.Player.Local;
if (player == null) return "no local player";
var view = player.GetComponentInChildren<UnityEngine.Camera>();
var flashlight = player.GetComponentInChildren<KIY.Scripts.Players.PlayerFlashlight>();
var position = player.transform.position;
float yaw0 = player.transform.eulerAngles.y;
var viewRotation = view.transform.localRotation;
if (args["pose"] != "")
{
    var p = System.Linq.Enumerable.ToArray(System.Linq.Enumerable.Select(args["pose"].Split(';'), x => float.Parse(x, inv)));
    position = new UnityEngine.Vector3(p[0], p[1], p[2]);
    yaw0 = p[3];
    viewRotation = UnityEngine.Quaternion.Euler(p[4], 0f, 0f);
}
// frozen: the flashlight stays where it was when the turn starts. follow: the lamp pose and intensity of each reference
// frame are recorded during the turn and replayed while holding it, so the reference has the same lighting.
var lamp = flashlight.lamp;
var lampPosition = UnityEngine.Vector3.zero;
var lampRotation = UnityEngine.Quaternion.identity;
var recorded = new System.Collections.Generic.Dictionary<int, (UnityEngine.Vector3 position, UnityEngine.Quaternion rotation, float intensity)>();
UnityEngine.Time.captureFramerate = 60;

// Phases: settle at the start pose, turn (capturing), then per reference: hold, capture (and ref2).
int n = 0, phase = 0, phaseStart = 0, refIndex = 0, pending = 0;
float yaw = yaw0;
string capture = null; // file name to write after this frame renders
string captureTexture = null;
var log = new System.Text.StringBuilder();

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
                    float sum = lum(i) + lum(i + 1) + lum(i + w) + lum(i + w + 1);
                    output[y * hw + x] = UnityEngine.Mathf.FloatToHalf(sum * 0.25f);
                }
            var bytes = new byte[8 + output.Length * 2];
            System.BitConverter.GetBytes(hw).CopyTo(bytes, 0);
            System.BitConverter.GetBytes(hh).CopyTo(bytes, 4);
            System.Buffer.BlockCopy(output, 0, bytes, 8, output.Length * 2);
            System.IO.File.WriteAllBytes(path, bytes);
        }
        catch (System.Exception e) { UnityEngine.Debug.LogError($"motion capture {path}: {e.Message}"); }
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
    if (raw) s.accumulate.Override(false);
};

begin = (ctx, list) =>
{
    if (!list.Contains(view)) return;
    if (!UnityEngine.Application.isPlaying) { finish(); d.SetData("restirMotionStatus", "stopped"); return; }
    n++;
    capture = null;
    int motionFrame = 0; // the turn frame rendered now, 0 outside the turn
    // The reference held this frame, taken before the hold below moves on to the next one.
    int heldRef = phase == 2 && refIndex < refs.Length ? refs[refIndex] : -1;
    if (phase == 0)
    {
        yaw = yaw0;
        d.SetData("restirMotionStatus", $"settling {n - phaseStart}");
        if (n - phaseStart >= settle)
        {
            phase = 1; phaseStart = n;
            if (frozen) { flashlight.enabled = false; lampPosition = flashlight.transform.position; lampRotation = flashlight.transform.rotation; }
        }
    }
    if (phase == 1)
    {
        int i = n - phaseStart + 1;
        motionFrame = i;
        yaw = yaw0 - turn * i;
        capture = $"m_{i:000}.bin";
        captureTexture = raw ? "Radiance" : "Denoised";
        d.SetData("restirMotionStatus", $"turning {i}/{frames}");
        if (i >= frames) { phase = 2; phaseStart = n + 1; }
    }
    else if (phase == 2)
    {
        if (refIndex >= refs.Length)
        {
            if (pending > 0) { d.SetData("restirMotionStatus", "writing"); return; }
            finish();
            var meta = "{" + string.Join(",", new[]
            {
                $"\"turn\":{turn.ToString(inv)}", $"\"frames\":{frames}", $"\"settle\":{settle}", $"\"refFrames\":{refFrames}",
                $"\"refs\":[{string.Join(",", refs)}]", $"\"lamp\":\"{args["lamp"]}\"", $"\"signal\":\"{args["signal"]}\"",
                $"\"fov\":{view.fieldOfView.ToString(inv)}", $"\"aspect\":{view.aspect.ToString(inv)}",
                $"\"pose\":\"{position.x.ToString(inv)};{position.y.ToString(inv)};{position.z.ToString(inv)};{yaw0.ToString(inv)};{viewRotation.eulerAngles.x.ToString(inv)}\"",
                $"\"viewOffset\":\"{view.transform.localPosition.x.ToString(inv)};{view.transform.localPosition.y.ToString(inv)};{view.transform.localPosition.z.ToString(inv)}\"",
                $"\"relax\":\"{(string)d.GetData("restirRelax") ?? ""}\"",
            }) + "}";
            System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "meta.json"), meta);
            d.SetData("restirMotionStatus", "done");
            return;
        }
        int r = refs[refIndex];
        yaw = yaw0 - turn * r;
        int held = n - phaseStart;
        if (raw)
        {
            // Accumulation stays on through all references; the pose change restarts it.
            if (held == 0) s.accumulate.Override(true);
            int acc = (int)st.GetProperty("AccumulatedFrames").GetValue(state);
            d.SetData("restirMotionStatus", $"ref {r}: accumulating {acc}");
            if (held > 2 && acc >= refFrames)
            {
                capture = $"ref_{r:000}.bin"; captureTexture = "Accumulation";
                refIndex++; phaseStart = n + 1;
            }
        }
        else
        {
            d.SetData("restirMotionStatus", $"ref {r}: holding {held}");
            if (held == refFrames) { capture = $"ref_{r:000}.bin"; captureTexture = "Denoised"; }
            if (held == refFrames + 60) { capture = $"ref2_{r:000}.bin"; captureTexture = "Denoised"; refIndex++; phaseStart = n + 1; }
        }
    }
    player.transform.SetPositionAndRotation(position, UnityEngine.Quaternion.Euler(0f, yaw, 0f));
    view.transform.localRotation = viewRotation;
    if (frozen && phase > 0) flashlight.transform.SetPositionAndRotation(lampPosition, lampRotation);
    if (!frozen && motionFrame > 0 && System.Array.IndexOf(refs, motionFrame) >= 0)
        recorded[motionFrame] = (lamp.transform.position, lamp.transform.rotation, lamp.intensity);
    else if (!frozen && motionFrame == 0 && heldRef >= 0 && recorded.TryGetValue(heldRef, out var rec))
    {
        flashlight.enabled = false;
        lamp.transform.SetPositionAndRotation(rec.position, rec.rotation);
        lamp.intensity = rec.intensity;
    }
};
end = (ctx, list) =>
{
    if (capture == null || !list.Contains(view)) return;
    var handle = (UnityEngine.Rendering.RTHandle)st.GetProperty(captureTexture).GetValue(state);
    request(handle, System.IO.Path.Combine(folder, capture));
    capture = null;
};
UnityEngine.Rendering.RenderPipelineManager.beginContextRendering += begin;
UnityEngine.Rendering.RenderPipelineManager.endContextRendering += end;
d.SetData("restirMotionStatus", "started");
return $"started: yaw {yaw0:F1}, fov {view.fieldOfView:F1}, view offset {view.transform.localPosition}";
