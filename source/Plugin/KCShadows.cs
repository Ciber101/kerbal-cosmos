// KerbalCosmos: the shadows of mountains and crater walls out to the horizon, and the craft's own as sharp as KSP makes them.
// (The ground's own shadows: KCGroundShadow.cs.) KSP's shadows end some hundred metres away. At a low sun the ground had shadows inside that reach and none outside: a dark circle
// that moved with the camera. Here the last of the four shadow pictures always reaches past the ground in view and the first is no
// larger than the craft needs, those between shared out evenly. Only ground that can throw a shadow is drawn into them (steeper
// somewhere than the sun is high): by day that is next to nothing, so the long reach costs no frames.
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace KerbalCosmos
{
    [KSPAddon(KSPAddon.Startup.Flight, false)]
    public class KCShadows : MonoBehaviour
    {
        class Tile { public PQ q; public float slope; public int at; public bool on; }
        static readonly Dictionary<PQ, Tile> of = new Dictionary<PQ, Tile>(); static readonly List<Tile> tiles = new List<Tile>(); static int next;
        /// <summary>From KCGroundMod: a piece of ground is built, this steep (rise over run) at its steepest.</summary>
        public static void Built(PQ q, float slope)
        {
            Tile t; if (!of.TryGetValue(q, out t)) { t = new Tile { q = q, at = tiles.Count }; of[q] = t; tiles.Add(t); } t.slope = slope; t.on = q.meshRenderer != null && q.meshRenderer.shadowCastingMode != ShadowCastingMode.Off; Cast(t);
        }
        // Ground that was there before this scene began (KSP keeps it) was never announced: it went on throwing KSP's coarse shadows
        CelestialBody adopted; float adoptAt; int adopts;
        void Adopt(CelestialBody cb, PQS p)
        {
            if (adopted != cb) { adopted = cb; adopts = 0; adoptAt = 0; } if (adopts >= 4 || Time.unscaledTime < adoptAt) return; adopts++; adoptAt = Time.unscaledTime + 4f;
            foreach (PQ q in p.GetComponentsInChildren<PQ>(true))
            {
                if (q == null || q.meshRenderer == null || q.mesh == null || of.ContainsKey(q)) continue; float slope = 0; try { Vector3 up = q.transform.InverseTransformDirection((Vector3)((Vector3d)q.transform.position - cb.position).normalized); Vector3[] n = q.mesh.normals; for (int i = 0; i < n.Length; i += 2) { float c = Vector3.Dot(n[i], up); slope = Mathf.Max(slope, c > 0.02f ? Mathf.Sqrt(Mathf.Max(0, 1 - c * c)) / c : 50f); } } catch (Exception) { slope = 1; }
                Built(q, slope);
            }
        }
        public static void Gone(PQ q)
        {
            Tile t; if (!of.TryGetValue(q, out t)) return; of.Remove(q); int l = tiles.Count - 1; if (t.at != l) { tiles[t.at] = tiles[l]; tiles[t.at].at = t.at; } tiles.RemoveAt(l);
        }
        static bool long_; static Vector3d sun; static Vector3d centre;
        static void Cast(Tile t)
        {
            if (t.q == null || t.q.meshRenderer == null) return; bool want = false;
            if (long_)
            {
                Vector3d n = ((Vector3d)t.q.transform.position - centre).normalized; double s = Vector3d.Dot(n, sun);               // the sun's height over that place
                want = s > -0.07 && t.slope > 0.8 * s / Math.Sqrt(Math.Max(1e-4, 1 - s * s));
            }
            t.on = want; ShadowCastingMode m = want && KCGroundShadow.Broken ? ShadowCastingMode.On : ShadowCastingMode.Off; if (t.q.meshRenderer.shadowCastingMode != m) t.q.meshRenderer.shadowCastingMode = m;
        }

        // ---- KSP's own settings, given back whenever the craft is somewhere else
        bool held; float dist; int cascades; Vector3 split; float look;
        // KSP's sun sets the shares of the four pictures anew every frame, and Kopernicus and Scatterer put their own in just before a camera draws
        // (a component TweakShadowCascades): the shares go into that component, or in at the same moment where there is none
        Vector3 mine; Camera eye; readonly List<KeyValuePair<Component, Vector3>> tweak = new List<KeyValuePair<Component, Vector3>>(); float lookFor; static readonly Dictionary<Type, System.Reflection.FieldInfo> field = new Dictionary<Type, System.Reflection.FieldInfo>();
        static System.Reflection.FieldInfo F(Type t) { System.Reflection.FieldInfo f; if (!field.TryGetValue(t, out f)) field[t] = f = HarmonyLib.AccessTools.Field(t, "tweakedSplit"); return f; }
        void Tweaks()
        {
            if (Time.unscaledTime >= lookFor)
            {
                lookFor = Time.unscaledTime + 3f; foreach (Light l in Light.GetLights(LightType.Directional, 0)) if (l != null && l.shadows != LightShadows.None && !lights.Exists(q => q.Key == l)) lights.Add(new KeyValuePair<Light, float>(l, l.shadowNormalBias)); foreach (Camera c in Camera.allCameras) if (c == eye || c.name.StartsWith("Camera 0")) foreach (MonoBehaviour b in c.GetComponents<MonoBehaviour>())
                { if (b == null || b.GetType().Name != "TweakShadowCascades" || F(b.GetType()) == null || tweak.Exists(q => q.Key == b)) continue; tweak.Add(new KeyValuePair<Component, Vector3>(b, (Vector3)F(b.GetType()).GetValue(b))); }
            }
            foreach (var q in tweak) if (q.Key != null) F(q.Key.GetType()).SetValue(q.Key, mine);
        }
        // far shadows are coarse, and coarse ones speckle lit slopes with their own grain: from high up the light's normal bias goes where KSP itself
        // has it for far cameras (2)
        readonly List<KeyValuePair<Light, float>> lights = new List<KeyValuePair<Light, float>>(); float bias;
        static readonly List<PQ> ground = new List<PQ>(); double sunTan = 0.0047, farNow = 4000, topNow, hNow;
        void Pre(Camera c) { if (held && long_) KCGroundShadow.Before(c, eye, sun, sunTan, soft); if (!held || c != eye) return; if (tweak.Count == 0) QualitySettings.shadowCascade4Split = mine; if (bias > 0) foreach (var q in lights) if (q.Key != null && q.Key.shadowNormalBias < bias) q.Key.shadowNormalBias = bias; }
        // Under a closed deck the light comes from the whole sky. The star's light that the clouds let through still drew the shadow of every stone, twenty
        // times as long as the stone at a low star: the ground was a crawling pattern of dark stripes and bright spots
        float soft = 1; readonly Dictionary<Light, float> strong = new Dictionary<Light, float>();
        void Soften(float s)
        {
            soft = s; foreach (Light l in Light.GetLights(LightType.Directional, 0))
            {
                if (l == null || l.shadows == LightShadows.None) continue; float was; if (!strong.TryGetValue(l, out was)) { if (s > 0.999f) continue; strong[l] = was = l.shadowStrength; }
                float w = was * s; if (Mathf.Abs(l.shadowStrength - w) > 0.004f) l.shadowStrength = w;
            }
            if (s > 0.999f && strong.Count > 0) { foreach (var q in strong) if (q.Key != null) q.Key.shadowStrength = q.Value; strong.Clear(); }
        }
        CelestialBody lastCb; double lastGround;
        void Start() { Camera.onPreCull += Pre; Camera.onPreRender += Pre; }
        void Hold() { if (held) return; held = true; dist = QualitySettings.shadowDistance; cascades = QualitySettings.shadowCascades; split = QualitySettings.shadowCascade4Split; }
        void Release() { long_ = false; if (!held) return; Soften(1); KCGroundShadow.Off(); held = false; foreach (var q in tweak) if (q.Key != null) F(q.Key.GetType()).SetValue(q.Key, q.Value); tweak.Clear(); foreach (var q in lights) if (q.Key != null) q.Key.shadowNormalBias = q.Value; lights.Clear(); lookFor = bias = 0; QualitySettings.shadowDistance = dist; QualitySettings.shadowCascades = cascades; QualitySettings.shadowCascade4Split = split; }
        void OnDestroy() { Release(); Camera.onPreCull -= Pre; Camera.onPreRender -= Pre; of.Clear(); tiles.Clear(); }

        void LateUpdate()
        {
            try
            {
                Vessel v = FlightGlobals.ActiveVessel; CelestialBody cb = v != null ? v.mainBody : held ? lastCb : null; lastCb = cb; if (v != null) lastGround = Math.Max(0, v.terrainAltitude); /* (after a crash there is no craft, and one still looks at the place) */ KCGroundMod m = cb != null ? KCGround.ModOf(cb) : null; Camera c = FlightCamera.fetch != null ? FlightCamera.fetch.mainCamera : null;
                PQS q = cb != null ? cb.pqsController : null; if (m == null || !m.HasTerrain || q == null || !q.isActive || c == null || KCCam.LocalParked || QualitySettings.shadows == ShadowQuality.Disable) { Release(); return; }
                CelestialBody star = KCSuns.StarBodyOf(cb); centre = cb.position; sun = star != null ? (star.position - centre).normalized : Vector3d.up;
                Hold(); long_ = true; Adopt(cb, q); Soften(1 - 0.96f * KCAir.Closed); if (v != null && Time.unscaledTime >= look) { look = Time.unscaledTime + 0.25f; Reach(v, cb, q, c); Tweaks(); }
                for (int k = Math.Min(tiles.Count, 12 + tiles.Count / 40); k > 0; k--) { if (++next >= tiles.Count) next = 0; Cast(tiles[next]); }
                if (star != null) sunTan = Math.Min(0.3, star.Radius / Math.Max(1, (star.position - centre).magnitude)); ground.Clear(); foreach (Tile t in tiles) if (t.on) ground.Add(t.q); hNow = Math.Max(2, cb.GetAltitude(c.transform.position) - lastGround); KCGroundShadow.Tick(cb, sun, c, hNow, farNow, topNow, ground);
            }
            catch (Exception e) { Release(); if (!told) { told = true; Debug.LogWarning("[KerbalCosmos.Shadows] " + e); } }
        }
        static bool told;
        public static string Say() { KCShadows s = FindObjectOfType<KCShadows>(); int on = 0; foreach (Tile t in tiles) if (t.on) on++; return s == null || !s.held ? "KSP's own shadows" : "shadows to " + QualitySettings.shadowDistance.ToString("0") + " m, steps at " + (s.mine * QualitySettings.shadowDistance).ToString("0") + ", through " + s.tweak.Count + " tweakers, ground: " + KCGroundShadow.Say + ", " + on + " of " + tiles.Count + " pieces of ground throw one"; }
        void Reach(Vessel v, CelestialBody cb, PQS q, Camera c)
        {
            Vector3d p = c.transform.position; double alt = cb.GetAltitude(p), h = Math.Max(2, alt - Math.Max(0, v.terrainAltitude)), top = Math.Max(500, q.radiusMax - cb.Radius);
            // to the horizon and the mountains behind it; from high up the ground right below is what counts, far shadows are finer than a point there
            double far = Math.Min(Math.Sqrt(2 * cb.Radius * h + h * h) + 0.5 * Math.Sqrt(2 * cb.Radius * top), Math.Max(45e3, 7 * h)); far = Math.Max(4000, Math.Min(400e3, far)); farNow = far; topNow = top;
            double near = Math.Max(45, Math.Min(700, 1.25 * ((v.CoMD - p).magnitude + v.vesselSize.magnitude * 0.6)));                // the craft
            if (dist > near * 4 && dist < 2000) near = Math.Max(near, Math.Min(dist * split.x, 90));
            double b1, b2; if (h > 6 * near) { b1 = Math.Max(near * 1.5, 0.8 * h); b2 = Math.Max(b1 * 1.3, Math.Sqrt(b1 * 2 * far)); } else { double k = Math.Pow(far / near, 1.0 / 3); b1 = near * k; b2 = b1 * k; }
            // in steps: every change moves the grain of all shadows
            far = Step(ref k0, far); near = Step(ref k1, near); b1 = Step(ref k2, b1); b2 = Math.Min(0.8 * far, Step(ref k3, b2)); b1 = Math.Min(b1, 0.8 * b2); near = Math.Min(near, 0.8 * b1);
            float f = (float)far; var s = new Vector3((float)(near / far), (float)(b1 / far), (float)(b2 / far));
            if (Math.Abs(QualitySettings.shadowDistance - f) > 1f) QualitySettings.shadowDistance = f; if (QualitySettings.shadowCascades != 4) QualitySettings.shadowCascades = 4; mine = s; eye = c; float hi = Mathf.Clamp01((float)(h / 5000)); bias = hi > 0.02f && KCGroundShadow.Broken ? 0.9f + 1.3f * hi : 0f; if (bias == 0) foreach (var l in lights) if (l.Key != null && l.Key.shadowNormalBias > l.Value) l.Key.shadowNormalBias = l.Value;
        }
        double k0, k1, k2, k3; static double Step(ref double k, double x) { double w = Math.Log(x) / Math.Log(1.25); if (Math.Abs(w - k) > 0.7) k = Math.Round(w); return Math.Pow(1.25, k); }
    }
}
