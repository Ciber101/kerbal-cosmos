// KerbalCosmos.KCCam v0.7 (2026-10-20)
//       logarithmic distance easing, stopping where the target spans ~half the field of view. Speed ladder corrected to
// v0.6: local camera at its TRUE position out to 20,000 km (v0.4/v0.5 clamped at 1000 km and drew Earth's terrain +
//       atmosphere from 1000 km over the real view = 'teleport back to Earth'); beyond 20,000 km it is parked and
//       renders nothing (scaled camera shows everything there). Terrain/sea-level collision. Diagnostics every 3 s
//       (sky tint + KSP fade terms, DOE DarkenSky state, TUFX profile, scatterer sun flare occlusion).
//       frame to maxBrightness 0.25 x sun/planet dimming; neutralized in KerbalCosmos.Sky v1.5. TUFX AutoExposure
//       is NOT a factor: every Default-* profile leaves Min/Max EV at 0, i.e. fixed exposure 1.
// v0.5: (a) FAR regime beyond 100 AU from the Sun: KSP's scaled-space origin follows the scaled camera, and gameplay
//       code (FlightIntegrator thermal, Sun, Kopernicus star light...) reads scaled TRANSFORMS; at 1e14+ units those
//       are garbage (craft cooked by a phantom Sun, Earth rendered next to the camera). Beyond 100 AU the scaled camera
//       is parked at 100 AU in the true direction and scaled scenery is hidden; the live star field draws the sky.
//       (b) craft held on rails (stock time-warp packing) while the camera is > 10 km away: cannot crash or overheat.
// v0.4: scaled camera re-placed after ScaledSpace's per-frame origin shift (it moves planets, not the camera:
//       one-frame mismatch = Sun lag/jitter at AU/s); local camera clamped to 1000 km from the floating origin
//       (it renders nothing farther, and 1e15 m float coordinates broke its matrices: 254k Unity errors);
// Q/E roll, numpad 8/2/4/6 turn, left-mouse drag = look, mouse wheel = continuous speed (about x1.27 per notch),
// +/- = adjacent rung, Z = stop, End = snap back to craft (not Backspace: that is KSP Abort), Home = jump to the home world.
// Speed ladder: decades of metres per second, then light speed, astronomical units and parsecs per second.
// Precision: camera position is double, relative to the nearest body (SOI); the local camera gets a float
// position (only near content needs it), the scaled camera is positioned with double math via a Harmony
// prefix on ScaledCamera.LateUpdate, so planet-to-planet distances do not jitter.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace KerbalCosmos
{
    [KSPAddon(KSPAddon.Startup.Flight, false)]
    public class KCCam : MonoBehaviour
    {
        public static KCCam Instance;
        public static bool Active { get { return Instance != null && Instance.active; } }

        // speed ladder (m/s): 0.1 .. 1e7 m/s by decades, 1, 10, 100 c, 1 .. 1000 AU/s, 1 .. 1e8 pc/s
        public static readonly double[] Ladder = BuildLadder();
        static double[] BuildLadder()
        {
            var l = new List<double>();
            for (int k = -1; k <= 7; k++) l.Add(Math.Pow(10, k));
            for (int k = 0; k <= 2; k++) l.Add(299792458.0 * Math.Pow(10, k));
            for (int k = 0; k <= 3; k++) l.Add(1.495978707e11 * Math.Pow(10, k));
            for (int k = 0; k <= 8; k++) l.Add(3.0856775814913673e16 * Math.Pow(10, k));
            return l.ToArray();
        }
        const double PC = 3.0856775814913673e16, AU = 1.495978707e11, C = 299792458.0, LY = 9.4607304725808e15;
        public const double FAR_DISTANCE = 100.0 * 1.495978707e11;   // 100 AU
        const double HOLD_DISTANCE = 10000.0;                          // craft on rails beyond 10 km
        private bool far, deep, holding; private int savedScaledMask = -1;   // far: scaled scene parked; deep: more than 100 AU from the Sun (deep-space logic)
        /// <summary>True when Free camera is active and more than 100 AU from the Sun (scaled scene parked, star field sky).</summary>
        // also inside a bound procedural system, where only the scaled scene stays live (v47) so KSP draws its planets.
        // v47 tied this to the parked scene too: in a bound system planets and stars could not be clicked any more,
        // and the home atmosphere fade ran on Gpc coordinates (stars and galaxies flickered near a planet)
        public static bool IsFar { get { return Active && Instance.deep; } }
        /// <summary>KSP draws the bound system itself (its scaled scene is live): the stock camera, or Free camera with the craft there.</summary>
        public static bool KspDrawsBound { get { return !(Active && Instance.far); } }

        // ---- the bound procedural star system (KerbalCosmos.KCProxies): real KSP bodies (KC_*) standing in for KCPlanets.
        // Precision: the bound star is an exact point (ProxyOriginPc grid + ProxyLocalPc). Near it Free camera works relative to
        // the star (mode P), never through the Sun's world position, which is ~1e8 m coarse in another galaxy.
        public static CelestialBody ProxyStar;
        public static Vector3d ProxyOriginPc, ProxyLocalPc;
        public static readonly HashSet<CelestialBody> ProxyBodies = new HashSet<CelestialBody>();
        public static bool IsProxy(CelestialBody b) { return b != null && (b == ProxyStar || ProxyBodies.Contains(b) || (b.bodyName != null && (b.bodyName.StartsWith("KC_P") || b.bodyName == "KC_Star" || b.bodyName == "KCR_Galaxy"))); }
        /// <summary>The active vessel is in the bound system: KSP anchors its world at the vessel's body, so the bound bodies' world positions are precise.</summary>
        public static bool ProxyPrecise
        {
            get { Vessel v = FlightGlobals.ActiveVessel; return ProxyStar != null && v != null && v.mainBody != null && (v.mainBody == ProxyStar || ProxyBodies.Contains(v.mainBody)); }
        }
        /// <summary>KSP's positions in the bound system are fine enough to draw and fly by: the craft is there, or the star is
        /// held near home (KCProxies.Bind keeps it within a few pc: steps under 0.1 km; a cruise ghost at 6.5 pc too).</summary>
        public static bool ProxyKspPrecise { get { return ProxyStar != null && (ProxyPrecise || ProxyStar.position.magnitude * 2.3e-16 < 2e4); } }
        /// <summary>Stock flight camera inside the bound system (Free camera off): the universe is seen from there.</summary>
        public static bool ProxyView { get { return !Active && HighLogic.LoadedSceneIsFlight && ProxyPrecise && FlightCamera.fetch != null && FlightCamera.fetch.mainCamera != null; } }
        /// <summary>Deep-space sky (no home system around): Free camera beyond 100 AU or the stock camera in a bound system.</summary>
        public static bool FarSky { get { return IsFar || ProxyView; } }
        private bool ModeP { get { return ProxyStar != null && refBody != null && IsProxy(refBody); } }
        // camera relative to the bound star, metres, world axes (never through a coarse far world position)
        private Vector3d CamFromProxyStar()
        {
            if (refBody == ProxyStar) return camRel;
            if (ModeP) return refBody.position + camRel - ProxyStar.position;
            return camRel - RelFromLocalPc(ProxyLocalPc + (ProxyOriginPc - originPc));
        }
        public static void TurnOff() { if (Active) Instance.Deactivate(); }
        /// <summary>World position the stock view is seen from: the map camera in map view (scaled space -> world), else the
        public static Vector3d StockViewWorld()
        {
            if (MapView.MapIsEnabled && PlanetariumCamera.fetch != null && PlanetariumCamera.Camera != null)
                return ScaledSpace.ScaledToLocalSpace(PlanetariumCamera.Camera.transform.position);
            return FlightCamera.fetch != null && FlightCamera.fetch.mainCamera != null ? (Vector3d)FlightCamera.fetch.mainCamera.transform.position : Vector3d.zero;
        }
        /// <summary>Free camera's frame is a bound planet or moon (KSP body): the camera already moves with it.</summary>
        public static bool RidesProxyBody { get { return Active && Instance.ModeP && Instance.refBody != ProxyStar; } }
        /// <summary>Free camera counts from the bound star or one of its bodies.</summary>
        public static bool RidesProxy { get { return Active && Instance.ModeP; } }

        private bool active;
        private CelestialBody refBody;
        private Vector3d camRel;           // camera position relative to Base(): refBody centre (+ the far origin's anchor), world axes, m
        // Far from the Sun a single double in metres (or parsecs) from the Sun cannot hold star-scale detail: at 1e9 pc its step
        // is ~4e9 m. Deep space positions are an exact origin (equatorial pc, on a 1024 pc grid) plus a small local offset;
        // the origin moves with the camera. Everything near the camera (procedural stars, go-to targets) is expressed
        // relative to it, so precision depends only on the distance to the camera, never on the distance from home.
        public const double GRID = 1024.0, PCM = 3.0856775814913673e16;
        private Vector3d originPc, anchorI;
        // at a star the camera counts from the star itself (KCTime): star = its place from originPc (pc). It rides with the
        // star, and what is seen there is as steady as at home, however far away and however fast the clock runs.
        private Vector3d starLoc; private bool starHeld;
        /// <summary>The camera counts from the Sun or a star out in space, not from a planet or the bound system.</summary>
        public static bool InDeepFrame { get { return Active && Planetarium.fetch != null && Instance.refBody != null && Instance.refBody == Instance.Sun; } }
        private void SetAnchorI() { Vector3d p = originPc + starLoc; anchorI = new Vector3d(p.x, p.z, p.y) * PCM; }
        private void Shift(Vector3d eqPc) { Vector3d i = new Vector3d(eqPc.x, eqPc.z, eqPc.y) * PCM; camRel += Planetarium.Rotation * i; if (inertialOn) camRelI += i; }
        /// <summary>Count from a star at O + l (pc from the Sun). Called again as the star moves: the camera moves with it.</summary>
        public static void HoldStar(Vector3d O, Vector3d l)
        {
            if (!InDeepFrame) return; KCCam c = Instance; Vector3d at = (O - c.originPc) + l;
            if (!c.starHeld) { c.Shift(c.starLoc - at); c.starHeld = true; }
            c.starLoc = at; c.SetAnchorI();
        }
        public static void ReleaseStar()
        {
            KCCam c = Instance; if (c == null || !c.starHeld) return;
            if (InDeepFrame) c.Shift(c.starLoc); c.starHeld = false; c.starLoc = Vector3d.zero; if (InDeepFrame) c.SetAnchorI();
        }
        private Vector3d AnchorW() { return refBody == Sun && anchorI.sqrMagnitude > 0 && Planetarium.fetch != null ? Planetarium.Rotation * anchorI : Vector3d.zero; }
        private Vector3d Base() { return refBody.position + AnchorW(); }
        private Vector3d BodyRel() { return camRel + AnchorW(); }
        private void FoldAnchor() { if (anchorI.sqrMagnitude > 0) camRel += AnchorW(); NoAnchor(); }
        private void NoAnchor() { anchorI = Vector3d.zero; originPc = Vector3d.zero; starLoc = Vector3d.zero; starHeld = false; }
        private void Rebase()
        {
            if (refBody != Sun || Planetarium.fetch == null) { FoldAnchor(); return; }
            Vector3d u = QuaternionD.Inverse(Planetarium.Rotation) * camRel;
            Vector3d loc = starLoc + new Vector3d(u.x, u.z, u.y) / PCM;
            if (Math.Abs(loc.x) < 0.75 * GRID && Math.Abs(loc.y) < 0.75 * GRID && Math.Abs(loc.z) < 0.75 * GRID) return;
            Vector3d sh = new Vector3d(Math.Round(loc.x / GRID) * GRID, Math.Round(loc.y / GRID) * GRID, Math.Round(loc.z / GRID) * GRID);
            originPc += sh;
            if (starHeld) { starLoc -= sh; SetAnchorI(); return; }
            SetAnchorI();
            u -= new Vector3d(sh.x, sh.z, sh.y) * PCM;
            camRel = Planetarium.Rotation * u;
            if (inertialOn) camRelI = u;
        }
        /// <summary>The deep-space origin (equatorial pc from the Sun, exact grid values; zero near home).</summary>
        /// <summary>Camera position in Free camera's target space (metres from Base()).</summary>
        public static Vector3d CamRel { get { return Active ? Instance.camRel : Vector3d.zero; } }
        /// <summary>The flight camera is parked near the origin (camera > 20,000 km out): its position is not the view point.</summary>
        public static bool LocalParked { get { return Active && Instance.localParked; } }
        public static Vector3d OriginPc { get { return Active ? (Instance.ModeP ? ProxyOriginPc : Instance.originPc) : (ProxyView ? ProxyOriginPc : Vector3d.zero); } }
        /// <summary>Camera position in equatorial pc relative to OriginPc (precise at any distance from home).</summary>
        public static bool TryGetLocalPc(out Vector3d local)
        {
            local = Vector3d.zero;
            if (Planetarium.fetch == null) return false;
            if (!Active)
            {
                if (!ProxyView) return false;
                local = ProxyLocalPc + EqFromRelDir(StockViewWorld() - ProxyStar.position) / PCM;
                return true;
            }
            KCCam c = Instance;
            if (c.ModeP) { local = ProxyLocalPc + EqFromRelDir(c.CamFromProxyStar()) / PCM; return true; }
            Vector3d off = c.refBody == c.Sun ? c.camRel : c.Base() + c.camRel - c.Sun.position;
            Vector3d u = QuaternionD.Inverse(Planetarium.Rotation) * off;
            local = c.starLoc + new Vector3d(u.x, u.z, u.y) / PCM; return true;
        }
        /// <summary>A point given in equatorial pc relative to OriginPc -> Free camera's target space (metres from Base()).</summary>
        public static Vector3d RelFromLocalPc(Vector3d localPc)
        {
            if (!Active || Planetarium.fetch == null) return Vector3d.zero;
            KCCam c = Instance;
            if (c.ModeP)
            {
                Vector3d d = localPc - ProxyLocalPc;
                Vector3d wp = Planetarium.Rotation * (new Vector3d(d.x, d.z, d.y) * PCM);
                return c.refBody == ProxyStar ? wp : wp + ProxyStar.position - c.refBody.position;
            }
            localPc -= c.starLoc;
            Vector3d w = Planetarium.Rotation * (new Vector3d(localPc.x, localPc.z, localPc.y) * PCM);
            return c.refBody == c.Sun ? w : w + c.Sun.position - c.refBody.position;
        }
        /// <summary>Equatorial (catalog) axes <-> Free camera target-space axes for directions/offsets (no origin, metres stay metres).</summary>
        public static Vector3d RelDirFromEq(Vector3d e) { return Planetarium.fetch == null ? e : Planetarium.Rotation * new Vector3d(e.x, e.z, e.y); }
        public static Vector3d EqFromRelDir(Vector3d d) { if (Planetarium.fetch == null) return d; Vector3d u = QuaternionD.Inverse(Planetarium.Rotation) * d; return new Vector3d(u.x, u.z, u.y); }
        /// <summary>A world position -> Free camera's target space (metres from Base()); coarse far from home.</summary>
        // v54: the bound system is held near home in KSP (KCProxies.Bind), so KSP's world is two places: home (true, counted
        // from the Sun) and the bound system (true only relative to its star). A point inside the star's sphere is mapped
        // through the star's true place; a home point seen from the bound system's frame through the Sun's.
        public static Vector3d RelFromWorld(Vector3d world)
        {
            if (!Active) return world;
            KCCam c = Instance;
            if (ProxyStar != null && (world - ProxyStar.position).magnitude < 1.5 * Math.Max(ProxyStar.sphereOfInfluence, 1e12))
            {
                if (c.ModeP) return world - c.Base();
                return RelFromLocalPc(ProxyLocalPc + (ProxyOriginPc - c.originPc)) + (world - ProxyStar.position);
            }
            if (!c.ModeP || Planetarium.fetch == null) return world - c.Base();
            Vector3d u = QuaternionD.Inverse(Planetarium.Rotation) * (world - c.Sun.position);
            return RelFromLocalPc(new Vector3d(u.x, u.z, u.y) / PCM - ProxyOriginPc);
        }
        private Quaternion camRot;
        private Vector3d vel;              // smoothed velocity, world axes, m/s
        private float dtSmooth;
        private double speed = 10;         // target speed magnitude, m/s
        private Vector3 angVel;            // smoothed turn rates (deg/s): pitch, yaw, roll

        // saved stock camera state
        private Transform origParent; private Vector3 origLocalPos; private Quaternion origLocalRot;
        private FlightCamera.Modes origMode; private float origFov, origDistance, origNear;
        private const string LOCK = "KerbalCosmos.KCCam";
        private float origGlare = -1f;
        private bool localParked; private int savedLocalMask = -1, savedEvents = -1;
        private static bool patched;

        public static KeyCode ToggleKey { get { return KCKeys.Camera; } }

        private void Awake()
        {
            Instance = this;
            if (!patched)
            {
                patched = true;
                try
                {
                    var h = new Harmony("KerbalCosmos.KCCam");
                    h.Patch(AccessTools.Method(typeof(ScaledCamera), "LateUpdate"), prefix: new HarmonyMethod(typeof(KCCam), "ScaledCameraPrefix"));
                    h.Patch(AccessTools.Method(typeof(ScaledSpace), "LateUpdate"), postfix: new HarmonyMethod(typeof(KCCam), "ScaledSpacePostfix"));
                    h.Patch(AccessTools.Method(typeof(FloatingOrigin), "FixedUpdate"), prefix: new HarmonyMethod(typeof(KCCam), "FloatingOriginPrefix"));
                    h.Patch(AccessTools.Method(typeof(Mouse), "CheckHoveredPart"), prefix: new HarmonyMethod(typeof(KCCam), "HoverPrefix"));
                    // thermal frozen while the craft is held on rails with the camera away: KSP's and Kopernicus' sun flux take
                    // the distance to each star from SCALED-space floats; with the scaled camera light-years (or Gpc) away from
                    // the craft, the craft and the Sun round to the same point there, the distance to 0 and the flux to
                    // infinity, and every loaded craft cooked part by part (v49: everything at KSC on entering a far system)
                    h.Patch(AccessTools.Method(typeof(FlightIntegrator), "FixedUpdate"), prefix: new HarmonyMethod(typeof(KCCam), "FIPrefix"));
                    Type mfi = AccessTools.TypeByName("ModularFI.ModularFlightIntegrator");
                    MethodInfo mfiFU = mfi != null ? AccessTools.DeclaredMethod(mfi, "FixedUpdate") : null;
                    if (mfiFU != null) h.Patch(mfiFU, prefix: new HarmonyMethod(typeof(KCCam), "FIPrefix"));
                    int n = 0; foreach (MethodBase m in h.GetPatchedMethods()) n++;
                    Debug.Log("[KerbalCosmos.KCCam] v0.6 patched methods: " + n + " (expect 4)");
                }
                catch (Exception e) { Debug.LogError("[KerbalCosmos.KCCam] patch FAILED: " + e); }
            }
            GameEvents.onHideUI.Add(HideUI); GameEvents.onShowUI.Add(ShowUI); GameEvents.onVesselChange.Add(OnVesselChange);
            GameEvents.OnMapEntered.Add(OnMapEntered);
            GameEvents.onGameSceneLoadRequested.Add(OnSceneLoad);
        }

        private void OnDestroy()
        {
            GameEvents.onHideUI.Remove(HideUI); GameEvents.onShowUI.Remove(ShowUI); GameEvents.onVesselChange.Remove(OnVesselChange);
            GameEvents.OnMapEntered.Remove(OnMapEntered);
            GameEvents.onGameSceneLoadRequested.Remove(OnSceneLoad);
            if (active) Deactivate();
            if (Instance == this) Instance = null;
        }

        private void OnVesselChange(Vessel v) { if (active) Deactivate(); }
        private void OnMapEntered() { if (active) Deactivate(); }
        private void OnSceneLoad(GameScenes s) { if (active) Deactivate(); }

        // ---------------- activation ----------------
        private void Activate()
        {
            inertialOn = false;
            FlightCamera fc = FlightCamera.fetch;
            if (fc == null || FlightGlobals.ActiveVessel == null || MapView.MapIsEnabled) return;
            if (CameraManager.Instance != null && CameraManager.Instance.currentCameraMode != CameraManager.CameraMode.Flight) CameraManager.Instance.SetCameraFlight();      // out of the cockpit first
            level = -1f; dragLook = dragOrbit = false; imguiText = false; GUIUtility.keyboardControl = 0; helpUntil = Time.unscaledTime + 15f;
            Transform t = fc.transform;
            origParent = t.parent; origLocalPos = t.localPosition; origLocalRot = t.localRotation;
            origMode = fc.mode; origFov = fc.FieldOfView; origDistance = fc.Distance; origNear = fc.mainCamera.nearClipPlane;

            Vector3d world = t.position; camRot = t.rotation;
            refBody = FlightGlobals.currentMainBody;
            NoAnchor();
            camRel = world - refBody.position;
            vel = Vector3d.zero; angVel = Vector3.zero;

            fc.SetTargetNone();
            t.parent = null;
            fc.DeactivateUpdate();
            if (GalaxyCubeControl.Instance != null) { origGlare = GalaxyCubeControl.Instance.glareFadeLimit; GalaxyCubeControl.Instance.glareFadeLimit = 0f; }
            InputLockManager.SetControlLock(ControlTypes.ALL_SHIP_CONTROLS | ControlTypes.CAMERACONTROLS | ControlTypes.CAMERAMODES | ControlTypes.ACTIONS_ALL | ControlTypes.STAGING | ControlTypes.MAP, LOCK);
            active = true;
            Debug.Log("[KerbalCosmos.KCCam] activated at " + refBody.bodyName);
        }

        private void Deactivate()
        {
            active = false;
            InputLockManager.RemoveControlLock(LOCK);
            try { DeactivateInner(); } catch (Exception e) { Debug.LogError("[KerbalCosmos.KCCam] deactivate: " + e); }
        }
        // every step on its own: one failing step (a camera already gone during a scene change) must not leave the others
        // (masks, TUFX, the flight camera's parent) in their Free camera state
        private void DeactivateInner()
        {
            try { if (savedScaledMask != -1 && ScaledCamera.Instance != null) ScaledCamera.Instance.cam.cullingMask = savedScaledMask; } catch (Exception) { }
            savedScaledMask = -1;
            try { if (far) TufxFar(false); } catch (Exception e) { Debug.LogError("[KerbalCosmos.KCCam] tufx: " + e.Message); }
            far = false; deep = false; holding = false; gotoTarget = null; centerTarget = null; trackTarget = null; originFollow = false;
            try { if (savedLocalMask != -1 && FlightCamera.fetch != null) { FlightCamera.fetch.mainCamera.cullingMask = savedLocalMask; FlightCamera.fetch.mainCamera.eventMask = savedEvents; } } catch (Exception) { }
            savedLocalMask = -1; try { Quiet(false); } catch (Exception) { }
            localParked = false;
            if (GalaxyCubeControl.Instance != null && origGlare >= 0) GalaxyCubeControl.Instance.glareFadeLimit = origGlare;
            FlightCamera fc = FlightCamera.fetch;
            if (fc == null) return;
            Transform t = fc.transform;
            t.parent = origParent;
            if (origParent != null) { t.localPosition = origLocalPos; t.localRotation = origLocalRot; }
            fc.mainCamera.nearClipPlane = origNear;
            fc.ActivateUpdate();
            if (FlightGlobals.ActiveVessel != null) fc.SetTarget(FlightGlobals.ActiveVessel.transform, FlightCamera.TargetMode.Vessel);
            fc.mode = origMode;
            fc.SetFoV(origFov);
            fc.SetDistanceImmediate(origDistance);
            Debug.Log("[KerbalCosmos.KCCam] deactivated, stock camera restored");
        }

        // ---------------- per-frame ----------------
        // KSP's world axes turn with the planet while the craft is near its surface ("inverse rotation", stepped by physics):
        // a camera kept in world axes far from the planet swung around (0.6 pc/s at 8 kpc from Sol, in uneven physics steps)
        // and the sky crawled. Away from the surface the camera lives in inertial axes, re-expressed in world axes each frame.
        private bool inertialOn; private Vector3d camRelI; private Quaternion camRotI;
        private bool WantInertial() { return refBody != null && (refBody == Sun || BodyRel().magnitude > refBody.Radius * 1.5 + 2e5); }
        private void SyncFromInertial()
        {
            if (!active || !inertialOn || Planetarium.fetch == null) return;
            camRel = Planetarium.Rotation * camRelI; camRot = (Quaternion)Planetarium.Rotation * camRotI;
        }
        private void SyncToInertial()
        {
            if (!active || Planetarium.fetch == null) { inertialOn = false; return; }
            inertialOn = WantInertial();
            if (inertialOn) { camRelI = QuaternionD.Inverse(Planetarium.Rotation) * camRel; camRotI = Quaternion.Inverse((Quaternion)Planetarium.Rotation) * camRot; }
        }
        private void Update() { SyncFromInertial(); Ride(); try { Update0(); } catch (Exception e) { KCOops.Log("KCCam", e); } SyncToInertial(); }
        // Beside the craft the camera goes with it: in orbit the craft was kilometres away a moment after F7. Beyond 30 km it is on its own,
        // back within 20 km it goes along again
        private bool riding, rideInertial; private Vector3d rideLast; private CelestialBody rideBody; private Vessel rideOf;
        private void Ride()
        {
            Vessel v = FlightGlobals.ActiveVessel; if (!active || v == null || refBody == null || Planetarium.fetch == null || far || !v.loaded) { rideBody = null; return; }
            Vector3d p = (Vector3d)v.transform.position - refBody.position; Vector3d now = inertialOn ? QuaternionD.Inverse(Planetarium.Rotation) * p : p; bool same = rideBody == refBody && rideOf == v && rideInertial == inertialOn;
            // (how far it was before the craft moved on: in time warp that is thousands of kilometres in one frame)
            double away = same ? ((inertialOn ? camRelI : camRel) - rideLast).magnitude : (camRel + AnchorW() - p).magnitude; if (away > 30000) riding = false; else if (away < 20000) riding = true;
            if (riding && gotoTarget == null && same) { Vector3d d = now - rideLast; if (d.magnitude < 1e9) camRel += inertialOn ? Planetarium.Rotation * d : d; }
            rideBody = refBody; rideOf = v; rideInertial = inertialOn; rideLast = now;
        }
        static bool FIPrefix() { return !(Instance != null && Instance.active && Instance.holding); }
        /// <summary>A text field of another KerbalCosmos window has the keyboard: Free camera's flight keys are ignored.</summary>
        public static bool TypingLock;
        static GameObject typeObj; static bool typeField; static int typeFrame = -1; static bool typeNow;
        /// <summary>Somebody writes into a text field (ours, KSP's save dialog, another mod's window) or the pause menu is open: keys are
        /// letters then, not flight.</summary>
        public static bool Typing
        {
            get
            {
                if (TypingLock) return true; if (Time.frameCount == typeFrame) return typeNow; typeFrame = Time.frameCount; typeNow = false;
                try
                {
                    if (PauseMenu.exists && PauseMenu.isOpen) return typeNow = true; if (imguiText) return typeNow = true;
                    GameObject g = UnityEngine.EventSystems.EventSystem.current != null ? UnityEngine.EventSystems.EventSystem.current.currentSelectedGameObject : null;
                    if (g != typeObj) { typeObj = g; typeField = g != null && (g.GetComponent("TMP_InputField") != null || g.GetComponent("InputField") != null); } typeNow = g != null && typeField;
                }
                catch (Exception) { }
                return typeNow;
            }
        }
        static bool imguiText;                                                            // the control with the keyboard is a text box (asked in OnGUI)
        static bool Key(KeyCode k) { return !Typing && Input.GetKey(k); }
        static bool KeyDown(KeyCode k) { return !Typing && Input.GetKeyDown(k); }
        static bool Alt { get { return Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt); } }
        static bool Ctrl { get { return Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl); } }
        /// <summary>Set by the picker: is the mouse over one of our windows; what the right mouse button goes round (place in target space
        /// and radius, metres), false: nothing.</summary>
        public static Func<bool> OverWindow; public delegate bool PivotOf(out Vector3d at, out double radius); public static PivotOf Pivot;
        static bool OverUI() { try { return (UnityEngine.EventSystems.EventSystem.current != null && UnityEngine.EventSystems.EventSystem.current.IsPointerOverGameObject()) || (OverWindow != null && OverWindow()); } catch (Exception) { return false; } }
        private bool dragLook, dragOrbit; private float level = -1f;
        private void SetZoom(float f) { FlightCamera fc = FlightCamera.fetch; if (fc == null) return; fc.SetFoV(f); fc.mainCamera.fieldOfView = f; if (ScaledCamera.Instance != null) ScaledCamera.Instance.SetFoV(f); }
        /// <summary>Up: away from the body the camera is at; in deep space the axis of the Milky Way.</summary>
        private Vector3 UpHere() { if (refBody != null && refBody != Sun) return ((Vector3)BodyRel().normalized); Vector3d g = RelDirFromEq(new Vector3d(-0.8676, -0.1884, 0.4602)); return (Vector3)g.normalized; }
        private bool PivotHere(out Vector3d at, out double rad)
        {
            at = Vector3d.zero; rad = 0; if (Pivot != null && Pivot(out at, out rad)) return true;
            if (refBody != null && refBody != Sun) { at = -AnchorW(); rad = refBody.Radius; return BodyRel().magnitude < 30 * rad; } return false;
        }
        private int mapNext;
        private void Update0()
        {
            if (Input.GetKeyDown(ToggleKey) && !Ctrl && !Typing && !Input.GetKey(KeyCode.LeftShift))
            {
                if (active) Deactivate(); else Activate();
            }
            // M while Free camera is on: give the stock camera back first, then open the map. Opening the map with Free camera still
            // holding the flight camera (OnMapEntered -> Deactivate during KSP's own switch) left the flight camera half
            // restored after the map closed: free-flying on the craft, no mouse look.
            if (mapNext > 0 && !active) { if (--mapNext == 0 && !MapView.MapIsEnabled) MapView.EnterMapView(); }
            if (active && !Typing && GameSettings.MAP_VIEW_TOGGLE.GetKeyDown()) { Deactivate(); mapNext = 2; return; }
            if (!active) return;

            float dt = Mathf.Min(Time.unscaledDeltaTime, 0.1f);
            // frames are shown at a steady rate but the measured frame time wobbles +-20% (25-40 ms at 30 fps): moving by the
            // raw value made everything step unevenly (judder). Motion uses the smoothed frame time; its sum still follows
            // real time, so speeds are unchanged.
            dtSmooth = dtSmooth <= 0 ? dt : dtSmooth + (dt - dtSmooth) * (1f - Mathf.Exp(-dt / 0.3f));
            float dtm = dtSmooth;
            // the wheel: about a quarter faster or slower with each notch, never more than three notches in one frame (free spinning
            // wheels shot up a hundredfold at a touch). With Alt it zooms
            float wheel = Input.GetAxis("Mouse ScrollWheel");
            if (wheel != 0 && !OverUI() && !Typing)
            {
                wheel = Mathf.Clamp(wheel, -0.3f, 0.3f); FlightCamera zc = FlightCamera.fetch;
                if (Alt) { float f = Mathf.Clamp(zc.mainCamera.fieldOfView * Mathf.Exp(-wheel * 1.2f), 0.5f, 100f); if (Mathf.Abs(f / origFov - 1) < 0.05f) f = origFov; SetZoom(f); }
                else speed = Clamp(speed * Math.Exp(wheel * 2.38));
            }
            if (KeyDown(KeyCode.KeypadPlus) || KeyDown(KeyCode.Equals)) speed = NextRung(speed, +1);
            if (KeyDown(KeyCode.KeypadMinus) || KeyDown(KeyCode.Minus)) speed = NextRung(speed, -1);
            if (KeyDown(KeyCode.Z)) { vel = Vector3d.zero; if (Alt) SetZoom(origFov); }
            if (KeyDown(KeyCode.V)) level = 0f;
            if (KeyDown(KeyCode.End)) SnapToCraft();
            if (KeyDown(KeyCode.Home)) JumpHome();

            bool plain = !Ctrl && !Alt;                                                    // with Alt or Ctrl a letter is a command, not flight
            Vector3 turnIn = !plain ? Vector3.zero : new Vector3(
                (Key(KeyCode.Keypad2) ? 1 : 0) - (Key(KeyCode.Keypad8) ? 1 : 0),
                (Key(KeyCode.Keypad6) ? 1 : 0) - (Key(KeyCode.Keypad4) ? 1 : 0),
                (Key(KeyCode.Q) ? 1 : 0) - (Key(KeyCode.E) ? 1 : 0)) * 60f;
            if (turnIn.sqrMagnitude > angVel.sqrMagnitude) angVel = Vector3.Lerp(angVel, turnIn, 1f - Mathf.Exp(-dt / 0.2f));   // 200 ms accel
            else angVel = Vector3.MoveTowards(angVel, turnIn, Mathf.Max(1f, angVel.magnitude) * dt / 0.5f);                    // stops within 500 ms
            if (Input.GetMouseButtonDown(0)) dragLook = !OverUI(); if (!Input.GetMouseButton(0)) dragLook = false;
            if (Input.GetMouseButtonDown(1)) dragOrbit = !OverUI(); if (!Input.GetMouseButton(1)) dragOrbit = false;
            float zoomed = Mathf.Min(1.2f, FlightCamera.fetch.mainCamera.fieldOfView / 60f), mx = Input.GetAxis("Mouse X"), my = Input.GetAxis("Mouse Y"); bool turned = angVel.sqrMagnitude > 1f;
            Quaternion q = camRot * Quaternion.Euler(angVel * (dtm * Mathf.Min(1f, 0.25f + 0.75f * zoomed)));
            if (dragLook && (mx != 0 || my != 0)) { q = q * Quaternion.Euler(-my * 3f * zoomed, mx * 3f * zoomed, 0); turned = true; }
            if (turned) { centerTarget = null; trackTarget = null; gotoLook = false; level = -1f; }                     // the user turns: the go-to stops aiming
            // level with the horizon again (V)
            if (level >= 0) { level += dt; Vector3 up = UpHere(), fw = q * Vector3.forward; if (Vector3.Cross(up, fw).sqrMagnitude > 1e-3f) q = Quaternion.Slerp(q, Quaternion.LookRotation(fw, up), 1f - Mathf.Exp(-dt / 0.15f)); if (level > 1f) level = -1f; }
            // the right mouse button: round what is selected, else round the body the camera is at. Close to its surface the same pull
            // moves as far over the ground as it does over the picture
            Vector3d at; double rad;
            if (dragOrbit && (mx != 0 || my != 0) && gotoTarget == null && PivotHere(out at, out rad))
            {
                Vector3d r = camRel - at; double gap = Math.Max(0, r.magnitude - rad) / Math.Max(1, rad); float k = 4f * (float)Math.Min(1, gap) * Mathf.Min(1f, zoomed * 1.2f); Vector3 right = q * Vector3.right, up = q * Vector3.up;
                Quaternion turn = Quaternion.AngleAxis(mx * k, up) * Quaternion.AngleAxis(-my * k, right); camRel = at + (QuaternionD)turn * r; q = turn * q; vel = Vector3d.zero; trackTarget = null;
            }
            q = Quaternion.LookRotation(q * Vector3.forward, q * Vector3.up);              // rounding never adds up
            camRot = q;

            Vector3 dir = !plain ? Vector3.zero : new Vector3(
                (Key(KeyCode.D) ? 1 : 0) - (Key(KeyCode.A) ? 1 : 0),
                (Key(KeyCode.R) ? 1 : 0) - (Key(KeyCode.F) ? 1 : 0),
                (Key(KeyCode.W) ? 1 : 0) - (Key(KeyCode.S) ? 1 : 0));
            if (testFly) { dir = testDir; speed = testSpeed; }                                 // KCTest: a held move key
            bool userMove = dir.sqrMagnitude > 0 || KeyDown(KeyCode.Z);
            if (StepGoTo(dtm, userMove))
            {
                KeepAboveSurface(); UpdateRefBody(); Rebase(); UpdateRegime(); FollowOrigin();
                return;
            }
            // near a body never down faster than about the height each second, however fast the wheel is set: one comes down gently from
            // any speed and never through the ground. Along the ground and away from it the camera is let go at once
            double top = speed; slowed = false;
            if (refBody != null && refBody.Radius > 0 && dir.sqrMagnitude > 0 && !(refBody == Sun && deep))
            {
                double h = Math.Max(0, BodyRel().magnitude - refBody.Radius - groundH), down = -Vector3d.Dot((Vector3d)(camRot * dir.normalized), BodyRel().normalized);
                double lim = down > 0 ? Math.Max(40, 1.2 * h) / Math.Max(down, 0.02) : Math.Max(20e3, 25 * h); if (lim < top) { top = lim; slowed = true; }
            }
            Vector3d target = (dir.sqrMagnitude > 0) ? (Vector3d)(camRot * dir.normalized) * top : Vector3d.zero;
            if (target.sqrMagnitude > vel.sqrMagnitude)
                vel = Vector3d.Lerp(vel, target, 1.0 - Math.Exp(-dt / 0.2));
            else
            {
                // at Mpc/s the camera was still drifting kpc/s many seconds later)
                Vector3d dv = target - vel; double step = Math.Max(top, vel.magnitude) * dt / 0.5;
                vel = dv.magnitude <= step ? target : vel + dv.normalized * step;
            }
            camRel += vel * dtm;
            KeepAboveSurface();
            UpdateRefBody();
            Rebase();
            UpdateRegime();
            FollowOrigin();
        }

        // Beyond 100 AU nothing of KSP's scene is drawn: TUFX's post effects (auto exposure, bloom, ambient occlusion) only
        static Type tufx; static bool tufxLooked;                                            // (looked for once: the search goes through every class of every mod, that was a jerk each time)
        private static void TufxFar(bool far)
        {
            try
            {
                if (!tufxLooked) { tufxLooked = true; tufx = AccessTools.TypeByName("TUFX.TexturesUnlimitedFXLoader"); } Type t = tufx; if (t == null) return;
                object inst = AccessTools.Field(t, "INSTANCE").GetValue(null); if (inst == null) return;
                Type st = AccessTools.TypeByName("TUFX.TUFXScene"); if (st == null) return;
                object flight = Enum.Parse(st, "Flight");
                string name = far ? "Default-Empty" : (string)AccessTools.Method(t, "GetProfileNameForScene").Invoke(inst, new[] { flight });
                object prof = AccessTools.Method(t, "GetProfileByName").Invoke(inst, new object[] { name });
                if (prof == null) return;
                AccessTools.Method(t, "ApplyProfile").Invoke(inst, new[] { prof, flight });
                Debug.Log("[KerbalCosmos.KCCam] TUFX profile " + name + (far ? " (deep space: own exposure and bloom only)" : " restored"));
            }
            catch (Exception e) { Debug.Log("[KerbalCosmos.KCCam] TUFX switch failed: " + e.Message); }
        }

        // ---- the world's floating origin follows the camera near other bodies (KSP keeps it on the craft). KSP builds
        // terrain (PQS around FlightCamera), Scatterer and EVE only near the origin's local scene: with the origin at the
        // craft, any other planet or moon was the low-detail scaled model only, and the local camera was parked.
        private bool originFollow;
        // no part can be under the mouse while the local camera is parked (KSP asked it for a ray every frame and logged an error)
        public static bool HoverPrefix(ref Part __result) { if (!LocalParked) return true; __result = null; return false; }
        public static bool FloatingOriginPrefix() { return !(Active && Instance.originFollow); }   // ours, not the craft's, while following
        // OFF (v30): with the origin at Mercury KSP unloaded and reloaded the landed craft every frame and the game crashed;
        // at Earth EVE's clouds flickered from the constant origin shifts. Needs a different approach (see HANDOFF).
        public static bool OriginFollowEnabled = false;
        private void FollowOrigin()
        {
            Vessel v = FlightGlobals.ActiveVessel;
            if (!OriginFollowEnabled) { if (originFollow) Debug.Log("[KerbalCosmos.KCCam] floating origin back to the craft"); originFollow = false; return; }
            if (refBody == null || refBody == Sun || far || v == null || FloatingOrigin.fetch == null) { originFollow = false; return; }
            // only in the craft's own system: an origin shifted light-years from loaded craft leaves them in float garbage
            if ((Base() + camRel - (Vector3d)v.CoM).magnitude > FAR_DISTANCE) { if (originFollow) Debug.Log("[KerbalCosmos.KCCam] floating origin back to the craft"); originFollow = false; return; }
            Vector3d world = Base() + camRel;
            double alt = BodyRel().magnitude - refBody.Radius;
            bool want = (world - (Vector3d)v.CoM).magnitude > 20000 && alt < Math.Max(4 * refBody.Radius, 5e6);
            if (want != originFollow) { originFollow = want; Debug.Log("[KerbalCosmos.KCCam] floating origin " + (want ? "follows the camera at " + refBody.bodyName : "back to the craft")); }
            if (want && world.sqrMagnitude > 5000.0 * 5000.0) FloatingOrigin.SetOffset(world);
        }

        private void UpdateRegime()
        {
            Vector3d world = Base() + camRel;
            // inside the bound procedural system the scene is as near as at home: KSP draws its planets (scaled meshes,
            // clouds, skies) exactly as without F7, so pressing F7 there changes nothing. Far only between the stars.
            bool inBound = ProxyStar != null && ProxyBodies.Count > 1 && CamFromProxyStar().magnitude < Math.Max(ProxyStar.sphereOfInfluence, 1e12)
                           // v53: and KSP's positions there are fine enough to draw from. They are counted from near the craft: a
                           // system 3 Gpc out steps by ~1e10 m (KSP drew its planets up to 0.1 AU off and clicks missed them).
                           // The craft there anchors KSP's world on it; otherwise only within ~3 kpc (steps under 20 km).
                           // v55: and the craft is there. Without it KSP lit its planets from the home Sun (its light follows
                           && ProxyPrecise;
            deep = (world - Sun.position).magnitude > FAR_DISTANCE;
            bool nowFar = deep && !inBound;
            if (nowFar != far)
            {
                far = nowFar;
                Camera sc = ScaledCamera.Instance != null ? ScaledCamera.Instance.cam : null;
                if (sc != null)
                {
                    if (far) { savedScaledMask = sc.cullingMask; sc.cullingMask = 0; }
                    else if (savedScaledMask != -1) { sc.cullingMask = savedScaledMask; savedScaledMask = -1; }
                }
                Debug.Log("[KerbalCosmos.KCCam] regime " + (far ? "FAR (>100 AU): scaled scene parked, star field sky" : "NEAR"));
                TufxFar(far);
            }
            Vessel v = FlightGlobals.ActiveVessel;
            // FAR (no home system around, e.g. a procedural system): the craft always stays on rails. With the scaled scene
            // parked, KSP/Kopernicus heating saw the star at the wrong place and cooked the craft stage by stage.
            bool hold = v != null && (far || (world - (Vector3d)v.CoM).magnitude > HOLD_DISTANCE);
            if (hold)
            {
                if (!v.packed) v.GoOnRails();
                OrbitPhysicsManager.HoldVesselUnpack(5);
            }
            if (hold != holding) { holding = hold; Debug.Log("[KerbalCosmos.KCCam] craft " + (hold ? "held on rails (" + (far ? "far regime" : "camera > 10 km away") + ")" : "released to physics")); }
        }

        private void LateUpdate()
        {
            if (!active) return;
            FlightCamera fc = FlightCamera.fetch; if (fc == null) return;
            Vector3d world = Base() + camRel;
            const double LOCAL_MAX = 2e7;                         // 20,000 km: float error ~2 m; beyond, scaled camera shows all
            double wm = world.magnitude;
            bool park = wm > LOCAL_MAX;
            fc.transform.position = park ? world * (LOCAL_MAX / wm) : world;
            if (park != localParked)
            {
                localParked = park;
                if (park) { savedLocalMask = fc.mainCamera.cullingMask; fc.mainCamera.cullingMask = 0; savedEvents = fc.mainCamera.eventMask; fc.mainCamera.eventMask = 0; }
                else if (savedLocalMask != -1) { fc.mainCamera.cullingMask = savedLocalMask; fc.mainCamera.eventMask = savedEvents; savedLocalMask = -1; }
            }
            Quiet(wm > 1e5); fc.transform.rotation = camRot;
            double alt = BodyRel().magnitude - refBody.Radius;
            fc.mainCamera.nearClipPlane = (float)Math.Max(0.21, Math.Min(500.0, alt * 0.001));
        }

        // Unity asks every camera what lies under the mouse. The small ones that ride on this one (EVA construction's, effects)
        // cannot tell this far out (float, near plane 0.3 m) and wrote an error into the log every frame.
        private readonly List<KeyValuePair<Camera, int>> quieted = new List<KeyValuePair<Camera, int>>(); private bool quiet;
        private void Quiet(bool on)
        {
            if (on == quiet) return; quiet = on; FlightCamera fc = FlightCamera.fetch;
            if (on && fc != null) { foreach (Camera c in fc.GetComponentsInChildren<Camera>(true)) if (c != fc.mainCamera && c.eventMask != 0) { quieted.Add(new KeyValuePair<Camera, int>(c, c.eventMask)); c.eventMask = 0; } }
            else { foreach (KeyValuePair<Camera, int> k in quieted) if (k.Key != null) k.Key.eventMask = k.Value; quieted.Clear(); }
        }

        private double groundH; private bool slowed;
        // The ground (KSP's own height of it, and what is really built there: hills, buildings) stops the camera a man's height above it, also
        // where the ground lies below the sea level of a world without a sea. A go-to that starts on the ground rises well over it first
        private void KeepAboveSurface()
        {
            double r = BodyRel().magnitude; groundH = 0; if (r <= 0) return;
            if (r > refBody.Radius * 1.5 + 2e5) return;                  // far above any terrain
            Vector3d world = Base() + camRel, up = BodyRel() / r; double terrain = 0, clear = 1.6;
            try { terrain = refBody.TerrainAltitude(refBody.GetLatitude(world), refBody.GetLongitude(world), true); if (refBody.ocean && terrain < 0) { terrain = 0; clear = 0.8; } } catch (Exception) { }
            double alt = r - refBody.Radius;
            if (alt < terrain + 400 && world.sqrMagnitude < 1e10)
            {
                RaycastHit hit; float from = (float)Math.Max(3, Math.Min(600, terrain + 30 - alt));
                if (Physics.Raycast((Vector3)(world + up * from), -(Vector3)up, out hit, from + 400, 1 << 15, QueryTriggerInteraction.Ignore)) { double g = alt + from - hit.distance; if (Math.Abs(g - terrain) < 60) terrain = g; }
            }
            groundH = terrain; if (gotoTarget != null && !gotoLand) clear += Math.Min(gotoD1, refBody.Radius * 0.05) * Math.Min(1, gotoT / 1.5);
            double minR = refBody.Radius + terrain + clear;
            if (r < minR)
            {
                camRel = up * minR - AnchorW();
                double vin = Vector3d.Dot(vel, up); if (vin < 0) vel -= up * vin;   // remove the inward component
            }
        }

        private CelestialBody Sun { get { return Planetarium.fetch != null && Planetarium.fetch.Sun != null ? Planetarium.fetch.Sun : FlightGlobals.Bodies[0]; } }
        // position used for the SCALED camera: true position inside 100 AU, parked at 100 AU (true direction) beyond
        private Vector3d ScaledWorld()
        {
            Vector3d world = Base() + camRel;
            if (!far) return world;
            Vector3d sun = Sun.position, d = world - sun;
            return sun + d * (FAR_DISTANCE / d.magnitude);
        }

        // ScaledSpace.LateUpdate shifts every scaled object by the scaled camera's position but not the camera:
        // re-place the camera afterwards so planets and camera share the same frame every frame.
        public static void ScaledSpacePostfix()
        {
            if (!Active || ScaledCamera.Instance == null) return;
            Vector3d world = Instance.ScaledWorld();
            ScaledCamera.Instance.transform.position = ScaledSpace.LocalToScaledSpace(world);
            ScaledCamera.Instance.transform.localRotation = Instance.camRot;
        }

        // scaled camera from double precision (ScaledSpace keeps its own floating origin)
        public static bool ScaledCameraPrefix(ScaledCamera __instance)
        {
            if (!Active) return true;
            Vector3d world = Instance.ScaledWorld();
            __instance.transform.position = ScaledSpace.LocalToScaledSpace(world);
            __instance.transform.localRotation = Instance.camRot;
            return false;
        }

        public const float FAST_GOTO_TIME = 3f, LONG_GOTO_TIME = 20f, CENTER_TIME = 1.5f;
        private Func<Vector3d> gotoTarget, centerTarget, trackTarget;
        private Vector3d gotoVel; private bool gotoLook = true; private double gotoD0, gotoD1; private Vector3d gotoU; private float gotoT, gotoDur; private string gotoName;
        private float centerT; private Quaternion centerFrom;

        /// <summary>Fly to a target (world position supplier), stopping at stopDist metres. A second call while flying = fast (3 s).</summary>
        public static void GoTo(Func<Vector3d> target, double stopDist, string name) { if (Active) GoToRel(() => RelFromWorld(target()), stopDist, name); }
        public static void Center(Func<Vector3d> target) { if (Active) CenterRel(() => RelFromWorld(target())); }
        public static bool ToggleTrack(Func<Vector3d> target) { return Active && ToggleTrackRel(() => RelFromWorld(target())); }
        /// <summary>Go to with a target in Free camera's target space (metres from Base(), see RelFromLocalPc): precise anywhere.</summary>
        public static void GoToRel(Func<Vector3d> target, double stopDist, string name) { GoToRel(target, stopDist, name, -1f); }
        public static void GoToRel(Func<Vector3d> target, double stopDist, string name, float dur)
        {
            if (!Active) return;
            KCCam c = Instance;
            Vector3d cam = c.camRel, tgt = target();
            Vector3d v = cam - tgt; double d0 = v.magnitude;
            bool again = c.gotoTarget != null && c.gotoName == name;
            c.gotoTarget = target; c.gotoName = name; c.gotoD0 = Math.Max(d0, 1e-3); c.gotoD1 = stopDist;
            c.gotoU = d0 > 0 ? v / d0 : (Vector3d)(c.camRot * Vector3.back);
            double ratio = Math.Max(1.0, c.gotoD0 / c.gotoD1);
            c.gotoDur = dur > 0 ? dur : again ? FAST_GOTO_TIME : Mathf.Clamp((float)(1.5 + 0.9 * Math.Log10(ratio)), FAST_GOTO_TIME, LONG_GOTO_TIME);
            c.gotoT = 0; c.gotoLand = false; c.vel = Vector3d.zero; c.trackTarget = null; c.gotoLook = true;
            Debug.Log("[KerbalCosmos.KCCam] go to " + name + (again ? " (fast)" : "") + ": " + FormatDist(d0) + " -> " + FormatDist(stopDist) + " in " + c.gotoDur.ToString("0.0", CultureInfo.InvariantCulture) + " s");
        }
        /// <summary>Down to the ground of a body, looking at the horizon at the end.</summary>
        public static void LandAt(CelestialBody b, string name)
        {
            if (!Active || b == null) return; Vector3d u = (CamRel - RelFromWorld(b.position)).normalized; double h = 0; Vector3d w = b.position + u * b.Radius;
            try { h = b.TerrainAltitude(b.GetLatitude(w), b.GetLongitude(w), true); if (b.ocean && h < 0) h = 0; } catch (Exception) { }
            GoToRel(() => RelFromWorld(b.position), b.Radius + h + 12, name, -1f); Instance.gotoLand = true;
        }
        private bool gotoLand;
        public static void CenterRel(Func<Vector3d> target)
        {
            if (!Active) return;
            Instance.centerTarget = target; Instance.centerT = 0; Instance.centerFrom = Instance.camRot;
        }
        /// <summary>Toggle keeping a target centred.</summary>
        public static bool ToggleTrackRel(Func<Vector3d> target)
        {
            if (!Active) return false;
            Instance.trackTarget = Instance.trackTarget == null ? target : null;
            if (Instance.trackTarget != null) CenterRel(target);
            return Instance.trackTarget != null;
        }
        public static bool IsGoingTo { get { return Active && Instance.gotoTarget != null; } }
        /// <summary>Counts finished go-tos (arrived, or stopped at a star's surface; not cancelled): the warp drive's arrival signal.</summary>
        public static int GoToArrivals;
        public static bool IsTracking { get { return Active && Instance.trackTarget != null; } }
        public static float FieldOfView { get { return FlightCamera.fetch != null ? FlightCamera.fetch.mainCamera.fieldOfView : 60f; } }
        /// <summary>Camera world position (double), valid while Free camera is active.</summary>
        // ---------------- automated test hooks (KCTest, KSP started with -seutest) ----------------
        public static bool TestActivate() { if (Instance == null) return false; if (!Instance.active) Instance.Activate(); return Instance.active; }
        public static void TestDeactivate() { if (Instance != null && Instance.active) Instance.Deactivate(); TestStop(); }
        bool testFly; Vector3 testDir; double testSpeed;
        public static void TestFly(Vector3 dirCam, double speedMs) { if (Instance == null) return; Instance.testFly = true; Instance.testDir = dirCam; Instance.testSpeed = speedMs; }
        public static void TestStop() { if (Instance == null) return; Instance.testFly = false; Instance.vel = Vector3d.zero; }
        public static double TestActualSpeed { get { return Instance != null ? Instance.vel.magnitude : 0; } }
        /// <summary>Flight velocity (world axes, m/s); zero when not flying with the move keys.</summary>
        public static Vector3d VelocityWorld { get { return Instance != null && Instance.active ? (Instance.gotoTarget != null ? Instance.gotoVel : Instance.vel) : Vector3d.zero; } }
        /// <summary>Put the camera at a world position (double) with a rotation; velocities zeroed.</summary>
        public static void TestPose(Vector3d world, Quaternion rot)
        {
            KCCam c = Instance; if (c == null || !c.active) return;
            c.gotoTarget = null; c.centerTarget = null; c.trackTarget = null;
            c.FoldAnchor(); c.camRel = world - c.refBody.position; c.camRot = rot; c.vel = Vector3d.zero; c.angVel = Vector3.zero;
            c.UpdateRefBody(); c.UpdateRegime(); c.SyncToInertial();
        }
        /// <summary>Moves the camera with a moving frame (a procedural planet it is parked at), metres in target space.</summary>
        public static void Carry(Vector3d d)
        {
            KCCam c = Instance; if (c == null || !c.active || double.IsNaN(d.x)) return;
            c.camRel += d;
            if (c.inertialOn && Planetarium.fetch != null) c.camRelI += QuaternionD.Inverse(Planetarium.Rotation) * d;
        }
        /// <summary>The camera to a place in the universe (pc from the Sun, grid origin + local), looking the same way: keeps the view
        /// where it is while the craft changes systems.</summary>
        public static void PlaceAt(Vector3d O, Vector3d l)
        {
            KCCam c = Instance; if (c == null || Planetarium.fetch == null) return; if (!c.active) c.Activate(); if (!c.active) return; Quaternion q = c.camRot;
            Vector3d d = (O - ProxyOriginPc) + (l - ProxyLocalPc);
            if (ProxyStar != null && d.magnitude * PCM < ProxyStar.sphereOfInfluence) { c.NoAnchor(); c.refBody = ProxyStar; c.camRel = RelDirFromEq(d) * PCM; }
            else { c.NoAnchor(); c.refBody = c.Sun; Vector3d g = new Vector3d(Math.Round((O.x + l.x) / GRID) * GRID, Math.Round((O.y + l.y) / GRID) * GRID, Math.Round((O.z + l.z) / GRID) * GRID); c.originPc = g; c.SetAnchorI(); c.camRel = RelDirFromEq((O - g) + l) * PCM; }
            c.camRot = q; c.vel = Vector3d.zero; c.UpdateRefBody(); c.UpdateRegime(); c.SyncToInertial();
        }
        public static bool PushOutRel(Vector3d center, double radius)
        {
            KCCam c = Instance; if (c == null || !c.active) return false;
            Vector3d d = c.camRel - center; double m = d.magnitude;
            if (m >= radius) return false;
            Vector3d n = m > 0 ? d / m : (Vector3d)(c.camRot * Vector3.back);
            c.camRel = center + n * radius;
            double vin = Vector3d.Dot(c.vel, n); if (vin < 0) c.vel -= n * vin;         // stop the inward motion
            if (c.gotoTarget != null) { c.gotoTarget = null; GoToArrivals++; Debug.Log("[KerbalCosmos.KCCam] go to stopped at a star's surface"); }
            return true;
        }
        public static bool TryGetWorldPos(out Vector3d world)
        {
            world = Vector3d.zero;
            if (!Active) return false;
            world = Instance.Base() + Instance.camRel; return true;
        }

        private Quaternion LookAt(Vector3d from, Vector3d to)
        {
            Vector3d d = to - from; if (d.sqrMagnitude <= 0) return camRot;
            return Quaternion.LookRotation((Vector3)d.normalized, camRot * Vector3.up);
        }

        // returns true when the go-to moved the camera this frame
        private bool StepGoTo(float dt, bool userInput)
        {
            Vector3d cam = camRel;
            if (centerTarget != null)
            {
                centerT += dt;
                float s = Mathf.Clamp01(centerT / CENTER_TIME); s = s * s * (3 - 2 * s);
                camRot = Quaternion.Slerp(centerFrom, LookAt(cam, centerTarget()), s);
                if (centerT >= CENTER_TIME) centerTarget = null;
            }
            else if (trackTarget != null) camRot = LookAt(cam, trackTarget());
            if (gotoTarget == null) return false;
            if (userInput) { Debug.Log("[KerbalCosmos.KCCam] go to cancelled"); gotoTarget = null; gotoVel = Vector3d.zero; return false; }
            gotoT += dt;
            float u = Mathf.Clamp01(gotoT / gotoDur); float e = u * u * (3 - 2 * u);
            double d = Math.Exp(Math.Log(gotoD0) + (Math.Log(gotoD1) - Math.Log(gotoD0)) * e);
            Vector3d tgt = gotoTarget();
            Vector3d pos = tgt + gotoU * d;
            Vector3d prev = camRel;
            camRel = pos;
            if (gotoLook)
            {
                Quaternion to = LookAt(pos, tgt); Vector3 up = (Vector3)gotoU, fw = Vector3.ProjectOnPlane(camRot * Vector3.up + camRot * Vector3.forward, up);
                if (gotoLand && u > 0.7f && fw.sqrMagnitude > 1e-4f) to = Quaternion.LookRotation(fw, up);                       // coming down to the ground: up to the horizon
                camRot = Quaternion.Slerp(camRot, to, 1f - Mathf.Exp(-dt / 0.35f));
            }
            vel = Vector3d.zero;
            gotoVel = dt > 0 ? (pos - prev) / dt : Vector3d.zero;                               // the star field scans ahead of it
            speed = NextRung(Math.Max(Ladder[0], d * 0.2), -1);
                                                                                                // taking over mid-flight does not jump
            if (u >= 1f)
            {
                gotoTarget = null; gotoVel = Vector3d.zero;
                speed = gotoLand ? 100 : NextRung(Math.Max(Ladder[0], d * 0.2), -1); gotoLand = false;
                Debug.Log("[KerbalCosmos.KCCam] arrived at " + gotoName);
                GoToArrivals++;
            }
            return true;
        }

        // ---------------- public API (used by KerbalCosmos star field) ----------------
        /// <summary>Camera offset from the Sun, in metres, world axes. False when Free camera is not active.</summary>
        public static bool TryGetOffsetFromSun(out Vector3d worldOffset)
        {
            worldOffset = Vector3d.zero;
            if (!Active || FlightGlobals.Bodies == null || FlightGlobals.Bodies.Count == 0) return false;
            CelestialBody sun = Planetarium.fetch != null && Planetarium.fetch.Sun != null ? Planetarium.fetch.Sun : FlightGlobals.Bodies[0];
            worldOffset = (Instance.Base() + Instance.camRel) - sun.position;
            return true;
        }

        // ---------------- helpers ----------------
        private void UpdateRefBody()
        {
            if (ProxyStar != null && Planetarium.fetch != null)
            {
                Vector3d dStar = CamFromProxyStar();
                if (dStar.magnitude < ProxyStar.sphereOfInfluence)
                {
                    // inside the bound system: the star, or (precise positions: always since v54) its planets and moons
                    CelestialBody pick = ProxyStar; double pickSoi = double.MaxValue;
                    if (ProxyKspPrecise)
                        foreach (CelestialBody b in ProxyBodies)
                        {
                            if (b == ProxyStar) continue;
                            double d = (ProxyStar.position + dStar - b.position).magnitude;
                            if (d < b.sphereOfInfluence && b.sphereOfInfluence < pickSoi) { pick = b; pickSoi = b.sphereOfInfluence; }
                        }
                    if (pick != refBody)
                    {
                        camRel = pick == ProxyStar ? dStar : ProxyStar.position + dStar - pick.position;
                        refBody = pick; NoAnchor();
                        Debug.Log("[KerbalCosmos.KCCam] frame: " + pick.bodyName + " (" + pick.bodyDisplayName + ")");
                    }
                    return;
                }
                if (ModeP)
                {
                    // leaving the bound system: the Sun's frame on the star's grid origin (exact), no far world positions
                    Vector3d local = ProxyLocalPc + EqFromRelDir(dStar) / PCM;
                    refBody = Sun; NoAnchor(); originPc = ProxyOriginPc; SetAnchorI();
                    camRel = Planetarium.Rotation * (new Vector3d(local.x, local.z, local.y) * PCM);
                    Debug.Log("[KerbalCosmos.KCCam] frame: left the bound system");
                    Rebase(); return;
                }
            }
            Vector3d world = Base() + camRel;
            CelestialBody best = FlightGlobals.Bodies[0];                     // the Sun
            double bestSoi = double.MaxValue;
            foreach (CelestialBody b in FlightGlobals.Bodies)
            {
                if (IsProxy(b)) continue;                                        // only through the bound system above
                double d = (world - b.position).magnitude;
                double soi = (b.orbit == null) ? double.MaxValue : b.sphereOfInfluence;
                if (d < soi && soi < bestSoi) { best = b; bestSoi = soi; }
            }
            if (best != refBody) { if (best != Sun) { FoldAnchor(); world = Base() + camRel; } camRel = world - best.position; refBody = best; NoAnchor(); if (best == Sun) Rebase(); }
        }

        private void SnapToCraft()
        {
            Vessel v = FlightGlobals.ActiveVessel; if (v == null) return;
            FoldAnchor(); refBody = v.mainBody;
            Vector3d back = (Vector3d)(camRot * Vector3.back) * Math.Max(30.0, v.vesselSize.magnitude * 3.0);
            camRel = (Vector3d)v.CoM + back - refBody.position; vel = Vector3d.zero; speed = 10;
        }

        private void JumpHome()
        {
            CelestialBody home = FlightGlobals.GetHomeBody(); if (home == null) return;
            FoldAnchor(); refBody = home;
            Vector3d away = (Vector3d)(camRot * Vector3.back) * (home.Radius * 3.0);
            camRel = away; vel = Vector3d.zero; speed = Ladder[6];
        }

        private static double Clamp(double s) { return Math.Max(Ladder[0], Math.Min(Ladder[Ladder.Length - 1], s)); }

        private static double NextRung(double s, int dir)
        {
            if (dir > 0) { foreach (double r in Ladder) if (r > s * 1.0001) return r; return Ladder[Ladder.Length - 1]; }
            for (int i = Ladder.Length - 1; i >= 0; i--) if (Ladder[i] < s * 0.9999) return Ladder[i];
            return Ladder[0];
        }

        private static int RungOf(double s) { int k = 0; for (int i = 0; i < Ladder.Length; i++) if (Ladder[i] <= s * 1.0001) k = i; return k; }

        public static string FormatSpeed(double v)
        {
            CultureInfo ci = CultureInfo.InvariantCulture;
            if (v < 1e3) return v.ToString("0.##", ci) + " m/s";
            if (v < 0.01 * C) return (v / 1e3).ToString("0.##", ci) + " km/s";
            if (v < 0.5 * AU) return (v / C).ToString("0.###", ci) + " c";
            if (v < 0.5 * PC) return (v / AU).ToString("0.###", ci) + " AU/s";
            if (v < 1e3 * PC) return (v / PC).ToString("0.###", ci) + " pc/s";
            if (v < 1e6 * PC) return (v / (1e3 * PC)).ToString("0.###", ci) + " kpc/s";
            if (v < 1e9 * PC) return (v / (1e6 * PC)).ToString("0.###", ci) + " Mpc/s";
            return (v / (1e9 * PC)).ToString("0.###", ci) + " Gpc/s";
        }

        public static string FormatDist(double d)
        {
            CultureInfo ci = CultureInfo.InvariantCulture;
            if (d < 1e4) return d.ToString(d < 100 ? "0.0" : "0", ci) + " m";
            if (d < 0.01 * AU) return (d / 1e3).ToString("#,0", ci) + " km";
            if (d < 0.1 * LY) return (d / AU).ToString("0.###", ci) + " AU";
            double l = d / LY; return l < 100 ? l.ToString("0.00", ci) + " ly" : l < 1e6 ? l.ToString("#,0", ci) + " ly" : l < 1e9 ? (l / 1e6).ToString("0.00", ci) + " million ly" : (l / 1e9).ToString("0.00", ci) + " billion ly";
        }

        // the true distance from the Sun (the bound system is held near home in KSP: its KSP distance is not this)
        private double UniverseFromSun() { Vector3d l; return TryGetLocalPc(out l) ? (l + OriginPc).magnitude * PCM : (Base() + camRel - Sun.position).magnitude; }
        private GUIStyle style, hintStyle; private bool uiHidden, help; private float helpUntil;
        private void HideUI() { uiHidden = true; } private void ShowUI() { uiHidden = false; }
        private void OnGUI()
        {
            // a text box of any window with the keyboard; a click on the sky takes it away again (also from one that was closed meanwhile)
            if (active && Event.current.type == EventType.MouseDown && !OverUI()) GUIUtility.keyboardControl = 0; if (Event.current.type == EventType.Repaint) imguiText = GUIUtility.keyboardControl != 0;
            if (!active || uiHidden || TypingLock) return;                                 // (the search window opens where these lines are)
            float ui = Mathf.Clamp(GameSettings.UI_SCALE, 0.7f, 3f);
            if (style == null) { style = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.UpperCenter }; style.normal.textColor = new Color(0.85f, 0.95f, 1f); hintStyle = new GUIStyle(style); hintStyle.normal.textColor = new Color(0.75f, 0.85f, 0.92f, 0.85f); }
            style.fontSize = Mathf.RoundToInt(15 * ui); hintStyle.fontSize = Mathf.RoundToInt(12 * ui);
            if (KeyDownGui(KeyCode.K)) { help = !help; helpUntil = 0; }
            double alt = Math.Max(0, BodyRel().magnitude - refBody.Radius - groundH); float fov = FieldOfView;
            string s = "Free camera   speed " + FormatSpeed(speed) + (vel.sqrMagnitude > 0 ? "   flying " + FormatSpeed(vel.magnitude) + (slowed ? " (slowed near " + BodyName() + ")" : "") : "") +
                       "\n" + (deep && !RidesProxyBody ? "deep space   " + FormatDist(UniverseFromSun()) + " from the Sun" : BodyName() + "   " + FormatDist(alt) + (groundH != 0 ? " above the ground" : " high")) +
                       (Mathf.Abs(fov - origFov) > 0.5f ? "   zoom " + (origFov / fov).ToString(fov > origFov / 10 ? "0.0" : "0", CultureInfo.InvariantCulture) + " x" : "") +
                       (gotoTarget != null ? "   going to " + gotoName : trackTarget != null ? "   following" : "");
            float y = Screen.height * 0.16f + 40; GUI.Label(new Rect(0, y, Screen.width, 60 * ui), s, style);   // below the stock altimeter and KSP's own messages
            string home = FlightGlobals.GetHomeBody() != null ? FlightGlobals.GetHomeBody().bodyDisplayName.Replace("^N", "") : "home";
            string h = !help && Time.unscaledTime > helpUntil ? KCKeys.Name(ToggleKey) + " back · K keys" :
                       KCKeys.Name(ToggleKey) + " back to the craft · W A S D R F fly · Q E roll · left mouse look · right mouse round it · wheel speed · Alt + wheel zoom · Z stop · V level\n" +
                       "Enter find by name · click select · double click or G go there · C centre · T follow · I facts · Alt+T target · " + KCKeys.AltName(KCKeys.Orbit) + " orbit with the craft · " + KCKeys.AltName(KCKeys.Jump) + " jump · " + KCKeys.AltName(KCKeys.Places) + " places · End craft · Home " + home + " · K keys";
            GUI.Label(new Rect(0, y + 44 * ui, Screen.width, 60 * ui), h, hintStyle);
        }
        private int kFrame; private bool KeyDownGui(KeyCode k) { if (Event.current.type != EventType.Repaint || kFrame == Time.frameCount) return false; kFrame = Time.frameCount; return KeyDown(k) && !Alt && !Ctrl; }
        private string BodyName() { return refBody == null ? "" : (refBody.bodyDisplayName ?? refBody.bodyName).Replace("^N", "").Replace("^F", "").Replace("^M", "").Replace("^n", ""); }
    }
}
