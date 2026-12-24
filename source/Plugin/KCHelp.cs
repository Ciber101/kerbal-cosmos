// KerbalCosmos: help and settings, a button in KSP's own toolbar. Also the one hint for new players, and a word when the star data is missing.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using HarmonyLib;
using KSP.UI.Screens;
using UnityEngine;

namespace KerbalCosmos
{
    [KSPAddon(KSPAddon.Startup.MainMenu, true)]
    public class KCHelp : MonoBehaviour
    {
        const string LOCK = "KCHelp"; const float WIDE = 520; static readonly CultureInfo CI = CultureInfo.InvariantCulture;
        ApplicationLauncherButton button; Texture2D icon; bool show, hidden, locked, hint, wasFlight; Rect win = new Rect(-1, 70, WIDE, 10); int tab; Vector2 scroll; string waitKey; float hintAt;
        GUIStyle text, head, small, bad; string help, warn; static readonly string[] Tabs = { "Help", "Picture", "Keys" };

        void Awake()
        {
            DontDestroyOnLoad(gameObject); KCSet.LoadKeys(); icon = Icon(); GameEvents.onGUIApplicationLauncherReady.Add(Add); GameEvents.onHideUI.Add(Hide); GameEvents.onShowUI.Add(Unhide); GameEvents.onGameSceneSwitchRequested.Add(Leave); if (ApplicationLauncher.Ready) Add();
            // KSP uses F7 too (next action set). Pressing it for the free camera must not change what the craft's keys do.
            try { new Harmony("KerbalCosmos.Help").Patch(AccessTools.Method(typeof(ActionGroupsApp), "SelectNext"), new HarmonyMethod(typeof(KCHelp), "NotOurKey")); new Harmony("KerbalCosmos.Help").Patch(AccessTools.Method(typeof(ActionGroupsApp), "SelectPrev"), new HarmonyMethod(typeof(KCHelp), "NotOurKey")); }
            catch (Exception e) { Debug.LogWarning("[KerbalCosmos.Help] action set keys: " + e.Message); }
        }
        static bool NotOurKey() { return !Input.GetKeyDown(KCKeys.Camera); }
        void OnDestroy() { GameEvents.onGUIApplicationLauncherReady.Remove(Add); GameEvents.onHideUI.Remove(Hide); GameEvents.onShowUI.Remove(Unhide); GameEvents.onGameSceneSwitchRequested.Remove(Leave); if (button != null) ApplicationLauncher.Instance.RemoveModApplication(button); }
        void Add()
        {
            if (button != null || ApplicationLauncher.Instance == null) return;
            button = ApplicationLauncher.Instance.AddModApplication(() => { show = true; }, () => { show = false; }, null, null, null, null, ApplicationLauncher.AppScenes.SPACECENTER | ApplicationLauncher.AppScenes.FLIGHT | ApplicationLauncher.AppScenes.MAPVIEW | ApplicationLauncher.AppScenes.TRACKSTATION, icon);
        }
        void Hide() { hidden = true; } void Unhide() { hidden = false; }
        void Leave(GameEvents.FromToAction<GameScenes, GameScenes> a) { Close(); hint = false; }
        void Close() { show = false; waitKey = null; if (button != null) button.SetFalse(false); Unlock(); KCSet.Save(true); }
        void Unlock() { if (locked) { locked = false; InputLockManager.RemoveControlLock(LOCK); } }

        void Update()
        {
            KCSet.Save(false); bool flight = HighLogic.LoadedSceneIsFlight && FlightGlobals.ready;
            if (flight && !wasFlight) { hintAt = Time.unscaledTime + 4f; warn = KCCatalog.StarCount == 0 ? "The star data is missing: no real stars, galaxies and nebulae. Close KSP and start the setup of Kerbal Cosmos (choose Update)." : null; hint = warn != null || KCSet.Get("kcHintSeen") == null; } wasFlight = flight; if (hint && flight && KCGui.Loading) hintAt = Time.unscaledTime + 3f;   // not over the loading picture
            // the mouse on our windows does not work the craft or the buildings behind them
            bool over = (show || hint && flight) && !hidden && (waitKey != null || over_); if (over != locked) { if (over) { locked = true; InputLockManager.SetControlLock(ControlTypes.All, LOCK); } else Unlock(); }
        }
        bool over_;

        static GUIStyle St(GUIStyle from, int size, Color c, bool bold) { var s = new GUIStyle(from) { fontSize = size, wordWrap = true, richText = true, fontStyle = bold ? FontStyle.Bold : FontStyle.Normal }; s.normal.textColor = c; return s; }
        void OnGUI()
        {
            bool h = hint && wasFlight && Time.unscaledTime > hintAt && !show; if (hidden || !show && !h) { over_ = false; return; }
            if (text == null) { text = St(GUI.skin.label, 13, new Color(0.88f, 0.94f, 1f), false); head = St(GUI.skin.label, 14, new Color(1f, 0.92f, 0.6f), true); small = St(GUI.skin.label, 11, new Color(0.7f, 0.8f, 0.88f), false); bad = St(GUI.skin.label, 12, new Color(1f, 0.6f, 0.45f), false); }
            KCGui.Begin(); Rect r;
            if (h) r = GUILayout.Window(0x5E0FA, new Rect((KCGui.W - 440) / 2, 90, 440, 10), Hint, "Kerbal Cosmos");
            else
            {   // (its height is found anew only while no button is held: while it is dragged Unity gives back what was asked for, and it folded up at every step)
                if (win.x < 0) win.x = KCGui.W - WIDE - 60; if (Event.current.type == EventType.Layout && !Input.GetMouseButton(0)) win.height = 10; win = GUILayout.Window(0x5E0F9, win, Win, "Kerbal Cosmos"); win.x = Mathf.Clamp(win.x, 0, Mathf.Max(0, KCGui.W - win.width)); win.y = Mathf.Clamp(win.y, 0, Mathf.Max(0, KCGui.H - 80)); r = win;
            }
            KCGui.AddK(r); if (Event.current.type == EventType.Repaint) over_ = r.Contains(Event.current.mousePosition);
        }
        void Hint(int id)
        {
            if (warn != null) GUILayout.Label(warn, bad);
            else GUILayout.Label("Press <b>" + KCKeys.Name(KCKeys.Camera) + "</b> to leave your craft and fly to any star you see. Click a star, planet or galaxy, then press <b>G</b> to go there. <b>" + KCKeys.Name(KCKeys.Camera) + "</b> again brings you back.\n\nEverything else is behind the galaxy button in the toolbar.", text);
            GUILayout.BeginHorizontal(); if (warn == null && GUILayout.Button("Show me all keys")) { Seen(); tab = 0; if (button != null) button.SetTrue(true); else show = true; } if (GUILayout.Button("OK")) Seen(); GUILayout.EndHorizontal();
        }
        void Seen() { hint = over_ = false; if (warn == null) { KCSet.Put("kcHintSeen", "true"); KCSet.Save(true); } }

        void Win(int id)
        {
            tab = GUILayout.Toolbar(tab, Tabs); float high = Mathf.Min(470, KCGui.H - 190); scroll = GUILayout.BeginScrollView(scroll, GUILayout.Height(Mathf.Max(140, high)));
            if (tab == 0) Help(); else if (tab == 1) Picture(); else Keys(); GUILayout.EndScrollView();
            GUILayout.BeginHorizontal(); GUILayout.Label(tab == 0 ? "Drag this window by its title." : "Saved at once, and kept when Kerbal Cosmos is updated.", small); if (GUILayout.Button("Close", GUILayout.Width(80))) Close(); GUILayout.EndHorizontal(); GUI.DragWindow(new Rect(0, 0, 10000, 20));
        }

        // ================================================================ help
        void Line(string key, string what) { GUILayout.BeginHorizontal(); GUILayout.Label("<b>" + key + "</b>", text, GUILayout.Width(130)); GUILayout.Label(what, text); GUILayout.EndHorizontal(); }
        void Help()
        {
            if (KCCatalog.StarCount == 0) GUILayout.Label("The star data is missing: no real stars, galaxies and nebulae. Close KSP and start the setup of Kerbal Cosmos (choose Update).", bad);
            string cam = KCKeys.Name(KCKeys.Camera);
            GUILayout.Label("The free camera", head);
            Line(cam, "leaves your craft, and brings you back to it"); Line("W S  A D  R F", "fly.  Q E roll, left mouse looks around, right mouse goes round what is selected"); Line("Mouse wheel", "speed (from metres to millions of light years a second), with Alt: zoom"); Line("Enter", "find anything by its name: planets, stars, nebulae, galaxies");
            Line("Click, then G", "select something and go there (Shift+G: down to the ground of a planet)"); Line("K", "shows all keys of the free camera"); Line(KCKeys.AltName(KCKeys.Orbit), "puts your craft into orbit around what is selected"); Line(KCKeys.AltName(KCKeys.Jump), "takes your craft along on a flight there, without fuel");
            GUILayout.Label("Flying there yourself", head);
            Line("Warp Ring", "parts for a drive faster than light (Engines). Set a target, then " + KCKeys.AltName(KCKeys.Jump) + " or the button on its panel; the throttle keys set the speed. The whole ship has to fit into the field of its rings."); Line("Map (M)", "zoom out past the planets: it becomes a map of the galaxy, then of the universe. Click a star or galaxy to make it your target and plan a burn. It shows the highest and lowest point of your way round the galaxy, and what a burn will change."); Line("Universe clock", "between the stars, bottom left: lets up to a billion years a second pass, and stays where you stop it. Your engines work meanwhile. Also Shift + . and Shift + ,");
            GUILayout.Label("Your craft", head);
            Line(KCKeys.AltName(KCKeys.Fleet), "all craft at all stars, and a way to fly any of them"); Line(KCKeys.AltName(KCKeys.Places), "places you have been to"); GUILayout.Label("KSP holds the planets of one other star at a time. Craft you leave at another star wait there in your saved game.", small);
        }

        // ================================================================ settings
        void Slide(string name, string key, float usual, float lo, float hi, Func<float> get, Action<float> set)
        {
            GUILayout.BeginHorizontal(); GUILayout.Label(name, text, GUILayout.Width(190)); float v = get(), n = Mathf.Round(GUILayout.HorizontalSlider(v, lo, hi, GUILayout.ExpandWidth(true)) * 100) / 100; GUILayout.Label((v / usual * 100).ToString("0", CI) + " %", text, GUILayout.Width(52));
            if (Mathf.Abs(n - v) > 0.006f) { set(n); KCSet.Put(key, n); } GUI.enabled = KCSet.Own(key); if (GUILayout.Button("Reset", GUILayout.Width(54))) { set(usual); KCSet.Put(key, null); } GUI.enabled = true; GUILayout.EndHorizontal();
        }
        void Tick(string name, string key, ref bool v) { bool n = GUILayout.Toggle(v, " " + name); if (n != v) { v = n; KCSet.Put(key, n ? "true" : "false"); } }
        void Choice(string name, string key, string usual, string[] values, string[] names)
        {
            string now = (KCSet.Get(key) ?? usual).Trim(); int at = Array.IndexOf(values, now); GUILayout.BeginHorizontal(); GUILayout.Label(name, text, GUILayout.Width(190)); int n = GUILayout.Toolbar(at, names); if (n != at && n >= 0) KCSet.Put(key, values[n]); GUILayout.EndHorizontal();
        }
        void Picture()
        {
            GUILayout.Label("Brightness of the sky", head);
            Slide("Stars", "kcStarGain", 1, 0.2f, 3, () => KCStars.Gain, v => KCStars.Gain = v); Slide("Galaxies and the Milky Way", "kcGalaxyGain", 1, 0.2f, 3, () => KCGalaxies.GalaxyGain, v => KCGalaxies.GalaxyGain = v); Slide("Nebulae", "kcNebulaGain", 1, 0.2f, 3, () => KCGalaxies.NebulaGain, v => KCGalaxies.NebulaGain = v); Slide("Glow around bright things", "kcBloomStrength", 0.12f, 0, 0.36f, () => KCStars.BloomStrength, v => KCStars.BloomStrength = v);
            GUILayout.Space(6); Tick("The eye gets used to bright light (fewer stars beside a sunlit planet)", "kcEyeAdaptation", ref KCStars.EyeAdaptation); Tick("The eye gets used to the dark (far away from big galaxies)", "kcDarkAdaptation", ref KCGalaxyPoints.DarkAdaptation);
            GUILayout.Label("Detail, from the next start of KSP on", head);
            Choice("Planets from orbit", "kcPlanetMapSize", "2048", new[] { "1024", "2048", "4096" }, new[] { "Low", "Normal", "High" }); Choice("Ground under your feet", "kcGroundPictureSize", "0", new[] { "1024", "2048", "4096", "0" }, new[] { "Low", "Normal", "High", "Automatic" });
            GUILayout.Label("High needs more graphics memory (6 GB or more). Career options are in KSP's difficulty settings, page Kerbal Cosmos. All other settings are explained in GameData/KerbalCosmos/Settings.cfg.", small);
        }
        void KeyLine(string name, string key, KeyCode usual, ref KeyCode k, bool alt)
        {
            GUILayout.BeginHorizontal(); GUILayout.Label(name, text, GUILayout.Width(250)); bool w = waitKey == key; if (GUILayout.Button(w ? "press a key (Esc: no change)" : alt ? KCKeys.AltName(k) : KCKeys.Name(k))) waitKey = w ? null : key; GUI.enabled = k != usual; if (GUILayout.Button("Reset", GUILayout.Width(54))) { k = usual; KCSet.Put(key, null); waitKey = null; } GUI.enabled = true; GUILayout.EndHorizontal();
            Event e = Event.current; if (w && e.type == EventType.KeyDown && e.keyCode != KeyCode.None && e.keyCode != KeyCode.LeftAlt && e.keyCode != KeyCode.RightAlt && e.keyCode != KeyCode.LeftShift && e.keyCode != KeyCode.RightShift && e.keyCode != KeyCode.LeftControl && e.keyCode != KeyCode.RightControl) { waitKey = null; if (e.keyCode != KeyCode.Escape) { k = e.keyCode; KCSet.Put(key, k.ToString()); clash = null; } e.Use(); }
        }
        string clash;
        void Keys()
        {
            GUILayout.Label("Click a key to change it", head);
            KeyLine("Free camera", "kcKeyCamera", KeyCode.F7, ref KCKeys.Camera, false); KeyLine("Craft into orbit at the camera", "kcKeyOrbit", KeyCode.O, ref KCKeys.Orbit, true); KeyLine("Warp drive, or take the craft along", "kcKeyJump", KeyCode.J, ref KCKeys.Jump, true); KeyLine("Places", "kcKeyPlaces", KeyCode.P, ref KCKeys.Places, true); KeyLine("All craft at all stars", "kcKeyCraft", KeyCode.K, ref KCKeys.Fleet, true);
            if (clash == null) clash = Clash(); if (clash != "") GUILayout.Label(clash, bad); GUILayout.Label("In the free camera the letters and Enter work without Alt; they are fixed. K shows them.", small);
        }
        /// <summary>Where one of our keys does something in KSP too, or two of ours are the same.</summary>
        static string Clash()
        {
            var s = new StringBuilder(); KeyCode[] alt = { KCKeys.Orbit, KCKeys.Jump, KCKeys.Places, KCKeys.Fleet };
            for (int i = 0; i < 4; i++) { for (int j = 0; j < i; j++) if (alt[i] == alt[j] && alt[i] != KeyCode.None) s.AppendLine(KCKeys.AltName(alt[i]) + " is used twice here."); string k = Ksp(alt[i]); if (k != null) s.AppendLine(KCKeys.AltName(alt[i]) + " is also KSP's " + k + "."); }
            foreach (FieldInfo f in typeof(GameSettings).GetFields(BindingFlags.Public | BindingFlags.Static)) { var b = f.GetValue(null) as KeyBinding; if (b != null && f.Name != "AGROUP_SELECT_NEXT" && f.Name != "AGROUP_SELECT_PREV" && KCKeys.Camera != KeyCode.None && (b.primary.code == KCKeys.Camera || b.secondary.code == KCKeys.Camera)) s.AppendLine(KCKeys.Name(KCKeys.Camera) + " is also KSP's key for " + f.Name.ToLowerInvariant().Replace('_', ' ') + "."); }
            return s.ToString().TrimEnd();
        }
        static string Ksp(KeyCode k) { switch (k) { case KeyCode.L: return "staging lock"; case KeyCode.X: return "trim reset"; case KeyCode.W: case KeyCode.A: case KeyCode.S: case KeyCode.D: case KeyCode.Q: case KeyCode.E: return "trim"; case KeyCode.F2: return "log window"; case KeyCode.F4: return "way out (Windows closes the game)"; case KeyCode.F5: return "save with a name"; case KeyCode.F9: return "load window"; case KeyCode.F12: return "cheat window"; case KeyCode.Period: case KeyCode.Comma: return "physics warp"; } return null; }

        /// <summary>The button: a small spiral galaxy, drawn here.</summary>
        static Texture2D Icon()
        {
            const int N = 38; var t = new Texture2D(N, N, TextureFormat.ARGB32, false); var px = new Color[N * N];
            for (int j = 0; j < N; j++) for (int i = 0; i < N; i++)
            {
                float x = (i + 0.5f) / N * 2 - 1, y = (j + 0.5f) / N * 2 - 1, u = x * 0.94f + y * 0.34f, v = (y * 0.94f - x * 0.34f) * 1.8f, r = Mathf.Sqrt(u * u + v * v), a = Mathf.Atan2(v, u), arm = 0.5f + 0.5f * Mathf.Cos(2 * a - 7 * Mathf.Log(r + 0.1f)); arm = arm * arm * Mathf.Exp(-2.4f * r) * 2f; float core = Mathf.Exp(-r * r / 0.03f) * 1.3f + Mathf.Exp(-5 * r) * 0.5f;
                Color c = new Color(arm * 0.65f + core, arm * 0.85f + core * 0.9f, arm * 1.2f + core * 0.65f); float m = Mathf.Max(c.r, Mathf.Max(c.g, c.b)), al = Mathf.Clamp01(m * 1.7f) * Mathf.Clamp01((1 - r) * 5); px[j * N + i] = m > 0.001f ? new Color(Mathf.Min(1, c.r / m), Mathf.Min(1, c.g / m), Mathf.Min(1, c.b / m), al) : Color.clear;
            }
            t.SetPixels(px); t.Apply(false, true); return t;
        }
    }
}
