// KerbalCosmos: the air, dusk and seas of our planets as Scatterer draws them (KCVisuals hands the planets over).
// Scatterer sets a planet up by its name from config nodes. Ours are worked out here from each planet's own air: how much gas
// stands over the ground (how bright and how deep the sky is), its colour (KCPlanets' sky colour, the one the far disc shows),
// dust and haze, the star's light, wind and gravity for the waves, moons that can stand before the star. Nothing is borrowed
// from other planet packs, so it looks the same whichever of them is installed.
// Scatterer works a planet's sky out once and keeps it on disk; a planet that has not changed (quickload, revert, another
// scene) is left alone. And it is watched: a planet that lost its air for whatever reason gets it back within seconds.
// No compile-time reference to Scatterer: everything goes through reflection and does nothing without it.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using UnityEngine;

namespace KerbalCosmos
{
    public static class KCSkies
    {
        static readonly CultureInfo IC = CultureInfo.InvariantCulture;
        const BindingFlags ALL = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

        // ---------------------------------------------------------------- what a planet's air looks like
        /// <summary>The air as light goes through it. Lengths in km, scattering per km (red, green, blue).</summary>
        public struct Look { public double HR, HM, g; public Vector3d bR, bM, absorb; public double absH, absW; public double exposure; public bool haze; }
        // what the Earth's air scatters straight up through all of it, mean of the three colours
        const double TAU0 = 0.1485;
        /// <summary>How the air of this planet scatters light.</summary>
        public static Look LookOf(KCPlanets.Body b, KCAtmo.Info a, bool sea)
        {
            var L = new Look(); bool giant = b.type == 2 || b.type == 4; double H = Math.Min(a.H, 0.022 * b.R) / 1000 * 1.06, T = Math.Max(30, a.T0), f = Frac(b.seed * 3.17f);
            // molecules at the ground against the Earth's, and how strongly a molecule of this gas scatters (hydrogen a fifth of air, carbon dioxide twice)
            double n = a.P0 / 101.325 * 288 / T, gas = a.M < 0.01 ? 0.2 : a.M > 0.04 ? 2.3 : 1, tau = TAU0 * n * gas * H / 9;
            bool living = a.oxygen, thick = b.type == 3 || a.P0 > 500 || b.teq > 400, cold = !thick && (b.type == 1 || b.teq < 200); double dust = 0;
            if (giant) tau = 0.10;                                                                 // altitude 0 is a place in the clouds: what stands over it is much the same on all of them
            else
            {
                // much more gas than the Earth's makes the sky whiter and the ground paler, not a wall of milk
                if (tau > TAU0) tau = TAU0 * Math.Pow(tau / TAU0, 0.45);
                if (living || sea) dust = 0;
                else if (thick) dust = 0.12 + 0.18 * f;
                else if (cold) dust = 0.12 + 0.20 * f;
                else dust = (0.06 + 0.16 * f) * Math.Min(1.3, Math.Pow(Math.Max(1e-4, a.P0), 0.25));   // wind needs some air to lift it
            }
            // the colour of a clear sky goes with what the air scatters, through the eye's (the screen's) curve
            Vector3d t = Tint(b.ca); if (living || sea || giant) t = t * 0.65 + new Vector3d(0.177, 0.42, 1) * 0.35;      // (clean air of any kind: blue most of all, red least, so that the star sets golden)
            double mean = (t.x + t.y + t.z) / 3; tau += dust * 0.75; Vector3d c = t * (tau / H / mean);
            L.HR = H; L.HM = Math.Max(0.6, (living || sea ? 0.22 : 0.45) * H); L.g = dust > 0 ? 0.78 : 0.85; L.bR = c; L.haze = (thick || cold) && !giant;
            L.bM = living || sea || giant ? c : t * (dust * 0.25 / L.HM / mean);                   // droplets close to the ground, or dust
            if (living) { double q = H / 9; L.absorb = new Vector3d(0.00035, 0.00085, 0.000036) / q; L.absH = 25 * q; L.absW = 15 * q; }          // ozone: the blue of a clear dusk
            else if (L.haze)
            {
                // haze that swallows blue: without it the star would set blue behind an orange sky
                double m = Math.Max(t.x, Math.Max(t.y, t.z)); L.absH = 0.4 * H; L.absW = 1.4 * H; double col = 1.36 * H;            // (km of full strength in the tent from the ground up)
                for (int i = 0; i < 3; i++) { double want = tau * (m / mean) * (1 + 0.5 * (1 - t[i] / m)); L.absorb[i] = Math.Max(0, want - tau * t[i] / mean) / col; }
            }
            L.exposure = dust > 0 && !L.haze ? 0.15 : 0.2; return L;
        }
        static Vector3d Tint(Color c) { double m = Math.Max(0.05, Math.Max(c.r, Math.Max(c.g, c.b))); return new Vector3d(P18(c.r / m), P18(c.g / m), P18(c.b / m)); }
        static double P18(double x) { return Math.Pow(Math.Max(0.12, x), 1.8); }
        static double Frac(double x) { return x - Math.Floor(x); }
        /// <summary>How much of the light gets through all the air above altitude 'alt' (m) from a star this high (sine), mean of the colours.</summary>
        public static double Through(Look L, double alt, double sin)
        {
            double k = 1 / Math.Max(0.03, sin + 0.05 * Math.Exp(-12 * Math.Max(0, sin))), h = alt / 1000, tr = (L.bR.x + L.bR.y + L.bR.z) / 3 * L.HR * Math.Exp(-h / L.HR) + (L.bM.x + L.bM.y + L.bM.z) / 2.7 * L.HM * Math.Exp(-h / L.HM); return Math.Exp(-tr * k);
        }

        /// <summary>What is left, colour by colour, of light that reaches a point (from the planet's centre, m) out of this direction (unit)
        /// through the planet's air. The ground in the way is not looked at.</summary>
        public static Color Filter(Look L, double R, Vector3d from, Vector3d dir)
        {
            double top = R + 13000 * L.HR, b = Vector3d.Dot(from, dir), r2 = from.sqrMagnitude, q = b * b - r2 + top * top; if (q <= 0 || L.HR <= 0) return Color.white;
            double t0 = Math.Max(0, -b - Math.Sqrt(q)), t1 = -b + Math.Sqrt(q); if (t1 <= t0) return Color.white; double low = Math.Max(t0, Math.Min(t1, -b)), dr = 0, dm = 0, da = 0;
            // short steps where the way is lowest, longer ones farther off, on both sides of that place
            for (int side = 0; side < 2; side++)
            {
                double len = side == 0 ? low - t0 : t1 - low; if (len <= 0) continue;
                for (int i = 0; i < 24; i++) { double u0 = i / 24.0, u1 = (i + 1) / 24.0, x0 = u0 * u0 * len, x1 = u1 * u1 * len, t = low + (side == 0 ? -1 : 1) * 0.5 * (x0 + x1), h = Math.Max(0, Math.Sqrt(r2 + 2 * b * t + t * t) - R) / 1000, w = (x1 - x0) / 1000; dr += w * Math.Exp(-h / L.HR); dm += w * Math.Exp(-h / L.HM); if (L.absW > 0) da += w * Math.Max(0, 1 - Math.Abs(h - L.absH) / L.absW); }
            }
            Vector3d o = L.bR * dr + L.bM * (dm / 0.9) + L.absorb * da; return new Color((float)Math.Exp(-o.x), (float)Math.Exp(-o.y), (float)Math.Exp(-o.z), 1f);
        }
        static readonly Dictionary<CelestialBody, KeyValuePair<KCPlanets.Body, Look>> looks = new Dictionary<CelestialBody, KeyValuePair<KCPlanets.Body, Look>>();
        /// <summary>The air of one of the planets there now; false: it has none.</summary>
        public static bool LookOf(CelestialBody cb, out Look l)
        {
            l = default(Look); KCAtmo.Info a; if (cb == null || !cb.atmosphere || !KCAtmo.Last.TryGetValue(cb, out a)) return false; KCPlanets.Body b = KCProxies.BodyOf(cb); if (b == null) return false;
            KeyValuePair<KCPlanets.Body, Look> k; if (!looks.TryGetValue(cb, out k) || !ReferenceEquals(k.Key, b)) looks[cb] = k = new KeyValuePair<KCPlanets.Body, Look>(b, LookOf(b, a, cb.ocean)); l = k.Value; return true;
        }
        /// <summary>What the air of the planets here leaves of light that comes to a place (world) out of this direction (unit).</summary>
        public static Color Filter(Vector3d world, Vector3d dir)
        {
            Color c = Color.white; if (KCProxies.Bound == null) return c;
            foreach (KeyValuePair<CelestialBody, KCAtmo.Info> kv in KCAtmo.Last)
            {
                CelestialBody cb = kv.Key; if (cb == null) continue; Vector3d r = world - cb.position; double b = Vector3d.Dot(r, dir), top = cb.Radius + 1.5 * kv.Value.depth, d2 = r.sqrMagnitude; if (d2 > top * top && (b > 0 || d2 - b * b > top * top)) continue;
                Look l; if (LookOf(cb, out l)) c *= Filter(l, cb.Radius, r, dir);
            }
            return c;
        }

        // ---------------------------------------------------------------- the config nodes
        static string N(double x) { return x.ToString("0.#########", IC); }
        static string V(Vector3d v) { return N(v.x) + "," + N(v.y) + "," + N(v.z); }
        static void AirNode(ConfigNode o, string name, KCVisuals.Entry e)
        {
            KCPlanets.Body b = e.b; Look L = LookOf(b, e.air, e.sea); o.ClearData(); bool giant = b.type == 2 || b.type == 4;
            // The air begins below altitude 0: down to the lowest land, and a good kilometre under a sea, whose surface is drawn with straight edges that dip under the
            // round one. As dense as before at altitude 0.
            KCGroundMod gm = KCGround.ModOf(e.cb); double drop = giant ? 0 : Math.Min(0.6 * L.HR, Math.Max(1.2, !e.sea && gm != null && gm.HasTerrain ? -gm.GetVertexMinHeight() / 1000 : 0)), dR = Math.Exp(drop / L.HR), dM = Math.Exp(Math.Min(1.5, drop / L.HM)); L.bR *= dR; L.bM *= dM; L.absH += drop;
            o.AddValue("name", name); o.AddValue("atmosphereStartRadiusScale", (1 - drop * 1000 / e.cb.Radius).ToString("0.########", IC)); o.AddValue("HR", N(L.HR)); o.AddValue("HM", N(L.HM)); o.AddValue("m_betaR", V(L.bR)); o.AddValue("BETA_MSca", V(L.bM)); o.AddValue("m_mieG", N(L.g));
            bool oz = L.absorb.sqrMagnitude > 0; o.AddValue("ozoneAbsorption", V(L.absorb)); o.AddValue("ozoneHeight", N(oz ? L.absH : 25)); o.AddValue("ozoneFalloff", N(oz ? L.absW : 15)); o.AddValue("useOzone", oz ? "True" : "False");
            o.AddValue("averageGroundReflectance", N(Math.Max(0.02, Math.Min(0.4, 0.5 * b.albedo)))); o.AddValue("multipleScattering", "True"); o.AddValue("godrayStrength", "0.7"); o.AddValue("flattenScaledSpaceMesh", "0"); o.AddValue("rimBlend", "20"); o.AddValue("rimpower", "600");
            // the glint of the star on seas seen from space
            Color sc = KCProxies.Bound != null ? KCSuns.LightColor(KCProxies.Bound.teff) : Color.white; double sp = e.sea ? 80 : 0; o.AddValue("specR", N(sp * sc.r)); o.AddValue("specG", N(sp * 0.92 * sc.g)); o.AddValue("specB", N(sp * 0.85 * sc.b)); o.AddValue("shininess", "80");
            o.AddValue("noonSunlightExtinctionStrength", "1"); o.AddValue("cloudColorMultiplier", "1"); o.AddValue("cloudScatteringMultiplier", N(L.exposure)); o.AddValue("cloudSkyIrradianceMultiplier", N(L.exposure)); o.AddValue("volumetricsColorMultiplier", "1"); o.AddValue("EVEIntegration_preserveCloudColors", "True"); o.AddValue("adjustScaledTexture", "False");
            foreach (string k in new[] { "scaledLandBrightnessAdjust", "scaledLandContrastAdjust", "scaledLandSaturationAdjust", "scaledOceanBrightnessAdjust", "scaledOceanContrastAdjust", "scaledOceanSaturationAdjust" }) o.AddValue(k, "1");
            ConfigNode p = o.AddNode("configPoints").AddNode("Item"); p.AddValue("altitude", "0"); p.AddValue("skyExposure", N(L.exposure)); p.AddValue("skyAlpha", "1"); p.AddValue("skyExtinctionTint", "1"); p.AddValue("scatteringExposure", N(L.exposure)); p.AddValue("extinctionThickness", "1"); p.AddValue("postProcessAlpha", "1"); p.AddValue("postProcessDepth", N(e.cb.pqsController == null ? 0 : (L.haze ? 0.2 : 0.3) * Math.Max(0.4, Math.Min(1.4, Math.Sqrt(e.cb.Radius / 6.4e6)))));
            // (Near ground is held out of the haze, all of it is there at about that many thousand km. With 0 the land was blue from 4 km up. RSS's planets have 0.5: with that
            // far land stood dark before the bright horizon here, and the haze jumped where the globe hands over to the ground, 140 km up.)
            p.AddValue("extinctionTint", N(giant || L.haze ? 0.1 : 0.2));
        }
        static void SeaNode(ConfigNode o, string name, KCVisuals.Entry e)
        {
            KCPlanets.Body b = e.b; o.ClearData(); double g = e.cb.gravParameter / (e.cb.Radius * e.cb.Radius), rho = e.air.P0 / 101.325 * 288 / Math.Max(30, e.air.T0) * e.air.M / 0.029;
            double wind = Math.Max(3, Math.Min(12, (5 + 5 * Frac(b.seed * 5.31f)) * Math.Pow(Math.Max(0.05, rho), 0.25)));       // dense air pushes harder
            o.AddValue("name", name); o.AddValue("AMP", "1"); o.AddValue("m_windSpeed", N(wind)); o.AddValue("m_omega", "0.84"); o.AddValue("m_gravity", N(g)); o.AddValue("maxWaveInteractionShipAltitude", "500");
            double cap = Math.Max(0, Math.Min(0.5, 0.05 * wind)); o.AddValue("m_whiteCapStr", N(cap)); o.AddValue("shoreFoam", "1"); o.AddValue("m_farWhiteCapStr", N(0.5 * cap));
            o.AddValue("m_oceanUpwellingColor", "0.012,0.045,0.075"); o.AddValue("m_UnderwaterColor", "0.1,0.75,0.8"); o.AddValue("offScreenVertexStretch", "1.25"); o.AddValue("alphaRadius", "1000"); o.AddValue("transparencyDepth", "20"); o.AddValue("darknessDepth", "200"); o.AddValue("refractionIndex", "1.33"); o.AddValue("skyReflectionStrength", "0.8");
            o.AddValue("causticsTexturePath", "StockScattererConfigs/Planets/Caustics.png"); o.AddValue("causticsLayer1Scale", "0.2,0.2"); o.AddValue("causticsLayer1Speed", "0.0612,-0.1512"); o.AddValue("causticsLayer2Scale", "0.2771,0.2671"); o.AddValue("causticsLayer2Speed", "-0.07487,0.17487"); o.AddValue("causticsMultiply", "1"); o.AddValue("causticsUnderwaterLightBoost", "2"); o.AddValue("causticsMinBrightness", "0.5"); o.AddValue("causticsBlurDepth", "15"); o.AddValue("lightRaysStrength", "1");
        }
        static void ItemNode(ConfigNode o, string name, double load, bool sea, KCVisuals.Entry e, List<string> casters)
        {
            o.ClearData(); Color c = KCProxies.Bound != null ? KCSuns.LightColor(KCProxies.Bound.teff) : Color.white;
            o.AddValue("celestialBodyName", name); o.AddValue("transformName", name); o.AddValue("loadDistance", load.ToString("0", IC)); o.AddValue("unloadDistance", (load * 1.02).ToString("0", IC)); o.AddValue("mainSunCelestialBody", KCProxies.STAR); o.AddValue("sunColor", N(c.r) + "," + N(c.g) + "," + N(c.b)); o.AddValue("sunsUseIntensityCurves", "False");
            o.AddValue("hasOcean", sea ? "True" : "False"); o.AddValue("flatScaledSpaceModel", "True"); o.AddValue("usesCloudIntegration", "True"); o.AddValue("cloudIntegrationUsesScattererSunColors", "False");
            if (casters != null && casters.Count > 0) { ConfigNode k = o.AddNode("eclipseCasters"); foreach (string s in casters) k.AddValue("Item", s); }
        }
        // who can stand before the star of this body: its planet, its moons, its sisters; the largest in its sky first, four at most
        public static List<string> Casters(KCVisuals.Entry e, List<KCVisuals.Entry> list)
        {
            var r = new List<KeyValuePair<double, string>>();
            foreach (KCVisuals.Entry o in list)
            {
                if (o == e || o.cb == null || o.b == null) continue; double d = o.b.parent == e.b ? o.b.a : o.b == e.b.parent ? e.b.a : o.b.parent != null && o.b.parent == e.b.parent ? Math.Max(1e-9, Math.Abs(o.b.a - e.b.a)) : 0;
                if (d <= 0) continue; double ang = o.b.R / (d * 1.495978707e11); if (ang > 1e-3) r.Add(new KeyValuePair<double, string>(-ang, o.cb.bodyName));
            }
            r.Sort((x, y) => x.Key.CompareTo(y.Key)); var n = new List<string>(); for (int i = 0; i < r.Count && i < 4; i++) n.Add(r[i].Value); return n;
        }

        class Want { public string sig = ""; public float load; public bool sea; public Color sun; public List<string> casters = new List<string>(); }
        static readonly Dictionary<string, Want> wants = new Dictionary<string, Want>(); static bool none;
        static ConfigNode Child(ConfigNode[] roots, string kind, string name)
        {
            foreach (ConfigNode r in roots) foreach (ConfigNode a in r.GetNodes(kind)) if (a.GetValue("name") == name) return a;
            if (roots.Length == 0) return null; ConfigNode at = roots[0]; foreach (ConfigNode r in roots) if (r.HasValue("kerbalCosmos")) at = r; ConfigNode n = at.AddNode(kind); n.AddValue("name", name); return n;
        }
        /// <summary>These planets are there now: their skies and seas into Scatterer's configs, and into the Scatterer that is running.
        /// True: done (or there is no Scatterer).</summary>
        public static bool Set(List<KCVisuals.Entry> list)
        {
            KCVisuals.Skies.Clear(); if (GameDatabase.Instance == null) return false; if (T("Scatterer.Scatterer") != null) Waves();
            ConfigNode[] lists = GameDatabase.Instance.GetConfigNodes("Scatterer_planetsList"), airs = GameDatabase.Instance.GetConfigNodes("Scatterer_atmosphere"), seas = GameDatabase.Instance.GetConfigNodes("Scatterer_ocean");
            if (lists.Length == 0 || airs.Length == 0 || T("Scatterer.Scatterer") == null) { if (!none) Debug.Log("[KerbalCosmos.Skies] scatterer not installed"); none = true; return true; }
            ConfigNode items = lists[0].GetNode("scattererCelestialBodies") ?? lists[0].AddNode("scattererCelestialBodies"); var item = new Dictionary<string, ConfigNode>(); foreach (ConfigNode i in items.GetNodes("Item")) { string n = i.GetValue("celestialBodyName"); if (n != null) item[n] = i; }
            var by = new Dictionary<string, KCVisuals.Entry>(); foreach (KCVisuals.Entry e in list) if (e.cb != null) by[e.cb.bodyName] = e;
            int nAir = 0, nSea = 0, nNew = 0; var changed = new HashSet<string>(); if (KCProxies.Star == null) return true;
            foreach (CelestialBody cb in KCProxies.Pool)
            {
                string name = cb.bodyName; KCVisuals.Entry e; bool on = by.TryGetValue(name, out e) && e.hasAir; Want w; if (!wants.TryGetValue(name, out w)) wants[name] = w = new Want();
                ConfigNode it; if (!item.TryGetValue(name, out it)) { it = items.AddNode("Item"); w.sig = ""; }
                double load = on ? (e.b.type == 2 || e.b.type == 4 ? 1.06 : 600) * e.cb.Radius : 0;      // (giants: only just over the clouds. From farther off a round shell of haze stood about the flattened globe and turned its colours grey)
                bool sea = on && e.sea && seas.Length > 0; List<string> cast = on ? Casters(e, list) : new List<string>();
                if (on) { nAir++; if (sea) nSea++; KCVisuals.Skies.Add(cb); }
                var tmp = new ConfigNode("Item"); ItemNode(tmp, name, load, sea, e, cast); var a = new ConfigNode("Atmo"); var s = new ConfigNode("Ocean"); if (on) { AirNode(a, name, e); if (sea) SeaNode(s, name, e); }
                string sig = tmp + "/" + (on ? cb.Radius.ToString("R", IC) + a + s : ""); if (sig == w.sig && it.GetValue("loadDistance") == tmp.GetValue("loadDistance")) continue;      // (the second: the game's configs were read again)
                w.sig = sig; w.load = (float)load; w.sea = sea; w.casters = cast; w.sun = KCProxies.Bound != null ? KCSuns.LightColor(KCProxies.Bound.teff) : Color.white; changed.Add(name); if (on) nNew++;
                Copy(tmp, it); if (on) { ConfigNode d = Child(airs, "Atmo", name); if (d != null) Copy(a, d); if (sea) { d = Child(seas, "Ocean", name); if (d != null) Copy(s, d); } }
            }
            if (changed.Count == 0) return true;
            Debug.Log("[KerbalCosmos.Skies] air on " + nAir + " bodies, seas on " + nSea + (nNew < nAir ? " (" + nNew + " new)" : ""));
            object inst = Inst(); if (inst == null) return true;                                   // the next scene's Scatterer reads the configs
            IList bodies = Bodies(inst); if (bodies == null) return true;
            foreach (object sb in new ArrayList(bodies))
            {
                string name = F(sb, "celestialBodyName") as string; Want w; if (name == null || !changed.Contains(name) || !wants.TryGetValue(name, out w)) continue;
                Unload(inst, sb); Fill(sb, w);
            }
            return true;
        }
        static void Copy(ConfigNode from, ConfigNode to) { to.ClearData(); foreach (ConfigNode.Value v in from.values) to.AddValue(v.name, v.value); foreach (ConfigNode c in from.nodes) to.AddNode(c.CreateCopy()); }
        static void Fill(object sb, Want w)
        {
            Put(sb, "loadDistance", w.load); Put(sb, "unloadDistance", w.load * 1.02f); Put(sb, "hasOcean", w.sea); Put(sb, "sunColor", w.sun); Put(sb, "eclipseCasters", new List<string>(w.casters));
            Put(sb, "flatScaledSpaceModel", true); Put(sb, "usesCloudIntegration", true);        // (without the second one the cloud mod's clouds get no light and are black)
        }

        // ---------------------------------------------------------------- the running Scatterer
        static readonly Dictionary<string, Type> types = new Dictionary<string, Type>(); static readonly Dictionary<KeyValuePair<Type, string>, MemberInfo> members = new Dictionary<KeyValuePair<Type, string>, MemberInfo>();
        static Type T(string full) { Type t; if (types.TryGetValue(full, out t)) return t; foreach (AssemblyLoader.LoadedAssembly la in AssemblyLoader.loadedAssemblies) { t = la.assembly.GetType(full, false); if (t != null) break; } types[full] = t; return t; }
        static MemberInfo M(Type t, string n)
        {
            MemberInfo m; var k = new KeyValuePair<Type, string>(t, n); if (members.TryGetValue(k, out m)) return m;
            for (Type q = t; q != null && m == null; q = q.BaseType) m = (MemberInfo)q.GetField(n, ALL | BindingFlags.DeclaredOnly) ?? q.GetProperty(n, ALL | BindingFlags.DeclaredOnly); members[k] = m; return m;
        }
        static object F(object o, string n) { if (o == null) return null; Type t = o as Type; object i = t != null ? null : o; MemberInfo m = M(t ?? o.GetType(), n); var f = m as FieldInfo; if (f != null) return f.GetValue(i); var p = m as PropertyInfo; return p != null ? p.GetValue(i, null) : null; }
        static void Put(object o, string n, object v) { Type t = o as Type; var f = M(t ?? o.GetType(), n) as FieldInfo; if (f != null) f.SetValue(t != null ? null : o, v); }
        static bool Yes(object o, string n) { object v = F(o, n); return v is bool && (bool)v; }
        static bool Alive(object o) { var u = o as UnityEngine.Object; return u != null; }
        /// <summary>Scatterer is there and draws the water.</summary>
        public static bool DrawsSeas { get { if (T("Scatterer.Scatterer") == null) return false; if (Time.unscaledTime > seasNext) { seasNext = Time.unscaledTime + 3f; object i = Inst(); seasOn = i == null || !(F(F(i, "mainSettings"), "useOceanShaders") is bool) || Yes(F(i, "mainSettings"), "useOceanShaders"); } return seasOn; } }
        static float seasNext; static bool seasOn = true;
        static object Inst() { Type t = T("Scatterer.Scatterer"); object i = t != null ? F(t, "Instance") : null; return Alive(i) ? i : null; }
        static IList Bodies(object inst) { return F(F(inst, "planetsConfigsReader"), "scattererCelestialBodies") as IList; }
        static void Unload(object inst, object sb)
        {
            if (!Yes(sb, "active")) return; object mgr = F(inst, "scattererCelestialBodiesManager"); MethodInfo m = mgr.GetType().GetMethod("UnloadEffectsForBody", ALL);
            try { m.Invoke(mgr, new[] { sb }); }
            catch (Exception e) { Debug.LogWarning("[KerbalCosmos.Skies] unloading " + F(sb, "celestialBodyName") + ": " + (e.InnerException ?? e).Message); Put(sb, "prolandManager", null); Put(sb, "active", false); }
        }

        /// <summary>Something that Scatterer looks for only once has changed on this planet (its ring is there now): set up again if it is loaded.</summary>
        public static void Again(CelestialBody cb)
        {
            try { object inst = Inst(); IList l = inst != null ? Bodies(inst) : null; if (l != null) foreach (object sb in l) if (F(sb, "celestialBody") as CelestialBody == cb) { Unload(inst, sb); return; } }
            catch (Exception e) { Debug.LogWarning("[KerbalCosmos.Skies] " + e.Message); }
        }
        // The waves go by the game's clock: in time warp the sea was a flicker. They run four times as fast at most.
        static double waves, wavesUT = -1; static int wavesFrame; static bool wavesOn;
        static void Waves()
        {
            if (wavesOn) return; wavesOn = true;
            try
            {
                var h = new HarmonyLib.Harmony("KerbalCosmos.Waves"); var pre = new HarmonyLib.HarmonyMethod(typeof(KCSkies), "WavePre");
                foreach (string n in new[] { "Scatterer.OceanFFTgpu", "Scatterer.OceanWhiteCaps" }) { Type t = T(n); MethodInfo m = t != null ? HarmonyLib.AccessTools.DeclaredMethod(t, "InitWaveSpectrum", new[] { typeof(float) }) : null; if (m != null && m.GetParameters()[0].Name == "t") h.Patch(m, prefix: pre); }
                Type tn = T("Scatterer.SkyNode"); MethodInfo ld = tn != null ? HarmonyLib.AccessTools.DeclaredMethod(tn, "LoadPrecomputedAtmo", new[] { typeof(string) }) : null; if (ld != null && ld.GetParameters()[0].Name == "atlasPath") h.Patch(ld, prefix: new HarmonyLib.HarmonyMethod(typeof(KCSkies), "LoadPre"));
            }
            catch (Exception e) { Debug.LogWarning("[KerbalCosmos.Skies] waves: " + e.Message); }
        }
        // where Scatterer keeps the sky it is reading now
        static readonly Dictionary<string, string> folders = new Dictionary<string, string>();
        static void LoadPre(object __instance, string atlasPath) { try { string n = F(__instance, "celestialBodyName") as string; if (n != null) folders[n] = Path.GetDirectoryName(atlasPath); } catch (Exception) { } }
        static void WavePre(ref float t)
        {
            if (Time.frameCount != wavesFrame) { wavesFrame = Time.frameCount; double ut = Planetarium.GetUniversalTime(), d = wavesUT < 0 ? 0 : ut - wavesUT; wavesUT = ut; waves = (waves + Math.Max(0, Math.Min(d, 4.0 * Time.unscaledDeltaTime))) % 20000.0; }
            t = (float)waves;
        }

        // ---------------------------------------------------------------- watching it
        // What went wrong before: a planet whose setup met an error once (while a scene was starting, say) is struck off Scatterer's
        // list until the next scene; and when its sums broke off half way it never started any others. Then there was no air.
        static object seen; static float seenAt, next; static readonly List<object> all = new List<object>(); static readonly Dictionary<object, float> bad = new Dictionary<object, float>(); static readonly Dictionary<object, int> tries = new Dictionary<object, int>();
        static float sumsAt = -1; static int sumsFrame, logs;
        static readonly HashSet<string> marked = new HashSet<string>();
        public static void Tick()
        {
            if (Time.unscaledTime < next) return; next = Time.unscaledTime + 0.5f; if (T("Scatterer.Scatterer") == null) return;
            object inst = Inst(); if (inst == null) { seen = null; return; } Waves(); IList l = Bodies(inst); if (l == null) return;
            if (!ReferenceEquals(inst, seen)) { seen = inst; seenAt = Time.unscaledTime; all.Clear(); bad.Clear(); tries.Clear(); foreach (object o in l) all.Add(o); }
            Sums(); if (!Yes(inst, "coreInitiated") || Time.unscaledTime - seenAt < 4f) return;
            foreach (object sb in all)
            {
                Lamps(sb); string why = Wrong(sb, l), name = F(sb, "celestialBodyName") as string; if (why == null) { bad.Remove(sb); if (Yes(sb, "active") && name != null && name.StartsWith(KCProxies.PREFIX)) Mark(sb, name); continue; }
                float t; if (!bad.TryGetValue(sb, out t)) { bad[sb] = Time.unscaledTime; continue; } if (Time.unscaledTime - t < 3f) continue;
                int n; tries.TryGetValue(sb, out n); if (n >= 5) continue; tries[sb] = n + 1; bad.Remove(sb);
                if (logs++ < 20) Debug.Log("[KerbalCosmos.Skies] the air of " + name + " is set up again: " + why);
                try { if (!l.Contains(sb)) { Put(sb, "prolandManager", null); Put(sb, "active", false); l.Add(sb); } else Unload(inst, sb); } catch (Exception e) { Debug.LogWarning("[KerbalCosmos.Skies] " + name + ": " + e.Message); }
                break;
            }
        }
        // Scatterer looks for a planet's star among the lights there are when a scene starts. Without it every frame ends in an error (no air at all),
        // or the home Sun's light, dark out here, is taken for it
        static void Lamps(object sb)
        {
            object pm = Yes(sb, "active") ? F(sb, "prolandManager") : null; string n = F(sb, "celestialBodyName") as string; if (pm == null || n == null || !n.StartsWith(KCProxies.PREFIX)) return;
            Light a = KCSuns.LocalLight(KCProxies.Star), b = KCSuns.ScaledLight(KCProxies.Star); if (a != null && !ReferenceEquals(F(pm, "mainSunLight"), a)) Put(pm, "mainSunLight", a); if (b != null && !ReferenceEquals(F(pm, "mainScaledSunLight"), b)) Put(pm, "mainScaledSunLight", b);
        }
        // what is wrong with a planet that should have its air now, or null
        static string Wrong(object sb, IList l)
        {
            if (!Yes(sb, "isFound")) return null; var cb = F(sb, "celestialBody") as CelestialBody; var tr = F(sb, "transform") as Transform; if (cb == null || tr == null) return null;
            double d = Eye(cb); float load = (float)F(sb, "loadDistance"); if (!(d < 0.97 * load)) return null;
            if (!l.Contains(sb)) return "an error while it was set up"; if (!Yes(sb, "active")) return "it was not loaded";
            object pm = F(sb, "prolandManager"), sn = F(pm, "skyNode"); if (!Alive(sn)) return "it is gone"; if (Math.Abs((double)(float)F(sn, "Rg") - cb.Radius) > 1 + 1e-5 * cb.Radius) return "the planet has another size now";
            if (!Yes(sn, "precomputedAtmoLoaded") || !Yes(sn, "atmosphereShadersInitiated")) return F(T("Scatterer.AtmoPreprocessor"), "atmoGenerationRunning") is bool && (bool)F(T("Scatterer.AtmoPreprocessor"), "atmoGenerationRunning") ? null : "it was never finished";
            object sky = F(sn, "skySphere"); var go = F(sky, "GameObject") as GameObject; if (go == null) return "its sky is gone"; bool sc = Yes(sn, "inScaledSpace"); if (HighLogic.LoadedScene != GameScenes.TRACKSTATION && go.layer != (sc ? 9 : 15)) return "its sky is on the wrong side";
            if (Yes(sn, "hasRingObjectAndShadowActivated") && !Alive(F(sn, "ringObject"))) return "its ring was made anew"; object haze = F(sn, "localScatteringContainer"); if (haze != null && Yes(haze, "activated") == sc) return "its haze is on the wrong side"; return null;
        }
        // metres from the nearer of eye and craft to the planet, as Scatterer measures it
        static double Eye(CelestialBody cb)
        {
            double d = double.MaxValue; Camera c = ScaledCamera.Instance != null ? ScaledCamera.Instance.cam : PlanetariumCamera.Camera; if (c != null) d = ((Vector3d)ScaledSpace.ScaledToLocalSpace(c.transform.position) - cb.position).magnitude;
            Vessel v = FlightGlobals.ActiveVessel; if (v != null) d = Math.Min(d, ((Vector3d)v.transform.position - cb.position).magnitude); return d;
        }
        // Its sums for a new planet: spread over many frames instead of one second at a time (the game stood still on the way in), and
        // started afresh when they broke off (every step waits for one physics step: they cannot take this long)
        static void Sums()
        {
            Type t = T("Scatterer.AtmoPreprocessor"); if (t == null) return; object pre = F(t, "Instance"); if (!Alive(pre)) return; object run = F(t, "atmoGenerationRunning"); if (!(run is bool)) return;
            if (!(bool)run) { sumsAt = -1; long want = HighLogic.LoadedSceneIsFlight ? 1L : 1000L; object ms = F(pre, "generationMsThreshold"); if (ms is long && (long)ms != want) Put(pre, "generationMsThreshold", want); return; }
            if (sumsAt < 0) { sumsAt = Time.fixedTime; sumsFrame = Time.frameCount; return; }
            if (Time.fixedTime - sumsAt < 45f || Time.frameCount - sumsFrame < 1200) return; sumsAt = -1; Debug.LogWarning("[KerbalCosmos.Skies] scatterer's sums for a sky broke off: started again"); Put(t, "atmoGenerationRunning", false);
        }

        // ---------------------------------------------------------------- what it keeps on disk
        // 22 MB for every planet with air ever visited, for ever. Ours are marked with a small file; the ones not used for longest go.
        const int KEEP = 24; const string MARK = "KerbalCosmos.txt";
        static string CacheDir { get { return KSPUtil.ApplicationRootPath + "GameData/ScattererAtmosphereCache/PluginData"; } }
        static void Mark(object sb, string name)
        {
            Want w; if (!wants.TryGetValue(name, out w) || marked.Contains(w.sig) || !folders.ContainsKey(name)) return; marked.Add(w.sig);
            try
            {
                string dir; folders.TryGetValue(name, out dir); if (dir == null || !Directory.Exists(dir)) return; KCPlanets.Body b = KCProxies.BodyOf((CelestialBody)F(sb, "celestialBody"));
                File.WriteAllText(Path.Combine(dir, MARK), "The sky of " + (b != null ? b.name : name) + ", worked out by Scatterer for Kerbal Cosmos. It is made again when it is needed.\n");
                var old = new List<KeyValuePair<DateTime, string>>(); foreach (string q in Directory.GetDirectories(CacheDir)) { string m = Path.Combine(q, MARK); if (File.Exists(m)) old.Add(new KeyValuePair<DateTime, string>(File.GetLastWriteTimeUtc(m), q)); }
                if (old.Count <= KEEP) return; old.Sort((x, y) => x.Key.CompareTo(y.Key)); int n = 0; for (int i = 0; i < old.Count - KEEP; i++) try { Directory.Delete(old[i].Value, true); n++; } catch (Exception) { }
                if (n > 0) Debug.Log("[KerbalCosmos.Skies] skies of " + n + " planets not visited for long taken off the disk");
            }
            catch (Exception e) { Debug.LogWarning("[KerbalCosmos.Skies] cache: " + e.Message); }
        }
    }
}
