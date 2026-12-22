// Average whole-frame time (editor, unscaled) over the next 300 frames. Run once to start, again to read.
var d = System.AppDomain.CurrentDomain;
var result = (string)d.GetData("restirFrameTime");
if (result != null && result != "running") { d.SetData("restirFrameTime", null); return result; }
if (result == "running") return "running";
d.SetData("restirFrameTime", "running");
int frames = 0; double sum = 0; float max = 0;
UnityEditor.EditorApplication.CallbackFunction cb = null;
int last = -1;
cb = () =>
{
    if (UnityEngine.Time.frameCount == last) return;
    last = UnityEngine.Time.frameCount;
    float dt = UnityEngine.Time.unscaledDeltaTime;
    if (++frames > 10) { sum += dt; if (dt > max) max = dt; }
    if (frames >= 310)
    {
        UnityEditor.EditorApplication.update -= cb;
        d.SetData("restirFrameTime", $"mean {sum / 300 * 1000:F2} ms, max {max * 1000:F2} ms");
    }
};
UnityEditor.EditorApplication.update += cb;
return "started";
