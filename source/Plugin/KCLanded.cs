// KerbalCosmos: two repairs of KSP's flight view for craft that come from another star system.
//  * Back to the pad from there (revert to launch): at home the world does not turn with the ground yet, KSP sees to that some seconds later.
//    Until then the ground ran away under the craft at 400 m/s; launch clamps found no ground at all and the craft was set down a
//    thousand metres up in the air. A craft that stands on something begins with the world that turns along, as from the space centre.
//  * The lines of KSP's own orbits: 48 points are few for a way that leads out of a star system. They get more.
using System;
using HarmonyLib;
using UnityEngine;

namespace KerbalCosmos
{
    [KSPAddon(KSPAddon.Startup.Instantly, true)]
    public class KCLanded : MonoBehaviour
    {
        void Start()
        {
            var h = new Harmony("KerbalCosmos.Landed");
            try { foreach (var m in AccessTools.GetDeclaredMethods(typeof(FlightGlobals))) if (m.Name == "setActiveVessel") h.Patch(m, postfix: new HarmonyMethod(typeof(KCLanded), "Turn")); } catch (Exception e) { Debug.LogWarning("[KerbalCosmos] landed: " + e.Message); }
            try { h.Patch(AccessTools.Method(typeof(PatchedConicRenderer), "Start") ?? AccessTools.Method(typeof(PatchedConicRenderer), "Awake"), prefix: new HarmonyMethod(typeof(KCLanded), "Fine")); } catch (Exception e) { Debug.LogWarning("[KerbalCosmos] orbit lines: " + e.Message); }
        }
        public static void Turn()
        {
            try
            {
                Vessel v = FlightGlobals.ActiveVessel; if (v == null || !HighLogic.LoadedSceneIsFlight || FlightGlobals.ready || !v.packed || !v.LandedOrSplashed && v.situation != Vessel.Situations.PRELAUNCH) return;
                CelestialBody b = v.mainBody; if (b == null || !b.rotates || b.inverseRotation) return; foreach (CelestialBody c in FlightGlobals.Bodies) c.inverseRotation = false; b.inverseRotation = true;
                Debug.Log("[KerbalCosmos] " + v.vesselName + " stands on " + b.name + ": the world turns along from the start");
            }
            catch (Exception e) { Debug.LogWarning("[KerbalCosmos] landed: " + e.Message); }
        }
        public static void Fine(PatchedConicRenderer __instance) { if (__instance.patchSamples < 144) __instance.patchSamples = 144; }
    }
}
