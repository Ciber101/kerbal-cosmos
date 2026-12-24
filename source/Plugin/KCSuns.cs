// KerbalCosmos: every star lights its own system and nothing else.
// Kopernicus gives each star a directional light of constant brightness, however far away it is, and leaves Sun.Instance
// (which clouds, eclipse shadows, the terrain's light direction and KSP itself use as "the Sun") on the home Sun for ever.
// With a second star parsecs away that meant: both stars lit every planet (bright night sides, two terminators) and the
// clouds of a procedural planet were lit and shadowed from the home Sun's direction. Here:
//  * each star's light fades to nothing between ~7,000 and ~27,000 AU x sqrt(luminosity),
//  * the bound star's light has the colour of its temperature,
//  * Sun.Instance follows the star the craft is at (and goes back home before every scene change),
//  * the cloud mod's cached lights are pointed at each planet's own star (KerbalCosmos.Clouds, through CloudLights).
using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace KerbalCosmos
{
    public static class KCSuns
    {
        const double AU = 1.495978707e11, NEAR = 1.0e15, GONE = 4.0e15;                  // m, for a star like the Sun
        const BindingFlags ALL = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
        /// <summary>Strength of a star's light on KSP's globes (KC_Proxies.cfg, scaledSunlightIntensity).</summary>
        public const float SCALED_LIGHT = 0.9f;
        static Type tStar; static bool tried; static FieldInfo fShifter, fCurrent, fScaled;
        static readonly Dictionary<string, Keyframe[]> baseCurves = new Dictionary<string, Keyframe[]>();
        static readonly Dictionary<CelestialBody, double> baseLum = new Dictionary<CelestialBody, double>();
        static readonly Dictionary<CelestialBody, Sun> suns = new Dictionary<CelestialBody, Sun>();
        static Sun home; static bool homeDone;

        static bool Types()
        {
            if (tried) return tStar != null;
            tried = true;
            tStar = Type.GetType("Kopernicus.Components.KopernicusStar, Kopernicus");
            if (tStar == null) { Debug.LogWarning("[KerbalCosmos.Suns] Kopernicus' star component not found: the home Sun lights everything"); return false; }
            fShifter = tStar.GetField("shifter", ALL); fCurrent = tStar.GetField("Current", ALL);
            fScaled = typeof(Sun).GetField("scaledSunLight", ALL);
            return true;
        }

        /// <summary>The Sun component (Kopernicus' star) of a star body, or null.</summary>
        public static Sun Of(CelestialBody star)
        {
            if (star == null) return null;
            Sun s; if (suns.TryGetValue(star, out s) && s != null) return s;
            foreach (Sun x in Resources.FindObjectsOfTypeAll<Sun>())
                if (x != null && x.sun == star && x.gameObject.scene.IsValid()) { suns[star] = x; return x; }
            return null;
        }
        /// <summary>The star a body belongs to: the proxy star for the procedural system's bodies, else the home Sun.</summary>
        public static CelestialBody StarBodyOf(CelestialBody cb)
        {
            if (cb != null && KCProxies.Star != null && KCCam.IsProxy(cb)) return KCProxies.Star;
            return Planetarium.fetch != null ? Planetarium.fetch.Sun : null;
        }
        public static Light LocalLight(CelestialBody star) { Sun s = Of(star); return s != null ? s.GetComponent<Light>() : null; }
        public static Light ScaledLight(CelestialBody star)
        {
            Sun s = Of(star); if (s == null || !Types() || fScaled == null) return null;
            return fScaled.GetValue(s) as Light;
        }

        /// <summary>World direction from a point to its star (unit).</summary>
        public static Vector3d DirToStar(CelestialBody body, Vector3d world)
        {
            CelestialBody st = StarBodyOf(body); if (st == null) return Vector3d.up;
            return (st.position - world).normalized;
        }

        // ---------------------------------------------------------------- light by distance
        /// <summary>A star's light: luminosity L (Suns; 0 = none) and temperature (0 = leave the colour).</summary>
        public static void SetLight(CelestialBody star, double L, double teff) { SetLight(star, L, teff, 1f); }
        /// <param name="dim">how much of it shines (the ghost between the stars is only as bright as the nearest star makes it)</param>
        public static void SetLight(CelestialBody star, double L, double teff, float dim)
        {
            try
            {
                if (!Types() || star == null) return;
                Sun s = Of(star); if (s == null) { Debug.Log("[KerbalCosmos.Suns] no star component on " + star.bodyName); return; }
                object sh = fShifter != null ? fShifter.GetValue(s) : null; if (sh == null) return;
                Type tS = sh.GetType(); double f = Math.Sqrt(Math.Max(L, 1e-6)), reach = Math.Max(1.0, f); float vk = L <= 0 ? 0f : dim;
                foreach (string n in new[] { "intensityCurve", "scaledIntensityCurve", "ivaIntensityCurve" })
                {
                    FieldInfo fi = tS.GetField(n, ALL); var fc = fi != null ? fi.GetValue(sh) as FloatCurve : null; if (fc == null) continue;
                    Keyframe[] k0; string key = star.bodyName + "/" + n;
                    if (!baseCurves.TryGetValue(key, out k0)) { k0 = fc.Curve.keys; baseCurves[key] = k0; }
                    double unit = n == "scaledIntensityCurve" ? 1.0 / ScaledSpace.ScaleFactor : 1.0;        // scaled units or metres
                    float r1 = (float)(NEAR * reach * unit), r2 = (float)(GONE * reach * unit);
                    var bc = new AnimationCurve(k0); float vEdge = k0.Length > 0 ? bc.Evaluate((float)(r1 / f)) : 0.9f;
                    var ks = new List<Keyframe>();
                    for (int i = 0; i < k0.Length; i++)
                    {
                        float t = (float)(k0[i].time * f); if (t >= r1 * 0.999f) break;
                        ks.Add(new Keyframe(t, k0[i].value * vk, (float)(k0[i].inTangent / f) * vk, (float)(k0[i].outTangent / f) * vk));
                    }
                    if (ks.Count == 0) ks.Add(new Keyframe(0f, vEdge * vk, 0f, 0f));
                    ks.Add(new Keyframe(r1, vEdge * vk, 0f, 0f)); ks.Add(new Keyframe(r2, 0f, 0f, 0f));
                    fc.Curve.keys = ks.ToArray();
                }
                FieldInfo lum = tS.GetField("solarLuminosity", ALL);
                if (lum != null) { double b0; if (!baseLum.TryGetValue(star, out b0)) { b0 = (double)lum.GetValue(sh); baseLum[star] = b0; } lum.SetValue(sh, b0 * L); if (HighLogic.LoadedSceneIsFlight && FlightIntegrator.sunBody == star) Warmth(star); }
                FieldInfo au = tS.GetField("au", ALL); if (au != null) au.SetValue(sh, AU * f);
                if (teff > 0)
                {
                    Color c = LightColor(teff);
                    foreach (string n in new[] { "sunlightColor", "scaledSunlightColor", "ivaSunColor" }) { FieldInfo fi = tS.GetField(n, ALL); if (fi != null) fi.SetValue(sh, c); }
                }
            }
            catch (Exception e) { Debug.LogWarning("[KerbalCosmos.Suns] light of " + (star != null ? star.bodyName : "?") + ": " + e.Message); }
        }
        /// <summary>Sunlight colour of a star: its black-body colour, half way to white (eyes and cameras adapt to it).</summary>
        public static Color LightColor(double teff)
        {
            Color c = (Color)KCPhotometry.StarColor((float)teff); float m = Mathf.Max(c.r, Mathf.Max(c.g, c.b)); if (m <= 0) return Color.white;
            c = new Color(c.r / m, c.g / m, c.b / m, 1f);
            c = Color.Lerp(c, Color.white, 0.5f); c.a = 1f; return c;
        }

        // ---------------------------------------------------------------- "the Sun" follows the craft's star
        static CelestialBody lastStar; static bool hooked; static float nextRefresh;
        static void OnScene(GameScenes s) { GoHome(); }
        class Hook { public void Scene(GameScenes s) { OnScene(s); } }                       // KSP's events need a target object
        static readonly Hook hook = new Hook();
        static void GoHome()
        {
            if (home != null && Sun.Instance != home) Sun.Instance = home;
            lastStar = null; if (other != null) other.enabled = false; if (otherFar != null) otherFar.enabled = false;
        }

        /// <summary>Every frame in flight and the tracking station (KCProxiesFlight / KCProxiesTracking).</summary>
        public static void Tick()
        {
            if (Planetarium.fetch == null || Planetarium.fetch.Sun == null || !Types()) return;
            if (!hooked) { hooked = true; GameEvents.onGameSceneLoadRequested.Add(hook.Scene); }
            if (home == null) home = Of(Planetarium.fetch.Sun);
            if (home == null) return;
            if (!homeDone) { homeDone = true; SetLight(Planetarium.fetch.Sun, 1.0, 0); Debug.Log("[KerbalCosmos.Suns] the home Sun's light ends at " + (GONE / AU).ToString("0") + " AU"); }
            CelestialBody at = Planetarium.fetch.Sun;
            if (KCProxies.Star != null && (KCProxies.Bound != null || KCProxies.CruiseOn))
            {
                Vessel v = FlightGlobals.ActiveVessel;
                if (HighLogic.LoadedSceneIsFlight && v != null && v.mainBody != null && KCCam.IsProxy(v.mainBody)) at = KCProxies.Star;
                else if (!HighLogic.LoadedSceneIsFlight && fCurrent != null) { Sun cur = fCurrent.GetValue(null) as Sun; if (cur != null && cur.sun == KCProxies.Star) at = KCProxies.Star; }
            }
            Sun want = Of(at) ?? home;
            if (Sun.Instance != want) Sun.Instance = want;
            if (HighLogic.LoadedSceneIsFlight && FlightIntegrator.sunBody != at) FlightIntegrator.sunBody = at;      // the star that warms craft and air: it stayed the home Sun (no heat, noon at the wrong hour)
            bool changed = at != lastStar;
            if (changed) { Warmth(at); lastStar = at; Debug.Log("[KerbalCosmos.Suns] daylight from " + at.bodyDisplayName.Replace("^N", "") + " (" + at.bodyName + ")"); }
            Second(at);
            if (changed || Time.unscaledTime > nextRefresh) { nextRefresh = Time.unscaledTime + 0.5f; Refresh(); }
        }

        // KSP heats craft with one number for the star it is at. Kopernicus keeps it up to date only in a game that has been to the
        // space center; else it stayed that of the first star, and between the stars, with the light so near, the craft burnt up
        static void Warmth(CelestialBody star)
        {
            try { Sun s = Of(star); object sh = s != null && fShifter != null ? fShifter.GetValue(s) : null; if (sh == null) return; MethodInfo m = sh.GetType().GetMethod("ApplyPhysics", Type.EmptyTypes); if (m != null) m.Invoke(sh, null); } catch (Exception e) { Debug.LogWarning("[KerbalCosmos.Suns] heat of " + star.bodyName + ": " + e.Message); }
        }

        // ---- the other sun of a pair: a second, mostly faint light in the sky of a planet there, on craft, ground and globes. As strong as it is
        // against the planet's own star, for an eye that has got used to the dark (Alpha Centauri B gives A's planets a night like late dusk).
        static Light other, otherFar; static long otherOf = -1; static int otherNode = -1;
        static void Second(CelestialBody at)
        {
            KCPlanets.Sys s = KCProxies.Bound; bool there = s != null && at == KCProxies.Star && (s.key >> 56) == 2 && !KCProxies.CruiseOn; int me = there ? (int)(s.key & 0x7FFFFFFF) : -1; if (there && me >= KCMulti.Count) there = false;
            if (!there) { if (other != null && other.enabled) { other.enabled = false; if (otherFar != null) otherFar.enabled = false; } otherOf = -1; return; }
            if (otherOf != s.key)
            {
                otherOf = s.key; otherNode = -1; double best = 0; System.Collections.Generic.List<int> l = KCMulti.Stars(KCMulti.System(me)); if (l != null) foreach (int n in l) { if (n == me) continue; double f = Lum(n) / Math.Max(1e-20, (Off(n) - Off(me)).sqrMagnitude); if (f > best) { best = f; otherNode = n; } }
                if (otherNode >= 0) Debug.Log("[KerbalCosmos.Suns] a second sun: " + KCMulti.Name(otherNode));
            }
            Light own = LocalLight(at), ownFar = ScaledLight(at); if (otherNode < 0 || own == null) return;
            if (other == null) { other = Make("KC second sun"); otherFar = Make("KC second sun (scaled)"); }
            CelestialBody b = HighLogic.LoadedSceneIsFlight && FlightGlobals.ActiveVessel != null ? FlightGlobals.ActiveVessel.mainBody : null; Vector3d from = (Off(otherNode) - Off(me)) * KCCatalog.PC, here = b != null && KCCam.IsProxy(b) && KCProxies.Star != null ? KCCam.EqFromRelDir(b.position - KCProxies.Star.position) : Vector3d.zero, d = here - from;
            double ratio = Lum(otherNode) / Math.Max(1.0, d.sqrMagnitude) / (Math.Max(1e-7, s.L) / Math.Max(1e18, here.sqrMagnitude)); float k = (float)Math.Min(1, Math.Pow(ratio, 0.45)); bool on = k > 0.008f; Color c = LightColor(KCMulti.Teff(otherNode)); Quaternion q = Quaternion.LookRotation((Vector3)KCCam.RelDirFromEq(d.normalized));
            Give(other, own, k, c, q, on); if (ownFar != null) Give(otherFar, ownFar, k, c, q, on);
        }
        static double Lum(int node) { return KCMulti.Kind(node) >= 4 ? 0 : KCStars.Lum(KCMulti.AbsMag(node)) * KCPlanets.AllLight(KCMulti.Teff(node)); }
        static Vector3d Off(int node) { double x, y, z; KCMulti.Pos(node, out x, out y, out z); return new Vector3d(x, y, z); }
        static Light Make(string name) { var g = new GameObject(name); UnityEngine.Object.DontDestroyOnLoad(g); Light l = g.AddComponent<Light>(); l.type = LightType.Directional; l.shadows = LightShadows.None; return l; }
        static void Give(Light l, Light like, float k, Color c, Quaternion q, bool on) { l.enabled = on; if (!on) return; l.cullingMask = like.cullingMask; l.renderMode = like.renderMode; l.intensity = 0.9f * k; l.color = c; l.shadows = k > 0.15f ? like.shadows : LightShadows.None; l.shadowStrength = like.shadowStrength; l.transform.rotation = q; }

        // the cloud plugin sets this when the cloud mod is installed (no reference to it from here)
        /// <summary>Points the cloud mod's cached lights at each planet's own star.</summary>
        public static Action CloudLights;
        static int cloudErr;
        public static void Refresh()
        {
            if (CloudLights != null) try { CloudLights(); } catch (Exception e) { if (cloudErr++ < 3) Debug.LogWarning("[KerbalCosmos.Suns] cloud lights: " + e.Message); }
        }
    }
}
