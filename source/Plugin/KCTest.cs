// KerbalCosmos - automated look round (only when KSP is started with -kctest, e.g. by "Kerbal Cosmos self-test.exe").
// Runs unattended: main menu -> a copy of the newest save -> its craft is put down on, above and around planets of every kind,
// the map, the galaxy map, the warp drive, the years between the stars, the free camera. Pictures, measurements and every
// warning and exception go to KCTest/<time>; KSP quits at the end. The player's save is never touched: the test plays a copy
// (KCTest_tmp) and deletes that when it is done.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEngine;
using UnityEngine.Rendering;

namespace KerbalCosmos
{
    [KSPAddon(KSPAddon.Startup.Instantly, true)]
    public class KCTest : MonoBehaviour
    {
        string outDir; StreamWriter report, frames, errors; string phase = "boot"; int nErr, nWarn; float t0;
        static readonly CultureInfo IC = CultureInfo.InvariantCulture;

        void Awake()
        {
            bool on = false;
            foreach (string a in Environment.GetCommandLineArgs()) if (a.Equals("-kctest", StringComparison.OrdinalIgnoreCase)) on = true;
            if (!on) { Destroy(this); return; }
            DontDestroyOnLoad(this);
            outDir = Path.Combine(KSPUtil.ApplicationRootPath, "KCTest/" + DateTime.Now.ToString("yyyyMMdd_HHmmss"));
            Directory.CreateDirectory(outDir);
            report = new StreamWriter(Path.Combine(outDir, "report.txt")) { AutoFlush = true };
            frames = new StreamWriter(Path.Combine(outDir, "frames.csv")) { AutoFlush = false };
            errors = new StreamWriter(Path.Combine(outDir, "errors.txt")) { AutoFlush = true };
            frames.WriteLine("t,frame,phase,scene,dt_ms,gc_mb,gc0,native_frames,cam_pc,boost,cx,cy,cz," + string.Join(",", KCProf.Names));
            Application.logMessageReceived += OnLog;
            t0 = Time.realtimeSinceStartup;
            R("test started " + DateTime.Now + ", screen " + Screen.width + "x" + Screen.height + ", output " + outDir);
            StartCoroutine(Guard(null, Run()));
        }

        // every distinct message once (with its stack), then only counted: other mods can throw thousands per second
        readonly Dictionary<string, int> seen = new Dictionary<string, int>(); readonly Dictionary<string, string> firstPhase = new Dictionary<string, string>();
        void OnLog(string cond, string stack, LogType type)
        {
            if (type == LogType.Log) return;
            if (type == LogType.Warning) { nWarn++; if (!cond.Contains("KerbalCosmos")) return; }
            else nErr++;
            string top = stack != null ? stack.Split('\n')[0] : "";
            string key = type + "|" + cond + "|" + top;
            int c; seen.TryGetValue(key, out c); seen[key] = c + 1;
            if (c > 0 || seen.Count > 500 || errors == null) return;
            firstPhase[key] = phase;
            errors.WriteLine("[" + T() + " " + phase + " " + type + "] " + cond);
            if (!string.IsNullOrEmpty(stack)) { string[] l = stack.Split('\n'); for (int i = 0; i < Math.Min(6, l.Length); i++) errors.WriteLine("    " + l[i]); }
        }

        string T() { return (Time.realtimeSinceStartup - t0).ToString("0.0", IC); }
        void R(string s) { if (report != null) report.WriteLine("[" + T() + "] " + s); Debug.Log("[KCTest] " + s); }

        void Update()
        {
            if (frames == null) return;
            Vector3d cp = StarField.CameraPc(); double camPc = cp.magnitude;
            var sb = new System.Text.StringBuilder();
            sb.Append(T()).Append(',').Append(Time.frameCount).Append(',').Append(phase).Append(',').Append(HighLogic.LoadedScene).Append(',')
              .Append((Time.unscaledDeltaTime * 1000f).ToString("0.0", IC)).Append(',').Append((GC.GetTotalMemory(false) / 1048576.0).ToString("0", IC)).Append(',')
              .Append(GC.CollectionCount(0)).Append(',').Append(KCR.KCR_FramesRendered != null ? KCR.KCR_FramesRendered() : -1).Append(',')
              .Append(camPc.ToString("0.###E+0", IC)).Append(',').Append(KCGalaxyPoints.Boost.ToString("0", IC)).Append(',')
              .Append(cp.x.ToString("R", IC)).Append(',').Append(cp.y.ToString("R", IC)).Append(',').Append(cp.z.ToString("R", IC));
            for (int i = 0; i < KCProf.N; i++) sb.Append(',').Append(KCProf.Ms[i].ToString("0.00", IC));
            KCProf.Reset();
            frames.WriteLine(sb.ToString());
        }

        // ---------------------------------------------------------------- capture
        int shotN;
        IEnumerator Shot(string name, bool crop = true)
        {
            yield return new WaitForEndOfFrame();
            Texture2D full = null;
            try
            {
                full = ScreenCapture.CaptureScreenshotAsTexture();
                string tag = (++shotN).ToString("000") + "_" + name;
                Save(Scale(full, 1280), tag + ".jpg");
                if (crop)
                {
                    int w = Math.Min(960, full.width), h = Math.Min(540, full.height);
                    var c = new Texture2D(w, h, TextureFormat.RGB24, false);
                    c.SetPixels(full.GetPixels((full.width - w) / 2, (full.height - h) / 2, w, h)); c.Apply();
                    Save(c, tag + "_crop.jpg");
                }
            }
            catch (Exception e) { R("screenshot " + name + " failed: " + e.Message); }
            if (full != null) Destroy(full);
        }
        IEnumerator Burst(string name, int n, float every)
        {
            for (int i = 0; i < n; i++)
            {
                yield return new WaitForEndOfFrame();
                Texture2D full = null;
                try { full = ScreenCapture.CaptureScreenshotAsTexture(); Save(Scale(full, 960), (++shotN).ToString("000") + "_" + name + "_b" + i + ".jpg"); }
                catch (Exception e) { R("burst " + name + " failed: " + e.Message); }
                if (full != null) Destroy(full);
                if (every > 0) yield return new WaitForSecondsRealtime(every);
            }
        }
        Texture2D Scale(Texture2D src, int w)
        {
            int h = Mathf.RoundToInt(w * (float)src.height / src.width);
            var rt = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGB32);
            Graphics.Blit(src, rt);
            var prev = RenderTexture.active; RenderTexture.active = rt;
            var t = new Texture2D(w, h, TextureFormat.RGB24, false); t.ReadPixels(new Rect(0, 0, w, h), 0, 0); t.Apply();
            RenderTexture.active = prev; RenderTexture.ReleaseTemporary(rt);
            return t;
        }
        void Save(Texture2D t, string file)
        {
            byte[] b = file.EndsWith(".jpg") ? t.EncodeToJPG(92) : t.EncodeToPNG();
            File.WriteAllBytes(Path.Combine(outDir, file), b); Destroy(t);
        }
        // ---------------------------------------------------------------- one step after another; a step that fails ends there
        IEnumerator Guard(string name, IEnumerator it)
        {
            if (name != null) { phase = name; R("== " + name); } float s0 = Time.realtimeSinceStartup;
            while (true)
            {
                object cur; try { if (!it.MoveNext()) break; cur = it.Current; } catch (Exception e) { R((name ?? phase) + " FAILED: " + e); break; }
                IEnumerator sub = cur as IEnumerator; if (sub != null && !(cur is CustomYieldInstruction)) yield return StartCoroutine(Guard(null, sub)); else yield return cur;
                if (nErr > stormAt) { R("too many errors: stopping"); Finish(); yield break; }
            }
            if (name != null) R("   " + name + " took " + (Time.realtimeSinceStartup - s0).ToString("0", IC) + " s, errors so far " + nErr);
        }
        int stormAt = 60000; bool flying; CelestialBody homeBody; System.Random rng = new System.Random(7);
        static object Wait(float s) { return new WaitForSecondsRealtime(s); }
        static Vessel V { get { return FlightGlobals.ActiveVessel; } }
        string Where()
        {
            Vessel v = V; if (v == null || v.mainBody == null) return HighLogic.LoadedScene.ToString(); CelestialBody b = v.mainBody; KCPlanets.Body p = KCProxies.BodyOf(b); Vector3d c = FlightCamera.fetch.mainCamera.transform.position; double clat, clon, calt; b.GetLatLonAlt(c, out clat, out clon, out calt);
            double ground = b.pqsController != null ? b.TerrainAltitude(clat, clon, true) : 0;
            return (p != null ? p.name : b.bodyName) + " " + v.situation + (v.packed ? " packed" : "") + " alt " + v.altitude.ToString("0.0", IC) + " ground " + v.terrainAltitude.ToString("0.0", IC) + " radar " + v.radarAltitude.ToString("0.0", IC) + " hgt " + v.heightFromTerrain.ToString("0.0", IC) +
                   " lat " + v.latitude.ToString("0.0000", IC) + " lon " + v.longitude.ToString("0.0000", IC) + " sun " + SunElev(b, v.latitude, v.longitude).ToString("0", IC) + " deg, camera " + (calt - ground).ToString("0.0", IC) + " m over the ground, pressure " + v.staticPressurekPa.ToString("0.0", IC) + " kPa, T " + v.atmosphericTemperature.ToString("0", IC) +
                   " K, fps " + (1f / Mathf.Max(1e-4f, Time.smoothDeltaTime)).ToString("0", IC) + ", " + (GC.GetTotalMemory(false) / 1048576) + " MB, UT " + Planetarium.GetUniversalTime().ToString("0", IC) + ", year " + KCTime.Years.ToString("0.##", IC);
        }
        IEnumerator Pic(string name, float settle, bool crop = false) { yield return Wait(settle); R("   " + (shotN + 1).ToString("000") + " " + name + ": " + Where()); yield return Shot(name, crop); }

        // ---- the camera, KSP's own
        static void Cam(double heading, double pitch, float dist)
        {
            FlightCamera f = FlightCamera.fetch; if (f == null) return; if ((FlightCamera.Modes)FlightCamera.CamMode != FlightCamera.Modes.FREE) FlightCamera.SetModeImmediate(FlightCamera.Modes.FREE);
            f.SetDistanceImmediate(dist); FlightCamera.CamHdg = (float)(heading * Math.PI / 180); FlightCamera.CamPitch = (float)(pitch * Math.PI / 180);
        }
        // ---- where the sun stands
        static Vector3d ToSun(CelestialBody b) { CelestialBody s = KCSuns.StarBodyOf(b); return s != null ? (s.position - b.position).normalized : Vector3d.up; }
        static double SunElev(CelestialBody b, double lat, double lon) { return Math.Asin(Math.Max(-1, Math.Min(1, Vector3d.Dot(b.GetSurfaceNVector(lat, lon), ToSun(b))))) * 180 / Math.PI; }
        static double SunAzimuth(CelestialBody b, double lat, double lon)
        {
            Vector3d up = b.GetSurfaceNVector(lat, lon), n = Vector3d.Exclude(up, b.transform.up).normalized, e = Vector3d.Cross(up, n), s = ToSun(b); return Math.Atan2(Vector3d.Dot(s, e), Vector3d.Dot(s, n)) * 180 / Math.PI;
        }
        // a place with the sun between two heights: 0 anywhere on land, 1 mountains, 2 flat ground, 3 the sea, 4 a coast
        bool Spot(CelestialBody b, double lo, double hi, int kind, out double lat, out double lon)
        {
            lat = lon = 0; double best = -1e18; bool any = false; double deg = 180 / Math.PI / b.Radius;
            for (int i = 0; i < 2500; i++)
            {
                double la = Math.Asin(1.7 * rng.NextDouble() - 0.85) * 180 / Math.PI, lo_ = rng.NextDouble() * 360 - 180, el = SunElev(b, la, lo_); if (el < lo || el > hi) continue;
                double h = b.pqsController != null ? b.TerrainAltitude(la, lo_, true) : 0; if (kind == 3 ? h > -50 : b.ocean && h < 3) continue;
                double s = 0; double r = kind == 2 ? 40 : kind == 1 ? 9000 : kind == 4 ? 12000 : 0;
                if (r > 0) { double mn = 1e18, mx = -1e18; for (int k = 0; k < 8; k++) { double t = b.TerrainAltitude(la + r * deg * Math.Cos(k * 0.785), lo_ + r * deg * Math.Sin(k * 0.785) / Math.Cos(la * Math.PI / 180), true); mn = Math.Min(mn, t); mx = Math.Max(mx, t); } s = kind == 1 ? mx - mn : kind == 2 ? -(Math.Max(mx, h) - Math.Min(mn, h)) : (mn < -5 ? 1 : 0) - Math.Abs(h) / 2000; }
                if (s > best) { best = s; lat = la; lon = lo_; any = true; }
            }
            return any;
        }
        // the craft hangs still above a place (no weight), or is let down onto it
        IEnumerator Put(CelestialBody b, double lat, double lon, double alt, bool land)
        {
            Vessel v = V; if (v == null) yield break; GameSettings.DEBUG_MAX_SETPOSITION_ALTITUDE = 1e13; v.gravityMultiplier = 1; FlightGlobals.fetch.SetVesselPosition(FlightGlobals.Bodies.IndexOf(b), lat, lon, alt, 0, 90, false, land, 0.12);
            if (!land) v.gravityMultiplier = 0; float t0_ = Time.realtimeSinceStartup; while (V != null && V.packed && Time.realtimeSinceStartup - t0_ < 12) yield return null;
            if (!land) { yield return Wait(0.3f); Still(); yield break; }
            t0_ = Time.realtimeSinceStartup; while (V != null && !(V.LandedOrSplashed && V.srfSpeed < 0.3) && Time.realtimeSinceStartup - t0_ < 45) yield return Wait(0.5f);
            R("   put down on " + b.bodyName + " after " + (Time.realtimeSinceStartup - t0_).ToString("0", IC) + " s: " + Where());
        }
        static void Still() { Vessel v = V; if (v == null || v.packed) return; foreach (Part p in v.parts) if (p != null && p.rb != null) { p.rb.velocity = Vector3.zero - (Vector3)Krakensbane.GetFrameVelocity(); p.rb.angularVelocity = Vector3.zero; } }
        IEnumerator WarpTo(double elev, bool below, float most)
        {
            Vessel v = V; if (v == null || TimeWarp.fetch == null) yield break; float s0 = Time.realtimeSinceStartup; float[] r = TimeWarp.fetch.warpRates; double period = Math.Max(3600, Math.Abs(v.mainBody.solarDayLength)); int want = 0;
            for (int i = 0; i < r.Length; i++) if (r[i] <= period / 25) want = i;                      // a day in about half a minute
            TimeWarp.SetRate(want, false); int step = 0; double was = SunElev(v.mainBody, v.latitude, v.longitude);
            while (Time.realtimeSinceStartup - s0 < most) { double e = SunElev(v.mainBody, v.latitude, v.longitude); if (below ? e < elev : e > elev && e >= was) break; was = e; if (++step % 40 == 0 && TimeWarp.CurrentRateIndex < want) TimeWarp.SetRate(want, false); yield return null; }
            TimeWarp.SetRate(0, true); yield return Wait(1.5f); R("   warped (rate " + r[Math.Min(want, r.Length - 1)].ToString("0", IC) + ", reached " + TimeWarp.CurrentRate.ToString("0", IC) + "): " + Where());
        }

        // ================================================================ the way round
        IEnumerator Run()
        {
            phase = "menu"; while (HighLogic.LoadedScene != GameScenes.MAINMENU) yield return Wait(1f);
            yield return Pic("menu", 14f, true); yield return StartCoroutine(Guard("load", Load())); if (!flying) { Finish(); yield break; }
            CheatOptions.NoCrashDamage = CheatOptions.UnbreakableJoints = CheatOptions.IgnoreMaxTemperature = CheatOptions.InfinitePropellant = CheatOptions.InfiniteElectricity = true;
            yield return StartCoroutine(Guard("first look", First()));
            var kinds = new List<KeyValuePair<string, CelestialBody>>(); CelestialBody sea = null, dry = null, bare = null, giant = null, ice = null;
            foreach (KeyValuePair<KCPlanets.Body, CelestialBody> kv in KCProxies.BoundBodies)
            {
                KCPlanets.Body p = kv.Key; if (p.type == 2 || p.type == 4) { if (giant == null || p.ring) giant = kv.Value; } else if (p.atmo > 0 && p.water > 0) sea = sea ?? kv.Value; else if (p.atmo > 0) dry = dry ?? kv.Value; else if (p.type == 1) ice = ice ?? kv.Value; else bare = bare ?? kv.Value;
            }
            R("bound: " + (KCProxies.Bound != null ? KCProxies.Bound.starName : "nothing") + "; sea " + N(sea) + ", dry " + N(dry) + ", bare " + N(bare) + ", ice " + N(ice) + ", giant " + N(giant));
            CelestialBody air = sea ?? dry;
            if (air != null) yield return StartCoroutine(Guard("planet with air", Air(air, true)));
            if (sea != null && dry != null) yield return StartCoroutine(Guard("dry planet", Air(dry, false)));
            if (bare != null || ice != null) yield return StartCoroutine(Guard("airless", Bare(bare ?? ice)));
            if (giant != null) yield return StartCoroutine(Guard("giant", Round(giant, "giant")));
            yield return StartCoroutine(Guard("map", Map())); yield return StartCoroutine(Guard("warp drive", Drive()));
            yield return StartCoroutine(Guard("home", Home())); yield return StartCoroutine(Guard("free camera", Free()));
            phase = "done"; Finish();
        }
        static string N(CelestialBody b) { KCPlanets.Body p = b != null ? KCProxies.BodyOf(b) : null; return p != null ? p.name + " (" + b.bodyName + ")" : "-"; }

        const string TMP = "KCTest_tmp";
        IEnumerator Load()
        {
            string save = NewestSave(); if (save == null) { R("no save found"); yield break; }
            string root = Path.Combine(KSPUtil.ApplicationRootPath, "saves"), tmp = Path.Combine(root, TMP); Directory.CreateDirectory(tmp); foreach (string sub in new[] { "Ships/VAB", "Ships/SPH", "Subassemblies" }) Directory.CreateDirectory(Path.Combine(tmp, sub));
            File.Copy(Path.Combine(root, save + "/persistent.sfs"), Path.Combine(tmp, "persistent.sfs"), true); R("a copy of the save '" + save + "'");
            Game g = GamePersistence.LoadGame("persistent", TMP, true, false); if (g == null) { R("the copy did not load"); yield break; }
            HighLogic.SaveFolder = TMP; g.startScene = GameScenes.SPACECENTER; HighLogic.CurrentGame = g; g.Start();
            float tw = Time.realtimeSinceStartup; while (HighLogic.LoadedScene != GameScenes.SPACECENTER) { if (Time.realtimeSinceStartup - tw > 200) { R("the Space Center never came"); yield break; } yield return Wait(1f); }
            yield return Pic("space_center", 12f);
            int vi = PickVessel(); if (vi < 0) { R("no craft in the save"); yield break; } ProtoVessel pv = HighLogic.CurrentGame.flightState.protoVessels[vi]; R("craft " + vi + ": " + pv.vesselName + ", " + pv.situation);
            GamePersistence.SaveGame("persistent", TMP, SaveMode.OVERWRITE); FlightDriver.StartAndFocusVessel("persistent", vi);
            tw = Time.realtimeSinceStartup; while (!(HighLogic.LoadedScene == GameScenes.FLIGHT && FlightGlobals.ready && V != null)) { if (Time.realtimeSinceStartup - tw > 260) { R("the flight never became ready"); yield break; } yield return Wait(1f); }
            yield return Wait(12f); flying = true; homeBody = FlightGlobals.GetHomeBody();
        }
        IEnumerator First()
        {
            yield return Pic("flight_with_panels", 1f); GameEvents.onHideUI.Fire(); yield return Pic("flight", 2f, true); Cam(120, 55, 60); yield return Pic("flight_down", 2f);
        }

        // ---- a planet with air: from orbit through the clouds to the ground, a day there, quickload, the night
        IEnumerator Air(CelestialBody b, bool full)
        {
            double lat, lon; string t = full ? "air" : "dry"; if (!Spot(b, 28, 62, full ? 4 : 1, out lat, out lon) && !Spot(b, 10, 80, 0, out lat, out lon)) { R("no place found on " + N(b)); yield break; }
            double az = SunAzimuth(b, lat, lon); float depth = (float)Math.Max(3e4, b.atmosphereDepth);
            yield return Put(b, lat, lon, 0.45 * b.Radius, false); Cam(az + 180, 78, 60); yield return Pic(t + "_orbit_down", 9f, true); Cam(az + 180, 22, 60); yield return Pic(t + "_orbit_limb", 2f, true); if (full) { Cam(az, 12, 60); yield return Pic(t + "_orbit_to_sun", 2f); }
            foreach (double h in full ? new[] { 0.9 * depth, 0.35 * depth, 14000, 6500, 2600, 700 } : new[] { 0.35 * depth, 6000, 900 })
            {
                yield return Put(b, lat, lon, h, false); string at = t + "_" + (h / 1000).ToString("0.#", IC) + "km"; Cam(az + 150, 4, 45); yield return Pic(at, h < 3000 ? 7f : 4.5f, h < 3000 || h > 20000); if (full && h < 20000) { Cam(az + 150, 62, 45); yield return Pic(at + "_down", 1.2f); } if (full && h > 2000 && h < 10000) { Cam(az, -35, 45); yield return Pic(at + "_up", 1.2f); }
            }
            // down
            double fl, fo; if (Spot2(b, lat, lon, out fl, out fo)) { lat = fl; lon = fo; } yield return Put(b, lat, lon, 25, true); az = SunAzimuth(b, lat, lon);
            Cam(az + 150, 14, 35); yield return Pic(t + "_ground", 6f, true); Cam(az + 200, 1, 30); yield return Pic(t + "_ground_low", 1.5f, true); Cam(az + 60, 70, 14); yield return Pic(t + "_ground_close", 1.5f, true); Cam(az + 150, -45, 25); yield return Pic(t + "_ground_look_up", 1.5f); Cam(az, 10, 400); yield return Pic(t + "_ground_far", 2f, true);
            if (full) { yield return Quickload(); Cam(az + 150, 14, 35); yield return Pic(t + "_after_quickload", 4f); GameEvents.onHideUI.Fire(); }
            // the evening and the night
            az = SunAzimuth(b, lat, lon); yield return WarpTo(4, true, 75); az = SunAzimuth(b, lat, lon); Cam(az, 3, 40); yield return Pic(t + "_sunset", 2f, true); yield return WarpTo(-3, true, 40); Cam(az, 2, 40); yield return Pic(t + "_dusk", 2f);
            yield return WarpTo(-22, true, 60); Cam(az, -30, 30); yield return Pic(t + "_night_sky", 2f, true); Cam(az + 180, 8, 40); yield return Pic(t + "_night", 1.5f);
            if (full) { yield return WarpTo(20, false, 90); Cam(az + 150, 10, 40); yield return Pic(t + "_morning", 2f); }
        }
        // the flattest ground within 40 km
        bool Spot2(CelestialBody b, double lat, double lon, out double fl, out double fo)
        {
            double deg = 180 / Math.PI / b.Radius, best = 1e18; fl = lat; fo = lon; bool any = false;
            for (int i = 0; i < 900; i++) { double r = 40000 * Math.Sqrt(rng.NextDouble()), a = rng.NextDouble() * 6.2832, la = lat + r * deg * Math.Cos(a), lo = lon + r * deg * Math.Sin(a) / Math.Cos(lat * Math.PI / 180), h = b.TerrainAltitude(la, lo, true); if (b.ocean && h < 8) continue; double mn = h, mx = h; for (int k = 0; k < 6; k++) { double t = b.TerrainAltitude(la + 30 * deg * Math.Cos(k * 1.047), lo + 30 * deg * Math.Sin(k * 1.047) / Math.Cos(la * Math.PI / 180), true); mn = Math.Min(mn, t); mx = Math.Max(mx, t); } if (mx - mn < best) { best = mx - mn; fl = la; fo = lo; any = true; } }
            return any;
        }
        IEnumerator Quickload()
        {
            Vessel v = V; double la = v.latitude, lo = v.longitude, al = v.altitude, rd = v.radarAltitude; Quaternion q = v.srfRelRotation; string was = Where(); uint id = v.persistentId; GamePersistence.SaveGame("kctest_quick", HighLogic.SaveFolder, SaveMode.OVERWRITE); int k = FlightGlobals.Vessels.IndexOf(v); yield return Wait(1f);
            FlightDriver.StartAndFocusVessel("kctest_quick", k); yield return Wait(2f); float tw = Time.realtimeSinceStartup; while (!(HighLogic.LoadedScene == GameScenes.FLIGHT && FlightGlobals.ready && V != null && V != v) && Time.realtimeSinceStartup - tw < 200) yield return null;
            Vessel w = V; if (w == null) { R("   quickload: no craft"); yield break; } double hi = -1e9, dn = 1e9, sp = 0; float s0 = Time.realtimeSinceStartup; while (Time.realtimeSinceStartup - s0 < 9) { if (V != null) { hi = Math.Max(hi, V.altitude); dn = Math.Min(dn, V.altitude); if (!V.packed) sp = Math.Max(sp, V.srfSpeed); } yield return null; }
            double m = Math.PI / 180 * V.mainBody.Radius; R("   quickload: moved " + ((V.latitude - la) * m).ToString("0.00", IC) + " m north, " + ((V.longitude - lo) * m * Math.Cos(la * Math.PI / 180)).ToString("0.00", IC) + " m east, " + (V.altitude - al).ToString("0.00", IC) + " m up (between " + (dn - al).ToString("0.00", IC) + " and " + (hi - al).ToString("0.00", IC) + "), turned " + Quaternion.Angle(q, V.srfRelRotation).ToString("0.0", IC) + " deg, fastest " + sp.ToString("0.00", IC) + " m/s; parts " + V.parts.Count);
            R("     before " + was); R("     after  " + Where()); CheatOptions.NoCrashDamage = CheatOptions.UnbreakableJoints = CheatOptions.IgnoreMaxTemperature = true;
        }
        IEnumerator Bare(CelestialBody b)
        {
            double lat, lon; if (!Spot(b, 14, 40, 0, out lat, out lon)) yield break; double az = SunAzimuth(b, lat, lon);
            yield return Put(b, lat, lon, 0.35 * b.Radius, false); Cam(az + 180, 75, 60); yield return Pic("bare_orbit_down", 7f, true);
            foreach (double h in new[] { 40000.0, 9000, 1500 }) { yield return Put(b, lat, lon, h, false); Cam(az + 130, 12, 45); yield return Pic("bare_" + (h / 1000).ToString("0.#", IC) + "km", 4f, true); Cam(az + 130, 70, 45); yield return Pic("bare_" + (h / 1000).ToString("0.#", IC) + "km_down", 1.5f); }
            double fl, fo; if (Spot2(b, lat, lon, out fl, out fo)) { lat = fl; lon = fo; } yield return Put(b, lat, lon, 20, true); az = SunAzimuth(b, lat, lon); Cam(az + 140, 12, 35); yield return Pic("bare_ground", 6f, true); Cam(az + 200, 1, 30); yield return Pic("bare_ground_low", 1.5f, true); Cam(az + 150, -50, 25); yield return Pic("bare_ground_look_up", 1.5f, true); Cam(az + 60, 65, 12); yield return Pic("bare_ground_close", 1.5f, true);
            // up again: does KSP let go of the ground?
            yield return Put(b, lat, lon, 3000, false); yield return Wait(4f); R("   3 km up: landed " + V.Landed + ", clear to warp " + FlightGlobals.ClearToSave());
        }
        IEnumerator Round(CelestialBody b, string t)
        {
            Vector3d s = ToSun(b); double lat, lon; if (!Spot(b, 20, 55, 0, out lat, out lon)) yield break; double az = SunAzimuth(b, lat, lon);
            yield return Put(b, lat, lon, 1.6 * b.Radius, false); Cam(az + 180, 55, 60); yield return Pic(t + "_near", 8f, true); yield return Put(b, lat, lon, 5 * b.Radius, false); Cam(az + 180, 75, 60); yield return Pic(t + "_far", 6f, true); Cam(az, 60, 60); yield return Pic(t + "_dark_side", 2f);
        }

        // ---- KSP's map, and on outwards
        IEnumerator Map()
        {
            CelestialBody b = V.mainBody; FlightGlobals.fetch.SetShipOrbit(FlightGlobals.Bodies.IndexOf(b), 0.1, b.Radius * 1.8 + b.atmosphereDepth, 20, 0, 0, 0, 0); yield return Wait(4f); GameEvents.onShowUI.Fire(); MapView.EnterMapView(); yield return Pic("map_planet", 3f, true);
            PlanetariumCamera pc = PlanetariumCamera.fetch; pc.SetDistance((float)(b.orbit.semiMajorAxis * 0.05 / ScaledSpace.ScaleFactor)); yield return Pic("map_wide", 2f); pc.SetDistance((float)(4 * b.orbit.semiMajorAxis / ScaledSpace.ScaleFactor)); yield return Pic("map_system", 2f, true);
            float[] r = TimeWarp.fetch.warpRates; TimeWarp.SetRate(r.Length - 1, false); yield return Pic("map_system_warp_a", 3f); yield return Pic("map_system_warp_b", 1.5f); TimeWarp.SetRate(0, true);
            foreach (double d in new[] { 0.3, 20, 2000, 6e4, 2e6, 8e8 }) { KCMap.TestLook(new Picker.Sel(), d); yield return Pic("galaxymap_" + d.ToString("0.#E+0", IC) + "pc", 4.5f, d > 100); }
            int m31 = Find("M 31"); if (m31 >= 0) { KCMap.TestLook(Picker.GalaxySel(m31), 6e4); yield return Pic("galaxymap_M31", 4f, true); }
            KCMap.TestLook(new Picker.Sel(), 0.001); yield return Wait(2f); MapView.ExitMapView(); yield return Pic("map_left", 2f); GameEvents.onHideUI.Fire();
        }

        // ---- the warp drive (a ring's module on the craft's root part, no fuel used)
        IEnumerator Drive()
        {
            Vessel v = V; CelestialBody b = v.mainBody; FlightGlobals.fetch.SetShipOrbit(FlightGlobals.Bodies.IndexOf(b), 0, b.Radius * 2 + b.atmosphereDepth, 10, 0, 0, 0, 0); yield return Wait(4f);
            var d = v.rootPart.AddModule("KCWarpDrive", true) as KCWarpDrive; if (d == null) { R("   no warp module"); yield break; } d.fieldRadius = 60; d.fieldLength = 2; d.spoolTime = 3; d.OnStart(PartModule.StartState.Orbital); GameEvents.onShowUI.Fire();
            CelestialBody to = null; foreach (CelestialBody o in KCProxies.Star != null ? KCProxies.Star.orbitingBodies : new List<CelestialBody>()) if (o != b && KCProxies.BodyOf(o) != null) { to = o; if (o.orbit.semiMajorAxis > b.orbit.semiMajorAxis) break; }
            if (to != null) { FlightGlobals.fetch.SetVesselTarget(to); yield return Leg("planet", 60); }
            int st = -1; for (int i = 0; i < KCCatalog.StarCount; i++) if (KCCatalog.StarName(i).IndexOf("Tau Cet", StringComparison.OrdinalIgnoreCase) >= 0) { st = i; break; } if (st >= 0) { KCTarget.Set(Picker.StarSel(st)); yield return Leg("Tau_Ceti", 200); }
            if (KCProxies.Bound != null) foreach (KeyValuePair<KCPlanets.Body, CelestialBody> kv in KCProxies.BoundBodies) if (kv.Key.parent == null && kv.Key.type != 2) { yield return Put(kv.Value, 10, 0, kv.Value.Radius * 0.6, false); Cam(200, 60, 60); yield return Pic("arrived_" + kv.Value.bodyName, 7f, true); break; }
            int g = Find("NGC 1300"); if (g >= 0) { FlightGlobals.fetch.SetShipOrbit(FlightGlobals.Bodies.IndexOf(V.mainBody), 0, V.mainBody.Radius * 3 + V.mainBody.atmosphereDepth, 10, 0, 0, 0, 0); yield return Wait(3f); KCTarget.Set(Picker.GalaxySel(g)); yield return Leg("leaving_the_star", 5); yield return StartCoroutine(Guard("between the stars", Years())); yield return Leg("NGC_1300", 200); }
            GameEvents.onHideUI.Fire(); KCTarget.Clear(); phase = "after the warp drive";
        }
        IEnumerator Leg(string name, float most)
        {
            Cam(30, 10, 45); KCWarp.Toggle(V); yield return Pic("warp_" + name + "_spool", 2f); float s0 = Time.realtimeSinceStartup; int n = 0; double fast = 0; while (KCWarp.State == KCWarp.Phase.Spool && Time.realtimeSinceStartup - s0 < 15) yield return null; s0 = Time.realtimeSinceStartup;
            if (KCWarp.State == KCWarp.Phase.Off) { R("   the drive did not start: " + KCWarp.Note); yield break; }
            while (KCWarp.State != KCWarp.Phase.Off && Time.realtimeSinceStartup - s0 < most) { fast = Math.Max(fast, KCWarp.Speed); if (n < 4 && Time.realtimeSinceStartup - s0 > new[] { 0.6f, 4f, 9f, 18f }[n]) { n++; yield return Pic("warp_" + name + "_" + n, 0f, n == 2); } yield return null; }
            R("   " + name + ": " + (KCWarp.State == KCWarp.Phase.Off ? "arrived" : "still going") + " after " + (Time.realtimeSinceStartup - s0).ToString("0", IC) + " s, fastest " + fast.ToString("0.###E+0", IC) + " pc/s; " + KCWarp.Note + "; " + Where() + (KCProxies.CruiseOn ? ", cruise" : "") + ", bound " + (KCProxies.Bound != null ? KCProxies.Bound.starName : "nothing")); if (KCWarp.State != KCWarp.Phase.Off) KCWarp.Toggle(V); yield return Pic("warp_" + name + "_out", 3f, true);
        }

        // ---- between the stars: millennia in seconds
        IEnumerator Years()
        {
            yield return Wait(1f); if (!KCProxies.CruiseOn) { R("   not between the stars"); yield break; } Cam(40, 20, 60); GameEvents.onShowUI.Fire(); yield return Pic("cruise", 3f, true); GameEvents.onHideUI.Fire();
            foreach (double q in new[] { 1e2, 1e4, 1e6 }) { KCTime.Rate = q * KCNav.YEAR; yield return Wait(1.5f); yield return Burst("clock_" + q.ToString("0E+0", IC), 3, 0.25f); R("   clock " + q.ToString("0E+0", IC) + " years a second: year " + KCTime.Years.ToString("0", IC) + ", " + KCProxies.CruiseInfo + ", fps " + (1f / Mathf.Max(1e-4f, Time.smoothDeltaTime)).ToString("0", IC)); }
            KCTime.Rate = 0; yield return Pic("cruise_after", 1.5f);
        }

        // ---- the home system: Earth by day and night, and the ground KSP and its mods make there
        IEnumerator Home()
        {
            CelestialBody e = homeBody; double lat, lon; FlightGlobals.fetch.SetShipOrbit(FlightGlobals.Bodies.IndexOf(e), 0, e.Radius + 4e5, 28, 0, 0, 0, 0); yield return Wait(8f); if (Spot(e, 25, 60, 0, out lat, out lon)) { yield return Put(e, lat, lon, 4e5, false); Cam(SunAzimuth(e, lat, lon) + 180, 35, 60); yield return Pic("earth_orbit", 8f, true); yield return Put(e, lat, lon, 9000, false); Cam(SunAzimuth(e, lat, lon) + 150, 3, 45); yield return Pic("earth_9km", 8f, true); }
            if (Spot(e, -60, -30, 0, out lat, out lon)) { yield return Put(e, lat, lon, 4e5, false); Cam(0, 20, 60); yield return Pic("earth_night_orbit", 6f, true); }
            GameEvents.onShowUI.Fire(); MapView.EnterMapView(); yield return Pic("map_home", 3f); MapView.ExitMapView(); yield return Wait(1f); GameEvents.onHideUI.Fire();
        }

        // ---- the free camera
        IEnumerator Free()
        {
            if (!KCCam.TestActivate()) { R("   the free camera did not start"); yield break; } CelestialBody e = homeBody, sun = Planetarium.fetch.Sun; Vector3d sd = (sun.position - e.position).normalized, side = Vector3d.Cross(sd, Vector3d.up).normalized;
            yield return At("free_earth", e.position + (sd * 0.6 + side).normalized * 4e7, e.position); yield return At("free_sun", sun.position + side * 3e9, sun.position); yield return AtPc("free_sol_5pc", new Vector3d(3, -2, 3.4), Vector3d.zero);
            int mw = KCCatalog.MilkyWay; if (mw >= 0) { Vector3d c = KCCatalog.DsoPc(mw); yield return AtPc("free_milky_way", c - c.normalized * 3.2 * KCCatalog.DRadius[mw] + new Vector3d(0, 0, 2.2 * KCCatalog.DRadius[mw]), c, 8f); yield return AtPc("free_in_the_disk", c * 0.35, c, 6f); }
            foreach (string g in new[] { "M 31", "M 104", "LMC", "M 87", "M 42" }) { int i = Find(g); if (i < 0) { R("   " + g + " not found"); continue; } Vector3d p = KCCatalog.DsoPc(i), d = -p.normalized; yield return AtPc("free_" + Safe(g), p + d * 3.3 * KCCatalog.DRadius[i], p, 7f); }
            yield return AtPc("free_deep", new Vector3d(3e7, 2e7, -3.4e7), new Vector3d(9e7, 6e7, -1e8), 6f); KCCam.TestDeactivate(); yield return Pic("back_at_the_craft", 4f);
        }
        IEnumerator At(string name, Vector3d world, Vector3d look, float settle = 5f) { KCCam.TestPose(world, Look(world, look)); yield return Pic(name, settle, true); }
        IEnumerator AtPc(string name, Vector3d pc, Vector3d look, float settle = 5f) { Vector3d w = KCCatalog.PcToWorld(pc), l = KCCatalog.PcToWorld(look); KCCam.TestPose(w, Look(w, l)); yield return Pic(name, settle, true); }

        // the craft that was flown last, if it has a crew or a probe core and is not on an EVA
        static int PickVessel()
        {
            var vs = HighLogic.CurrentGame.flightState.protoVessels; int a = HighLogic.CurrentGame.flightState.activeVesselIdx; Func<ProtoVessel, bool> good = p => p.vesselType != VesselType.SpaceObject && p.vesselType != VesselType.Flag && p.vesselType != VesselType.EVA && p.vesselType != VesselType.Debris && p.protoPartSnapshots.Count > 1;
            if (a >= 0 && a < vs.Count && good(vs[a])) return a; for (int i = 0; i < vs.Count; i++) if (good(vs[i])) return i; return -1;
        }
        static Quaternion Look(Vector3d from, Vector3d to)
        {
            Vector3d d = (to - from).normalized; Vector3 up = Mathf.Abs((float)Vector3d.Dot(d, Vector3d.up)) > 0.95f ? Vector3.forward : Vector3.up; return Quaternion.LookRotation((Vector3)d, up);
        }
        static int Find(string name)
        {
            string k = Norm(name);
            for (int i = 0; i < KCCatalog.DsoCount; i++)
                foreach (string a in KCCatalog.Aliases(KCCatalog.DsoName(i))) if (Norm(a) == k) return i;
            return -1;
        }
        static string Norm(string s) { var b = new System.Text.StringBuilder(); foreach (char ch in s) if (char.IsLetterOrDigit(ch)) b.Append(char.ToLowerInvariant(ch)); return b.ToString(); }
        static string Safe(string s) { var b = new System.Text.StringBuilder(); foreach (char ch in s) b.Append(char.IsLetterOrDigit(ch) ? ch : '_'); return b.ToString(); }
        static string NewestSave()
        {
            string root = Path.Combine(KSPUtil.ApplicationRootPath, "saves"); string best = null; DateTime bt = DateTime.MinValue;
            if (!Directory.Exists(root)) return null;
            foreach (string d in Directory.GetDirectories(root))
            {
                string n = Path.GetFileName(d);
                if (n == TMP || n == "KCTest_tmp" || n == "training" || n == "scenarios" || n == "missions") continue;
                string f = Path.Combine(d, "persistent.sfs");
                if (File.Exists(f) && File.GetLastWriteTime(f) > bt) { bt = File.GetLastWriteTime(f); best = n; }
            }
            return best;
        }
        bool finished;
        void Finish()
        {
            if (finished) return; finished = true;
            R("finished: " + shotN + " images, " + nErr + " errors/exceptions, " + nWarn + " warnings");
            var top = new List<KeyValuePair<string, int>>(seen); top.Sort((x, y) => y.Value.CompareTo(x.Value));
            for (int i = 0; i < Math.Min(25, top.Count); i++)
            {
                string fp; firstPhase.TryGetValue(top[i].Key, out fp);
                R("  " + top[i].Value + "x (first in " + fp + ") " + top[i].Key.Replace("\n", " ").Substring(0, Math.Min(220, top[i].Key.Length)));
            }
            try { frames.Flush(); frames.Close(); errors.Close(); report.Close(); } catch { }
            frames = null; report = null;
            Application.logMessageReceived -= OnLog;
            try { string tmp = Path.Combine(KSPUtil.ApplicationRootPath, "saves/" + TMP); if (Directory.Exists(tmp)) Directory.Delete(tmp, true); } catch (Exception) { }
            Application.Quit();
        }
    }
}
