// KerbalCosmos: from a planet's globe to its ground and back without a seam.
// From far off KSP draws a planet as a globe, from lower down as real ground. Things that showed where one took over:
//  * the flight camera sees 750 km far, the horizon lies farther from most heights: the ground ended at a plane that turned with the view, and
//    the globe stood behind it in other colours, an edge that moved about the planet with the camera. While the ground of one of our planets is
//    there the camera sees as far as its horizon.
//  * the ground is built from six huge flat pieces to fine ones, and that was on show for some seconds after every switch and every load up
//    there. The globe stays until the ground is as fine as it is going to be.
//  * meanwhile the other mods took the ground for there already: Scatterer had no haze over the globe, the orbit clouds were drawn as from close by.
//    Now they change over in the very frame in which the ground takes the globe's place.
//  * ours took over at a tenth of the radius on every world, as RSS has it for the airless Moon. Its Earth and Venus change at 0.022 R (140 km), below
//    the air's haze and the clouds that have become solid by then, its Mars at 0.037 R. So do ours now: from orbit a living planet is one quiet globe.
using System;
using UnityEngine;

namespace KerbalCosmos
{
    [KSPAddon(KSPAddon.Startup.Flight, false)]
    [DefaultExecutionOrder(29000)]
    public class KCHandover : MonoBehaviour
    {
        /// <summary>Above this height above altitude 0 (m) a body's ground is KSP's globe; below it the real one.</summary>
        public static double Height(CelestialBody b) { double R = b.Radius, p = b.atmosphere ? b.atmospherePressureSeaLevel : 0; return Math.Max(60e3, (p > 10 ? 0.0225 : p > 0.05 ? 0.037 : 0.096) * R); }
        /// <summary>Below this height the globe is no longer kept behind the ground (it only shows through where something is missing).</summary>
        public static double GlobeOff(double R) { return Math.Max(4e3, Math.Min(20e3, 0.01 * R)); }

        Camera cam; float was; PQS held, last; PQSMod_CelestialBodyTransform fade; float since; int quads, same, frames;
        /// <summary>For tests: the globe stays in the ground's place.</summary>
        public static bool KeepGlobe;
        static KCHandover inst; static bool patched; bool wait;                                              // wait: the globe still stands for the ground
        void Awake()
        {
            inst = this; if (patched) return; patched = true;
            try
            {
                var h = new HarmonyLib.Harmony("KerbalCosmos.Handover"); var pre = new HarmonyLib.HarmonyMethod(typeof(KCHandover), "AsGlobe"); var fin = new HarmonyLib.HarmonyMethod(typeof(KCHandover), "AsWas");
                foreach (string n in new[] { "Scatterer.SkyNode:UpdateNode", "Atmosphere.CloudsPQS:Update" }) { Type t = HarmonyLib.AccessTools.TypeByName(n.Substring(0, n.IndexOf(':'))); var m = t != null ? HarmonyLib.AccessTools.DeclaredMethod(t, n.Substring(n.IndexOf(':') + 1)) : null; if (m != null) h.Patch(m, prefix: pre, finalizer: fin); }
                // Scatterer's sky seen from the ground began a frame after its sky seen from space had ended: one picture without a rim of air
                Type tr = HarmonyLib.AccessTools.TypeByName("Scatterer.SkySphereLocalRenderer"), tb = HarmonyLib.AccessTools.TypeByName("Scatterer.SkySphereLocalCommandBuffer"); var draw = tr != null ? HarmonyLib.AccessTools.DeclaredMethod(tr, "RenderLocalSkyForFrame", new[] { typeof(Camera) }) : null; skyOf = tb; skyOn = tb != null ? HarmonyLib.AccessTools.DeclaredMethod(tb, "EnableForFrame") : null; skyFor = tb != null ? HarmonyLib.AccessTools.Field(tb, "isEnabled") : null;
                if (draw != null && skyOn != null && skyFor != null) h.Patch(draw, prefix: new HarmonyLib.HarmonyMethod(typeof(KCHandover), "SkyBefore"), postfix: new HarmonyLib.HarmonyMethod(typeof(KCHandover), "SkyAfter"));
            }
            catch (Exception e) { Debug.LogWarning("[KerbalCosmos.Handover] other mods: " + e.Message); }
        }
        static Type skyOf; static System.Reflection.MethodInfo skyOn; static System.Reflection.FieldInfo skyFor; static readonly System.Collections.Generic.List<Component> skies = new System.Collections.Generic.List<Component>(); static int skyCount;
        static void SkyBefore(Camera __0) { __0.GetComponents(skyOf, skies); skyCount = skies.Count; }
        static void SkyAfter(Camera __0)
        {
            __0.GetComponents(skyOf, skies); if (skies.Count <= skyCount) return; try { Component c = skies[skies.Count - 1]; if (!(bool)skyFor.GetValue(c)) skyOn.Invoke(c, null); } catch (Exception e) { if (!said) { said = true; Debug.LogWarning("[KerbalCosmos.Handover] sky: " + e.Message); } }
        }
        // the ground that is there for KSP but not to be seen yet
        static PQS Unseen()
        {
            if (inst == null || !HighLogic.LoadedSceneIsFlight) return null; Vessel v = FlightGlobals.ActiveVessel; CelestialBody b = v != null ? v.mainBody : null; PQS p = b != null && KCCam.IsProxy(b) ? b.pqsController : null; if (p == null || !p.isActive) return null;
            return ReferenceEquals(p, inst.last) ? inst.wait ? p : null : inst.cam != null && inst.High(b) ? p : null;
        }
        static void AsGlobe(ref PQS __state) { __state = Unseen(); if (__state != null) __state.isActive = false; }
        static Exception AsWas(PQS __state, Exception __exception) { if (__state != null) __state.isActive = true; return __exception; }
        bool High(CelestialBody b) { return ((Vector3d)cam.transform.position - b.position).magnitude - b.Radius > Math.Max(25e3, 0.004 * b.Radius); }
        void OnDestroy() { Far(0); Show(); if (ReferenceEquals(inst, this)) inst = null; }
        void Far(double want)
        {
            if (cam == null) return; float f = want > was ? (float)want : was; if (Mathf.Abs(cam.farClipPlane - f) > 0.02f * f) cam.farClipPlane = f;
        }
        void Show()
        {
            if (held == null) return; try { if (fade != null && fade.planetFade != null) fade.planetFade.valueStart = 0f; foreach (PQ q in held.quads) if (q != null) q.SetMasterVisible(); } catch (Exception) { } held = null; fade = null;
        }
        static int Count(PQ q) { int n = 1; if (q.isSubdivided && q.subNodes != null) for (int i = 0; i < q.subNodes.Length; i++) if (q.subNodes[i] != null) n += Count(q.subNodes[i]); return n; }

        void LateUpdate()
        {
            try
            {
                Vessel v = FlightGlobals.ActiveVessel; CelestialBody b = v != null ? v.mainBody : null; PQS p = b != null && KCCam.IsProxy(b) && !MapView.MapIsEnabled ? b.pqsController : null; if (p != null && !p.isActive) p = null;
                if (cam == null) { cam = FlightCamera.fetch != null ? FlightCamera.fetch.mainCamera : null; if (cam == null) return; foreach (Camera c in FlightCamera.fetch.cameras) if (c != null && c.farClipPlane > cam.farClipPlane) cam = c; was = cam.farClipPlane; }
                if (p == null) { Far(0); Show(); last = null; wait = false; return; }
                double R = b.Radius, h = Math.Max(0, ((Vector3d)cam.transform.position - b.position).magnitude - R), top = Math.Max(0, p.radiusMax - R); Far(h < 0.12 * R + 1e5 ? 1.03 * (Math.Sqrt(h * (2 * R + h)) + Math.Sqrt(top * (2 * R + top))) + 2e4 : 0);
                if (!ReferenceEquals(p, last)) { last = p; Show(); wait = false; if (High(b) || KeepGlobe) { held = p; wait = true; fade = p.GetComponentInChildren<PQSMod_CelestialBodyTransform>(true); since = Time.unscaledTime; quads = same = frames = 0; } }
                if (held == null || held.quads == null) { wait = false; return; }
                if (!wait) { Show(); return; }
                int n = 0; foreach (PQ q in held.quads) if (q != null) n += Count(q); same = n == quads && n > 24 ? same + 1 : 0; quads = n;
                frames++; if (!KeepGlobe) if (same >= 6 || Time.unscaledTime - since > 8f && frames > 240 || Time.unscaledTime - since > 60f || h < 20e3) { wait = false; Show(); return; }                      // (Scatterer looks after this in the same frame: a frame later the globe stood there without a rim of air)
                if (fade != null && fade.planetFade != null) fade.planetFade.valueStart = 1f; foreach (PQ q in held.quads) if (q != null) q.SetMasterInvisible();
            }
            catch (Exception e) { if (!said) { said = true; Debug.LogWarning("[KerbalCosmos.Handover] " + e); } }
        }
        static bool said;
    }
}
