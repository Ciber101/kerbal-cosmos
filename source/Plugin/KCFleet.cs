// KerbalCosmos: the fleet. Every craft by star system: the home system, the bound procedural system and the systems where
// craft are parked. In Free camera (F7) each such system carries a marker (left click: fly there, right click: pick a craft to
// control). Alt+L opens the list in any flight view, at the Space Center and in the tracking station (KSP's own list there only has
// the craft at home and in the bound system; a button shows that there are more).
using System;
using System.Collections.Generic;
using UnityEngine;

namespace KerbalCosmos
{
    [KSPAddon(KSPAddon.Startup.Flight, false)]
    public class KCFleet : MonoBehaviour
    {
        bool show; Rect win = new Rect(-1, 90, 440, 460); Vector2 scroll; float nextScan;
        List<KCProxies.FleetSys> data = new List<KCProxies.FleetSys>();
        KCProxies.FleetSys popup; Vector2 popupPos; Rect popRect; GUIStyle mark, small; bool uiHidden;

        void Awake() { GameEvents.onHideUI.Add(Hide); GameEvents.onShowUI.Add(Unhide); }
        void OnDestroy() { GameEvents.onHideUI.Remove(Hide); GameEvents.onShowUI.Remove(Unhide); }
        void Hide() { uiHidden = true; } void Unhide() { uiHidden = false; }

        void Update()
        {
            bool alt = Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt);
            if (alt && !KCCam.TypingLock && Input.GetKeyDown(KCKeys.Fleet)) show = !show;
            if (show || popup != null || KCCam.Active || HighLogic.LoadedScene == GameScenes.TRACKSTATION) if (Time.unscaledTime > nextScan) { nextScan = Time.unscaledTime + 1f; try { data = KCProxies.Fleet(); } catch (Exception e) { Debug.LogError("[KerbalCosmos.Fleet] " + e); } }
        }

        void OnGUI()
        {
            if (uiHidden) return;
            if (mark == null)
            {
                mark = new GUIStyle(GUI.skin.label) { fontSize = 13, fontStyle = FontStyle.Bold }; mark.normal.textColor = new Color(0.55f, 1f, 0.6f);
                small = new GUIStyle(GUI.skin.label) { fontSize = 11, wordWrap = true }; small.normal.textColor = new Color(0.8f, 0.85f, 0.9f);
            }
            bool flight = HighLogic.LoadedSceneIsFlight; if (flight && KCCam.Active && !MapView.MapIsEnabled) Markers();
            KCGui.Begin(); if (!show && HighLogic.LoadedScene == GameScenes.TRACKSTATION)
            {
                int far = 0; foreach (KCProxies.FleetSys s in data) if (Elsewhere(s)) far += s.craft.Count; string t = far + (far == 1 ? " craft at another star" : " craft at other stars") + " (" + KCKeys.AltName(KCKeys.Fleet) + ")";
                if (far > 0) { float w = GUI.skin.button.CalcSize(new GUIContent(t)).x + 20; var r = new Rect((KCGui.W - w) / 2, KCGui.H - 34, w, 26); KCGui.AddK(r); if (GUI.Button(r, t)) show = true; }
            }
            if (popup != null) { popRect = GUILayout.Window(0x5E0F1, new Rect(popupPos.x, popupPos.y, 280, popRect.height > 10 ? popRect.height : 10), PopupWin, "Control a craft in " + popup.name); KCGui.AddK(popRect); }
            if (show)
            {
                if (win.x < 0) win.x = KCGui.W - win.width - 20;
                win = GUILayout.Window(0x5E0F2, win, ListWin, "Fleet (" + KCKeys.AltName(KCKeys.Fleet) + ")");
                win.x = Mathf.Clamp(win.x, 60 - win.width, KCGui.W - 60); win.y = Mathf.Clamp(win.y, 0, KCGui.H - 60); KCGui.AddK(win);   // clicks on the list never reach the stars behind it
            }
        }

        // One mark per place that can be told apart on the screen: the star while its planets lie on top of it, then every planet and moon
        // with craft at it, and from near by the craft themselves
        class Mark { public Vector2 p; public string at; public List<KCProxies.FleetSys> sys = new List<KCProxies.FleetSys>(); public List<KCProxies.FleetCraft> craft = new List<KCProxies.FleetCraft>(); }
        readonly List<Mark> marks = new List<Mark>(); int marksOf = -1;
        static string At(KCProxies.FleetCraft c) { return string.IsNullOrEmpty(c.at) ? "its star" : c.at; }
        void Collect()
        {
            marks.Clear(); float near = 22 * KCGui.K, near2 = near * near;
            foreach (KCProxies.FleetSys s in data)
            {
                if (s.craft.Count == 0) continue; Vector2 ps; bool star = Picker.ScreenOf(s.StarRel(), out ps); var here = new List<Mark>();
                foreach (KCProxies.FleetCraft c in s.craft)
                {
                    Vector3d craft, body; if (!s.Places(c, out craft, out body)) { craft = body = s.StarRel(); } Vector2 pc, pb; bool okC = Picker.ScreenOf(craft, out pc), okB = Picker.ScreenOf(body, out pb); if (!okC && !okB) continue; Vector2 p; string at;
                    if (okC && !(okB && (pc - pb).sqrMagnitude < near2)) { p = pc; at = null; } else { p = pb; at = At(c); }
                    if (!s.between && star && (p - ps).sqrMagnitude < near2) { p = ps; at = null; }
                    Mark m = here.Find(q => (q.p - p).sqrMagnitude < near2); if (m == null) { m = new Mark { p = p, at = at }; m.sys.Add(s); here.Add(m); } else if (m.at != at) m.at = null; m.craft.Add(c);
                }
                // from another galaxy every Milky Way system lies in one direction: marks of whole systems on one spot become one
                foreach (Mark m in here) { Mark o = here.Count == 1 ? marks.Find(q => (q.p - m.p).sqrMagnitude < 18f * 18f * KCGui.K * KCGui.K) : null; if (o != null) { o.sys.Add(s); o.craft.AddRange(m.craft); o.at = null; } else marks.Add(m); }
            }
        }
        static string Text(Mark m)
        {
            int n = m.craft.Count; string many = n + (n == 1 ? " craft" : " craft"); if (m.sys.Count > 1) return "◆ " + m.sys.Count + " systems  (" + many + ")";
            string sys = m.sys[0].name, what = n == 1 ? m.craft[0].name : many; if (m.at != null) return "◆ " + m.at + "  (" + what + ")";
            if (m.sys[0].between) return "◆ " + what;
            // which planets
            var at = new List<KeyValuePair<string, int>>(); foreach (KCProxies.FleetCraft c in m.craft) { string a = At(c); int k = at.FindIndex(q => q.Key == a); if (k < 0) at.Add(new KeyValuePair<string, int>(a, 1)); else at[k] = new KeyValuePair<string, int>(a, at[k].Value + 1); }
            string t = ""; for (int i = 0; i < at.Count && i < 3; i++) { string a = at[i].Key; if (a.StartsWith(sys + " ")) a = a.Substring(sys.Length + 1); t += (i > 0 ? ", " : "") + a + (at.Count > 1 && at[i].Value > 1 ? " ×" + at[i].Value : ""); } if (at.Count > 3) t += " ...";
            return "◆ " + sys + "  (" + what + " at " + t + ")";
        }
        void Markers()
        {
            Event e = Event.current; mark.fontSize = Mathf.RoundToInt(13 * KCGui.K); if (marksOf != Time.frameCount) { marksOf = Time.frameCount; Collect(); }
            foreach (Mark m in marks)
            {
                string t = Text(m); Rect r = new Rect(m.p.x + 10, m.p.y - 22 * KCGui.K, mark.CalcSize(new GUIContent(t)).x + 4, 20 * KCGui.K); GUI.Label(r, t, mark); KCGui.Add(r);
                if (e.type != EventType.MouseDown || !r.Contains(e.mousePosition)) continue;
                if (m.sys.Count > 1) show = true;                                                    // the fleet list
                else if (e.button == 0) GoTo(m.sys[0], m.craft[0]);
                else if (e.button == 1) { popup = m.sys[0]; popupCraft = m.craft; popupPos = new Vector2(Mathf.Min(r.x / KCGui.K, KCGui.W - 300), Mathf.Min(r.yMax / KCGui.K, KCGui.H - 200)); }
                e.Use();
            }
        }
        List<KCProxies.FleetCraft> popupCraft;

        // craft that are not in the game itself now: KSP's own lists do not have them
        static bool Elsewhere(KCProxies.FleetSys s) { return !s.home && !s.bound && s.craft.Exists(c => c.v == null); }

        static bool CamOn()
        {
            if (KCCam.Active) return true;
            if (MapView.MapIsEnabled) MapView.ExitMapView();
            if (!KCCam.TestActivate()) { ScreenMessages.PostScreenMessage("Press " + KCKeys.Name(KCKeys.Camera) + " (free camera) to fly there", 4f); return false; }
            KCCam.TestStop();
            return true;
        }
        void GoTo(KCProxies.FleetSys s)
        {
            if (!CamOn()) return;
            KCProxies.FleetSys sys = s;
            KCCam.GoToRel(() => sys.StarRel(), 10 * 1.495978707e11, sys.name);
        }
        /// <summary>The camera to one craft: a craft in the game, right to it; a parked one (not in the game until it is
        /// controlled), to the planet or moon it is at.</summary>
        void GoTo(KCProxies.FleetSys s, KCProxies.FleetCraft c)
        {
            if (!CamOn()) return;
            KCProxies.FleetSys sys = s; KCProxies.FleetCraft cr = c;
            double stop; string label; sys.CraftRel(cr, out stop, out label);
            if (c.v != null) { Vessel v = c.v; KCCam.GoTo(() => v != null ? v.GetWorldPos3D() : Vector3d.zero, 60.0, c.name); return; }
            KCCam.GoToRel(() => { double st; string lb; return sys.CraftRel(cr, out st, out lb); }, stop, label);
        }

        void PopupWin(int id)
        {
            if (popup == null) return;
            foreach (KCProxies.FleetCraft c in popupCraft ?? popup.craft)
                if (GUILayout.Button(c.name + "  ·  " + c.sit)) { var s = popup; popup = null; KCProxies.Control(s, c); return; }
            if (GUILayout.Button("Close")) popup = null;
        }

        void ListWin(int id)
        {
            scroll = GUILayout.BeginScrollView(scroll, GUILayout.Height(400));
            Vessel act = FlightGlobals.ActiveVessel; bool flight = HighLogic.LoadedSceneIsFlight, any = false;
            foreach (KCProxies.FleetSys s in data)
            {
                if (s.craft.Count == 0 && !(s.bound && flight) || HighLogic.LoadedScene == GameScenes.TRACKSTATION && !Elsewhere(s)) continue; any = true;
                GUILayout.BeginHorizontal();
                GUILayout.Label("<b>" + s.name + "</b>" + (s.bound ? "  (here)" : s.home || s.between ? "" : "  (waiting there)"), GUILayout.ExpandWidth(true));
                if (flight && !s.between && GUILayout.Button("Camera to star", GUILayout.Width(110))) GoTo(s);
                GUILayout.EndHorizontal();
                foreach (KCProxies.FleetCraft c in s.craft)
                {
                    GUILayout.BeginHorizontal();
                    GUILayout.Label("   " + c.name + (c.v != null && c.v == act ? "  (flying)" : ""), GUILayout.ExpandWidth(true));
                    GUILayout.Label(c.sit, small, GUILayout.Width(130));
                    if (flight && GUILayout.Button("Camera", GUILayout.Width(58))) GoTo(s, c);
                    if (GUILayout.Button(flight ? "Control" : "Fly", GUILayout.Width(64))) { KCProxies.Control(s, c); GUILayout.EndHorizontal(); GUILayout.EndScrollView(); return; }
                    GUILayout.EndHorizontal();
                }
                GUILayout.Space(6);
            }
            if (!any) GUILayout.Label("No craft at other stars.");
            GUILayout.EndScrollView();
            KCNBody.Enabled = GUILayout.Toggle(KCNBody.Enabled, " N-body gravity for craft (every body pulls, not only the nearest; under physics, not on rails)");
            if (flight) GUILayout.Label("Free camera: markers: left click flies the camera to the craft's planet, right click picks a craft there.", small);
            GUI.DragWindow();
        }
    }

    [KSPAddon(KSPAddon.Startup.TrackingStation, false)]
    public class KCFleetStation : KCFleet { }
    [KSPAddon(KSPAddon.Startup.SpaceCentre, false)]
    public class KCFleetCenter : KCFleet { }
}
