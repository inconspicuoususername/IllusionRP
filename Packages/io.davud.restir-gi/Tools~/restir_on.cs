// Turns ReSTIR GI on in the global volume's runtime profile (changes don't reach the asset). Settings come from the
// AppDomain value "restir", e.g. "view=None,accumulate=1,bounces=1,enable=1"; unnamed ones keep their value.
var args = (string)System.AppDomain.CurrentDomain.GetData("restir") ?? "";
// Prefer the global volume whose profile already has the GI settings (the camera can carry a global volume of its own).
var volumes = System.Linq.Enumerable.OrderBy(UnityEngine.Object.FindObjectsByType<UnityEngine.Rendering.Volume>(UnityEngine.FindObjectsSortMode.None),
    v => (v.HasInstantiatedProfile() ? v.profile : v.sharedProfile) is { } vp && vp.Has<ReSTIRGI.ReSTIRGISettings>() ? 0 : 1);
foreach (var v in volumes)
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
            case "temporal": s.temporalReuse.Override(kv[1] == "1"); break;
            case "history": s.historyLength.Override(int.Parse(kv[1])); break;
            case "spatial": s.spatialSamples.Override(int.Parse(kv[1])); break;
            case "radius": s.spatialRadius.Override(float.Parse(kv[1], System.Globalization.CultureInfo.InvariantCulture)); break;
            case "weights": s.misWeights.Override((ReSTIRGI.ReSTIRGIMisWeights)System.Enum.Parse(typeof(ReSTIRGI.ReSTIRGIMisWeights), kv[1])); break;
            case "permutation": s.permutationSampling.Override(kv[1] == "1"); break;
            case "lightRays": s.lightTracedRays.Override(int.Parse(kv[1])); break;
            case "lightCandidates": s.lightCandidates.Override(int.Parse(kv[1])); break;
            case "boost": s.disocclusionBoost.Override(int.Parse(kv[1])); break;
            case "change": s.changeHandling.Override(kv[1] == "1"); break;
            case "sensitivity": s.changeSensitivity.Override(float.Parse(kv[1], System.Globalization.CultureInfo.InvariantCulture)); break;
        }
    }
    return $"{v.name}: enable={s.enable.value} view={s.debugView.value} accumulate={s.accumulate.value} bounces={s.bounces.value} denoiser={s.denoiser.value} antiFirefly={s.antiFirefly.value} temporal={s.temporalReuse.value} history={s.historyLength.value} spatial={s.spatialSamples.value} radius={s.spatialRadius.value} weights={s.misWeights.value} permutation={s.permutationSampling.value} change={s.changeHandling.value} sensitivity={s.changeSensitivity.value} lightRays={s.lightTracedRays.value} lightCandidates={s.lightCandidates.value} boost={s.disocclusionBoost.value}";
}
return "no global volume";
