// KerbalCosmos: the warp drive. Not an engine: it moves the space the ship is in, so the ship itself keeps the speed and
// direction it had, and neither feels the trip nor gains anything from it.
//  * Rings (KCWarpDrive, the part module) make a bubble; everything of the ship has to be inside one (the editor shows it).
//  * It needs electric charge to build the field up and to hold it, and a little exotic matter for every second in it, more
//    for a heavier ship. The rings condense exotic matter back out of electric charge, slowly.
//  * Mass nearby holds it back: slow by a planet, faster the farther out, hundreds of parsecs a second between the stars of
//    a galaxy, megaparsecs a second between the galaxies. It works anywhere, from low orbit to the edge of everything, and
//    drops out by itself before it runs into something, when it gets where it is going, or when it runs dry.
//  * The throttle keys set its speed. Steering turns the ship; with a target (KSP's own, or a star or galaxy from the map) the
//    autopilot steers, round whatever is in the way.
//  * Coming out, the ship has its old speed: relative to a new star that can be tens of km/s in any direction. "Match speed"
//    has the field take care of that (for some exotic matter): in orbit around a planet or star, at rest among the stars.
// Between the stars the cruise (KCCruise) carries the ship along; inside a system it is moved along KSP's own orbits.
using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace KerbalCosmos
{
    public static class KCWarp
    {
        const double PCM = KCNav.PCM, AU = 1.495978707e11, C_PC = 299792458.0 / PCM;                     // light: pc a second
        static readonly CultureInfo CI = CultureInfo.InvariantCulture;
        public enum Phase { Off, Spool, On }
        public static Phase State; public static float Spool; public static bool On { get { return State == Phase.On; } }
        /// <summary>It is some seconds ago that the drive carried the ship.</summary>
        public static bool Rested { get { return !On && Time.unscaledTime - lastOn > 3; } } static float lastOn = -100;
        /// <summary>Speed now, pc a second; and as a vector, equatorial axes.</summary>
        public static double Speed; public static Vector3d Going { get { return On ? heading * Speed : Vector3d.zero; } }
        /// <summary>The speed lever, 0..1 (the ship's own throttle stays closed: no engine lights up when the field falls).</summary>
        public static float Lever = 1;
        public static bool Auto = true; public static string Held = "", Note = ""; static Vector3d heading = new Vector3d(0, 0, 1), turnRate; static Vessel ship; static readonly List<KCWarpDrive> rings = new List<KCWarpDrive>();
        static float massF = 1, noteT; static int nParts; static int resExotic = -1, resEc = -1;
        /// <summary>Seconds to its goal, about (not a number: it is not heading there).</summary>
        public static double Eta = double.NaN;
        public static float Flash;                                                                       // 1 at going in and coming out, fading

        // ================================================================ the ship and its rings
        static int Res(string n) { PartResourceDefinition d = PartResourceLibrary.Instance.GetDefinition(n); return d != null ? d.id : -1; }
        static bool Ids() { if (resExotic < 0) { resExotic = Res("KCExoticMatter"); resEc = Res("ElectricCharge"); } return resExotic >= 0 && resEc >= 0; }
        static void Rings(Vessel v) { rings.Clear(); if (v != null && v.parts != null) foreach (Part p in v.parts) { KCWarpDrive d = p.FindModuleImplementing<KCWarpDrive>(); if (d != null) rings.Add(d); } }
        public static bool HasDrive(Vessel v) { if (v == null || !v.loaded) return false; Rings(v); return rings.Count > 0; }
        /// <summary>Parts that stick out of every ring's bubble.</summary>
        public static int Outside(List<Part> parts, List<KCWarpDrive> r)
        {
            int n = 0; foreach (Part p in parts)
            {
                if (p == null) continue; bool ok = false;
                foreach (KCWarpDrive d in r) { Vector3 q = d.part.transform.InverseTransformPoint(p.transform.position); float a = d.fieldRadius, b = d.fieldRadius * d.fieldLength; if ((q.x * q.x + q.z * q.z) / (a * a) + q.y * q.y / (b * b) <= 1) { ok = true; break; } }
                if (!ok) n++;
            }
            return n;
        }
        static double Have(Vessel v, int id) { double a, m; v.GetConnectedResourceTotals(id, out a, out m); return a; }
        /// <summary>Takes some of a resource from the ship; the share of it that was there.</summary>
        static double Take(int id, double amount)
        {
            if (!(amount > 0) || rings.Count == 0 || (CheatOptions.InfiniteElectricity && id == resEc) || (CheatOptions.InfinitePropellant && id == resExotic)) return 1;
            return rings[0].part.RequestResource(id, amount, ResourceFlowMode.ALL_VESSEL) / amount;
        }
        static string Named(CelestialBody b) { return b == KCProxies.Star && KCProxies.Bound != null ? KCNames.Star(KCProxies.Bound.starName) : b.displayName.LocalizeRemoveGender(); }
        static double Floor(CelestialBody b) { return Math.Max(0.01 * b.Radius, b.atmosphere ? 1.003 * b.atmosphereDepth : 0); }              // lowest altitude for the field

        /// <summary>Why the drive cannot start now, or null.</summary>
        static string Why(Vessel v)
        {
            Rings(v); if (rings.Count == 0) return "no warp ring on this ship"; if (v.LandedOrSplashed || v.situation == Vessel.Situations.PRELAUNCH) return "not from the ground"; if (!v.IsControllable) return "nobody is in control of this ship";
            CelestialBody b = v.mainBody; if (b != null && !KCProxies.CruiseOn) { double alt = v.orbit.radius - b.Radius; if (b.atmosphere && alt < 1.003 * b.atmosphereDepth) return "not inside an atmosphere"; if (alt < Floor(b)) return "too close to " + Named(b); }
            int o = Outside(v.parts, rings); if (o > 0) return o + (o == 1 ? " part sticks" : " parts stick") + " out of the field: use a bigger ring or one more"; if (!Ids()) return "its resources are not installed";
            if (!CheatOptions.InfinitePropellant && Have(v, resExotic) < 0.05) return "no exotic matter"; if (!CheatOptions.InfiniteElectricity && Have(v, resEc) < 10) return "no electric charge"; return null;
        }
        public static void Toggle(Vessel v)
        {
            if (State != Phase.Off) { DropOut("switched off"); return; } if (v == null || v != FlightGlobals.ActiveVessel || FlightDriver.Pause) return;
            string w = Why(v); if (w != null) { Say("Warp drive: " + w); return; }
            ship = v; nParts = v.parts.Count; State = Phase.Spool; Spool = 0; Lever = 1; massF = Mathf.Pow(Mathf.Max(1f, v.GetTotalMass()) / 100f, 0.667f); Note = ""; foreach (KCWarpDrive d in rings) d.Sound(0); Debug.Log("[KerbalCosmos.Warp] spooling up: " + rings.Count + " rings, " + v.GetTotalMass().ToString("0.#", CI) + " t");
        }
        static void Say(string s) { ScreenMessages.PostScreenMessage(s, 6f); Note = s; noteT = Time.unscaledTime; }

        // ================================================================ where to
        /// <summary>The goal as seen from the ship (equatorial axes, pc), how near to go, its name. KSP's own target first.</summary>
        static bool Goal(Vessel v, out Vector3d to, out double stop, out string name, out CelestialBody body, out Vessel other)
        {
            to = Vector3d.zero; stop = 0; name = null; body = null; other = null; ITargetable t = FlightGlobals.fetch != null ? FlightGlobals.fetch.VesselTarget : null;
            // KSP drops a planet as the target once the craft is in its pull: on the way there it still is
            if (On && v == ship) { if (t != null) keep = t; else if (keep != null && !(keep is CelestialBody && !KCProxies.CruiseOn && Within(v.mainBody, keep as CelestialBody))) keep = null; if (t == null) t = keep; }
            if (t != null && !KCProxies.CruiseOn)
            {
                body = t as CelestialBody; if (body == null) { other = t.GetVessel(); if (other == null || other == v || other.orbit == null) return false; }
                Vector3d w = (body != null ? body.position : other.GetWorldPos3D()) - v.CoMD; to = KCCam.EqFromRelDir(w) / PCM; name = body != null ? Named(body) : other.GetDisplayName();
                stop = (body == null ? 3000.0 : body == Planetarium.fetch.Sun || body == KCProxies.Star ? Warm(body) : Math.Max(2.2 * body.Radius, body.Radius + (body.atmosphere ? 2 * body.atmosphereDepth : 0) + 1e5)) / PCM; return true;
            }
            if (!KCTarget.Any) return false; Vector3d O, l, p, q; KCTarget.Sun(KCTime.Years, out O, out l); if (!KCMap.Craft(out p, out q)) return false; to = (O - p) + (l - q); name = KCTarget.Name;
            stop = KCTarget.S.IsStar ? Warm(Math.Pow(10, 0.4 * (4.83 - KCTarget.S.absMag))) / PCM : 0.35 * KCTarget.S.R; return true;
        }
        static ITargetable keep; static bool there;                                                      // there: it was at its goal already when the drive was switched on
        /// <summary>How near to go to a star: about where a planet would be as warm as the Earth.</summary>
        static double Warm(double L) { return Math.Max(0.1, Math.Min(60, Math.Sqrt(Math.Max(1e-9, L)))) * AU; }
        static double Warm(CelestialBody star) { double L = 1; if (star == KCProxies.Star && KCProxies.Bound != null) L = KCProxies.Bound.L; return Math.Max(Warm(L), 8 * star.Radius); }
        // (round a star so far out that the ship stays cool)
        static double Berth(CelestialBody b) { return b == Planetarium.fetch.Sun || b == KCProxies.Star ? Math.Max(6 * b.Radius, 0.3 * Warm(b)) : 2 * b.Radius + (b.atmosphere ? b.atmosphereDepth : 0); }
        /// <summary>The way to steer: straight at it, or past the edge of what is in between.</summary>
        static Vector3d Round(Vector3d to)
        {
            Vector3d dir = to.normalized; if (KCProxies.CruiseOn) return dir; double far = to.magnitude * PCM, first = double.MaxValue; Vector3d res = dir;
            foreach (CelestialBody b in Around())
            {
                Vector3d r = KCCam.EqFromRelDir(b.position - ship.CoMD); double d = r.magnitude, t = Vector3d.Dot(r, dir), safe = Berth(b); if (t <= 0 || t > far - safe || t > first) continue; Vector3d off = r - dir * t; if (off.magnitude > safe) continue; first = t;
                Vector3d c = r / d, side = off.magnitude > 1 ? -off.normalized : Vector3d.Cross(c, new Vector3d(0.3, 0.5, 0.8)).normalized; side = (side - c * Vector3d.Dot(side, c)).normalized;
                double near = 1.05 * safe / d, a = near < 0.999 ? Math.Asin(near) : Math.PI / 2 + Math.Min(0.6, 3 * (near - 0.999)); res = c * Math.Cos(a) + side * Math.Sin(a);       // past the edge; from very close: up and away first
            }
            return res;
        }
        /// <summary>The bodies of the system the ship is in (KSP's own positions).</summary>
        static IEnumerable<CelestialBody> Around()
        {
            bool prox = KCProxies.Star != null && RootOf(ship) == KCProxies.Star; foreach (CelestialBody b in FlightGlobals.Bodies) { if (b == null || b == KCProxies.Galaxy || KCCam.IsProxy(b) != prox || (prox && b != KCProxies.Star && !KCCam.ProxyBodies.Contains(b))) continue; yield return b; }
        }

        // ================================================================ how fast space lets it go
        static double galLimit = 400; static float nextGal;
        const double TOP = 1.5e8;                                                                        // pc a second, between the galaxies
        // seconds it leaves itself to whatever is near: more for what lies ahead than for what it leaves behind
        static double Brake(double ahead) { double x = Math.Max(0, Math.Min(1, (ahead + 0.3) / 0.8)); return 0.9 + 1.2 * x * x * (3 - 2 * x); }
        /// <summary>Pc a second at full lever, and what holds it back.</summary>
        static double Most(out string by, CelestialBody to, long star)
        {
            by = "";
            if (!KCProxies.CruiseOn)
            {
                double m = 1e9; foreach (CelestialBody b in Around()) { if (b == to) continue; Vector3d r = b.position - ship.CoMD; double d = r.magnitude; d = Math.Max(0, d - b.Radius - 0.8 * Floor(b)) / PCM / Brake(Vector3d.Dot(KCCam.EqFromRelDir(r / Math.Max(1, d)), heading)) + 1500 / PCM; if (d < m) { m = d; by = Named(b); } } return m;
            }
            if (Time.unscaledTime > nextGal)
            {
                // galaxies: slow inside, faster the farther out; one that is far off compared to its size does not matter
                nextGal = Time.unscaledTime + 0.1f; Vector3d p = KCProxies.Craft.P; galLimit = TOP;
                for (int i = 0; i < KCCatalog.DsoCount; i++)
                {
                    double R = KCCatalog.DRadius[i]; if (KCCatalog.DKind[i] > 1 || !(R > 0)) continue; double dx = KCCatalog.DX[i] - p.x, q = 12 * R; if (dx > q || dx < -q) continue; double dy = KCCatalog.DY[i] - p.y, dz = KCCatalog.DZ[i] - p.z, d = Math.Sqrt(dx * dx + dy * dy + dz * dz), gap = Math.Max(0, d - 1.1 * R);
                    if (gap > 10 * R || (gap > 0 && Speed > 20 * R)) continue; bool ahead = dx * heading.x + dy * heading.y + dz * heading.z > 0; galLimit = Math.Min(galLimit, Math.Max(150, R / 14) + gap / (ahead ? 2.5 : 1.0));
                }
            }
            double most = galLimit; if (most < 0.99 * TOP) by = "the galaxy"; double s = KCProxies.NearestStarPc; if (s < 0.05) s /= Brake(Vector3d.Dot(KCProxies.NearestStarWay, heading)); if (KCProxies.NearestStarPc < 0.05 && KCProxies.NearestStarKey != star && s < most) { most = s; by = KCProxies.NearestStarName ?? "a star"; } return most;
        }

        // ================================================================ every frame (KCTime, before the cruise moves)
        public static void Tick(float dt)
        {
            Flash = Mathf.Max(0, Flash - dt / 1.4f); if (Note != "" && Time.unscaledTime - noteT > 8) Note = "";
            Keys(); if (State == Phase.Off) return;
            if (ship == null || ship.state == Vessel.State.DEAD || ship != FlightGlobals.ActiveVessel || !FlightGlobals.ready) { Stop(); return; }
            if (FlightDriver.Pause) return;
            if (ship.parts.Count != nParts) { nParts = ship.parts.Count; Rings(ship); int out_ = rings.Count > 0 ? Outside(ship.parts, rings) : 0; if (out_ > 0) { DropOut(out_ == 1 ? "a part sticks out of the field" : out_ + " parts stick out of the field"); return; } } if (rings.Count == 0) { DropOut("the ring is gone"); return; }
            double ec = 0, em = 0; foreach (KCWarpDrive d in rings) { ec += State == Phase.Spool ? d.ecSpool : d.ecCruise * (0.3 + 0.7 * Lever); em += d.exoticRate; } em *= massF * (0.2 + 0.8 * Lever); ec *= Math.Max(0.4, massF);
            if (State == Phase.Spool)
            {
                double got = Take(resEc, ec * dt); if (got < 0.98) { Spool -= dt * 0.1f; if (Spool <= 0 || got < 0.2) { DropOut("not enough electric charge to build the field"); return; } } else Spool += dt / Mathf.Max(1f, rings[0].spoolTime);
                if (Spool < 1) return; string w = Why(ship); if (w != null) { DropOut(w); return; } Engage();
            }
            if (Take(resEc, ec * dt) < 0.5) { DropOut("no electric charge left"); return; } if (Take(resExotic, em * dt) < 0.5) { DropOut("no exotic matter left"); return; }
            FlightGlobals.warpDriveActive = true; OrbitPhysicsManager.HoldVesselUnpack(10); if (!ship.packed) ship.GoOnRails(); if (KCTime.Rate != 0) KCTime.Rate = 0; if (TimeWarp.CurrentRateIndex > 0) TimeWarp.SetRate(0, true, false); if (FlightInputHandler.state != null) FlightInputHandler.state.mainThrottle = 0;
            Vector3d to; double stop; string name; CelestialBody gb; Vessel gv; bool goal = Goal(ship, out to, out stop, out name, out gb, out gv); if (goal && there) { if (to.magnitude > 1.3 * stop) there = false; else goal = false; } Vector3d want = goal ? Round(to) : Vector3d.zero; Steer(dt, want);
            long star = goal && gb == null && gv == null && KCTarget.S.IsStar ? KCTarget.S.key : -1; CelestialBody sb = gb; if (star >= 0 && !KCProxies.CruiseOn && star == (KCProxies.Bound != null && RootOf(ship) == KCProxies.Star ? KCProxies.Bound.key : KCCatalog.SolIndex)) sb = RootOf(ship); double most = Most(out Held, sb, star);      // (what it goes to does not hold it back: it slows down for that by itself) most = Lever <= 0.001f ? 0 : most * Math.Pow(10, -3 * (1 - Lever)); if (goal && Auto) most *= Math.Max(0.01, Math.Pow(Math.Max(0, Vector3d.Dot(want, heading)), 40));      // first round, then on
            Eta = double.NaN; if (goal)
            {
                double d = to.magnitude, left = d - stop; if (left < Math.Max(2e-3 * d, 2e-3 * stop)) { DropOut(null, gb, gv); Say("Out of warp at " + name); return; }
                if (Vector3d.Dot(to / d, heading) > 0.9) { double near = left / 1.0; Eta = Math.Log(Math.Max(1, left / Math.Max(2e-3 * stop, 1e3 / PCM))) + (Speed < 0.5 * near ? 6 : 0); if (near < most) { most = near; Held = name; } }
            }
            // up smoothly over many powers of ten, down at once
            if (most <= 0) { Speed *= Math.Exp(-dt / 0.15); if (Speed < 1 / PCM) Speed = 0; }
            else { double v0 = Math.Max(Speed, 1e4 / PCM), k = Math.Log(most / v0), up = v0 > 1000 ? 1.6 : 5.5; Speed = k < 0 ? Math.Max(most, v0 * Math.Exp(k * Math.Min(1, dt / 0.12))) : v0 * Math.Exp(Math.Min(k, up * dt)); }
            if (!KCProxies.CruiseOn) InSystem(dt, goal, gb, gv);
        }
        static void Engage()
        {
            State = Phase.On; Spool = 1; Flash = 1; Speed = 0; turnRate = Vector3d.zero; heading = KCCam.EqFromRelDir((Vector3d)ship.ReferenceTransform.up).normalized; if (!ship.packed) ship.GoOnRails(); if (TimeWarp.CurrentRateIndex > 0) TimeWarp.SetRate(0, true, false); root = null; keep = null;
            for (int i = 0; i < FlightGlobals.VesselsLoaded.Count; i++) { Vessel o = FlightGlobals.VesselsLoaded[i]; if (o != null && o != ship && !o.packed) o.GoOnRails(); }      // what stays behind
            Vector3d to; double stop; string name; CelestialBody b; Vessel other; there = Goal(ship, out to, out stop, out name, out b, out other) && to.magnitude < 1.05 * stop; if (there) Say("Already at " + name + ": the ship flies where it points");
            foreach (KCWarpDrive d in rings) d.Sound(1); Debug.Log("[KerbalCosmos.Warp] on");
        }
        static void Keys()
        {
            if (KCCam.Active || KCCam.TypingLock || FlightDriver.Pause || InputLockManager.IsAllLocked(ControlTypes.KEYBOARDINPUT)) return;
            if (!MapView.MapIsEnabled && KCKeys.Alt(KCKeys.Jump)) { Vessel v = FlightGlobals.ActiveVessel; if (v != null && (State != Phase.Off || HasDrive(v))) Toggle(v); }
            if (State != Phase.On) return; bool alt = GameSettings.MODIFIER_KEY.GetKey();
            if (!alt) { if (GameSettings.THROTTLE_FULL.GetKeyDown()) Lever = 1; if (GameSettings.THROTTLE_CUTOFF.GetKeyDown()) Lever = 0; }
            Lever = Mathf.Clamp01(Lever + ((GameSettings.THROTTLE_UP.GetKey() ? 1 : 0) - (GameSettings.THROTTLE_DOWN.GetKey() ? 1 : 0)) * 0.5f * Time.unscaledDeltaTime);
        }
        static float Axis(KeyBinding down, KeyBinding up, AxisBinding ax) { float a = ax.GetAxis(); if (Mathf.Abs(a) < 0.12f) a = 0; return Mathf.Clamp((up.GetKey() ? 1 : 0) - (down.GetKey() ? 1 : 0) + a, -1, 1); }
        // the ship turns with the keys, or by itself towards the goal, at most 30 degrees a second
        static void Steer(float dt, Vector3d want)
        {
            Transform t = ship.ReferenceTransform; if (t == null) return; float p = 0, y = 0, r = 0;
            if (!KCCam.Active && !KCCam.TypingLock && InputLockManager.IsUnlocked(ControlTypes.PITCH)) { p = Axis(GameSettings.PITCH_DOWN, GameSettings.PITCH_UP, GameSettings.AXIS_PITCH); y = Axis(GameSettings.YAW_LEFT, GameSettings.YAW_RIGHT, GameSettings.AXIS_YAW); r = Axis(GameSettings.ROLL_LEFT, GameSettings.ROLL_RIGHT, GameSettings.AXIS_ROLL); }
            if (Mathf.Abs(p) + Mathf.Abs(y) > 0.15f) Auto = false; Vector3 up = t.up; Vector3d go = Vector3d.zero;
            if (Auto && want.sqrMagnitude > 0) { Vector3 w = (Vector3)KCCam.RelDirFromEq(want); float a = Vector3.Angle(up, w); if (a > 1e-3f) { Vector3 ax = Vector3.Cross(up, w); if (ax.sqrMagnitude < 1e-10f) ax = t.right; go = (Vector3d)ax.normalized * Math.Min(30, a * 2.2); } }
            go += (Vector3d)(t.right * (-p * 25f) + t.forward * (-y * 25f) + up * (-r * 45f)); turnRate += (go - turnRate) * (1 - Math.Exp(-dt / 0.2)); double deg = turnRate.magnitude;
            if (deg * dt > 1e-5) ship.SetRotation(Quaternion.AngleAxis((float)(deg * dt), (Vector3)(turnRate / deg)) * ship.transform.rotation);
            Vector3d h = KCCam.EqFromRelDir((Vector3d)t.up).normalized; heading = Auto && want.sqrMagnitude > 0 && Vector3d.Dot(h, want) > 0.999998 * want.magnitude ? want.normalized : h;      // (a transform is only good to a few millionths)
        }
        /// <summary>Turns a ship on rails (between the stars) to face a direction at once (world axes).</summary>
        public static void TurnTo(Vessel v, Vector3d dir) { if (v == null || v.ReferenceTransform == null || !v.packed) return; v.SetRotation(Quaternion.FromToRotation(v.ReferenceTransform.up, (Vector3)dir.normalized) * v.transform.rotation); }

        /// <summary>Between the stars: how far the space with the ship in it moves this frame, pc.</summary>
        public static Vector3d Shift(Vessel v, float dt) { return On && v == ship && !FlightDriver.Pause ? heading * (Speed * dt) : Vector3d.zero; }

        // ================================================================ inside a star system
        static Vector3d pos, vel; static CelestialBody root;                                               // from the star, equatorial metres; its speed, kept
        static CelestialBody RootOf(Vessel v) { CelestialBody b = v != null && v.orbit != null ? v.orbit.referenceBody : null; for (int k = 0; k < 8 && b != null && b != KCProxies.Star && b.orbit != null && b.orbit.referenceBody != null && b.orbit.referenceBody != b; k++) b = b.orbit.referenceBody; return b; }
        static void Begin() { root = RootOf(ship); ToRoot(ship.orbit, out pos, out vel); FlightGlobals.ClearInverseRotation(); }
        static void ToRoot(Orbit o, out Vector3d r, out Vector3d w)
        {
            double UT = Planetarium.GetUniversalTime(); r = w = Vector3d.zero;
            for (int k = 0; k < 8 && o != null; k++) { r += KCCam.EqFromRelDir(o.getRelativePositionAtUT(UT).xzy); w += KCCam.EqFromRelDir(o.getOrbitalVelocityAtUT(UT).xzy); if (o.referenceBody == null || o.referenceBody == root) break; o = o.referenceBody.orbit; }
        }
        static CelestialBody Deepest(double UT, out Vector3d r, out Vector3d w)
        {
            CelestialBody b = root; r = pos; w = vel;
            for (int k = 0; k < 6; k++)
            {
                CelestialBody c = null; foreach (CelestialBody q in b.orbitingBodies) { if (q == null || q.orbit == null || q == KCProxies.Star || q == KCProxies.Galaxy) continue; Vector3d s = KCCam.EqFromRelDir(q.orbit.getRelativePositionAtUT(UT).xzy); if ((r - s).magnitude < q.sphereOfInfluence) { c = q; r -= s; w -= KCCam.EqFromRelDir(q.orbit.getOrbitalVelocityAtUT(UT).xzy); break; } }
                if (c == null) break; b = c;
            }
            return b;
        }
        static bool Within(CelestialBody b, CelestialBody of) { for (int k = 0; k < 8 && b != null; k++) { if (b == of) return true; b = b.orbit != null && b.orbit.referenceBody != b ? b.orbit.referenceBody : null; } return false; }
        static void InSystem(float dt, bool goal, CelestialBody gb, Vessel gv)
        {
            double UT = Planetarium.GetUniversalTime(); if (root == null) Begin(); FlightGlobals.overrideOrbit = true; Vector3d r, w; CelestialBody b = Deepest(UT, out r, out w);
            // it drifts with its own old speed; near where it is going, with the place it is going to
            Vector3d drift = vel; if (goal && (gb != null || gv != null)) { CelestialBody home = gb != null ? gb : gv.orbit.referenceBody; if (Within(home, b)) { if (gb == root) drift = Vector3d.zero; else { Vector3d x; ToRoot(gb != null ? gb.orbit : gv.orbit, out x, out drift); } } } else if (goal && b == root) drift = Vector3d.zero;
            pos += heading * (Speed * dt * PCM) + drift * TimeWarp.deltaTime; b = Deepest(UT, out r, out w); double low = b.Radius + Floor(b);
            if (r.magnitude < b.Radius + 0.75 * Floor(b)) { pos += r.normalized * (low - r.magnitude); b = Deepest(UT, out r, out w); Place(b, r, w, UT); DropOut("too close to " + Named(b)); return; }
            Place(b, r, w, UT);
            double edge = root == KCProxies.Star && KCProxies.Bound != null ? KCProxies.EdgeOf(KCProxies.Bound) : KCProxies.HomeEdge(); if (pos.magnitude > 1.05 * edge && Vector3d.Dot(pos, heading) > 0) { root = null; if (!KCProxies.Leave(ship, true)) DropOut("cannot leave this system"); }
        }
        static void Place(CelestialBody b, Vector3d r, Vector3d w, double UT)
        {
            CelestialBody was = ship.orbit.referenceBody; Vector3d a = KCCam.RelDirFromEq(r), c = KCCam.RelDirFromEq(w); ship.orbit.UpdateFromStateVectors(a.xzy, c.xzy, b, UT); if (ship.orbitDriver.updateMode != OrbitDriver.UpdateMode.UPDATE) ship.orbitDriver.SetOrbitMode(OrbitDriver.UpdateMode.UPDATE);
            CollisionEnhancer.bypass = true; FloatingOrigin.SetOffset(b.position + a); ship.orbitDriver.updateFromParameters(); ship.CoMD = b.position + a; ship.CoM = ship.CoMD; ship.IgnoreGForces(20); ship.IgnoreSpeed(20);                      // (the world's origin first: it is in doubles, the ship's place is not)
            if (was != b)
            {
                if (ship.orbitDriver.OnReferenceBodyChange != null) ship.orbitDriver.OnReferenceBodyChange(b); FlightGlobals.ClearInverseRotation(); OrbitPhysicsManager.CheckReferenceFrame();
                GameEvents.onVesselSOIChanged.Fire(new GameEvents.HostedFromToAction<Vessel, CelestialBody>(ship, was, b));
            }
        }
        /// <summary>The cruise has brought the ship into a system: go on there.</summary>
        public static void Changed() { root = null; }

        // ================================================================ coming out
        /// <summary>The field falls. why: null when it has arrived (at: the body or craft it went to).</summary>
        static void DropOut(string why, CelestialBody at = null, Vessel other = null)
        {
            bool was = On; if (was && ship != null) try { Match(other); } catch (Exception e) { Debug.LogError("[KerbalCosmos.Warp] match: " + e); }
            Vessel v = ship; Stop(); foreach (KCWarpDrive d in rings) d.Sound(was ? 2 : 3); if (was) { Flash = 1; try { OrbitPhysicsManager.CheckReferenceFrame(); } catch (Exception) { } if (v != null) KCProxies.FocusMap(v); }
            if (why != null) Say((was ? "Out of warp: " : "Warp drive: ") + why); Debug.Log("[KerbalCosmos.Warp] off" + (why != null ? ": " + why : ", arrived"));
        }
        static void Stop() { if (On) { lastOn = Time.unscaledTime; FlightGlobals.warpDriveActive = false; if (!KCProxies.CruiseOn) FlightGlobals.overrideOrbit = false; CollisionEnhancer.bypass = false; } State = Phase.Off; Speed = 0; Spool = 0; root = null; ship = null; }
        /// <summary>A new scene: nothing is on.</summary>
        public static void Reset() { FlightGlobals.warpDriveActive = false; State = Phase.Off; Speed = 0; Spool = 0; Flash = 0; root = null; ship = null; rings.Clear(); Note = ""; }
        // the speed the ship comes out with: its own, or (at a price) one that suits the place
        static void Match(Vessel other)
        {
            bool want = false; foreach (KCWarpDrive d in rings) want |= d.matchSpeed; if (!want) return; double UT = Planetarium.GetUniversalTime();
            if (KCProxies.CruiseOn) { Vector3d dv = KCProxies.AroundVel - KCProxies.Craft.v; KCProxies.Craft.v += dv * Pay(dv.magnitude / KCNav.KMS); return; }
            if (root == null) Begin(); Vector3d r, w; CelestialBody b = Deepest(UT, out r, out w); Vector3d need;
            if (other != null && other.orbit != null) { Vector3d a, c; ToRoot(other.orbit, out a, out c); need = w + (c - vel); }
            else
            {
                // round: in the plane everything goes round here, in the same sense
                Vector3d n = b == root ? Plane(b) : KCCam.EqFromRelDir((Vector3d)b.transform.up), u = r.normalized, t = Vector3d.Cross(n, u); if (t.magnitude < 0.2) t = Vector3d.Cross(Math.Abs(u.x) < 0.8 ? new Vector3d(1, 0, 0) : new Vector3d(0, 1, 0), u); if (double.IsNaN(t.x)) return; need = t.normalized * Math.Sqrt(b.gravParameter / r.magnitude);
            }
            double kms = (need - w).magnitude / 1000, k = Pay(kms); Place(b, r, w + (need - w) * k, UT); Debug.Log("[KerbalCosmos.Warp] speed matched at " + b.bodyName + ": " + kms.ToString("0.0", CI) + " km/s, " + (k * 100).ToString("0") + " %");
        }
        static Vector3d Plane(CelestialBody star)
        {
            CelestialBody big = null; foreach (CelestialBody q in star.orbitingBodies) if (q != null && q.orbit != null && q != KCProxies.Star && q != KCProxies.Galaxy && (star != KCProxies.Star || KCCam.ProxyBodies.Contains(q)) && (big == null || q.Mass > big.Mass)) big = q;
            if (big == null) return new Vector3d(0, 0, 1); double UT = Planetarium.GetUniversalTime(); Vector3d a = KCCam.EqFromRelDir(big.orbit.getRelativePositionAtUT(UT).xzy), c = KCCam.EqFromRelDir(big.orbit.getOrbitalVelocityAtUT(UT).xzy); return Vector3d.Cross(a, c).normalized;
        }
        static double Pay(double kms) { double cost = 0.01 * massF * kms; if (!(cost > 0)) return 1; double k = Math.Max(0, Math.Min(1, Take(resExotic, cost))); if (k < 0.99) ScreenMessages.PostScreenMessage("Not enough exotic matter to match speed: " + ((1 - k) * kms).ToString("0", CI) + " km/s left over", 6f); return k; }

        public static string SpeedText { get { return Text(Speed); } }
        static string Text(double pcs)
        {
            double c = pcs / C_PC, ly = pcs * 3.261563777; if (pcs <= 0) return "holding"; if (c < 0.01) return (pcs * PCM / 1000).ToString("#,0", CI) + " km/s"; if (c < 1e6) return c.ToString(c < 10 ? "0.00" : c < 100 ? "0.0" : "#,0", CI) + " c";
            return ly < 1000 ? ly.ToString(ly < 10 ? "0.00" : "0.#", CI) + " ly/s" : ly < 1e6 ? (ly / 1000).ToString("#,0.#", CI) + " thousand ly/s" : (ly / 1e6).ToString("#,0.#", CI) + " million ly/s";
        }
        /// <summary>For the panel: the goal's name, how far, how long.</summary>
        public static bool GoalText(out string t)
        {
            t = null; Vessel v = FlightGlobals.ActiveVessel; if (v == null || v.orbit == null) return false; Vector3d to; double stop; string n; CelestialBody b; Vessel o; if (!Goal(v, out to, out stop, out n, out b, out o)) return false; t = n + " · " + KCCatalog.Dist(to.magnitude * PCM) + (On && Eta > 0 ? " · " + Eta.ToString("0") + " s" : ""); return true;
        }
        public static double ExoticLeft(Vessel v, out double max) { max = 0; if (v == null || !Ids()) return 0; double a; v.GetConnectedResourceTotals(resExotic, out a, out max); return a; }
    }

    /// <summary>A warp ring. The logic is KCWarp's; this holds its numbers, its light, its sound and the bubble. (Exotic matter is
    /// condensed by KSP's own converter module, in the part's config.)</summary>
    public class KCWarpDrive : PartModule
    {
        [KSPField] public float fieldRadius = 18f, fieldLength = 1.8f, spoolTime = 7f, ecSpool = 300f, ecCruise = 120f, exoticRate = 0.01f;
        [KSPField(guiName = "Warp drive", guiActive = true)] public string status = "ready";
        [KSPField(guiName = "Ship in the field", guiActiveEditor = true)] public string fits = "yes";
        [KSPField(guiName = "Match speed on exit", isPersistant = true, guiActive = true, guiActiveEditor = true), UI_Toggle(enabledText = "yes", disabledText = "no")] public bool matchSpeed = true;
        [KSPField(guiName = "Show the field", guiActiveEditor = true), UI_Toggle(enabledText = "yes", disabledText = "no")] public bool showField = false;
        [KSPEvent(guiName = "Engage warp drive", guiActive = true)] public void Go() { KCWarp.Toggle(vessel); }
        [KSPAction("Warp drive on / off")] public void GoAction(KSPActionParam p) { KCWarp.Toggle(vessel); }
        public override string GetInfo()
        {
            return "<b>Field:</b> " + (2 * fieldRadius).ToString("0") + " m across, " + (2 * fieldRadius * fieldLength).ToString("0") + " m long\nThe whole ship has to fit inside; several rings add up.\n\n<b>For a ship of 100 t:</b>\nBuilding the field: " + ecSpool.ToString("0") + " EC/s for " + spoolTime.ToString("0") + " s\nHolding it: up to " + ecCruise.ToString("0") + " EC/s\nExotic matter: up to " + (exoticRate * 60).ToString("0.##") + " a minute\n\nMass nearby holds it back: slow by a planet, fast between the stars. Set a target, then engage (" + KCKeys.AltName(KCKeys.Jump) + ").";
        }
        public override string GetModuleDisplayName() { return "Warp drive"; }

        readonly List<Material> mats = new List<Material>(); Light lamp; AudioSource snd, loop; GameObject bub; Mesh mesh; Color32[] cols; Vector3[] norm; Material bmat; float lit, nextFit; static readonly int E = Shader.PropertyToID("_EmissiveColor");
        public override void OnStart(StartState state)
        {
            foreach (Renderer r in part.FindModelComponents<Renderer>()) if (r.sharedMaterial != null && r.sharedMaterial.HasProperty(E)) mats.Add(r.material);
            if (!HighLogic.LoadedSceneIsFlight) return;
            snd = gameObject.AddComponent<AudioSource>(); loop = gameObject.AddComponent<AudioSource>(); foreach (AudioSource a in new[] { snd, loop }) { a.spatialBlend = 0.6f; a.minDistance = 25; a.maxDistance = 600; a.dopplerLevel = 0; a.playOnAwake = false; a.rolloffMode = AudioRolloffMode.Linear; } loop.loop = true; loop.clip = Clip("warp_hold");
            var g = new GameObject("glow"); g.transform.SetParent(part.transform, false); lamp = g.AddComponent<Light>(); lamp.type = LightType.Point; lamp.range = fieldRadius * 1.5f; lamp.color = new Color(0.45f, 0.65f, 1f); lamp.intensity = 0; lamp.renderMode = LightRenderMode.ForcePixel;
        }
        static AudioClip Clip(string n) { return GameDatabase.Instance.GetAudioClip("KerbalCosmos/Parts/Sounds/" + n); }
        /// <summary>0: building up, 1: going in, 2: coming out, 3: given up before it was built.</summary>
        public void Sound(int k)
        {
            if (snd == null) return; snd.Stop(); snd.volume = GameSettings.SHIP_VOLUME; AudioClip c = k == 3 ? null : Clip(k == 0 ? "warp_spool" : k == 1 ? "warp_in" : "warp_out"); if (c != null) snd.PlayOneShot(c); if (k < 2 && !loop.isPlaying && loop.clip != null) loop.Play();
        }

        void Update()
        {
            if (part == null || part.State == PartStates.DEAD) return; bool flight = HighLogic.LoadedSceneIsFlight, mine = flight && vessel != null && vessel == FlightGlobals.ActiveVessel; float k = mine ? KCWarp.On ? 1 : KCWarp.Spool : 0; lit += (k - lit) * (1 - Mathf.Exp(-Time.deltaTime / 0.25f));
            float w = Time.time, puls = 1 + 0.07f * Mathf.Sin(w * 9.1f) + 0.05f * Mathf.Sin(w * 23.7f), fl = mine ? KCWarp.Flash : 0; Color c = Color.Lerp(new Color(0.04f, 0.06f, 0.09f), new Color(0.55f, 0.85f, 1.5f), lit) * (lit > 0.01f ? puls : 1) + new Color(1, 1, 1) * (fl * 1.2f); c.a = 1; foreach (Material m in mats) if (m != null) m.SetColor(E, c);
            if (lamp != null) { lamp.intensity = lit * 1.6f + fl * 3f; lamp.enabled = lamp.intensity > 0.01f; }
            if (loop != null) { loop.volume = FlightDriver.Pause ? 0 : GameSettings.SHIP_VOLUME * 0.7f * lit; loop.pitch = 0.6f + 0.5f * lit; if (lit < 0.02f && loop.isPlaying && k <= 0) loop.Stop(); }
            if (flight) { Events["Go"].guiName = mine && KCWarp.State != KCWarp.Phase.Off ? "Drop out of warp" : "Engage warp drive"; status = !mine ? "ready" : KCWarp.On ? KCWarp.SpeedText : KCWarp.State == KCWarp.Phase.Spool ? "building the field " + (KCWarp.Spool * 100).ToString("0") + " %" : KCWarp.Note != "" ? KCWarp.Note : "ready"; }
            else if (HighLogic.LoadedSceneIsEditor && Time.unscaledTime > nextFit) { nextFit = Time.unscaledTime + 0.5f; Fit(); }
            Bubble(HighLogic.LoadedSceneIsEditor ? (showField ? 0.35f : 0) : mine ? Mathf.Max(KCWarp.On ? 0.55f : 0.35f * KCWarp.Spool * KCWarp.Spool, fl) : 0);
        }
        void Fit()
        {
            ShipConstruct s = EditorLogic.fetch != null ? EditorLogic.fetch.ship : null; if (s == null || s.parts == null) return; var r = new List<KCWarpDrive>(); foreach (Part p in s.parts) if (p != null) { KCWarpDrive d = p.FindModuleImplementing<KCWarpDrive>(); if (d != null) r.Add(d); }
            if (r.Count == 0) r.Add(this); int n = KCWarp.Outside(s.parts, r); fits = n == 0 ? "yes" : n + (n == 1 ? " part sticks out" : " parts stick out");
        }
        // the bubble: a faint skin that shows at its rim
        void Bubble(float a)
        {
            if (a <= 0.004f) { if (bub != null && bub.activeSelf) bub.SetActive(false); return; }
            if (bub == null)
            {
                const int NA = 26, NB = 52; var v = new List<Vector3>(); var t = new List<int>(); var uv = new List<Vector2>(); for (int i = 0; i <= NA; i++) for (int j = 0; j <= NB; j++) { float th = Mathf.PI * i / NA, ph = 2 * Mathf.PI * j / NB; v.Add(new Vector3(Mathf.Sin(th) * Mathf.Cos(ph), Mathf.Cos(th), Mathf.Sin(th) * Mathf.Sin(ph))); uv.Add(new Vector2(0.5f, 0.5f)); }
                for (int i = 0; i < NA; i++) for (int j = 0; j < NB; j++) { int p = i * (NB + 1) + j, q = p + NB + 1; t.AddRange(new[] { p, q, p + 1, p + 1, q, q + 1 }); }
                mesh = new Mesh(); mesh.SetVertices(v); mesh.SetUVs(0, uv); mesh.SetTriangles(t, 0); mesh.RecalculateBounds(); norm = v.ToArray(); cols = new Color32[norm.Length]; bub = new GameObject("warp field") { layer = 1 }; bub.transform.SetParent(part.transform, false); bub.AddComponent<MeshFilter>().sharedMesh = mesh; var r = bub.AddComponent<MeshRenderer>(); r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off; r.receiveShadows = false;
                bmat = new Material(Shader.Find("Legacy Shaders/Particles/Additive") ?? Shader.Find("KSP/Particles/Additive") ?? Shader.Find("Sprites/Default")); bmat.mainTexture = Texture2D.whiteTexture; if (bmat.HasProperty("_TintColor")) bmat.SetColor("_TintColor", new Color(0.5f, 0.5f, 0.5f, 0.5f)); r.sharedMaterial = bmat;
            }
            if (!bub.activeSelf) bub.SetActive(true); float sc = 1 / Mathf.Max(0.01f, part.transform.lossyScale.x), grow = HighLogic.LoadedSceneIsEditor ? 1 : 0.35f + 0.65f * Mathf.SmoothStep(0, 1, Mathf.Max(KCWarp.On ? 1 : KCWarp.Spool, KCWarp.Flash)); bub.transform.localScale = new Vector3(fieldRadius, fieldRadius * fieldLength, fieldRadius) * (sc * grow);
            Camera cam = HighLogic.LoadedSceneIsEditor ? (EditorLogic.fetch != null ? EditorLogic.fetch.editorCamera : null) : FlightCamera.fetch != null ? FlightCamera.fetch.mainCamera : null; if (cam == null) return; Vector3 e = bub.transform.InverseTransformPoint(cam.transform.position); bool inside = e.sqrMagnitude < 1; float w = Time.time;
            for (int i = 0; i < norm.Length; i++)
            {
                Vector3 n = norm[i], d = (e - n).normalized; float f = 1 - Mathf.Abs(Vector3.Dot(n, d)); f = f * f * f; float wave = 0.75f + 0.25f * Mathf.Sin(n.y * 9 + w * 5) * Mathf.Sin(n.x * 5 - w * 2.3f + n.z * 4), k = a * wave * (inside ? 0.35f * f + 0.02f : f + 0.03f), hue = 0.5f + 0.5f * Mathf.Sin(n.y * 3 + w * 0.7f);
                cols[i] = new Color(Mathf.Clamp01(k * (0.35f + 0.35f * hue)), Mathf.Clamp01(k * (0.65f - 0.15f * hue)), Mathf.Clamp01(k), Mathf.Clamp01(k));
            }
            mesh.colors32 = cols;
        }
        void OnDestroy() { if (bub != null) Destroy(bub); if (mesh != null) Destroy(mesh); if (bmat != null) Destroy(bmat); }
    }

    /// <summary>A containment cell: its core glows as full as it is.</summary>
    /// <summary>KSP's own converter under another name: mods that rebuild every converter they find (heat loops and the like) leave this one alone.</summary>
    public class KCCondenser : ModuleResourceConverter { }
    public class KCExoticCell : PartModule
    {
        [KSPField] public string resource = "KCExoticMatter"; readonly List<Material> mats = new List<Material>(); static readonly int E = Shader.PropertyToID("_EmissiveColor"); float now = -1;
        public override string GetModuleDisplayName() { return "Containment cell"; }
        public override string GetInfo() { return "Holds exotic matter for warp rings."; }
        public override void OnStart(StartState state) { foreach (Renderer r in part.FindModelComponents<Renderer>()) if (r.sharedMaterial != null && r.sharedMaterial.HasProperty(E)) mats.Add(r.material); }
        void Update()
        {
            if (part == null || mats.Count == 0) return; PartResource q = part.Resources[resource]; float f = q != null && q.maxAmount > 0 ? (float)(q.amount / q.maxAmount) : 0, want = 0.05f + 0.95f * Mathf.Sqrt(f); now = now < 0 ? want : Mathf.Lerp(now, want, 0.05f);
            float p = now * (1 + 0.06f * Mathf.Sin(Time.time * 2.1f) + 0.03f * Mathf.Sin(Time.time * 7.3f)); Color c = new Color(0.75f * p, 1.05f * p, 1.5f * p, 1); foreach (Material m in mats) if (m != null) m.SetColor(E, c);
        }
    }

    /// <summary>The drive's panel, right of the navball: speed, what holds it back, the way to the target.</summary>
    [KSPAddon(KSPAddon.Startup.Flight, false)]
    [DefaultExecutionOrder(20000)]                                                              // after KSP's speed display
    public class KCWarpUI : MonoBehaviour
    {
        static readonly CultureInfo CI = CultureInfo.InvariantCulture; bool hidden, has, shown; float next; GUIStyle box, big, line, btn, right; readonly KCGui.Panel place = new KCGui.Panel("warp");
        void Eva(ProtoCrewMember c, Part p, Transform t) { if (!KCWarp.On || FlightEVA.fetch == null) return; FlightEVA.fetch.overrideEVA = true; ScreenMessages.PostScreenMessage("Nobody leaves the ship while it is in warp", 4f); }
        void Awake() { KCWarp.Reset(); GameEvents.onAttemptEva.Add(Eva); GameEvents.onHideUI.Add(H); GameEvents.onShowUI.Add(S); }
        void OnDestroy() { KCWarp.Reset(); GameEvents.onAttemptEva.Remove(Eva); GameEvents.onHideUI.Remove(H); GameEvents.onShowUI.Remove(S); }
        void H() { hidden = true; } void S() { hidden = false; }
        void Update() { if (Time.unscaledTime > next) { next = Time.unscaledTime + 1; has = KCWarp.State != KCWarp.Phase.Off || KCWarp.HasDrive(FlightGlobals.ActiveVessel); } }
        void LateUpdate()
        {
            // the speed above the navball
            KSP.UI.Screens.Flight.SpeedDisplay d = KSP.UI.Screens.Flight.SpeedDisplay.Instance; if (d == null || d.textSpeed == null || d.textTitle == null) return;
            if (KCWarp.On) { shown = true; d.textTitle.text = "Warp"; d.textSpeed.text = KCWarp.SpeedText; } else if (shown) { shown = false; d.textTitle.text = FlightGlobals.speedDisplayMode.displayDescription(); }
        }
        void OnGUI()
        {
            Vessel v = FlightGlobals.ActiveVessel; if (KCWarp.Flash > 0.02f && Event.current.type == EventType.Repaint && !MapView.MapIsEnabled && !KCCam.Active) { float f = KCWarp.Flash; GUI.color = new Color(0.78f, 0.9f, 1f, 0.45f * f * f * f); GUI.DrawTexture(new Rect(0, 0, Screen.width, Screen.height), Texture2D.whiteTexture); GUI.color = Color.white; }
            if (hidden || !has || v == null || v.LandedOrSplashed || KCCam.Active || KCGui.Loading) return;
            if (box == null) { var bg = new Texture2D(1, 1); bg.SetPixel(0, 0, new Color(0.02f, 0.04f, 0.09f, 0.78f)); bg.Apply(); box = new GUIStyle(GUI.skin.box); box.normal.background = bg; line = new GUIStyle(GUI.skin.label) { fontSize = 12, wordWrap = false, clipping = TextClipping.Clip }; line.normal.textColor = new Color(0.82f, 0.92f, 1f); right = new GUIStyle(line) { alignment = TextAnchor.UpperRight }; big = new GUIStyle(line) { fontSize = 17, fontStyle = FontStyle.Bold }; big.normal.textColor = new Color(0.55f, 0.85f, 1f); btn = new GUIStyle(GUI.skin.button) { fontSize = 12 }; }
            KCGui.Begin(); Rect r = place.At(new Rect(KCGui.W * 0.5f + 235, KCGui.H - 118, 310, 110)); KCGui.AddK(r); GUI.Box(r, GUIContent.none, box); string g; double max, em = KCWarp.ExoticLeft(v, out max); float x = r.x + 9, y = r.y + 5; bool off = KCWarp.State == KCWarp.Phase.Off;
            GUI.Label(new Rect(x, y, 200, 24), KCWarp.On ? KCWarp.SpeedText : off ? "Warp drive" : "Building the field " + (KCWarp.Spool * 100).ToString("0") + " %", big); if (KCWarp.On) GUI.Label(new Rect(r.xMax - 196, y + 3, 100, 20), em.ToString("0.0", CI) + " exotic", right); if (GUI.Button(new Rect(r.xMax - 92, y, 84, 24), off ? "Engage" : "Drop out", btn)) KCWarp.Toggle(v); y += 26;
            GUI.Label(new Rect(x, y, 295, 20), KCWarp.GoalText(out g) ? "To " + g : "No target: it flies where it points", line); y += 18; GUI.Label(new Rect(x, y, 295, 20), KCWarp.Note != "" ? KCWarp.Note : KCWarp.On && KCWarp.Held != "" ? "Held back by " + KCWarp.Held : off ? "Ready" : "", line); y += 22;
            KCWarp.Auto = GUI.Toggle(new Rect(x, y, 140, 20), KCWarp.Auto, " Steer to the target"); if (KCWarp.On) KCWarp.Lever = GUI.HorizontalSlider(new Rect(x + 150, y + 6, 140, 14), KCWarp.Lever, 0, 1); else GUI.Label(new Rect(x + 150, y, 145, 20), "Exotic matter " + em.ToString("0.0", CI) + " / " + max.ToString("0", CI), line);
            place.Drag(r);
        }
    }
}
