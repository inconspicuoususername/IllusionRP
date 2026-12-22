// Turns ReSTIR GI on in the runtime copy of the global volume's profile, with the view in AppDomain "restirView".
var view = (string)System.AppDomain.CurrentDomain.GetData("restirView") ?? "HitAlbedo";
foreach (var v in UnityEngine.Object.FindObjectsByType<UnityEngine.Rendering.Volume>(UnityEngine.FindObjectsSortMode.None))
{
    if (!v.isGlobal) continue;
    var profile = v.profile;
    if (!profile.TryGet<ReSTIRGI.ReSTIRGISettings>(out var s)) s = profile.Add<ReSTIRGI.ReSTIRGISettings>(true);
    s.active = true;
    s.enable.Override(true);
    s.debugView.Override((ReSTIRGI.ReSTIRGIDebugView)System.Enum.Parse(typeof(ReSTIRGI.ReSTIRGIDebugView), view));
    return "on in " + v.name + ", view " + s.debugView.value;
}
return "no global volume";
