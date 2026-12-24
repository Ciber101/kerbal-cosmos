// KerbalCosmos: places. Every star, planet and galaxy selected in Free camera is recorded with its exact position (equatorial pc:
// grid origin + local offset), written to GameData/KerbalCosmos/PluginData/places.cfg at once (a crash loses
// nothing). Favourites get their own names. Alt+P: search by name, Go flies Free camera there (a planet: to its star, then
// the planet is selected and flown to as soon as its system is in view). Procedural names are hashes: a place can only
// be found again from this list, never from the name alone.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEngine;

namespace KerbalCosmos
{
    [KSPAddon(KSPAddon.Startup.Flight, false)]
    public class KCPlaces : MonoBehaviour
    {
        public class Place
        {
            public string name, kind, planet, when;
            public Vector3d origin, local;
            public double stop, turn; public KCTime.Path path;                               // a star: how it moves (else its place is carried on)
            public bool fav;
            /// <summary>Where it is now, pc from the Sun.</summary>
            public void Now(out Vector3d O, out Vector3d l) { if (path.ok) path.At(KCTime.Years, out O, out l); else KCTime.Carry(origin, local, turn, out O, out l); }
        }
        static readonly List<Place> list = new List<Place>();
        static bool loaded; public static List<Place> All { get { Load(); return list; } }
        static readonly CultureInfo IC = CultureInfo.InvariantCulture;
        const double AU = 1.495978707e11;
        static string File_ { get { return Path.Combine(KSPUtil.ApplicationRootPath, "GameData/KerbalCosmos/PluginData/places.cfg"); } }

        static void Load()
        {
            if (loaded) return; loaded = true;
            try
            {
                if (!File.Exists(File_) && File.Exists(File_ + ".tmp")) File.Move(File_ + ".tmp", File_);      // (the game ended in the middle of writing it)
                if (!File.Exists(File_)) return;
                ConfigNode root = ConfigNode.Load(File_); ConfigNode n = root != null ? root.GetNode("KC_PLACES") : null; if (n == null) return;
                foreach (ConfigNode p in n.GetNodes("PLACE"))
                {
                    try
                    {
                        list.Add(new Place
                        {
                            name = p.GetValue("name"), kind = p.GetValue("kind") ?? "", planet = p.HasValue("planet") ? p.GetValue("planet") : null, when = p.GetValue("when") ?? "",
                            origin = V(p.GetValue("origin")), local = V(p.GetValue("local")), stop = D(p.GetValue("stop")), turn = D(p.GetValue("turn")), path = KCTime.Path.Load(p.GetNode("PATH")), fav = p.GetValue("fav") == "True"
                        });
                    }
                    catch (Exception) { }
                }
                Debug.Log("[KerbalCosmos.Places] " + list.Count + " places loaded");
            }
            catch (Exception e) { Debug.LogError("[KerbalCosmos.Places] load: " + e.Message); }
        }
        static void Save()
        {
            try
            {
                var root = new ConfigNode(); ConfigNode n = root.AddNode("KC_PLACES");
                foreach (Place p in list)
                {
                    ConfigNode q = n.AddNode("PLACE");
                    q.AddValue("name", p.name); q.AddValue("kind", p.kind); if (p.planet != null) q.AddValue("planet", p.planet); q.AddValue("when", p.when);
                    q.AddValue("origin", S(p.origin)); q.AddValue("local", S(p.local)); q.AddValue("stop", p.stop.ToString("R", IC)); q.AddValue("turn", p.turn.ToString("R", IC)); q.AddValue("fav", p.fav.ToString()); if (p.path.ok) p.path.Save(q.AddNode("PATH"));
                }
                string tmp = File_ + ".tmp";
                root.Save(tmp);
                if (File.Exists(File_)) File.Delete(File_);
                File.Move(tmp, File_);
            }
            catch (Exception e) { Debug.LogError("[KerbalCosmos.Places] save: " + e.Message); }
        }
        static string S(Vector3d v) { return v.x.ToString("R", IC) + "," + v.y.ToString("R", IC) + "," + v.z.ToString("R", IC); }
        static Vector3d V(string s) { string[] p = s.Split(','); return new Vector3d(double.Parse(p[0], IC), double.Parse(p[1], IC), double.Parse(p[2], IC)); }
        static double D(string s) { double d; return s != null && double.TryParse(s, NumberStyles.Float, IC, out d) ? d : 0; }
        static bool SamePos(Place a, Place b) { return ((a.origin - b.origin) + (a.local - b.local)).magnitude < 1e-7; }

        /// <summary>A selection (Picker): to the top of the recent list.</summary>
        public static void Record(Place p)
        {
            Load();
            if (p == null || string.IsNullOrEmpty(p.name)) return;
            p.when = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
            int at = list.FindIndex(q => q.name == p.name && q.planet == p.planet && SamePos(q, p));
            if (at >= 0) { Place old = list[at]; list.RemoveAt(at); p.fav = old.fav; if (old.fav) p.name = old.name; }
            list.Insert(0, p);
            int recent = 0;
            for (int i = 0; i < list.Count; i++) if (!list[i].fav && ++recent > 300) { list.RemoveAt(i); i--; }
            Save();
        }

        static string pendingPlanet; static float pendingUntil, nextTry;
        public static void Go(Place p)
        {
            if (!KCCam.Active) { ScreenMessages.PostScreenMessage("Press " + KCKeys.Name(KCKeys.Camera) + " (the free camera) first, then Go", 4f); return; }
            Place t = p;
            if (!t.path.ok)                                                                    // a place of an older version at a star that a saved game keeps
            {
                string at = p.planet ?? p.name; var l0 = new List<KCPlanets.Sys>(KCProxies.Kept); if (KCProxies.Bound != null) l0.Add(KCProxies.Bound);
                foreach (KCPlanets.Sys s in l0) if (at == s.starName || at.StartsWith(s.starName + " ", StringComparison.Ordinal)) t.path = s == KCProxies.Bound ? KCProxies.BoundPath : s.path;
            }
            KCCam.GoToRel(() => { Vector3d o, l; t.Now(out o, out l); return KCCam.RelFromLocalPc((o - KCCam.OriginPc) + l); }, p.planet != null ? Math.Max(p.stop, 3 * AU) : p.stop, p.name);
            pendingPlanet = p.planet; pendingUntil = Time.unscaledTime + 180f;
            Debug.Log("[KerbalCosmos.Places] go to " + p.name + (p.planet != null ? " (planet " + p.planet + ")" : ""));
        }

        // ---- the window (Alt+P)
        bool show, uiHidden; Rect win = new Rect(-1, 300, 430, 360); Vector2 scroll; string search = "", saveName = "", autoName = ""; bool locked;
        void Awake() { Load(); GameEvents.onHideUI.Add(OnHide); GameEvents.onShowUI.Add(OnShow); }
        void OnDestroy() { GameEvents.onHideUI.Remove(OnHide); GameEvents.onShowUI.Remove(OnShow); Unlock(); }
        void OnHide() { uiHidden = true; } void OnShow() { uiHidden = false; }
        void Unlock() { if (locked) { locked = false; KCCam.TypingLock = false; InputLockManager.RemoveControlLock("KCPlaces"); } }

        void Update()
        {
            bool alt = Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt);
            if (alt && Input.GetKeyDown(KCKeys.Places) && !locked) { show = !show; if (show) { Place c; saveName = autoName = Picker.CurrentPlace(out c) ? c.name : ""; } else Unlock(); }
            if (pendingPlanet != null)
            {
                if (Time.unscaledTime > pendingUntil || !KCCam.Active) pendingPlanet = null;
                else if (Time.unscaledTime > nextTry) { nextTry = Time.unscaledTime + 0.5f; if (Picker.SelectPlanetNamed(pendingPlanet)) pendingPlanet = null; }
            }
        }

        void OnGUI()
        {
            if (!show || uiHidden) { Unlock(); return; }
            KCGui.Begin(); if (win.x < 0) win.x = KCGui.W - win.width - 10;                               // the right edge, out of the way of the view
            // the name box follows the selection until you type your own name
            if (Event.current.type == EventType.Layout)
            {
                Place c; string cur = Picker.CurrentPlace(out c) ? c.name : "";
                if ((saveName ?? "") == autoName && GUI.GetNameOfFocusedControl() != "kcPlaceName") saveName = cur;
                autoName = cur;
            }
            win = GUILayout.Window(0x5E0F3, win, Win, "Places (" + KCKeys.AltName(KCKeys.Places) + ")");
            win.x = Mathf.Clamp(win.x, 60 - win.width, KCGui.W - 60); win.y = Mathf.Clamp(win.y, 0, KCGui.H - 60); KCGui.AddK(win);
            // typing in the boxes must not fly the camera or work the craft
            string f = GUI.GetNameOfFocusedControl();
            bool typing = f == "kcPlaceSearch" || f == "kcPlaceName";
            if (typing && !locked) { locked = true; KCCam.TypingLock = true; InputLockManager.SetControlLock(ControlTypes.All, "KCPlaces"); }
            else if (!typing) Unlock();
        }

        void Win(int id)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label("Search", GUILayout.Width(50));
            GUI.SetNextControlName("kcPlaceSearch"); search = GUILayout.TextField(search ?? "");
            if (GUILayout.Button("x", GUILayout.Width(22))) { search = ""; GUI.FocusControl(null); }
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            GUI.SetNextControlName("kcPlaceName"); saveName = GUILayout.TextField(saveName ?? "", GUILayout.Width(300));
            if (GUILayout.Button("★ Save selection"))
            {
                Place c;
                if (Picker.CurrentPlace(out c))
                {
                    if (!string.IsNullOrEmpty(saveName)) c.name = saveName;
                    c.fav = true; c.when = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
                    list.RemoveAll(q => !q.fav && q.planet == c.planet && SamePos(q, c));             // the same place from the recent list
                    list.Insert(0, c); Save();
                    ScreenMessages.PostScreenMessage("Saved: " + c.name, 3f); GUI.FocusControl(null);
                }
                else ScreenMessages.PostScreenMessage("Select a star, planet or galaxy first (free camera, click it)", 4f);
            }
            GUILayout.EndHorizontal();
            GUILayout.Label("Everything you select is kept here, also after a crash. ★ = saved under your own name.");
            scroll = GUILayout.BeginScrollView(scroll);
            string s = (search ?? "").Trim().ToLowerInvariant();
            int shown = 0; Place remove = null, star = null, go = null;
            for (int pass = 0; pass < 2; pass++)
                foreach (Place p in list)
                {
                    if ((pass == 0) != p.fav) continue;
                    if (s.Length > 0 && (p.name ?? "").ToLowerInvariant().IndexOf(s, StringComparison.Ordinal) < 0 && (p.kind ?? "").ToLowerInvariant().IndexOf(s, StringComparison.Ordinal) < 0) continue;
                    if (++shown > 200) break;
                    GUILayout.BeginHorizontal();
                    GUILayout.Label((p.fav ? "★ " : "") + p.name + "  (" + p.kind + ")\n" + p.when, GUILayout.Width(300));
                    if (GUILayout.Button("Go", GUILayout.Width(40))) go = p;
                    if (GUILayout.Button(p.fav ? "un★" : "★", GUILayout.Width(40))) star = p;
                    if (GUILayout.Button("x", GUILayout.Width(22))) remove = p;
                    GUILayout.EndHorizontal();
                }
            if (shown == 0) GUILayout.Label(list.Count == 0 ? "Nothing yet: select something with the free camera." : "No match.");
            GUILayout.EndScrollView();
            if (go != null) Go(go);
            if (star != null) { star.fav = !star.fav; Save(); }
            if (remove != null) { list.Remove(remove); Save(); }
            GUI.DragWindow();
        }
    }
}
