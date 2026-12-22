var s = (System.Collections.Generic.Dictionary<string, object>)System.AppDomain.CurrentDomain.GetData("kiyConvStatus");
var o = new System.Collections.Generic.List<string>(); foreach (var kv in s) o.Add(kv.Key + "=" + kv.Value); return string.Join(" ", o);
