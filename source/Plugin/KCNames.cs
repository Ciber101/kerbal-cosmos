// KerbalCosmos: your own names for procedural stars, planets and moons (Alt+N in Free camera with one selected). Kept in the save
// (KCProxyScenario NAMES), keyed by the object's generated name, which is stable: the same star always gets the same one.
using System;
using System.Collections.Generic;
using UnityEngine;

namespace KerbalCosmos
{
    public static class KCNames
    {
        static readonly Dictionary<string, string> map = new Dictionary<string, string>();

        public static IEnumerable<KeyValuePair<string, string>> All { get { return map; } }
        public static string Get(string original) { string n; return original != null && map.TryGetValue(original, out n) ? n : null; }
        public static string Display(string original) { return Get(original) ?? original; }
        /// <summary>A star's own name, else the first of its catalog names ("Alpha Centauri B/ALF Cen B/..." -> "Alpha Centauri B").</summary>
        public static string Star(string starName)
        {
            string c = Get(starName); if (c != null) return c;
            if (starName == null) return "";
            int i = starName.IndexOf('/'); return KCCatalog.Display(i > 0 ? starName.Substring(0, i) : starName);
        }
        /// <summary>A planet or moon: its own name, else its star's short name and its letter ("Alpha Centauri B g", "... g I").</summary>
        public static string Body(KCPlanets.Body b)
        {
            if (b == null) return "";
            string c = Get(b.name); if (c != null) return c;
            string sn = b.sys != null ? b.sys.starName : null;
            if (sn != null && b.name != null && b.name.StartsWith(sn)) return Star(sn) + b.name.Substring(sn.Length);
            return Star(b.name);
        }

        public static void Set(string original, string name)
        {
            if (string.IsNullOrEmpty(original)) return;
            name = (name ?? "").Replace("{", "(").Replace("}", ")").Replace("=", "-").Replace("\n", " ").Replace("\r", " ").Replace("//", "/").Trim();
            if (name.Length == 0 || name == original) map.Remove(original); else map[original] = name;
            Debug.Log("[KerbalCosmos.Names] " + original + " -> " + (name.Length > 0 ? name : "(original)"));
            KCProxies.ApplyNames();
        }

        public static void Save(ConfigNode n)
        {
            if (map.Count == 0) return;
            ConfigNode nn = n.AddNode("NAMES");
            foreach (KeyValuePair<string, string> kv in map) { ConfigNode e = nn.AddNode("NAME"); e.AddValue("of", kv.Key); e.AddValue("is", kv.Value); }
        }

        public static void Load(ConfigNode n)
        {
            map.Clear();
            ConfigNode nn = n != null ? n.GetNode("NAMES") : null; if (nn == null) return;
            foreach (ConfigNode e in nn.GetNodes("NAME")) { string a = e.GetValue("of"), b = e.GetValue("is"); if (!string.IsNullOrEmpty(a) && !string.IsNullOrEmpty(b)) map[a] = b; }
        }
    }
}
