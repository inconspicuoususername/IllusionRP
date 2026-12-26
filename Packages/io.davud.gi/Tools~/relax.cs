// Overrides RELAX settings through VulkanRayTracedGIDenoiser.RelaxOverride, from AppDomain "restirRelax",
// e.g. "historyFix=0,stride=14,prepass=30,fast=6,atrous=5,antiFirefly=0". Empty clears the override.
var text = (string)System.AppDomain.CurrentDomain.GetData("restirRelax") ?? "";
var type = System.Type.GetType("Illusion.Rendering.RayTracedGlobalIllumination.Vulkan.VulkanRayTracedGIDenoiser, Illusion.RenderPipelines");
if (type == null)
    foreach (var a in System.AppDomain.CurrentDomain.GetAssemblies())
        if ((type = a.GetType("Illusion.Rendering.RayTracedGlobalIllumination.Vulkan.VulkanRayTracedGIDenoiser")) != null) break;
var field = type.GetField("RelaxOverride", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
if (text == "") { field.SetValue(null, null); return "cleared"; }
var pairs = text.Split(new[] { ',' }, System.StringSplitOptions.RemoveEmptyEntries);
var inv = System.Globalization.CultureInfo.InvariantCulture;
System.Func<VulkanRT.Nrd.RelaxSettings, VulkanRT.Nrd.RelaxSettings> hook = settings =>
{
    foreach (var pair in pairs)
    {
        var kv = pair.Split('=');
        switch (kv[0])
        {
            case "historyFix": settings.historyFixFrameNum = uint.Parse(kv[1]); break;
            case "stride": settings.historyFixBasePixelStride = settings.historyFixAlternatePixelStride = uint.Parse(kv[1]); break;
            case "prepass": settings.diffusePrepassBlurRadius = float.Parse(kv[1], inv); break;
            case "fast": settings.diffuseMaxFastAccumulatedFrameNum = uint.Parse(kv[1]); break;
            case "max": settings.diffuseMaxAccumulatedFrameNum = uint.Parse(kv[1]); break;
            case "atrous": settings.atrousIterationNum = uint.Parse(kv[1]); break;
            case "varianceHistory": settings.spatialVarianceEstimationHistoryThreshold = uint.Parse(kv[1]); break;
            case "phi": settings.diffusePhiLuminance = float.Parse(kv[1], inv); break;
            case "antiFirefly": settings.enableAntiFirefly = kv[1] == "1"; break;
        }
    }
    return settings;
};
field.SetValue(null, hook);
return "set " + text;
