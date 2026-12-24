// KerbalCosmos: the map, out to the edge of the universe. KSP's map ends with the planets; past that this one goes on, with the
// same mouse: the wheel zooms on out, from thousands of astronomical units to billions of light-years, and the real stars,
// nebulae and galaxies are drawn from where that camera is. On top of them:
//  * the craft and its way ahead through the galaxy (KCNav, under the pull of the galaxy and the star it is near): on its
//    way between the stars, or as it will go on once it has escaped the star it is at; a planned burn as a second line;
//  * the stars it will pass, with when and how close; the closest approach to the target;
//  * any star, nebula or galaxy: click to select, double click to look at it, "Set as target" to steer for it. The target
//    gets KSP's own target marks on the navball and a mark in the sky, and the planner: how much of a burn, now, reaches it
//    in how long; as a real maneuver node, from an orbit around a planet too.
// Lines are drawn as seen from the galaxy the craft is in. Up close there is one more way to see them: as the turning stars do, so that a line that
// hits a star on the map hits it in fact. The one fades out where the other fades in; neither is ever bent into the other.
// The long calculations run on another thread; KSP's things are only touched here.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using KSP.UI.Screens.Mapview;
using UnityEngine;

namespace KerbalCosmos
{
    [KSPAddon(KSPAddon.Startup.Flight, false)]
    [DefaultExecutionOrder(20000)]                                                              // after KSP's map camera
    public class KCMap : MonoBehaviour
    {
        const double PCM = KCNav.PCM, AU = 1.495978707e11, LY_PC = 1 / 3.261563777;
        static readonly CultureInfo CI = CultureInfo.InvariantCulture;
        public static KCMap I;

        // ================================================================ where the map is seen from
        /// <summary>The map is up: the sky is drawn from the map's camera, EyeO + EyeL (pc from the Sun).</summary>
        public static bool Eye { get { return I != null && I.on; } }
        /// <summary>Zoomed out beyond KSP's own map: only the universe is drawn.</summary>
        public static bool Deep { get { return I != null && I.on && I.deep; } }
        /// <summary>The view moves along with the craft (not looking at some star or galaxy).</summary>
        public static bool WithCraft { get { return !Deep || I.focus.kind == Picker.K.None; } }
        public static Vector3d EyeO, EyeL;
        /// <summary>From where the map is seen from now to where it will be when its flight (the wheel, another thing to look at) is over, pc.</summary>
        public static Vector3d ToGo;
        bool on, deep, locked; double D = 0.01, zoomTo; Vector3d focO, focL, slide; float slideT = 1; Picker.Sel focus, outTo; double outDist; float kspDist, lastDist, restAt; int maskWas; Camera[] fx;
        const double KSP_MAX = 3000 * AU, KSP_MAX_CRUISE = 20 * AU, SPAN = 2e10;                     // how far KSP's own map goes; the universe
        static double KspMax { get { return KCProxies.CruiseOn ? KSP_MAX_CRUISE : KSP_MAX; } }
        /// <summary>KSP's own map ends a little past the planets (the tracking station too): beyond, it showed the bodies kept in reserve.</summary>
        public static void LimitZoom() { PlanetariumCamera pc = PlanetariumCamera.fetch; if (pc == null || ScaledSpace.Instance == null) return; float want = (float)(KSP_MAX / ScaledSpace.ScaleFactor); if (pc.maxDistance > want) { pc.maxDistance = want; if (pc.Distance > want) pc.SetDistance(want); } }
        /// <summary>How far the point the map looks at moves (pc from the Sun) while the universe clock goes from y0 to y1.</summary>
        public static Vector3d Drift(double y0, double y1)
        {
            if (I == null) return Vector3d.zero; Vector3d a, b, c, d;
            if (I.focus.kind != Picker.K.None && I.deep) { if (!Picker.PlaceAt(I.focus, y0, out a, out b) || !Picker.PlaceAt(I.focus, y1, out c, out d)) return Vector3d.zero; return (c - a) + (d - b); }
            if (KCProxies.CruiseOn) return KCProxies.CruiseDrift(y0, y1);
            if (KCProxies.Bound == null || !KCCam.ProxyPrecise) return Vector3d.zero;
            KCProxies.BoundPath.At(y0, out a, out b); KCProxies.BoundPath.At(y1, out c, out d); return (c - a) + (d - b);
        }

        void Awake() { I = this; GameEvents.OnMapExited.Add(Exit); GameEvents.onHideUI.Add(H); GameEvents.onShowUI.Add(S); }
        void OnDestroy() { Exit(); GameEvents.OnMapExited.Remove(Exit); GameEvents.onHideUI.Remove(H); GameEvents.onShowUI.Remove(S); Lock(false, false); if (over != null) Destroy(over.gameObject); if (mark != null) Destroy(mark.gameObject); if (I == this) I = null; }
        bool uiHidden; void H() { uiHidden = true; } void S() { uiHidden = false; }
        void Exit() { if (deep) { Undeep(); if (kspDist > 0 && PlanetariumCamera.fetch != null) PlanetariumCamera.fetch.SetDistance(kspDist); } on = false; outDist = 0; hover = new Picker.Sel(); }

        static Camera Cam { get { return PlanetariumCamera.fetch != null ? PlanetariumCamera.Camera : null; } }
        /// <summary>Where KSP's map looks at, pc from the Sun.</summary>
        static void KspFocus(out Vector3d O, out Vector3d l)
        {
            Vector3d w = ScaledSpace.ScaledToLocalSpace(PlanetariumCamera.fetch.GetPivot().position);
            if (KCCam.ProxyPrecise) { O = KCCam.ProxyOriginPc; l = KCCam.ProxyLocalPc + KCCam.EqFromRelDir(w - KCCam.ProxyStar.position) / PCM; }
            else { O = Vector3d.zero; l = KCCatalog.WorldToPc(w); }
        }
        void GoDeep(double d) { if (deep) return; deep = true; D = d; outDist = 0; maskWas = Cam.cullingMask & 0x7FFFFFFF; Hide(); }
        // KSP's part of the map away: its camera draws nothing, no lines, no effects, no icons (every frame: KSP switches some of it itself)
        void Hide()
        {
            Cam.cullingMask = 0; Camera v = MapView.fetch != null ? MapView.fetch.VectorCamera : null; if (v != null && v.enabled) v.enabled = false; if (fx == null || fx.Length == 0) { var l = new List<Camera>(); foreach (Camera q in Camera.allCameras) if (q != null && q.name.StartsWith("MapFX")) l.Add(q); fx = l.ToArray(); }
            foreach (Camera q in fx) if (q != null && q.enabled) q.enabled = false; GameObject n = MapViewCanvasUtil.NodeContainer != null ? MapViewCanvasUtil.NodeContainer.gameObject : null; if (n != null && n.activeSelf) n.SetActive(false);
        }
        void Undeep()
        {
            deep = false; zoomTo = 0; focus = new Picker.Sel(); slideT = 1; bool map = MapView.MapIsEnabled; Camera c = Cam; if (c != null && maskWas != 0) c.cullingMask = maskWas; Camera v = MapView.fetch != null ? MapView.fetch.VectorCamera : null; if (v != null) v.enabled = map;
            if (fx != null) foreach (Camera q in fx) if (q != null) q.enabled = map; if (MapViewCanvasUtil.NodeContainer != null) MapViewCanvasUtil.NodeContainer.gameObject.SetActive(true);
        }
        /// <summary>Back to KSP's own map, as near as it was.</summary>
        void Planets() { focus = new Picker.Sel(); KCProxies.FocusMap(FlightGlobals.ActiveVessel); if (deep) Undeep(); PlanetariumCamera pc = PlanetariumCamera.fetch; pc.SetDistance(kspDist > 0 && kspDist < 0.9f * pc.maxDistance ? kspDist : (float)(80 * AU / ScaledSpace.ScaleFactor)); }
        // out there KSP's own map must not react to clicks (its orbits and nodes are all still there, unseen, in one spot)
        void Lock(bool map, bool cam)
        {
            int want = (map ? 1 : 0) + (cam ? 2 : 0); if (want == lockNow) return; lockNow = want; if (want == 0) { InputLockManager.RemoveControlLock("KCMap"); return; }
            InputLockManager.SetControlLock((map ? ControlTypes.MAP_UI | ControlTypes.MANNODE_ADDEDIT | ControlTypes.MANNODE_DELETE : ControlTypes.None) | (cam ? ControlTypes.CAMERACONTROLS : ControlTypes.None), "KCMap");
        }
        int lockNow;

        float nextErr; void Oops(string at, Exception e) { if (Time.unscaledTime < nextErr) return; nextErr = Time.unscaledTime + 5; Debug.LogError("[KerbalCosmos.Map] " + at + ": " + e); }
        void LateUpdate()
        {
            try { View(); } catch (Exception e) { Oops("view", e); }
            try { Ahead(); } catch (Exception e) { Oops("way ahead", e); }
        }
        static bool OverUI { get { return (UnityEngine.EventSystems.EventSystem.current != null && UnityEngine.EventSystems.EventSystem.current.IsPointerOverGameObject()) || KCGui.Over(); } }
        void View()
        {
            PlanetariumCamera pc = PlanetariumCamera.fetch; if (!MapView.MapIsEnabled || pc == null || Cam == null || ScaledSpace.Instance == null) { if (on) Exit(); Lock(false, false); return; }
            Slide(pc, !on); if (!on) { on = true; if (KCProxies.CruiseOn && !deep) GoDeep(Math.Max(D, 5)); else if (!deep) FirstLook(pc); }
            float want = (float)(KspMax / ScaledSpace.ScaleFactor); if (pc.maxDistance != want) { pc.maxDistance = want; if (pc.Distance > want) pc.SetDistance(want); }
            bool mine = KCGui.Over(); Lock(deep || mine, mine); float wheel = OverUI ? 0 : GameSettings.AXIS_MOUSEWHEEL.GetAxis() * pc.zoomScaleFactor;
            if (!mine) { if (GameSettings.ZOOM_IN.GetKey()) wheel += pc.zoomScaleFactor * 0.04f; if (GameSettings.ZOOM_OUT.GetKey()) wheel -= pc.zoomScaleFactor * 0.04f; }
            double km = KspMax / PCM; if (!deep && pc.Distance >= 0.995f * pc.maxDistance && (wheel < 0 || outDist > 0)) { Picker.Sel to = outTo; double far = outDist; GoDeep(km); if (far > 0) Focus(to, far); }
            if (!deep) { if (wheel != 0) outDist = 0; if (outDist > 0) pc.SetDistance(pc.Distance * Mathf.Exp(14 * Mathf.Min(0.05f, Time.unscaledDeltaTime))); else if (Mathf.Abs(pc.Distance - lastDist) > 0.002f * lastDist) { lastDist = pc.Distance; restAt = Time.unscaledTime + 0.5f; } else if (Time.unscaledTime > restAt && pc.Distance < 0.7f * pc.maxDistance) kspDist = pc.Distance; }      // (where it was looked at from, not where the wheel went by)
            if (deep)
            {
                if (wheel != 0) zoomTo = Math.Max(1e-7, zoomTo > 0 ? zoomTo : D) * Math.Exp(-wheel * 2.6);
                if (zoomTo > 0) { zoomTo = Math.Max(MinD(), Math.Min(SPAN, zoomTo)); double f = Math.Log(zoomTo / D); D *= Math.Exp(Math.Sign(f) * Math.Min(Math.Abs(f), Math.Min(Math.Abs(f) * 9, 14) * Time.unscaledDeltaTime)); if (Math.Abs(f) < 1e-3) { D = zoomTo; zoomTo = 0; } }
                pc.SetDistance(pc.maxDistance); if (focus.kind == Picker.K.None && D < km * 0.98) Undeep(); else Hide();
            }
            // the eye: from the focus along KSP's map camera
            Vector3d O, l; if (focus.kind == Picker.K.None || !deep || !Picker.PlaceAt(focus, KCTime.Years, out O, out l)) { focus = new Picker.Sel(); KspFocus(out O, out l); }
            focO = O; focL = l; Vector3d end = l; if (slideT < 1) { slideT = Mathf.Min(1, slideT + Time.unscaledDeltaTime / 1.2f); float u = slideT * slideT * (3 - 2 * slideT); l += slide * (1 - u); }
            Transform ct = Cam.transform; double d = deep ? D : (ct.position - pc.GetPivot().position).magnitude * ScaledSpace.ScaleFactor / PCM; if (!deep) D = d;
            Vector3d fwd = KCCam.EqFromRelDir((Vector3d)ct.forward); l -= fwd * d; ToGo = deep ? end - fwd * (zoomTo > 0 ? zoomTo : d) - l : Vector3d.zero; if (Math.Abs(l.x) > 768 || Math.Abs(l.y) > 768 || Math.Abs(l.z) > 768) { Vector3d g = KCTime.Grid(l); O += g; l -= g; } EyeO = O; EyeL = l;
        }
        // KSP's map creeps to whatever it looks at next. Between planets that far apart, or after the craft was put into another system,
        // it was under way for ten seconds with nothing to see: far off it goes faster, and the map opens where it looks.
        static readonly System.Reflection.FieldInfo creep = typeof(PlanetariumCamera).GetField("cameraVel", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        static void Slide(PlanetariumCamera pc, bool opening)
        {
            Transform p = pc.GetPivot(); if (p == null || p.parent == null || p.parent == ScaledSpace.Instance.transform) return; float off = p.localPosition.magnitude; if (!opening && !(off > 3 * pc.Distance)) return;
            float f = opening ? 0 : Mathf.Exp(-9 * Mathf.Min(0.1f, Time.unscaledDeltaTime)); p.localPosition *= f; if (creep != null) creep.SetValue(pc, (Vector3)creep.GetValue(pc) * f);
        }
        // the first time at a world the map opens so that the craft's way around it can be seen (KSP's own distance is made for Kerbin)
        void FirstLook(PlanetariumCamera pc)
        {
            Vessel v = FlightGlobals.ActiveVessel; CelestialBody b = v != null ? v.mainBody : null; if (b == null || v.orbit == null || b == looked) return; looked = b;
            double r = Math.Max(1.6 * b.Radius, v.orbit.eccentricity < 1 ? Math.Min(v.orbit.ApR, b.sphereOfInfluence) : Math.Min(1.5 * v.orbit.radius, b.sphereOfInfluence)); float want = (float)(2.4 * r / ScaledSpace.ScaleFactor);
            if (pc.Distance < 0.5f * want || pc.Distance > 60 * want) { pc.SetDistance(want); lastDist = kspDist = want; }
        }
        CelestialBody looked;
        double MinD() { return focus.kind == Picker.K.None ? 0.97 * KspMax / PCM : focus.kind == Picker.K.Dso ? 0.4 * Math.Max(0.1, focus.R) : 1e-6; }
        /// <summary>Look at something (nothing: the craft), from a distance that suits it, or a given one.</summary>
        void Focus(Picker.Sel s, double dist = 0)
        {
            if (!on) return; Vector3d O0 = focO, l0 = focL, O, l; if (s.kind == Picker.K.None) { KCProxies.FocusMap(FlightGlobals.ActiveVessel); KspFocus(out O, out l); } else if (!Picker.PlaceAt(s, KCTime.Years, out O, out l)) return;
            if (!deep) { outTo = s; outDist = dist > 0 ? dist : 1; return; } focus = s; slide = (O0 - O) + (l0 - l); slideT = 0;
            zoomTo = dist > 0 ? dist : s.kind == Picker.K.Dso ? Math.Max(3.2 * s.R, Math.Min(D, 40 * s.R)) : s.IsStar ? Math.Max(0.02, Math.Min(D, 30)) : Math.Max(MinD(), D);
        }

        /// <summary>The map looks at something from a distance (pc): for the automated look round.</summary>
        public static void TestLook(Picker.Sel s, double pc)
        {
            if (I == null || !I.on) return; if (I.deep || pc > KspMax / PCM) { I.Focus(s, pc); return; }
            if (PlanetariumCamera.fetch != null) PlanetariumCamera.fetch.SetDistance((float)(pc * PCM / ScaledSpace.ScaleFactor));
        }

        // ================================================================ the way ahead
        /// <summary>The craft's place in the universe, pc from the Sun.</summary>
        public static bool Craft(out Vector3d O, out Vector3d l) { O = l = Vector3d.zero; Vessel v = FlightGlobals.ActiveVessel; if (v == null || v.orbit == null || Planetarium.fetch == null) return false; KCNav.State s = KCProxies.StateOf(v); O = s.O; l = s.l + KCTime.Shift; return true; }

        class Way_ { public List<KCNav.State> path, plan; public KCNav.State from; public KCNav.Field f; public bool ca; public double caT, caD, caV, view, stopT; public KCNav.State caAt; }
        class Job { public Way_ w = new Way_(); public KCNav.State burnt; public bool planned; public double T, pT; public KCNav.Field pf; public KCNav.Mover target; public double into; public volatile bool done; }
        Way_ way = new Way_(); Job job; bool free; string freeWhy = ""; float nextPath;
        public static List<KCNav.Pass> PassesAhead = new List<KCNav.Pass>(); volatile bool passBusy; volatile List<KCNav.Pass> passNew; float nextPass; readonly ProcStars.Lanes lanes = new ProcStars.Lanes();

        /// <summary>The state a craft leaves its star with: on its own way already, or once it has escaped (its last orbit is open).
        /// planned: after its maneuvers.</summary>
        static bool Escape(Vessel v, bool planned, out KCNav.State s, out string why)
        {
            s = new KCNav.State(); why = ""; if (v == null || v.orbit == null) return false; PatchedConicSolver ps = v.patchedConicSolver; double toPc = KCNav.YEAR / PCM; if (planned && (ps == null || ps.flightPlan == null || ps.flightPlan.Count == 0 || ps.maneuverNodes.Count == 0)) return false;
            if (KCProxies.CruiseOn && v == KCProxies.Lead)
            {
                s = KCProxies.Craft; if (planned) { ManeuverNode n = ps.maneuverNodes[ps.maneuverNodes.Count - 1]; s.v = KCProxies.AroundVel + KCCam.EqFromRelDir(ps.flightPlan[ps.flightPlan.Count - 1].getOrbitalVelocityAtUT(n.UT + 1).xzy) * toPc; } return true;
            }
            CelestialBody sun = Planetarium.fetch.Sun, star = KCProxies.Bound != null ? KCProxies.Star : null; if (v.LandedOrSplashed) { why = "on the ground"; return false; }
            Orbit o = v.orbit; if (planned) o = ps.flightPlan[ps.flightPlan.Count - 1]; else if (ps != null && ps.patches != null) foreach (Orbit q in ps.patches) if (q != null && q.activePatch) o = q;
            if (o == null || o.referenceBody == null || (o.referenceBody != sun && o.referenceBody != star)) { why = "in orbit around " + (o != null && o.referenceBody != null ? o.referenceBody.displayName.LocalizeRemoveGender() : "a planet"); return false; }
            if (!(o.eccentricity > 1.0000001)) { why = "in orbit around " + (o.referenceBody == star ? KCNames.Star(KCProxies.Bound.starName) : "the Sun"); return false; }
            // where it is when it has come far enough out, when that is, and how fast it still goes there (it takes years, and the stars move on)
            double UT = Planetarium.GetUniversalTime(), from = planned ? Math.Max(o.StartUT, UT) : UT, far = Math.Max(o.getRelativePositionAtUT(from).magnitude, o.referenceBody == star ? KCProxies.EdgeOf(KCProxies.Bound) : KCProxies.HomeEdge()), at = OutAt(o, far, from);
            if (double.IsNaN(at)) { why = "on its way out"; return false; }
            double t = KCTime.Years + (at - UT) / KCNav.YEAR; Vector3d O, l, sv; KCProxies.StarAt(o.referenceBody == star, t, out O, out l, out sv);
            s = new KCNav.State { O = O, l = l + KCCam.EqFromRelDir(o.getRelativePositionAtUT(at).xzy) / PCM, v = sv + KCCam.EqFromRelDir(o.getOrbitalVelocityAtUT(at).xzy) * toPc, t = t }; return true;
        }
        /// <summary>Where, when and how fast it will be out of its star's system on the orbit it has.</summary>
        public static bool WayOut(Vessel v, out KCNav.State s) { string why; return Escape(v, false, out s, out why); }
        /// <summary>When an open orbit has come out to a distance.</summary>
        static double OutAt(Orbit o, double r, double from)
        {
            if (o.eccentricity > 1) { double before = o.getObtAtUT(from); if (before < 0) from -= before; }      // (first round its lowest point)
            if (o.getRelativePositionAtUT(from).magnitude >= 0.999 * r) return from; double lo = from, step = Math.Max(1, r / Math.Max(1, o.getOrbitalVelocityAtUT(from).magnitude)), hi = from + step; int k = 0;
            while (!(o.getRelativePositionAtUT(hi).magnitude > r)) { lo = hi; step *= 2; hi += step; if (++k > 60) return double.NaN; }
            for (k = 0; k < 60; k++) { double m = 0.5 * (lo + hi); if (o.getRelativePositionAtUT(m).magnitude > r) hi = m; else lo = m; } return hi;
        }
        void Ahead()
        {
            if (passNew != null) { PassesAhead = passNew; passNew = null; foreach (KCNav.Pass p in PassesAhead) KCPlanets.Seen(p.key, KCPlanets.DataOf(p.key, PassName(p), p.absMag, p.teff, p.key >= 0 && p.key < KCCatalog.StarCount ? KCCatalog.Kind[p.key] : 1, false, p.star)); }
            if (job != null && job.done) { way = job.w; job = null; FindPasses(); }
            if (!KCTarget.Any && !on && !KCProxies.CruiseOn) { way = new Way_(); if (PassesAhead.Count > 0) PassesAhead = new List<KCNav.Pass>(); return; }
            if (job != null || (Time.unscaledTime < nextPath && !(on && way.path != null && (D > 1.5 * way.view || D < way.view / 1.5)))) return;
            nextPath = Time.unscaledTime + (KCTime.Rate != 0 || KCWarp.On ? 0.2f : 0.6f); Vessel v = FlightGlobals.ActiveVessel; if (v == null || !FlightGlobals.ready || KCWarp.On && !KCProxies.CruiseOn) return;
            var j = new Job(); KCNav.State s; string w; free = Escape(v, false, out s, out freeWhy); j.planned = Escape(v, true, out j.burnt, out w); if (!free) { PassesAhead = new List<KCNav.Pass>(); if (!j.planned) { way = new Way_(); return; } }
            double view = Math.Max(1e-6, on ? D : 1); if (KCTarget.Any) { Picker.Sel tg = KCTarget.S; j.target = (double t, out Vector3d O, out Vector3d l) => KCTarget.PlaceOf(tg, t, out O, out l); if (tg.kind == Picker.K.Dso) j.into = 0.4 * tg.R; } j.w.view = view;
            if (free) { j.w.from = s; j.T = Horizon(s, view); j.w.f = FieldOn(s, s.P + s.v * j.T); Stars(j.w.f, true); }
            if (j.planned) { j.pT = Horizon(j.burnt, view); j.pf = FieldOn(j.burnt, j.burnt.P + j.burnt.v * j.pT); Stars(j.pf, true); }
            job = j; ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    if (j.w.f != null) { j.w.path = KCNav.Predict(j.w.from, j.w.f, j.T, 420); j.w.ca = j.target != null && j.w.path.Count > 1 && KCNav.Closest(j.w.path, j.target, j.into > 0 ? 2.5 * j.into : 0.01, out j.w.caT, out j.w.caD, out j.w.caV, out j.w.caAt) && j.w.caT > j.w.from.t; j.w.stopT = j.w.caT; if (j.w.ca && j.into > j.w.caD) j.w.stopT = Entry(j.w.path, j.target, j.into, j.w.caT); }
                    if (j.planned) { j.w.plan = KCNav.Predict(j.burnt, j.pf, j.pT, 420); if (j.w.f == null) j.w.f = j.pf; }
                }
                catch (Exception e) { Debug.LogWarning("[KerbalCosmos.Map] path: " + e); }
                j.done = true;
            });
        }
        // when a path that leads into something first comes within r of it
        static double Entry(List<KCNav.State> p, KCNav.Mover what, double r, double before)
        {
            Vector3d O, l; Func<KCNav.State, double> D = s => { Vector3d a, b; what(s.t, out a, out b); return ((s.O - a) + (s.l - b)).magnitude; }; if (D(p[0]) <= r) return p[0].t;
            for (int i = 1; i < p.Count && p[i - 1].t < before; i++) for (int j = 0; j < 12; j++)           // (a fast one is through a galaxy between two places of the path)
            {
                double lo = j / 12.0, hi = (j + 1) / 12.0; if (D(KCNav.Between(p[i - 1], p[i], hi)) > r) continue; for (int k = 0; k < 40; k++) { double m = 0.5 * (lo + hi); if (D(KCNav.Between(p[i - 1], p[i], m)) > r) lo = m; else hi = m; }
                return Math.Min(before, p[i - 1].t + hi * (p[i].t - p[i - 1].t));
            }
            return before;
        }
        // what pulls on the way to its target, or else to where it is headed
        static KCNav.Field FieldOn(KCNav.State s, Vector3d to) { if (KCTarget.Any) { Vector3d O, l; KCTarget.Place(s.t, out O, out l); if (KCTarget.S.kind == Picker.K.Dso) to = O + l; } return KCNav.FieldAt(s.P, to); }
        // the stars whose pull counts on the way: the one it leaves, those it passes, its target
        static void Stars(KCNav.Field f, bool target)
        {
            if (KCProxies.CruiseOn) for (int i = 0; i < KCProxies.Pull.n; i++) f.Add(KCProxies.Pull.stars[i]); else if (KCProxies.Bound != null && KCCam.ProxyPrecise) f.Add(KCNav.Star.Of(KCProxies.BoundPath, KCProxies.Bound.massSol, KCProxies.Bound.key)); else f.Add(KCNav.Star.Of(KCTime.Path.Star(KCCatalog.SolIndex), 1, KCCatalog.SolIndex));
            for (int i = 0; i < PassesAhead.Count && f.n < 16; i++) KCProxies.AddStar(f, PassesAhead[i].star, PassesAhead[i].key); if (!KCTarget.Any || !KCTarget.S.IsStar) return;
            if (target) { KCProxies.AddStar(f, KCTarget.S.path, KCTarget.S.key); return; }
            var there = new KCNav.Field(); KCProxies.AddStar(there, KCTarget.S.path, KCTarget.S.key); for (int k = 0; k < there.n; k++) for (int i = 0; i < f.n; i++) if (f.stars[i].key == there.stars[k].key) f.stars[i--] = f.stars[--f.n];
        }
        // how long a way to show: a few screens of it, to the target and a little on, at most three times round the galaxy
        static double Horizon(KCNav.State s, double view)
        {
            KCTime.Gal g = KCNav.Puller(s.P); double own = Math.Max(1e-9, (s.v - KCNav.Local(g, s.P, s.t)).magnitude), abs = Math.Max(1e-9, s.v.magnitude), sp = view < 1000 ? own : Math.Max(own, abs), T = 6 * view / sp; bool dso = false;
            if (KCTarget.Any) { Vector3d O, l; KCTarget.Place(s.t, out O, out l); double d = ((O - s.O) + (l - s.l)).magnitude; T = Math.Max(T, 1.5 * d / own); dso = KCTarget.S.kind == Picker.K.Dso; }
            double turn = g.ok ? 2 * Math.PI / g.Omega * Math.Max(1, Math.Pow((s.P - g.CAt(s.t)).magnitude / g.R, 1.5)) : 1e12; return Math.Max(10, Math.Min(T, g.ok && !dso ? 3 * turn : 3e10));
        }
        void FindPasses()
        {
            if (passBusy || Time.unscaledTime < nextPass || way.path == null || way.path.Count < 2) return; nextPass = Time.unscaledTime + 2f; KCNav.State from = way.from; KCNav.Field f = way.f;
            // the next few hundred parsecs of it
            double own = Math.Max(1e-9, (from.v - KCNav.Local(f.g, from.P, from.t)).magnitude), T = Math.Min(way.path[way.path.Count - 1].t - from.t, 300 / own); if (way.ca) T = Math.Min(T, Math.Max(1, 1.02 * (way.caT - from.t))); if (!(T > 0)) return;
            List<KCNav.State> p2 = KCNav.Predict(from, f, T, 90); lanes.Prepare(p2); passBusy = true;
            ThreadPool.QueueUserWorkItem(_ => { try { passNew = KCNav.Passes(p2, 0.3, lanes); } catch (Exception e) { Debug.LogWarning("[KerbalCosmos.Map] stars on the way: " + e); } passBusy = false; });
        }
        static string PassName(KCNav.Pass p) { return p.name ?? (p.key >= 0 && p.key < KCCatalog.StarCount ? KCCatalog.Display(KCCatalog.StarName((int)p.key)) : "star"); }

        /// <summary>The universe clock slows down before the craft reaches something: a star it will come close to, or the closest
        /// approach to its target.</summary>
        public static double Slow(double rate)
        {
            KCMap m = I; if (m == null || rate <= 0 || !KCProxies.CruiseOn) return rate; double now = KCTime.Years, next = double.MaxValue; double soft = 0; bool stop = false, dso = KCTarget.Any && KCTarget.S.kind == Picker.K.Dso;
            // (at hundreds of thousands of years a second nobody wants to see one star out of thousands go by: only the target counts then. The clock
            // stumbled at every star it came near by chance, and the craft and its orbit shook on the map)
            bool all = rate < 3e5 * KCNav.YEAR; long goal = KCTarget.Any && KCTarget.S.IsStar ? KCTarget.S.key : -7;
            foreach (KCNav.Pass p in PassesAhead) if ((all || p.key == goal) && p.t > now && p.dist * PCM < 400 * AU && p.t < next) { next = p.t; soft = p.dist / Math.Max(1e-9, KCProxies.CruiseVel.magnitude) * KCNav.YEAR; }
            double tol = dso ? 1e4 * KCNav.YEAR : 86400 * 2;
            if (m.stopThere && KCTarget.Any)
            {
                bool ahead = m.way.ca && m.way.stopT > now; if (ahead && m.way.stopT < next) { next = m.way.stopT; stop = true; soft = 0; }
                if (!ahead && m.nearing) { next = now; stop = true; soft = 0; }                          // (worked out anew on the last stretch, the point lies just behind)
            }
            // close to a star it goes no faster than the eye can follow (and never past a system in one frame)
            double by = KCProxies.NearestStarPc; if ((all || KCProxies.NearestStarKey == goal) && by * PCM < 1500 * AU && by > 0) rate = Math.Min(rate, Math.Max(3600, by / Math.Max(1e-9, KCProxies.NearestStarSpeed) * KCNav.YEAR / 0.8));
            if (next == double.MaxValue) { m.nearing = false; return rate; } double left = (next - now) * KCNav.YEAR, most = Math.Max(left, soft) / 0.8;      // (a star it only passes: it goes by, at the pace of what is that near)
            m.nearing = stop && most < rate;
            if (stop && left < tol)
            {
                KCTime.Rate = 0; m.stopThere = m.nearing = false; Vector3d O, l; KCTarget.Place(now, out O, out l); double d = ((O - KCProxies.Craft.O) + (l - KCProxies.Craft.l)).magnitude;
                ScreenMessages.PostScreenMessage(dso && d < KCTarget.S.R ? "In " + KCTarget.Name + ". The universe clock has stopped: choose a star here as the next target" : "Closest approach to " + KCTarget.Name + ": " + KCCatalog.Dist(d * PCM) + ". The universe clock has stopped", 8f); return 0;
            }
            return Math.Min(rate, Math.Max(3600, most));
        }
        bool nearing;
        bool stopThere = true;

        // ================================================================ drawing
        class Overlay : MonoBehaviour { void OnPostRender() { if (I != null) try { I.Lines(); } catch (Exception e) { I.Oops("draw", e); } } }
        Camera over; Material mat; Transform mark;
        void Update()
        {
            bool draw = on || (KCCam.Active && (KCProxies.CruiseOn || KCTarget.Any));
            if (draw && over == null)
            {
                var go = new GameObject("KCMap lines"); over = go.AddComponent<Camera>(); over.clearFlags = CameraClearFlags.Nothing; over.cullingMask = 0; over.depth = 87; over.allowHDR = false; over.allowMSAA = false; over.useOcclusionCulling = false; go.AddComponent<Overlay>();
                mat = new Material(Shader.Find("Sprites/Default")); var t = new Texture2D(1, 32, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp }; for (int i = 0; i < 32; i++) { float x = Mathf.Abs((i + 0.5f) / 16f - 1f), a = Mathf.Clamp01((1 - x) * 2.2f); t.SetPixel(0, i, new Color(1, 1, 1, a)); } t.Apply(); mat.mainTexture = t;
            }
            if (over != null && over.enabled != draw) over.enabled = draw;
            try { if (todo != null) { Action t = todo; todo = null; t(); } if (planOpen && on && KCTarget.Any) PlanTick(); Clicks(); NavMark(); } catch (Exception e) { Oops("update", e); }
        }
        // KSP's own target marks on the navball: it only needs something to point at (its own target, if there is one, goes first)
        void NavMark()
        {
            FlightGlobals fg = FlightGlobals.fetch; Vessel v = FlightGlobals.ActiveVessel; if (fg == null || v == null) return; if (fg.VesselTarget != null) return;
            if (!KCTarget.Any || v.ReferenceTransform == null) { if (mark != null && fg.vesselTargetTransform == mark) fg.vesselTargetTransform = null; return; }
            Vector3d O, l, p, q; if (!Craft(out p, out q)) return; KCTarget.Sun(KCTime.Years, out O, out l); if (mark == null) mark = new GameObject("KCMap target").transform;
            mark.position = v.ReferenceTransform.position + (Vector3)KCCam.RelDirFromEq(((O - p) + (l - q)).normalized) * 1e9f; fg.vesselTargetTransform = mark;
        }

        // what the lines are seen from: the map's eye, or Free camera
        Camera viewCam; Vector3d vO, vl; Matrix4x4 vm; float fx_, fy_, W, Hh;
        bool Begin()
        {
            viewCam = on ? Cam : ScaledCamera.Instance != null ? ScaledCamera.Instance.cam : null; if (viewCam == null) return false; vO = StarField.Origin(); vl = StarField.CameraLocal(); vm = viewCam.worldToCameraMatrix; Hh = Screen.height; W = Screen.width;
            fy_ = 1 / Mathf.Tan(viewCam.fieldOfView * Mathf.Deg2Rad * 0.5f); fx_ = fy_ * Hh / W; return true;
        }
        /// <summary>A place (pc from the Sun) in camera axes, length 1.</summary>
        Vector3 Cs(Vector3d O, Vector3d l) { Vector3d d = (O - vO) + (l - vl); double m = d.magnitude; return m > 0 ? vm.MultiplyVector((Vector3)KCCam.RelDirFromEq(d / m)) : new Vector3(0, 0, -1); }
        Vector2 Px(Vector3 c) { return new Vector2((0.5f + 0.5f * fx_ * c.x / -c.z) * W, (0.5f + 0.5f * fy_ * c.y / -c.z) * Hh); }
        /// <summary>On screen, GUI pixels.</summary>
        bool At(Vector3d O, Vector3d l, out Vector2 p) { Vector3 c = Cs(O, l); p = Vector2.zero; if (c.z > -1e-3f) return false; p = Px(c); p.y = Hh - p.y; return p.x > -200 && p.x < W + 200 && p.y > -200 && p.y < Hh + 200; }

        // a point of a path as the map shows it now, seen from the galaxy: where it will be round its centre, or (near) turned back with the stars. lam: how
        // much of the near view shows (it gives way to the other from some hundred light-years on; with a star as target it stays until that is well in view)
        double lam; bool Near { get { return lam > 0.5; } } KCTime.Gal wayGal;
        void Lam()
        {
            double far = D, lo = 40; Vector3d O, l, a, b; bool here = Craft(out O, out l); if (!on) far = here ? ((O - vO) + (l - vl)).magnitude : 1; if (here && KCTarget.Any && KCTarget.S.IsStar) { KCTarget.Sun(KCTime.Years, out a, out b); lo = Math.Max(lo, Math.Min(2500, 4 * ((O - a) + (l - b)).magnitude)); }
            double x = Math.Log(Math.Max(1e-9, far) / lo) / Math.Log(4); lam = x <= 0 ? 1 : x >= 1 ? 0 : 1 - x * x * (3 - 2 * x); wayGal = way.f != null ? way.f.g : new KCTime.Gal(); if (!wayGal.ok) lam = 0;
        }
        void Show(Vector3d O, Vector3d l, double t, out Vector3d o, out Vector3d q) { Show(O, l, t, Near, out o, out q); }
        void Show(Vector3d O, Vector3d l, double t, bool near, out Vector3d o, out Vector3d q)
        {
            double now = KCTime.Years; KCTime.Gal g = wayGal; o = O; q = l + KCTime.Shift; if (g.sway != null) { Vector3d mv = g.Move(t); q += g.Move(now) - mv; l -= mv; } if (!near || !g.ok) return; Vector3d r = (O - g.C) + l; double f = r.magnitude / g.R, w = f <= 1 ? 1 : f >= 1.5 ? 0 : (1.5 - f) / 0.5; if (w <= 0) return;
            double a = -w * w * (3 - 2 * w) * g.Omega * (t - now), s = Math.Sin(0.5 * a); q += Vector3d.Cross(g.ez, r) * Math.Sin(a) - (r - g.ez * Vector3d.Dot(g.ez, r)) * (2 * s * s);
        }
        void Seg(Vector3 a, Vector3 b, float w, Color ca, Color cb)
        {
            const float N = -2e-3f; if (a.z > N && b.z > N) return;
            if (a.z > N) { float u = (N - b.z) / (a.z - b.z); a = b + (a - b) * u; } else if (b.z > N) { float u = (N - a.z) / (b.z - a.z); b = a + (b - a) * u; }
            Vector2 p = Px(a), q = Px(b), d = q - p; float L = d.magnitude; if (L < 0.01f || (p.x < -W && q.x < -W) || (p.x > 2 * W && q.x > 2 * W) || (p.y < -Hh && q.y < -Hh) || (p.y > 2 * Hh && q.y > 2 * Hh)) return;
            Vector2 n = new Vector2(-d.y, d.x) * (w / L); GL.Color(ca); GL.TexCoord2(0, 0); GL.Vertex3(p.x + n.x, p.y + n.y, 0); GL.TexCoord2(0, 1); GL.Vertex3(p.x - n.x, p.y - n.y, 0); GL.Color(cb); GL.TexCoord2(0, 1); GL.Vertex3(q.x - n.x, q.y - n.y, 0); GL.TexCoord2(0, 0); GL.Vertex3(q.x + n.x, q.y + n.y, 0);
        }
        void Way(List<KCNav.State> s, Color c, float w, float dash)
        {
            if (lam > 0.02) Way(s, new Color(c.r, c.g, c.b, c.a * (float)lam), w, dash, true); if (lam < 0.98) Way(s, new Color(c.r, c.g, c.b, c.a * (1 - (float)lam)), w, dash, false);
        }
        void Way(List<KCNav.State> s, Color c, float w, float dash, bool near)
        {
            if (s == null || s.Count < 2) return; double now = KCTime.Years; Vector3 a = Vector3.zero; bool have = false; int n = s.Count; float run = 0;
            for (int i = 0; i < n; i++)
            {
                KCNav.State q = s[i]; if (q.t < now) { if (i + 1 >= n || s[i + 1].t <= now) continue; q = KCNav.Between(s[i], s[i + 1], (now - q.t) / (s[i + 1].t - q.t)); }
                Vector3d O, l; Show(q.O, q.l, q.t, near, out O, out l); Vector3 b = Cs(O, l); float k = 1 - 0.75f * i / n;
                if (have) { Dash(a, b, w, new Color(c.r, c.g, c.b, c.a * k), dash, ref run); if (dash <= 0 && a.z < -1e-3f && b.z < -1e-3f) run += Mathf.Min(W, (Px(b) - Px(a)).magnitude); if (run > (near ? 2 : 5) * W) return; } a = b; have = true;      // (round and round a galaxy: not a hundred lines across each other)
            }
        }
        // a piece of a line; dash: length of its dashes, px (0: whole)
        void Dash(Vector3 a, Vector3 b, float w, Color c, float dash, ref float run)
        {
            if (dash <= 0 || a.z > -1e-3f || b.z > -1e-3f) { Seg(a, b, w, c, c); return; } float L = (Px(b) - Px(a)).magnitude; int n = Mathf.Clamp(Mathf.CeilToInt(L / (dash * 0.5f)), 1, 200);
            for (int k = 0; k < n; k++) { if (((int)(run / dash) & 1) == 0) { Vector3 p = Vector3.Lerp(a, b, (float)k / n), q = Vector3.Lerp(a, b, (float)(k + 1) / n); Seg(p, q, w, c, c); } run += L / n; }
        }
        void Ring(Vector3d O, Vector3d l, Vector3d ex, Vector3d ey, double r, Color c, float w)
        {
            const int N = 128; Vector3 a = Cs(O, l + ex * r); for (int i = 1; i <= N; i++) { double u = 2 * Math.PI * i / N; Vector3 b = Cs(O, l + ex * (r * Math.Cos(u)) + ey * (r * Math.Sin(u))); Seg(a, b, w, c, c); a = b; }
        }
        void Circle(Vector2 p, float r, float w, Color c)
        {
            int N = Mathf.Clamp((int)(r * 1.5f), 16, 64); Vector2 a = p + new Vector2(r, 0); GL.Color(c); for (int i = 1; i <= N; i++) { float u = 2 * Mathf.PI * i / N; Vector2 b = p + new Vector2(Mathf.Cos(u), Mathf.Sin(u)) * r, d = (b - a).normalized, n = new Vector2(-d.y, d.x) * w; GL.TexCoord2(0, 0); GL.Vertex3(a.x + n.x, a.y + n.y, 0); GL.TexCoord2(0, 1); GL.Vertex3(a.x - n.x, a.y - n.y, 0); GL.Vertex3(b.x - n.x, b.y - n.y, 0); GL.TexCoord2(0, 0); GL.Vertex3(b.x + n.x, b.y + n.y, 0); a = b; }
        }
        static readonly Color WAY = new Color(0.35f, 0.85f, 1f, 0.95f), PLAN = new Color(1f, 0.75f, 0.3f, 0.95f), TARGET = new Color(1f, 0.45f, 0.9f, 1f), GRID = new Color(0.4f, 0.6f, 0.9f, 0.16f), PASS = new Color(0.6f, 1f, 0.7f, 0.9f), FLEET = new Color(0.55f, 1f, 0.6f, 0.9f);
        void Lines()
        {
            if (!Begin()) return; Lam(); GL.PushMatrix(); mat.SetPass(0); GL.LoadPixelMatrix(0, W, 0, Hh); GL.Begin(GL.QUADS);
            try
            {
                Vector3d O, l; Vector2 p; bool here = Craft(out O, out l); double now = KCTime.Years; KCTime.Gal g = KCTime.Home; int k; if (here) g = KCTime.HostAt(O + l - KCTime.Shift, out k);
                if (Deep && g.ok && D > 3)                                                       // rings in the plane of the galaxy, around the craft and around its centre
                {
                    KCTime.Motion m = KCTime.At(g, now); Vector3d ex = m.Turn(g.ex), ey = m.Turn(g.ey); double st = Nice(D * 0.35); if (here) for (int i = 1; i <= 3; i++) Ring(O, l, ex, ey, st * i, GRID, 1.1f);
                    if (D > 800) { Vector3d c = g.CAt(now) + KCTime.Shift, cO = KCTime.Grid(c); for (double r = 5000; r <= 1.05 * g.R; r += 5000) Ring(cO, c - cO, ex, ey, r, new Color(GRID.r, GRID.g, GRID.b, 0.1f), 1f); }
                }
                if (Deep && D < 0.5) Orbits();
                Way(way.plan, PLAN, 1.7f, 9); Way(way.path, WAY, 1.9f, 0);
                Rounds(); if (Deep && !Near) { Apse(way.path, round, true, WAY); Apse(way.path, round, false, WAY); Apse(way.plan, after, true, PLAN); Apse(way.plan, after, false, PLAN); }
                if (KCTarget.Any)
                {
                    Vector3d tO, tl; KCTarget.Sun(now, out tO, out tl); if (At(tO, tl, out p)) Circle(new Vector2(p.x, Hh - p.y), 11, 1.4f, TARGET); if (here && Deep) { float run = 0; Dash(Cs(O, l), Cs(tO, tl), 0.9f, new Color(TARGET.r, TARGET.g, TARGET.b, 0.3f), 5, ref run); }
                    if (way.ca) { Vector3d a, b, c, d, e, f; Show(way.caAt.O, way.caAt.l, way.caT, out a, out b); KCTarget.Place(way.caT, out e, out f); Show(e, f, way.caT, out c, out d); Vector3 u = Cs(a, b), w = Cs(c, d); Color q = new Color(TARGET.r, TARGET.g, TARGET.b, 0.6f); Seg(u, w, 1.2f, q, q); if (u.z < -1e-3f) Circle(Px(u), 5, 1.5f, WAY); if (w.z < -1e-3f) Circle(Px(w), 5, 1.5f, TARGET); }
                }
                if (on) for (int i = 0; i < PassesAhead.Count && i < 12; i++) { KCNav.Pass s = PassesAhead[i]; if (s.t < now) continue; Vector3d a, b, c, d; KCNav.Cosmic(s.star, s.t, out a, out b); Show(a, b, s.t, out c, out d); Vector3 u = Cs(c, d); if (u.z < -1e-3f) Circle(Px(u), 4, 1.2f, PASS); }
                if (Deep) foreach (var s in fleet) if (At(s.O, s.l, out p)) { p.y = Hh - p.y; GL.Color(FLEET); Tri(p, 3.5f); }
                if (here && Deep && At(O, l, out p)) { p.y = Hh - p.y; Circle(p, 7, 1.6f, Color.white); GL.Color(Color.white); Tri(p, 4.5f); }
                Picker.Sel sel = Picker.Selected; if (sel.kind != Picker.K.None && Deep && !(KCTarget.Any && KCTarget.S.Same(sel))) { Vector3d sO, sl; if (Picker.PlaceAt(sel, now, out sO, out sl) && At(sO, sl, out p)) Circle(new Vector2(p.x, Hh - p.y), 9, 1.2f, new Color(0.6f, 0.9f, 1f, 0.9f)); }
            }
            finally { GL.End(); GL.PopMatrix(); }
        }
        // ---- the way round the galaxy in numbers: highest and lowest point, worked out anew every frame (a burn shows at once), before and after a planned burn
        KCNav.Round round, after; int roundAt = -1;
        void Rounds()
        {
            if (roundAt == Time.frameCount) return; roundAt = Time.frameCount; round = after = new KCNav.Round(); Vessel v = FlightGlobals.ActiveVessel; if (v == null || !KCProxies.CruiseOn || v != KCProxies.Lead) return;
            KCTime.Gal g = KCProxies.Pull.g; round = KCNav.RoundOf(KCProxies.Craft, g); KCNav.State s; string w; if (Escape(v, true, out s, out w)) after = KCNav.RoundOf(s, g);
        }
        bool ApseAt(List<KCNav.State> p, KCNav.Round r, bool high, out Vector3d O, out Vector3d l)
        {
            O = l = Vector3d.zero; if (!r.ok || p == null || p.Count < 2 || (high && double.IsInfinity(r.ap)) || r.ap - r.pe < 1e-3 * r.ap) return false; double t = KCTime.Years + (high ? r.tAp : r.tPe); if (!(t <= p[p.Count - 1].t && t >= p[0].t)) return false;
            int lo = 0, hi = p.Count - 1; while (hi - lo > 1) { int m = (lo + hi) / 2; if (p[m].t <= t) lo = m; else hi = m; } KCNav.State s = KCNav.Between(p[lo], p[hi], (t - p[lo].t) / (p[hi].t - p[lo].t)); Show(s.O, s.l, s.t, false, out O, out l); return true;
        }
        void Apse(List<KCNav.State> p, KCNav.Round r, bool high, Color c) { Vector3d O, l; Vector2 q; if (ApseAt(p, r, high, out O, out l) && At(O, l, out q)) { q.y = Hh - q.y; Circle(q, 4.5f, 1.5f, c); GL.Color(c); Tri(q, 2.5f); } }
        void ApseLabel(List<KCNav.State> p, KCNav.Round r, bool high, Color c) { Vector3d O, l; if (ApseAt(p, r, high, out O, out l)) Label(O, l, (high ? "Ap " : "Pe ") + LyFine(high ? r.ap : r.pe) + " · in " + Yrs(high ? r.tAp : r.tPe), c, high ? -8 : 4); }
        static string The(KCTime.Gal g) { return (g.home ? "the " : "") + KCProxies.HostName(g); }
        /// <summary>Light-years fine enough to see a burn work.</summary>
        public static string LyFine(double pc) { double y = pc / LY_PC; return double.IsInfinity(y) ? "never" : y < 1e6 ? y.ToString("#,0.0", CI) + " ly" : (y / 1e6).ToString("#,0.0000", CI) + " million ly"; }
        /// <summary>The way round the galaxy in short (the clock's panel).</summary>
        public static string RoundText { get { if (I == null) return ""; I.Rounds(); KCNav.Round r = I.round; if (!r.ok) return ""; return double.IsInfinity(r.ap) ? r.tPe > 0 ? "Passing " + The(KCProxies.Pull.g) + ", lowest " + LyFine(r.pe) + " in " + Yrs(r.tPe) : "On its way out of " + The(KCProxies.Pull.g) + ", " + LyFine(r.at) + " from its centre" : "Ap " + LyFine(r.ap) + "   Pe " + LyFine(r.pe) + (I.after.ok ? "   after the burn " + LyFine(I.after.ap) + " / " + LyFine(I.after.pe) : ""); } }
        // the planets' orbits, small, where KSP's own map has just ended
        void Orbits()
        {
            if (KCProxies.CruiseOn || Planetarium.fetch == null) return; bool bound = KCCam.ProxyPrecise && KCProxies.Bound != null; CelestialBody root = bound ? KCProxies.Star : Planetarium.fetch.Sun; Vector3d O = bound ? KCCam.ProxyOriginPc : Vector3d.zero, l = bound ? KCCam.ProxyLocalPc : Vector3d.zero;
            foreach (CelestialBody b in root.orbitingBodies)
            {
                if (b == null || b.orbit == null || b.orbitDriver == null || b == KCProxies.Star || b == KCProxies.Galaxy || (bound && !KCCam.ProxyBodies.Contains(b)) || b.orbit.semiMajorAxis > 1e16) continue; float px = (float)(b.orbit.semiMajorAxis / PCM / Math.Max(1e-12, D)) * fy_ * Hh * 0.5f, a = Mathf.Clamp01((px - 5) / 20); if (a <= 0) continue;
                Color c = b.orbitDriver.orbitColor; if (c.maxColorComponent < 0.1f) c = Color.gray; c.a = 0.55f * a; const int N = 90; Vector3 p = Vector3.zero; for (int i = 0; i <= N; i++) { Vector3 q = Cs(O, l + KCCam.EqFromRelDir(b.orbit.getRelativePositionFromTrueAnomaly(2 * Math.PI * i / N).xzy) / PCM); if (i > 0) Seg(p, q, 1.1f, c, c); p = q; }
            }
        }
        static void Tri(Vector2 p, float r) { GL.TexCoord2(0, 0.5f); GL.Vertex3(p.x, p.y + r * 1.3f, 0); GL.Vertex3(p.x - r, p.y - r * 0.8f, 0); GL.Vertex3(p.x + r, p.y - r * 0.8f, 0); GL.Vertex3(p.x, p.y + r * 1.3f, 0); }
        static double Nice(double x) { double e = Math.Pow(10, Math.Floor(Math.Log10(x))), m = x / e; return (m < 1.5 ? 1 : m < 3.5 ? 2 : m < 7.5 ? 5 : 10) * e; }

        // ================================================================ mouse
        Picker.Sel hover; float nextHover, lastClick; Vector2 downAt; bool down;
        void Clicks()
        {
            if (!Deep || Picker.Instance == null) { hover = new Picker.Sel(); down = false; return; } bool ui = OverUI;
            if (Time.unscaledTime > nextHover) { nextHover = Time.unscaledTime + 0.1f; hover = ui ? new Picker.Sel() : Picker.Instance.PickMap(Cam, false); }
            if (Input.GetMouseButtonDown(0)) { down = !ui; downAt = Input.mousePosition; }
            if (!Input.GetMouseButtonUp(0) || !down) return; down = false; if (((Vector2)Input.mousePosition - downAt).magnitude > 5) return;
            Picker.Sel s = Picker.Instance.PickMap(Cam, true); if (s.kind == Picker.K.None) return;
            if (Time.unscaledTime - lastClick < 0.4f && s.Same(Picker.Selected)) Focus(s); else Picker.SelectThis(s); lastClick = Time.unscaledTime;
        }

        // ================================================================ labels
        class Other { public string name; public Vector3d O, l; } readonly List<Other> fleet = new List<Other>(); float nextFleet;
        void Others()
        {
            if (Time.unscaledTime < nextFleet) return; nextFleet = Time.unscaledTime + (KCTime.Rate != 0 ? 0.1f : 1f); fleet.Clear(); Vector3d hO, hl; bool here = Craft(out hO, out hl);
            foreach (KCProxies.FleetSys s in KCProxies.Fleet())
            {
                if (s.between) { foreach (KCProxies.FleetCraft c in s.craft) if (c.drift != null) { KCNav.State d = KCProxies.DriftNow(c.drift); fleet.Add(new Other { name = c.name, O = d.O, l = d.l + KCTime.Shift }); } continue; }
                if (s.craft.Count == 0) continue; var o = new Other { name = s.craft.Count == 1 ? s.craft[0].name : s.name + " (" + s.craft.Count + " craft)" }; s.Star(out o.O, out o.l); if (here && ((o.O - hO) + (o.l - hl)).magnitude < 0.01) continue; fleet.Add(o);
            }
        }
        GUIStyle lab, small, head, box, btn, mid; Texture2D bg;
        void Styles()
        {
            if (lab != null) return; bg = new Texture2D(1, 1); bg.SetPixel(0, 0, new Color(0.02f, 0.04f, 0.08f, 0.8f)); bg.Apply();
            lab = new GUIStyle(GUI.skin.label) { fontSize = 13, wordWrap = false }; lab.normal.textColor = new Color(0.85f, 0.95f, 1f); small = new GUIStyle(lab) { fontSize = 12, wordWrap = true }; small.normal.textColor = new Color(0.8f, 0.87f, 0.95f);
            head = new GUIStyle(lab) { fontSize = 15, fontStyle = FontStyle.Bold, wordWrap = true }; head.normal.textColor = new Color(1f, 0.92f, 0.65f); box = new GUIStyle(GUI.skin.box) { padding = new RectOffset(9, 9, 7, 8) }; box.normal.background = bg; btn = new GUIStyle(GUI.skin.button) { fontSize = 12 };
        }
        static string Lys(double pc) { return KCCatalog.Dist(pc * PCM); }
        public static string Yrs(double y) { double a = Math.Abs(y); return a < 2 ? (a * 365.25).ToString("0.#", CI) + " days" : a < 1e4 ? a.ToString("#,0", CI) + " years" : a < 1e6 ? (a / 1e3).ToString("#,0.#", CI) + " thousand years" : a < 1e9 ? (a / 1e6).ToString("#,0.##", CI) + " million years" : (a / 1e9).ToString("#,0.##", CI) + " billion years"; }
        // a planet stands before it (the craft's own view)
        static bool Covered(Vector3d O, Vector3d l)
        {
            Vector3d eye = KCCam.StockViewWorld(), d = KCCam.RelDirFromEq((O - StarField.Origin()) + (l - StarField.CameraLocal())).normalized;
            foreach (CelestialBody b in FlightGlobals.Bodies) { if (b == null || b == KCProxies.Star || (KCCam.ProxyPrecise && !KCCam.IsProxy(b))) continue; Vector3d r = b.position - eye; double t = Vector3d.Dot(r, d); if (t > 0 && (r - d * t).magnitude < b.Radius) return true; } return false;
        }
        void Label(Vector3d O, Vector3d l, string t, Color c, float dy)
        {
            // below one another where they would lie on each other; left out where that leads too far away, or on a window
            Vector2 p; if (!At(O, l, out p)) return; float k = KCGui.K, wide = lab.CalcSize(Text(t)).x + 4; p /= k; if (p.x < 0 || p.y < 0 || p.x > KCGui.W || p.y > KCGui.H) return; float away = 11 * Mathf.Max(1, 1 / k); var r = new Rect(p.x + away, p.y - 10 + dy, wide, 20); if (r.xMax > KCGui.W) r.x = p.x - away - wide; float y0 = r.y;
            for (int n = 0; n < 12; n++) { bool hit = false; for (int i = 0; i < taken.Count; i++) { Rect q = taken[i]; if (q.x < r.xMax && r.x < q.xMax && q.y < r.y + 15 && r.y < q.y + 15) { r.y = q.y + 15.5f; hit = true; } } if (!hit) break; } if (r.y - y0 > 80 || KCGui.Hits(r)) return; taken.Add(r);
            Color was = GUI.color; GUI.color = new Color(0, 0, 0, 0.7f); GUI.Label(new Rect(r.x + 1, r.y + 1, r.width, r.height), t, lab); GUI.color = c; GUI.Label(r, t, lab); GUI.color = was;
        }
        readonly List<Rect> taken = new List<Rect>(); static readonly GUIContent one = new GUIContent(); static GUIContent Text(string t) { one.text = t; return one; }
        void OnGUI()
        {
            if (uiHidden || FlightGlobals.ActiveVessel == null) return; Styles(); KCGui.Begin(); if (Event.current.type == EventType.Repaint) { try { Labels(); } catch (Exception e) { Oops("labels", e); } }
            if (on && !KCCam.Active) { if (Event.current.type == EventType.Layout && !Input.GetMouseButton(0)) win.height = 10; win = GUILayout.Window(0x5E0F6, win, Win, GUIContent.none, box); win.x = Mathf.Clamp(win.x, 60 - win.width, KCGui.W - 60); win.y = Mathf.Clamp(win.y, 0, KCGui.H - 60); KCGui.AddK(win); }
        }
        // in the craft's own view: only when the way there is worth a mark (not from the launch pad in daylight)
        static bool SkyMark() { Vessel v = FlightGlobals.ActiveVessel; return !MapView.MapIsEnabled && !KCCam.Active && v != null && !v.LandedOrSplashed && CameraManager.Instance != null && CameraManager.Instance.currentCameraMode == CameraManager.CameraMode.Flight; }
        void Labels()
        {
            if (!Begin()) return; Lam(); taken.Clear(); double now = KCTime.Years; Vector3d O, l, cO, cl; bool here = Craft(out cO, out cl), se = KCCam.Active && !MapView.MapIsEnabled;
            if (Deep)
            {
                ScaleBar(); Others(); if (here) Label(cO, cl, FlightGlobals.ActiveVessel.GetDisplayName(), Color.white, 0); foreach (Other s in fleet) Label(s.O, s.l, s.name, FLEET, 0);
            }
            if (KCTarget.Any && (on || se || SkyMark())) { KCTarget.Sun(now, out O, out l); if (on || se || !Covered(O, l)) Label(O, l, (on || se ? "" : "◇ ") + KCTarget.Name + (here ? "  " + Lys(((O - cO) + (l - cl)).magnitude) : ""), TARGET, 0); }
            if (!Deep) return; Rounds(); if (!Near) { ApseLabel(way.path, round, true, WAY); ApseLabel(way.path, round, false, WAY); ApseLabel(way.plan, after, true, PLAN); ApseLabel(way.plan, after, false, PLAN); }
            for (int i = 0; D < 200 && i < PassesAhead.Count && i < 8; i++) { KCNav.Pass p = PassesAhead[i]; if (p.t < now || (way.ca && KCTarget.Any && KCTarget.S.IsStar && p.key == KCTarget.S.key)) continue; Vector3d a, b, c, d; KCNav.Cosmic(p.star, p.t, out a, out b); Show(a, b, p.t, out c, out d); Label(c, d, PassName(p) + " · " + Lys(p.dist) + " · in " + Yrs(p.t - now), PASS, 0); }
            if (way.ca && !Astray(((KCTargetNow(now) - (cO + cl))).magnitude)) { Vector3d a, b; Show(way.caAt.O, way.caAt.l, way.caT, out a, out b); Label(a, b, "closest: " + Lys(way.caD) + " in " + Yrs(way.caT - now), WAY, 14); }
            if (hover.kind != Picker.K.None) { Vector3 m = Input.mousePosition; string t = Picker.NameOf(hover) + "  (" + Picker.KindOf(hover) + ")"; var r = new Rect(m.x / KCGui.K + 16, KCGui.H - m.y / KCGui.K + 8, lab.CalcSize(Text(t)).x + 4, 22); for (int n = 0; n < 8; n++) { bool hit = false; foreach (Rect q in taken) if (q.Overlaps(r)) { r.y = q.yMax + 0.5f; hit = true; } if (!hit) break; } GUI.Label(r, t, lab); }
        }
        void ScaleBar()
        {
            double w = 2 * D / fy_ * W / Hh * 0.22, n; string t; double ly = w / LY_PC; if (ly < 0.05) { double a = Nice(w * PCM / AU); n = a * AU / PCM; t = a.ToString("#,0", CI) + " AU"; } else { double k = Nice(ly); n = k * LY_PC; t = k < 1e3 ? k.ToString("0.##", CI) + " light-years" : k < 1e6 ? (k / 1e3).ToString("0.##", CI) + " thousand light-years" : k < 1e9 ? (k / 1e6).ToString("0.##", CI) + " million light-years" : (k / 1e9).ToString("0.##", CI) + " billion light-years"; }
            float px = (float)(n / (2 * D / fy_ * W / Hh) * KCGui.W); var r = new Rect(KCGui.W * 0.5f - px * 0.5f, 60, px, 2); taken.Add(new Rect(r.center.x - 90, r.y - 24, 180, 26)); GUI.DrawTexture(r, Texture2D.whiteTexture); GUI.DrawTexture(new Rect(r.x, r.y - 4, 2, 10), Texture2D.whiteTexture); GUI.DrawTexture(new Rect(r.xMax - 2, r.y - 4, 2, 10), Texture2D.whiteTexture);
            if (mid == null) mid = new GUIStyle(lab) { alignment = TextAnchor.UpperCenter }; GUI.Label(new Rect(r.center.x - 200, r.y - 24, 400, 20), t, mid);
        }

        // ================================================================ the panel
        static Rect win = new Rect(8, 58, 352, 100);
        Action todo;                                                                                      // what a click asks for: done before the next frame's windows are laid out
        void Win(int id)
        {
            double now = KCTime.Years; Vessel v = FlightGlobals.ActiveVessel; Vector3d cO, cl; bool here = Craft(out cO, out cl); KCNav.State me = here ? KCProxies.StateOf(v) : new KCNav.State(); int gi; KCTime.Gal g = KCTime.HostAt(me.P, out gi);
            GUILayout.BeginHorizontal(); GUILayout.Label(deep ? "Galaxy map" : "Zoom out to", deep ? head : lab, GUILayout.ExpandWidth(true)); if (deep && !KCProxies.CruiseOn && GUILayout.Button("Planets", btn)) todo = Planets;
            if (GUILayout.Button("Stars", btn)) todo = () => Focus(new Picker.Sel(), 20); GUI.enabled = g.ok && gi >= 0; if (GUILayout.Button("Galaxy", btn)) todo = () => Focus(Picker.GalaxySel(gi), 3 * Math.Max(1, g.R)); GUI.enabled = true; if (GUILayout.Button("Universe", btn)) todo = () => Focus(new Picker.Sel(), 4e7); GUILayout.EndHorizontal();
            if (deep) Selection(cO, cl, now); if (KCProxies.CruiseOn && v == KCProxies.Lead) OrbitPanel(v, now); if (KCTarget.Any) Target(v, me, now); GUI.DragWindow();
        }
        void Selection(Vector3d cO, Vector3d cl, double now)
        {
            Picker.Sel sel = Picker.Selected; GUILayout.BeginHorizontal(); GUILayout.Label("Look at", lab, GUILayout.ExpandWidth(true)); if (GUILayout.Button("Craft", btn, GUILayout.Width(70))) todo = () => Focus(new Picker.Sel()); GUI.enabled = sel.kind != Picker.K.None; if (GUILayout.Button("Selection", btn, GUILayout.Width(80))) todo = () => Focus(sel); GUI.enabled = true; GUILayout.EndHorizontal();
            if (sel.kind == Picker.K.None) { GUILayout.Label("Click a star, nebula or galaxy to select it. Double click to look at it from here.", small); return; }
            Vector3d O, l; GUILayout.Label(Picker.NameOf(sel), head); string t = Picker.KindOf(sel); if (Picker.PlaceAt(sel, now, out O, out l)) t += " · " + Lys(((O - cO) + (l - cl)).magnitude) + " away"; GUILayout.Label(t, small);
            bool can = sel.IsStar || sel.kind == Picker.K.Dso || (sel.kind == Picker.K.Body && sel.body == Planetarium.fetch.Sun); if (can && !(KCTarget.Any && KCTarget.S.Same(sel)) && GUILayout.Button("Set as target", btn)) todo = () => { KCTarget.Set(sel); nextPath = 0; planOpen = false; stopThere = true; };
        }
        // ---- the orbit round the galaxy, and a burn made by hand: its directions are those of the way round the galaxy (KSP's own node counts from the
        // stars around, which go round too)
        bool handOpen; Vector3d hand; double handStep = 10; static readonly string[] Ways = { "Prograde", "Normal", "Radial" };
        static void Axes3(out Vector3d p, out Vector3d n, out Vector3d r)
        {
            KCNav.State s = KCProxies.Craft; KCTime.Gal g = KCProxies.Pull.g; Vector3d v = g.ok ? s.v - g.Go(s.t) : s.v, at = g.ok ? s.P - g.CAt(s.t) : new Vector3d(0, 0, 1); if (v.sqrMagnitude == 0) v = Vector3d.Cross(at, new Vector3d(0.1, 0.2, 1)); p = v.normalized; n = Vector3d.Cross(at, v); if (n.sqrMagnitude < 1e-20 * at.sqrMagnitude * v.sqrMagnitude) n = Vector3d.Cross(p, Math.Abs(p.z) < 0.9 ? new Vector3d(0, 0, 1) : new Vector3d(1, 0, 0)); n = n.normalized; r = Vector3d.Cross(p, n);
        }
        void OrbitPanel(Vessel v, double now)
        {
            Rounds(); KCTime.Gal g = KCProxies.Pull.g; GUILayout.Space(4); GUILayout.Label(g.ok ? "Orbit round " + The(g) : "Between the galaxies", head);
            if (round.ok) GUILayout.Label(double.IsInfinity(round.ap) ? round.tPe > 0 ? "It falls past this galaxy: lowest point " + LyFine(round.pe) + " in " + Yrs(round.tPe) + ". Slow down there to stay." : "It leaves this galaxy, " + LyFine(round.at) + " from its centre at " + KCProxies.Speed(round.speed) + "." : "Highest " + LyFine(round.ap) + " in " + Yrs(round.tAp) + ", lowest " + LyFine(round.pe) + " in " + Yrs(round.tPe) + ". Once round in " + Yrs(round.period) + ", tilted " + round.incl.ToString("0.0", CI) + "° to the disc, " + KCProxies.Speed(round.speed) + ".", small);
            if (after.ok) GUILayout.Label(double.IsInfinity(after.ap) ? "After the planned burn: out of the galaxy, never to come back." : "After the planned burn: highest " + LyFine(after.ap) + ", lowest " + LyFine(after.pe) + ".", small);
            GUILayout.BeginHorizontal(); if (GUILayout.Button(handOpen ? "Close" : "Burn by hand", btn)) todo = () => { handOpen = !handOpen; hand = Vector3d.zero; }; if (GUILayout.Button("Point prograde", btn)) todo = () => { Vector3d p, n, r; Axes3(out p, out n, out r); PointAt(v, KCCam.RelDirFromEq(p)); }; if (GUILayout.Button("Retrograde", btn)) todo = () => { Vector3d p, n, r; Axes3(out p, out n, out r); PointAt(v, -KCCam.RelDirFromEq(p)); }; GUILayout.EndHorizontal(); if (!handOpen) return;
            for (int i = 0; i < 3; i++)
            {
                int k = i; double at = i == 0 ? hand.x : i == 1 ? hand.y : hand.z; GUILayout.BeginHorizontal(); GUILayout.Label(Ways[i], lab, GUILayout.Width(70)); if (GUILayout.Button("-", btn, GUILayout.Width(34))) todo = () => Hand(v, k, -handStep); GUILayout.Label(at.ToString("#,0.#", CI) + " m/s", lab, GUILayout.ExpandWidth(true)); if (GUILayout.Button("+", btn, GUILayout.Width(34))) todo = () => Hand(v, k, handStep); GUILayout.EndHorizontal();
            }
            GUILayout.BeginHorizontal(); GUILayout.Label("Step", lab, GUILayout.Width(40)); foreach (double q in new[] { 1.0, 10, 100, 1000, 10000 }) if (GUILayout.Toggle(handStep == q, q.ToString("#,0", CI), btn) && handStep != q) handStep = q; if (GUILayout.Button("None", btn)) todo = () => { hand = Vector3d.zero; Hand(v, 0, 0); }; GUILayout.EndHorizontal();
        }
        void Hand(Vessel v, int k, double by)
        {
            if (k == 0) hand.x += by; else if (k == 1) hand.y += by; else hand.z += by; if (v == null || v.patchedConicSolver == null) { ScreenMessages.PostScreenMessage("This craft cannot plan maneuvers (upgrade the tracking station)", 5f); return; } nextPath = 0; roundAt = -1;
            while (v.patchedConicSolver.maneuverNodes.Count > 0) v.patchedConicSolver.maneuverNodes[0].RemoveSelf(); if (hand.sqrMagnitude == 0) return; Vector3d p, n, r; Axes3(out p, out n, out r); Node(v, Planetarium.GetUniversalTime() + 60, KCCam.RelDirFromEq(p * hand.x + n * hand.y + r * hand.z));
        }
        // the way ahead does not come much nearer to the target than the craft is now
        bool Astray(double dist) { return way.caD > 0.7 * dist && way.caD > (KCTarget.S.kind == Picker.K.Dso ? 2 * KCTarget.S.R : 0.02); }
        static Vector3d KCTargetNow(double t) { Vector3d O, l; if (!KCTarget.Any) return Vector3d.zero; KCTarget.Sun(t, out O, out l); return O + l; }
        void Target(Vessel v, KCNav.State me, double now)
        {
            GUILayout.Space(4); GUILayout.BeginHorizontal(); GUILayout.Label("Target: " + KCTarget.Name, head, GUILayout.ExpandWidth(true)); if (GUILayout.Button("Clear", btn, GUILayout.Width(50))) todo = () => { KCTarget.Clear(); nextPath = 0; }; GUILayout.EndHorizontal();
            if (!KCProxies.CruiseOn && KCTarget.S.IsStar && KCTarget.S.key == (KCProxies.Bound != null && KCCam.ProxyPrecise ? KCProxies.Bound.key : KCCatalog.SolIndex)) { GUILayout.Label("The craft is in its system. KSP's own map shows the planets.", small); return; }
            Vector3d O, l, o1, l1; KCTarget.Place(now, out O, out l); KCTarget.Place(now + 10, out o1, out l1); Vector3d d = (O - me.O) + (l - me.l), tv = ((o1 - O) + (l1 - l)) / 10; double dist = d.magnitude, close = dist > 0 ? -Vector3d.Dot(tv - me.v, d / dist) : 0;
            GUILayout.Label(Lys(dist) + " away, " + (close >= 0 ? "coming closer at " : "falling behind at ") + KCProxies.Speed(Math.Abs(close)), small);
            if (free && way.ca && Astray(dist)) GUILayout.Label("This course does not lead there. Plan a burn, or use a warp ring.", small);
            else if (free && way.ca) GUILayout.Label("On this course: " + Lys(way.caD) + " from it in " + Yrs(way.caT - now) + ", passing at " + KCProxies.Speed(way.caV) + ".", small);
            else if (!free) GUILayout.Label("The craft is " + freeWhy + ". It has to leave its star to get there.", small);
            if (KCProxies.CruiseOn && way.ca) stopThere = GUILayout.Toggle(stopThere, KCTarget.S.kind == Picker.K.Dso ? " Stop the universe clock when it is there" : " Stop the universe clock at the closest approach");
            GUILayout.BeginHorizontal(); if (GUILayout.Button(planOpen ? "Close the planner" : "Plan a burn", btn)) todo = () => { planOpen = !planOpen; planned = null; double q = free && way.ca && way.caD < 0.2 * dist ? way.caT - now : dist / ((dist > 1e5 ? 300 : 30) * KCNav.KMS); if (planOpen) planLog = Math.Log10(Math.Max(10, Math.Min(1e10, q))); }; if (GUILayout.Button("Point at it", btn)) todo = () => PointAt(v, KCCam.RelDirFromEq(d)); GUILayout.EndHorizontal();
            if (planOpen) Planner(v);
        }

        // ---------------------------------------------------------------- the planner
        class Plan { public KCNav.State from; public KCNav.Field f; public KCNav.Mover target; public KCNav.Star star; public KCNav.Field there; public double low, edge; public Vector3d n; public double log; public bool search, ok; public Vector3d vel, beside; public double dv, arrive; public volatile bool done; }
        double planLog = 4.5; bool planOpen; Plan planned, planning; float nextPlan;
        const double LOG_MIN = 1, LOG_MAX = 10.3;                                                          // ten years to twenty billion
        static void Work(Plan p)
        {
            try
            {
                Vector3d arr, vel; Vector3d? near = null; double best = double.MaxValue, from = p.log; int n = p.search ? 60 : 1, bad = 0;
                for (int i = 0; i < n; i++)
                {
                    double q = from + i * 0.05, T = Math.Pow(10, q); if (q > LOG_MAX) break; if (!KCNav.Aim(p.from, p.f, p.target, T, out vel, out arr, near, true)) { bad += 3; if (bad > 9) break; continue; } near = vel; double dv = (vel - p.from.v).magnitude; if (dv > 0.998 * best) { if (++bad > 9) break; continue; } best = dv; bad = 0;
                    Vector3d a, b, c, e; double t1 = p.from.t + T, h = Math.Max(1, 1e-6 * T); p.target(t1 - h, out a, out b); p.target(t1 + h, out c, out e); p.arrive = (arr - ((c - a) + (e - b)) / (2 * h)).magnitude; p.vel = vel; p.dv = dv; p.log = q; p.ok = true;
                }
                // a star: not into it, but past it where a planet would be mild, the way its planets go round
                if (p.ok && p.star.path.ok && KCNav.AimPast(p.from, p.f, p.star, p.there, p.low, p.n, p.edge, Math.Pow(10, p.log), out vel, out arr, out p.beside, p.vel)) { p.vel = vel; p.dv = (vel - p.from.v).magnitude; p.arrive = arr.magnitude; }
            }
            catch (Exception e) { Debug.LogWarning("[KerbalCosmos.Map] plan: " + e); }
            p.done = true;
        }
        void PlanTick()
        {
            if (planning != null && planning.done) { if (planning.search && planning.ok) planLog = planning.log; planned = planning; planning = null; }
            if (planning == null && (search || planned == null || Math.Abs(planned.log - planLog) > 1e-3 || Time.unscaledTime > nextPlan)) StartPlan();
        }
        bool search;
        void StartPlan()
        {
            Vessel v = FlightGlobals.ActiveVessel; if (v == null) return; KCNav.State s = KCProxies.StateOf(v);
            if (!KCProxies.CruiseOn) { double t0 = s.t; Vector3d O, l, w; KCProxies.StarNow(KCProxies.Bound != null && KCCam.ProxyPrecise, out O, out l, out w); s = new KCNav.State { O = O, l = l, v = w, t = t0 }; }      // its own out here, its star's where it still orbits one
            var p = PlanFor(s, KCTarget.S, planLog, search); search = false; planning = p; nextPlan = Time.unscaledTime + 1; ThreadPool.QueueUserWorkItem(_ => Work(p));
        }
        static Plan PlanFor(KCNav.State s, Picker.Sel tg, double log, bool search)
        {
            KCNav.Field f = FieldOn(s, s.P); if (KCProxies.CruiseOn) Stars(f, false); var p = new Plan { from = s, f = f, target = (double t, out Vector3d O, out Vector3d l) => KCTarget.PlaceOf(tg, t, out O, out l), log = log, search = search }; if (!tg.IsStar) return p;
            KCPlanets.Sys y = KCPlanets.Get(tg.key); p.edge = 0.95 * (tg.key == KCCatalog.SolIndex ? KCProxies.HomeEdge() : KCProxies.EdgeOf(y)) / PCM; p.star = KCProxies.StarOf(tg.path, tg.key); p.there = new KCNav.Field(); KCProxies.AddStar(p.there, tg.path, tg.key); p.low = AU / PCM * Math.Max(0.05, y != null ? Math.Sqrt(y.L) : 1); p.n = y != null && y.n.sqrMagnitude > 0.5 ? y.n : new Vector3d(0, 0, 1); return p;
        }
        void Planner(Vessel v)
        {
            GUILayout.Label("Travel time: " + Yrs(Math.Pow(10, planLog)), lab); planLog = GUILayout.HorizontalSlider((float)planLog, (float)LOG_MIN, (float)LOG_MAX); Plan p = planned;
            if (p == null || search || (planning != null && planning.search)) { GUILayout.Label("Working it out...", small); return; } if (!p.ok) { GUILayout.Label("No way there in that time.", small); return; }
            if (p.dv > KCNav.C) { GUILayout.Label("That would take " + KCProxies.Speed(p.dv) + ". Only a warp drive does that.", small); return; }
            bool cruise = KCProxies.CruiseOn; GUILayout.Label((cruise ? "Burn " : "Leave the star at ") + KCProxies.Speed(p.dv) + (cruise ? " now" : "") + ", arrive at " + KCProxies.Speed(p.arrive) + ".", small);
            if (v.VesselDeltaV != null && v.VesselDeltaV.TotalDeltaVVac > 0) GUILayout.Label("This ship has " + v.VesselDeltaV.TotalDeltaVVac.ToString("#,0", CI) + " m/s of its own." + (v.VesselDeltaV.TotalDeltaVVac < p.dv * PCM / KCNav.YEAR ? " A longer trip is cheaper; a warp ring needs none." : ""), small);
            GUILayout.BeginHorizontal(); if (GUILayout.Button("Cheaper", btn)) todo = () => search = true; if (GUILayout.Button("Maneuver now", btn)) todo = () => Make(v, p, false);
            if (!cruise && v.orbit != null && v.orbit.referenceBody != Planetarium.fetch.Sun && v.orbit.referenceBody != KCProxies.Star && GUILayout.Button("Best day this year", btn)) todo = () => Make(v, p, true); GUILayout.EndHorizontal();
        }
        void Make(Vessel v, Plan p, bool year) { ScreenMessages.PostScreenMessage(MakeNode(v, p, year), 7f); nextPath = 0; }

        // ================================================================ burns
        /// <summary>A maneuver node for a wanted velocity among the stars: between the stars at once; from an orbit where it costs
        /// least, on the next time round or on the best day of the year (the planet's own speed then helps most).</summary>
        static string MakeNode(Vessel v, Plan p, bool year)
        {
            KCNav.State s = p.from; Vector3d vel = p.vel;
            if (v == null || v.patchedConicSolver == null) return "This craft cannot plan maneuvers (upgrade the tracking station)"; double UT = Planetarium.GetUniversalTime(), toMs = PCM / KCNav.YEAR; Orbit o = v.orbit;
            if (v.LandedOrSplashed) return "Get into orbit first"; while (v.patchedConicSolver.maneuverNodes.Count > 0) v.patchedConicSolver.maneuverNodes[0].RemoveSelf();
            if (KCProxies.CruiseOn) { Vector3d dv = KCCam.RelDirFromEq((vel - KCProxies.Craft.v) * toMs); Node(v, UT + 60, dv); return "Maneuver made: " + dv.magnitude.ToString("#,0", CI) + " m/s, in a minute"; }
            // the velocity it must have far from the star, then level by level down to the craft's own orbit
            CelestialBody root = KCProxies.Bound != null && KCCam.ProxyPrecise ? KCProxies.Star : Planetarium.fetch.Sun; Vector3d inf = KCCam.RelDirFromEq((vel - s.v) * toMs); var chain = new List<CelestialBody>(); CelestialBody b = o.referenceBody; while (b != null && b != root && chain.Count < 5) { chain.Add(b); b = b.orbit != null ? b.orbit.referenceBody : null; } if (b != root) return "Cannot plan from here";
            Func<double, Vector3d> Excess = t => { Vector3d w = inf; for (int k = chain.Count - 1; k >= 0; k--) { CelestialBody q = chain[k]; w = KCNav.Departure(q.orbit.getRelativePositionAtUT(t).xzy, w, q.orbit.referenceBody.gravParameter) - q.orbit.getOrbitalVelocityAtUT(t).xzy; } return w; };      // what it must have when it has left the planet
            double t0 = UT + 120; if (year && chain.Count > 0) { double Py = Math.Min(chain[chain.Count - 1].orbit.period, 400 * 86400.0), low = double.MaxValue; for (int i = 0; i < 200; i++) { double t = UT + 120 + Py * i / 200, e = Excess(t).magnitude; if (e < low) { low = e; t0 = t; } } }
            CelestialBody rb = o.referenceBody; double best = double.MaxValue, at = 0, P = Math.Min(o.eccentricity < 1 ? o.period : 6 * 3600, 400 * 86400.0), floor = rb.Radius + (rb.atmosphere ? rb.atmosphereDepth : 0); Vector3d bestDv = Vector3d.zero;
            for (int i = 0; i < 721; i++)
            {
                double t = t0 + P * i / 720; Vector3d rc = o.getRelativePositionAtUT(t).xzy, vc = o.getOrbitalVelocityAtUT(t).xzy, need = KCNav.Departure(rc, Excess(t), rb.gravParameter); double dv = (need - vc).magnitude; if (!(dv < best)) continue;
                if (Vector3d.Dot(rc, need) < 0 && KCNav.Periapsis(rc, need, rb.gravParameter) < floor) continue; best = dv; at = t; bestDv = need - vc;                                  // (not through the planet)
            }
            if (best == double.MaxValue) return "No burn from this orbit gets there"; ManeuverNode node = Node(v, at, bestDv);
            // KSP's own way out is a little different (it leaves the planet from the side, and takes years to come away from the star): what is
            // still missing at the target is put right in the burn, until the way that KSP shows leads there
            double t1 = s.t + Math.Pow(10, p.log), off = double.MaxValue; Vector3d hr = o.getRelativePositionAtUT(at).xzy, hv = o.getOrbitalVelocityAtUT(at).xzy, good = bestDv;
            for (int k = 0; k < 8; k++)
            {
                KCNav.State e; string why; Vector3d need, arr; if (!Escape(v, true, out e, out why) || !(t1 > e.t)) break; KCNav.Field f = FieldOn(e, e.P); Stars(f, false);
                if (!KCNav.Aim(e, f, (double t, out Vector3d O, out Vector3d l) => { p.target(t, out O, out l); l += p.beside; }, t1 - e.t, out need, out arr, e.v)) break; Vector3d miss = (need - e.v) * toMs; double m = miss.magnitude; if (m < off) { off = m; good = bestDv; best = bestDv.magnitude; }
                if (m < 0.01) break; inf += KCCam.RelDirFromEq(miss); bestDv = KCNav.Departure(hr, Excess(at), rb.gravParameter) - hv; Aimed(node, bestDv);
            }
            Aimed(node, good); Debug.Log("[KerbalCosmos.Map] burn of " + best.ToString("0.0", CI) + " m/s from " + rb.bodyName + ", " + off.ToString("0.###", CI) + " m/s short of the plan"); return "Maneuver made: " + best.ToString("#,0", CI) + " m/s in " + KSPUtil.PrintTimeCompact(at - UT, false);
        }
        static ManeuverNode Node(Vessel v, double t, Vector3d dvWorld) { ManeuverNode n = v.patchedConicSolver.AddManeuverNode(t); Aimed(n, dvWorld); return n; }
        static void Aimed(ManeuverNode n, Vector3d dvWorld)
        {
            Orbit o = n.solver.orbit; Vector3d r = o.getRelativePositionAtUT(n.UT).xzy, w = o.getOrbitalVelocityAtUT(n.UT).xzy;
            n.DeltaV = QuaternionD.Inverse(QuaternionD.LookRotation(w, Vector3d.Cross(-r, w))) * dvWorld; n.solver.UpdateFlightPlan();
        }
        /// <summary>Turns the craft (by its own means) to face a direction, world axes.</summary>
        public static void PointAt(Vessel v, Vector3d dir)
        {
            if (v == null || v.ReferenceTransform == null) return; if (v.packed) { KCWarp.TurnTo(v, dir); return; } if (v.Autopilot == null) return;
            v.ActionGroups.SetGroup(KSPActionGroup.SAS, true); if (v.Autopilot.Mode != VesselAutopilot.AutopilotMode.StabilityAssist) v.Autopilot.SetMode(VesselAutopilot.AutopilotMode.StabilityAssist); Transform t = v.ReferenceTransform; v.Autopilot.SAS.LockRotation(Quaternion.FromToRotation(t.up, (Vector3)dir.normalized) * t.rotation);
        }
    }

    /// <summary>What the craft is steering for: a star, a deep-sky object, the Sun. Saved with the game.</summary>
    public static class KCTarget
    {
        public static Picker.Sel S; static bool any; static string name = "";
        public static bool Any { get { return any; } }
        public static string Name { get { return name; } }
        /// <summary>A new target (KSP's own, if there is one, is dropped: the last one chosen counts).</summary>
        public static void Set(Picker.Sel s)
        {
            if (s.kind == Picker.K.Body) s = Picker.StarSel(KCCatalog.SolIndex); if (s.kind == Picker.K.Star && KCMulti.Stars(s.idx) != null) s = Picker.StarSel(KCMulti.BASE + KCMulti.Stars(s.idx)[0]);      // of a multiple star: its first
            S = s; any = s.IsStar || s.kind == Picker.K.Dso; name = any ? (s.key == KCCatalog.SolIndex && s.IsStar ? "the Sun" : Picker.NameOf(s)) : ""; Known();
            if (any && FlightGlobals.fetch != null && FlightGlobals.fetch.VesselTarget != null) FlightGlobals.fetch.SetVesselTarget(null);
        }
        // its planets can be made from what is known of the star, wherever the star field is just then
        static void Known()
        {
            if (!any || !S.IsStar) return; KCPlanets.StarData d; if (KCPlanets.LookOf(S.key, out d)) return; bool cat = S.key >= 0 && S.key < KCCatalog.StarCount;
            KCPlanets.Seen(S.key, KCPlanets.DataOf(S.key, S.name ?? (cat ? KCCatalog.Display(KCCatalog.StarName((int)S.key)) : name), S.absMag, S.teff, S.kind == Picker.K.Comp ? KCMulti.Kind(S.idx) : cat ? KCCatalog.Kind[S.key] : 1, S.kind == Picker.K.Comp, S.path));
        }
        public static void Clear() { any = false; S = new Picker.Sel(); name = ""; }
        /// <summary>Pc from the Sun at a year.</summary>
        public static void Sun(double t, out Vector3d O, out Vector3d l) { Picker.PlaceAt(S, t, out O, out l); }
        /// <summary>In the frame where the galaxies stand still.</summary>
        public static void Place(double t, out Vector3d O, out Vector3d l) { PlaceOf(S, t, out O, out l); }
        public static void PlaceOf(Picker.Sel s, double t, out Vector3d O, out Vector3d l) { Picker.PlaceAt(s, t, out O, out l); l -= KCTime.ShiftAt(t); }
        static readonly CultureInfo IC = CultureInfo.InvariantCulture;
        public static void Save(ConfigNode n)
        {
            if (!any) return; ConfigNode c = n.AddNode("TARGET"); c.AddValue("name", name); c.AddValue("kind", S.kind.ToString()); c.AddValue("idx", S.idx.ToString(IC)); if (S.name != null) c.AddValue("full", S.name);
            if (S.IsStar) { c.AddValue("key", S.key.ToString(IC)); c.AddValue("absMag", S.absMag.ToString("R", IC)); c.AddValue("teff", S.teff.ToString("R", IC)); S.path.Save(c.AddNode("PATH")); }
            else { c.AddValue("at", S.base0.x.ToString("R", IC) + "," + S.base0.y.ToString("R", IC) + "," + S.base0.z.ToString("R", IC)); c.AddValue("turns", S.turns.ToString()); c.AddValue("R", S.R.ToString("R", IC)); }
        }
        public static void Load(ConfigNode n)
        {
            Clear(); ConfigNode c = n != null ? n.GetNode("TARGET") : null; if (c == null) return;
            try
            {
                var s = new Picker.Sel { kind = (Picker.K)Enum.Parse(typeof(Picker.K), c.GetValue("kind")), idx = int.Parse(c.GetValue("idx"), IC), name = c.GetValue("full") };
                if (s.IsStar) { s.key = long.Parse(c.GetValue("key"), IC); s.absMag = float.Parse(c.GetValue("absMag"), IC); s.teff = float.Parse(c.GetValue("teff"), IC); s.path = KCTime.Path.Load(c.GetNode("PATH")); if (!s.path.ok) return; }
                else { string[] p = c.GetValue("at").Split(','); s.base0 = new Vector3d(double.Parse(p[0], IC), double.Parse(p[1], IC), double.Parse(p[2], IC)); s.turns = c.GetValue("turns") == "True"; s.R = double.Parse(c.GetValue("R"), IC); }
                S = s; name = c.GetValue("name") ?? "target"; any = true; Known();
            }
            catch (Exception e) { Debug.LogWarning("[KerbalCosmos.Map] saved target: " + e.Message); }
        }
    }
}
