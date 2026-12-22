// Hosts, turns the flashlight on and RR off. Run again until it returns "ready".
var nm = Unity.Netcode.NetworkManager.Singleton;
if (UnityEngine.Time.frameCount < 300 || nm == null) return "starting, frame " + UnityEngine.Time.frameCount;
if (!nm.IsListening) { KIY.Scripts.Game.Entry.HostDirect(); return "hosting"; }
var fl = UnityEngine.Object.FindAnyObjectByType<KIY.Scripts.Players.PlayerFlashlight>();
if (fl == null) return "no flashlight yet";
var t = fl.GetType();
var nv = t.GetField("state", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(fl);
var vp = nv.GetType().GetProperty("Value");
var st = vp.GetValue(nv); st.GetType().GetField("On").SetValue(st, true); vp.SetValue(nv, st);
Illusion.Rendering.IllusionRuntimeRenderingConfig.Get().EnableRayReconstruction = false;
return "ready";
