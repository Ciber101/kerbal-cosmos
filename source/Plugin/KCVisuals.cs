// KerbalCosmos: clouds (EVE) and skies (scatterer, KCSkies) on the procedural bodies.
// Both mods configure bodies by name at load time. The proxy pool has fixed names (KC_P00..KC_P23), so placeholder
// configs ship for all of them (Visuals/KC_ProxyClouds.cfg, KC_ProxyScatterer.cfg) and are filled in whenever a
// system is bound:
//  * clouds: every planet has its own weather maps (KCCloudGen, KCCloudMaps), made as you come near. With the volumetric
//    version of the cloud mod its cloud types (from the player's own installed configs) carry them, at heights that fit the
//    planet's air; without it, two shells do. Only the planet concerned is touched, never the other bodies' clouds.
//  * skies, sunsets and seas (scatterer): KCSkies.
// No compile-time reference to either mod: everything goes through reflection and does nothing if a mod is missing.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using UnityEngine;

namespace KerbalCosmos
{
    public static class KCVisuals
    {
        public class Entry { public KCPlanets.Body b; public CelestialBody cb; public KCAtmo.Info air; public bool hasAir, sea; }
        static List<Entry> pending; static bool cloudsDirty, scatDirty; static int cloudErr;
        static readonly CultureInfo IC = CultureInfo.InvariantCulture;
        const BindingFlags ALL = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

        /// <summary>A system was bound: these bodies (with their air) replace whatever the proxies showed before.</summary>
        public static void Set(List<Entry> list) { pending = list; cloudsDirty = true; scatDirty = true; Tick(); }

        /// <summary>Retries until each mod has taken the new set (EVE's manager appears after its first scene setup).</summary>
        public static void Tick()
        {
            KCSkies.Tick(); if (pending == null) return; KCAir.Tick();
            if (cloudsDirty) try { cloudsDirty = false; Clouds(pending); } catch (Exception e) { Debug.LogError("[KerbalCosmos.Clouds] " + e); }
            try { KCCloudMaps.Tick(); CloudTick(); } catch (Exception e) { if (cloudErr++ < 5) Debug.LogError("[KerbalCosmos.Clouds] " + e); }
            if (scatDirty) try { scatDirty = !KCSkies.Set(pending); if (!scatDirty) KCAir.Set(pending); } catch (Exception e) { scatDirty = false; Debug.LogError("[KerbalCosmos.Skies] " + e); }
        }

        static Type FindType(string full)
        {
            foreach (AssemblyLoader.LoadedAssembly la in AssemblyLoader.loadedAssemblies)
            {
                Type t = la.assembly.GetType(full, false); if (t != null) return t;
            }
            return null;
        }

        // ---------------------------------------------------------------- clouds
        /// <summary>Set by the cloud plugin (KerbalCosmos.Clouds) when the cloud mod is installed: replaces one body's cloud
        /// layers (body, layers, load distance in radii) without touching any other body. False: not set up yet, try again.</summary>
        public static Func<CelestialBody, List<ConfigNode>, double, bool> SetBodyClouds;
        /// <summary>Also from there: gives the cloud mod a set of rain, snow or lightning settings of ours (kind = its node name).</summary>
        public static Func<string, ConfigNode, bool> AddCloudConfig;
        /// <summary>And from there: puts new weather maps in the place of old ones in a body's cloud layers, without making them again.</summary>
        public static Action<CelestialBody, List<Texture2D>, List<Texture2D>> SwapCloudMaps;
        /// <summary>How closed the sky over a place (world) is by solid clouds, 0..1 (KerbalCosmos.Clouds).</summary>
        public static Func<CelestialBody, Vector3d, float> CloudCover;

        /// <summary>The kind of weather a planet has. Giants: none here (their cloud tops are their surface).</summary>
        public static KCCloudGen.Climate ClimateOf(KCPlanets.Body b, double P0, bool sea)
        {
            if (b == null || b.atmo <= 0 || b.type == 2 || b.type == 4) return KCCloudGen.Climate.None;
            if (b.type == 3 || P0 > 500 || b.teq > 400) return KCCloudGen.Climate.Thick;
            if (P0 < 1.0 || (P0 < 30 && !sea)) return KCCloudGen.Climate.Thin;
            if (b.type == 1 || b.teq < 215) return KCCloudGen.Climate.Cold;
            return KCCloudGen.Climate.Temperate;
        }
        /// <summary>What KCCloudGen needs to know about a planet, or null without weather.</summary>
        public static KCCloudGen.Spec WeatherOf(KCPlanets.Body b)
        {
            if (b == null) return null;
            bool sea = b.sp != null && b.water > 0; KCCloudGen.Climate c = ClimateOf(b, KCAtmo.Pressure0(b), sea);
            if (c == KCCloudGen.Climate.None) return null;
            float f = b.seed * 0.7548777f; f -= Mathf.Floor(f);
            double rot = b.parent != null ? b.periodDays * 24.0 : 12.0 + 60.0 * Frac(b.seed * 7.13f);              // hours, as KCProxies.Bind turns it
            double cells = Math.Max(1, Math.Min(7, 3.0 * Math.Sqrt(24.0 / Math.Max(1, rot) * Math.Max(0.3, b.R / 6.371e6))));
            float cover = c == KCCloudGen.Climate.Thin ? 0.12f + 0.2f * f : c == KCCloudGen.Climate.Thick ? 1f : Mathf.Clamp((sea ? 0.42f : 0.24f) + 0.36f * (f - 0.35f) + 0.22f * (b.cloudCover - 0.7f), 0.12f, 0.88f);
            return new KCCloudGen.Spec { seed = (int)(b.seed * 1000f) ^ (int)(b.R * 0.001), climate = c, cover = cover, cells = (float)cells, storms = c == KCCloudGen.Climate.Thick ? 0.6f : 0.65f + 0.7f * (1f - f), ice = KCPlanets.IceLat(b), R = b.R, sea = sea };
        }
        static double Frac(float x) { double f = x - Math.Floor(x); return f; }

        static readonly Dictionary<CelestialBody, Entry> entries = new Dictionary<CelestialBody, Entry>();
        static readonly List<CelestialBody> waiting = new List<CelestialBody>(), clear = new List<CelestialBody>();
        static string shownSet = ""; static bool freeDue;
        static void Clouds(List<Entry> list)
        {
            var sb = new System.Text.StringBuilder();
            foreach (Entry e in list) if (e.cb != null) sb.Append(e.cb.bodyName).Append('=').Append(e.b.name).Append('/').Append(e.b.R.ToString("0", IC)).Append(';');
            if (sb.ToString() == shownSet) { foreach (Entry e in list) if (e.cb != null) entries[e.cb] = e; return; }      // the same system again (quickload): its weather stays
            shownSet = sb.ToString();
            foreach (CelestialBody cb in new List<CelestialBody>(entries.Keys)) if (!clear.Contains(cb)) clear.Add(cb);
            entries.Clear(); decks.Clear(); waiting.Clear(); loggedNodes = false; freeDue = true;
            var maps = new List<KeyValuePair<CelestialBody, KeyValuePair<KCPlanets.Body, KCCloudGen.Spec>>>();
            foreach (Entry e in list)
            {
                if (!e.hasAir || e.cb == null) continue;
                KCCloudGen.Spec sp = WeatherOf(e.b); if (sp == null) continue;
                entries[e.cb] = e; maps.Add(new KeyValuePair<CelestialBody, KeyValuePair<KCPlanets.Body, KCCloudGen.Spec>>(e.cb, new KeyValuePair<KCPlanets.Body, KCCloudGen.Spec>(e.b, sp)));
            }
            ConfigNode mine = Mine(); if (mine != null) mine.RemoveNodes("OBJECT");
            int n = maps.Count; if (SetBodyClouds == null) maps.Clear();                          // nobody to draw them: the discs make their own small ones
            KCCloudMaps.Begin(maps);
            if (list.Count > 0) Debug.Log("[KerbalCosmos.Clouds] " + n + " planets with weather" + (SetBodyClouds == null ? " (no cloud mod installed: only on the F7 discs)" : ""));
        }
        /// <summary>A body's weather maps are in KSP's texture database: its cloud layers can go on.</summary>
        public static void CloudsReady(CelestialBody cb) { if (!waiting.Contains(cb)) waiting.Add(cb); }

        static ConfigNode Mine(string kind = "EVE_CLOUDS")
        {
            if (GameDatabase.Instance == null) return null;
            foreach (UrlDir.UrlConfig u in GameDatabase.Instance.GetConfigs(kind)) if (u.config.HasValue("kcProxyClouds")) return u.config;
            return null;
        }
        static void CloudTick()
        {
            if (SetBodyClouds == null) { clear.Clear(); waiting.Clear(); if (freeDue) { freeDue = false; KCCloudMaps.FreeUnused(); } return; }
            while (clear.Count > 0)
            {
                CelestialBody cb = clear[clear.Count - 1];
                if (!SetBodyClouds(cb, new List<ConfigNode>(), 0)) return;                              // the cloud mod is not up yet
                clear.RemoveAt(clear.Count - 1);
            }
            if (freeDue) { freeDue = false; KCCloudMaps.FreeUnused(); }                               // nobody draws with them any more
            if (waiting.Count == 0) return;
            CelestialBody w = waiting[0]; Entry e; waiting.RemoveAt(0);
            if (w == null || !entries.TryGetValue(w, out e)) return;
            List<ConfigNode> nodes = Layers(e);
            if (nodes.Count == 0) return;
            if (!SetBodyClouds(w, nodes, 450)) { waiting.Insert(0, w); return; }
            ConfigNode mine = Mine();                                                             // also in the database, for the cloud mod's own reloads
            if (mine != null) { foreach (ConfigNode o in mine.GetNodes("OBJECT")) if (o.GetValue("body") == w.name) mine.RemoveNode(o); foreach (ConfigNode n in nodes) mine.AddNode(n); }
            Debug.Log("[KerbalCosmos.Clouds] " + e.b.name + " (" + w.bodyName + "): " + nodes.Count + " cloud layers");
        }

        // ---- the layers. With the volumetric version of the cloud mod its own tuned cloud types are the starting point (from
        // the player's installed configs), with this planet's maps, heights, colours; without it, two orbit-style layers.
        static bool loggedNodes;
        static ConfigNode Find(string name, bool volumetric)
        {
            ConfigNode any = null;
            foreach (UrlDir.UrlConfig u in GameDatabase.Instance.GetConfigs("EVE_CLOUDS"))
            {
                if (u.config.HasValue("kcProxyClouds")) continue;
                foreach (ConfigNode o in u.config.GetNodes("OBJECT"))
                {
                    if (o.GetValue("name") != name) continue;
                    if (o.HasNode("layerRaymarchedVolumeV5")) return o;                                 // several mods use the same names: the volumetric one
                    if (any == null) any = o;
                }
            }
            return volumetric ? null : any;
        }

        /// <summary>The height the clouds of a planet count from: the sea, or on a dry world the middle of its land (its zero is only
        /// a number, and with it clouds lay on the ground of whole continents). lowest: the bottom of its valleys.</summary>
        static double GroundLevel(Entry e, out double lowest)
        {
            lowest = -20; if (e.cb.pqsController == null) return 0;
            try
            {
                var h = new List<double>(); for (int i = 0; i < 200; i++) { double y = 1 - 2 * (i + 0.5) / 200, r = Math.Sqrt(1 - y * y), a = i * 2.39996323; h.Add(e.cb.pqsController.GetSurfaceHeight(new Vector3d(r * Math.Cos(a), y, r * Math.Sin(a))) - e.cb.Radius); }
                h.Sort(); if (e.sea) return 0; lowest = h[4] - 20; return Math.Max(-2000, Math.Min(12000, h[110]));
            }
            catch (Exception) { return 0; }
        }
        // the shell seen from orbit is a ball of flat triangles 2 degrees wide: their middles hang 1.3 km too low on a world as big as
        // Earth (0.1 km on Kerbin), and hills came through them
        // where the closed deck of a hot, dense world lies (metres): under it there is no star to be seen, whatever its map says at a place
        static readonly Dictionary<CelestialBody, KeyValuePair<double, double>> decks = new Dictionary<CelestialBody, KeyValuePair<double, double>>();
        public static float Under(CelestialBody cb, double alt) { KeyValuePair<double, double> z; return cb != null && decks.TryGetValue(cb, out z) ? Mathf.Clamp01((float)((z.Value - alt) / Math.Max(1, z.Value - z.Key))) : 0; }
        static double Shell(Entry e, double alt) { return alt + 2.1e-4 * e.cb.Radius; }
        static List<ConfigNode> Layers(Entry e)
        {
            var r = new List<ConfigNode>(); KCCloudGen.Climate cl = ClimateOf(e.b, e.air.P0, e.sea);
            double H = Math.Max(1500, e.air.H), P0 = Math.Max(0.01, e.air.P0), low, g0 = GroundLevel(e, out low); string id = "KC-" + e.cb.bodyName + "-"; Color tint = e.b.cloudTint;
            bool vol = Find("Kerbin-base-layer", true) != null;
            if (!vol) { Flat(e, cl, H, P0, g0, id, tint, r); Report(e, r, false); return r; }
            float wind = Wind(e.b);
            if (cl == KCCloudGen.Climate.Temperate || cl == KCCloudGen.Climate.Cold)
            {
                // Earth's layers at this planet's scale height; in dense air they hang above the 3 bar level
                double k = Math.Max(0.45, Math.Min(2.6, H / 8500.0)), up = Math.Max(g0, P0 > 300 ? H * Math.Log(P0 / 300) : 0);
                Layer(r, "Kerbin-base-layer", e, id + "clouds", 1750, 7450, up + 1750 * k, up + 7450 * k, tint, 1f, "cov", "type", "main", "bump", wind);
                Layer(r, "Kerbin-cumulonimbus-layer", e, id + "high", 1750, 11450, up + 1750 * k, up + 11450 * k, tint, 1f, "top", "toptype", "topmain", null, wind);
                // water rain, or methane on cold worlds with dense air; it falls as gravity and air let it (slowly in thick air under
                // a small pull), and lightning starts at the foot of these clouds, not at Kerbin's
                bool wet = e.sea || (cl == KCCloudGen.Climate.Cold && P0 > 50) || (cl == KCCloudGen.Climate.Temperate && P0 > 40);
                double foot = up + 1750 * k, fall = Math.Sqrt(e.cb.GeeASL * 1.225 / Math.Max(0.05, P0 * 1000 * e.air.M / (8.314 * Math.Max(40, e.air.T0)))); fall = Math.Max(0.2, Math.Min(2.2, fall));
                if (wet && P0 > 15)
                    Weather(r, "Kerbin-Weather-1", e, id + "rain", "rain", 2150, foot + 150 * k, wind, fall, foot);
                if (e.air.T0 > 180 && P0 > 5 && (e.air.T0 < 285 || KCPlanets.IceLat(e.b) < 1f)) Weather(r, "Kerbin-Snow-Particles-1", e, id + "snow", "snow", 2150, foot + 150 * k, wind, fall, foot);
            }
            else if (cl == KCCloudGen.Climate.Thick)
            {
                // a closed deck between about 0.6 and 0.2 bar, a thin haze with pillars below it
                double z1 = Math.Max(g0 + 0.35 * H, H * Math.Log(Math.Max(1.4, P0 / 60))), z2 = z1 + 0.85 * H; decks[e.cb] = new KeyValuePair<double, double>(z1, z2); Color tc = ThickTint(e.b.c1);
                double a1, a2; if (Range("Eve-clouds2", out a1, out a2)) Layer(r, "Eve-clouds2", e, id + "deck", a1, a2, z1, z2, tc, 1f, "cov", "type", "main", "bump", wind);
                double lo = Math.Max(g0 + 0.12 * H, z1 - 0.9 * H), hi = z1 - 0.06 * H;
                if (hi > lo + 800 && Range("Eve-clouds1", out a1, out a2)) Layer(r, "Eve-clouds1", e, id + "haze", a1, a2, lo, hi, tc, 0.6f, "top", "toptype", null, null, wind * 0.4f);
            }
            else if (cl == KCCloudGen.Climate.Thin)
            {
                Color dust = Color.Lerp(e.b.c1, e.b.c2, 0.4f); double a1, a2;
                if (Range("Duna-rare-cirrus", out a1, out a2)) Layer(r, "Duna-rare-cirrus", e, id + "cirrus", a1, a2, g0 + 1.05 * H, g0 + 1.22 * H, tint, 1f, "top", "toptype", "topmain", null, wind);
                if (P0 > 0.05 && Range("Duna-dust-scattered", out a1, out a2)) Layer(r, "Duna-dust-scattered", e, id + "dust", a1, a2, low, g0 + 0.6 * H, dust, 0.8f, "cov", null, "main", null, wind);
            }
            Report(e, r, true);
            return r;
        }
        /// <summary>How fast the weather drifts over the ground, m/s.</summary>
        static float Wind(KCPlanets.Body b) { float w = 12f + 26f * (float)Frac(b.seed * 3.7f); return ClimateOf(b, KCAtmo.Pressure0(b), b.sp != null && b.water > 0) == KCCloudGen.Climate.Thick ? w * 2.5f : w; }
        /// <summary>How far the wind has carried a planet's weather by now, in turns round the planet: the cloud mod turns its layers by the
        /// clock, and whoever else shows the same weather (the free camera's discs) has to look it up there: u + Drift.</summary>
        public static double Drift(KCPlanets.Body b, double ut) { double t = ut * Wind(b) / (2 * Math.PI * b.R); return t - Math.Floor(t); }
        static void Report(Entry e, List<ConfigNode> r, bool vol)
        {
            if (loggedNodes) return; loggedNodes = true;
            var sb = new System.Text.StringBuilder("[KerbalCosmos.Clouds] layers of " + e.b.name + (vol ? " (volumetric)" : " (flat)") + ":");
            foreach (ConfigNode n in r) { double a, b; Extent(n.GetNode("layerRaymarchedVolumeV5"), out a, out b); sb.Append(' ').Append(n.GetValue("name")).Append(a < b ? " " + (a / 1000).ToString("0.0", IC) + "-" + (b / 1000).ToString("0.0", IC) + " km" : " at " + n.GetValue("altitude") + " m"); }
            Debug.Log(sb.ToString());
        }
        static double Num(ConfigNode n, string key, double d) { double x; return n != null && double.TryParse(n.GetValue(key) ?? "", NumberStyles.Float, IC, out x) ? x : d; }
        static void Num(ConfigNode n, string key, double v, bool create) { if (n != null && (create || n.HasValue(key))) n.SetValue(key, v.ToString("0.########", IC), create); }
        static void Extent(ConfigNode v5, out double lo, out double hi)
        {
            lo = double.MaxValue; hi = double.MinValue; ConfigNode ct = v5 != null ? v5.GetNode("cloudTypes") : null; if (ct == null) return;
            foreach (ConfigNode it in ct.GetNodes("Item")) { lo = Math.Min(lo, Num(it, "minAltitude", lo)); hi = Math.Max(hi, Num(it, "maxAltitude", hi)); }
        }
        static bool Range(string name, out double lo, out double hi) { ConfigNode n = Find(name, true); lo = hi = 0; if (n == null) return false; Extent(n.GetNode("layerRaymarchedVolumeV5"), out lo, out hi); return hi > lo; }

        /// <summary>One volumetric layer: a clone of 'src' with its heights lo..hi moved to zlo..zhi, this planet's maps and colour.</summary>
        static void Layer(List<ConfigNode> r, string src, Entry e, string name, double lo, double hi, double zlo, double zhi, Color tint, float dens, string cov, string type, string main, string bump, float wind)
        {
            ConfigNode s = Find(src, true); if (s == null || hi <= lo) return;
            ConfigNode c = s.CreateCopy(), v = c.GetNode("layerRaymarchedVolumeV5");
            if (zhi < zlo + 400) zhi = zlo + 400;                                                 // never a layer without thickness (the ray marcher would never get through it)
            double k = (zhi - zlo) / (hi - lo), k1 = Math.Max(0.6, Math.Min(3.0, k));
            c.SetValue("body", e.cb.name, true); c.SetValue("name", name, true); c.SetValue("altitude", Shell(e, Math.Max(300, zlo + 0.35 * (zhi - zlo))).ToString("0", IC), true);
            c.SetValue("speedMode", "LinearSurface", true); c.SetValue("speed", "0," + wind.ToString("0.##", IC) + ",0", true); c.RemoveValue("offset"); c.RemoveNodes("timeSettings"); c.RemoveNodes("layerVolume");
            ConfigNode ct = v.GetNode("cloudTypes");
            if (ct != null) foreach (ConfigNode it in ct.GetNodes("Item"))
            {
                double a = Num(it, "minAltitude", lo), b = Num(it, "maxAltitude", hi); a = zlo + (a - lo) * k; b = zlo + (b - lo) * k; if (b < a + 200) b = a + 200;
                Num(it, "minAltitude", a, true); Num(it, "maxAltitude", b, true);
                Num(it, "density", Num(it, "density", 0.01) / k1 * dens, true); Num(it, "baseNoiseTiling", Num(it, "baseNoiseTiling", 3000) * k1, true);
            }
            ConfigNode rs = v.GetNode("raymarchingSettings");
            if (rs != null) { double q = Math.Sqrt(k1); Num(rs, "baseStepSize", Num(rs, "baseStepSize", 100) * q, true); Num(rs, "maxStepSize", Num(rs, "maxStepSize", 1000) * q, true); Num(rs, "lightMarchDistance", Num(rs, "lightMarchDistance", 1500) * k1, false); }
            // from orbit the layer is a textured shell; the volume takes over lower down (above the highest cloud, and not farther out than it can be drawn well)
            double fs = FadeFrom(e);
            Num(v, "scaledFadeStartAltitude", fs, true); Num(v, "scaledFadeEndAltitude", fs * 1.7, true);
            Tex(v, "coverageMap", e, cov, true); if (type != null) Tex(v, "cloudTypeMap", e, type, true); else v.RemoveNodes("cloudTypeMap");
            v.RemoveValue("sdfMap"); v.RemoveValue("receiveShadowsFromLayer"); v.RemoveNodes("painterTiles"); v.RemoveNodes("painterTileMasks"); v.RemoveNodes("flowMap"); v.RemoveNodes("cloudColorMap");
            TintNode(v, tint);
            ConfigNode st = c.GetNode("settings");
            if (main == null || st == null) c.RemoveNodes("layer2D");
            else
            {
                st.RemoveNodes("_MainTex"); st.RemoveNodes("_BumpMap"); st.RemoveNodes("_FlowMap"); st.RemoveValue("_MainTex"); st.RemoveValue("_BumpMap");
                Tex(st, "_MainTex", e, main, false); if (bump != null) Tex(st, "_BumpMap", e, bump, false);
                // (as bright as the volume below it, or clouds would light up on the way down: the mod's own layers have 512 and 400 here)
                double m = (bump != null ? 1.75 : 1.5) * 255; st.SetValue("_Color", ((int)(tint.r * m)) + "," + ((int)(tint.g * m)) + "," + ((int)(tint.b * m)) + ",255", true); st.SetValue("_Lambertian", "0.75", true);
                bool deck = src.StartsWith("Eve"); Fine(st, e, deck);
                if (KCCloudMaps.Common("detail") != null) { m *= deck ? 1.04 : 0.9; double q = deck ? 300 : 255 * 1.2 / KCCloudGen.DETAIL_MEAN; st.SetValue("_Color", ((int)(tint.r * m)) + "," + ((int)(tint.g * m)) + "," + ((int)(tint.b * m)) + "," + ((int)q), true); }
                // Below a height of a hundredth of the planet's radius, and not above it, that shell went thin towards the horizon: a ring of bare ground
                // round about, seen from 100 to 900 km, that was not there from farther up.
                ConfigNode l2 = c.GetNode("layer2D"), mc = l2 != null ? l2.GetNode("macroCloudMaterial") ?? l2.AddNode("macroCloudMaterial") : null; if (mc != null) mc.SetValue("_RimDist", "0", true);
            }
            r.Add(c);
        }
        // what the map is too coarse for (KCCloudGen.Fray): tiles of the same size on every planet, about 200 km, seen from however far off; without it the
        // cloud mod's own detail picture went out at 250 km and left blurred spots
        static void Fine(ConfigNode st, Entry e, bool deck)
        {
            string d = KCCloudMaps.Common(deck ? "veil" : "detail"), w = KCCloudMaps.Common("warp"); st.SetValue("_DetailScale", (2 * Math.Max(4, Math.Round(e.cb.Radius / 2e5))).ToString("0", IC), true); if (d == null || w == null) return;
            st.RemoveNodes("_DetailTex"); st.SetValue("_DetailTex", d, true); st.SetValue("_DetailDist", "0", true); st.RemoveNodes("_UVNoiseTex"); st.SetValue("_UVNoiseTex", w, true);
            st.SetValue("_UVNoiseScale", "0.02", true); st.SetValue("_UVNoiseStrength", "0.0004", true); st.SetValue("_UVNoiseAnimation", "0,0", true);
        }
        // where the volume has taken over from the orbit layer: above every layer's top, the same for all layers of a planet (the cloud mod fades all of
        // them by the one that has gone farthest, so others went out with a jump), and over a long way
        static double FadeFrom(Entry e) { return Math.Max(3.6 * Math.Max(1500, e.air.H) + 25e3, Math.Min(180e3, 0.045 * e.cb.Radius)); }
        static void Weather(List<ConfigNode> r, string src, Entry e, string name, string map, double hi, double zhi, float wind, double fall, double foot)
        {
            ConfigNode s = Find(src, true); if (s == null) return;
            ConfigNode c = s.CreateCopy(), v = c.GetNode("layerRaymarchedVolumeV5"); double k = zhi / hi;
            c.SetValue("body", e.cb.name, true); c.SetValue("name", name, true); c.SetValue("altitude", (zhi * 0.9).ToString("0", IC), true);
            c.SetValue("speedMode", "LinearSurface", true); c.SetValue("speed", "0," + wind.ToString("0.##", IC) + ",0", true); c.RemoveNodes("timeSettings"); c.RemoveNodes("layer2D");
            ConfigNode ct = v.GetNode("cloudTypes");
            if (ct != null) foreach (ConfigNode it in ct.GetNodes("Item"))
            {
                double a = Num(it, "minAltitude", 0), b = Num(it, "maxAltitude", hi); Num(it, "minAltitude", a > 0 ? a * k : a, true); Num(it, "maxAltitude", Math.Max(200, b * k), true);
            }
            double fs = FadeFrom(e);
            Num(v, "scaledFadeStartAltitude", fs, true); Num(v, "scaledFadeEndAltitude", fs * 1.7, true);
            Tex(v, "coverageMap", e, map, true); if (map == "rain") Tex(v, "cloudTypeMap", e, "raintype", true); else v.RemoveNodes("cloudTypeMap"); v.RemoveValue("sdfMap");
            // drops and flakes: fewer in a smaller box round you (just as thick; the mod builds all of them in the frame the planet appears), as fast as they fall here
            Own(v.GetNode("particleField"), "particleFieldConfig", "EVE_PARTICLE_FIELD_CONFIG", name, n =>
            {
                double c0 = Num(n, "fieldParticleCount", 0), s0 = Num(n, "fieldSize", 100); if (c0 > 90000) { Num(n, "fieldParticleCount", 90000, true); Num(n, "fieldSize", s0 * Math.Pow(90000 / c0, 1.0 / 3), true); }
                Num(n, "fallSpeed", Num(n, "fallSpeed", 10) * fall, true);
            });
            Own(v.GetNode("lightning"), "lightningConfig", "EVE_LIGHTNING_CONFIG", name, n =>
            {
                double sa = Num(n, "spawnAltitude", 2000), q = Math.Max(0.5, Math.Min(12, foot * 1.12 / Math.Max(200, sa))), wd = Math.Max(0.7, Math.Min(3, q)); Num(n, "spawnAltitude", foot * 1.12, true); Num(n, "boltHeight", Num(n, "boltHeight", 2000) * q, true); Num(n, "boltWidth", Num(n, "boltWidth", 2000) * wd, true); Num(n, "lightRange", Num(n, "lightRange", 10000) * wd, true);
            });
            r.Add(c);
        }
        // a layer names its rain or lightning settings; ours gets its own copy of them under its own name
        static void Own(ConfigNode at, string key, string kind, string name, Action<ConfigNode> change)
        {
            string was = at != null ? at.GetValue(key) : null; if (was == null || AddCloudConfig == null) return;
            foreach (UrlDir.UrlConfig u in GameDatabase.Instance.GetConfigs(kind)) foreach (ConfigNode o in u.config.GetNodes("OBJECT"))
                if (o.GetValue("name") == was) { ConfigNode c = o.CreateCopy(); c.SetValue("name", name, true); change(c); if (!AddCloudConfig(kind, c)) return; at.SetValue(key, name, true); ConfigNode db = Mine(kind); if (db != null) { foreach (ConfigNode x in db.GetNodes("OBJECT")) if (x.GetValue("name") == name) db.RemoveNode(x); db.AddNode(c); } return; }
        }
        static void Tex(ConfigNode n, string key, Entry e, string map, bool alpha)
        {
            n.RemoveNodes(key); n.RemoveValue(key); ConfigNode t = n.AddNode(key); t.AddValue("value", KCCloudMaps.Name(e.cb, map));
            if (alpha) { t.AddValue("type", "AlphaMap"); t.AddValue("alphaMask", "ALPHAMAP_R"); }
        }
        // the layer's own brightness, the planet's hue
        static void TintNode(ConfigNode n, Color c)
        {
            string[] p = (n.GetValue("color") ?? "").Split(','); if (p.Length < 3) return;
            float r, g, b; if (!float.TryParse(p[0].Trim(), NumberStyles.Float, IC, out r) || !float.TryParse(p[1].Trim(), NumberStyles.Float, IC, out g) || !float.TryParse(p[2].Trim(), NumberStyles.Float, IC, out b)) return;
            float m = r > 1.5f || g > 1.5f || b > 1.5f ? 255f : 1f, L = (r * 0.3f + g * 0.59f + b * 0.11f) / m, Lc = Mathf.Max(0.05f, c.r * 0.3f + c.g * 0.59f + c.b * 0.11f);
            Color o = c * (L / Lc);
            n.SetValue("color", (Mathf.Clamp01(o.r) * m).ToString("0.###", IC) + ", " + (Mathf.Clamp01(o.g) * m).ToString("0.###", IC) + ", " + (Mathf.Clamp01(o.b) * m).ToString("0.###", IC) + ", " + (p.Length > 3 ? p[3].Trim() : m == 255f ? "255" : "1"), true);
        }
        /// <summary>The colour of a hot world's closed cloud deck: a pale haze of the planet's own hue.</summary>
        public static Color ThickTint(Color pc)
        {
            float l = Mathf.Max(0.05f, pc.r * 0.3f + pc.g * 0.59f + pc.b * 0.11f);
            Color h = Color.Lerp(new Color(l, l, l), pc, 0.55f); float mx = Mathf.Max(h.r, Mathf.Max(h.g, h.b));
            return mx > 0 ? h * (0.9f / mx) : Color.white;
        }
        // without the volumetric version: shells with our maps (no particle volumes, those were drawn over parachutes)
        static void Flat(Entry e, KCCloudGen.Climate cl, double H, double P0, double g0, string id, Color tint, List<ConfigNode> r)
        {
            float wind = Wind(e.b); double low = cl == KCCloudGen.Climate.Thick ? Math.Max(g0 + 0.35 * H, H * Math.Log(Math.Max(1.4, P0 / 60))) + 0.5 * H : Math.Max(g0, P0 > 300 ? H * Math.Log(P0 / 300) : 0) + 0.45 * H, high = cl == KCCloudGen.Climate.Thin ? g0 + 1.1 * H : low + 0.7 * H;
            if (cl != KCCloudGen.Climate.Thin) r.Add(FlatLayer(e, id + "clouds", low, cl == KCCloudGen.Climate.Thick ? ThickTint(e.b.c1) : tint, "main", "bump", wind));
            if (cl != KCCloudGen.Climate.Thick) r.Add(FlatLayer(e, id + "high", high, tint, "topmain", null, wind));
        }
        static ConfigNode FlatLayer(Entry e, string name, double alt, Color tint, string main, string bump, float wind)
        {
            var c = new ConfigNode("OBJECT"); c.AddValue("name", name); c.AddValue("body", e.cb.name); c.AddValue("altitude", Shell(e, alt).ToString("0", IC)); c.AddValue("speed", "0," + wind.ToString("0.##", IC) + ",0"); c.AddValue("speedMode", "LinearSurface"); c.AddValue("detailSpeed", "0,4,0");
            ConfigNode st = c.AddNode("settings");
            st.AddValue("_Color", ((int)(tint.r * 255)) + "," + ((int)(tint.g * 255)) + "," + ((int)(tint.b * 255)) + ",255"); st.AddValue("_DetailScale", Math.Max(20, e.cb.Radius / 90e3).ToString("0", IC)); st.AddValue("_DistFade", "1"); st.AddValue("_DistFadeVert", "0.00004");
            Tex(st, "_MainTex", e, main, false); if (bump != null) { Tex(st, "_BumpMap", e, bump, false); st.AddValue("_BumpScale", "0.4"); }
            foreach (string d in new[] { "StockVolumetricClouds/Clouds/Textures/PluginData/detail1", "BoulderCo/Atmosphere/Textures/detail1", "BoulderCo/Atmosphere/Textures/detail", "RSSVE/Textures/Main/detail1" })
                if (GameDatabase.Instance.ExistsTexture(d)) { st.AddValue("_DetailTex", d); break; }
            bool deck = main == "main" && ClimateOf(e.b, e.air.P0, e.sea) == KCCloudGen.Climate.Thick; Fine(st, e, deck); if (KCCloudMaps.Common("detail") != null) st.SetValue("_Color", ((int)(tint.r * 282)) + "," + ((int)(tint.g * 282)) + "," + ((int)(tint.b * 282)) + "," + (deck ? "300" : ((int)(255 * 1.2 / KCCloudGen.DETAIL_MEAN)).ToString()));
            ConfigNode l2 = c.AddNode("layer2D"); l2.AddNode("macroCloudMaterial").AddValue("_RimDist", "0"); l2.AddNode("shadowMaterial").AddValue("_ShadowFactor", "0.7");
            return c;
        }

        // ---------------------------------------------------------------- skies
        /// <summary>The bound bodies whose air Scatterer draws (KCSkies).</summary>
        public static readonly HashSet<CelestialBody> Skies = new HashSet<CelestialBody>();
    }
}
