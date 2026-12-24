// KerbalCosmos: radio at other stars.
// KSP's network works there as at home: craft of one system hear each other, planets are in the way. Home is out of reach for every
// antenna. So that probes are more than scrap and science is not lost out there (both can be switched off, KCOptions):
//  * a probe core away from home does what it is told without a signal;
//  * a craft with a warp ring and an antenna has a link home and hands on the signals of others (with a relay antenna).
using System;
using System.Collections.Generic;
using System.Reflection;
using CommNet;
using HarmonyLib;
using UnityEngine;

namespace KerbalCosmos
{
    [KSPAddon(KSPAddon.Startup.Instantly, true)]
    public class KCComms : MonoBehaviour
    {
        static bool done; static readonly FieldInfo fState = AccessTools.Field(typeof(ModuleCommand), "moduleState"), fOcc = AccessTools.Field(typeof(CommNetBody), "occluder"), fBody = AccessTools.Field(typeof(CommNetBody), "body"); static readonly MethodInfo mOcc = AccessTools.Method(typeof(CommNetBody), "CreateOccluder");
        void Awake()
        {
            DontDestroyOnLoad(this); if (done) return; done = true;
            try { new Harmony("KerbalCosmos.Comms").Patch(AccessTools.Method(typeof(ModuleCommand), "UpdateControlSourceState"), postfix: new HarmonyMethod(typeof(KCComms), "ControlPost")); } catch (Exception e) { Debug.LogWarning("[KerbalCosmos.Comms] " + e.Message); }
            GameEvents.CommNet.OnNetworkInitialized.Add(NewNet); GameEvents.onLevelWasLoadedGUIReady.Add(Level);
        }
        void Level(GameScenes s) { if (HighLogic.LoadedSceneHasPlanetarium) { KCWorlds.Hush(); Shadows(); } }
        static bool Away(Vessel v) { return v != null && v.mainBody != null && KCCam.IsProxy(v.mainBody); }

        public static void ControlPost(ModuleCommand __instance, ref VesselControlState __result)
        {
            try
            {
                if (__result != VesselControlState.Probe && __result != VesselControlState.ProbePartial) return; ModuleCommand.ModuleControlState s = __instance.ModuleState;
                if ((s != ModuleCommand.ModuleControlState.NoControlPoint && s != ModuleCommand.ModuleControlState.PartialProbe) || !Away(__instance.vessel)) return; KCOptions o = KCOptions.Now; if (o != null && !o.ownProbes) return;
                __result = VesselControlState.ProbeFull; fState.SetValue(__instance, ModuleCommand.ModuleControlState.Nominal); if (__instance.controlSrcStatusText != "On its own") __instance.controlSrcStatusText = "On its own";
            }
            catch (Exception) { }
        }

        // ---- planets in the way: KSP measures its bodies once a scene. A system that has become real since then casts other shadows
        public static void Shadows()
        {
            if (!CommNetNetwork.Initialized || fOcc == null || mOcc == null) return;
            try
            {
                foreach (CommNetBody c in FindObjectsOfType<CommNetBody>()) { var b = fBody.GetValue(c) as CelestialBody; if (!KCWorlds.Ours(b)) continue; var o = fOcc.GetValue(c) as Occluder; if (o != null) CommNetNetwork.Remove(o); o = mOcc.Invoke(c, null) as Occluder; fOcc.SetValue(c, o); if (o != null && KCProxies.InUse(b)) CommNetNetwork.Add(o); }
            }
            catch (Exception e) { Debug.LogWarning("[KerbalCosmos.Comms] shadows: " + e.Message); }
        }

        // ---- the link home: a place that counts as home for KSP's network, at the craft with the ring
        class Link { public CommNode node; public Transform at; } static readonly Dictionary<Vessel, Link> links = new Dictionary<Vessel, Link>(); float next;
        void NewNet() { links.Clear(); }                                                      // (a new network has none of the old places in it)
        static bool HasRing(Vessel v)
        {
            if (v.loaded) return v.FindPartModuleImplementing<KCWarpDrive>() != null; if (v.protoVessel == null) return false; foreach (ProtoPartSnapshot p in v.protoVessel.protoPartSnapshots) foreach (ProtoPartModuleSnapshot m in p.modules) if (m.moduleName == "KCWarpDrive") return true; return false;
        }
        void Update()
        {
            KCWorlds.Wake();
            if (Time.unscaledTime < next) return; next = Time.unscaledTime + 1.5f; if (!CommNetNetwork.Initialized || FlightGlobals.fetch == null || !HighLogic.LoadedSceneHasPlanetarium) { links.Clear(); return; }
            try
            {
                KCOptions o = KCOptions.Now; bool on = CommNetScenario.CommNetEnabled && (o == null || o.ringLink); List<Vessel> gone = null;
                foreach (KeyValuePair<Vessel, Link> kv in links) if (!on || kv.Key == null || kv.Key.state == Vessel.State.DEAD || !Away(kv.Key) || !HasRing(kv.Key)) (gone = gone ?? new List<Vessel>()).Add(kv.Key);
                if (gone != null) foreach (Vessel v in gone) { CommNetNetwork.Remove(links[v].node); links.Remove(v); } if (!on) return;
                foreach (Vessel v in FlightGlobals.Vessels)
                {
                    if (v == null || links.ContainsKey(v) || !Away(v) || !HasRing(v)) continue; Vessel w = v; var n = new CommNode(v.transform) { isHome = true, isControlSource = true, isControlSourceMultiHop = true }; n.name = "home, through the warp ring of " + v.vesselName; n.displayName = "Home (warp ring)";
                    DoubleCurve c = GameVariables.Instance.GetDSNRangeCurve(); n.antennaRelay.Update(1e4, c, false); n.antennaTransmit.Update(0, c, false); n.scienceCurve = GameVariables.Instance.GetDSNScienceCurve(); n.OnNetworkPreUpdate = () => { if (w != null) n.precisePosition = w.GetWorldPos3D() + Vector3d.up; }; n.precisePosition = v.GetWorldPos3D() + Vector3d.up; CommNetNetwork.Add(n); links[v] = new Link { node = n };
                }
            }
            catch (Exception e) { Debug.LogWarning("[KerbalCosmos.Comms] link home: " + e.Message); }
        }
    }
}
