// KerbalCosmos: between the stars KSP's borders between bodies mean nothing, and engines work while the universe clock runs.
//  * KSP looks every step whether a craft has crossed into the reach of another body. Out here there is none: it is not asked.
//  * While the clock runs the craft is on rails, where KSP's engines are dead: nothing that was burnt showed in the orbit round the galaxy. Now
//    they push with the throttle as it is set, for as long as the ship's own time goes on, and use what they use.
using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace KerbalCosmos
{
    [KSPAddon(KSPAddon.Startup.Instantly, true)]
    public class KCThrust : MonoBehaviour
    {
        void Start()
        {
            try { new Harmony("KerbalCosmos.Free").Patch(AccessTools.Method(typeof(OrbitDriver), "CheckDominantBody"), prefix: new HarmonyMethod(typeof(KCThrust), "Border")); }
            catch (Exception e) { Debug.LogWarning("[KerbalCosmos.Cruise] borders: " + e.Message); }
        }
        public static bool Border(OrbitDriver __instance, ref bool __result)
        {
            if (!KCProxies.CruiseOn || __instance == null || __instance.orbit == null || KCProxies.Star == null || __instance.orbit.referenceBody != KCProxies.Star) return true; __result = false; return false;
        }

        static readonly List<ModuleEngines> eng = new List<ModuleEngines>(); static float nextLook, said; static uint of; static int parts;
        /// <summary>What the engines do to a craft on rails in a time (s): the change of its velocity, m/s, world axes. clock: the universe clock runs (KSP's
        /// own warp stops engines by itself, as it does everywhere).</summary>
        public static Vector3d Burn(Vessel v, double dt, bool clock)
        {
            Vector3d dv = Vector3d.zero; FlightCtrlState st = FlightInputHandler.state; if (!clock || v == null || !v.loaded || v != FlightGlobals.ActiveVessel || st == null || !(st.mainThrottle > 0) || !(dt > 0) || dt > 3600 || !v.IsControllable) return dv;
            if (Time.unscaledTime > nextLook || of != v.persistentId || parts != v.parts.Count) { nextLook = Time.unscaledTime + 1; of = v.persistentId; parts = v.parts.Count; eng.Clear(); foreach (Part p in v.parts) if (p != null) foreach (PartModule m in p.Modules) { var e = m as ModuleEngines; if (e != null) eng.Add(e); } }
            double mass = v.totalMass; if (!(mass > 0)) return dv; bool any = false;
            foreach (ModuleEngines e in eng)
            {
                if (e == null || e.part == null || !e.EngineIgnited || e.engineShutdown || !e.isOperational || e.thrustTransforms == null || e.thrustTransforms.Count == 0 || e.atmosphereCurve == null) continue;
                double thr = e.throttleLocked ? 1 : e.independentThrottle ? e.independentThrottlePercentage * 0.01 : st.mainThrottle, F = (e.minThrust + (e.maxThrust - e.minThrust) * thr) * e.thrustPercentage * 0.01, isp = e.atmosphereCurve.Evaluate(0); if (!(F > 0) || !(isp > 0) || !(e.g > 0)) continue;
                double need = F / (isp * e.g) * dt, part = 1;                                              // t
                if (!CheatOptions.InfinitePropellant && e.mixtureDensity > 0) foreach (Propellant p in e.propellants) { double u = need / e.mixtureDensity * p.ratio; if (!(u > 0) || p.ignoreForIsp && p.resourceDef != null && p.resourceDef.density == 0) continue; double got = e.part.RequestResource(p.id, u, p.GetFlowMode()); part = Math.Min(part, got / u); }
                if (!(part > 1e-6)) continue; any = true; Vector3d d = Vector3d.zero; foreach (Transform t in e.thrustTransforms) if (t != null) d -= (Vector3d)t.forward; d /= e.thrustTransforms.Count; dv += d * (F * part * dt / mass);
            }
            if (any && Time.unscaledTime > said) { said = Time.unscaledTime + 60; ScreenMessages.PostScreenMessage("The engines burn on in the ship's own time while the universe clock runs", 5f); } return dv;
        }
    }
}
