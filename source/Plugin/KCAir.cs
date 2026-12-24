// KerbalCosmos: a sky without scatterer.
// Scatterer draws the air of procedural planets where it is installed (KCVisuals). Without it they get what KSP gives its own
// planets: its sky dome (AtmosphereFromGround), copied from the home planet's, in this planet's sky colour, lit by its own star,
// weaker where the air is thin. Before, their sky was black in the middle of the day.
using System;
using System.Collections.Generic;
using UnityEngine;

namespace KerbalCosmos
{
    public static class KCAir
    {
        static int scat = -1;
        /// <summary>Scatterer is installed.</summary>
        public static bool Scatterer { get { if (scat < 0) { scat = 0; foreach (AssemblyLoader.LoadedAssembly a in AssemblyLoader.loadedAssemblies) if (a.assembly.GetName().Name.Equals("Scatterer", StringComparison.OrdinalIgnoreCase)) scat = 1; } return scat == 1; } }
        class Dome { public AtmosphereFromGround a; public CelestialBody cb; public float k; public bool tuned; }
        static readonly List<Dome> domes = new List<Dome>();

        public static void Clear() { foreach (Dome d in domes) { if (d.a != null) { if (d.cb != null && d.cb.afg == d.a) d.cb.afg = null; UnityEngine.Object.Destroy(d.a.gameObject); } } domes.Clear(); }
        // PlanetShine (where it is installed) lights craft from below with the colour of the planet. It knows bodies by name from a file and
        // took a middle grey for ours: they get their own, as seen from space.
        static void Shine(List<KCVisuals.Entry> list)
        {
            try
            {
                Type tc = KCMods.Find("PlanetShine.Config"), ti = KCMods.Find("PlanetShine.Utils.CelestialBodyInfo"); if (tc == null || ti == null) return;
                object cfg = tc.GetProperty("Instance").GetValue(null, null); var d = tc.GetField("celestialBodyInfos").GetValue(cfg) as System.Collections.IDictionary; if (d == null) return;
                foreach (KCVisuals.Entry e in list)
                {
                    KCPlanets.Body b = e.b; if (e.cb == null) continue; bool giant = b.type == 2 || b.type == 4; Color c = Color.Lerp(b.c1, b.c2, giant ? 0.5f : 0.4f);
                    if (e.sea) c = Color.Lerp(c, new Color(0.05f, 0.12f, 0.22f), Mathf.Clamp01(b.water)); if (e.hasAir && !giant) { bool thick = b.type == 3 || b.teq > 400; c = Color.Lerp(c, thick ? KCVisuals.ThickTint(b.c1) : b.cloudTint, thick ? 0.85f : Mathf.Clamp01(0.45f * b.cloudCover)); c = Color.Lerp(c, b.ca, 0.15f); }
                    c.a = 1f; d[e.cb] = Activator.CreateInstance(ti, c, 1f, e.hasAir ? 0.25f : 0f, 0.3f, false);
                }
                if (KCProxies.Star != null) d[KCProxies.Star] = Activator.CreateInstance(ti, KCProxies.Bound != null ? KCSuns.LightColor(KCProxies.Bound.teff) : Color.white, 6f, 0f, 1f, true);
            }
            catch (Exception x) { Debug.LogWarning("[KerbalCosmos.Visuals] planetshine: " + (x.InnerException ?? x).Message); }
        }
        public static void Set(List<KCVisuals.Entry> list)
        {
            making.Clear(); Shine(list); KCEclipses.Set(list); Clear(); if (Scatterer) return; AtmosphereFromGround src = null; CelestialBody home = FlightGlobals.GetHomeBody();
            if (home != null && home.afg != null) src = home.afg; else if (FlightGlobals.Bodies != null) foreach (CelestialBody b in FlightGlobals.Bodies) if (b != null && b.afg != null) { src = b.afg; break; }
            Sun star = KCSuns.Of(KCProxies.Star); if (src == null || star == null) return;
            // one a frame (Tick), the one the craft is under first: all of them at once held up the picture
            Vessel v = FlightGlobals.ActiveVessel; foreach (KCVisuals.Entry e in list) if (e.hasAir && e.cb != null && e.cb.scaledBody != null && e.b.type != 2 && e.b.type != 4) { if (v != null && v.mainBody == e.cb) making.Add(e); else making.Insert(0, e); }
            from = src; at = star;
        }
        static readonly List<KCVisuals.Entry> making = new List<KCVisuals.Entry>(); static AtmosphereFromGround from; static Sun at;
        static void MakeOne()
        {
                KCVisuals.Entry e = making[making.Count - 1]; making.RemoveAt(making.Count - 1); AtmosphereFromGround src = from; Sun star = at; if (src == null || star == null || e.cb == null || e.cb.scaledBody == null) return;
                try
                {
                    GameObject g = UnityEngine.Object.Instantiate(src.gameObject); g.name = "KCSkyDome"; g.layer = src.gameObject.layer; g.transform.SetParent(e.cb.scaledBody.transform, false); g.transform.localPosition = Vector3.zero; g.transform.localRotation = Quaternion.identity;
                    float mine = Ext(e.cb.scaledBody), theirs = Ext(g); AtmosphereFromGround a = g.GetComponent<AtmosphereFromGround>(); Color c = e.b.ca; float m = Mathf.Max(0.05f, Mathf.Max(c.r, Mathf.Max(c.g, c.b)));
                    a.planet = e.cb; a.sunLight = star.gameObject; a.mainCamera = src.mainCamera; a.doScale = true; a.scaleToApply = 1.025f * (mine > 0 && theirs > 0 ? mine / theirs : 1f); a.waveLength = new Color(Wave(c.r / m), Wave(c.g / m), Wave(c.b / m), 0.5f);
                    // (scattering grows with the air's density at the ground; the eye makes up for some of it)
                    double rho = e.air.P0 * e.air.M / Math.Max(30, e.air.T0) / (101.325 * 0.029 / 288); e.cb.afg = a; g.SetActive(true);
                    domes.Add(new Dome { a = a, cb = e.cb, k = Mathf.Clamp(Mathf.Pow((float)rho, 0.6f), 0.12f, 1.6f) });
                }
                catch (Exception x) { Debug.LogWarning("[KerbalCosmos.Visuals] sky dome of " + e.b.name + ": " + x.Message); }
            if (making.Count == 0) Debug.Log("[KerbalCosmos.Visuals] " + domes.Count + " sky domes (scatterer not installed)");
        }
        static float Ext(GameObject g) { MeshFilter f = g.GetComponent<MeshFilter>(); return f != null && f.sharedMesh != null ? f.sharedMesh.bounds.extents.x : 0f; }
        static float Wave(float c) { return Mathf.Pow(16f * Mathf.Clamp(c, 0.12f, 1f), -0.25f); }
        // KSP's component fills in its own numbers when it starts: ours after that
        public static void Tick()
        {
            if (making.Count > 0) MakeOne(); Daylight(); KCEclipses.Tick(); foreach (Dome d in domes)
            {
                if (d.tuned || d.a == null || !(d.a.ESun > 0) || !(d.a.outerRadius > 0)) continue; d.tuned = true; AtmosphereFromGround a = d.a; float s = a.scaleToApply; a.scaleToApply = 1.025f; a.Kr = 0.00125f * d.k; a.Km = 0.00015f * d.k; a.KrESun = a.Kr * a.ESun; a.KmESun = a.Km * a.ESun; a.Kr4PI = a.Kr * 4f * Mathf.PI; a.Km4PI = a.Km * 4f * Mathf.PI;
                try { a.UpdateAtmosphere(true); } catch (Exception) { } a.scaleToApply = s;
            }
        }
        // ---- the light of the sky on everything that stands under it. KSP knows one colour for each planet, day and night alike: a dark noon
        // under thick air, a lit ground at midnight. Here it follows the star: what the air takes out of its light comes from all sides.
        /// <summary>How far the sky over the craft is closed (0: open or broken cloud, 1: no sunbeam gets down): nothing throws a sharp shadow then.</summary>
        public static float Closed { get { if (litCb == null) return 0; float t = Mathf.Clamp01((underNow - 0.7f) / 0.28f); return t * t * (3 - 2 * t); } }
        static CelestialBody litCb; static KCSkies.Look lit; static Color litC; static float under, underNow, underNext;
        static Color Glow(KCSkies.Look l, Color c, double alt, double sin)
        {
            double s = Math.Max(0, sin), k = 0.45 * (1 - KCSkies.Through(l, alt, s)) * Math.Pow(s, 0.5), u = Math.Max(0, Math.Min(1, (sin + 0.2) / 0.25)); k += 0.035 * u * u * (3 - 2 * u); const float NIGHT = 0.034f;
            return new Color(NIGHT * 0.95f + c.r * (float)k, NIGHT + c.g * (float)k, NIGHT * 1.1f + c.b * (float)k, 1f);
        }
        static Color Hue(KCPlanets.Body b) { Color c = b.ca, s = KCProxies.Bound != null ? KCSuns.LightColor(KCProxies.Bound.teff) : Color.white; float m = Mathf.Max(0.05f, Mathf.Max(c.r, Mathf.Max(c.g, c.b))); return Color.Lerp(Color.white, new Color(c.r / m, c.g / m, c.b / m), 0.45f) * s; }
        // The light of a closed deck on the ground, from right above and without shadows. (With the Deferred mod KSP's ambient light reaches nothing but some old
        // materials: under a bright grey sky the ground and the craft were next to black.)
        static Light deck; static bool dfr, dfrAsked;
        static void Deck(float k, Color c, Vector3 up)
        {
            if (k < 0.01f) { if (deck != null && deck.enabled) deck.enabled = false; return; } if (!dfrAsked) { dfrAsked = true; dfr = HarmonyLib.AccessTools.TypeByName("Deferred.Deferred") != null; }
            if (deck == null) { deck = new GameObject("KC light of the clouds").AddComponent<Light>(); deck.type = LightType.Directional; deck.shadows = LightShadows.None; } Light like = KCSuns.LocalLight(KCProxies.Star); if (like != null) { deck.cullingMask = like.cullingMask; deck.renderMode = like.renderMode; }
            deck.enabled = true; deck.color = Color.Lerp(Color.white, c, 0.6f); deck.intensity = (dfr ? 0.42f : 0.18f) * k; deck.transform.rotation = Quaternion.LookRotation(-up, Mathf.Abs(up.y) < 0.9f ? Vector3.up : Vector3.right);
        }
        static void Daylight()
        {
            Vessel v = FlightGlobals.ActiveVessel; if (v == null && HighLogic.LoadedSceneIsFlight) return; CelestialBody cb = v != null ? v.mainBody : null; KCAtmo.Info a; if (cb == null || !cb.atmosphere || !KCAtmo.Last.TryGetValue(cb, out a)) { litCb = null; Deck(0, Color.white, Vector3.up); return; }
            if (litCb != cb) { if (!KCSkies.LookOf(cb, out lit)) return; litCb = cb; litC = Hue(KCProxies.BodyOf(cb)); }
            if (v.altitude > cb.atmosphereDepth) { underNow = 0; Deck(0, Color.white, Vector3.up); return; } Vector3d p = v.GetWorldPos3D(); double sin = Vector3d.Dot(KCSuns.DirToStar(cb, p), (p - cb.position).normalized); Color c = Glow(lit, litC, Math.Max(0, v.altitude), sin);
            // Under a closed deck no sunbeam gets down, but the whole deck shines: the cloud mod takes the star's light away and gives none back, and the land
            // under a pale grey sky was black.
            if (KCVisuals.CloudCover != null && Time.unscaledTime > underNext) { underNext = Time.unscaledTime + 0.25f; try { under = KCVisuals.CloudCover(cb, p); } catch (Exception) { under = 0; } under = Mathf.Max(under, KCVisuals.Under(cb, v.altitude)); }
            underNow = Mathf.MoveTowards(underNow, KCVisuals.CloudCover != null ? under : 0, Time.unscaledDeltaTime * 0.5f); if (underNow > 0 && sin > 0) { float k = 0.34f * underNow * (float)Math.Sqrt(sin); c.r += k * (0.5f + 0.5f * litC.r); c.g += k * (0.5f + 0.5f * litC.g); c.b += k * (0.5f + 0.5f * litC.b); }
            Deck(sin > 0 ? Closed * (float)(Math.Sqrt(sin) * Seen(p, cb)) : 0, litC, (Vector3)(p - cb.position).normalized);
            float sh = (float)Seen(p, cb); cb.atmosphericAmbientColor = sh < 1 ? Color.Lerp(new Color(0.033f, 0.034f, 0.038f, 1f), c, sh) : c;
        }
        /// <summary>How much of the star's disc is not covered by a moon or planet (0..1), seen from a place (world). 'but': the body one is at (its own night is KSP's).</summary>
        public static double Seen(Vector3d p, CelestialBody but)
        {
            CelestialBody star = KCProxies.Star; if (star == null || KCProxies.Bound == null) return 1; Vector3d s = star.position - p; double ds = s.magnitude, seen = 1; if (!(ds > star.Radius)) return 1; double a = Math.Asin(star.Radius / ds); s /= ds;
            foreach (KeyValuePair<KCPlanets.Body, CelestialBody> kv in KCProxies.BoundBodies)
            {
                CelestialBody cb = kv.Value; if (cb == null || cb == but) continue; Vector3d r = cb.position - p; double d = r.magnitude; if (d > ds || d <= cb.Radius) continue; double cs = Vector3d.Dot(r, s) / d; if (cs <= 0) continue;
                double q = Math.Asin(cb.Radius / d), th = Math.Asin(Math.Min(1, Vector3d.Cross(r / d, s).magnitude)); if (th >= a + q) continue; double most = Math.Min(1, q * q / (a * a)), u = Math.Max(0, Math.Min(1, (a + q - th) / (2 * Math.Min(a, q)))); seen *= 1 - most * u * u * (3 - 2 * u);
            }
            return seen;
        }
        /// <summary>The planet changed: work its light out again.</summary>
        public static void Forget() { litCb = null; }
        /// <summary>Light from the sky on everything on the ground at noon.</summary>
        public static Color Ambient(KCPlanets.Body b, KCAtmo.Info a, bool sea) { return Glow(KCSkies.LookOf(b, a, sea), Hue(b), 0, 0.7); }
    }

    /// <summary>The star's light on craft, kerbals and ground, after Kopernicus has set it for this frame: a moon or a planet can cover the
    /// star, and low over the horizon the air dims and reddens it. (Where Scatterer draws the air it does both itself.)</summary>
    [KSPAddon(KSPAddon.Startup.Flight, false)]
    [DefaultExecutionOrder(20000)]
    public class KCStarlight : MonoBehaviour
    {
        Light sun, iva; Sun of; float next;
        void LateUpdate()
        {
            try
            {
                Vessel v = FlightGlobals.ActiveVessel; CelestialBody cb = v != null ? v.mainBody : null; if (cb == null || KCProxies.Star == null || KCProxies.Bound == null || !KCCam.IsProxy(cb) || cb == KCProxies.Star) return;
                bool draws = KCAir.Scatterer && KCVisuals.Skies.Contains(cb); if (draws) return;
                if (of == null || Time.unscaledTime > next) { next = Time.unscaledTime + 2f; of = KCSuns.Of(KCProxies.Star); if (of == null) return; sun = of.GetComponent<Light>(); IVASun i = of.GetComponentInChildren<IVASun>(); iva = i != null ? i.GetComponent<Light>() : null; }
                Vector3d p = v.GetWorldPos3D(); float seen = (float)KCAir.Seen(p, cb); Color c = KCAir.Scatterer || !cb.atmosphere ? Color.white : KCSkies.Filter(p, (KCProxies.Star.position - p).normalized); c = new Color(c.r * seen, c.g * seen, c.b * seen, 1f); if (c.r > 0.999f && c.g > 0.999f && c.b > 0.999f) return;
                if (sun != null) sun.color *= c; if (iva != null) iva.color *= c;
            }
            catch (Exception) { }
        }
    }

    /// <summary>A planet's shadow on its moons, a moon's on another. Where Scatterer draws the air of a body it draws the eclipses on it too (KCSkies names
    /// who can stand before the star); the bodies without air get the cloud mod's own eclipse shadows, as RSSVE gives them to the real Moon.</summary>
    public static class KCEclipses
    {
        static readonly List<object> made = new List<object>(); static List<KCVisuals.Entry> pending; static string shown = ""; static int tries;
        public static void Set(List<KCVisuals.Entry> list) { pending = list; tries = 0; }
        public static void Tick()
        {
            if (pending == null || !HighLogic.LoadedSceneIsFlight || FlightCamera.fetch == null || FlightCamera.fetch.mainCamera == null || Sun.Instance == null || pending.Count > 0 && Sun.Instance.sun != KCProxies.Star) return;
            List<KCVisuals.Entry> list = pending; pending = null; Type t = KCMods.Find("CelestialShadows.ShadowObject"); if (t == null) return;
            try
            {
                var want = new List<KeyValuePair<CelestialBody, List<string>>>(); var sb = new System.Text.StringBuilder(KCProxies.Bound != null ? KCProxies.Bound.starName : "");
                foreach (KCVisuals.Entry e in list) { if (e.cb == null || KCVisuals.Skies.Contains(e.cb)) continue; List<string> c = KCSkies.Casters(e, list); if (c.Count == 0) continue; want.Add(new KeyValuePair<CelestialBody, List<string>>(e.cb, c)); sb.Append(e.cb.bodyName).Append(':').Append(string.Join(",", c.ToArray())).Append(';'); }
                if (sb.ToString() == shown) return; shown = sb.ToString(); System.Reflection.MethodInfo off = HarmonyLib.AccessTools.Method(t, "Remove"), on = HarmonyLib.AccessTools.Method(t, "Apply");
                foreach (object o in made) try { off.Invoke(o, null); } catch (Exception) { } made.Clear();
                foreach (KeyValuePair<CelestialBody, List<string>> w in want)
                {
                    object o = Activator.CreateInstance(t); HarmonyLib.AccessTools.Field(t, "body").SetValue(o, w.Key.bodyName); HarmonyLib.AccessTools.Field(t, "caster").SetValue(o, w.Value); HarmonyLib.AccessTools.Field(t, "hasSurface").SetValue(o, true); on.Invoke(o, null); made.Add(o);
                }
                if (made.Count > 0) Debug.Log("[KerbalCosmos.Visuals] eclipse shadows on " + made.Count + " bodies without air");
            }
            catch (Exception e) { shown = ""; if (++tries < 3) pending = list; else Debug.LogWarning("[KerbalCosmos.Visuals] eclipse shadows: " + (e.InnerException ?? e).Message); }
        }
    }
}
