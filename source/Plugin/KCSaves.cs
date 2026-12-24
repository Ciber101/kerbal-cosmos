// KerbalCosmos: craft in other star systems and the saved game.
// KSP can hold one procedural system at a time (one set of spare bodies). Craft that stay behind in another one wait in the
// saved game ("parked") beside the numbers their system is made of, and come back when it is bound again. The rules here:
//  * Nothing is ever lost. A craft leaves the game only when its node is safe in the list; one that cannot come back stays in it.
//  * A craft that waits goes on along its orbit, also out of a planet's sphere of influence while nobody looked.
//  * Its kerbals stay on duty (KSP calls everybody missing who is in none of its craft, and has them back home after a while).
//  * In the file, craft at other stars stand beside their system and not among KSP's craft. KSP without this mod can then open
//    the game and keeps them in it. Otherwise it stops at the first craft whose planet it does not have, and the next autosave
//    forgets that craft and every one behind it.
using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace KerbalCosmos
{
    public static partial class KCProxies
    {
        const string SCENARIO = "KCProxyScenario";
        static readonly System.Globalization.CultureInfo IC = System.Globalization.CultureInfo.InvariantCulture;

        // ---- craft left behind in other systems: by the number of their star, and what the system is made of
        static readonly Dictionary<long, List<ConfigNode>> parked = new Dictionary<long, List<ConfigNode>>();
        static readonly Dictionary<long, ConfigNode> parkedSys = new Dictionary<long, ConfigNode>();
        static readonly HashSet<Vessel> with_ = new HashSet<Vessel>();                          // craft that come along with the active one: they are not left behind

        /// <summary>A craft out of the game, the way it is at this moment: the node a saved game would hold of it.</summary>
        static ConfigNode TakeOut(Vessel v)
        {
            ConfigNode n = null; string name = v.vesselName;
            try
            {
                if (FlightGlobals.fetch != null && FlightGlobals.fetch.VesselTarget != null && FlightGlobals.fetch.VesselTarget.GetVessel() == v) FlightGlobals.fetch.SetVesselTarget(null);
                if (v.loaded) { if (!v.packed) v.GoOnRails(); v.Unload(); }                    // KSP's own way: all its parts go, none is left floating about
                // (what KSP still has of a craft from when it was last near can be an older orbit around another body: BackupVessel brings it up to date)
                n = new ConfigNode("VESSEL"); v.BackupVessel().Save(n);
            }
            catch (Exception e)
            {
                Debug.LogError("[KerbalCosmos.Proxies] putting away " + name + ": " + e);
                try { n = new ConfigNode("VESSEL"); v.protoVessel.Save(n); } catch (Exception) { return null; }
            }
            try
            {
                if (HighLogic.CurrentGame.flightState != null) HighLogic.CurrentGame.flightState.protoVessels.Remove(v.protoVessel);
                HighLogic.CurrentGame.DestroyVessel(v); UnityEngine.Object.Destroy(v.gameObject);
            }
            catch (Exception e) { Debug.LogError("[KerbalCosmos.Proxies] taking " + name + " out: " + e); }
            return n;
        }

        /// <summary>The craft of the bound system wait from here on: all but the active one, which the caller moves, and those that come along.</summary>
        static int ParkCraft()
        {
            if (Bound == null) return 0; var leave = new List<Vessel>(); int n = 0; long key = Bound.key;
            if (FlightGlobals.Vessels != null) foreach (Vessel v in FlightGlobals.Vessels) if (v != null && v.state != Vessel.State.DEAD && v != FlightGlobals.ActiveVessel && InBound(v) && !with_.Contains(v)) leave.Add(v);
            List<ConfigNode> list; if (!parked.TryGetValue(key, out list)) parked[key] = list = new List<ConfigNode>();
            var sn = new ConfigNode("SYS"); WriteSys(sn, Bound); parkedSys[key] = sn; parkedGen.Remove(key);
            foreach (Vessel v in leave) { ConfigNode vn = TakeOut(v); if (vn != null) { list.Add(vn); n++; } }
            if (list.Count == 0 && !KCLaunchSites.Has(key)) { parked.Remove(key); parkedSys.Remove(key); }      // (a base with a launch site keeps its system in the list)
            if (n > 0) Debug.Log("[KerbalCosmos.Proxies] " + n + " craft wait in " + Bound.starName);
            return n;
        }

        /// <summary>The craft that waited in the system that is bound now are back in the game.</summary>
        static int BringBack()
        {
            List<ConfigNode> back; if (Bound == null || !parked.TryGetValue(Bound.key, out back)) return 0; int n = 0; var still = new List<ConfigNode>(); double since = SavedAt(parkedSys[Bound.key]);
            foreach (ConfigNode vn in back)
            {
                ProtoVessel pv = null;
                try
                {
                    pv = new ProtoVessel(vn.CreateCopy(), HighLogic.CurrentGame); GoOn(pv, since, Planetarium.GetUniversalTime()); pv.Load(HighLogic.CurrentGame.flightState);
                    if (pv.vesselRef == null) { still.Add(vn); continue; }                      // a part of it is not installed (KSP has said so): it goes on waiting
                    foreach (ProtoCrewMember m in pv.GetVesselCrew()) OnDuty(m);
                    n++; GameEvents.onNewVesselCreated.Fire(pv.vesselRef);
                }
                catch (Exception e)
                {
                    Debug.LogError("[KerbalCosmos.Proxies] a craft could not come back, it goes on waiting: " + e); if (!still.Contains(vn)) still.Add(vn);
                    try { if (pv != null && pv.vesselRef != null) { HighLogic.CurrentGame.DestroyVessel(pv.vesselRef); UnityEngine.Object.Destroy(pv.vesselRef.gameObject); } } catch (Exception) { }
                }
            }
            if (still.Count > 0) parked[Bound.key] = still; else { parked.Remove(Bound.key); parkedSys.Remove(Bound.key); parkedGen.Remove(Bound.key); }
            if (n > 0) Debug.Log("[KerbalCosmos.Proxies] " + n + " craft are back in " + Bound.starName);
            return n;
        }
        static double SavedAt(ConfigNode sys) { double t; return sys != null && double.TryParse(sys.GetValue("UT") ?? "", System.Globalization.NumberStyles.Float, IC, out t) ? t : double.NaN; }

        /// <summary>A craft that has waited since then went on along its orbit. If that has led it out of the sphere of influence
        /// it was saved in, or into another one, its orbit is the one it has got into (KSP would go on from the old one as if the
        /// star had not pulled at it). Its system is bound; KSP is about to make the craft.</summary>
        static void GoOn(ProtoVessel pv, double since, double now)
        {
            try
            {
                if (pv.landed || pv.splashed || pv.orbitSnapShot == null) return; Orbit first = pv.orbitSnapShot.Load(), p = first; double t = double.IsNaN(since) ? first.epoch : since; if (first.referenceBody == null) return; var pars = new PatchedConics.SolverParameters();
                for (int k = 0; k < 12 && t < now; k++)
                {
                    var next = new Orbit(); p.UpdateFromUT(t); PatchedConics.CalculatePatch(p, next, t, pars, null);
                    if (!(p.EndUT < now) || !(p.EndUT > t) || (p.patchEndTransition != Orbit.PatchTransitionType.ESCAPE && p.patchEndTransition != Orbit.PatchTransitionType.ENCOUNTER) || next.referenceBody == null || double.IsNaN(next.semiMajorAxis)) break;
                    t = p.EndUT; p = next;
                }
                if (p == first) return; pv.orbitSnapShot = new OrbitSnapshot(p); pv.situation = p.eccentricity < 1 ? Vessel.Situations.ORBITING : Vessel.Situations.ESCAPING;
                Debug.Log("[KerbalCosmos.Proxies] " + pv.vesselName + " got from " + first.referenceBody.bodyName + " to " + p.referenceBody.bodyName + " while nobody looked");
            }
            catch (Exception e) { Debug.LogWarning("[KerbalCosmos.Proxies] way of a craft that was away: " + e.Message); }
        }
        // a game is loaded whose craft were saved long before (a system taken up again after years): those that have left their planet meanwhile
        static void GoOnAll()
        {
            Game g = HighLogic.CurrentGame; if (Bound == null || g == null || g.flightState == null || !HighLogic.LoadedSceneHasPlanetarium) return; HashSet<int> ours = OurRefs(); double now = g.flightState.universalTime;
            foreach (ProtoVessel pv in g.flightState.protoVessels)
            {
                if (pv.orbitSnapShot == null || pv.landed || pv.splashed || !ours.Contains(pv.orbitSnapShot.ReferenceBodyIndex)) continue; Orbit o = pv.orbitSnapShot.Load(); if (o.referenceBody == Star || o.eccentricity < 1 && o.ApR < o.referenceBody.sphereOfInfluence) continue;
                if (o.getRelativePositionAtUT(now).magnitude > 1.001 * o.referenceBody.sphereOfInfluence) GoOn(pv, double.NaN, now);
            }
        }
        // which body the orbit of a saved craft belongs to: Kopernicus writes a name beside the number, which holds when other planet mods come or go
        static int RefOf(ConfigNode orbit)
        {
            string id = orbit.GetValue("IDENT"); if (id != null && id.StartsWith("KC")) for (int i = 0; i < FlightGlobals.Bodies.Count; i++) if (FlightGlobals.Bodies[i].bodyName == id) return i;
            int rf; return int.TryParse(orbit.GetValue("REF") ?? "", out rf) ? rf : -1;
        }
        static HashSet<int> OurRefs() { var idx = new HashSet<int>(); if (Star != null) idx.Add(FlightGlobals.Bodies.IndexOf(Star)); foreach (CelestialBody b in Pool) idx.Add(FlightGlobals.Bodies.IndexOf(b)); return idx; }

        // ---- kerbals aboard craft that are out of the game
        static readonly FieldInfo fDuty = AccessTools.Field(typeof(ProtoCrewMember), "_rosterStatus");
        static void OnDuty(ProtoCrewMember c) { if (c != null && c.rosterStatus != ProtoCrewMember.RosterStatus.Assigned && fDuty != null) fDuty.SetValue(c, ProtoCrewMember.RosterStatus.Assigned); }
        static IEnumerable<string> CrewAway()
        {
            foreach (List<ConfigNode> l in parked.Values) foreach (ConfigNode v in l) foreach (ConfigNode p in v.GetNodes("PART")) foreach (string c in p.GetValues("crew")) yield return c;
            foreach (Drifter d in Drifting) foreach (ConfigNode p in d.craft.GetNodes("PART")) foreach (string c in p.GetValues("crew")) yield return c;
        }
        static bool AnyAway { get { return parked.Count > 0 || Drifting.Count > 0; } }
        // while KSP looks through its craft for everybody on duty, those aboard craft that are away do not count as on duty (without KSP's messages about it)
        static void RosterPrefix(KerbalRoster __instance, out List<ProtoCrewMember> __state)
        {
            __state = null; if (!AnyAway || fDuty == null) return;
            try { foreach (string n in CrewAway()) { ProtoCrewMember c = __instance[n]; if (c == null || c.rosterStatus != ProtoCrewMember.RosterStatus.Assigned) continue; if (__state == null) __state = new List<ProtoCrewMember>(); __state.Add(c); fDuty.SetValue(c, ProtoCrewMember.RosterStatus.Available); } }
            catch (Exception e) { Debug.LogWarning("[KerbalCosmos.Proxies] crew: " + e.Message); }
        }
        static void RosterFinalizer(List<ProtoCrewMember> __state) { if (__state != null) foreach (ProtoCrewMember c in __state) fDuty.SetValue(c, ProtoCrewMember.RosterStatus.Assigned); }

        // ================================================================ writing
        static void WriteSys(ConfigNode n, KCPlanets.Sys s)
        {
            n.AddValue("key", s.key.ToString(IC)); n.AddValue("starName", s.starName);
            n.AddValue("L", s.L.ToString("R", IC)); n.AddValue("teff", s.teff.ToString("R", IC)); n.AddValue("massSol", s.massSol.ToString("R", IC));
            n.AddValue("origin", V(s.starOrigin)); n.AddValue("local", V(s.starLocal));
            n.AddValue("years", KCTime.Years.ToString("R", IC)); n.AddValue("UT", Planetarium.GetUniversalTime().ToString("R", IC)); KCTime.Path p = s == Bound ? BoundPath : s.path; if (p.ok) p.Save(n.AddNode("PATH")); KCPlanets.Write(n, s);
        }
        static readonly string[] SysValues = { "key", "starName", "L", "Lv", "gen", "teff", "massSol", "origin", "local", "years", "UT", "plane", "boundYears", "boundTurnYears" }, SysNodes = { "PATH", "BODY" };
        // a system's part of a node that holds other things too
        static ConfigNode SysOf(ConfigNode n) { var s = new ConfigNode("SYS"); foreach (string k in SysValues) if (n.HasValue(k)) s.AddValue(k, n.GetValue(k)); foreach (string k in SysNodes) foreach (ConfigNode c in n.GetNodes(k)) s.AddNode(c.CreateCopy()); return s; }
        static void SysInto(ConfigNode sys, ConfigNode n) { foreach (ConfigNode.Value v in sys.values) n.AddValue(v.name, v.value); foreach (ConfigNode c in sys.GetNodes()) n.AddNode(c.CreateCopy()); }

        public static void Save(ConfigNode n) { Write(n, true, -1, null); }
        /// <summary>here: the system that is bound (or the craft's way between the stars) as well. notSys, notDrift: a system and a craft that are about to be taken up again.</summary>
        static void Write(ConfigNode n, bool here, long notSys, Drifter notDrift)
        {
            if (here && Bound != null) WriteSys(n, Bound);
            KCPlanets.SaveEdition(n); KCNames.Save(n); KCLaunchSites.Save(n); KCTarget.Save(n); KCWorlds.Save(n); if (here && CruiseOn) SaveCruise(n);
            foreach (Drifter d in Drifting) if (d != notDrift) WriteDrifter(n, d);
            n.AddValue("universeOffset", KCTime.Offset.ToString("R", IC));
            n.AddValue("nbody", KCNBody.Enabled ? "True" : "False");
            foreach (KeyValuePair<long, List<ConfigNode>> kv in parked)
            {
                ConfigNode sn; if (kv.Key == notSys || !parkedSys.TryGetValue(kv.Key, out sn)) continue;
                ConfigNode pn = n.AddNode("PARKED"); pn.AddNode(sn.CreateCopy());
                foreach (ConfigNode vn in kv.Value) pn.AddNode(vn.CreateCopy());
            }
        }

        // ================================================================ reading
        public static int LoadedIn = -1;
        /// <summary>What a game that is being loaded says (null: it has never seen this mod). KSP makes its craft right after this.</summary>
        public static void Load(ConfigNode n)
        {
            LoadedIn = Time.frameCount; cannot.Clear();
            try
            {
                parked.Clear(); parkedSys.Clear(); parkedGen.Clear(); Kept.Clear(); nextKept = 0; KCPlanets.Forget(); if (Bound != null && n != null && n.GetValue("key") == Bound.key.ToString(IC) && IsBound(n, Bound.key)) KCPlanets.Keep(Bound); KCPlanets.LoadEdition(n); KCNames.Load(n); KCLaunchSites.Load(n);
                double uo = 0; if (n != null && n.HasValue("universeOffset")) double.TryParse(n.GetValue("universeOffset"), System.Globalization.NumberStyles.Float, IC, out uo); KCTime.Offset = uo;
                KCNBody.Enabled = n != null && n.GetValue("nbody") == "True";
                if (n != null)
                    foreach (ConfigNode pn in n.GetNodes("PARKED"))
                    {
                        ConfigNode sn = pn.GetNode("SYS"); long k; if (sn == null || !long.TryParse(sn.GetValue("key") ?? "", System.Globalization.NumberStyles.Integer, IC, out k)) continue;
                        List<ConfigNode> l; if (parked.TryGetValue(k, out l)) l.AddRange(pn.GetNodes("VESSEL")); else { parkedSys[k] = sn; parked[k] = new List<ConfigNode>(pn.GetNodes("VESSEL")); }
                    }
                bool cruise = LoadCruise(n); long key = -1; KCWorlds.Load(n, !cruise && n != null && long.TryParse(n.GetValue("key") ?? "", System.Globalization.NumberStyles.Integer, IC, out key), key);
                if (cruise) KCVisuals.Set(new List<KCVisuals.Entry>());
                else if (n != null && long.TryParse(n.GetValue("key") ?? "", System.Globalization.NumberStyles.Integer, IC, out key)) { KCPlanets.Sys s = IsBound(n, key) ? Bound : ReadSys(n); Bind(s); }   // the same system: applied again (quickload)
                else if (Bound != null) { Find(); Release(); }
                Strays(n, cruise);
                if (Bound != null && parked.ContainsKey(Bound.key)) Together(); GoOnAll();
            }
            catch (Exception e) { Debug.LogError("[KerbalCosmos.Proxies] load failed: " + e); try { Unbind(true); Strays(n, false); } catch (Exception f) { Debug.LogError("[KerbalCosmos.Proxies] " + f); } }
            try { if (AnyAway && HighLogic.CurrentGame != null) foreach (string c in CrewAway()) OnDuty(HighLogic.CurrentGame.CrewRoster[c]); } catch (Exception e) { Debug.LogWarning("[KerbalCosmos.Proxies] crew: " + e.Message); }      // (older versions of this mod let KSP call them missing)
        }
        // is the system that is bound the one this node was written from? (the same star can have other planets in a game of an older version)
        static bool IsBound(ConfigNode n, long key)
        {
            if (Bound == null || Bound.key != key) return false; ConfigNode[] bs = n.GetNodes("BODY"); if (bs.Length == 0 && !n.HasValue("plane")) return false; if (bs.Length != Bound.bodies.Count) return false;
            var w = new ConfigNode(); KCPlanets.Write(w, Bound); ConfigNode[] me = w.GetNodes("BODY"); if (w.GetValue("plane") != n.GetValue("plane")) return false;
            for (int i = 0; i < bs.Length; i++) foreach (ConfigNode.Value v in me[i].values) if (v.name != "ground" && bs[i].GetValue(v.name) != v.value) return false; return true;
        }
        /// <summary>A saved system, made again from its numbers, with the way of its star.</summary>
        static KCPlanets.Sys ReadSys(ConfigNode n)
        {
            KCPlanets.Sys s = KCPlanets.Regenerate(long.Parse(n.GetValue("key"), IC), n.GetValue("starName"), D(n, "L"), D(n, "teff"), D(n, "massSol"), P(n.GetValue("origin")), P(n.GetValue("local")), n);
            double y; string t = n.GetValue("years") ?? n.GetValue("boundTurnYears"); if (t == null || !double.TryParse(t, System.Globalization.NumberStyles.Float, IC, out y)) y = KCTime.Years;
            s.path = KCTime.Path.Load(n.GetNode("PATH")); s.path = PathFor(s, y); return s;
        }
        /// <summary>Craft of the game that is being loaded whose star is not there: its system could not be made again, the spare
        /// bodies are missing, or nobody wrote down which it was. KSP would delete them (or not open the game at all). They wait with
        /// their system, or if that is not known, between the stars near the Sun; the fleet list has them all.</summary>
        static void Strays(ConfigNode n, bool cruise)
        {
            Game g = HighLogic.CurrentGame; if (g == null || g.flightState == null || Bound != null || cruise || !HighLogic.LoadedSceneHasPlanetarium) return; bool have = Find();      // (in the editor the game is only read, its craft stay as they are)
            if (!have && (n == null || !(n.HasValue("key") || n.HasNode("CRUISE")))) return;
            HashSet<int> ours = OurRefs(); var l = new List<ProtoVessel>(); foreach (ProtoVessel pv in g.flightState.protoVessels) if (pv.orbitSnapShot != null && (have ? ours.Contains(pv.orbitSnapShot.ReferenceBodyIndex) : pv.orbitSnapShot.ReferenceBodyIndex >= FlightGlobals.Bodies.Count)) l.Add(pv);
            if (l.Count == 0) return; long key = -1; bool known = n != null && long.TryParse(n.GetValue("key") ?? "", System.Globalization.NumberStyles.Integer, IC, out key); double t = KCTime.Years;
            var at = new KCNav.State { O = Vector3d.zero, l = new Vector3d(0.05, 0, 0) - KCTime.ShiftAt(t), v = KCNav.SunVel(t), t = t }; try { ConfigNode q = n != null ? n.GetNode("CRUISE") : null; if (q != null) at = ReadState(q); } catch (Exception) { }
            foreach (ProtoVessel pv in l)
            {
                g.flightState.protoVessels.Remove(pv); var vn = new ConfigNode("VESSEL"); pv.Save(vn);
                if (known) { List<ConfigNode> p; if (!parked.TryGetValue(key, out p)) { parked[key] = p = new List<ConfigNode>(); parkedSys[key] = SysOf(n); } p.Add(vn); }
                else Drifting.Add(new Drifter { s = at, craft = vn, name = pv.vesselName, type = pv.vesselType.ToString(), pid = pv.persistentId });
            }
            Debug.LogWarning("[KerbalCosmos.Proxies] " + l.Count + " craft without their star in this game: they wait " + (known ? "in " + n.GetValue("starName") : "between the stars") + " (Alt+L)");
            ScreenMessages.PostScreenMessage(l.Count + " craft at another star could not be placed. They are kept: see the fleet list (" + KCKeys.AltName(KCKeys.Fleet) + ")", 12f);
        }
        /// <summary>Craft that wait in the very system that is bound (a file written for KSP without this mod, read past us): among the craft that are about to be made.</summary>
        static void Together()
        {
            Game g = HighLogic.CurrentGame; if (g == null || g.flightState == null || !HighLogic.LoadedSceneHasPlanetarium) return; double since = SavedAt(parkedSys[Bound.key]);
            foreach (ConfigNode vn in parked[Bound.key]) { var pv = new ProtoVessel(vn.CreateCopy(), g); GoOn(pv, since, g.flightState.universalTime); g.flightState.protoVessels.Add(pv); }
            Debug.Log("[KerbalCosmos.Proxies] " + parked[Bound.key].Count + " craft that waited in " + Bound.starName + " are in the game again"); parked.Remove(Bound.key); parkedSys.Remove(Bound.key); parkedGen.Remove(Bound.key);
        }

        // ================================================================ the file
        static bool filesOn;
        public static void Install()
        {
            if (filesOn) return; filesOn = true; var h = new Harmony("KerbalCosmos.Saves"); Type me = typeof(KCProxies); const BindingFlags S = BindingFlags.Static | BindingFlags.NonPublic; Func<string, HarmonyMethod> m = n => new HarmonyMethod(me.GetMethod(n, S));
            try { h.Patch(AccessTools.Method(typeof(KerbalRoster), "ValidateAssignments"), prefix: m("RosterPrefix"), finalizer: m("RosterFinalizer")); } catch (Exception e) { Debug.LogWarning("[KerbalCosmos.Proxies] crew patch: " + e.Message); }
            try { foreach (ConstructorInfo c in typeof(ScienceSubject).GetConstructors()) if (Array.Exists(c.GetParameters(), p => p.ParameterType == typeof(CelestialBody))) h.Patch(c, postfix: m("SubjectPostfix")); } catch (Exception e) { Debug.LogWarning("[KerbalCosmos.Proxies] science patch: " + e.Message); }
            try
            {
                // reading first: without it nothing may be written in the other order
                h.Patch(AccessTools.Constructor(typeof(Game), new[] { typeof(ConfigNode) }), prefix: m("GamePrefix")); h.Patch(AccessTools.Method(typeof(GamePersistence), "LoadSFSFile"), postfix: m("FilePostfix"));
                h.Patch(AccessTools.Method(typeof(Game), "Save", new[] { typeof(ConfigNode) }), postfix: m("SavePostfix"));
            }
            catch (Exception e) { Debug.LogWarning("[KerbalCosmos.Proxies] file patch: " + e.Message); }
        }
        // KSP keeps what is known by the name of the body: the spare body of a planet stands for another planet at every star. The star's number goes into the entry's name (behind the biome, where KSP does not look for the body)
        static void SubjectPostfix(ScienceSubject __instance, ScienceExperiment exp, CelestialBody body) { try { if (CruiseOn && ReferenceEquals(body, Star) && exp != null) __instance.title = exp.experimentTitle + " between the stars"; if (Bound != null && body != null && (ReferenceEquals(body, Star) || InUse(body))) __instance.id += "#" + Bound.key.ToString(IC); } catch (Exception) { } }
        static void GamePrefix(ConfigNode root) { Together(root); }
        static void FilePostfix(ConfigNode __result) { Together(__result); }
        static void SavePostfix(ConfigNode rootNode) { Apart(rootNode); }
        static ConfigNode Mine(ConfigNode game) { foreach (ConfigNode s in game.GetNodes("SCENARIO")) if (s.GetValue("name") == SCENARIO) return s; return null; }

        /// <summary>A game about to be written: craft at our bodies out of KSP's list, beside the system they are in (as craft that
        /// wait there, which every version of this mod can read), with their places in the list.</summary>
        static void Apart(ConfigNode root)
        {
            try
            {
                ConfigNode g = root != null ? root.GetNode("GAME") : null, fs = g != null ? g.GetNode("FLIGHTSTATE") : null, sc = g != null && fs != null ? Mine(g) : null; if (sc == null || !Find()) return;
                ConfigNode q = sc.GetNode("CRUISE"); if (!sc.HasValue("key") && q == null) return; HashSet<int> ours = OurRefs(); ConfigNode[] all = fs.GetNodes("VESSEL"); var at = new List<int>();
                for (int i = 0; i < all.Length; i++) { ConfigNode o = all[i].GetNode("ORBIT"); if (o != null && ours.Contains(RefOf(o))) at.Add(i); }
                if (at.Count == 0) return; string act = fs.GetValue("activeVessel") ?? "0";
                ConfigNode pn = null; if (q == null) { pn = sc.AddNode("PARKED"); pn.AddValue("active", act); pn.AddNode(SysOf(sc)); }
                foreach (int i in at)
                {
                    ConfigNode v = all[i]; ConfigNode to = pn;
                    if (to == null) { to = sc.AddNode("DRIFTING"); to.AddValue("active", act); foreach (string k in new[] { "O", "l", "v", "t" }) to.AddValue(k, q.GetValue(k)); to.AddValue("craft", v.GetValue("name")); to.AddValue("type", v.GetValue("type")); to.AddValue("pid", v.GetValue("persistentId")); }
                    to.AddValue("at", i.ToString(IC)); to.AddNode(v);
                }
                fs.RemoveNodes("VESSEL"); for (int i = 0; i < all.Length; i++) if (!at.Contains(i)) fs.AddNode(all[i]); fs.SetValue("activeVessel", "0", true);
            }
            catch (Exception e) { Debug.LogError("[KerbalCosmos.Proxies] writing the game: " + e); }
        }
        /// <summary>And back: a game that has been read, with KSP's list of craft as it was. (Not while our bodies are missing: the craft wait then.)</summary>
        static void Together(ConfigNode root)
        {
            try
            {
                ConfigNode g = root != null ? root.GetNode("GAME") : null, fs = g != null ? g.GetNode("FLIGHTSTATE") : null, sc = g != null && fs != null ? Mine(g) : null; if (sc == null) return;
                var put = new SortedDictionary<int, ConfigNode>(); string act = null; var gone = new List<ConfigNode>();
                foreach (ConfigNode n in sc.GetNodes()) if ((n.name == "PARKED" || n.name == "DRIFTING") && n.HasValue("at")) { if (gone.Count == 0 && !Find()) return; string[] at = n.GetValues("at"); ConfigNode[] vs = n.GetNodes("VESSEL"); for (int i = 0; i < vs.Length && i < at.Length; i++) put[int.Parse(at[i], IC)] = vs[i]; act = n.GetValue("active"); gone.Add(n); }
                if (gone.Count == 0) return; var l = new List<ConfigNode>(fs.GetNodes("VESSEL")); foreach (KeyValuePair<int, ConfigNode> k in put) l.Insert(Math.Min(k.Key, l.Count), k.Value);
                foreach (ConfigNode n in gone) sc.RemoveNode(n); fs.RemoveNodes("VESSEL"); foreach (ConfigNode v in l) fs.AddNode(v); if (act != null) fs.SetValue("activeVessel", act, true);
            }
            catch (Exception e) { Debug.LogError("[KerbalCosmos.Proxies] reading the game: " + e); }
        }

        // ================================================================ taking up a craft that waits somewhere else
        /// <summary>A game about to be loaded, changed so that another system is bound in it (or a craft between the stars leads):
        /// the craft at our bodies now go into the list, those of the other system come out of it.</summary>
        static bool Regroup(Game g, long key, Drifter drift, out List<ProtoVessel> back)
        {
            back = new List<ProtoVessel>(); ProtoScenarioModule psm = null; foreach (ProtoScenarioModule m in g.scenarios) if (m.moduleName == SCENARIO) { psm = m; break; }
            FieldInfo fv = AccessTools.Field(typeof(ProtoScenarioModule), "moduleValues"); ConfigNode mv = psm != null && fv != null ? fv.GetValue(psm) as ConfigNode : null; if (mv == null || !Find()) { Debug.LogError("[KerbalCosmos.Proxies] no " + SCENARIO + " in the game"); return false; }
            List<ConfigNode> vs; ConfigNode sys = null; if (drift != null) vs = new List<ConfigNode> { drift.craft }; else if (!parked.TryGetValue(key, out vs) || !parkedSys.TryGetValue(key, out sys)) return false;
            List<ProtoVessel> pvs = g.flightState.protoVessels; HashSet<int> ours = OurRefs(); var leave = new List<ProtoVessel>(); foreach (ProtoVessel pv in pvs) if (pv.orbitSnapShot != null && ours.Contains(pv.orbitSnapShot.ReferenceBodyIndex)) leave.Add(pv);
            var n = new ConfigNode("SCENARIO"); foreach (string k in new[] { "name", "scene" }) if (mv.HasValue(k)) n.AddValue(k, mv.GetValue(k)); Write(n, false, drift == null ? key : -1, drift);
            if (Bound != null && (leave.Count > 0 || KCLaunchSites.Has(Bound.key)))
            {
                ConfigNode pn = null; foreach (ConfigNode o in n.GetNodes("PARKED")) if (o.GetNode("SYS").GetValue("key") == Bound.key.ToString(IC)) pn = o;
                if (pn == null) { pn = n.AddNode("PARKED"); WriteSys(pn.AddNode("SYS"), Bound); } foreach (ProtoVessel pv in leave) pv.Save(pn.AddNode("VESSEL"));
            }
            else if (CruiseOn && Lead != null)
            {
                double UT = Planetarium.GetUniversalTime(); Vector3d r, w; Rel(Lead, UT, out r, out w);
                foreach (ProtoVessel pv in leave)
                {
                    KCNav.State st = Craft; if (pv.persistentId != Lead.persistentId) try { Orbit o = pv.orbitSnapShot.Load(); st.l += (KCCam.EqFromRelDir(o.getRelativePositionAtUT(UT).xzy) - r) / PCM; st.v += (KCCam.EqFromRelDir(o.getOrbitalVelocityAtUT(UT).xzy) - w) * MS_PCYR; } catch (Exception) { }
                    var vn = new ConfigNode("VESSEL"); pv.Save(vn); WriteDrifter(n, new Drifter { s = st, craft = vn, name = pv.vesselName, type = pv.vesselType.ToString(), pid = pv.persistentId });
                }
            }
            else if (leave.Count > 0) { Debug.LogError("[KerbalCosmos.Proxies] " + leave.Count + " craft at bodies of no system: nothing changed"); return false; }
            if (drift != null) { ConfigNode cn = n.AddNode("CRUISE"); WriteState(cn, DriftNow(drift)); cn.AddValue("lead", drift.pid.ToString(IC)); } else SysInto(sys, n);
            foreach (ConfigNode vn in vs) back.Add(new ProtoVessel(vn.CreateCopy(), g));                                                // (first everything that can go wrong, then the game is changed)
            foreach (ProtoVessel pv in leave) pvs.Remove(pv); foreach (ProtoVessel pv in back) { foreach (ProtoCrewMember c in pv.GetVesselCrew()) OnDuty(c); pvs.Add(pv); }
            KCWorlds.Regroup(g, n, drift == null, key); mv.ClearData(); n.CopyTo(mv); Debug.Log("[KerbalCosmos.Proxies] " + leave.Count + " craft put away, " + back.Count + " back"); return true;
        }

        /// <summary>Take control of a craft anywhere, from any scene with craft in it. In the home or the bound system this is KSP's own
        /// change of craft. A craft that waits in another system: the game is loaded anew with that system bound and its craft back, and
        /// the craft of the system left behind wait. A copy of the game before is kept as KC_before_switch.</summary>
        public static void Control(FleetSys s, FleetCraft c)
        {
            try
            {
                Vessel act = FlightGlobals.ActiveVessel; bool flight = HighLogic.LoadedSceneIsFlight;
                if (flight && FlightGlobals.ClearToSave() != ClearToSaveStatus.CLEAR && !(c.v != null && c.v.loaded)) { ScreenMessages.PostScreenMessage(FlightGlobals.GetNotClearToSaveStatusReason(FlightGlobals.ClearToSave(), "Cannot change to another craft"), 4f); return; }
                if (c.v != null)
                {
                    if (c.v == act) { ScreenMessages.PostScreenMessage("Already flying " + c.name, 3f); return; }
                    if (flight) KCCam.TurnOff();
                    if (c.v.loaded) { FlightGlobals.SetActiveVessel(c.v); return; }
                    if (c.v.DiscoveryInfo.Level != DiscoveryLevels.Owned) { ScreenMessages.PostScreenMessage(c.name + " is not yours", 4f); return; }
                    GamePersistence.SaveGame("persistent", HighLogic.SaveFolder, SaveMode.OVERWRITE);
                    FlightDriver.StartAndFocusVessel("persistent", FlightGlobals.Vessels.IndexOf(c.v));
                    return;
                }
                if (flight) KCCam.TurnOff();   // Free camera's HUD would cover the messages below
                if (!Find()) return; if (c.drift != null ? !Drifting.Contains(c.drift) : !parked.ContainsKey(s.key)) { ScreenMessages.PostScreenMessage("That craft is not in the list any more", 4f); return; }
                Game g = HighLogic.CurrentGame.Updated(); GamePersistence.SaveGame(g, "KC_before_switch", HighLogic.SaveFolder, SaveMode.OVERWRITE);
                List<ProtoVessel> back; if (!Regroup(g, s.key, c.drift, out back)) { ScreenMessages.PostScreenMessage("Could not change to " + c.name + " (see KSP.log); your game is as it was", 5f); return; }
                // (KSP gives a craft a new persistent id when it clashes with one in the game: its name then)
                ProtoVessel f = back.Find(p => p.persistentId == c.pid) ?? back.Find(p => p.vesselName == c.name) ?? back[0];
                Debug.Log("[KerbalCosmos.Proxies] control " + f.vesselName + " in " + s.name + ": loading anew");
                GamePersistence.SaveGame(g, "persistent", HighLogic.SaveFolder, SaveMode.OVERWRITE);
                FlightDriver.StartAndFocusVessel("persistent", g.flightState.protoVessels.IndexOf(f));
            }
            catch (Exception e) { Debug.LogError("[KerbalCosmos.Proxies] control failed: " + e); ScreenMessages.PostScreenMessage("Changing craft failed (see KSP.log); your game is as it was", 5f); }
        }

        /// <summary>A launch from a Kerbal Konstructs site in another star system: that system is bound before the flight starts.
        /// The bound system's craft wait, the other's come back, as for Control, also in the saved game the flight starts from.</summary>
        public static bool RebindForLaunch(long key)
        {
            try
            {
                if (Bound != null && Bound.key == key) return true; Game g = HighLogic.CurrentGame; if (g == null || !Find() || !parkedSys.ContainsKey(key)) return false;
                GamePersistence.SaveGame(g.Updated(), "KC_before_switch", HighLogic.SaveFolder, SaveMode.OVERWRITE);
                if (HighLogic.LoadedSceneHasPlanetarium) { KCPlanets.Sys s = ParkedSys(key); if (s != null) Switch(s); g = g.Updated(); }                             // the craft are in the scene
                else
                {
                    List<ProtoVessel> back; if (!Regroup(g, key, null, out back)) return false; ConfigNode mine = null; foreach (ProtoScenarioModule m in g.scenarios) if (m.moduleName == SCENARIO) mine = (ConfigNode)AccessTools.Field(typeof(ProtoScenarioModule), "moduleValues").GetValue(m); Load(mine);
                }
                if (Bound == null || Bound.key != key) return false; GamePersistence.SaveGame(g, "persistent", HighLogic.SaveFolder, SaveMode.OVERWRITE); return true;
            }
            catch (Exception e) { Debug.LogError("[KerbalCosmos.Proxies] launch rebind failed: " + e); return false; }
        }

        // ================================================================ what waits where
        public static bool IsParked(long key) { return parkedSys.ContainsKey(key); }
        static readonly Dictionary<long, KCPlanets.Sys> parkedGen = new Dictionary<long, KCPlanets.Sys>();
        /// <summary>Star systems beyond the catalogs that craft wait in: their stars are drawn whether the star field of this
        /// version has them or not.</summary>
        public static readonly List<KCPlanets.Sys> Kept = new List<KCPlanets.Sys>(); static float nextKept; public static volatile long[] KeptKeys = new long[0];
        public static void RefreshKept()
        {
            if (Time.unscaledTime < nextKept) return; nextKept = Time.unscaledTime + 2f; Kept.Clear();
            foreach (long k in new List<long>(parkedSys.Keys)) if ((k >> 56) == 1 && Kept.Count < KCStars.MAX_KEPT) { KCPlanets.Sys s = ParkedSys(k); if (s != null && s.path.ok) Kept.Add(s); }
            if (KeptKeys.Length != Kept.Count || Kept.Exists(s => Array.IndexOf(KeptKeys, s.key) < 0)) KeptKeys = Kept.ConvertAll(s => s.key).ToArray();
        }
        static KCPlanets.Sys ParkedSys(long key)
        {
            KCPlanets.Sys s; if (parkedGen.TryGetValue(key, out s)) return s; ConfigNode sn; if (!parkedSys.TryGetValue(key, out sn)) return null;
            if (Bound != null && Bound.key == key) return Bound; try { s = ReadSys(sn); } catch (Exception e) { Debug.LogWarning("[KerbalCosmos.Proxies] parked system: " + e.Message); s = null; } parkedGen[key] = s; return s;
        }
        /// <summary>The body a parked craft is at (the spare body it was saved at): offset from its star (equatorial metres, now) and radius.</summary>
        public static bool ParkedBody(long key, int refIdx, out Vector3d offEq, out double radius, out string name)
        {
            offEq = Vector3d.zero; radius = 0; name = null; if (refIdx < 0 || !Find() || !parkedSys.ContainsKey(key)) return false;
            int slot = -1; for (int i = 0; i < Pool.Count; i++) if (FlightGlobals.Bodies.IndexOf(Pool[i]) == refIdx) { slot = i; break; }
            KCPlanets.Sys s = slot >= 0 ? ParkedSys(key) : null; if (s == null) return false;             // (around the star itself)
            List<KCPlanets.Body> give = Slots(s); if (slot >= give.Count) return false; KCPlanets.Body hit = give[slot]; double days = Planetarium.GetUniversalTime() / 86400.0;
            offEq = KCPlanets.RelPosM(hit, days); if (hit.parent != null) offEq += KCPlanets.RelPosM(hit.parent, days);
            radius = hit.R; name = KCNames.Body(hit);
            return true;
        }
        /// <summary>Which body of a system gets which spare body: planets and moons in order, each planet before its moons.</summary>
        static List<KCPlanets.Body> Slots(KCPlanets.Sys s)
        {
            var l = new List<KCPlanets.Body>(); foreach (KCPlanets.Body b in s.bodies) { if (l.Count >= Pool.Count) break; if (b.parent == null || l.Contains(b.parent)) l.Add(b); } return l;
        }
        public static string ParkedName(long key) { ConfigNode sn; return parkedSys.TryGetValue(key, out sn) ? KCNames.Star(sn.GetValue("starName")) : "?"; }
        public static string ParkedNameOrBound(long key) { return Bound != null && Bound.key == key ? KCNames.Star(Bound.starName) : ParkedName(key); }

        static string V(Vector3d v) { return v.x.ToString("R", IC) + "," + v.y.ToString("R", IC) + "," + v.z.ToString("R", IC); }
        static Vector3d P(string s) { string[] p = s.Split(','); return new Vector3d(double.Parse(p[0], IC), double.Parse(p[1], IC), double.Parse(p[2], IC)); }
        static double D(ConfigNode n, string k) { return double.Parse(n.GetValue(k), IC); }
    }

    [KSPScenario(ScenarioCreationOptions.AddToAllGames, GameScenes.FLIGHT, GameScenes.TRACKSTATION, GameScenes.SPACECENTER)]
    public class KCProxyScenario : ScenarioModule
    {
        public override void OnSave(ConfigNode node) { KCProxies.Save(node); }
        public override void OnLoad(ConfigNode node) { KCProxies.Load(node); }
    }

    /// <summary>KSP tells "a game is loaded" after its scenario modules and its craft. Only a game or a scene without our scenario
    /// module needs that (the editor). In flight it must not be used: when the player changes to a far craft, KSP hands out the node the
    /// game was first loaded from, and the system of back then was bound around the craft of now.</summary>
    [KSPAddon(KSPAddon.Startup.Instantly, true)]
    public class KCProxiesBoot : MonoBehaviour
    {
        void Awake() { DontDestroyOnLoad(this); KCProxies.Install(); GameEvents.onGameStateLoad.Add(OnGameLoad); }
        void OnGameLoad(ConfigNode game)
        {
            if (game == null || KCProxies.LoadedIn == Time.frameCount) return; ConfigNode mine = null; foreach (ConfigNode sc in game.GetNodes("SCENARIO")) if (sc.GetValue("name") == "KCProxyScenario") { mine = sc; break; }
            KCProxies.Load(mine);
        }
    }
}
