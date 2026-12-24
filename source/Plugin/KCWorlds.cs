// KerbalCosmos: what KSP remembers about a planet, kept for each real planet.
// KSP keeps science, "world firsts", ore scans, dug up ore and the travels of its kerbals by the name or the number of a body. At other
// stars that body is a spare one (KC_P03) that is another planet at every star. Here:
//  * Lists of names (flight logs, science) get the star's number behind the body's: KC_P03#12345. That is a planet for good.
//  * KSP's own lists for the bodies at hand (firsts, scans, dug up ore) are put away with the system that is left, and taken out again
//    when somebody comes back to it.
//  * The planet's text for the knowledge base, and what stands in the way of radio signals there.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using HarmonyLib;
using KSPAchievements;
using UnityEngine;

namespace KerbalCosmos
{
    public static class KCWorlds
    {
        static readonly CultureInfo IC = CultureInfo.InvariantCulture; public const string OURS = "KC_"; const string BETWEEN = "Interstellar space";
        static readonly string[] Lists = { "DEPLETION_DATA", "BIOME_LOCK_DATA", "PLANET_SCAN_DATA" };
        static readonly FieldInfo fMod = AccessTools.Field(typeof(ProtoScenarioModule), "moduleValues");
        // by star number: PROGRESS (KSP's nodes for the bodies) and the lists of ResourceScenario
        static readonly Dictionary<long, ConfigNode> worlds = new Dictionary<long, ConfigNode>(); static readonly Dictionary<string, string> names = new Dictionary<string, string>();
        const long NONE = long.MinValue; static long live = NONE;                               // whose planets KSP's own lists tell of now

        static long Now { get { return KCProxies.Bound != null ? KCProxies.Bound.key : NONE; } }
        public static bool Ours(CelestialBody b) { return b != null && b.bodyName != null && b.bodyName.StartsWith(OURS, StringComparison.Ordinal) || (b != null && ReferenceEquals(b, KCProxies.Galaxy)); }
        /// <summary>A planet a player can choose: one of the home system, or of the system that is there now.</summary>
        public static bool Real(CelestialBody b) { return !Ours(b) || KCProxies.InUse(b); }
        static CelestialBody BodyNamed(string n) { if (KCProxies.Star != null && n == KCProxies.STAR) return KCProxies.Star; foreach (CelestialBody b in KCProxies.Pool) if (b.bodyName == n) return b; return null; }

        /// <summary>The name of a body in KSP's lists -> the name of the real planet, for good ("KC_P03#12345").</summary>
        public static string Id(string n)
        {
            if (n == null || !n.StartsWith(OURS, StringComparison.Ordinal) || n.IndexOf('#') > 0 || KCProxies.Bound == null) return n; CelestialBody b = BodyNamed(n); if (b == null || (b != KCProxies.Star && !KCProxies.InUse(b))) return n;
            string id = n + "#" + KCProxies.Bound.key.ToString(IC); names[id] = b.bodyDisplayName.LocalizeRemoveGender(); return id;
        }
        /// <summary>What a player knows it as.</summary>
        public static string NameOf(string id) { string s; if (id != null && names.TryGetValue(id, out s)) return s; return id != null && id.StartsWith(KCProxies.STAR, StringComparison.Ordinal) && id.IndexOf('#') < 0 ? BETWEEN : "a planet of another star"; }

        // ================================================================ one system goes, another one comes
        static bool Slot(ConfigNode n) { int i; return int.TryParse(n.GetValue("PlanetId") ?? "", NumberStyles.Integer, IC, out i) && (KCProxies.Star != null && KCProxies.Star.flightGlobalsIndex == i || KCProxies.Pool.Exists(b => b.flightGlobalsIndex == i)); }
        /// <summary>What the lists say about the bodies of ours, out of them.</summary>
        static void TakeLists(ConfigNode res, ConfigNode to)
        {
            if (res == null) return; foreach (string k in Lists) { var rest = new List<ConfigNode>(); bool any = false; foreach (ConfigNode n in res.GetNodes(k)) if (Slot(n)) { to.AddNode(n); any = true; } else rest.Add(n); if (!any) continue; res.RemoveNodes(k); foreach (ConfigNode n in rest) res.AddNode(n); }
        }
        static void PutLists(ConfigNode res, ConfigNode from) { if (res != null && from != null) foreach (string k in Lists) foreach (ConfigNode n in from.GetNodes(k)) res.AddNode(n.CreateCopy()); }

        /// <summary>Called when a system has become real or was put away in the game (not while a saved game is read: KSP's lists are those of that game).</summary>
        public static void Sync()
        {
            long now = Now; if (now != live)
            {
                ConfigNode old = live != NONE ? new ConfigNode("WORLD") : null, mine = null; if (now != NONE) worlds.TryGetValue(now, out mine);
                try
                {
                    ResourceGameSettings g = ResourceScenario.Instance != null ? ResourceScenario.Instance.gameSettings : null;
                    if (g != null) { var all = new ConfigNode(); g.Save(all); ConfigNode res = all.GetNode("RESOURCE_SETTINGS"); TakeLists(res, old ?? new ConfigNode()); PutLists(res, mine); g.Load(all); }
                }
                catch (Exception e) { Debug.LogError("[KerbalCosmos.Worlds] ore: " + e); }
                try { Firsts(old, mine); } catch (Exception e) { Debug.LogError("[KerbalCosmos.Worlds] firsts: " + e); }
                if (old != null) { if (old.CountNodes > 0) worlds[live] = old; else worlds.Remove(live); } if (now != NONE) worlds.Remove(now); live = now;
            }
            Known();
        }
        static readonly FieldInfo fNodes = AccessTools.Field(typeof(ProgressTree), "nodes");
        // KSP's "firsts" of a body are objects that listen to the game: new ones for a new planet. Spare bodies and the empty space between
        // the stars have none that listen (else somebody would be the first in orbit of nothing)
        static void Firsts(ConfigNode old, ConfigNode mine)
        {
            ProgressTracking pt = ProgressTracking.Instance; if (pt == null || pt.celestialBodyNodes == null || pt.achievementTree == null) return; var nodes = fNodes.GetValue(pt.achievementTree) as List<ProgressNode>; if (nodes == null) return;
            ConfigNode keep = old != null ? new ConfigNode("PROGRESS") : null, take = mine != null ? mine.GetNode("PROGRESS") : null;
            for (int i = 0; i < pt.celestialBodyNodes.Length; i++)
            {
                CelestialBodySubtree t = pt.celestialBodyNodes[i]; if (t == null || !Ours(t.Body)) continue; CelestialBody b = t.Body; bool real = KCProxies.Bound != null && (KCProxies.InUse(b) || b == KCProxies.Star), was = t.IsReached;
                if (was && keep != null) t.Save(keep.AddNode(t.Id)); if (!was && !real && t.OnIterateVessels == null) continue;
                if (waking.Contains(t)) waking.Remove(t); else if (t.OnStow != null) t.OnStow(); var n = new CelestialBodySubtree(b) { parentTree = t.parentTree, childTrees = t.childTrees ?? new CelestialBodySubtree[0] }; int k = nodes.IndexOf(t); if (k >= 0) nodes[k] = n; pt.celestialBodyNodes[i] = n;
                foreach (CelestialBodySubtree p in pt.celestialBodyNodes) { if (p == null) continue; if (p.parentTree == t) p.parentTree = n; if (p.childTrees != null) for (int c = 0; c < p.childTrees.Length; c++) if (p.childTrees[c] == t) p.childTrees[c] = n; }
                if (real) { ConfigNode s = take != null ? take.GetNode(n.Id) : null; if (s != null) n.Load(s); waking.Add(n); wakeAt = Time.unscaledTime + 2f; } else { n.OnIterateVessels = null; n.OnDeploy = null; n.OnStow = null; }
            }
            if (keep != null && keep.CountNodes > 0) old.AddNode(keep);
        }
        // (not at once: the craft that comes along leaves the old system's planet a moment later, and that would count as leaving this one)
        static readonly List<CelestialBodySubtree> waking = new List<CelestialBodySubtree>(); static float wakeAt;
        /// <summary>Every frame: a system can also go away without anybody saying so here (a craft sets out between the stars).</summary>
        public static void Wake()
        {
            if (Now != live && HighLogic.LoadedSceneHasPlanetarium && FlightGlobals.ready) Sync();
            if (waking.Count == 0 || Time.unscaledTime < wakeAt) return; ProgressTracking pt = ProgressTracking.Instance; if (pt != null && pt.celestialBodyNodes != null) foreach (CelestialBodySubtree t in waking) if (Array.IndexOf(pt.celestialBodyNodes, t) >= 0 && t.OnDeploy != null) try { t.OnDeploy(); } catch (Exception e) { Debug.LogWarning("[KerbalCosmos.Worlds] " + e.Message); } waking.Clear();
        }
        /// <summary>A scene has started without a system: KSP has just let the firsts of all bodies listen.</summary>
        public static void Hush() { if (live == NONE && Now == NONE) try { Firsts(null, null); } catch (Exception e) { Debug.LogWarning("[KerbalCosmos.Worlds] " + e.Message); } }

        // ================================================================ the saved game
        public static void Save(ConfigNode n)
        {
            if (worlds.Count == 0 && names.Count == 0) return; ConfigNode w = n.AddNode("WORLDS");
            foreach (KeyValuePair<long, ConfigNode> kv in worlds) { ConfigNode c = kv.Value.CreateCopy(); c.name = "WORLD"; c.RemoveValues("system"); c.AddValue("system", kv.Key.ToString(IC)); w.AddNode(c); }
            foreach (KeyValuePair<string, string> kv in names) { ConfigNode c = w.AddNode("NAME"); c.AddValue("of", kv.Key); c.AddValue("is", kv.Value); }
        }
        /// <summary>A game is read; key: the system that is bound in it.</summary>
        public static void Load(ConfigNode n, bool bound, long key)
        {
            worlds.Clear(); names.Clear(); live = bound ? key : NONE; ConfigNode w = n != null ? n.GetNode("WORLDS") : null; if (w == null) return; long k;
            foreach (ConfigNode c in w.GetNodes("WORLD")) if (long.TryParse(c.GetValue("system") ?? "", NumberStyles.Integer, IC, out k)) worlds[k] = c.CreateCopy();
            foreach (ConfigNode c in w.GetNodes("NAME")) { string a = c.GetValue("of"), b = c.GetValue("is"); if (a != null && b != null) names[a] = b; }
        }
        /// <summary>A game about to be loaded in which another system is bound: the same change in its nodes. mine: our own node in it.</summary>
        public static void Regroup(Game g, ConfigNode mine, bool bound, long key)
        {
            try
            {
                if ((bound ? key : NONE) == live) return; ConfigNode res = null, prog = null; foreach (ProtoScenarioModule m in g.scenarios) { ConfigNode v = fMod != null ? fMod.GetValue(m) as ConfigNode : null; if (v == null) continue; if (m.moduleName == "ResourceScenario") res = v.GetNode("RESOURCE_SETTINGS"); else if (m.moduleName == "ProgressTracking") prog = v.GetNode("Progress"); }
                ConfigNode ws = mine.GetNode("WORLDS") ?? mine.AddNode("WORLDS"), old = new ConfigNode("WORLD"), take = null; TakeLists(res, old); if (prog != null) { var p = new ConfigNode("PROGRESS"); foreach (ConfigNode c in prog.GetNodes()) if (c.name.StartsWith(OURS, StringComparison.Ordinal)) { p.AddNode(c.CreateCopy()); prog.RemoveNodes(c.name); } if (p.CountNodes > 0) old.AddNode(p); }
                if (bound) foreach (ConfigNode c in ws.GetNodes("WORLD")) if (c.GetValue("system") == key.ToString(IC)) { take = c; ws.RemoveNode(c); break; }
                if (live != NONE && old.CountNodes > 0) { old.AddValue("system", live.ToString(IC)); ws.AddNode(old); }
                PutLists(res, take); if (take != null && prog != null && take.GetNode("PROGRESS") != null) foreach (ConfigNode c in take.GetNode("PROGRESS").GetNodes()) prog.AddNode(c.CreateCopy());
            }
            catch (Exception e) { Debug.LogError("[KerbalCosmos.Worlds] another system: " + e); }
        }

        // ================================================================ what is known about a planet, and radio
        static float Gain { get { KCOptions o = KCOptions.Now; return o != null ? o.science / 100f : 1f; } }
        /// <summary>Science there: worth more than anything near home. (The heights that count as high: KCAtmo.)</summary>
        public static void Worth(CelestialBody b)
        {
            float k = Gain; CelestialBodyScienceParams s = b.scienceValues; b.scienceValues = new CelestialBodyScienceParams { LandedDataValue = 14 * k, SplashedDataValue = 14 * k, FlyingLowDataValue = 15 * k, FlyingHighDataValue = 14 * k, InSpaceLowDataValue = 12 * k, InSpaceHighDataValue = 11 * k, RecoveryValue = 12, flyingAltitudeThreshold = s != null ? s.flyingAltitudeThreshold : 18000, spaceAltitudeThreshold = s != null ? s.spaceAltitudeThreshold : 250000 };
        }
        static void Known()
        {
            try
            {
                foreach (CelestialBody b in KCProxies.Pool) Worth(b);
                CelestialBody st = KCProxies.Star; if (st != null) { bool here = KCProxies.Bound != null; float k = Gain; st.scienceValues = new CelestialBodyScienceParams { LandedDataValue = 1, SplashedDataValue = 1, FlyingLowDataValue = 1, FlyingHighDataValue = 1, InSpaceLowDataValue = 12 * k, InSpaceHighDataValue = (here ? 10 : 13) * k, RecoveryValue = 10, flyingAltitudeThreshold = 18000, spaceAltitudeThreshold = here ? (float)Math.Max(1e9, 15 * st.Radius) : 1e9f }; st.bodyDescription = here ? StarText(KCProxies.Bound) : "Nothing but a few atoms, some old light, and you."; }
                foreach (KeyValuePair<KCPlanets.Body, CelestialBody> kv in KCProxies.BoundBodies) kv.Value.bodyDescription = Text(kv.Key);
                if (ResourceMap.Instance != null) ResourceMap.Instance.ResetCache();
            }
            catch (Exception e) { Debug.LogWarning("[KerbalCosmos.Worlds] " + e.Message); }
            KCComms.Shadows();
        }
        static string N(double x) { return x.ToString(x < 10 ? "0.#" : "#,0", IC); }
        static string StarText(KCPlanets.Sys s)
        {
            int p = s.bodies.FindAll(b => b.parent == null).Count, m = s.bodies.Count - p; string c = s.teff < 3900 ? "red" : s.teff < 5300 ? "orange" : s.teff < 6000 ? "yellow" : s.teff < 7600 ? "white" : "blue white";
            return "A " + c + " star of " + s.massSol.ToString("0.##", IC) + " solar masses, " + N(s.teff) + " K hot. It gives " + (s.L < 0.01 ? "less than a hundredth of" : s.L.ToString("0.##", IC) + " times") + " the Sun's light. " + (p == 0 ? "It has no planets." : p + (p == 1 ? " planet" : " planets") + (m > 0 ? " and " + m + (m == 1 ? " moon" : " moons") : "") + " go round it.");
        }
        /// <summary>A few plain sentences on a planet, from what it is made of.</summary>
        static string Text(KCPlanets.Body b)
        {
            bool air = b.atmo > 0, giant = b.type == 2 || b.type == 4; double T = KCAtmo.SurfaceT(b) - 273.15, P = KCAtmo.Pressure0(b) / 101.325; string of = b.parent != null ? "moon of " + KCNames.Body(b.parent) : b.sys != null ? "planet of " + KCNames.Star(b.sys.starName) : "planet";
            string s = (b.type == 2 ? "A gas giant, " : b.type == 4 ? "An ice giant, " : b.type == 3 ? "A world of lava, " : b.type == 1 ? "A world of ice, " : b.water > 0 ? "A living world with seas, " : air ? "A world of rock and dust, " : "A bare world of rock, ") + of + ". ";
            s += "It goes round " + (b.parent != null ? "its planet" : "its star") + " in " + (b.periodDays < 2 ? N(b.periodDays * 24) + " hours" : b.periodDays < 1000 ? N(b.periodDays) + " days" : N(b.periodDays / 365.25) + " years") + ". ";
            if (giant) return s + "There is no ground to stand on, only more and more air." + (b.ring ? " Its rings are worth the trip." : ""); s += "On average it is " + N(T) + " °C on the ground. ";
            if (!air) s += "It has no air."; else s += "The air is " + (P < 0.05 ? "very thin" : P < 0.5 ? "thin" : P < 2 ? "about as thick as at home" : P < 20 ? "thick" : "crushing") + (KCAtmo.Oxygen(b) ? ", and jet engines and kerbals can breathe it." : ", and nobody can breathe it.");
            return s + (b.moons.Count > 0 ? " It has " + b.moons.Count + (b.moons.Count == 1 ? " moon." : " moons.") : "");
        }
    }
}
