// Hosts, turns the flashlight on (labelled dynamic) and RR off. Run again until it returns "ready".
var nm = Unity.Netcode.NetworkManager.Singleton;
if (UnityEngine.Time.frameCount < 300 || nm == null) return "starting, frame " + UnityEngine.Time.frameCount;
if (!nm.IsListening) { KIY.Scripts.Game.Entry.HostDirect(); return "hosting"; }
var fl = UnityEngine.Object.FindAnyObjectByType<KIY.Scripts.Players.PlayerFlashlight>();
if (fl == null) return "no flashlight yet";
var t = fl.GetType();
var nv = t.GetField("state", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(fl);
var vp = nv.GetType().GetProperty("Value");
var st = vp.GetValue(nv); st.GetType().GetField("On").SetValue(st, true); vp.SetValue(nv, st);
// Until the prefab carries it: the flashlight is a dynamic light.
if (fl.lamp.GetComponent<ReSTIRGI.ReSTIRGIDynamicLight>() == null) fl.lamp.gameObject.AddComponent<ReSTIRGI.ReSTIRGIDynamicLight>();
Illusion.Rendering.IllusionRuntimeRenderingConfig.Get().EnableRayReconstruction = false;
return "ready";
