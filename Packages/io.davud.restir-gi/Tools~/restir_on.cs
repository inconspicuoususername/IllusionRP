// Turns ReSTIR GI on in the global volume's runtime profile (changes don't reach the asset). Settings come from the
// AppDomain value "restir", e.g. "view=None,accumulate=1,bounces=1,enable=1"; unnamed ones keep their value.
var args = (string)System.AppDomain.CurrentDomain.GetData("restir") ?? "";
foreach (var v in UnityEngine.Object.FindObjectsByType<UnityEngine.Rendering.Volume>(UnityEngine.FindObjectsSortMode.None))
{
    if (!v.isGlobal) continue;
    var profile = v.profile;
    if (!profile.TryGet<ReSTIRGI.ReSTIRGISettings>(out var s)) s = profile.Add<ReSTIRGI.ReSTIRGISettings>(true);
    s.active = true;
    s.enable.Override(true);
    foreach (var pair in args.Split(new[] { ',' }, System.StringSplitOptions.RemoveEmptyEntries))
    {
        var kv = pair.Split('=');
        switch (kv[0])
        {
            case "enable": s.enable.Override(kv[1] == "1"); break;
            case "view": s.debugView.Override((ReSTIRGI.ReSTIRGIDebugView)System.Enum.Parse(typeof(ReSTIRGI.ReSTIRGIDebugView), kv[1])); break;
            case "accumulate": s.accumulate.Override(kv[1] == "1"); break;
            case "bounces": s.bounces.Override(int.Parse(kv[1])); break;
            case "denoiser": s.denoiser.Override((ReSTIRGI.ReSTIRGIDenoiser)System.Enum.Parse(typeof(ReSTIRGI.ReSTIRGIDenoiser), kv[1])); break;
            case "antiFirefly": s.antiFirefly.Override(kv[1] == "1"); break;
        }
    }
    return $"{v.name}: enable={s.enable.value} view={s.debugView.value} accumulate={s.accumulate.value} bounces={s.bounces.value} denoiser={s.denoiser.value} antiFirefly={s.antiFirefly.value}";
}
return "no global volume";
