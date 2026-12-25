// KerbalCosmos: guards for KSP's orbit maths at interstellar scales, and a watchdog that says where the game hung.
//  * Patched conics: no escape patch is computed out of the proxy star (KC_Star) into the Sun's frame. That next patch
//    would be an orbit around the Sun hundreds of parsecs away (periods of 1e20 s), where KSP's solvers stop
//    converging. Craft leaving a star system are taken over by the interstellar cruise (KCCruise) instead. Patches
//    around the Sun that start more than a parsec out skip the encounter search for the same reason.
//  * Kepler's equation: KSP's two Newton solvers (ellipse, hyperbola) loop until the step is under 1e-7 with no
//    iteration limit, which never ends once the numbers are too large for that precision. Same maths, capped.
//  * Watchdog: if the main thread stops for 10 s outside loading screens, GameData/KerbalCosmos/watchdog.log gets
//    the last place it was seen in (our updates and KSP's orbit code are marked).
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Reflection.Emit;
using System.Threading;
using HarmonyLib;
using UnityEngine;

namespace KerbalCosmos
{
    [KSPAddon(KSPAddon.Startup.Instantly, true)]
    public class KCSafety : MonoBehaviour
    {
        public static volatile string Crumb = "start";
        static long beat; static Thread dog; static bool installed;
        static PatchedConics.CalculatePatchDelegate orig;
        static readonly Dictionary<MethodBase, string> names = new Dictionary<MethodBase, string>();

        void Awake()
        {
            DontDestroyOnLoad(this);
            if (installed) return; installed = true;
            try
            {
                var h = new Harmony("KerbalCosmos.Safety");
                h.Patch(AccessTools.Method(typeof(Orbit), "solveEccentricAnomalyStd"), prefix: new HarmonyMethod(typeof(KCSafety), "StdPrefix"));
                h.Patch(AccessTools.Method(typeof(Orbit), "solveEccentricAnomalyHyp"), prefix: new HarmonyMethod(typeof(KCSafety), "HypPrefix"));
                h.Patch(AccessTools.Method(typeof(Orbit), "UpdateFromFixedVectors"), prefix: new HarmonyMethod(typeof(KCSafety), "SwingPrefix"));
                // breadcrumbs on the orbit code that runs when a craft changes body or warps
                foreach (string m in new[] { "OrbitPhysicsManager:setDominantBody", "OrbitPhysicsManager:CheckDominantBody", "PatchedConicSolver:Update", "PatchedConicSolver:FixedUpdate",
                    "OrbitDriver:UpdateOrbit", "OrbitDriver:updateFromParameters", "TimeWarp:FixedUpdate", "Planetarium:FixedUpdate", "FlightGlobals:FixedUpdate", "OrbitTargeter:LateUpdate",
                    "PatchedConicRenderer:LateUpdate", "MapView:LateUpdate", "ScaledSpace:LateUpdate", "FloatingOrigin:LateUpdate", "FlightIntegrator:FixedUpdate", "Vessel:Update", "Vessel:FixedUpdate",
                    "OrbitPhysicsManager:FixedUpdate", "Krakensbane:FixedUpdate", "FlightGlobals:setActiveVessel", "OrbitRendererBase:LateUpdate", "MapNode:Update",
                    "Kopernicus.Components.KopernicusStar:LateUpdate", "Kopernicus.Components.KopernicusStar:FixedUpdate", "Trajectories.Trajectory:ComputeTrajectory",
                    "Scatterer.Scatterer:Update", "Scatterer.ScattererCelestialBodiesManager:Update", "Atmosphere.CloudsManager:Update", "Parallax.ScatterManager:Update",
                    "KerbalEngineer.Flight.FlightEngineerCore:Update", "KerbalEngineer.Flight.FlightEngineerCore:FixedUpdate", "PQS:UpdateQuads", "ScaledSpace:LateUpdate",
                    "PQS:UpdateQuadsInit", "PQS:ResetSphere", "PQS:RebuildSphere", "PQS:StartSphere", "FlightGlobals:SetShipOrbit", "PQ:Build", "PQ:Subdivide",
                    "Vessel:Load", "Vessel:Unload", "Vessel:GoOffRails", "Vessel:GoOnRails", "Scatterer.ScattererCelestialBodiesManager:Update", "KerbalCosmos.KCScatter:Update" })
                    Crumbs(h, m);
                Debug.Log("[KerbalCosmos.Safety] Kepler solvers capped, breadcrumbs on " + names.Count + " methods");
                // KSP's maneuver planner (TransferTypeSimple) around another star: its transfers to the Sun's planets took
                // seconds every frame (a frame every 5 s at Alpha Centauri) and is the suspect in the crashes entering a
                // star's orbit 50 kpc out. Off while the craft orbits a proxy star or the galaxy, or is a parsec from the Sun.
                foreach (string m in new[] { "OnUpdate", "UpdateTransferData", "UpdateTopData" })
                {
                    try { h.Patch(AccessTools.Method(typeof(TransferTypeSimple), m), prefix: new HarmonyMethod(typeof(KCSafety), "PlannerPrefix")); }
                    catch (Exception e) { Debug.LogWarning("[KerbalCosmos.Safety] planner " + m + ": " + e.Message); }
                }
                // a craft that leaves a planet in one step: KSP folds the ground up and asks a square for its neighbour that is gone already. The error ended
                // KSP's loop that builds this planet's ground: it stayed as it was, also when one came back to it
                try { h.Patch(AccessTools.Method(typeof(PQS), "GetRightmostCornerNormal"), finalizer: new HarmonyMethod(typeof(KCSafety), "CornerGone")); } catch (Exception e) { Debug.LogWarning("[KerbalCosmos.Safety] ground corner: " + e.Message); }
                // it works in another thread: when that comes back after a change of scene its window is gone. KSP stumbled over it and the planner stayed busy for ever
                try { h.Patch(AccessTools.Method(typeof(TransferTypeSimple), "CalculationComplete"), prefix: new HarmonyMethod(typeof(KCSafety), "PlannerDone")); } catch (Exception e) { Debug.LogWarning("[KerbalCosmos.Safety] planner done: " + e.Message); }
                // Scatterer's lens flare for KSP's Sun: off while the view is in another star system (Sol is a faint star
                try
                {
                    Type tf = AccessTools.TypeByName("Scatterer.SunFlare");
                    if (tf != null)
                    {
                        fSource = AccessTools.Field(tf, "source"); fRendering = AccessTools.Field(tf, "flareRendering"); fMat = AccessTools.Field(tf, "sunglareMaterial");
                        h.Patch(AccessTools.Method(tf, "updateProperties"), postfix: new HarmonyMethod(typeof(KCSafety), "FlarePost"));
                        Debug.Log("[KerbalCosmos.Safety] Scatterer sun flare: hidden for the Sun seen from other systems");
                    }
                }
                catch (Exception e) { Debug.LogWarning("[KerbalCosmos.Safety] sun flare patch: " + e.Message); }
                try
                {
                    var post = new HarmonyMethod(typeof(KCSafety), "ProxyFlarePost");
                    h.Patch(AccessTools.Method(typeof(SunFlare), "LateUpdate"), postfix: post);
                    Type tk = AccessTools.TypeByName("Kopernicus.Components.KopernicusSunFlare");
                    if (tk != null) foreach (string m in new[] { "LateUpdate", "PreCull" }) { MethodInfo mi = AccessTools.DeclaredMethod(tk, m); if (mi != null) h.Patch(mi, postfix: post); }
                }
                catch (Exception e) { Debug.LogWarning("[KerbalCosmos.Safety] proxy flare patch: " + e.Message); }
            }
            catch (Exception e) { Debug.LogError("[KerbalCosmos.Safety] " + e); }
            beat = DateTime.UtcNow.Ticks;
            dog = new Thread(Watch) { IsBackground = true, Name = "KCWatchdog" }; dog.Start();
        }

        static Exception CornerGone(Exception __exception, ref Vector3 __result) { if (!(__exception is NullReferenceException)) return __exception; __result = Vector3.zero; return null; }      // (what KSP itself answers without a neighbour)
        static bool PlannerDone() { ManeuverTool t = ManeuverTool.Instance; return t != null && t.appFrame != null; }
        static float plannerMsg = -100;
        public static bool PlannerPrefix()
        {
            try
            {
                if (!Interstellar()) return true;
                ManeuverTool mt = ManeuverTool.Instance; if (mt != null && mt.appFrame != null && mt.appFrame.gameObject.activeInHierarchy && Time.unscaledTime - plannerMsg > 30f) { plannerMsg = Time.unscaledTime; ScreenMessages.PostScreenMessage("Maneuver planner: off around other stars (KSP's transfer maths can't handle these distances)", 5f); }
                return false;
            }
            catch (Exception) { return true; }
        }
        /// <summary>The active craft orbits a proxy star or galaxy, or the Sun from a parsec or more.</summary>
        public static bool Interstellar()
        {
            Vessel v = HighLogic.LoadedSceneIsFlight ? FlightGlobals.ActiveVessel : null;
            CelestialBody b = v != null ? v.mainBody : null; if (b == null) return false;
            if (b.bodyName == KCProxies.STAR || b.bodyName == "KCR_Galaxy") return true;
            return Planetarium.fetch != null && b == Planetarium.fetch.Sun && (v.GetWorldPos3D() - b.position).magnitude > 3e16;
        }
        static FieldInfo fSource, fRendering, fMat;
        static void ProxyFlarePost(SunFlare __instance)
        {
            try
            {
                if (__instance == null || __instance.sun == null || __instance.sun.bodyName == null || __instance.sunFlare == null) return;
                if (__instance.sun.bodyName.StartsWith("KC_")) { __instance.sunFlare.brightness = 0f; __instance.sunFlare.enabled = false; return; }
                // KSP's own flare of the home Sun (Scatterer, when it is there, has another one: FlarePost): always the same size, it stayed a big blinking dot
                // however far away the view was. Out there the star field draws the Sun like any other star. (KSP sets the brightness again every frame)
                if (HomeSunFar()) __instance.sunFlare.brightness = 0f;
            }
            catch (Exception) { }
        }
        /// <summary>The view is so far from the home Sun that it is one star among the others.</summary>
        static bool HomeSunFar() { return KCCam.ProxyView || KCCam.IsFar || KCMap.Deep || KCProxies.CruiseOn && HighLogic.LoadedSceneIsFlight; }
        static void FlarePost(object __instance)
        {
            try
            {
                if (Planetarium.fetch == null || fSource.GetValue(__instance) as CelestialBody != Planetarium.fetch.Sun) return;
                if (!HomeSunFar()) return;
                fRendering.SetValue(__instance, false);
                Material m = fMat.GetValue(__instance) as Material; if (m != null) m.SetFloat("renderSunFlare", 0f);
            }
            catch (Exception) { }
        }

        void Start()
        {
            orig = PatchedConics.CalculatePatch;
            PatchedConics.CalculatePatch = CalculatePatch;
        }

        // wrapped once: re-wrapping a wrapper that had captured ours made a loop (ours -> theirs -> ours ...), a stack
        // overflow that kills the game with no log
        void Update() { beat = DateTime.UtcNow.Ticks; TraceCheck(); }
        void LateUpdate() { beat = DateTime.UtcNow.Ticks; }

        static void Crumbs(Harmony h, string spec)
        {
            try
            {
                string[] p = spec.Split(':');
                Type t = KCMods.Find(p[0]); if (t == null) return;
                MethodInfo mi = AccessTools.Method(t, p[1]); if (mi == null || names.ContainsKey(mi)) return;
                names[mi] = spec;
                h.Patch(mi, transpiler: new HarmonyMethod(typeof(KCSafety), "Marks"));
            }
            catch (Exception e) { Debug.LogWarning("[KerbalCosmos.Safety] crumb " + spec + ": " + e.Message); }
        }
        // two calls with a fixed text written into the method itself. (Harmony's prefix has to look up which method it is in, every
        // time: these run some thousand times a frame, that came to a millisecond or two.)
        static IEnumerable<CodeInstruction> Marks(IEnumerable<CodeInstruction> ins, MethodBase original)
        {
            string n; if (!names.TryGetValue(original, out n)) n = original.Name; MethodInfo mark = AccessTools.Method(typeof(KCSafety), "Mark"), done = AccessTools.Method(typeof(KCSafety), "Out");
            yield return new CodeInstruction(OpCodes.Ldstr, n); yield return new CodeInstruction(OpCodes.Call, mark);
            foreach (CodeInstruction c in ins) { if (c.opcode == OpCodes.Ret) { var o = new CodeInstruction(OpCodes.Call, done); o.labels.AddRange(c.labels); c.labels.Clear(); yield return o; } yield return c; }
        }
        // a crash (not a hang) leaves nothing behind: around an orbit change (the craft's patch ends within 20 s at the
        // current warp) every crumb also goes to GameData/KerbalCosmos/trace.log, flushed, so the last line is where it died
        static StreamWriter trace; static int traceLines; static float lastWant;
        static void Trace(string n)
        {
            try { if (traceLines++ < 60000) trace.WriteLine(DateTime.Now.ToString("HH:mm:ss.fff") + " f" + Time.frameCount + " " + n); } catch (Exception) { }
        }
        static void TraceCheck()
        {
            bool want = false;
            try
            {
                Vessel v = HighLogic.LoadedSceneIsFlight ? FlightGlobals.ActiveVessel : null;
                if (v != null && v.orbit != null && (v.orbit.patchEndTransition == Orbit.PatchTransitionType.ESCAPE || v.orbit.patchEndTransition == Orbit.PatchTransitionType.ENCOUNTER))
                {
                    double left = (v.orbit.EndUT - Planetarium.GetUniversalTime()) / Math.Max(1.0, TimeWarp.CurrentRate);
                    want = left < 20 && left > -5;
                }
            }
            catch (Exception) { }
            bool forced = Time.unscaledTime < traceUntil;
            want |= forced;
            if (want && trace == null)
            {
                try
                {
                    string file = Path.Combine(KSPUtil.ApplicationRootPath, "GameData/KerbalCosmos/trace.log"); var fi = new FileInfo(file); bool full = fi.Exists && fi.Length > 3000000;      // starts over when it gets big
                    trace = new StreamWriter(file, !full) { AutoFlush = true };
                    traceLines = 0;
                    trace.WriteLine("---- " + DateTime.Now.ToString("s") + (forced ? " " + traceWhy : " orbit change ahead: " + FlightGlobals.ActiveVessel.vesselName + " around " + FlightGlobals.ActiveVessel.orbit.referenceBody.bodyName));
                }
                catch (Exception) { trace = null; }
            }
            if (want) lastWant = Time.unscaledTime;
            else if (trace != null && Time.unscaledTime - lastWant > 15f) { try { trace.WriteLine("---- done"); trace.Close(); } catch (Exception) { } trace = null; }
        }
        public static void Mark(string n) { Crumb = n; if (trace != null) Trace(n); }
        // a jump (Alt+O, cruise arrival): every crumb to trace.log for a while, so a crash right after names its step
        static float traceUntil = -1; static string traceWhy = "";
        public static void TraceFor(float seconds, string why) { traceUntil = Time.unscaledTime + seconds; traceWhy = why; if (trace != null) Trace("== " + why); TraceCheck(); }
        public static void Out() { Crumb = "-"; }

        static void Watch()
        {
            bool told = false;
            while (true)
            {
                Thread.Sleep(1000);
                double idle = (DateTime.UtcNow.Ticks - beat) / 1e7;
                if (idle > 10 && !told)
                {
                    told = true;
                    try
                    {
                        string f = Path.Combine(KSPUtil.ApplicationRootPath, "GameData/KerbalCosmos/watchdog.log");
                        long ws = 0; try { ws = System.Diagnostics.Process.GetCurrentProcess().WorkingSet64; } catch (Exception) { }
                        File.AppendAllText(f, DateTime.Now.ToString("s") + " main thread stopped for " + idle.ToString("0") + " s, last seen in: " + Crumb +
                                              ", memory " + (ws / 1048576) + " MB (managed " + (GC.GetTotalMemory(false) / 1048576) + " MB), KC quads " + KCGround.QuadSummary() + "\r\n");
                    }
                    catch (Exception) { }
                }
                if (idle < 2) told = false;
            }
        }

        // ---- patched conics
        [ThreadStatic] static int depth;
        static bool CalculatePatch(Orbit p, Orbit next, double start, PatchedConics.SolverParameters pars, CelestialBody target)
        {
            if (depth > 0) return PatchedConics._CalculatePatch(p, next, start, pars, target);   // called back into: stock maths
            depth++;
            try
            {
                CelestialBody rb = p.referenceBody; if (double.IsNaN(p.semiMajorAxis) || double.IsNaN(p.eccentricity)) { p.activePatch = true; p.nextPatch = next; p.StartUT = start; p.EndUT = double.PositiveInfinity; p.UTsoi = -1; p.patchEndTransition = Orbit.PatchTransitionType.FINAL; return false; }      // (a saved orbit that is none: nothing to look ahead for)
                if (rb != null && ((KCProxies.CruiseOn && ReferenceEquals(rb, KCProxies.Star)) || (Planetarium.fetch != null && rb == Planetarium.fetch.Sun && p.getRelativePositionAtUT(start).magnitude > 3e16)))
                {
                    // between the stars there is nothing to meet: one path that goes on for ever (the cruise handles this space)
                    p.activePatch = true; p.nextPatch = next; p.closestEncounterLevel = Orbit.EncounterSolutionLevel.NONE; p.numClosePoints = 0;
                    p.StartUT = start; p.UTsoi = -1;
                    if (p.eccentricity < 1) p.EndUT = start + p.period;
                    else { p.FEVp = Math.Acos(-1.0 / p.eccentricity); p.SEVp = -p.FEVp; p.EndUT = double.PositiveInfinity; p.UTsoi = double.PositiveInfinity; }
                    p.patchEndTransition = Orbit.PatchTransitionType.FINAL;
                    return false;
                }
                bool r = orig(p, next, start, pars, target);
                if (p.patchEndTransition == Orbit.PatchTransitionType.ESCAPE && rb != null && rb.bodyName != null && (rb.bodyName == KCProxies.STAR || rb.bodyName == "KCR_Galaxy"))
                {
                    p.patchEndTransition = Orbit.PatchTransitionType.FINAL;          // no orbit around the Sun from another star
                    p.EndUT = p.eccentricity < 1 ? start + p.period : p.EndUT;
                    return false;
                }
                return r;
            }
            catch (Exception) { return false; }
            finally { depth--; }
        }

        // ---- a craft that falls straight at the middle of a body, or stands still, has an orbit without width: KSP divides nothing by nothing,
        // writes thousands of lines "dT is NaN" and deletes the craft when it goes on rails (or is loaded). It gets a sideways speed of a
        // hundred thousandth of the speed of a round orbit there (some cm a second), in its orbit only: physics does not feel it.
        public static void SwingPrefix(Vector3d pos, ref Vector3d vel, CelestialBody refBody)
        {
            if (ReferenceEquals(refBody, null)) return; double r2 = pos.sqrMagnitude, mu = refBody.gravParameter, h2 = Vector3d.Cross(pos, vel).sqrMagnitude, least = 1e-10 * mu * Math.Sqrt(r2); if (!(h2 < least) || !(r2 > 0) || !(mu > 0)) return;
            Vector3d side = Vector3d.Cross(Math.Abs(pos.z) < 0.9 * Math.Sqrt(r2) ? new Vector3d(0, 0, 1) : new Vector3d(1, 0, 0), pos).normalized; vel += side * (Math.Sqrt(1.1 * least / r2) * (Vector3d.Dot(vel, side) < 0 ? -1 : 1));
        }
        // ---- Kepler (same iteration as KSP's, limited)
        public static bool StdPrefix(double M, double ecc, double maxError, ref double __result)
        {
            double E = M + ecc * Math.Sin(M) + 0.5 * ecc * ecc * Math.Sin(2.0 * M);
            for (int i = 0; i < 60; i++)
            {
                double d = (M - (E - ecc * Math.Sin(E))) / (1.0 - ecc * Math.Cos(E));
                E += d;
                if (double.IsNaN(d) || Math.Abs(d) <= Math.Max(maxError, Math.Abs(E) * 1e-15)) break;
            }
            __result = E;
            return false;
        }
        public static bool HypPrefix(double M, double ecc, double maxError, ref double __result)
        {
            if (double.IsInfinity(M)) { __result = M; return false; }                            // (an orbit that goes on for ever: KSP draws it up to near its end; no number here filled the log, a hundred lines a frame)
            double x = 2.0 * M / ecc, H = (x < 0 ? -1.0 : 1.0) * Math.Log(Math.Sqrt(x * x + 1.0) + Math.Abs(x));
            for (int i = 0; i < 100; i++)
            {
                double d = (ecc * Math.Sinh(H) - H - M) / (ecc * Math.Cosh(H) - 1.0);
                H -= d;
                if (double.IsNaN(d) || Math.Abs(d) <= Math.Max(maxError, Math.Abs(H) * 1e-15)) break;
            }
            __result = H;
            return false;
        }
    }

    /// <summary>A class of another mod by its full name, or null: looked up once. (Harmony's search for one that is not installed goes through
    /// every class of every mod, each time: a system took 80 ms longer to become real because PlanetShine was missing.)</summary>
    public static class KCMods
    {
        static readonly Dictionary<string, Type> known = new Dictionary<string, Type>();
        public static Type Find(string full)
        {
            Type t; if (known.TryGetValue(full, out t)) return t; foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies()) try { t = a.GetType(full, false); if (t != null) break; } catch (Exception) { } known[full] = t; return t;
        }
    }

    /// <summary>KSP takes a part to be on the ground until Unity reports that it has left what it touched, and Unity reports
    /// nothing when that is removed (a rock, a piece of ground made anew). The craft then counts as landed in flight: no time
    /// warp ("moving over terrain"), no saving, no orbit. Told at once here, and looked after for whatever else does it.</summary>
    [KSPAddon(KSPAddon.Startup.Flight, false)]
    public class KCContacts : MonoBehaviour
    {
        float next; readonly Dictionary<Vessel, int> seen = new Dictionary<Vessel, int>();
        public static void Gone(Collider c)
        {
            if (c == null || FlightGlobals.fetch == null) return;
            foreach (Vessel v in FlightGlobals.VesselsLoaded)
            {
                if (v == null || v.packed || v.GroundContacts == null || v.GroundContacts.Count == 0) continue;
                foreach (Part p in v.GroundContacts.ToArray()) if (p != null && p.currentCollisions != null && p.currentCollisions.ContainsKey(c)) p.ResetCollisions();
            }
        }
        void Update()
        {
            if (Time.unscaledTime < next) return; next = Time.unscaledTime + 0.5f; if (FlightGlobals.fetch == null) return;
            foreach (Vessel v in FlightGlobals.VesselsLoaded)
            {
                if (v == null) continue; int n = 0;
                if (!v.packed && v.Landed && !v.permanentGroundContact && v.parts != null)
                {
                    // the ground (or a building, a rock: whatever is below) is farther away than the craft is large, and it moves
                    double size = 15 + v.vesselSize.magnitude, h = v.heightFromTerrain >= 0 ? v.heightFromTerrain : v.altitude > 12000 ? v.altitude : 0;
                    if (h > size && v.srfSpeed > 0.5) { seen.TryGetValue(v, out n); n++; }
                }
                if (n >= 3)
                {
                    n = 0; int k = 0; foreach (Part p in v.parts) if (p != null && p.GroundContact && !p.PermanentGroundContact) { p.ResetCollisions(); k++; }
                    Debug.Log("[KerbalCosmos.Safety] " + v.vesselName + " counted as landed " + v.heightFromTerrain.ToString("0") + " m up: " + k + " parts let go of the ground");
                }
                if (n > 0) seen[v] = n; else seen.Remove(v);
            }
        }
    }
}
