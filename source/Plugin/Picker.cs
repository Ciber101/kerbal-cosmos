// While Free camera is active: hover shows the object's name, left click selects, and these keys act on the selection: G go to (again = fast), Shift-G land, C center, T track,
// Backspace previous selection, Shift-H select home world, I information.
// Pickable: KSP celestial bodies (inside the solar system), every star drawn, galaxies, clusters and nebulae
// brighter than magnitude 13 or larger than a few pixels. What a selection holds is how it moves, so it stays with the
// object at any rate of the universe clock.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using UnityEngine;

namespace KerbalCosmos
{
    [KSPAddon(KSPAddon.Startup.Flight, false)]
    public class Picker : MonoBehaviour
    {
        public enum K { None, Body, Star, Dso, Proc, Comp, Planet }
        public struct Sel
        {
            public K kind; public CelestialBody body; public int idx;
            public KCTime.Path path; public long key;                                        // stars: how it moves, its stable number
            public Vector3d base0; public bool turns; public double R;                        // deep-sky objects: year-0 place, turning with the Milky Way, radius pc (a slot's galaxy may change behind it)
            public float absMag, teff; public string name; public KCPlanets.Body pb;
            public bool Same(Sel o) { return kind == o.kind && body == o.body && idx == o.idx && name == o.name && pb == o.pb; }
            public bool IsStar { get { return kind == K.Star || kind == K.Proc || kind == K.Comp; } }
        }
        /// <summary>A star of the current sets by its near / pick id.</summary>
        public static Sel StarSel(int id)
        {
            var s = new Sel { kind = K.Proc, idx = -1, path = KCStars.PathOf(id), key = KCStars.KeyOf(id), absMag = (float)KCStars.AbsMagOf(id), teff = (float)KCStars.TeffOf(id), name = KCStars.NameOf(id) };
            if (id >= KCMulti.BASE) { s.kind = K.Comp; s.idx = id - KCMulti.BASE; } else if (id < KCCatalog.StarCount) { s.kind = K.Star; s.idx = id; s.name = null; }
            return s;
        }
        static Sel DsoSel(int i) { return new Sel { kind = K.Dso, idx = i, base0 = KCCatalog.DsoBase(i), turns = KCCatalog.DKind[i] > 1, R = KCCatalog.DRadius[i], name = KCCatalog.IsProcSlot(i) ? KCCatalog.DsoName(i) : null }; }
        /// <summary>Where a selection is at a universe year, pc from the Sun (grid origin + local). KSP bodies: now.</summary>
        public static bool PlaceAt(Sel s, double years, out Vector3d O, out Vector3d l)
        {
            O = l = Vector3d.zero;
            switch (s.kind)
            {
                case K.Star: case K.Proc: case K.Comp: s.path.At(years, out O, out l); return s.path.ok;
                case K.Dso: { Vector3d p = s.turns ? KCTime.At(KCTime.Home, years).Turn(s.base0) : s.base0 + KCTime.ShiftAt(years); if (!s.turns) { KCFlow.Sway w = s.idx >= 0 && s.idx < KCCatalog.DsoCount && KCCatalog.DsoBase(s.idx) == s.base0 ? KCFlow.Of(s.idx) : s.base0 == KCTime.Home.C ? null : KCFlow.At(s.base0); if (w != null) p += w.At(years); } O = KCTime.Grid(p); l = p - O; return true; }
                case K.Body: if (s.body == null || Planetarium.fetch == null) return false; l = KCCam.EqFromRelDir(s.body.position - Planetarium.fetch.Sun.position) / KCCatalog.PC; return true;
                case K.Planet:
                    if (s.pb == null || s.pb.sys == null) return false;
                    if (s.pb.sys == KCProxies.Bound) { O = s.pb.sys.starOrigin; l = s.pb.sys.starLocal; } else s.pb.sys.path.At(years, out O, out l);
                    l += KCPlanets.OffNow(s.pb) / KCCatalog.PC; return true;
            }
            return false;
        }
        const float PICK_PX = 8f, DSO_MAG = 13f;
        static readonly CultureInfo CI = CultureInfo.InvariantCulture;

        Sel hover, sel; readonly List<Sel> history = new List<Sel>();
        bool renaming; string renameText = "", renameKey;
        Vector3 lastMouse; float nextPick; Vector2 downPos; float downTime; bool down, uiHidden, showWiki; Vector2 wikiScroll;
        // deep-sky visible set
        int dsoN; int[] dsoIdx; Vector3[] dsoDir; float[] dsoAngR, dsoMag;
        Texture2D ring, panelBg; GUIStyle label, panel, title, small;

        public static Picker Instance;
        /// <summary>The selected procedural planet or moon (null if the selection is something else).</summary>
        public static KCPlanets.Body SelectedPlanet { get { return Instance != null && Instance.sel.kind == K.Planet ? Instance.sel.pb : null; } }
        /// <summary>Names of the selected star (raw and display form), or null if no star is selected.</summary>
        public static string[] SelectedStarNames
        {
            get
            {
                if (Instance == null) return null; Sel s = Instance.sel;
                if (s.kind != K.Star && s.kind != K.Proc && s.kind != K.Comp) return null;
                return new[] { Instance.FullName(s), Instance.Name(s) };
            }
        }
        public static Sel Selected { get { return Instance != null ? Instance.sel : new Sel(); } }
        public static Sel Hovered { get { return Instance != null ? Instance.hover : new Sel(); } }
        public static void SelectThis(Sel s) { if (Instance != null) Instance.Select(s); }
        public static string NameOf(Sel s) { return Instance != null ? Instance.Name(s) : s.name ?? ""; }
        public static string KindOf(Sel s) { return Instance != null ? Instance.KindText(s) : ""; }
        /// <summary>The selected real KSP body (home system), or null.</summary>
        public static CelestialBody SelectedKspBody { get { return Instance != null && Instance.sel.kind == K.Body ? Instance.sel.body : null; } }
        /// <summary>Anything selected that the warp drive can go to (a body, planet or star; not a galaxy or nebula).</summary>
        public static bool HasWarpTarget { get { return Instance != null && (SelectedGalaxy >= 0 || Instance.sel.kind == K.Body || Instance.sel.kind == K.Planet || Instance.sel.kind == K.Star || Instance.sel.kind == K.Proc || Instance.sel.kind == K.Comp); } }
        public static string SelectedName { get { return Instance != null && Instance.sel.kind != K.None ? Instance.Name(Instance.sel) : ""; } }
        /// <summary>What to fly to for a selection: of a multiple star its brightest sun (between them there is nothing to see), else itself.</summary>
        static Sel Goal(Sel s)
        {
            if (s.kind != K.Star || s.idx < 0) return s; List<int> c = KCMulti.Stars(s.idx); if (c == null || c.Count == 0) return s; int b = c[0]; foreach (int k in c) if (KCMulti.AbsMag(k) < KCMulti.AbsMag(b)) b = k; return StarSel(KCMulti.BASE + b);
        }
        void Fly(Sel s, float dur) { Sel g = Goal(s); KCCam.GoToRel(Target(g), StopDistance(g), Name(s), dur); }
        /// <summary>The free camera flies to it.</summary>
        public static void FlyTo(Sel s) { if (Instance != null && KCCam.Active && s.kind != K.None) Instance.Fly(s, -1f); }
        public static bool GoSelected() { return GoSelected(-1f); }
        public static bool GoSelected(float dur)
        {
            if (!HasWarpTarget || !KCCam.Active) return false;
            Picker p = Instance; Sel s = p.sel;
            p.Fly(s, dur);
            return true;
        }
        /// <summary>The selection's position in Free camera's target space (metres), or null.</summary>
        public static Vector3d? SelectedRel { get { if (Instance == null || Instance.sel.kind == K.None || !KCCam.Active) return null; return Instance.Target(Instance.sel)(); } }
        void Awake()
        {
            Instance = this; KCCam.OverWindow = KCGui.Over; KCCam.Pivot = PivotOf;
            GameEvents.onHideUI.Add(OnHide); GameEvents.onShowUI.Add(OnShow);
        }
        void OnDestroy() { GameEvents.onHideUI.Remove(OnHide); GameEvents.onShowUI.Remove(OnShow); }
        void OnHide() { uiHidden = true; }
        void OnShow() { uiHidden = false; }

        Camera Cam { get { return ScaledCamera.Instance != null ? ScaledCamera.Instance.cam : null; } }
        static double PxAngle(Camera c) { return c.fieldOfView * Mathf.Deg2Rad / Math.Max(480, Screen.height); }

        void Update() { long t = KCProf.T(); try { Update0(); } catch (Exception e) { KCOops.Log("Picker", e); } KCProf.Add(KCProf.PICK, t); }
        bool mapHover;
        // the stock views (map, craft camera): hold Alt to see the names of stars, planets and galaxies under the mouse
        void MapHover(Camera cam)
        {
            bool alt = Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt);
            mapHover = alt && cam != null;
            if (!mapHover) { hover.kind = K.None; return; }
            if (Input.mousePosition != lastMouse || Time.unscaledTime > nextPick)
            {
                lastMouse = Input.mousePosition; nextPick = Time.unscaledTime + 0.1f;
                try { hover = Pick(cam, true); } catch (Exception) { hover = new Sel(); }
            }
        }
        void Update0()
        {
            if (MapView.MapIsEnabled) { down = false; if (KCMap.Deep) hover.kind = K.None; else MapHover(PlanetariumCamera.Camera); return; }
            if (!KCCam.Active) { if (KCKeys.Alt(KCKeys.Orbit) && !KCCam.Typing) ScreenMessages.PostScreenMessage(KCKeys.AltName(KCKeys.Orbit) + " works in the free camera: press " + KCKeys.Name(KCKeys.Camera) + ", click a planet, star or galaxy, then " + KCKeys.AltName(KCKeys.Orbit) + " takes the craft there", 6f); down = false; MapHover(FlightCamera.fetch != null ? FlightCamera.fetch.mainCamera : null); return; }
            mapHover = false;
            Camera sc = Cam; if (sc == null) return;
            bool overUI = (UnityEngine.EventSystems.EventSystem.current != null && UnityEngine.EventSystems.EventSystem.current.IsPointerOverGameObject()) || KCGui.Over();
            if (Time.unscaledTime > nextPick || (Input.mousePosition != lastMouse && Time.unscaledTime > nextPick - 0.4f) || Input.GetMouseButtonUp(0))
            {
                lastMouse = Input.mousePosition; nextPick = Time.unscaledTime + 0.5f;                           // ten times a second while the mouse moves
                hover = overUI ? new Sel() : Pick(sc);
            }
            if (Input.GetMouseButtonDown(0)) { down = !overUI; downPos = Input.mousePosition; downTime = Time.unscaledTime; if (overUI) Debug.Log("[KerbalCosmos.Picker] click on a window or marker"); }
            if (Input.GetMouseButtonUp(0) && down)
            {
                down = false;
                if (((Vector2)Input.mousePosition - downPos).magnitude < 5f && Time.unscaledTime - downTime < 0.5f)
                {
                    Sel s = DeepPick(sc, hover);                                              // every procedural galaxy point, on click
                    ClickDiag(sc, s);
                    bool twice = s.kind != K.None && s.Same(clicked) && Time.unscaledTime - clickedAt < 0.45f; clicked = s; clickedAt = Time.unscaledTime;
                    if (s.kind != K.None) { Select(s); if (twice) Fly(s, -1f); }
                }
            }
            bool shift = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
            bool ctrl = Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl);
            if (ctrl) return;
            if (renaming || KCCam.Typing) return;
            if (!shift && (Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter))) { KCFind.Open(); return; }
            if (Input.GetKeyDown(KeyCode.N) && (Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt)) && RenameKey(sel) != null) { renaming = true; renameText = Name(sel); renameKey = RenameKey(sel); KCCam.TypingLock = true; InputLockManager.SetControlLock(ControlTypes.All, "KCRename"); return; }
            if (Input.GetKeyDown(KeyCode.H) && shift && FlightGlobals.GetHomeBody() != null) Select(new Sel { kind = K.Body, body = FlightGlobals.GetHomeBody(), idx = -1 });
            if (Input.GetKeyDown(KeyCode.Backspace) && history.Count > 1) { history.RemoveAt(history.Count - 1); sel = history[history.Count - 1]; }
            if (sel.kind == K.None) return;
            if (Input.GetKeyDown(KeyCode.G)) { CelestialBody lb = shift ? LandBody(sel) : null; if (lb != null) KCCam.LandAt(lb, Name(sel)); else Fly(sel, -1f); }
            if (Input.GetKeyDown(KeyCode.C)) KCCam.CenterRel(Target(Goal(sel)));
            if (Input.GetKeyDown(KeyCode.T))
            {
                if (!Input.GetKey(KeyCode.LeftAlt) && !Input.GetKey(KeyCode.RightAlt)) KCCam.ToggleTrackRel(Target(Goal(sel)));
                else if (sel.IsStar || sel.kind == K.Dso) { KCTarget.Set(sel); ScreenMessages.PostScreenMessage("Target: " + KCTarget.Name + ". It is marked on the navball; the map has a planner for it", 5f); }
                else ScreenMessages.PostScreenMessage("Stars, nebulae and galaxies can be targets here; planets are KSP's own (in the map)", 5f);
            }
            if (Input.GetKeyDown(KeyCode.I)) { showWiki = !showWiki; wikiScroll = Vector2.zero; }
        }

        /// <summary>The body KSP can land on for a selection (home system, or the bound one's planets), or null.</summary>
        static CelestialBody LandBody(Sel s)
        {
            CelestialBody b = null; if (s.kind == K.Body) b = s.body; else if (s.kind == K.Planet && s.pb != null && !KCProxies.TryGet(s.pb, out b)) b = null;
            return b != null && b.pqsController != null && (s.kind == K.Body || KCCam.KspDrawsBound) ? b : null;
        }
        // what the right mouse button goes round: the selection, unless it is far behind what the camera is at
        static bool PivotOf(out Vector3d at, out double radius)
        {
            at = Vector3d.zero; radius = 0; if (Instance == null || Instance.sel.kind == K.None) return false; Sel s = Goal(Instance.sel); at = Instance.Target(s)(); radius = Instance.Radius(s); double d = (KCCam.CamRel - at).magnitude;
            return d > 0 && d < 400 * Math.Max(1, radius) && !(s.kind == K.Dso && d < radius);
        }
        Sel clicked; float clickedAt = -9f;
        // what a click found, and how far the nearest procedural planet was from the cursor (planet picking diagnostics)
        void ClickDiag(Camera sc, Sel s)
        {
            try
            {
                Ray ray = sc.ScreenPointToRay(Input.mousePosition);
                Vector3d re = KCCatalog.WorldDirToEq(((Vector3d)ray.direction).normalized);
                double px = PxAngle(sc); string near = ""; double bestA = double.MaxValue;
                foreach (KCPlanets.Body b in KCPlanets.Visible)
                {
                    double dd = b.rel.magnitude; if (dd <= 0) continue;
                    double ang = Math.Acos(Math.Max(-1, Math.Min(1, Vector3d.Dot(b.rel / dd, re)))), angR = Math.Asin(Math.Min(1, b.R / (dd * KCCatalog.PC)));
                    if (ang - angR < bestA) { bestA = ang - angR; near = b.name + " " + ((ang - angR) / px).ToString("0") + " px off its disc (disc radius " + (angR / px).ToString("0") + " px, " + (dd * KCCatalog.PC / 1e3).ToString("0") + " km)"; }
                }
                Debug.Log("[KerbalCosmos.Picker] click: " + (s.kind == K.None ? "nothing" : s.kind + " " + Name(s)) + " | hover " + hover.kind + " | " + KCPlanets.Visible.Count + " planets listed" + (near != "" ? ", nearest " + near : ""));
            }
            catch (Exception e) { Debug.Log("[KerbalCosmos.Picker] click diag: " + e.Message); }
        }

        void Select(Sel s)
        {
            sel = s;
            if (s.kind == K.Dso) KCGalaxyPoints.PinSlot(s.idx);
            if (history.Count == 0 || !history[history.Count - 1].Same(s)) history.Add(s);
            if (history.Count > 50) history.RemoveAt(0);
            Debug.Log("[KerbalCosmos] selected " + Name(s));
            try { KCPlaces.Place p; if (PlaceOf(s, out p)) KCPlaces.Record(p); } catch (Exception e) { Debug.Log("[KerbalCosmos.Places] record: " + e.Message); }
        }

        // ---- places (KCPlaces): where a selection is in the universe, exactly (equatorial pc: grid origin + local)
        bool PlaceOf(Sel s, out KCPlaces.Place p)
        {
            p = null;
            if (s.kind == K.None || s.kind == K.Body) return false;                         // home bodies: Shift+H, the fleet list
            p = new KCPlaces.Place { name = Name(s), kind = KindText(s), stop = StopDistance(s), turn = KCTime.Years, path = s.IsStar ? s.path : s.kind == K.Planet && s.pb != null && s.pb.sys != null ? (s.pb.sys == KCProxies.Bound ? KCProxies.BoundPath : s.pb.sys.path) : new KCTime.Path { star = -1, comp = -1, stream = -1 } };
            if (s.kind == K.Planet)
            {
                if (s.pb == null || s.pb.sys == null) return false;
                p.origin = s.pb.sys.starOrigin; p.local = s.pb.sys.starLocal; p.planet = s.pb.name;
                return true;
            }
            return PlaceAt(s, KCTime.Years, out p.origin, out p.local);
        }
        public static KCPlaces.Place PlaceFor(Sel s) { KCPlaces.Place p; return Instance != null && Instance.PlaceOf(s, out p) ? p : null; }
        public static bool CurrentPlace(out KCPlaces.Place p) { p = null; return Instance != null && Instance.PlaceOf(Instance.sel, out p); }
        /// <summary>A procedural planet of a system in view, by its generated name: selected and flown to.</summary>
        public static bool SelectPlanetNamed(string name)
        {
            if (Instance == null || !KCCam.Active) return false;
            foreach (KCPlanets.Body b in KCPlanets.Visible)
                if (b.name == name)
                {
                    var s = new Sel { kind = K.Planet, idx = -1, name = b.name, pb = b };
                    Instance.Select(s);
                    KCCam.GoToRel(Instance.Target(s), Instance.StopDistance(s), Instance.Name(s));
                    return true;
                }
            return false;
        }

        // ---------------- picking ----------------
        /// <summary>What is under the mouse in the galaxy map (KCMap). click: every little galaxy too.</summary>
        public Sel PickMap(Camera sc, bool click) { Sel h = Pick(sc, true); return click ? DeepPick(sc, h) : h; }
        public static Sel GalaxySel(int i) { return DsoSel(i); }
        Sel Pick(Camera sc) { return Pick(sc, false); }
        /// <summary>map: the stock map view (Alt hover): its camera, no KSP bodies (the map picks those itself).</summary>
        Sel Pick(Camera sc, bool map)
        {
            Vector3d camW;
            if (map) camW = KCCam.StockViewWorld();
            else if (!KCCam.TryGetWorldPos(out camW)) return new Sel();
            Ray ray = sc.ScreenPointToRay(Input.mousePosition);
            Vector3d rw = ((Vector3d)ray.direction).normalized;
            double px = PxAngle(sc) * Math.Max(1, Screen.height / 1080.0), reach = PICK_PX * px;
            Sel best = new Sel(); double bestScore = double.MaxValue;

            if (!KCCam.IsFar && !map)
                foreach (CelestialBody b in FlightGlobals.Bodies)
                {
                    if (KCCam.IsProxy(b)) continue;                                          // bound procedural bodies: picked as planets
                    Vector3d v = b.position - camW; double d = v.magnitude; if (d <= 0) continue;
                    double ang = Math.Acos(Math.Max(-1, Math.Min(1, Vector3d.Dot(v / d, rw))));
                    double angR = Math.Asin(Math.Min(1, b.Radius / d));
                    double s;
                    if (ang <= angR) s = -1e6 + d * 1e-15;                                  // inside the disc: nearest body wins
                    else if (ang <= angR + reach) s = (ang - angR) / px - 3;
                    else continue;
                    if (s < bestScore) { bestScore = s; best = new Sel { kind = K.Body, body = b, idx = -1 }; }
                }

            Vector3d re = KCCatalog.WorldDirToEq(rw);
            int star = KCStars.PickStar(re, px, reach, !KCCam.IsFar && !KCMap.Eye, ref bestScore);       // near home the Sun is picked as a body
            if (star >= 0) best = star == KCCatalog.SolIndex && KCMap.Eye ? new Sel { kind = K.Body, body = FlightGlobals.Bodies[0], idx = -1 } : StarSel(star);
            // procedural planets and moons of the systems near the camera (KCPlanets)
            if (!KCMap.Eye) foreach (KCPlanets.Body b in KCPlanets.Visible)
            {
                Vector3d v = b.rel; double dd = v.magnitude; if (dd <= 0) continue;            // camera-relative (pc, eq)
                double dot = Vector3d.Dot(v / dd, re);
                double ang = Math.Acos(Math.Max(-1, Math.Min(1, dot))), angR = Math.Asin(Math.Min(1, b.R / (dd * KCCatalog.PC))), scr;   // up close the disc fills the view: any point of it picks
                if (ang > angR + reach * 3) continue;
                if (ang <= angR) scr = -6e5 + dd;
                else if (ang - angR <= reach) scr = (ang - angR) / px - 2;
                else continue;
                if (scr < bestScore) { bestScore = scr; best = new Sel { kind = K.Planet, idx = -1, name = b.name, pb = b }; }
            }

            UpdateDso(camW, px);
            for (int k = 0; k < dsoN; k++)
            {
                Vector3 d = dsoDir[k];
                double dot = d.x * re.x + d.y * re.y + d.z * re.z;
                double ang = Math.Acos(Math.Max(-1, Math.Min(1, dot))), angR = dsoAngR[k];
                if (ang > Math.Max(angR, reach)) continue;
                // a star under the cursor comes first, then the smallest object the cursor is in
                double s = angR < 4 * px ? 2 * Math.Max(0, ang / px - 2) + 1.5 + 0.25 * Math.Min(16, dsoMag[k]) : 14 + 2 * Math.Log10(angR / px) + Math.Min(1, ang / angR);
                if (s < bestScore) { bestScore = s; best = DsoSel(dsoIdx[k]); }
            }
            return best;
        }

        void UpdateDso(Vector3d camW, double px)
        {
            int N = KCCatalog.DsoCount; if (N == 0) return;
            if (dsoIdx == null) { dsoIdx = new int[N]; dsoDir = new Vector3[N]; dsoAngR = new float[N]; dsoMag = new float[N]; }
            Vector3d camS = StarField.CameraPc(), cam = camS - KCTime.Shift; KCTime.Motion h = KCTime.HomeNow; double dim = 3.5 * Math.Log10(Math.Max(1e-6, KCStars.Fade)); int n = 0;      // galaxies stand still, the Milky Way's nebulae and clusters turn with it
            for (int i = 0; i < N; i++)
            {
                double dx = KCCatalog.DX[i] - cam.x, dy = KCCatalog.DY[i] - cam.y, dz = KCCatalog.DZ[i] - cam.z;
                if (KCCatalog.DKind[i] > 1 && !h.still) { if (KCCatalog.DKind[i] > 5) continue; Vector3d t = h.Turn(KCCatalog.DsoBase(i)) - camS; dx = t.x; dy = t.y; dz = t.z; }
                double d = Math.Sqrt(dx * dx + dy * dy + dz * dz);
                if (d <= KCCatalog.DRadius[i] || d <= 0) continue;                        // inside it (the Milky Way, from here)
                double angR = Math.Atan(KCCatalog.DRadius[i] / d);
                double m = KCCatalog.DAbsMag[i] > 90 ? 99 : KCCatalog.DAbsMag[i] + 5 * Math.Log10(d / 10);
                double lim = DSO_MAG + dim;
                if (KCCatalog.DKind[i] <= 1 && KCGalaxyPoints.Active) lim += 2.5 * Math.Log10(Math.Max(1f, KCGalaxyPoints.Boost)) + 2.0;   // intergalactic vision shows them
                if (m > lim && (angR < 3 * px || dim < -4)) continue;
                dsoIdx[n] = i; dsoDir[n] = new Vector3((float)(dx / d), (float)(dy / d), (float)(dz / d)); dsoAngR[n] = (float)angR; dsoMag[n] = (float)m;
                n++;
            }
            dsoN = n;
        }

        // a procedural galaxy point closer to the cursor than the hovered object wins; it becomes a real (slot) galaxy
        Sel DeepPick(Camera sc, Sel h)
        {
            if (!KCCam.IsFar && !KCMap.Eye) return h;
            Ray ray = sc.ScreenPointToRay(Input.mousePosition);
            Vector3d rw = ((Vector3d)ray.direction).normalized, re = KCCatalog.WorldDirToEq(rw);
            double px = PxAngle(sc) * Math.Max(1, Screen.height / 1080.0), reach = PICK_PX * px;
            KCGalaxyPoints.PGal g;
            if (!KCGalaxyPoints.PickPoint(StarField.CameraPc() - KCTime.Shift, re, reach, out g)) return h;
            // a star, planet or body under the cursor wins: inside another galaxy its background is full of galaxy points,
            // one of which always lay nearer the cursor than the planet's centre and took the click (v52)
            if (h.kind != K.None && h.kind != K.Dso) return h;
            if (h.kind != K.None)
            {
                Vector3d hO, hl; PlaceAt(h, KCTime.Years, out hO, out hl); Vector3d v = ((hO - StarField.Origin()) + (hl - StarField.CameraLocal())).normalized;
                double angH = Math.Acos(Math.Max(-1, Math.Min(1, Vector3d.Dot(v, re))));
                if (h.kind != K.Dso && angH <= g.ang + 2 * px) return h;
                if (h.kind == K.Dso && angH <= g.ang) return h;
            }
            int idx = KCGalaxyPoints.Pin(g);
            return idx < 0 ? h : DsoSel(idx);
        }

        // ---------------- object data ----------------
        /// <summary>Target position in Free camera's target space (metres from its moving base, precise near the camera anywhere).</summary>
        Func<Vector3d> Target(Sel s)
        {
            switch (s.kind)
            {
                case K.Body: { CelestialBody b = s.body; return () => KCCam.RelFromWorld(b.position); }
                case K.Star: case K.Proc: case K.Comp: case K.Dso: { Sel t = s; return () => { Vector3d O, l; PlaceAt(t, KCTime.Years, out O, out l); return KCCam.RelFromLocalPc((O - KCCam.OriginPc) + l); }; }
                case K.Planet: { KCPlanets.Body b = s.pb; return () => b != null ? KCPlanets.TargetRel(b) : KCCam.CamRel; }
            }
            return () => Vector3d.zero;
        }

        double Radius(Sel s)
        {
            switch (s.kind)
            {
                case K.Body: return s.body.Radius;
                case K.Star: return KCCatalog.StarRadius(s.idx);
                case K.Dso: return Math.Max(1e-3, s.R) * KCCatalog.PC;
                case K.Proc: return ProcStars.Radius(s.absMag, s.teff);
                case K.Comp: return KCMulti.Radius(s.idx);
                case K.Planet: { KCPlanets.Body b = s.pb; return b != null ? b.R : 1; }
            }
            return 1;
        }

        double StopDistance(Sel s)
        {
            double fov = KCCam.FieldOfView * Mathf.Deg2Rad;
            return s.kind == K.Dso ? Radius(s) / Math.Sin(0.4 * fov) : Radius(s) / Math.Sin(0.25 * fov);
        }

        string FullName(Sel s)
        {
            switch (s.kind)
            {
                case K.Body: return s.body.bodyName;
                case K.Star: return KCCatalog.StarName(s.idx);
                case K.Dso: return s.name ?? KCCatalog.DsoName(s.idx);
                case K.Proc: return s.name;
                case K.Comp: return s.name;
                case K.Planet: return s.name;
            }
            return "";
        }
        string KindText(Sel s)
        {
            switch (s.kind)
            {
                case K.Star: return KCCatalog.Kind != null && s.idx >= 0 && s.idx < KCCatalog.StarCount ? KCCatalog.StarKindName[Math.Min(KCCatalog.Kind[s.idx], (byte)5)] : "star";
                case K.Proc: return "star";
                case K.Comp: return "star in a multiple system";
                case K.Planet: return s.pb != null && s.pb.parent != null ? "moon" : "planet";
                case K.Dso: return KCCatalog.DKind != null && s.idx >= 0 ? KCCatalog.DsoKindName[Math.Min(KCCatalog.DKind[s.idx], (byte)5)] : "deep-sky object";
                default: return "body";
            }
        }
        string Name(Sel s) { if (s.kind == K.Body) return s.body.bodyName; if (s.kind == K.Planet && s.pb != null) return KCNames.Body(s.pb); string f = FullName(s); return KCNames.Get(f) ?? KCCatalog.Display(f); }
        /// <summary>The selection's stable name (what a custom name is keyed by), or null for KSP bodies and deep-sky objects.</summary>
        string RenameKey(Sel s) { return s.kind == K.Planet || s.kind == K.Star || s.kind == K.Proc || s.kind == K.Comp || (s.kind == K.Dso && s.idx >= 0) ? FullName(s) : null; }

        double DistanceTo(Sel s)
        {
            if (KCCam.Active) return (Target(s)() - KCCam.CamRel).magnitude;                 // KSP bodies too: RelFromWorld maps them
            Vector3d O, l, p, q; if (!PlaceAt(s, KCTime.Years, out O, out l) || !KCMap.Craft(out p, out q)) return 0;
            return ((O - p) + (l - q)).magnitude * KCCatalog.PC;                             // the map: from the craft
        }

        string Info(Sel s)
        {
            var sb = new StringBuilder();
            double d = DistanceTo(s);
            if (s.kind == K.Body)
            {
                CelestialBody b = s.body; CelestialBody sun = Planetarium.fetch != null ? Planetarium.fetch.Sun : FlightGlobals.Bodies[0];
                string type = b == sun ? "Star" : (b.referenceBody == sun ? "Planet" : "Moon of " + b.referenceBody.bodyName);
                sb.AppendLine(type);
                sb.AppendLine("Distance: " + KCCatalog.Dist(d));
                sb.AppendLine("Radius: " + (b.Radius / 1e3).ToString("#,0", CI) + " km");
                sb.AppendLine("Mass: " + (b.Mass / 5.9722e24).ToString(b.Mass < 5.9722e22 ? "0.#####" : "0.###", CI) + " Earth masses");
                if (b != sun) sb.AppendLine("Surface gravity: " + b.GeeASL.ToString("0.###", CI) + " g");
                sb.AppendLine("Atmosphere: " + (b.atmosphere ? "yes, " + (b.atmosphereDepth / 1e3).ToString("#,0", CI) + " km deep" : "none"));
                if (b.orbit != null && b != sun)
                {
                    double a = b.orbit.semiMajorAxis;
                    sb.AppendLine("Orbit: " + (a > 0.05 * KCCatalog.AU ? (a / KCCatalog.AU).ToString("0.####", CI) + " AU" : (a / 1e3).ToString("#,0", CI) + " km") +
                                  ", period " + Period(b.orbit.period) + ", e " + b.orbit.eccentricity.ToString("0.####", CI));
                }
                if (b.rotates && b.rotationPeriod > 0) sb.AppendLine("Day (sidereal): " + Period(b.rotationPeriod));
                return sb.ToString();
            }
            if (s.kind == K.Planet)
            {
                KCPlanets.Body b = s.pb;
                if (b == null) return "(left behind)";
                sb.AppendLine(KCPlanets.Describe(b) + "   (procedural)");
                sb.AppendLine("Distance: " + KCCatalog.Dist(d));
                sb.AppendLine("Radius: " + (b.R / 1e3).ToString("#,0", CI) + " km");
                sb.AppendLine("Mass: " + b.massE.ToString(b.massE < 0.01 ? "0.#####" : "0.###", CI) + " Earth masses");
                sb.AppendLine("Orbit: " + (b.parent != null ? (b.a * KCCatalog.AU / 1e3).ToString("#,0", CI) + " km" : b.a.ToString("0.###", CI) + " AU") + ", period " + Period(b.periodDays * 86400) + ", e " + b.e.ToString("0.###", CI));
                sb.AppendLine("Equilibrium temperature: " + b.teq.ToString("0", CI) + " K");
                CelestialBody pcb;
                if (KCProxies.TryGet(b, out pcb)) sb.AppendLine("Real KSP body (gravity, orbits). " + KCKeys.AltName(KCKeys.Orbit) + ": put your craft in orbit here");
                else sb.AppendLine(KCProxies.WhyNot(b));
                return sb.ToString();
            }
            if (s.kind == K.Comp)
            {
                int nd = s.idx;
                sb.AppendLine("Star, component of " + KCCatalog.Display(KCCatalog.StarName(KCMulti.System(nd))));
                sb.AppendLine("Distance: " + KCCatalog.Dist(d));
                if (KCMulti.AbsMag(nd) < 90)
                {
                    double m = KCMulti.AbsMag(nd) + 5 * Math.Log10(Math.Max(d, 1) / KCCatalog.PC / 10);
                    sb.AppendLine("Apparent magnitude: " + m.ToString("0.00", CI) + "   absolute: " + KCMulti.AbsMag(nd).ToString("0.00", CI));
                }
                sb.AppendLine("Temperature: " + KCMulti.Teff(nd).ToString("#,0", CI) + " K");
                sb.AppendLine("Radius: " + (KCMulti.Radius(nd) / KCCatalog.RSUN).ToString("0.###", CI) + " Sun");
                if (KCMulti.MassSol(nd) > 0) sb.AppendLine("Mass: " + KCMulti.MassSol(nd).ToString("0.###", CI) + " Sun");
                return sb.ToString();
            }
            if (s.kind == K.Proc)
            {
                sb.AppendLine("Star (procedural)   class ~" + ClassFor(s.teff, s.absMag));
                sb.AppendLine("Distance: " + KCCatalog.Dist(d));
                double m = s.absMag + 5 * Math.Log10(Math.Max(d, 1) / KCCatalog.PC / 10);
                sb.AppendLine("Apparent magnitude: " + m.ToString("0.00", CI) + "   absolute: " + s.absMag.ToString("0.00", CI));
                sb.AppendLine("Temperature: " + s.teff.ToString("#,0", CI) + " K");
                sb.AppendLine("Radius: ~" + (ProcStars.Radius(s.absMag, s.teff) / KCCatalog.RSUN).ToString("0.###", CI) + " Sun");
                return sb.ToString();
            }
            string full = FullName(s);
            string[] al = KCCatalog.Aliases(full);
            if (s.kind == K.Star)
            {
                int i = s.idx; byte kind = KCCatalog.Kind[i];
                string cls = KCCatalog.ClassIdx[i] >= 0 ? KCCatalog.Strings[KCCatalog.ClassIdx[i]] : null;
                sb.AppendLine(KCCatalog.StarKindName[Math.Min(kind, (byte)5)] + (cls != null ? "   class " + cls : ""));
                sb.AppendLine("Distance: " + KCCatalog.Dist(d));
                if (KCCatalog.AbsMag[i] < 90)
                {
                    double m = KCCatalog.AbsMag[i] + 5 * Math.Log10(Math.Max(d, 1) / KCCatalog.PC / 10);
                    sb.AppendLine("Apparent magnitude: " + m.ToString("0.00", CI) + "   absolute: " + KCCatalog.AbsMag[i].ToString("0.00", CI));
                    sb.AppendLine("Luminosity (visual): " + Math.Pow(10, -0.4 * (KCCatalog.AbsMag[i] - 4.83)).ToString(KCCatalog.AbsMag[i] > 4 ? "0.#####" : "#,0.##", CI) + " Sun");
                }
                if (KCCatalog.Teff[i] > 0) sb.AppendLine("Temperature: " + KCCatalog.Teff[i].ToString("#,0", CI) + " K");
                sb.AppendLine("Radius: " + (KCCatalog.RadSol[i] > 0 ? "" : "~") + (KCCatalog.StarRadius(i) / KCCatalog.RSUN).ToString("0.###", CI) + " Sun");
                if (KCCatalog.MassSol[i] > 0) sb.AppendLine("Mass: " + KCCatalog.MassSol[i].ToString("0.###", CI) + " Sun");
                string[] comps = KCCatalog.Components(full);
                if (comps.Length > 0) sb.AppendLine("Components: " + string.Join(", ", comps));
                if (KCCatalog.Planets[i] > 0) sb.AppendLine("Known planets: " + KCCatalog.Planets[i]);
            }
            else
            {
                int i = s.idx; byte kind = KCCatalog.DKind[i];
                string type = KCCatalog.DTypeIdx[i] >= 0 ? KCCatalog.DStrings[KCCatalog.DTypeIdx[i]] : "";
                sb.AppendLine(KCCatalog.DsoKindName[Math.Min(kind, (byte)5)] + (type != "" ? "   type " + type : ""));
                sb.AppendLine("Distance: " + KCCatalog.Dist(d));
                sb.AppendLine("Diameter: " + KCCatalog.Dist(2 * KCCatalog.DRadius[i] * KCCatalog.PC));
                if (KCCatalog.DAbsMag[i] < 90)
                {
                    double m = KCCatalog.DAbsMag[i] + 5 * Math.Log10(Math.Max(d, 1) / KCCatalog.PC / 10);
                    sb.AppendLine("Apparent magnitude: " + m.ToString("0.00", CI) + "   absolute: " + KCCatalog.DAbsMag[i].ToString("0.00", CI));
                }
            }
            if (al.Length > 1)
            {
                var rest = new List<string>(); for (int k = 1; k < al.Length && k <= 6; k++) rest.Add(al[k]);
                sb.AppendLine("Also: " + string.Join(", ", rest.ToArray()) + (al.Length > 7 ? " ..." : ""));
            }
            return sb.ToString();
        }

        static string ClassFor(float teff, float absMag)
        {
            string c = teff > 30000 ? "O" : teff > 10000 ? "B" : teff > 7500 ? "A" : teff > 6000 ? "F" : teff > 5200 ? "G" : teff > 3700 ? "K" : "M";
            return c + (absMag < -3 ? " I" : absMag < 1.5f && teff < 5500 ? " III" : " V");
        }

        static string Period(double sec)
        {
            double days = sec / 86400.0;
            if (days > 700) return (days / 365.25).ToString("0.##", CI) + " years";
            if (days > 2) return days.ToString("0.##", CI) + " days";
            return (sec / 3600).ToString("0.##", CI) + " h";
        }

        string WikiText(Sel s)
        {
            string t;
            if (s.kind == K.Body)
            {
                string n = s.body.bodyName;
                if (KCCatalog.Wiki.TryGetValue(n, out t)) return t;
                if (s.body == FlightGlobals.Bodies[0] && KCCatalog.Wiki.TryGetValue("Sun", out t)) return t;
                return null;
            }
            foreach (string a in KCCatalog.Aliases(FullName(s))) if (KCCatalog.Wiki.TryGetValue(a.Trim(), out t)) return t;
            return null;
        }

        // ---------------- drawing ----------------
        void InitGui()
        {
            if (ring != null) return;
            int N = 256; ring = new Texture2D(N, N, TextureFormat.RGBA32, true); var px = new Color[N * N];
            for (int y = 0; y < N; y++) for (int x = 0; x < N; x++)
            {
                float dx = x + 0.5f - N / 2f, dy = y + 0.5f - N / 2f, r = Mathf.Sqrt(dx * dx + dy * dy);
                float a = Mathf.Clamp01(1.7f - Mathf.Abs(r - (N / 2f - 3f)));
                if ((Mathf.Abs(dx) < 1.7f || Mathf.Abs(dy) < 1.7f) && r > N / 2f - 24 && r < N / 2f - 3) a = 1f;
                px[y * N + x] = new Color(0.55f, 0.9f, 1f, a);
            }
            ring.SetPixels(px); ring.Apply();
            panelBg = new Texture2D(1, 1); panelBg.SetPixel(0, 0, new Color(0.02f, 0.04f, 0.08f, 0.72f)); panelBg.Apply();
            label = new GUIStyle(GUI.skin.label) { fontSize = 14 }; label.normal.textColor = new Color(0.8f, 0.95f, 1f);
            panel = new GUIStyle(GUI.skin.label) { fontSize = 13, wordWrap = true, richText = false }; panel.normal.textColor = new Color(0.85f, 0.92f, 1f);
            panel.normal.background = panelBg; panel.padding = new RectOffset(10, 10, 8, 8);
            title = new GUIStyle(GUI.skin.label) { fontSize = 17, fontStyle = FontStyle.Bold }; title.normal.textColor = new Color(1f, 0.92f, 0.6f);
            small = new GUIStyle(panel) { fontSize = 12 };
        }

        /// <summary>Screen position (GUI coordinates) of a point in Free camera's target space, as seen from Free camera. False if behind.</summary>
        public static bool ScreenOf(Vector3d targetRel, out Vector2 p)
        {
            p = Vector2.zero;
            Camera sc = Instance != null ? Instance.Cam : null; if (sc == null || !KCCam.Active) return false;
            Vector3d v = targetRel - KCCam.CamRel; double d = v.magnitude; if (d <= 0) return false;
            Vector3 vc = sc.worldToCameraMatrix.MultiplyVector((Vector3)(v / d));
            if (vc.z >= 0) return false;
            Vector4 clip = sc.projectionMatrix * new Vector4(vc.x, vc.y, vc.z, 0f);
            if (clip.w <= 0) return false;
            Rect pr = sc.pixelRect;
            p = new Vector2(pr.x + (clip.x / clip.w * 0.5f + 0.5f) * pr.width, Screen.height - (pr.y + (clip.y / clip.w * 0.5f + 0.5f) * pr.height));
            return true;
        }
        /// <summary>The selected galaxy (catalog or procedural DSO index), or -1.</summary>
        public static int SelectedGalaxy { get { return Instance != null && Instance.sel.kind == K.Dso && Instance.sel.idx >= 0 && KCCatalog.DKind[Instance.sel.idx] == 0 ? Instance.sel.idx : -1; } }
        public static bool UiHidden { get { return Instance != null && Instance.uiHidden; } }

        bool ScreenPos(Sel s, Camera sc, out Vector2 p, out float rpx)
        {
            p = Vector2.zero; rpx = 0;
            Vector3d camW; if (!KCCam.TryGetWorldPos(out camW)) return false;
            Vector3d v = Target(s)() - KCCam.CamRel; double d = v.magnitude; if (d <= 0) return false;
            // from the direction alone: camera position + 10 m in float lost the offset to rounding far from the origin
            // (the parked camera sits 2e7 m out, 2 m steps), and the target ring jumped all over
            Vector3 vc = sc.worldToCameraMatrix.MultiplyVector((Vector3)(v / d));
            if (vc.z >= 0) return false;                                                      // camera space looks down -z
            Vector4 clip = sc.projectionMatrix * new Vector4(vc.x, vc.y, vc.z, 0f);
            if (clip.w <= 0) return false;
            Rect pr = sc.pixelRect;
            float sx = pr.x + (clip.x / clip.w * 0.5f + 0.5f) * pr.width, sy = pr.y + (clip.y / clip.w * 0.5f + 0.5f) * pr.height;
            p = new Vector2(sx, Screen.height - sy);
            rpx = (float)(Math.Asin(Math.Min(1, Radius(s) / d)) / PxAngle(sc));
            return true;
        }

        Sel infoOf; string infoS = ""; float infoT;
        void RenameField(Rect r)
        {
            Event e = Event.current;
            if (e.type == EventType.KeyDown && (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter || e.keyCode == KeyCode.Escape))
            {
                if (e.keyCode != KeyCode.Escape) KCNames.Set(renameKey, renameText);
                EndRename(); e.Use(); return;
            }
            GUI.SetNextControlName("KCRename");
            renameText = GUI.TextField(r, renameText ?? "", 60);
            GUI.FocusControl("KCRename");
            GUI.Label(new Rect(r.x, r.yMax + 2, r.width, 20), "Enter: save · Esc: cancel · empty: original name", small);
        }
        void EndRename() { renaming = false; KCCam.TypingLock = false; InputLockManager.RemoveControlLock("KCRename"); }

        void OnGUI()
        {
            if (!KCCam.Active && mapHover && !uiHidden && hover.kind != K.None)
            {
                InitGui(); label.fontSize = Mathf.RoundToInt(14 * KCGui.K);
                Vector3 m = Input.mousePosition;
                string t = Name(hover) + "  (" + KindText(hover) + ")";
                GUI.Label(new Rect(m.x + 16, Screen.height - m.y + 8, 520 * KCGui.K, 24 * KCGui.K), t, label);
                return;
            }
            if (!KCCam.Active || MapView.MapIsEnabled || uiHidden) return;
            Camera sc = Cam; if (sc == null) return;
            InitGui(); label.fontSize = Mathf.RoundToInt(14 * KCGui.K);
            Vector2 p; float r;
            if (sel.kind != K.None && ScreenPos(Goal(sel), sc, out p, out r) && r < Screen.height * 0.2f)        // (what fills the view needs no mark)
            {
                float R = Mathf.Clamp(r + 10f, 14f, Screen.height * 0.6f);
                GUI.DrawTexture(new Rect(p.x - R, p.y - R, 2 * R, 2 * R), ring);
            }
            if (hover.kind != K.None)
            {
                Vector3 m = Input.mousePosition;
                GUI.Label(new Rect(m.x + 16, Screen.height - m.y + 8, 480 * KCGui.K, 24 * KCGui.K), Name(hover), label);
            }
            if (sel.kind != K.None)
            {
                float S = KCGui.Scale; Matrix4x4 gm = GUI.matrix; GUI.matrix = Matrix4x4.Scale(new Vector3(S, S, 1)) * gm;
                if (infoT < Time.unscaledTime || !infoOf.Same(sel)) { infoT = Time.unscaledTime + 0.1f; infoOf = sel; infoS = Info(sel); }
                string info = infoS;
                float w = 360, h = panel.CalcHeight(new GUIContent(info), w) + 34;
                KCGui.Add(new Rect(10 * S, 170 * S, w * S, (h + 60) * S)); GUI.Box(new Rect(10, 170, w, h), GUIContent.none, panel);
                GUI.Label(new Rect(20, 176, w - 20, 26), Name(sel), title);
                GUI.Label(new Rect(10, 200, w, h - 30), info, panel);
                string hint = "G go there" + (LandBody(sel) != null ? " · Shift+G down to the ground" : "") + " · C centre · T follow" + (KCCam.IsTracking ? " (on)" : "") + " · right mouse round it · I facts · Backspace previous" + (RenameKey(sel) != null ? " · Alt+N rename" : "") + (HasWarpTarget ? " · " + KCKeys.AltName(KCKeys.Orbit) + " travel there and orbit" : "");
                GUI.Label(new Rect(10, 170 + h + 2, w, small.CalcHeight(new GUIContent(hint), w) + 2), hint, small);
                if (renaming) RenameField(new Rect(10, 170 + h + 4 + small.CalcHeight(new GUIContent(hint), w) + 2, w, 24));
                if (showWiki)
                {
                    string t = WikiText(sel) ?? "No description of this object.";
                    float ww = Mathf.Min(560, Screen.width / S - w - 40), wh = Mathf.Min(Screen.height / S - 260, 520);
                    Rect area = new Rect(w + 20, 170, ww, wh);
                    KCGui.Add(new Rect(area.x * S, area.y * S, area.width * S, area.height * S)); GUI.Box(area, GUIContent.none, panel);
                    GUILayout.BeginArea(new Rect(area.x + 6, area.y + 6, area.width - 12, area.height - 12));
                    wikiScroll = GUILayout.BeginScrollView(wikiScroll);
                    GUILayout.Label(t, panel);
                    GUILayout.EndScrollView();
                    GUILayout.EndArea();
                }
                GUI.matrix = gm;
            }
        }
    }
}
