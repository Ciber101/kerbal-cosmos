// KerbalCosmos: the sky's host. Hooks the star renderer (KCStars) to every scene's sky camera, hides KSP's own
// galaxy cube behind it, and keeps the stars around the camera up to date: a scan on another thread makes the set of
// procedural stars for where the camera is and will be by the time the next set is ready, moving with the stars.
// Without Direct3D 11 nothing is touched and KSP keeps its own sky.
using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

namespace KerbalCosmos
{
    [KSPAddon(KSPAddon.Startup.Instantly, true)]
    public class StarField : MonoBehaviour
    {
        public static StarField Instance;
        GameObject host; Renderer[] faces = new Renderer[0]; bool hidden;

        void Awake() { Instance = this; DontDestroyOnLoad(this); GameEvents.onLevelWasLoadedGUIReady.Add(OnLevel); }
        void OnDestroy() { GameEvents.onLevelWasLoadedGUIReady.Remove(OnLevel); }
        void Start() { KCCatalog.Load(); KCStars.Init(); }

        // ================================================================ the sky camera
        void OnLevel(GameScenes scene)
        {
            GameObject cube = scene == GameScenes.MAINMENU ? GameObject.Find("MainMenuGalaxy") : GalaxyCubeControl.Instance != null ? GalaxyCubeControl.Instance.gameObject : null;
            if (cube != null && KCCatalog.StarCount > 0) Attach(cube, scene);
        }
        void Attach(GameObject cube, GameScenes scene)
        {
            // KSP keeps the galaxy cube across scenes: the host of the scene before goes
            for (int c = cube.transform.childCount - 1; c >= 0; c--)
            {
                Transform ch = cube.transform.GetChild(c); if (ch.name == "KerbalCosmos.StarField") { ch.SetParent(null); Destroy(ch.gameObject); }
            }
            var list = new List<Renderer>(); foreach (Renderer r in cube.GetComponentsInChildren<Renderer>(true)) if (Array.IndexOf(KCSky.Faces, r.name) >= 0) list.Add(r);
            faces = list.ToArray(); hidden = false;
            host = new GameObject("KerbalCosmos.StarField"); host.layer = cube.layer; host.transform.SetParent(cube.transform, false);
            Camera gc = ScaledCamera.Instance != null ? ScaledCamera.Instance.galaxyCamera : null; menuCube = null;
            if (scene == GameScenes.MAINMENU)
            {
                // the menu's camera also draws the planet, its air and the logo, which would cover the stars: it gets a camera
                // of its own for the sky behind it, as in flight, and clears depth only
                Camera land = SkyCamera(cube.layer); gc = land != null ? MenuSkyCamera(land) : null;
                if (gc == null) { menuCube = cube; menuRetry = Time.realtimeSinceStartup; }
            }
            KCStars.Attach(gc, gc != null ? host.transform : null); last = new Vector3d(double.NaN, 0, 0);
            Debug.Log("[KerbalCosmos] sky attached in " + scene + " (" + (gc != null ? gc.name : "no camera yet") + ")");
        }
        GameObject menuCube; float menuRetry;
        static Camera MenuSkyCamera(Camera land)
        {
            var go = new GameObject("KerbalCosmos.MenuSkyCamera"); Camera c = go.AddComponent<Camera>(); c.CopyFrom(land);
            c.cullingMask = 0; c.depth = land.depth - 1; c.clearFlags = CameraClearFlags.SolidColor; c.backgroundColor = Color.black;
            c.allowHDR = true; c.allowMSAA = false; c.targetTexture = land.targetTexture;
            go.AddComponent<MenuSkyFollow>().land = land; land.clearFlags = CameraClearFlags.Depth; return c;
        }
        class MenuSkyFollow : MonoBehaviour
        {
            public Camera land; Camera me;
            void LateUpdate()
            {
                if (land == null) { Destroy(gameObject); return; }
                if (me == null) me = GetComponent<Camera>();
                transform.position = land.transform.position; transform.rotation = land.transform.rotation;
                me.fieldOfView = land.fieldOfView; me.nearClipPlane = land.nearClipPlane; me.farClipPlane = land.farClipPlane; me.rect = land.rect;
            }
        }
        /// <summary>The enabled camera that draws a layer first (lowest depth): the main menu's sky camera.</summary>
        static Camera SkyCamera(int layer)
        {
            Camera best = null;
            foreach (Camera c in Camera.allCameras) if (c != null && c.isActiveAndEnabled && (c.cullingMask & (1 << layer)) != 0 && (best == null || c.depth < best.depth)) best = c;
            return best;
        }

        // ================================================================ where the view is
        /// <summary>Camera position, pc from the Sun (coarse far from home: Origin + CameraLocal is the exact form).</summary>
        public static Vector3d CameraPc() { return Origin() + CameraLocal(); }
        public static Vector3d Origin() { return KCMap.Eye ? KCMap.EyeO : KCCam.OriginPc; }
        public static Vector3d CameraLocal() { Vector3d l; return KCMap.Eye ? KCMap.EyeL : KCCam.TryGetLocalPc(out l) ? l : Vector3d.zero; }

        // ================================================================ scans
        static volatile bool busy, done; static double jobSeconds = 0.05; static int jobCount;
        Vector3d last = new Vector3d(double.NaN, 0, 0); double lastYears; float lastLimit, lastScan;
        void LateUpdate()
        {
            if (menuCube != null && Time.realtimeSinceStartup - menuRetry > 1f)                 // the menu's camera is not up at once
            {
                menuRetry = Time.realtimeSinceStartup; Camera mc = SkyCamera(menuCube.layer);
                if (mc != null && host != null) { KCStars.Attach(MenuSkyCamera(mc), host.transform); menuCube = null; }
            }
            KCStars.CheckHealth();
            bool live = KCStars.Active;
            if (live != hidden) { hidden = live; foreach (Renderer r in faces) if (r != null) r.enabled = !live; }
            if (host == null || !live) return;
            // how fast the map's eye flies when it is zoomed or turned (what carries it along not counted): the stars it comes to are made ahead, as for the free camera
            if (KCMap.Eye) { Vector3d eO = Origin(), eL = CameraLocal(); double y = KCTime.Years; float dt = Mathf.Max(1e-3f, Time.unscaledDeltaTime); Vector3d v = double.IsNaN(eyeAt.x) ? Vector3d.zero : ((eO - eyeO) + (eL - eyeAt) - KCTime.Drift(eO, eL, eyeY, y)) / dt; eyeGo += (v - eyeGo) * (1 - Math.Exp(-dt / 0.15)); eyeO = eO; eyeAt = eL; eyeY = y; } else { eyeAt.x = double.NaN; eyeGo = Vector3d.zero; }
            if (done)
            {
                done = false; busy = false; long t = KCProf.T(); ProcStars.Publish(); KCStars.UploadProcedural(); KCProf.Add(KCProf.UPLOAD, t);
            }
            if (!busy) Scan();
        }
        static Vector3d eyeAt = new Vector3d(double.NaN, 0, 0), eyeO, eyeGo; static double eyeY;
        void Scan()
        {
            Vector3d O = Origin(), cam = CameraLocal(), to = KCMap.Eye ? KCMap.ToGo : Vector3d.zero; bool leap = to.sqrMagnitude > 3600; if (leap) cam += to;     // (the map is flying somewhere: the stars THERE, at once. They came seconds after it had arrived)
            Vector3d at = O + cam; double y0 = KCTime.Years; float limit = KCStars.VisibleLimit, now = Time.unscaledTime;
            double near = KCStars.NearestPc, rate = KCTime.YearsPerSecond;
            bool need = KCWarp.On || double.IsNaN(last.x) || (at - last).magnitude > 1e-13 + 1e-3 * near || Mathf.Abs(limit - lastLimit) > 0.25f || Math.Abs(y0 - lastYears) * 2.6e-5 > 2e-3 * near || now - lastScan > 3f;
            if (!need || now - lastScan < 0.05f) return;
            last = at; lastYears = y0; lastLimit = limit; lastScan = now;
            // the camera's way until the set after this one is ready: its own flight, and what carries it along
            double T = Math.Max(0.15, 2.0 * jobSeconds + 0.05), y1 = y0 + rate * T; Vector3d v = KCCam.VelocityWorld, go = leap ? Vector3d.zero : KCMap.Eye ? eyeGo.magnitude * T > 60 ? Vector3d.zero : eyeGo * T : v.sqrMagnitude > 0 ? KCCatalog.WorldDirToEq(v) / KCCatalog.PC * T : Vector3d.zero;
            if (go.magnitude > 50000) go = go.normalized * 50000;
            go += KCTime.Drift(O, cam, y0, y1); if (KCWarp.On && !KCCam.Active && KCMap.WithCraft) { Vector3d w = KCWarp.Going * T; if (w.magnitude > 20000) w = w.normalized * 20000; go += w; }
            ProcStars.Part[] parts = ProcStars.Prepare(O, cam, go, y0, y1); KCTime.Motion h0 = KCTime.At(KCTime.Home, y0), h1 = KCTime.At(KCTime.Home, y1);
            busy = true;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                try { ProcStars.Generate(parts, limit); KCStars.PrepareProcedural(); KCStars.PrepareNear(O, cam, cam + go, h0, h1, limit); }
                catch (Exception e) { Debug.LogWarning("[KerbalCosmos] star scan: " + e); }
                double s = sw.Elapsed.TotalSeconds; jobSeconds = jobSeconds * 0.7 + s * 0.3;
                if (++jobCount % 500 == 1 || s > 0.6) Debug.Log("[KerbalCosmos] star scan " + (s * 1e3).ToString("0") + " ms, " + ProcStars.Next.n + " procedural stars" + (ProcStars.Next.cut ? " (cut)" : "") + ", " + ProcStars.CachedStars + " kept");
                done = true;
            });
        }
    }
}
