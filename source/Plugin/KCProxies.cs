// KerbalCosmos: procedural star systems as real KSP bodies ("system swap", stage 1).
// GameData/KerbalCosmos/Proxies holds a pool of spare Kopernicus bodies: one star (KC_Star, a second Kopernicus star with
// its own light) and KC_P00.. (planets and moons). When Free camera comes within 0.05 pc of a star that has a procedural system
// (KCPlanets), the pool is reshaped into that system: mass, radius, rotation, display names, orbits (from KCPlanets' own
// the map then work there like at home. Alt+O (Free camera, a planet of the bound system selected) puts the active craft in
// orbit around it.
// Where the star is: KSP needs every body to orbit something, so KC_Star "orbits" the home Sun on a slow circular orbit
// through the star's catalog position now (a nearly radial one broke patched conics with NaNs). Its drift never shows:
// the view and Free camera are placed relative to the star. Precision: KSP anchors its world at the active craft's body and derives the parents from it
// (OrbitDriver.reverse), so with the craft in the bound system the bound bodies are exact even in another galaxy; the
// coarse number is the home Sun's position, which nothing near the craft uses.
// Only one system is bound at a time and it is not swapped while any vessel orbits or sits on a bound body.
// Persistence: the bound system (star key + generator inputs + exact position) is saved in the game (KCProxyScenario)
// and rebuilt before vessels load.
using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace KerbalCosmos
{
    public static partial class KCProxies
    {
        public const string STAR = "KC_Star", PREFIX = "KC_P";
        const double G = 6.67408e-11, AU = 1.495978707e11, PCM = 3.0856775814913673e16, YEAR_S = 365.25 * 86400.0;
        // gravitational parameter per solar mass consistent with KCPlanets' periods (P = 365.25 d sqrt(a^3 / M))
        static readonly double MU_SUN = 4 * Math.PI * Math.PI * AU * AU * AU / (YEAR_S * YEAR_S);
        const double EARTH_IN_SUN = 3.0034e-6;

        public static CelestialBody Star, Galaxy;
        public static readonly List<CelestialBody> Pool = new List<CelestialBody>();
        public static KCPlanets.Sys Bound;
        static readonly Dictionary<KCPlanets.Body, CelestialBody> byBody = new Dictionary<KCPlanets.Body, CelestialBody>();
        static readonly Dictionary<CelestialBody, double> baseRadius = new Dictionary<CelestialBody, double>();
        static readonly Dictionary<CelestialBody, Vector3> baseScale = new Dictionary<CelestialBody, Vector3>();
        static bool found; static string lastBlock = ""; static float nextTry;
        static Material hidden;

        /// <summary>The procedural body a bound proxy shows, or null.</summary>
        public static KCPlanets.Body BodyOf(CelestialBody cb) { if (cb == null) return null; foreach (KeyValuePair<KCPlanets.Body, CelestialBody> kv in byBody) if (kv.Value == cb) return kv.Key; return null; }
        // ---- v58 rings in KSP itself: Kopernicus' Ring, set up like RSS Saturn's (its texture, shader settings), sized and
        static readonly List<GameObject> ringObjs = new List<GameObject>(); static readonly List<Texture2D> ringPics = new List<Texture2D>();
        // v61: whatever Kopernicus does with the radii (v58: 4x small, v60: still inside the planet), once the ring is built its
        // real size is measured against the planet's and the radii corrected (planet radius = scaled mesh radius x world scale)
        class RingCheck { public GameObject go; public KCPlanets.Body b; public CelestialBody cb; public Component comp; public Type t; public float fix; public int tries; }
        static readonly List<RingCheck> ringCheck = new List<RingCheck>();
        /// <summary>Giants are shown leaning on their own axis, with their belts and rings, in the plane their moons go round in. KSP turns every
        /// body about the same direction, and with no ground to stand on nobody can tell the difference from below. After KSP has placed them.</summary>
        public static void Tilt()
        {
            if (Bound == null) return; Vector3 pole = (Vector3)KCCam.RelDirFromEq(new Vector3d(0, 0, 1));
            foreach (KeyValuePair<KCPlanets.Body, CelestialBody> kv in byBody) { KCPlanets.Body b = kv.Key; if (b.type != 2 && b.type != 4 || b.axis.z == 1 || kv.Value == null || kv.Value.scaledBody == null) continue; kv.Value.scaledBody.transform.rotation = Quaternion.FromToRotation(pole, (Vector3)KCCam.RelDirFromEq(b.axis)) * kv.Value.bodyTransform.rotation; }
        }
        public static void FixRings()
        {
            for (int i = ringCheck.Count - 1; i >= 0; i--)
            {
                RingCheck rc = ringCheck[i];
                try
                {
                    if (rc.go == null || rc.cb == null || rc.cb.scaledBody == null) { ringCheck.RemoveAt(i); continue; }
                    MeshFilter rf = rc.go.GetComponent<MeshFilter>(), pf = rc.cb.scaledBody.GetComponent<MeshFilter>();
                    if (rf == null || rf.sharedMesh == null || pf == null || pf.sharedMesh == null) continue;           // not built yet
                    Bounds rb = rf.sharedMesh.bounds;
                    float ringR = Mathf.Max(rb.extents.x, rb.extents.z) * rc.go.transform.lossyScale.x;
                    float planetR = pf.sharedMesh.bounds.extents.x * rc.cb.scaledBody.transform.lossyScale.x;
                    if (ringR <= 0 || planetR <= 0) { ringCheck.RemoveAt(i); continue; }
                    float k = (float)(rc.b.rOut * planetR / ringR);
                    Debug.Log("[KerbalCosmos.Proxies] ring of " + rc.b.name + ": outer " + (ringR / planetR).ToString("0.00") + " planet radii, wanted " + rc.b.rOut.ToString("0.00") + (Mathf.Abs(k - 1) > 0.03f && rc.tries < 2 ? ", rebuilding x" + k.ToString("0.000") : ""));
                    ringCheck.RemoveAt(i);
                    if (Mathf.Abs(k - 1) <= 0.03f || rc.tries >= 2) { rc.go.name = rc.cb.bodyName + "Ring"; KCSkies.Again(rc.cb); continue; }      // the name Scatterer looks for: the ring's shadow on planet and air
                    // rebuild: same settings, radii scaled
                    var go = new GameObject("KCRing"); go.layer = rc.go.layer;
                    go.transform.parent = rc.cb.scaledBody.transform; go.transform.localPosition = Vector3.zero; go.transform.localRotation = Quaternion.identity; go.transform.localScale = Vector3.one;
                    go.SetActive(false);
                    Component r = go.AddComponent(rc.t);
                    foreach (FieldInfo f in rc.t.GetFields(BindingFlags.Public | BindingFlags.Instance))
                        if (f.Name != "ringMr" && f.Name != "components") { try { f.SetValue(r, f.GetValue(rc.comp)); } catch (Exception) { } }
                    float ir = (float)rc.t.GetField("innerRadius").GetValue(rc.comp), or = (float)rc.t.GetField("outerRadius").GetValue(rc.comp);
                    Set(rc.t, r, "innerRadius", ir * k); Set(rc.t, r, "outerRadius", or * k);
                    go.SetActive(true);
                    ringObjs.Remove(rc.go); UnityEngine.Object.Destroy(rc.go);
                    ringObjs.Add(go); ringCheck.Add(new RingCheck { go = go, b = rc.b, cb = rc.cb, comp = r, t = rc.t, fix = rc.fix * k, tries = rc.tries + 1 });
                }
                catch (Exception e) { Debug.LogWarning("[KerbalCosmos.Proxies] ring check: " + e.Message); ringCheck.RemoveAt(i); }
            }
        }
        static void ProxyRings()
        {
            foreach (GameObject g in ringObjs) if (g != null) UnityEngine.Object.Destroy(g);
            ringObjs.Clear(); ringCheck.Clear();
            try
            {
                Type tRing = Type.GetType("Kopernicus.Components.Ring, Kopernicus"); if (tRing == null) return;
                CelestialBody sat = FlightGlobals.Bodies.Find(x => x != null && x.bodyName == "Saturn");
                Component src = sat != null && sat.scaledBody != null ? sat.scaledBody.GetComponentInChildren(tRing, true) : null;
                foreach (Texture2D old in ringPics) if (old != null) UnityEngine.Object.Destroy(old); ringPics.Clear();
                string[] skip = { "ringMr", "components", "referenceBody", "referenceBodyIsReady", "brightestStar", "rotation" };
                foreach (KeyValuePair<KCPlanets.Body, CelestialBody> kv in byBody)
                {
                    KCPlanets.Body b = kv.Key; CelestialBody cb = kv.Value;
                    if (!b.ring || cb.scaledBody == null) continue;
                    var go = new GameObject("KCRing"); go.layer = cb.scaledBody.layer;
                    go.transform.parent = cb.scaledBody.transform; go.transform.localPosition = Vector3.zero; go.transform.localRotation = Quaternion.identity; go.transform.localScale = Vector3.one;
                    go.SetActive(false);
                    Component r = go.AddComponent(tRing);
                    if (src != null) foreach (FieldInfo f in tRing.GetFields(BindingFlags.Public | BindingFlags.Instance))
                        if (Array.IndexOf(skip, f.Name) < 0) { try { f.SetValue(r, f.GetValue(src)); } catch (Exception) { } }
                    if (src == null) { var flat = new FloatCurve(); flat.Add(0, 1, 0, 0); flat.Add(360, 1, 0, 0); Set(tRing, r, "innerMultCurve", flat); Set(tRing, r, "outerMultCurve", flat); Set(tRing, r, "useNewShader", true); Set(tRing, r, "planetRadius", (float)(cb.Radius / ScaledSpace.ScaleFactor)); }
                    // a picture of its own, the same one our own sky shows from afar (it was Saturn's, on every planet)
                    Texture2D pic = KCRings.Picture(b); ringPics.Add(pic); Set(tRing, r, "texture", pic); Set(tRing, r, "backlitTexture", null); Set(tRing, r, "innerShadeTexture", null); Set(tRing, r, "innerShadeTiles", 0); Set(tRing, r, "tiles", 0); Set(tRing, r, "steps", 360);
                    // Kopernicus: radius / the body's localScale.x = mesh units, then scaled back (RSS: mesh radius 1000). Ours: the
                    // pool's cached mesh, whatever its radius: the ring in planet radii from the mesh itself (v58 had it 4x small)
                    MeshFilter smf = cb.scaledBody.GetComponent<MeshFilter>();
                    float meshR = smf != null && smf.sharedMesh != null ? smf.sharedMesh.bounds.extents.x : 1000f;
                    Set(tRing, r, "innerRadius", (float)(b.rIn * meshR)); Set(tRing, r, "outerRadius", (float)(b.rOut * meshR));
                    Set(tRing, r, "rotation", Quaternion.identity); Set(tRing, r, "lockRotation", false); Set(tRing, r, "longitudeOfAscendingNode", 0f);
                    float pr = 0; try { pr = (float)tRing.GetField("planetRadius").GetValue(src); } catch (Exception) { }
                    if (pr > 0 && sat != null && sat.Radius > 0) Set(tRing, r, "planetRadius", (float)(pr * cb.Radius / sat.Radius));
                    Color c = KCRings.Tint(b); c.a = KCPlanets.RingDensity(b); Set(tRing, r, "color", c);
                    go.SetActive(true);
                    ringObjs.Add(go); ringCheck.Add(new RingCheck { go = go, b = b, cb = cb, comp = r, t = tRing, fix = 1f });
                    KCPlanets.RingPlane(b, b.axis);
                }
                if (ringObjs.Count > 0) Debug.Log("[KerbalCosmos.Proxies] rings: " + ringObjs.Count + " Kopernicus rings ");
            }
            catch (Exception e) { Debug.LogWarning("[KerbalCosmos.Proxies] rings: " + e.Message); }
        }
        // v60: fast-spinning fluid bodies flatten (RSS: Jupiter 6.5 %, Saturn 9.8 %, from oblate PQS mods and meshes). From the
        // spin and mass: q = w^2 R^3 / GM, f ~ 0.75 q (Jupiter: q 0.089, f 0.065), at most 20 %. Rocky bodies barely flatten
        // (Earth 0.3 %, a tidally locked moon far less): only giants get it, on the scaled body (no solid ground to reshape).
        static void Oblate(CelestialBody cb, KCPlanets.Body b, double mu, double rot)
        {
            if (cb.scaledBody == null) return;
            if (b.type != 2 && b.type != 4) return;
            double w = 2 * Math.PI / Math.Max(1.0, rot), q = w * w * b.R * b.R * b.R / Math.Max(1.0, mu);
            double f = Math.Min(0.2, 0.75 * q);
            if (f < 0.003) return;
            Vector3 sc = cb.scaledBody.transform.localScale;
            cb.scaledBody.transform.localScale = new Vector3(sc.x, sc.x * (float)(1 - f), sc.z);
            Debug.Log("[KerbalCosmos.Proxies] " + b.name + ": oblate " + (f * 100).ToString("0.0") + " % (spin " + (rot / 3600).ToString("0.0") + " h)");
        }
        static void Set(Type t, object o, string f, object v) { try { FieldInfo fi = t.GetField(f); if (fi != null) fi.SetValue(o, v); } catch (Exception) { } }

        public static bool TryGet(KCPlanets.Body b, out CelestialBody cb) { cb = null; return b != null && Bound != null && byBody.TryGetValue(b, out cb) && cb != null; }

        public static string WhyNot(KCPlanets.Body b)
        {
            if (!Find()) return "Not a KSP body: the proxy bodies (GameData/KerbalCosmos/Proxies) are not installed";
            if (b.sys != null && b.sys == Bound) return "Not a KSP body: more bodies than the " + Pool.Count + " proxies";
            if (b.sys != null && b.sys.bodies.Count > 0 && ActiveInBound()) return KCKeys.AltName(KCKeys.Orbit) + ": brings your craft here and makes this system real";
            if (lastBlock.Length > 0) return "Not a KSP body yet: " + lastBlock;
            return "Becomes a real KSP body once you are within 0.05 pc of its star";
        }

        static bool Find()
        {
            if (found) return Star != null;
            if (FlightGlobals.Bodies == null || FlightGlobals.Bodies.Count == 0) return false;
            found = true;
            foreach (CelestialBody b in FlightGlobals.Bodies)
            {
                if (b == null) continue;
                if (b.bodyName == STAR) Star = b;
                else if (b.bodyName == "KCR_Galaxy") Galaxy = b;
                else if (b.bodyName.StartsWith(PREFIX)) Pool.Add(b);
            }
            Pool.Sort((x, y) => string.CompareOrdinal(x.bodyName, y.bodyName));
            foreach (CelestialBody b in Pool) Remember(b);
            if (Star != null) Remember(Star);
            if (Galaxy != null) Remember(Galaxy);
            foreach (CelestialBody b in Pool) reserve.Add(b); if (Star != null) HookPaths();
            Debug.Log("[KerbalCosmos.Proxies] " + (Star != null ? "star + " + Pool.Count + " proxy bodies found" : "no proxy bodies (GameData/KerbalCosmos/Proxies missing): procedural systems stay visual only"));
            return Star != null;
        }
        // KSP works out, every frame, whether the path ahead meets any body there is. Not with the bodies kept in reserve and not
        // with the far star: that took time and wrote thousands of lines into the log. (Between the stars: KCSafety.CalculatePatch.)
        static readonly HashSet<CelestialBody> reserve = new HashSet<CelestialBody>(); static PatchedConics.CheckEncounterDelegate encounterWas;
        static void HookPaths()
        {
            if (encounterWas != null) return; encounterWas = PatchedConics.CheckEncounter;
            PatchedConics.CheckEncounter = (p, next, t, sec, target, pars, log) => { CelestialBody b = sec != null ? sec.celestialBody : null; return b != null && !ReferenceEquals(b, Star) && !ReferenceEquals(b, Galaxy) && !reserve.Contains(b) && encounterWas(p, next, t, sec, target, pars, log); };
        }
        /// <summary>A pool body that is a planet or moon of the bound system now.</summary>
        public static bool InUse(CelestialBody b) { return b != null && Bound != null && byBody.ContainsValue(b); }
        static void Remember(CelestialBody b)
        {
            baseRadius[b] = b.Radius;
            if (b.scaledBody != null) baseScale[b] = b.scaledBody.transform.localScale;
        }

        /// <summary>Called every frame in flight: binds the procedural system Free camera is in.</summary>
        public static void Tick()
        {
            RefreshKept(); if (!KCCam.Active || Time.unscaledTime < nextTry) return;
            KCPlanets.Sys s = KCPlanets.Nearest;
            if (s == null || s == Bound || s.bodies.Count == 0 || cannot.Contains(s.key)) return;
            if (!Find()) return;
            if (ActiveInBound())
            {
                string why = "your craft is in " + (Bound != null ? Bound.starName : "the bound system") + " (" + KCKeys.AltName(KCKeys.Orbit) + " on a planet here brings it along)";
                nextTry = Time.unscaledTime + 1f; if (why != lastBlock) { lastBlock = why; Debug.Log("[KerbalCosmos.Proxies] " + s.starName + " stays visual only: " + why); }
                return;
            }
            lastBlock = "";
            // the old system goes, the new one's planets come one by one, and when all are there it is bound
            if (Bound != null) { string old = KCNames.Star(Bound.starName); int n = ParkCraft(); Release(); if (n > 0) ScreenMessages.PostScreenMessage(n + " craft wait in " + old + " (they are back when you return, or see " + KCKeys.AltName(KCKeys.Fleet) + ")", 6f); return; }
            if (Prepare(s)) { nextTry = Time.unscaledTime + 1f; Switch(s); }
        }

        static bool InBound(Vessel v) { CelestialBody rb = v != null && v.orbit != null ? v.orbit.referenceBody : null; return rb != null && (rb == Star || Pool.Contains(rb)); }
        static bool ActiveInBound() { return InBound(FlightGlobals.ActiveVessel); }

        /// <summary>Binds another system: craft in the old one (except the active one, which the caller moves) wait there,
        /// craft that waited in the new one come back.</summary>
        static void Switch(KCPlanets.Sys s)
        {
            if (s == null || s == Bound) return; KCPlanets.Sys was = Bound; string oldName = was != null ? KCNames.Star(was.starName) : ""; int nPark = ParkCraft(); Bind(s); int nBack = Bound == s ? BringBack() : 0;
            if (Bound != s) { if (was != null) { Bind(was); BringBack(); } ScreenMessages.PostScreenMessage("The planets of " + KCNames.Star(s.starName) + " could not be made (see KSP.log)", 6f); return; }
            if (nPark > 0 || nBack > 0)
                ScreenMessages.PostScreenMessage((nPark > 0 ? nPark + " craft wait in " + oldName + " (they are back when you return, or see " + KCKeys.AltName(KCKeys.Fleet) + "). " : "") + (nBack > 0 ? nBack + " craft back in " + KCNames.Star(s.starName) + "." : ""), 6f);
        }

        /// <summary>How the bound star moves.</summary>
        public static KCTime.Path BoundPath;
        /// <summary>The bound star goes on along its way with the universe clock, and everything counted from it.</summary>
        public static void MoveBound()
        {
            if (Bound == null || !BoundPath.ok) return; Vector3d O, l; BoundPath.At(KCTime.Years, out O, out l);
            Bound.starOrigin = O; Bound.starLocal = l; if (KCCam.ProxyStar != null) { KCCam.ProxyOriginPc = O; KCCam.ProxyLocalPc = l; }
        }
        /// <summary>The way of a system's star: the one the star field gave it, or (saved games of older versions) found from its
        /// number and where it was at a universe year.</summary>
        static KCTime.Path PathFor(KCPlanets.Sys s, double years)
        {
            if (s.path.ok) return s.path; long kind = s.key >> 56, low = s.key & ((1L << 56) - 1);
            if (kind == 0 && s.key >= 0 && s.key < KCCatalog.StarCount) return KCTime.Path.Star((int)s.key);
            if (kind == 2 && low < KCMulti.Count) return KCTime.Path.Comp((int)low);
            int k; KCTime.Gal g = KCTime.HostAt(s.starOrigin + s.starLocal - KCTime.ShiftAt(years), out k);
            return KCTime.Path.From(s.starOrigin, s.starLocal, years, g, g.ok ? ProcStars.StreamOf(low, 4.83 - 2.5 * Math.Log10(Math.Max(1e-9, s.Lv))) : -1);
        }
        // what the bodies were given: a system that is bound again (quickload, another scene) finds them as it left them
        static KCPlanets.Sys built;
        static bool Intact(KCPlanets.Sys s)
        {
            if (s == null || s != built || byBody.Count == 0) return false; foreach (KeyValuePair<KCPlanets.Body, CelestialBody> kv in byBody) if (kv.Value == null || kv.Value.Radius != kv.Key.R || kv.Value.orbit == null || kv.Value.orbit.semiMajorAxis != kv.Key.a * AU || kv.Value.orbit.referenceBody != (kv.Key.parent != null ? byBody[kv.Key.parent] : Star)) return false; return true;
        }
        // ---- the shape of the planets (size, gravity, ground, air: what takes time) goes onto the spare bodies one after the other. Where a
        // system is seen coming (the free camera close to a star, a craft on its way in) that is done ahead, a body a frame, and the
        // moment it becomes real costs next to nothing. The bodies of a system that is left get rid of it the same way.
        static KCPlanets.Sys shaping; static List<KCPlanets.Body> give = new List<KCPlanets.Body>(); static int shaped;
        static readonly HashSet<CelestialBody> bare = new HashSet<CelestialBody>(); static readonly List<CelestialBody> strip = new List<CelestialBody>(); static readonly HashSet<long> cannot = new HashSet<long>();
        /// <summary>One planet more of this system; true: all are there.</summary>
        static bool ShapeNext(KCPlanets.Sys s)
        {
            if (shaping != s) { shaping = s; give = Slots(s); shaped = 0; } if (shaped >= give.Count) return true; KCPlanets.Body b = give[shaped]; CelestialBody cb = Pool[shaped]; bare.Remove(cb); strip.Remove(cb); double mu = MU_SUN * b.massE * EARTH_IN_SUN;
            double rot = KCPlanets.Spin(b);
            SetPhysics(cb, b.R, mu, rot); Oblate(cb, b, mu, rot); KCGround.Attach(cb, b, b.R, mu);
            // science: worth more than anything at home (KCAtmo sets the heights)
            KCWorlds.Worth(cb);
            KCAtmo.Apply(cb, b, b.R, mu); return ++shaped >= give.Count;
        }
        /// <summary>Ahead of time, a body each call: true when the system can be bound at once. Only while no system is bound.</summary>
        static bool Prepare(KCPlanets.Sys s)
        {
            if (Bound != null || cannot.Contains(s.key) || !Find()) return Bound == s; try { return ShapeNext(s); } catch (Exception e) { Debug.LogError("[KerbalCosmos.Proxies] " + s.starName + ": " + e); shaping = null; cannot.Add(s.key); return false; }
        }
        static void Strip(CelestialBody cb)
        {
            int i = Pool.IndexOf(cb); if (shaping != null && i < shaped) shaping = null; double r0, R = baseRadius.TryGetValue(cb, out r0) ? r0 : 1e6; SetPhysics(cb, R, 1e9, 86400.0); KCGround.Attach(cb, null, R, 1e9); cb.tidallyLocked = false; cb.inverseRotThresholdAltitude = 0; bare.Add(cb);
        }
        /// <summary>Every frame: a spare body that still is what it was in the system that was left.</summary>
        public static void StripNext() { if (strip.Count == 0 || (shaping != null && shaped < give.Count && Bound == null)) return; CelestialBody cb = strip[strip.Count - 1]; strip.RemoveAt(strip.Count - 1); if (!byBody.ContainsValue(cb) && !bare.Contains(cb)) Try("spare body", () => Strip(cb)); }

        /// <summary>A star system becomes real: the spare bodies take the shape of its planets and moons. All or nothing: if it does
        /// not work, no system is bound and the spare bodies are put away (Bound says which it is).</summary>
        public static void Bind(KCPlanets.Sys s)
        {
            if (s == null || !Find()) return; CelestialBody sun = FlightGlobals.Bodies[0]; double UT = Planetarium.GetUniversalTime(), dTrue, soi, d; var clock = System.Diagnostics.Stopwatch.StartNew(); bool again = false;
            if (CruiseOn) { SetAdrift(FlightGlobals.ActiveVessel); CruiseOn = false; Drifted(); }       // craft between the stars go on by themselves
            try
            {
                again = Intact(s); KCTime.Path path = PathFor(s, KCTime.Years);
                if (!again)
                {
                    Unbind(false); built = null;
                    SetPhysics(Star, KCPlanets.StarRadiusM(s), MU_SUN * s.massSol, 25.0 * 86400.0);
                    while (!ShapeNext(s)) { } for (int i = 0; i < give.Count; i++) { byBody[give[i]] = Pool[i]; reserve.Remove(Pool[i]); Pool[i].tidallyLocked = give[i].parent != null; }
                    foreach (KeyValuePair<KCPlanets.Body, CelestialBody> kv in byBody) SetOrbit(kv.Value, kv.Key.parent != null ? byBody[kv.Key.parent] : Star, kv.Key);
                    foreach (CelestialBody cb in byBody.Values)
                    {
                        CelestialBody parent = cb.orbit.referenceBody;
                        cb.sphereOfInfluence = cb.orbit.semiMajorAxis * Math.Pow(cb.Mass / parent.Mass, 0.4);
                        cb.hillSphere = cb.orbit.semiMajorAxis * (1 - cb.orbit.eccentricity) * Math.Pow(cb.Mass / (3 * parent.Mass), 1.0 / 3.0);
                        double room = cb.sphereOfInfluence - cb.Radius; if (room > 0 && cb.inverseRotThresholdAltitude > 0.5 * room) cb.inverseRotThresholdAltitude = (float)(0.5 * room);      // (a tiny moon: not in all of its sphere)
                    }
                }
                Vector3d starPc = s.starOrigin + s.starLocal;
                // v54: KSP holds the system NEAR home, in the star's true direction: a double counted from the Sun steps by
                // ~1e10 m at 3 Gpc (planets drawn 0.1 AU off, craft physics impossible). 4 spheres of influence out (2 pc at
                // least) its sphere stays clear of the home system and the cruise's 1 pc edge; positions step by < 0.1 km.
                // Nothing maps KSP's absolute position to the universe: Free camera works relative to the star (ProxyOriginPc /
                // ProxyLocalPc are the true place) and KCCam.RelFromWorld converts the rest. Nearer stars keep their distance.
                double soiFull = 2.0e5 * AU * Math.Pow(s.massSol, 1.0 / 3.0);
                dTrue = starPc.magnitude * PCM; Vector3d r = ToOrbitFrame(starPc.normalized * Math.Min(dTrue, Math.Max(4 * soiFull, 2 * PCM)));       // from the Sun, equatorial metres
                d = r.magnitude; ParkGalaxy(UT);
                // circular (a nearly radial orbit made KSP's patched conics NaN). Free camera places the camera relative to this star,
                // never through its parent
                Vector3d side = Vector3d.Cross(r, Math.Abs(r.normalized.z) < 0.9 ? new Vector3d(0, 0, 1) : new Vector3d(1, 0, 0)).normalized;
                SetOrbit(Star, sun, r, side * Math.Sqrt(sun.gravParameter / d), UT);
                soi = Math.Min(0.25 * d, soiFull); Star.sphereOfInfluence = soi; Star.hillSphere = soi;
                int k = 0; if (!again) foreach (CelestialBody cb in Pool) if (!byBody.ContainsValue(cb)) Park(cb, k++, UT);       // the spare ones: far out around the star
                Bound = s; BoundPath = s.path = path; built = s; ApplyNames(); MoveBound(); Refresh();
            }
            catch (Exception e)
            {
                Debug.LogError("[KerbalCosmos.Proxies] " + s.starName + " could not be made real: " + e); built = shaping = null; cannot.Add(s.key); byBody.Clear();
                try { Release(); } catch (Exception f) { Debug.LogError("[KerbalCosmos.Proxies] " + f); } return;
            }
            // from here on it is only looks: whatever fails, the system is there
            Try("star", () => { KCSuns.SetLight(Star, s.L, s.teff); if (!again) KCGroundTex.Forget(byBody.Keys); });
            Try("map", () => { foreach (CelestialBody cb in Pool) { Hide(cb); MapLines(cb, byBody.ContainsValue(cb)); } Hide(Star); MapLines(Star, false); KCScaledMaps.Begin(byBody); });
            Try("rings", () => { if (!again || ringObjs.Exists(g => g == null)) ProxyRings(); });
            Try("camera", Publish);
            Try("worlds", KCWorlds.Sync);
            Try("clouds", () =>
            {
                var vis = new List<KCVisuals.Entry>();                                          // clouds and skies for the new bodies (EVE, scatterer)
                foreach (KeyValuePair<KCPlanets.Body, CelestialBody> kv in byBody)
                {
                    KCAtmo.Info ai; bool air = KCAtmo.Last.TryGetValue(kv.Value, out ai);
                    vis.Add(new KCVisuals.Entry { b = kv.Key, cb = kv.Value, air = ai, hasAir = air && kv.Value.atmosphere, sea = kv.Value.ocean });
                }
                KCVisuals.Set(vis);
            });
            // check: KSP's position of the first planet against KCPlanets' own (frames and gravity must agree)
            string chk = ""; foreach (KeyValuePair<KCPlanets.Body, CelestialBody> kv in byBody) { Vector3d ksp = KCCam.EqFromRelDir(kv.Value.orbit.getRelativePositionAtUT(UT).xzy), own = KCPlanets.RelPosM(kv.Key, UT / 86400.0); chk = ", " + kv.Key.name + " in KSP " + (ksp - own).magnitude.ToString("0.###") + " m off"; break; }
            Debug.Log("[KerbalCosmos.Proxies] bound " + s.starName + (again ? " again" : "") + " (key " + s.key + "): star M " + s.massSol.ToString("0.###") + " Msun, R " + (Star.Radius / 6.957e8).ToString("0.###") +
                      " Rsun, " + byBody.Count + " of " + s.bodies.Count + " bodies, SOI " + (soi / AU).ToString("0") + " AU, " + (dTrue / PCM).ToString("0.###") + " pc from Sol (held by KSP " + (d / PCM).ToString("0.###") + " pc out)" + chk + "; " + clock.ElapsedMilliseconds + " ms");
        }
        static void Try(string what, Action a) { try { a(); } catch (Exception e) { Debug.LogError("[KerbalCosmos.Proxies] " + what + ": " + e); } }

        // the spare "galaxy" body of older versions: out of the way (the pull of galaxies is KCNav's)
        static void ParkGalaxy(double UT)
        {
            if (Galaxy == null) return; SetPhysics(Galaxy, 1e10, 1e9, 1e9); CelestialBody sun = Planetarium.fetch.Sun;
            SetOrbit(Galaxy, sun, new Vector3d(2e17, 0, 0), new Vector3d(0, 0, Math.Sqrt(sun.gravParameter / 2e17)), UT);
            Galaxy.sphereOfInfluence = 1e7; Galaxy.hillSphere = 1e7; Galaxy.bodyDisplayName = "(unused)^N"; Galaxy.orbitDriver.updateFromParameters(); Hide(Galaxy); MapLines(Galaxy, false);
        }

        /// <summary>The bound system put away: its craft (but the active one and those that come along) wait in it, no system is bound.</summary>
        static void ParkBound()
        {
            if (Bound == null) return; string name = Bound.starName; int n = ParkCraft(); Release();
            Debug.Log("[KerbalCosmos.Proxies] " + name + " put away (" + n + " craft wait there)");
        }
        /// <summary>No system is bound: all spare bodies far out of the way, without air, ground, names or lines on the map.</summary>
        static void Release()
        {
            double UT = Planetarium.GetUniversalTime(); int k = 0; Unbind(false);
            foreach (CelestialBody cb in Pool) { Park(cb, k++, UT); MapLines(cb, false); }
            Try("clouds", () => KCVisuals.Set(new List<KCVisuals.Entry>())); Try("worlds", KCWorlds.Sync);
        }
        /// <summary>Nothing counts as bound any more (the bodies stay as they are).</summary>
        static void Unbind(bool log)
        {
            byBody.Clear(); if (Bound != null && log) Debug.Log("[KerbalCosmos.Proxies] unbound " + Bound.starName);
            Bound = null; built = null; KCCam.ProxyStar = null; KCCam.ProxyBodies.Clear(); foreach (CelestialBody cb in Pool) reserve.Add(cb);
        }

        /// <summary>Custom names changed: the bound bodies' KSP names follow.</summary>
        public static void ApplyNames()
        {
            if (Bound == null || Star == null) return;
            Star.bodyDisplayName = KCNames.Star(Bound.starName) + "^N"; Star.bodyAdjectiveDisplayName = KCNames.Star(Bound.starName);
            foreach (KeyValuePair<KCPlanets.Body, CelestialBody> kv in byBody) { kv.Value.bodyDisplayName = KCNames.Body(kv.Key) + "^N"; kv.Value.bodyAdjectiveDisplayName = KCNames.Body(kv.Key); }
        }

        static void Publish()
        {
            KCCam.ProxyStar = Star; KCCam.ProxyOriginPc = Bound.starOrigin; KCCam.ProxyLocalPc = Bound.starLocal;
            KCCam.ProxyBodies.Clear(); KCCam.ProxyBodies.Add(Star);
            foreach (CelestialBody cb in byBody.Values) KCCam.ProxyBodies.Add(cb);
        }

        static double Frac(float x) { double f = x - Math.Floor(x); return f; }

        static Vector3d ToOrbitFrame(Vector3d eq) { Vector3d w = KCCam.RelDirFromEq(eq); return new Vector3d(w.x, w.z, w.y); }

        static void SetPhysics(CelestialBody cb, double R, double mu, double rotPeriod)
        {
            KCAtmo.GiveGround(cb);
            cb.Radius = R; cb.gravParameter = mu; cb.Mass = mu / G; cb.gMagnitudeAtCenter = mu; cb.GeeASL = mu / (R * R) / PhysicsGlobals.GravitationalAcceleration;
            cb.rotates = true; cb.rotationPeriod = rotPeriod; cb.angularV = 2 * Math.PI / rotPeriod; cb.solarRotationPeriod = false;
            cb.atmosphere = false; cb.ocean = false;
            float[] lim = { 0f, 0.0029f, 0.0058f, 0.0173f, 0.0576f, 0.173f, 0.345f, 0.576f };
            cb.timeWarpAltitudeLimits = new float[lim.Length];
            for (int i = 0; i < lim.Length; i++) cb.timeWarpAltitudeLimits[i] = (float)(lim[i] * R);
            PQS pqs = cb.pqsController;
            if (pqs != null)
            {
                pqs.radius = R; pqs.radiusMin = R; pqs.radiusMax = R; pqs.radiusDelta = 0; pqs.radiusSquared = R * R;
                ScaleFades(cb, pqs, R);                                                       // (the ground itself: KCGround.Attach)
            }
            double r0; Vector3 s0;
            if (cb.scaledBody != null)
            {
                // the scaled sphere from its own mesh: mesh radius x scale x ScaledSpace factor = the body's radius. The scale
                // remembered at start (template, 1000 km) could be stale by then: the sphere was drawn several times too small
                // inside the planet (map view, and from orbit where KSP hands over to the ground)
                MeshFilter mf = cb.scaledBody.GetComponent<MeshFilter>();
                float ext = mf != null && mf.sharedMesh != null ? mf.sharedMesh.bounds.extents.x : 0f;
                Transform tp = cb.scaledBody.transform.parent; float ps = tp != null ? tp.lossyScale.x : 1f;
                if (ext > 0 && ps > 0)
                {
                    float want = (float)(R / ScaledSpace.ScaleFactor / ext / ps), was = cb.scaledBody.transform.localScale.x;
                    if (scaleLogged < 6 && Math.Abs(was / want - 1) > 0.02) { scaleLogged++; Debug.Log("[KerbalCosmos.Proxies] scaled sphere of " + cb.bodyName + " was " + (100 * was / want).ToString("0.#") + " % of R " + (R / 1e3).ToString("0") + " km: fixed"); }
                    cb.scaledBody.transform.localScale = new Vector3(want, want, want);
                }
                else if (baseRadius.TryGetValue(cb, out r0) && baseScale.TryGetValue(cb, out s0) && r0 > 0)
                    cb.scaledBody.transform.localScale = s0 * (float)(R / r0);
            }
            try { cb.SetupConstants(); } catch (Exception) { }
        }

        // The template's (Mun) heights are absolute metres for a small moon. KSP's own way is to fade the ground in, but the ground's shader cannot be seen
        // through: Scatterer took it for half there and left the haze off it, dark land without air under a blue rim. So the ground is there or it is not,
        // with all of its air (KCHandover sees to it that the change does not show).
        static bool fadeLogged; static int scaleLogged;
        /// <summary>KSP's terrain of this bound body is fully drawn at this camera altitude (below its fade start).</summary>
        public static bool GroundOpaque(CelestialBody cb, double alt)
        {
            PQS pqs = cb.pqsController; if (pqs == null || !pqs.isActive) return false;
            return alt < KCHandover.Height(cb);
        }
        internal static void ScaleFades(CelestialBody cb, PQS pqs, double R)
        {
            PQSMod_CelestialBodyTransform t = pqs.GetComponentInChildren<PQSMod_CelestialBodyTransform>(true);
            if (t == null) return;
            if (!fadeLogged && t.planetFade != null) { fadeLogged = true; Debug.Log("[KerbalCosmos.Proxies] template terrain fade " + t.planetFade.fadeStart + "-" + t.planetFade.fadeEnd + " m (" + t.planetFade.valueStart + "->" + t.planetFade.valueEnd + "), off at " + t.deactivateAltitude + " m"); }
            float fs = (float)(1.05 * KCHandover.Height(cb)), fe = (float)(1.1 * KCHandover.Height(cb));
            if (t.planetFade != null) { t.planetFade.fadeStart = fs; t.planetFade.fadeEnd = fe; }
            if (t.secondaryFades != null) foreach (var f in t.secondaryFades) if (f != null) { f.fadeStart = fs; f.fadeEnd = fe; }
            t.deactivateAltitude = KCHandover.Height(cb); ScaledSpaceFader sf = cb.scaledBody != null ? cb.scaledBody.GetComponent<ScaledSpaceFader>() : null; if (sf != null) { sf.fadeStart = (float)KCHandover.GlobeOff(R); sf.fadeEnd = 1.05f * sf.fadeStart; sf.highQualityShaderFadeStart = sf.highQualityShaderFadeEnd = -1f; }
        }

        /// <summary>A planet's or moon's orbit in KSP, straight from the numbers it is made of: the same to the last digit whenever
        /// the system is bound. (Made from its place and speed of the moment, its period changed in the last digits with every
        /// quickload: after thousands of rounds a moon and the ground on it had moved by metres.)</summary>
        static void SetOrbit(CelestialBody cb, CelestialBody parent, KCPlanets.Body b)
        {
            Reparent(cb, parent); KCPlanets.Sys s = b.sys; double cw = Math.Cos(b.argp), sw = Math.Sin(b.argp), cO = Math.Cos(b.node), sO = Math.Sin(b.node), ci = Math.Cos(b.inc), si = Math.Sin(b.inc), deg = 180 / Math.PI;
            Vector3d X = (s.u * (cw * cO - sw * ci * sO) + s.v * (cw * sO + sw * ci * cO) + s.n * (sw * si)).normalized,           // towards its lowest point
                     Y = (s.u * (-sw * cO - cw * ci * sO) + s.v * (-sw * sO + cw * ci * cO) + s.n * (cw * si)).normalized, Z = Vector3d.Cross(X, Y).normalized, an = Vector3d.Cross(new Vector3d(0, 0, 1), Z);
            if (an.sqrMagnitude < 1e-20) an = new Vector3d(1, 0, 0); an = an.normalized; double lan = Math.Atan2(an.y, an.x) * deg, arg = Math.Atan2(Vector3d.Dot(Vector3d.Cross(an, X), Z), Vector3d.Dot(an, X)) * deg;
            cb.orbit.SetOrbit(Math.Atan2(Math.Sqrt(Z.x * Z.x + Z.y * Z.y), Z.z) * deg, b.e, b.a * AU, (lan + 360) % 360, (arg + 360) % 360, b.M0 % (2 * Math.PI), 0, parent); cb.orbitDriver.referenceBody = parent;
        }
        static void Reparent(CelestialBody cb, CelestialBody parent)
        {
            CelestialBody old = cb.orbit.referenceBody; if (old != parent && old != null) old.orbitingBodies.Remove(cb); if (!parent.orbitingBodies.Contains(cb)) parent.orbitingBodies.Add(cb);
        }
        static void SetOrbit(CelestialBody cb, CelestialBody parent, Vector3d pos, Vector3d vel, double UT)
        {
            Reparent(cb, parent); cb.orbit.UpdateFromStateVectors(pos, vel, parent, UT); if (cb.orbit.eccentricity < 1e-9) cb.orbit.eccentricity = 0;      // a circle but for rounding: KSP asks how far along its lowest and highest point it is, and divides nothing by nothing
            cb.orbitDriver.referenceBody = parent;
        }

        static void Park(CelestialBody cb, int k, double UT)
        {
            reserve.Add(cb); if (!bare.Contains(cb) && !strip.Contains(cb)) strip.Add(cb);
            double a = 1e14 + k * 1e12, v = Math.Sqrt(Star.gravParameter / a), ang = k * 0.7;
            Vector3d pos = new Vector3d(a * Math.Cos(ang), a * Math.Sin(ang), 0), vel = new Vector3d(0, 0, v);   // polar, out of the way
            SetOrbit(cb, Star, pos, vel, UT);
            cb.sphereOfInfluence = 1e7; cb.hillSphere = 1e7;
            cb.bodyDisplayName = "(unused)^N"; cb.bodyAdjectiveDisplayName = "(unused)";
        }

        // map: orbit lines and icons only for the bodies in use (the parked spares made a cage of lines around the star)
        static void MapLines(CelestialBody cb, bool on)
        {
            OrbitRendererBase r = cb.orbitDriver != null ? cb.orbitDriver.Renderer : null; if (r == null) return;
            r.drawMode = on ? OrbitRendererBase.DrawMode.REDRAW_AND_RECALCULATE : OrbitRendererBase.DrawMode.OFF;
            r.drawIcons = on ? OrbitRendererBase.DrawIcons.ALL : OrbitRendererBase.DrawIcons.NONE;
        }

        /// <summary>KSP/Kopernicus put the spares' map lines back on scene changes: re-applied every 2 s.</summary>
        public static void ApplyMapLines()
        {
            if (!found || Star == null) return;
            foreach (CelestialBody cb in Pool) MapLines(cb, Bound != null && byBody.ContainsValue(cb));
            MapLines(Star, false);
            if (Galaxy != null) MapLines(Galaxy, false);
        }

        // Tab on the map goes from body to body: through those of the system the craft is in, not through two dozen spare ones and
        // planets light years away. (KSP remembers the focus as a place in this list.)
        static List<MapObject> homeTargets; static float nextTab; static readonly FieldInfo fFocus = typeof(MapView).GetField("camFocusTarget", BindingFlags.Instance | BindingFlags.NonPublic);
        public static void MapTargets()
        {
            if (Time.unscaledTime < nextTab) return; nextTab = Time.unscaledTime + 1f; PlanetariumCamera pc = PlanetariumCamera.fetch; if (!found || Star == null || pc == null || pc.targets == null) return;
            if (homeTargets == null) { homeTargets = pc.targets.FindAll(m => m != null && m.celestialBody != null && !KCCam.IsProxy(m.celestialBody)); if (homeTargets.Count == 0) { homeTargets = null; return; } }
            Vessel a = FlightGlobals.ActiveVessel; bool away = a != null && InBound(a); var l = new List<MapObject>(); if (!away) l.AddRange(homeTargets);
            if (Bound != null && (a == null || away)) { if (Star.MapObject != null) l.Add(Star.MapObject); foreach (CelestialBody cb in Pool) if (byBody.ContainsValue(cb) && cb.MapObject != null) l.Add(cb.MapObject); }
            List<MapObject> was = pc.targets; int n = l.Count, k = 0; foreach (MapObject m in was) if (m != null && m.celestialBody == null) l.Add(m);
            bool same = was.Count == l.Count; for (; same && k < l.Count; k++) same = ReferenceEquals(was[k], l[k]); if (same) return;
            int f = MapView.fetch != null && fFocus != null ? (int)fFocus.GetValue(MapView.fetch) : -1; MapObject at = f >= 0 && f < was.Count ? was[f] : null; pc.targets = l; if (at != null) fFocus.SetValue(MapView.fetch, Math.Max(0, l.IndexOf(at)));
        }

        static void Refresh()
        {
            if (Galaxy != null) Galaxy.orbitDriver.updateFromParameters();
            Star.orbitDriver.updateFromParameters();
            foreach (CelestialBody cb in Pool) { if (cb.orbit.referenceBody == Star) cb.orbitDriver.updateFromParameters(); }
            foreach (CelestialBody cb in Pool) { if (cb.orbit.referenceBody != Star) cb.orbitDriver.updateFromParameters(); }
            try { Planetarium.fetch.UpdateCBs(); } catch (Exception) { }
        }

        static readonly Dictionary<Renderer, Material[]> origMats = new Dictionary<Renderer, Material[]>();
        /// <summary>The material a pool body's own scaled mesh had before KerbalCosmos hid it (null if never hidden).</summary>
        public static Material OrigMaterial(Renderer r) { Material[] m; return r != null && origMats.TryGetValue(r, out m) && m.Length > 0 ? m[0] : null; }
        public static Material HiddenMaterial { get { return hidden; } }
        public static IEnumerable<KeyValuePair<KCPlanets.Body, CelestialBody>> BoundBodies { get { return byBody; } }
        static void Hide(CelestialBody cb)
        {
            if (cb == null || cb.scaledBody == null) return;
            if (hidden == null)
            {
                Shader sh = Shader.Find("Sprites/Default");
                if (sh == null) return;
                hidden = new Material(sh) { color = new Color(0, 0, 0, 0) };
            }
            // the star: everything (template Sun parts); a planet: only its own mesh, so the children EVE and scatterer
            // add to the scaled body (cloud layers, scaled atmosphere) stay visible
            Renderer own = cb.scaledBody.GetComponent<Renderer>();
            Renderer[] rs = cb == Star || cb == Galaxy ? cb.scaledBody.GetComponentsInChildren<Renderer>(true) : (own != null ? new[] { own } : new Renderer[0]);
            foreach (Renderer r in rs)
            {
                if (!origMats.ContainsKey(r)) origMats[r] = r.sharedMaterials;
                var m = new Material[Math.Max(1, r.sharedMaterials.Length)];
                for (int i = 0; i < m.Length; i++) m[i] = hidden;
                r.sharedMaterials = m;
            }
        }

        public static void HideAll() { if (!Find()) return; foreach (CelestialBody cb in Pool) Hide(cb); Hide(Star); if (Galaxy != null) Hide(Galaxy); }

        public static void TrackingLook()
        {
            if (!Find() || Bound == null) return;
            Shader lit = Shader.Find("KSP/Diffuse") ?? Shader.Find("Diffuse"), unlit = Shader.Find("KSP/Unlit") ?? Shader.Find("Unlit/Color");
            foreach (KeyValuePair<KCPlanets.Body, CelestialBody> kv in byBody) Paint(kv.Value, lit, kv.Key.c1);
            Color sc = Color.white;
            double t = Bound.teff; if (t > 0) sc = t < 3700 ? new Color(1f, 0.6f, 0.35f) : t < 5200 ? new Color(1f, 0.8f, 0.55f) : t < 6000 ? new Color(1f, 0.95f, 0.85f) : t < 7500 ? Color.white : new Color(0.75f, 0.85f, 1f);
            Paint(Star, unlit, sc);
            Debug.Log("[KerbalCosmos.Proxies] tracking station: " + byBody.Count + " bodies of " + Bound.starName + " shown");
        }
        /// <summary>The tracking station's bodies get a map of their own surface (from the same terrain the ground is made
        /// of: seas, land, mountains, ice caps; gas giants banded), one body a frame.</summary>
        public static System.Collections.IEnumerator TrackingMaps()
        {
            if (!Find() || Bound == null) yield break;
            Shader lit = Shader.Find("KSP/Diffuse") ?? Shader.Find("Diffuse");
            var list = new List<KeyValuePair<KCPlanets.Body, CelestialBody>>(byBody);
            foreach (KeyValuePair<KCPlanets.Body, CelestialBody> kv in list)
            {
                yield return null;
                if (KCScaledMaps.Ready(kv.Value)) continue;                                   // the full map is there already
                Texture2D tex = null;
                try { tex = SurfaceMap(kv.Key, kv.Value, 128, 64); } catch (Exception e) { Debug.LogWarning("[KerbalCosmos.Proxies] map of " + kv.Key.name + ": " + e.Message); }
                if (tex == null) continue;
                Paint(kv.Value, lit, Color.white);
                Renderer r = kv.Value.scaledBody != null ? kv.Value.scaledBody.GetComponent<Renderer>() : null;
                if (r != null) foreach (Material m in r.sharedMaterials) if (m != null) m.mainTexture = tex;
                // the template's own atmosphere shell and other children (a see-through ball around gas giants) off
                if (kv.Value.scaledBody != null)
                    foreach (Renderer c in kv.Value.scaledBody.GetComponentsInChildren<Renderer>(true)) if (c != r && !(c is ParticleSystemRenderer)) c.enabled = false;
            }
        }
        /// <summary>Tracking station: Scatterer's scaled atmosphere shell (it showed as a see-through ball several times
        /// the size of a gas giant) off on the proxy bodies; Scatterer may turn it back on, so every frame.</summary>
        public static void TrackingShells()
        {
            if (Bound == null) return;
            foreach (CelestialBody cb in byBody.Values)
            {
                if (cb == null || cb.scaledBody == null || KCVisuals.Skies.Contains(cb)) continue;      // (skies with numbers of their own fit their planet)
                foreach (Renderer r in cb.scaledBody.GetComponentsInChildren<Renderer>(true))
                    if (r.gameObject != cb.scaledBody && r.enabled && r.gameObject.name.IndexOf("Scatterer", StringComparison.OrdinalIgnoreCase) >= 0) r.enabled = false;
            }
        }
        public static Texture2D SurfaceMap(KCPlanets.Body b, CelestialBody cb, int W, int H)
        {
            KCGroundMod mod = KCGround.ModOf(cb);
            bool giant = b.type == 2 || b.type == 4, terr = !giant && mod != null && mod.HasTerrain;
            var tex = new Texture2D(W, H, TextureFormat.RGB24, true) { wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Bilinear };
            var px = new Color[W * H];
            Color ocean = new Color(0.04f, 0.11f, 0.28f), shore = new Color(0.62f, 0.58f, 0.44f), ice = new Color(0.92f, 0.94f, 0.97f);
            float bands = Mathf.Max(3f, b.bands > 0 ? b.bands : 8f);
            for (int y = 0; y < H; y++)
            {
                double la = ((y + 0.5) / H - 0.5) * 180.0;
                for (int x = 0; x < W; x++)
                {
                    double lo = ((x + 0.5) / W) * 360.0 - 180.0;
                    Color c;
                    if (giant)
                    {
                        float k = 0.5f + 0.5f * Mathf.Sin((float)(la * Mathf.Deg2Rad) * bands * 2f + b.seed * 10f) * (b.type == 4 ? 0.4f : 1f);
                        float w = 0.08f * Mathf.Sin((float)(lo * Mathf.Deg2Rad) * 3f + (float)la * 0.2f);
                        c = Color.Lerp(b.c1, b.c2, Mathf.Clamp01(k + w));
                    }
                    else if (terr)
                    {
                        Vector3d dir = QuaternionD.AngleAxis(lo, Vector3d.down) * QuaternionD.AngleAxis(la, Vector3d.forward) * Vector3d.right;
                        float h = mod.HeightAt(dir), sea = mod.SeaLevel, up = Mathf.Clamp01((h - sea) / Mathf.Max(0.05f, 1f - sea));
                        if (mod.Sea && h < sea) c = Color.Lerp(ocean * 0.6f, ocean, Mathf.Clamp01(1f - (sea - h) * 8f));
                        else if (Math.Abs(la) / 90.0 > mod.IceLat - 0.03) c = ice;
                        else if (mod.Sea && h < sea + 0.01f) c = shore;
                        else c = Color.Lerp(b.c1, b.c2, Mathf.Clamp01(up * 1.6f)) * (0.8f + 0.35f * up);
                    }
                    else c = Color.Lerp(b.c1, b.c2, 0.5f + 0.3f * Mathf.Sin((float)(lo * 0.11 + la * 0.07)));
                    px[y * W + x] = c;
                }
            }
            tex.SetPixels(px); tex.Apply(true, true);
            return tex;
        }
        static void Paint(CelestialBody cb, Shader sh, Color c)
        {
            if (cb == null || cb.scaledBody == null || sh == null) return;
            var m = new Material(sh) { color = c };
            Renderer own = cb.scaledBody.GetComponent<Renderer>();
            Renderer[] rs = cb == Star ? cb.scaledBody.GetComponentsInChildren<Renderer>(true) : (own != null ? new[] { own } : new Renderer[0]);
            foreach (Renderer r in rs)
            {
                if (!origMats.ContainsKey(r)) origMats[r] = r.sharedMaterials;
                if (r is ParticleSystemRenderer) continue;
                var ms = new Material[Math.Max(1, r.sharedMaterials.Length)];
                for (int i = 0; i < ms.Length; i++) ms[i] = m;
                r.sharedMaterials = ms;
            }
        }

        // ---- fleet: every craft by star system (home, the bound one, parked ones, between the stars), for the F7 markers and the list
        public class FleetCraft { public string name, type, sit; /* the planet, moon or star it is at */ public string at; public Vessel v; public uint pid; public int refIdx = -1; public Drifter drift; }
        public class FleetSys
        {
            public string name; public long key; public bool home, bound, between; public KCTime.Path path;
            public List<FleetCraft> craft = new List<FleetCraft>();
            /// <summary>Its star, pc from the Sun now.</summary>
            public void Star(out Vector3d O, out Vector3d l) { O = l = Vector3d.zero; if (home || between) return; (bound ? BoundPath : path).At(KCTime.Years, out O, out l); }
            /// <summary>The system's star in Free camera's target space (metres), precise.</summary>
            public Vector3d StarRel()
            {
                if (home && Planetarium.fetch != null && Planetarium.fetch.Sun != null) return KCCam.RelFromWorld(Planetarium.fetch.Sun.position);
                if (between) return craft.Count > 0 ? DriftRel(craft[0]) : KCCam.CamRel;
                Vector3d O, l; (bound ? BoundPath : path).At(KCTime.Years, out O, out l); return KCCam.RelFromLocalPc((O - KCCam.OriginPc) + l);
            }
            /// <summary>Where a craft of this system is for the camera: a craft in the game itself; a parked one, the
            /// planet or moon it is at (it is not in the game until controlled), else the star.</summary>
            public Vector3d CraftRel(FleetCraft c, out double stop, out string label) { string at; return CraftRel(c, out stop, out label, out at); }
            /// <summary>The craft, and the middle of the planet, moon or star it is at. False: only its system is known.</summary>
            public bool Places(FleetCraft c, out Vector3d craft, out Vector3d body)
            {
                double stop; string label, at; craft = body = CraftRel(c, out stop, out label, out at); if (c.at == null) c.at = at ?? "";
                if (c.drift != null || between) return true; if (c.v == null) return at != null; CelestialBody b = c.v.mainBody; if (b == null) return true; body = KCCam.RelFromWorld(b.position); return true;
            }
            Vector3d CraftRel(FleetCraft c, out double stop, out string label, out string at)
            {
                label = c.name; at = null; stop = 60; if (c.drift != null) { stop = 1e9; return DriftRel(c); }
                if (c.v != null) { if (c.v.mainBody != null) at = BodyName(c.v.mainBody); return KCCam.RelFromWorld(c.v.GetWorldPos3D()); }
                Vector3d off; double R; string bn;
                if (ParkedBody(key, c.refIdx, out off, out R, out bn)) { stop = Math.Max(3 * R, 2e6); label = at = bn; return StarRel() + KCCam.RelDirFromEq(off); }
                stop = 10 * AU; label = name; return StarRel();
            }
        }
        static Vector3d DriftRel(FleetCraft c)
        {
            if (c.v != null) return KCCam.RelFromWorld(c.v.GetWorldPos3D()); KCNav.State s = DriftNow(c.drift); return KCCam.RelFromLocalPc((s.O - KCCam.OriginPc) + (s.l + KCTime.Shift));
        }
        static bool Listed(VesselType t) { return t != VesselType.Debris && t != VesselType.SpaceObject && t != VesselType.Flag && t != VesselType.Unknown && t != VesselType.DeployedScienceController && t != VesselType.DeployedSciencePart && t != VesselType.DroppedPart; }

        public static List<FleetSys> Fleet()
        {
            var r = new List<FleetSys>();
            var home = new FleetSys { name = "Sol (home)", home = true };
            FleetSys bound = Bound != null ? new FleetSys { name = KCNames.Star(Bound.starName), key = Bound.key, bound = true, path = BoundPath } : null, between = new FleetSys { name = "Between the stars", between = true };
            if (FlightGlobals.Vessels != null)
                foreach (Vessel v in FlightGlobals.Vessels)
                {
                    if (v == null || !Listed(v.vesselType)) continue;
                    var c = new FleetCraft { name = v.GetDisplayName(), type = v.vesselType.ToString(), sit = Sit(v), v = v, pid = v.persistentId };
                    if (CruiseOn && AtGhost(v)) { c.sit = "drifting"; between.craft.Add(c); } else if (InBound(v) && bound != null) bound.craft.Add(c); else home.craft.Add(c);
                }
            foreach (Drifter d in Drifting) between.craft.Add(new FleetCraft { name = d.name, type = d.type, sit = "drifting", pid = d.pid, drift = d });
            r.Add(home); if (bound != null) r.Add(bound); if (between.craft.Count > 0) r.Add(between);
            foreach (KeyValuePair<long, List<ConfigNode>> kv in parked)
            {
                ConfigNode sn; if (!parkedSys.TryGetValue(kv.Key, out sn)) continue;
                KCPlanets.Sys ps = ParkedSys(kv.Key); if (ps == null) continue; var fs = new FleetSys { name = KCNames.Star(sn.GetValue("starName")), key = kv.Key, path = ps.path };
                foreach (ConfigNode vn in kv.Value)
                {
                    string type = vn.GetValue("type") ?? "";
                    VesselType vt; try { vt = (VesselType)Enum.Parse(typeof(VesselType), type); } catch (Exception) { vt = VesselType.Ship; }
                    if (!Listed(vt)) continue;
                    uint pid = 0; uint.TryParse(vn.GetValue("persistentId") ?? "0", out pid);
                    int rf = -1; ConfigNode on = vn.GetNode("ORBIT"); if (on != null) int.TryParse(on.GetValue("REF") ?? "-1", out rf);
                    fs.craft.Add(new FleetCraft { name = vn.GetValue("name") ?? "?", type = type, sit = (vn.GetValue("sit") ?? "").ToLowerInvariant().Replace('_', ' '), pid = pid, refIdx = rf });
                }
                r.Add(fs);
            }
            return r;
        }
        static string BodyName(CelestialBody b) { return b.displayName.LocalizeRemoveGender(); }
        static string Sit(Vessel v)
        {
            string b = v.mainBody != null ? v.mainBody.displayName.LocalizeRemoveGender() : "?";
            switch (v.situation)
            {
                case Vessel.Situations.LANDED: case Vessel.Situations.PRELAUNCH: return "landed on " + b;
                case Vessel.Situations.SPLASHED: return "splashed on " + b;
                case Vessel.Situations.ORBITING: return "orbiting " + b;
                default: return v.situation.ToString().ToLowerInvariant().Replace('_', ' ') + " at " + b;
            }
        }

        /// <summary>The craft left behind in a system that is not there now (null: none).</summary>
        public static List<ConfigNode> ParkedCraft(long key) { List<ConfigNode> l; return parked.TryGetValue(key, out l) ? l : null; }
        /// <summary>Alt+O with a star selected: a circular orbit around it at the camera's distance (at least 3 radii).</summary>
        static bool OrbitStar(Vessel v, double starSma)
        {
            string[] names = Picker.SelectedStarNames; if (names == null || !Find()) return false;
            KCPlanets.Sys s = null;
            foreach (KCPlanets.Sys a in KCPlanets.Active) if (a.starName == names[0] || a.starName == names[1]) { s = a; break; }
            if (s == null) { ScreenMessages.PostScreenMessage("Fly within 0.05 pc of that star first", 4f); return true; }
            return OrbitStarSys(v, s, starSma);
        }
        static bool OrbitStarSys(Vessel v, KCPlanets.Sys s, double starSma)
        {
            if (!Find()) return false;
            if (s != Bound) { Debug.Log("[KerbalCosmos.Proxies] Alt+O: rebinding to " + s.starName + " (star orbit)"); Switch(s); lastBlock = ""; }
            if (Bound != s) return true;
            Vector3d starRel = KCCam.RelFromLocalPc(s.starLocal + (s.starOrigin - KCCam.OriginPc));
            double dist = (KCCam.CamRel - starRel).magnitude;
            // the warp drive arrives at a star where liquid water could be (1 AU at the Sun's luminosity), Alt+O keeps the distance
            if (starSma == WARP_STAR) starSma = AU * Math.Sqrt(Math.Max(1e-4, s.L));
            double sma = Math.Min(Math.Max(starSma > 0 ? starSma : dist, Star.Radius * 3), Star.sphereOfInfluence * 0.5);
            Debug.Log("[KerbalCosmos.Proxies] Alt+O: " + v.GetDisplayName() + " into orbit around the star " + s.starName + ", sma " + (sma / AU).ToString("0.###") + " AU");
            Vector3d from = KCCam.CamRel - starRel; KCCam.TurnOff(); PutRound(v, Star, sma, from);
            ScreenMessages.PostScreenMessage("In orbit around " + s.starName + " (" + (sma / AU).ToString("0.##") + " AU)", 5f);
            return true;
        }

        // after Alt+O: once the craft is off rails, make sure it really orbits (circular speed, tangential)
        static Vessel checkV; static CelestialBody checkBody; static int checkFrames;
        public static void CheckOrbit()
        {
            Vessel v = checkV; if (v == null) return;
            if (v != FlightGlobals.ActiveVessel || v.mainBody != checkBody) { Debug.Log("[KerbalCosmos.Proxies] orbit check dropped (craft or body changed: " + (v.mainBody != null ? v.mainBody.bodyName : "?") + ")"); checkV = null; return; }
            if (v.packed) return;
            if (++checkFrames < 10) return;
            checkV = null;
            Vector3d r = v.CoMD - checkBody.position, vel = v.obt_velocity; double rm = r.magnitude;
            double vc = Math.Sqrt(checkBody.gravParameter / rm);
            Vector3d tang = vel - r * (Vector3d.Dot(vel, r) / (rm * rm));
            if (tang.sqrMagnitude < 1e-6) tang = Vector3d.Cross(r, (Vector3d)checkBody.transform.up);
            Vector3d want = tang.normalized * vc;
            double err = (vel - want).magnitude;
            Debug.Log("[KerbalCosmos.Proxies] orbit check: r " + (rm / 1e3).ToString("0") + " km, speed " + vel.magnitude.ToString("0.0") + " m/s (circular " + vc.ToString("0.0") + "), sma " + (v.orbit.semiMajorAxis / 1e3).ToString("0") +
                      " km, e " + v.orbit.eccentricity.ToString("0.####") + ", mode " + v.orbitDriver.updateMode + (err > 0.02 * vc ? " -> corrected" : " ok"));
            if (err > 0.02 * vc) v.ChangeWorldVelocity(want - vel);
        }

        // ---------------- Alt+O: the craft into orbit around the selected bound body ----------------
        public const double WARP_STAR = -2;
        public static void OrbitHere() { OrbitHere(-1); }

        /// <summary>Alt+O (and the warp drive's arrival): the active craft into orbit around the selection, or with nothing
        /// selected around whatever Free camera is next to (drop out of warp anywhere near a body or inside a star system).
        /// starSma: orbit radius around a star (warp drive), -1 = the camera's distance.</summary>
        public static void OrbitHere(double starSma) { OrbitHere(starSma, true); }
        /// <summary>jump: a selection Free camera is not near yet (a far star, a galaxy from outside) is flown to in under a
        /// second first, then the craft goes into orbit there.</summary>
        public static void OrbitHere(double starSma, bool jump)
        {
            Vessel v = FlightGlobals.ActiveVessel; if (v == null || FlightGlobals.fetch == null) return;
            CelestialBody kb = Picker.SelectedKspBody;
            if (kb != null && !KCCam.IsProxy(kb)) { OrbitKsp(v, kb); return; }
            int gx = Picker.SelectedGalaxy;
            if (gx >= 0)
            {
                Vector3d lp; double far = 0;
                if (KCCam.TryGetLocalPc(out lp)) far = (lp + KCCam.OriginPc - KCTime.DsoNow(gx)).magnitude / Math.Max(1, KCCatalog.DRadius[gx]);
                if (jump && far > 25 && KCProxiesFlight.Engage(0.6f, starSma)) return;
                CruiseGalaxy(v, gx); return;
            }
            string[] names = Picker.SelectedStarNames;
            if (jump && names != null && Picker.SelectedPlanet == null)
            {
                bool here = false;
                foreach (KCPlanets.Sys a in KCPlanets.Active) if (a.starName == names[0] || a.starName == names[1]) { here = true; break; }
                if (!here && KCProxiesFlight.Engage(0.6f, starSma < 0 && starSma != WARP_STAR ? WARP_STAR : starSma)) return;
            }
            KCPlanets.Body b = Picker.SelectedPlanet;
            if (b == null && Picker.SelectedStarNames == null)
            {
                KCPlanets.Sys near; b = NearestBody(out near);
                if (b == null)
                {
                    CelestialBody home = NearestHomeBody();
                    if (home != null) { OrbitKsp(v, home); return; }
                    if (near != null && OrbitStarSys(v, near, starSma)) return;
                    ScreenMessages.PostScreenMessage("Select a destination (or fly close to a planet, moon or star) first", 4f); return;
                }
            }
            OrbitBody(v, b, starSma);
        }

        // The craft goes round at the height the camera is at, as far as that means anything: from farther off than this many radii (a planet picked from
        // across its system, the camera still on the way) it goes into a low orbit. It used to end hundreds of thousands of km up, at a walking pace
        const double NEAR = 40;
        static KCPlanets.Body NearestBody(out KCPlanets.Sys nearSys)
        {
            nearSys = null; KCPlanets.Body best = null; double bestR = 300, bestSys = double.MaxValue;
            Vector3d cam = KCCam.CamRel;
            foreach (KCPlanets.Sys s in KCPlanets.Active)
            {
                Vector3d starRel = KCCam.RelFromLocalPc(s.starLocal + (s.starOrigin - KCCam.OriginPc));
                double ds = (cam - starRel).magnitude;
                if (ds < bestSys) { bestSys = ds; nearSys = s; }
                foreach (KCPlanets.Body b in s.bodies)
                {
                    double r = (KCPlanets.TargetRel(b) - cam).magnitude / Math.Max(1, b.R);
                    if (r < bestR) { bestR = r; best = b; }
                }
            }
            return best;
        }

        /// <summary>The real (home system) KSP body Free camera is within 300 radii of (closest in radii), or null.</summary>
        static CelestialBody NearestHomeBody()
        {
            if (!KCCam.Active || FlightGlobals.Bodies == null) return null;
            CelestialBody best = null; double bestR = 300;
            foreach (CelestialBody cb in FlightGlobals.Bodies)
            {
                if (cb == null || KCCam.IsProxy(cb) || cb.Radius <= 0) continue;
                double r = (KCCam.CamRel - KCCam.RelFromWorld(cb.position)).magnitude / cb.Radius;
                if (r < bestR) { bestR = r; best = cb; }
            }
            return best;
        }

        /// <summary>Into orbit around a real (home system) KSP body, at the camera's distance if that is sensible.</summary>
        static void OrbitKsp(Vessel v, CelestialBody cb)
        {
            double dist = KCCam.Active ? (KCCam.CamRel - KCCam.RelFromWorld(cb.position)).magnitude : 0;
            double soi = cb.sphereOfInfluence > 0 && !double.IsInfinity(cb.sphereOfInfluence) ? cb.sphereOfInfluence : 1e12;
            double low = cb.Radius * 1.1 + (cb.atmosphere ? cb.atmosphereDepth : 0) + 30e3;
            double sma = Math.Max(low, dist > NEAR * cb.Radius ? 0 : Math.Min(dist, soi * 0.5));
            Debug.Log("[KerbalCosmos.Proxies] Alt+O: " + v.GetDisplayName() + " into orbit around " + cb.bodyName + ", sma " + (sma / 1e3).ToString("0") + " km");
            Vector3d from = KCCam.Active ? KCCam.CamRel - KCCam.RelFromWorld(cb.position) : new Vector3d(1, 0, 0); KCCam.TurnOff(); PutRound(v, cb, sma, from);
            ScreenMessages.PostScreenMessage("In orbit around " + cb.displayName.LocalizeRemoveGender() + " (" + ((sma - cb.Radius) / 1e3).ToString("#,0") + " km up)", 5f);
        }

        /// <summary>Before a jump (Alt+O, cruise): every other loaded craft on rails and unloaded, the active one packed. The
        /// world then re-centres on a place parsecs away: craft left loaded at KSC (launch clamps, the pad, the runway) sat at
        /// ~1e17 m in float transforms, parts collapsed onto each other, and Unity crashed on a worker thread (v57).</summary>
        public static void ClearForJump(Vessel v, string why)
        {
            int n = 0;
            try
            {
                var others = new List<Vessel>(FlightGlobals.VesselsLoaded);
                foreach (Vessel o in others)
                {
                    if (o == null || o == v) continue;
                    try { if (!o.packed) o.GoOnRails(); o.Unload(); n++; } catch (Exception e) { Debug.LogWarning("[KerbalCosmos.Proxies] unloading " + o.vesselName + ": " + e.Message); }
                }
                if (v != null && !v.packed) v.GoOnRails();
            }
            catch (Exception e) { Debug.LogWarning("[KerbalCosmos.Proxies] clear for jump: " + e.Message); }
            Debug.Log("[KerbalCosmos.Proxies] " + why + ": " + n + " other loaded craft unloaded first");
            KCSafety.TraceFor(20f, why);
        }

        /// <summary>The active craft into a round orbit there, over the place Free camera looks from (from: from the body to it, world
        /// axes), going round with the body's own turn.</summary>
        static void PutRound(Vessel v, CelestialBody cb, double sma, Vector3d from)
        {
            LetGo(v); ClearForJump(v, "jump"); double UT = Planetarium.GetUniversalTime(); Vector3d r = KCCam.EqFromRelDir(from), t; r = r.sqrMagnitude > 0 && !double.IsNaN(r.x) ? r.normalized : new Vector3d(1, 0, 0);
            t = Vector3d.Cross(new Vector3d(0, 0, 1), r); if (t.sqrMagnitude < 1e-3) t = Vector3d.Cross(new Vector3d(0, 1, 0), r);
            PutActive(v, cb, r * sma, t.normalized * Math.Sqrt(cb.gravParameter / sma), UT); checkV = v; checkBody = cb; checkFrames = 0; FocusMap(v);
        }

        static void OrbitBody(Vessel v, KCPlanets.Body b, double starSma)
        {
            CelestialBody cb;
            if (b != null && b.sys != null && b.sys != Bound && b.sys.bodies.Count > 0 && Find())
            {
                // another system: only the active craft may still be in the old one (it moves with this jump)
                Debug.Log("[KerbalCosmos.Proxies] Alt+O: rebinding to " + b.sys.starName + " (the active craft comes along)");
                Switch(b.sys); lastBlock = "";
            }
            if (b == null && OrbitStar(v, starSma)) return;
            if (b == null || !TryGet(b, out cb)) { ScreenMessages.PostScreenMessage("Select a planet, moon or the star of a nearby system first", 4f); return; }
            double dist = (KCPlanets.TargetRel(b) - KCCam.CamRel).magnitude;                      // camera to the body (precise)
            double low = cb.Radius + Math.Max(0.15 * cb.Radius + 50e3, cb.atmosphere ? 1.1 * cb.atmosphereDepth + 20e3 : 0), sma = Math.Max(low, dist > NEAR * cb.Radius ? 0 : Math.Min(dist, cb.sphereOfInfluence * 0.5));
            if (!(sma < cb.sphereOfInfluence * 0.9)) sma = Math.Max(0.5 * (cb.Radius + cb.sphereOfInfluence), Math.Min(low, cb.sphereOfInfluence * 0.5));      // (a tiny moon: whatever room there is)
            Debug.Log("[KerbalCosmos.Proxies] Alt+O: " + v.GetDisplayName() + " into orbit around " + b.name + " (" + cb.bodyName + "), sma " + (sma / 1e3).ToString("0") + " km");
            Vector3d from = KCCam.CamRel - KCPlanets.TargetRel(b); KCCam.TurnOff(); PutRound(v, cb, sma, from);
            ScreenMessages.PostScreenMessage("In orbit around " + b.name + " (" + ((sma - cb.Radius) / 1e3).ToString("#,0") + " km up)", 5f);
        }
    }

    [KSPAddon(KSPAddon.Startup.Flight, false)]
    [DefaultExecutionOrder(10000)]   // after KSP's FlightCamera (LateUpdate)
    public class KCProxiesFlight : MonoBehaviour
    {
        float nextLines;
        void Start() { Camera.onPreCull += PreCull; Camera.onPostRender += PostRender; KCProxies.HideAll(); }
        void OnDestroy() { Camera.onPreCull -= PreCull; Camera.onPostRender -= PostRender; }
        void FixedUpdate() { KCProxies.CheckOrbit(); }
        void LateUpdate() { try { KCProxies.Tilt(); } catch (Exception) { } }
        // ---- the jump (Alt+J with the free camera): the camera's go-to carries the craft to the selected body or star, with no
        // drive and no game time, then it drops into orbit there. Alt+J again, or any flight key, stops it; Alt+O then drops out
        // wherever the camera is (near a body, or inside a star system). The warp drive that is a part of a ship: KCWarp.
        static int warpSeq = -1; static float warpAt; static string warpName; static double warpSma;
        /// <summary>Fly Free camera to the selection (dur > 0: that quick), then put the craft in orbit there.</summary>
        public static bool Engage(float dur, double sma)
        {
            if (!KCCam.Active || FlightGlobals.ActiveVessel == null || !Picker.GoSelected(dur)) return false;
            warpSeq = KCCam.GoToArrivals; warpAt = 0; warpName = Picker.SelectedName; warpSma = sma;
            Debug.Log("[KerbalCosmos.Proxies] jump to " + warpName);
            return true;
        }
        void WarpDrive()
        {
            bool alt = Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt);
            if (alt && !KCCam.TypingLock && Input.GetKeyDown(KCKeys.Jump))
            {
                if (warpSeq >= 0) { warpSeq = -1; ScreenMessages.PostScreenMessage("Jump stopped", 3f); }
                else if (!KCCam.Active) { if (FlightGlobals.ActiveVessel != null && !KCWarp.HasDrive(FlightGlobals.ActiveVessel)) ScreenMessages.PostScreenMessage("No warp ring on this ship. To move it without one: " + KCKeys.Name(KCKeys.Camera) + " (free camera), click a destination, then " + KCKeys.AltName(KCKeys.Jump) + "", 6f); }
                else if (FlightGlobals.ActiveVessel == null) ScreenMessages.PostScreenMessage("Jump: no active craft", 4f);
                else if (Engage(-1f, KCProxies.WARP_STAR)) ScreenMessages.PostScreenMessage("Jumping to " + warpName, 4f);
                else ScreenMessages.PostScreenMessage("Jump: click a star, planet or moon first (galaxies: fly in and pick a star)", 5f);
            }
            if (warpSeq < 0) return;
            if (KCCam.GoToArrivals != warpSeq)
            {
                if (warpAt == 0) { warpAt = Time.unscaledTime + 0.6f; return; }            // let the destination system generate and bind
                if (Time.unscaledTime < warpAt) return;
                warpSeq = -1; warpAt = 0;
                Debug.Log("[KerbalCosmos.Proxies] jump arrived at " + warpName);
                KCProxies.OrbitHere(warpSma, false);
            }
            else if (!KCCam.IsGoingTo)
            {
                warpSeq = -1;
                Debug.Log("[KerbalCosmos.Proxies] jump stopped before " + warpName);
                ScreenMessages.PostScreenMessage("Jump stopped. " + KCKeys.AltName(KCKeys.Orbit) + " puts the craft in orbit here (near a body or inside a star system)", 6f);
            }
        }

        // stock camera in a bound system: the home planets and the Sun (light years away) are not drawn by KSP's scaled
        readonly List<Renderer> hidR = new List<Renderer>(); readonly List<Behaviour> hidF = new List<Behaviour>(); Sun[] suns;
        void PreCull(Camera c)
        {
            if (!KCCam.ProxyView || FlightGlobals.Bodies == null) return;
            // home suns' lens flares: off for every camera (one of the local cameras drew it through the planets)
            if (suns != null) foreach (Sun s in suns)
                if (s != null && s.sun != null && (!KCCam.IsProxy(s.sun) || KCProxies.CruiseOn) && s.sunFlare != null && s.sunFlare.enabled) { s.sunFlare.enabled = false; hidF.Add(s.sunFlare); }
            if (ScaledCamera.Instance == null || c != ScaledCamera.Instance.cam) return;
            foreach (List<Renderer> l in home.Values) for (int i = 0; i < l.Count; i++) if (l[i] != null && l[i].enabled) { l[i].enabled = false; hidR.Add(l[i]); }
        }
        // what each home body is drawn with (cloud mods add to it now and then): looked up again one body after the other, all of them at once took milliseconds
        readonly Dictionary<CelestialBody, List<Renderer>> home = new Dictionary<CelestialBody, List<Renderer>>(); int homeAt;
        void HomeLooks()
        {
            List<CelestialBody> bs = FlightGlobals.Bodies; if (bs == null || bs.Count == 0) return;
            for (int k = home.Count == 0 ? bs.Count : 1; k > 0; k--)
            {
                homeAt = (homeAt + 1) % bs.Count; CelestialBody b = bs[homeAt]; if (b == null || b.scaledBody == null || KCCam.IsProxy(b)) continue;
                List<Renderer> l; if (!home.TryGetValue(b, out l)) home[b] = l = new List<Renderer>(); b.scaledBody.GetComponentsInChildren(false, l);
            }
        }
        void PostRender(Camera c)
        {
            if (hidR.Count == 0 && hidF.Count == 0) return;
            foreach (Renderer r in hidR) if (r != null) r.enabled = true;
            foreach (Behaviour f in hidF) if (f != null) f.enabled = true;
            hidR.Clear(); hidF.Clear();
        }
        static readonly string[] lineNames = { "Targets", "Lines" }, names = { "Proxies", "Bodies", "Rings", "Clouds", "Suns", "Ground" };
        static readonly Action[] lineSteps = { KCProxies.MapTargets, KCProxies.ApplyMapLines }, steps = { KCProxies.Tick, KCProxies.StripNext, KCProxies.FixRings, KCVisuals.Tick, KCSuns.Tick, KCGroundTex.Tick };
        void Update()
        {
            KCOops.Run(lineNames, lineSteps);                                                  // every frame: KSP turns the spares' lines back on
            if (Time.unscaledTime > nextLines) { nextLines = Time.unscaledTime + 0.25f; if (KCCam.ProxyView) HomeLooks(); if (suns == null || suns.Length == 0 || Array.IndexOf(suns, null) >= 0) suns = FindObjectsOfType<Sun>(); }      // (the search goes through every object there is: once, not every two seconds)
            KCOops.Run(names, steps);
            if (KCCam.Active && !KCCam.TypingLock && KCKeys.Alt(KCKeys.Orbit)) KCProxies.OrbitHere();
            WarpDrive();
        }
    }

    [KSPAddon(KSPAddon.Startup.TrackingStation, false)]
    [DefaultExecutionOrder(10000)]
    public class KCProxiesTracking : MonoBehaviour
    {
        void Start() { KCProxies.TrackingLook(); StartCoroutine(KCProxies.TrackingMaps()); }
        static readonly string[] names = { "Bodies", "Targets", "Lines", "Clouds", "Suns", "Zoom" }; static readonly Action[] steps = { KCProxies.StripNext, KCProxies.MapTargets, KCProxies.ApplyMapLines, KCVisuals.Tick, KCSuns.Tick, KCMap.LimitZoom };
        void Update() { KCOops.Run(names, steps); }
        void LateUpdate() { try { KCProxies.Tilt(); KCProxies.TrackingShells(); } catch (Exception) { } }
    }
}
