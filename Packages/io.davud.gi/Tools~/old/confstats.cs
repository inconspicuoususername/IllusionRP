var r = (System.Collections.Generic.Dictionary<string, object>)System.AppDomain.CurrentDomain.GetData("kiyReadback");
if (!r.ContainsKey("conf") || !r.ContainsKey("lc")) return "pending";
var c = (byte[])r["conf"]; var s = (byte[])c.Clone(); System.Array.Sort(s);
int full = 0; double mean = 0; foreach (var b in c) { mean += b; if (b >= 254) full++; }
var l = (ushort[])r["lc"]; int nz = 0, neg = 0, full1 = 0, n = l.Length / 2; double sx = 0, sax = 0, sy = 0;
for (int i = 0; i < n; i++) { float x = UnityEngine.Mathf.HalfToFloat(l[2*i]), y = UnityEngine.Mathf.HalfToFloat(l[2*i+1]); if (x != 0) nz++; if (x < 0) neg++; if (y > 0 && System.Math.Abs(x) >= 0.999f * y) full1++; sx += x; sax += System.Math.Abs(x); sy += y; }
return new { confMean = mean / c.Length / 255.0, p5 = s[s.Length / 20] / 255.0, fullPct = 100.0 * full / c.Length,
  changeNonzeroPct = 100.0 * nz / n, negativePct = 100.0 * neg / n, fullChangePct = 100.0 * full1 / n,
  absChange = sy > 0 ? sax / sy : 0, signedChange = sy > 0 ? sx / sy : 0 };
