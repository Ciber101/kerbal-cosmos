// KerbalCosmos: between the stars. KSP's own orbits end with the pull of a star; beyond its planets a craft on its way out is
// taken over here:
//  * Its place and velocity live in the universe (KCNav: parsecs, parsecs a year, in the frame where the galaxies stand
//    still) and move under the pull of the galaxy and of the star it leaves or comes to, at any rate of the universe clock.
//  * For KSP the craft floats beside a "ghost", the bound star without mass, light or body, that moves along with the stars
//    around (the galaxy's disc). So the speed on the navball, prograde and burns are relative to the stars nearby, engines
//    and physics work as always, and the view, the sky and the craft are where the craft really is.
//  * What KSP does to the craft (engines, also on rails with mods that can) goes into its real motion, every frame.
//  * Coming within a system's planets the star is bound (KCProxies) and the craft goes on around it on the same trajectory;
//    the same at the Sun. Leaving works the same way round.
//  * Craft left between the stars while another one is flown (or a system is bound) drift on by themselves: kept in the
//    saved game with their motion, listed in the fleet, and back under control from there.
using System;
using System.Collections.Generic;
using UnityEngine;

namespace KerbalCosmos
{
    public static partial class KCProxies
    {
        public static bool CruiseOn;
        /// <summary>The craft between the stars (still frame).</summary>
        public static KCNav.State Craft; public static readonly KCNav.Field Pull = new KCNav.Field();
        /// <summary>The craft it is: the active one while it is out here.</summary>
        public static Vessel Lead { get; private set; }
        static double lastOffset = double.NaN;
        static uint leadPid; static Vector3d gO, gl, gv; static readonly Orbit given = new Orbit(); static bool wasRails, fresh; static double lastUT = double.NaN; static float nextHost, nextLeave; static Vector3d side = new Vector3d(1, 0, 0);
        const double MS_PCYR = YEAR_S / PCM, GHOST_R = 1e10, GHOST_MU = 1e6, GHOST_SOI = 1e15;      // (this little pull keeps KSP's orbits exact to millimetres from a crawl to the speed of light)
        static KCTime.Path leftStar; static double leftGm; static long leftKey = -1;               // the star it came from

        /// <summary>Its velocity relative to the stars around it, pc a year (what the navball shows).</summary>
        public static Vector3d CruiseVel { get { return Craft.v - gv; } }
        public static Vector3d AroundVel { get { return gv; } }
        /// <summary>The craft's place, pc from the Sun now.</summary>
        public static void CraftSun(out Vector3d O, out Vector3d l) { O = Craft.O; l = Craft.l + KCTime.Shift; }

        /// <summary>How far the craft goes between two times, pc as seen from the Sun.</summary>
        public static Vector3d CruiseDrift(double y0, double y1) { return Craft.v * (y1 - y0) + KCTime.ShiftAt(y1) - KCTime.ShiftAt(y0); }

        // ================================================================ the ghost
        static void Ghost(double UT)
        {
            CelestialBody sun = Planetarium.fetch.Sun; SetPhysics(Star, 1000, GHOST_MU, 1e7);
            Vector3d p = Craft.P + KCTime.Shift, dir = p.magnitude > 1e-9 ? p.normalized : new Vector3d(1, 0, 0), r = ToOrbitFrame(dir * 2e17);
            Vector3d sd = Vector3d.Cross(r, Math.Abs(r.normalized.z) < 0.9 ? new Vector3d(0, 0, 1) : new Vector3d(1, 0, 0)).normalized;
            SetOrbit(Star, sun, r, sd * Math.Sqrt(sun.gravParameter / 2e17), UT);
            Star.sphereOfInfluence = GHOST_SOI; Star.hillSphere = GHOST_SOI;
            Star.bodyDisplayName = "Interstellar space^N"; Star.bodyAdjectiveDisplayName = "Interstellar";
            litBy = -1; PickStars();
            int k = 0; foreach (CelestialBody cb in Pool) { Park(cb, k++, UT); MapLines(cb, false); Hide(cb); Star.orbitingBodies.Remove(cb); }      // (KSP looks for encounters with every child, every frame)
            Hide(Star); MapLines(Star, false);
            KCCam.ProxyStar = Star; KCCam.ProxyBodies.Clear(); KCCam.ProxyBodies.Add(Star); ShowGhost(); Refresh();
        }
        static void ShowGhost() { Vector3d O = gO, l = gl + KCTime.Shift; if (Math.Abs(l.x) > 768 || Math.Abs(l.y) > 768 || Math.Abs(l.z) > 768) { Vector3d g = KCTime.Grid(l); O += g; l -= g; } KCCam.ProxyOriginPc = O; KCCam.ProxyLocalPc = l; }
        // A maneuver node counts its burn from where the ghost stands: while there is one (or it may still be loaded) the ghost keeps its side, else the
        // planned way turns with it
        static bool Planned { get { Vessel v = Lead ?? FlightGlobals.ActiveVessel; return Time.timeSinceLevelLoad < 10 || v != null && v.patchedConicSolver != null && v.patchedConicSolver.maneuverNodes != null && v.patchedConicSolver.maneuverNodes.Count > 0; } }
        /// <summary>The ghost beside the craft: at rest among the stars around, on the side of the nearest star (it lights the craft).</summary>
        static void PutGhost(out Vector3d r, out Vector3d v, bool now = false)
        {
            gv = KCNav.Local(Pull.g, Craft.P, Craft.t); v = (Craft.v - gv) / MS_PCYR;
            if (nearStar.ok) { Vector3d O, l; KCNav.Cosmic(nearStar, Craft.t, out O, out l); Vector3d to = (Craft.O - O) + (Craft.l - l); nearStarPc = to.magnitude; 
                // far from every star it lies outward from the middle of its galaxy: up on the nav ball is then steady (the nearest star is another one every moment on a way round the galaxy)
                Vector3d want = nearStarPc > 0 ? to / nearStarPc : side; if (Pull.g.ok) { Vector3d o = Craft.P - Pull.g.CAt(Craft.t); double f = Math.Max(0, Math.Min(1, (nearStarPc - 0.02) / 0.08)); if (o.magnitude > 1 && f > 0) { want = want * (1 - f) + o.normalized * f; want = want.magnitude > 1e-3 ? want.normalized : o.normalized; } }
                if (now || !Planned) side = now ? want : (side + (want - side) * 0.05).normalized; }
            Vector3d s = side; if (v.sqrMagnitude > 1e-6)                                         // never quite along its way (that orbit has no plane)
            {
                Vector3d u = v.normalized; double c = Vector3d.Dot(s, u); Vector3d x = s - u * c; if (x.magnitude < 0.06) { if (x.magnitude < 1e-6) x = Vector3d.Cross(u, Math.Abs(u.x) < 0.8 ? new Vector3d(1, 0, 0) : new Vector3d(0, 1, 0)); s = (u * c + x.normalized * 0.06).normalized; }
            }
            side = s; r = side * GHOST_R; gO = Craft.O; gl = Craft.l - r / PCM;
            if (v.sqrMagnitude < 1e-4) v += Vector3d.Cross(side, Math.Abs(side.x) < 0.8 ? new Vector3d(1, 0, 0) : new Vector3d(0, 1, 0)).normalized * 0.01;      // at rest: an orbit without any swing is no orbit (KSP deletes the craft)
        }
        static void PutOrbit(Vessel v, CelestialBody body, Vector3d rEq, Vector3d vEq, double UT)
        {
            v.orbit.UpdateFromStateVectors(ToOrbitFrame(rEq), ToOrbitFrame(vEq), body, UT);
            if (v.orbitDriver.updateMode != OrbitDriver.UpdateMode.UPDATE) v.orbitDriver.SetOrbitMode(OrbitDriver.UpdateMode.UPDATE);
            v.orbitDriver.updateFromParameters();
        }
        /// <summary>A vessel's place (m) and velocity (m/s) from its body, equatorial axes.</summary>
        static void Rel(Vessel v, double UT, out Vector3d r, out Vector3d vel)
        {
            r = KCCam.EqFromRelDir(v.orbit.getRelativePositionAtUT(UT).xzy); vel = KCCam.EqFromRelDir(v.orbit.getOrbitalVelocityAtUT(UT).xzy);
        }
        // the orbit the craft was given: what its velocity differs from it by, an engine did
        static void Given(Vector3d r, Vector3d v, double UT) { given.UpdateFromStateVectors(ToOrbitFrame(r), ToOrbitFrame(v), Star, UT); }
        static bool AtGhost(Vessel v) { return v != null && v.orbit != null && v.orbit.referenceBody == Star; }

        // ---- the active craft into another orbit. KSP takes the craft to the body (it was up to 1e10 m away from the middle of KSP's
        // world for some frames, where its parts, the camera and the light jump about). Here the craft stays where it is and the body,
        // and with it everything else, comes to it: nothing near the craft moves, and what flies beside it stays beside it.
        static readonly System.Reflection.MethodInfo mPrep = HarmonyLib.AccessTools.Method(typeof(FlightGlobals), "PrepForOrbitSet"), mPost = HarmonyLib.AccessTools.Method(typeof(FlightGlobals), "PostOrbitSet");
        /// <summary>Where a craft on rails is in KSP's world, metres (its centre of mass, which is what an orbit moves).</summary>
        static Vector3d Middle(Vessel v) { Transform t = v.vesselTransform != null ? v.vesselTransform : v.transform; return (Vector3d)t.position + (QuaternionD)t.rotation * (Vector3d)v.localCoM; }
        static void PutActive(Vessel v, CelestialBody to, Vector3d rEq, Vector3d vEq, double UT)
        {
            CelestialBody was = v.orbit.referenceBody; float throttle = v.ctrlState.mainThrottle; if (!v.packed) v.GoOnRails(); v.ctrlState.mainThrottle = throttle;
            FlightGlobals.currentMainBody = to; mPrep.Invoke(FlightGlobals.fetch, null); Vector3d at = Middle(v);
            v.orbit.UpdateFromStateVectors(ToOrbitFrame(rEq), ToOrbitFrame(vEq), to, UT); if (v.orbitDriver.updateMode != OrbitDriver.UpdateMode.UPDATE) v.orbitDriver.SetOrbitMode(OrbitDriver.UpdateMode.UPDATE);
            to.position = at - KCCam.RelDirFromEq(rEq); mPost.Invoke(FlightGlobals.fetch, new object[] { was }); Planetarium.fetch.UpdateCBs();
            foreach (Vessel o in FlightGlobals.Vessels) if (o != null && o != v && !o.loaded && o.LandedOrSplashed && o.mainBody != null) { o.SetPosition(o.mainBody.GetWorldSurfacePosition(o.latitude, o.longitude, o.altitude)); o.CoMD = o.mainBody.GetWorldSurfacePosition(o.latitude, o.longitude, o.altitude); o.CoM = o.CoMD; }      // (those in orbit are moved by KSP in the next step, those on the ground by nobody)
            FlightGlobals.fetch.CancelInvoke("disableOverride"); FlightGlobals.overrideOrbit = false; OrbitPhysicsManager.HoldVesselUnpack(5);      // (all is in its place: no need to keep the craft on rails for two seconds)
        }
        /// <summary>The craft to another body's frame, on the given trajectory (metres, m/s, equatorial axes from that body),
        /// and the craft that fly with it.</summary>
        static void Transfer(Vessel v, CelestialBody to, Vector3d r, Vector3d vel, List<KeyValuePair<Vessel, Vector3d[]>> with)
        {
            double UT = Planetarium.GetUniversalTime(); KCSafety.TraceFor(20f, "change of frame"); PutActive(v, to, r, vel, UT);
            if (with != null) foreach (var k in with) if (k.Key != null && k.Key != v) PutOrbit(k.Key, to, r + k.Value[0], vel + k.Value[1], UT);
            FocusMap(v);
        }
        static List<KeyValuePair<Vessel, Vector3d[]>> Company(Vessel v, double UT, double within)
        {
            var l = new List<KeyValuePair<Vessel, Vector3d[]>>(); if (FlightGlobals.Vessels == null) return l; Vector3d r, w, a, b; Rel(v, UT, out r, out w);
            foreach (Vessel o in FlightGlobals.Vessels)
                if (o != null && o != v && o.orbit != null && o.orbit.referenceBody == v.orbit.referenceBody && !o.LandedOrSplashed) { Rel(o, UT, out a, out b); if ((a - r).magnitude < within) l.Add(new KeyValuePair<Vessel, Vector3d[]>(o, new[] { a - r, b - w })); }
            return l;
        }
        public static void FocusMap(Vessel v)
        {
            try { if (PlanetariumCamera.fetch != null && v != null && v.mapObject != null && PlanetariumCamera.fetch.target != v.mapObject) PlanetariumCamera.fetch.SetTarget(v.mapObject); } catch (Exception) { }
        }

        // ================================================================ out and in
        /// <summary>The craft is on its own: from here on it moves in the universe. s: its state (still frame, now).</summary>
        public static bool StartCruise(Vessel v, KCNav.State s, string why, bool quiet = false)
        {
            if (v == null || !Find() || Planetarium.fetch == null) return false; double UT = Planetarium.GetUniversalTime();
            try
            {
                bool cam = KCCam.Active; Vector3d cO = Vector3d.zero, cl = cO; if (cam && KCCam.TryGetLocalPc(out cl)) cO = KCCam.OriginPc;
                var with = Company(v, UT, 3e6); bool same = AtGhost(v) && CruiseOn;
                if (CruiseOn && !same) SetAdrift(v);
                if (Bound != null) { foreach (var k in with) with_.Add(k.Key); try { ParkCraft(); Unbind(true); } finally { with_.Clear(); } }
                ParkGalaxy(UT);
                Craft = s; CruiseOn = true; Lead = v; leadPid = v.persistentId; Hosts(s.P); nextHost = 0; litBy = -1; PickStars();
                Vector3d r, vel; PutGhost(out r, out vel, true); Ghost(UT); Transfer(v, Star, r, vel, with); Given(r, vel, UT); wasRails = true; lastUT = UT;
                KCVisuals.Set(new List<KCVisuals.Entry>());
                if (cam) KCCam.PlaceAt(cO, cl);
                Debug.Log("[KerbalCosmos.Cruise] start (" + why + "): " + V(s.P) + " pc, " + (CruiseVel.magnitude / KCNav.KMS).ToString("0.##") + " km/s among the stars" + (with.Count > 0 ? ", with " + with.Count + " more craft" : ""));
                if (!quiet) ScreenMessages.PostScreenMessage(why + ". The universe clock (bottom left) takes you across the years; in the map, zoom out for the galaxy.", 8f);
                return true;
            }
            catch (Exception e) { Debug.LogError("[KerbalCosmos.Cruise] start failed: " + e); CruiseOn = false; return false; }
        }

        /// <summary>A star's (or the Sun's) state in the still frame: place, velocity.</summary>
        static void StarState(KCTime.Path p, bool sun, double t, out Vector3d O, out Vector3d l, out Vector3d v)
        {
            if (sun) { O = Vector3d.zero; l = -KCTime.ShiftAt(t); v = KCNav.SunVel(t); return; }
            KCNav.Cosmic(p, t, out O, out l); v = p.VelocityAt(t) + KCNav.SunVel(t);
        }
        /// <summary>The bound star, or the Sun, in the still frame now.</summary>
        public static void StarNow(bool bound, out Vector3d O, out Vector3d l, out Vector3d v) { StarState(BoundPath, !bound, KCTime.Years, out O, out l, out v); }
        public static void StarAt(bool bound, double t, out Vector3d O, out Vector3d l, out Vector3d v) { StarState(BoundPath, !bound, t, out O, out l, out v); }
        /// <summary>A craft of a system as seen in the universe.</summary>
        public static KCNav.State StateOf(Vessel v)
        {
            double t = KCTime.Years; if (CruiseOn && v == Lead) return Craft; Vector3d r, w, O, l, sv; Vector3d eq = Vector3d.zero, ev = eq; Orbit o = v.orbit; double UT = Planetarium.GetUniversalTime(); CelestialBody b = o != null ? o.referenceBody : null;
            if (b != null) { Rel(v, UT, out eq, out ev); if (v.LandedOrSplashed) ev = Vector3d.zero; }
            for (int k = 0; k < 6 && b != null && b != Star && b != Planetarium.fetch.Sun && b.orbit != null; k++) { r = KCCam.EqFromRelDir(b.orbit.getRelativePositionAtUT(UT).xzy); w = KCCam.EqFromRelDir(b.orbit.getOrbitalVelocityAtUT(UT).xzy); eq += r; ev += w; b = b.orbit.referenceBody; }
            bool bound = b == Star && Bound != null; StarState(BoundPath, !bound, t, out O, out l, out sv);
            return new KCNav.State { O = O, l = l + eq / PCM, v = sv + ev * MS_PCYR, t = t };
        }

        /// <summary>How far out KSP's own orbits are used around a star: past its outermost planet (metres).</summary>
        public static double EdgeOf(KCPlanets.Sys s)
        {
            double a = 0; if (s != null) foreach (KCPlanets.Body b in s.bodies) if (b.parent == null) a = Math.Max(a, b.a * (1 + b.e)); return Math.Max(100, Math.Min(400, 1.5 * a)) * AU;
        }
        static double homeEdge;
        public static double HomeEdge()
        {
            if (homeEdge > 0) return homeEdge; double a = 0; CelestialBody sun = Planetarium.fetch != null ? Planetarium.fetch.Sun : null; if (sun == null) return 100 * AU;
            foreach (CelestialBody b in sun.orbitingBodies) if (b != null && b != Star && b != Galaxy && b.orbit != null && b.orbit.semiMajorAxis < 1e15) a = Math.Max(a, b.orbit.semiMajorAxis * (1 + b.orbit.eccentricity));
            return homeEdge = Math.Max(60 * AU, Math.Min(400 * AU, 1.5 * a));
        }

        /// <summary>A craft on its way out of a system: past the planets and faster than the star can hold.</summary>
        static void CheckLeave(Vessel v)
        {
            if (KCWarp.On || Time.unscaledTime < nextLeave) return; nextLeave = Time.unscaledTime + 0.5f; if (v == null || v.orbit == null || v.LandedOrSplashed || !Find()) return;
            CelestialBody rb = v.orbit.referenceBody; bool sun = rb == Planetarium.fetch.Sun, star = rb == Star && Bound != null; if (!sun && !star) return;
            Vector3d r, w; Rel(v, Planetarium.GetUniversalTime(), out r, out w); double d = r.magnitude, edge = sun ? HomeEdge() : Math.Min(EdgeOf(Bound), 0.5 * Star.sphereOfInfluence);
            bool free = 0.5 * w.sqrMagnitude > rb.gravParameter / d, outward = Vector3d.Dot(r, w) > 0;
            if (!(outward && ((free && d > edge) || d > (sun ? 0.9 * PCM : 0.8 * Star.sphereOfInfluence)))) return;
            Leave(v, false);
        }
        /// <summary>The universe clock runs while the craft is on its way out of its star's system with nothing more to meet there:
        /// no need to wait for the last planet's orbit, it is between the stars from here on.</summary>
        public static bool LeaveNow(Vessel v) { return CanLeave(v) && Leave(v, false); }
        /// <summary>It is on its way out of its star's system, with nothing more to meet there.</summary>
        public static bool CanLeave(Vessel v)
        {
            if (CruiseOn || KCWarp.On || v == null || v.orbit == null || v.LandedOrSplashed || !Find()) return false; CelestialBody rb = v.orbit.referenceBody; bool sun = rb == Planetarium.fetch.Sun; if (!sun && !(rb == Star && Bound != null)) return false;
            Orbit o = v.orbit; double UT = Planetarium.GetUniversalTime(); Vector3d r, w; Rel(v, UT, out r, out w); if (0.5 * w.sqrMagnitude <= rb.gravParameter / r.magnitude * 1.000001 || (o.patchEndTransition == Orbit.PatchTransitionType.ENCOUNTER && o.EndUT > UT)) return false;
            return Vector3d.Dot(r, w) > 0 || o.PeR > 3 * rb.Radius;                       // (still on its way in: round the star and out again)
        }
        /// <summary>Out of the system it is in, on the trajectory it has.</summary>
        public static bool Leave(Vessel v, bool quiet)
        {
            bool star = v.orbit.referenceBody == Star || Pool.Contains(v.orbit.referenceBody); string name = star ? KCNames.Star(Bound.starName) : "the Solar System"; KCNav.State s = StateOf(v); Vector3d r, w;
            // still on its way in: the clock goes on to where it has come out on the other side. (It ran for millions of years, and the craft stayed at its star)
            if (v.orbit.referenceBody == (star ? Star : Planetarium.fetch.Sun)) { Rel(v, Planetarium.GetUniversalTime(), out r, out w); KCNav.State e; if (Vector3d.Dot(r, w) < 0) { if (!KCMap.WayOut(v, out e) || !(e.t >= s.t)) return false; KCTime.Offset += (e.t - s.t) * YEAR_S; e.t = KCTime.Years; s = e; } }
            leftStar = star ? BoundPath : new KCTime.Path(); leftKey = star ? Bound.key : KCCatalog.SolIndex; leftGm = KCNav.GPC * (star ? Bound.massSol : 1);
            return StartCruise(v, s, "Leaving " + name, quiet);
        }

        static float nextArrive, nextReport;
        /// <summary>Near enough to a star for its planets to matter? On the way to it, or put there by the warp drive (not on the way out:
        /// the partner of the star just left is as near).</summary>
        static bool CheckArrive()
        {
            double t = Craft.t; Vector3d O, l, w; StarState(new KCTime.Path(), true, t, out O, out l, out w); Vector3d rel = (Craft.O - O) + (Craft.l - l); double d = rel.magnitude * PCM; bool carried = KCWarp.On || !KCWarp.Rested;
            if (d < 0.95 * HomeEdge() && (Vector3d.Dot(rel, Craft.v - w) < 0 || (carried && leftKey != KCCatalog.SolIndex && d < 0.8 * HomeEdge()))) { ArriveSol(rel, Craft.v - w); return true; }
            if (!nearStar.ok || nearKey < 0 || nearKey == KCCatalog.SolIndex || nearStarPc > 0.02) return false;
            StarState(nearStar, false, t, out O, out l, out w); rel = (Craft.O - O) + (Craft.l - l); d = rel.magnitude * PCM;
            KCPlanets.Sys s = KCPlanets.Get(nearKey); if (s == null) return false; if (nearKey != leftKey) Prepare(s); double edge = EdgeOf(s);
            if (d > 0.95 * edge || (Vector3d.Dot(rel, Craft.v - w) > 0 && !(carried && nearKey != leftKey && d < 0.8 * edge))) return false;
            Arrive(s, rel, Craft.v - w); return true;
        }
        static void Arrive(KCPlanets.Sys s, Vector3d rel, Vector3d vel)
        {
            Vessel v = Lead; double UT = Planetarium.GetUniversalTime(); Vector3d r = rel * PCM, w = vel / MS_PCYR; bool cam = KCCam.Active; Vector3d cO = Vector3d.zero, cl = cO; if (cam && KCCam.TryGetLocalPc(out cl)) cO = KCCam.OriginPc;
            Debug.Log("[KerbalCosmos.Cruise] arriving at " + s.starName + ", " + (r.magnitude / AU).ToString("0") + " AU out, " + (w.magnitude / 1000).ToString("0.#") + " km/s");
            var with = Company(v, UT, 3e6); KCTime.Rate = 0; CruiseOn = false; Switch(s);
            if (Bound != s) { Debug.LogError("[KerbalCosmos.Cruise] bind failed, cruise continues"); CruiseOn = true; Ghost(UT); Vector3d a, b; PutGhost(out a, out b); Transfer(v, Star, a, b, with); return; }
            Transfer(v, Star, r, w, with); if (cam) KCCam.PlaceAt(cO, cl); CruiseInfo = ""; KCWarp.Changed();
            ScreenMessages.PostScreenMessage("Arriving at " + KCNames.Star(s.starName) + ": " + (r.magnitude / AU).ToString("#,0") + " AU out, " + (w.magnitude / 1000).ToString("#,0.#") + " km/s" + (s.bodies.Count > 0 ? ", " + s.bodies.FindAll(b => b.parent == null).Count + " planets" : ", no planets"), 8f);
        }
        static void ArriveSol(Vector3d rel, Vector3d vel)
        {
            Vessel v = Lead; double UT = Planetarium.GetUniversalTime(); bool cam = KCCam.Active; Vector3d cO = Vector3d.zero, cl = cO; if (cam && KCCam.TryGetLocalPc(out cl)) cO = KCCam.OriginPc;
            Debug.Log("[KerbalCosmos.Cruise] arriving home, " + (rel.magnitude * PCM / AU).ToString("0") + " AU from the Sun"); var with = Company(v, UT, 3e6);
            KCTime.Rate = 0; CruiseOn = false; Unbind(true); Transfer(v, Planetarium.fetch.Sun, rel * PCM, vel / MS_PCYR, with); if (cam) KCCam.PlaceAt(cO, cl); CruiseInfo = ""; KCWarp.Changed();
            ScreenMessages.PostScreenMessage("Back in the Solar System", 6f);
        }

        // ================================================================ every frame
        public static string CruiseInfo = "";
        /// <summary>Once a frame, after the clock has moved: everything that is bound to a star or drifts between them follows.</summary>
        public static void Follow()
        {
            if (Planetarium.fetch == null || FlightGlobals.Bodies == null) return;
            if (CruiseOn) { CruiseUpdate(); return; }
            MoveBound(); if (HighLogic.LoadedSceneIsFlight && FlightGlobals.ready) CheckLeave(FlightGlobals.ActiveVessel);
        }
        static Vessel FindLead()
        {
            Vessel a = FlightGlobals.ActiveVessel; if (AtGhost(a)) return a; Vessel any = null; if (FlightGlobals.Vessels != null) foreach (Vessel v in FlightGlobals.Vessels) if (AtGhost(v)) { if (v.persistentId == leadPid) return v; any = any ?? v; }
            return any;
        }
        static void TakeBack(Vessel v, double UT)
        {
            string at = v.orbit != null && v.orbit.referenceBody != null ? v.orbit.referenceBody.bodyName : "nothing"; Vector3d r, w; PutGhost(out r, out w); if (TimeWarp.CurrentRateIndex > 0 && TimeWarp.CurrentRate > 1e9) TimeWarp.SetRate(0, true, false);
            PutActive(v, Star, r, w, UT); Given(r, w, UT); wasRails = true; fresh = false; Debug.Log("[KerbalCosmos.Cruise] KSP had put " + v.vesselName + " at " + at + ": back among the stars");
        }
        /// <summary>The craft leaves for a planet or star by itself (Alt+O): no longer ours.</summary>
        public static void LetGo(Vessel v) { if (CruiseOn && v != null && v.persistentId == leadPid) leadPid = 0; }
        static void CruiseUpdate()
        {
            if (!Find()) return; double UT = Planetarium.GetUniversalTime(), now = KCTime.Years; Vessel v = FindLead(), act = FlightGlobals.ActiveVessel;
            // KSP has given it to some other body (at a billion times warp it is past every border within one step): it is out here all the same.
            // It once came out at the Sun like that, a galaxy away from where it was
            if (act != null && FlightGlobals.ready && HighLogic.LoadedSceneIsFlight && !AtGhost(act) && act.persistentId == leadPid && !act.LandedOrSplashed && act.state != Vessel.State.DEAD) { TakeBack(act, UT); v = act; }
            if (v != null && act != null && FlightGlobals.ready && HighLogic.LoadedSceneIsFlight && !AtGhost(act))      // a game goes on with a craft at home or at a star: those out here drift on by themselves
            {
                Lead = v; SetAdrift(null); CruiseOn = false; CruiseInfo = ""; Drifted(); Unbind(true); return;
            }
            if (v == null)
            {
                if (FlightGlobals.ready && HighLogic.LoadedSceneIsFlight) { Debug.Log("[KerbalCosmos.Cruise] no craft left out here"); CruiseOn = false; Unbind(true); KCTime.Rate = 0; }
                return;
            }
            if (v != Lead && Lead != null && v.persistentId != leadPid && lastUT == lastUT)       // another craft of the group is flown now
            {
                Vector3d a, b; Rel(v, UT, out a, out b); Craft.l = gl + a / PCM; Craft.O = gO; Craft.v = gv + b * MS_PCYR; Given(a, b, UT);
            }
            Lead = v; leadPid = v.persistentId; if (!FlightGlobals.ready && v.loaded) return;
            Vector3d r, w; Rel(v, UT, out r, out w); if (double.IsNaN(r.x) || double.IsNaN(w.x)) return; double dt = now - Craft.t, dUT = double.IsNaN(lastUT) ? 0 : (UT - lastUT) / YEAR_S; lastUT = UT;
            bool rails = v.packed || !v.loaded, jump = lastOffset == lastOffset && KCTime.Offset != lastOffset || dUT == 0 && Math.Abs(dt) > 1e-7; lastOffset = KCTime.Offset; if (!jump) dt = dUT;       // jump: the universe clock runs ahead of KSP's (years as a number are too coarse to tell after some thousand of them: engines were dead for good)
            if (Time.unscaledTime > nextHost || KCTime.Rate > 1e5 * YEAR_S || KCWarp.Speed > 1e3) { nextHost = Time.unscaledTime + 0.5f; Hosts(Craft.P); PickStars(); }
            if (jump && !rails) { v.GoOnRails(); rails = true; wasRails = false; }                   // engines and collisions cannot run at thousands of years a second
            if (jump) OrbitPhysicsManager.HoldVesselUnpack(3);
            Vector3d warp = KCWarp.Shift(v, KCTime.Dt);                                            // a warp drive moves the space the craft is in (pc this frame)
            if (rails)
            {
                // what an engine did on rails (or before the craft went on them) is in KSP's velocity
                if (!wasRails) { Craft.O = gO; Craft.l = gl + gv * dUT + r / PCM; Craft.v = gv + w * MS_PCYR; }
                else if (!fresh) { Vector3d dv = w - KCCam.EqFromRelDir(given.getOrbitalVelocityAtUT(UT).xzy); if (dv.sqrMagnitude > 1e-10 + 1e-20 * w.sqrMagnitude && dv.magnitude < 1e6) Craft.v += dv * MS_PCYR; }
                Vector3d push = KCThrust.Burn(v, dUT * YEAR_S, jump); if (push.sqrMagnitude > 0) Craft.v += KCCam.EqFromRelDir(push) * MS_PCYR;
                double left = KCNav.Step(ref Craft, wasRails ? dt : dt - dUT, Pull, dt < 0 ? 40000 : 400); if (left > 0) { KCTime.Offset -= left * YEAR_S; lastOffset = KCTime.Offset; now = KCTime.Years; }      // (round and round close to a star: the clock runs no faster than that can be followed)
                Craft.l += warp; Craft.t = now;
                var with = Company(v, UT, 1e12); PutGhost(out r, out w); if (v == FlightGlobals.ActiveVessel) Star.position = Middle(v) - KCCam.RelDirFromEq(r); PutOrbit(v, Star, r, w, UT); Given(r, w, UT);
                foreach (var k in with) { bool beside = k.Value[0].sqrMagnitude < 9e6 && k.Value[1].sqrMagnitude < 4;      // (a kerbal outside, a craft about to dock: in the years of the universe clock a millimetre a second would take them millions of km away)
                    Vector3d a = k.Value[0] + (beside ? Vector3d.zero : k.Value[1] * ((dt - dUT) * YEAR_S)) - warp * PCM; if (a.magnitude > 5e12) SetAdrift(k.Key, a, k.Value[1]); else PutOrbit(k.Key, Star, r + a, w + k.Value[1], UT); }
                wasRails = true; fresh = false;
            }
            else if (fresh)                                                                       // loaded in physics: from the saved place
            {
                Craft.t = now; PutGhost(out r, out w); fresh = false; if (v == FlightGlobals.ActiveVessel) Star.position = Middle(v) - KCCam.RelDirFromEq(r); PutOrbit(v, Star, r, w, UT); Given(r, w, UT);
            }
            else
            {
                gl += gv * dUT + warp; Craft.O = gO; Craft.l = gl + r / PCM; Craft.v = gv + w * MS_PCYR; Craft.t = now; wasRails = false;
            }
            Tidy(ref Craft.O, ref Craft.l); ShowGhost();
            if (Time.unscaledTime > nextReport) { nextReport = Time.unscaledTime + 0.15f; Report(); } if (Time.unscaledTime > nextArrive && FlightGlobals.ready) { nextArrive = Time.unscaledTime + (KCTime.Rate != 0 || KCWarp.On ? 0f : 0.25f); CheckArrive(); }
        }
        static void Hosts(Vector3d p) { Pull.g = KCNav.Puller(p); Pull.near = KCNav.Near(p, p); }
        static void Tidy(ref Vector3d O, ref Vector3d l) { if (Math.Abs(l.x) < 768 && Math.Abs(l.y) < 768 && Math.Abs(l.z) < 768) return; Vector3d g = KCTime.Grid(l); O += g; l -= g; }
        static double nearStarPc = double.MaxValue; static string nearStarName; static double nearStarL = 1, nearStarT = 5772; static Vector3d nearStarDir;
        /// <summary>The nearest star to the craft between the stars: how far now, its name.</summary>
        public static double NearestStarPc { get { return nearStarPc; } }
        /// <summary>How fast it goes past it, pc a year.</summary>
        public static double NearestStarSpeed { get { return nearStar.ok ? (Craft.v - nearStar.VelocityAt(Craft.t) - KCNav.SunVel(Craft.t)).magnitude : 0; } }
        /// <summary>Where it is from the craft (a direction).</summary>
        public static Vector3d NearestStarWay { get { if (!nearStar.ok) return Vector3d.zero; Vector3d O, l; KCNav.Cosmic(nearStar, Craft.t, out O, out l); return ((O - Craft.O) + (l - Craft.l)).normalized; } }
        public static long NearestStarKey { get { return nearKey; } }
        public static string NearestStarName { get { return nearStarName; } }
        // The stars known near the craft: the Sun, the one it left, its target, those it will pass (KCMap) and the nearest one drawn.
        // Those it is near pull on it (KCNav.Star). The nearest lights it: the ghost stands where that star is seen, as bright as the
        // star would light a system, and a glimmer in between.
        static void PickStars()
        {
            Pull.n = 0; nearStarPc = double.MaxValue; nearStar = new KCTime.Path(); nearKey = -1; KCTime.Path q; double d; long k;
            Feel(KCTime.Path.Star(KCCatalog.SolIndex), KCCatalog.SolIndex); if (leftStar.ok) Feel(leftStar, leftKey, leftGm); if (KCTarget.Any && KCTarget.S.IsStar) Feel(KCTarget.S.path, KCTarget.S.key);
            if (KCStars.NearestStar(out q, out d, out k)) Feel(q, k); List<KCNav.Pass> p = KCMap.PassesAhead; for (int i = 0; i < p.Count; i++) if (Math.Abs(p[i].t - Craft.t) < 2e5) Feel(p[i].star, p[i].key);
            if (nearKey != nameKey) { nameKey = nearKey; nearStarName = NameOf(nearKey); }
            KCPlanets.StarData L; bool known = LookOf(nearKey, out L); nearStarL = known ? L.L : 1; nearStarT = known ? L.teff : 5772;
            double reach = Math.Max(1, Math.Sqrt(nearStarL)), m = nearStarPc * PCM, f = m < 1e15 * reach ? 1 : m > 4e15 * reach ? 0 : (4e15 * reach - m) / (3e15 * reach); float dim = (float)(0.05 + 0.95 * f * f);
            if (Mathf.Abs(dim - litBy) > 0.01f || Math.Abs(nearStarT - litT) > 1) { litBy = dim; litT = nearStarT; KCSuns.SetLight(Star, 1e-12, nearStarT, dim); }
        }
        static void Feel(KCTime.Path p, long key, double gm = 0)
        {
            if (!p.ok || key < 0) return; List<int> many = key < KCCatalog.StarCount ? KCMulti.Stars((int)key) : null; if (many != null) { for (int i = 0; i < many.Count; i++) Feel(KCTime.Path.Comp(many[i]), CompKey(many[i])); return; }      // (a multiple star: its stars one by one)
            Vector3d O, l; KCNav.Cosmic(p, Craft.t, out O, out l); double d = ((Craft.O - O) + (Craft.l - l)).magnitude; if (d < nearStarPc) { nearStarPc = d; nearStar = p; nearKey = key; }
            KCNav.Star s = gm > 0 ? KCNav.Star.Of(p, gm / KCNav.GPC, key) : StarOf(p, key); if (d < 8 * s.reach) Pull.Add(s);
        }
        static long CompKey(int node) { return (2L << 56) | (uint)node; }
        /// <summary>A star and, if it is one of several that go round each other, the others: what pulls on a craft on its way there.</summary>
        public static void AddStar(KCNav.Field f, KCTime.Path p, long key)
        {
            if (!p.ok) return; List<int> many = p.comp >= 0 ? KCMulti.Stars(KCMulti.System(p.comp)) : key >= 0 && key < KCCatalog.StarCount ? KCMulti.Stars((int)key) : null; if (many == null) { f.Add(StarOf(p, key)); return; }
            foreach (int c in many) f.Add(StarOf(KCTime.Path.Comp(c), CompKey(c)));
        }
        static bool LookOf(long key, out KCPlanets.StarData L) { if (key == KCCatalog.SolIndex) { L = new KCPlanets.StarData { name = "the Sun", L = 1, teff = 5772, massSol = 1 }; return true; } if (KCPlanets.LookOf(key, out L)) return true; if ((key >> 56) != 2) return false; int c = (int)(key & 0xFFFFFFFF); L = KCPlanets.DataOf(key, KCMulti.Name(c), KCMulti.AbsMag(c), KCMulti.Teff(c), KCMulti.Kind(c), true, KCTime.Path.Comp(c)); KCPlanets.Seen(key, L); return true; }
        static string NameOf(long key) { KCPlanets.StarData L; return key == KCCatalog.SolIndex ? "the Sun" : LookOf(key, out L) ? KCNames.Star(L.name) : null; }
        /// <summary>A star as it is felt, as heavy as KSP makes it once the craft is there.</summary>
        public static KCNav.Star StarOf(KCTime.Path p, long key) { KCPlanets.StarData L; return KCNav.Star.Of(p, LookOf(key, out L) && L.massSol > 0 ? Math.Max(0.08, L.massSol) : 1, key); }
        static long nearKey = -1, nameKey = -2;
        static KCTime.Path nearStar; static float litBy = -1; static double litT;
        static void Report()
        {
            double v = CruiseVel.magnitude / KCNav.KMS; string near = nearStarName != null && nearStarPc < 300 ? " · " + nearStarName + " " + KCCatalog.Dist(nearStarPc * PCM) : "";
            CruiseInfo = (Pull.g.ok ? HostName(Pull.g) : "Between the galaxies") + " · " + Speed(CruiseVel.magnitude) + (Pull.g.ok && (Craft.P - Pull.g.CAt(Craft.t)).magnitude < 1.5 * Pull.g.R ? " among the stars" : "") + near;
        }
        public static string Speed(double pcyr)
        {
            double k = pcyr / KCNav.KMS, c = pcyr / KCNav.C; return k < 1 ? (k * 1000).ToString("0", IC) + " m/s" : c < 0.01 ? k.ToString(k < 100 ? "0.##" : "#,0", IC) + " km/s" : c < 1000 ? c.ToString("#,0.###", IC) + " c" : c.ToString("#,0", IC) + " c";
        }
        public static string HostName(KCTime.Gal g)
        {
            if (!g.ok) return "between the galaxies"; if (g.home) return "Milky Way";
            for (int i = 0; i < KCCatalog.DsoCount; i++) if (KCCatalog.DKind[i] <= 1 && KCCatalog.DsoBase(i) == g.C) return KCNames.Display(KCCatalog.Display(KCCatalog.DsoName(i)));
            return "a galaxy";
        }

        /// <summary>Alt+O with a galaxy selected: a circular orbit around it through the point Free camera is at.</summary>
        public static void CruiseGalaxy(Vessel v, int dso)
        {
            Vector3d l; if (!KCCam.TryGetLocalPc(out l)) return; KCTime.Gal g = KCTime.GalOf(dso); if (!g.ok) return; double t = KCTime.Years;
            var s = new KCNav.State { O = KCCam.OriginPc, l = l - KCTime.Shift, t = t }; Vector3d r = s.P - g.CAt(t); double d = Math.Max(1e-3, r.magnitude);
            Vector3d dir = Vector3d.Cross(g.ez, r); if (dir.sqrMagnitude < 1e-12) dir = g.ex; double speed = g.Omega * (d < g.R ? d : g.R * Math.Sqrt(g.R / d)); s.v = dir.normalized * speed + g.Go(t);
            string name = HostName(g); KCCam.TurnOff(); leftStar = new KCTime.Path(); leftKey = -1;
            if (StartCruise(v, s, "Orbiting " + name, true)) ScreenMessages.PostScreenMessage("Orbiting " + name + " at " + (d / 1000).ToString("0.##") + " kpc: " + (speed / KCNav.KMS).ToString("#,0") + " km/s, once round in " + (2 * Math.PI * d / Math.Max(1e-15, speed) / 1e6).ToString("#,0") + " million years", 8f);
        }

        // ================================================================ craft that drift by themselves
        public class Drifter { public KCNav.State s; public ConfigNode craft; public string name, type; public uint pid; }
        public static readonly List<Drifter> Drifting = new List<Drifter>();
        /// <summary>Every craft at the ghost but one: out of the game, on its own way (saved with the game).</summary>
        static void SetAdrift(Vessel but)
        {
            if (FlightGlobals.Vessels == null || Lead == null) return; double UT = Planetarium.GetUniversalTime(); Vector3d r, w, a, b; Rel(Lead, UT, out r, out w); var all = new List<Vessel>();
            foreach (Vessel v in FlightGlobals.Vessels) if (v != but && AtGhost(v)) all.Add(v);
            foreach (Vessel v in all) { Rel(v, UT, out a, out b); SetAdrift(v, a - r, b - w); }
        }
        static void SetAdrift(Vessel v, Vector3d dr, Vector3d dv)
        {
            try
            {
                if (v == null || v == FlightGlobals.ActiveVessel) return;
                if (v.vesselType == VesselType.Debris || v.vesselType == VesselType.SpaceObject || v.vesselType == VesselType.Unknown) { v.Die(); return; }     // a spent stage light-years behind
                string name = v.GetDisplayName(), type = v.vesselType.ToString(); uint pid = v.persistentId; ConfigNode n = TakeOut(v); if (n == null) return;
                KCNav.State s = Craft; s.l += dr / PCM; s.v += dv * MS_PCYR; Drifting.Add(new Drifter { s = s, craft = n, name = name, type = type, pid = pid });
                Debug.Log("[KerbalCosmos.Cruise] " + name + " drifts on by itself");
            }
            catch (Exception e) { Debug.LogError("[KerbalCosmos.Cruise] adrift: " + e); }
        }
        /// <summary>Where a drifting craft is now.</summary>
        public static KCNav.State DriftNow(Drifter d)
        {
            double t = KCTime.Years; if (d.s.t != t) { KCNav.Field f = KCNav.FieldAt(d.s.P); if (KCNav.Step(ref d.s, t - d.s.t, f, 20000) != 0) d.s.t = t; } return d.s;
        }

        // ================================================================ saved games
        static void SaveCruise(ConfigNode n)
        {
            { ConfigNode c = n.AddNode("CRUISE"); WriteState(c, Craft); c.AddValue("lead", leadPid.ToString(IC)); c.AddValue("side", V(side)); if (leftStar.ok) { leftStar.Save(c.AddNode("LEFT")); c.AddValue("leftGm", leftGm.ToString("R", IC)); } c.AddValue("leftKey", leftKey.ToString(IC)); }
        }
        static void WriteDrifter(ConfigNode n, Drifter d) { ConfigNode c = n.AddNode("DRIFTING"); WriteState(c, d.s); c.AddValue("craft", d.name); c.AddValue("type", d.type); c.AddValue("pid", d.pid.ToString(IC)); c.AddNode(d.craft.CreateCopy()); }
        /// <summary>The cruise is over (another system was bound): nothing leads any more.</summary>
        static void Drifted() { Lead = null; lastUT = double.NaN; KCTime.Rate = 0; }
        static void WriteState(ConfigNode c, KCNav.State s) { c.AddValue("O", V(s.O)); c.AddValue("l", V(s.l)); c.AddValue("v", V(s.v)); c.AddValue("t", s.t.ToString("R", IC)); c.AddValue("flow", "2"); }
        static KCNav.State ReadState(ConfigNode c)
        {
            if (c.HasValue("O"))
            {
                var s = new KCNav.State { O = P(c.GetValue("O")), l = P(c.GetValue("l")), v = P(c.GetValue("v")), t = D(c, "t") };
                if (!c.HasValue("flow")) { KCTime.Gal g = KCNav.PullerThen(s.P); if (g.ok && g.sway != null) { s.l += g.Move(s.t); s.v += g.Go(s.t); } }      // (a save of the time when the galaxies stood still: along with the galaxy it is at)
                if (c.GetValue("flow") == "1") { ConfigNode w = c.GetNode("LEFT"); bool known = w != null && w.HasValue("C") && w.GetValue("home") != "True"; Vector3d c0, far, fast; if (KCFlow.First(known ? P(w.GetValue("C")) : s.P, s.t, known, out c0, out far, out fast)) { KCFlow.Sway g = KCFlow.At(c0); if (g != null) { s.l += g.At(s.t) - far; s.v += g.Rate(s.t) - fast; } } }      // (the galaxies had other ways then: along with its own)
                return s;
            }
            // saves from before the galaxies stood still: from the Sun, at the clock of the save
            double t = KCTime.Years; return new KCNav.State { O = P(c.GetValue("origin")), l = P(c.GetValue("local")) - KCTime.ShiftAt(t), v = P(c.GetValue("vel")) + KCNav.SunVel(t), t = t };
        }
        /// <summary>A saved cruise: the ghost back where it was (its craft are saved around it).</summary>
        static bool LoadCruise(ConfigNode n)
        {
            KCTarget.Load(n); Drifting.Clear(); Lead = null; lastUT = double.NaN; wasRails = true;
            if (n != null) foreach (ConfigNode c in n.GetNodes("DRIFTING")) try { uint pid; uint.TryParse(c.GetValue("pid") ?? "0", out pid); if (c.GetNode("VESSEL") != null) Drifting.Add(new Drifter { s = ReadState(c), craft = c.GetNode("VESSEL"), name = c.GetValue("craft"), type = c.GetValue("type") ?? "Ship", pid = pid }); } catch (Exception e) { Debug.LogError("[KerbalCosmos.Cruise] drifting craft: " + e.Message); }
            ConfigNode q = n != null ? n.GetNode("CRUISE") : null; if (q == null) { CruiseOn = false; return false; }
            try
            {
                if (!Find() || Planetarium.fetch == null) return false; double UT = Planetarium.GetUniversalTime(); Craft = ReadState(q); uint.TryParse(q.GetValue("lead") ?? "0", out leadPid); if (q.HasValue("side")) side = P(q.GetValue("side")).normalized;
                leftStar = KCTime.Path.Load(q.GetNode("LEFT")); leftGm = leftStar.ok && q.HasValue("leftGm") ? D(q, "leftGm") : 0; if (!long.TryParse(q.GetValue("leftKey") ?? "", System.Globalization.NumberStyles.Integer, IC, out leftKey)) leftKey = -1;
                if (Bound != null) Unbind(true); ParkGalaxy(UT);
                CruiseOn = true; Hosts(Craft.P); Vector3d r, w; PutGhost(out r, out w); Ghost(UT); ShowGhost(); fresh = true;
                Debug.Log("[KerbalCosmos.Cruise] restored at " + V(Craft.P) + " pc"); return true;
            }
            catch (Exception e) { Debug.LogError("[KerbalCosmos.Cruise] restore failed: " + e); CruiseOn = false; return false; }
        }
    }
}
