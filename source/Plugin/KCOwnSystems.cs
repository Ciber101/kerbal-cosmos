// KerbalCosmos: star systems made by the player. A KC_SYSTEM in any .cfg below GameData replaces the planets of the star it names (see
// OWN-SYSTEMS.md). A star somebody already has a craft at keeps the planets it had in that saved game.
using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace KerbalCosmos
{
    public static partial class KCPlanets
    {
        static Dictionary<string, ConfigNode> ownBy;
        static ConfigNode OwnOf(long key)
        {
            if (ownBy == null)
            {
                var d = new Dictionary<string, ConfigNode>(StringComparer.OrdinalIgnoreCase); if (GameDatabase.Instance == null) return null;
                foreach (ConfigNode n in GameDatabase.Instance.GetConfigNodes("KC_SYSTEM")) { string s = (n.GetValue("star") ?? "").Trim(); if (s == "") Debug.LogWarning("[KerbalCosmos.OwnSystems] a KC_SYSTEM without \"star = ...\" is left out"); else d[s] = n; }
                ownBy = d; if (d.Count > 0) Debug.Log("[KerbalCosmos.OwnSystems] own systems for: " + string.Join(", ", new List<string>(d.Keys).ToArray()));
            }
            if (ownBy.Count == 0) return null; long kind = key >> 56, low = key & ((1L << 56) - 1); string nm = kind == 0 && key >= 0 && low < KCCatalog.StarCount ? KCCatalog.StarName((int)low) : kind == 2 && low < KCMulti.Count ? KCMulti.Name((int)low) : null; if (nm == null) return null;
            foreach (string a in KCCatalog.Aliases(nm)) { ConfigNode r; if (ownBy.TryGetValue(a.Trim(), out r)) return r; } return null;
        }
        static double Num(ConfigNode n, string key, double usual, double lo, double hi)
        {
            string t = n.GetValue(key); if (t == null) return usual; double v; if (double.TryParse(t.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out v) && !double.IsNaN(v)) return Clamp(v, lo, hi);
            Debug.LogWarning("[KerbalCosmos.OwnSystems] " + key + " = " + t + " is not a number"); return usual;
        }
        static bool Col3(ConfigNode n, string key, ref Color c)
        {
            string t = n.GetValue(key); if (t == null) return false; string[] q = t.Split(','); float r, g, b; if (q.Length == 3 && float.TryParse(q[0].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out r) && float.TryParse(q[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out g) && float.TryParse(q[2].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out b)) { c = new Color(Mathf.Clamp01(r), Mathf.Clamp01(g), Mathf.Clamp01(b)); return true; }
            Debug.LogWarning("[KerbalCosmos.OwnSystems] " + key + " needs three numbers from 0 to 1: " + t); return false;
        }
        static void Own(Sys s, ConfigNode sys)
        {
            foreach (ConfigNode n in sys.GetNodes("PLANET"))
            {
                if (s.bodies.Count >= MOST) { Debug.LogWarning("[KerbalCosmos.OwnSystems] " + s.starName + ": no more than " + MOST + " planets and moons, the rest is left out"); break; }
                double mass = Num(n, "mass", 1, 1e-4, 5000), R = Num(n, "radius", 0, 0.03, 25), a = Num(n, "distance", 1, 0.003, 500); string ty = (n.GetValue("type") ?? "").Trim().ToLowerInvariant();
                var b = new Body { name = (n.GetValue("name") ?? s.starName + " " + Letters[Math.Min(s.bodies.Count, Letters.Length - 1)]).Trim(), massE = mass }; b.type = ty == "gas" ? 2 : ty == "icegiant" ? 4 : ty == "lava" ? 3 : ty == "icy" ? 1 : ty == "rocky" ? 0 : R > 7 || mass > 60 ? 2 : R > 1.75 || R == 0 && mass > 6 ? 4 : 0;
                Planet(s, b, a, Num(n, "eccentricity", 0.01, 0, 0.9), R); if (n.HasValue("inclination")) b.inc = Num(n, "inclination", 0, 0, 180) * Math.PI / 180; Ground(n, b);
                if (n.HasValue("rings")) { bool want = Yes(n, "rings"); if (!want) b.ring = false; else if (!b.ring) { b.ring = true; b.rIn = 1.4; b.rOut = 2.4; b.rc = Color.Lerp(b.c1, new Color(0.82f, 0.76f, 0.66f), 0.6f); b.rOpac = 0.8f; RingPlane(b, b.type == 2 || b.type == 4 ? b.axis : new Vector3d(0, 0, 1)); } }
                ConfigNode[] moons = n.GetNodes("MOON"); if (moons.Length == 0 && (!n.HasValue("moons") || Yes(n, "moons"))) continue; s.bodies.RemoveAll(q => q.parent == b); b.moons.Clear(); int k = 0;
                foreach (ConfigNode m in moons)
                {
                    if (s.bodies.Count >= MOST || k >= Roman.Length) break; int at = s.bodies.Count; Moon(s, b, k++, b.R * Num(m, "distance", 10 + 6 * k, 2, 400), Num(m, "mass", 0.01, 1e-6, 5), 0.008, 0.5); if (s.bodies.Count <= at) continue;
                    Body q = s.bodies[at]; if (m.HasValue("name")) q.name = m.GetValue("name").Trim(); if (m.HasValue("radius")) q.R = Num(m, "radius", 0.2, 0.01, 3) * RE; Ground(m, q); if (b.type == 2 || b.type == 4) About(s, q, b.axis);
                }
            }
        }
        static bool Yes(ConfigNode n, string key) { string t = (n.GetValue(key) ?? "").Trim().ToLowerInvariant(); return t == "true" || t == "yes" || t == "1"; }
        // water, air and colours as asked for, whatever would be likely
        static void Ground(ConfigNode n, Body b)
        {
            bool any = false; if (n.HasValue("air")) { b.atmo = (float)Num(n, "air", 0, 0, 1); any = true; } if (n.HasValue("water")) { b.water = (float)Num(n, "water", 0, 0, 1); any = true; } if (any && b.type != 2 && b.type != 4) Look(b); Col3(n, "color", ref b.c1); Col3(n, "color2", ref b.c2);
        }
    }
}
