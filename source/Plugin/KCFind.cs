// KerbalCosmos: find anything by its name (Enter in the free camera): type a few letters, the best matches come up at once; Enter or a click
// flies there. Knows KSP's bodies, the planets in view, every star, cluster, nebula and galaxy of the catalogs with all their names (M 31, m31,
// Andromeda, NGC 224) and the names the player gave.
using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using UnityEngine;

namespace KerbalCosmos
{
    [KSPAddon(KSPAddon.Startup.Flight, false)]
    public class KCFind : MonoBehaviour
    {
        struct Hit { public Picker.Sel sel; public string name, more; public double rank; public KCPlaces.Place place; }
        static KCFind me; bool open, focus; string text = "", asked; readonly List<Hit> hits = new List<Hit>(); int at, unlockIn; GUIStyle box, line, lineOn, small, field; float made; Texture2D dark, lit;
        // every catalog name once more in small letters without spaces, "/m31/andromedagalaxy/": made on another thread at the first opening
        static string[] stars, dsos; static volatile bool ready; static bool started;
        public static void Open() { if (me != null && !me.open) me.Begin(); }
        public static bool IsOpen { get { return me != null && me.open; } }

        void Awake() { me = this; }
        void OnDestroy() { if (open || unlockIn > 0) { KCCam.TypingLock = false; InputLockManager.RemoveControlLock("KCFind"); } if (me == this) me = null; if (dark != null) { Destroy(dark); Destroy(lit); } }
        void Begin()
        {
            open = focus = true; text = ""; asked = null; hits.Clear(); at = 0; unlockIn = 0; KCCam.TypingLock = true; InputLockManager.SetControlLock(ControlTypes.All, "KCFind");
            if (started) return; started = true;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try { var a = new string[KCCatalog.StarCount]; for (int i = 0; i < a.Length; i++) a[i] = Small(KCCatalog.StarName(i)); int n = KCCatalog.ProcSlotBase >= 0 ? KCCatalog.ProcSlotBase : KCCatalog.DsoCount; var b = new string[n]; for (int i = 0; i < n; i++) b[i] = Small(KCCatalog.DsoName(i)); stars = a; dsos = b; ready = true; }
                catch (Exception e) { Debug.LogWarning("[KerbalCosmos.Find] " + e.Message); }
            });
        }
        void End() { open = false; unlockIn = 3; GUIUtility.keyboardControl = 0; }                      // the Escape or Enter that closed it must not reach the game
        void Update()
        {
            if (unlockIn > 0 && --unlockIn == 0) { KCCam.TypingLock = false; InputLockManager.RemoveControlLock("KCFind"); }
            if (open && (!KCCam.Active || MapView.MapIsEnabled)) End();
            if (open && text != asked && (ready || asked == null)) { asked = ready ? text : null; Search(); }
        }

        static string Small(string s)
        {
            var b = new StringBuilder(s.Length + 2); b.Append('/');
            foreach (char c in s) if (char.IsLetterOrDigit(c)) b.Append(char.ToLowerInvariant(c)); else if (c == '/' || c == '|' || c == ';') b.Append('/');
            return b.Append('/').ToString();
        }
        static readonly string[,] Greek = { { "alpha", "alf" }, { "beta", "bet" }, { "gamma", "gam" }, { "delta", "del" }, { "epsilon", "eps" }, { "zeta", "zet" }, { "theta", "tet" }, { "omicron", "omi" }, { "upsilon", "ups" }, { "omega", "ome" }, { "messier", "m" } };
        // 0 the whole name, 1 a name that begins so, 2 somewhere in it, 9 not
        static int Fits(string all, string q)
        {
            int k = all.IndexOf(q, StringComparison.Ordinal); if (k < 0) return 9; int best = 2;
            for (; k > 0; k = all.IndexOf(q, k + 1, StringComparison.Ordinal)) if (all[k - 1] == '/') { if (all[k + q.Length] == '/') return 0; best = 1; }
            return best;
        }
        static int Fits(string all, string q, string q2) { int a = Fits(all, q); return q2 == null || a == 0 ? a : Math.Min(a, Fits(all, q2)); }
        void Search()
        {
            hits.Clear(); at = 0; string q = Small(text).Trim('/').Replace("/", ""), q2 = null; if (q.Length == 0) return;
            for (int k = 0; k < Greek.GetLength(0) && q2 == null; k++) if (q.StartsWith(Greek[k, 0], StringComparison.Ordinal) && q.Length > Greek[k, 0].Length) q2 = Greek[k, 1] + q.Substring(Greek[k, 0].Length);
            var named = new HashSet<string>(); foreach (var kv in KCNames.All) if (Fits(Small(kv.Value), q) < 9) named.Add(kv.Key);      // names the player gave
            foreach (CelestialBody b in FlightGlobals.Bodies)
            {
                if (KCCam.IsProxy(b)) continue; int f = Fits(Small(b.bodyName + "/" + (b.bodyDisplayName ?? "").Replace("^N", "").Replace("^F", "").Replace("^M", "").Replace("^n", "")), q);
                if (f < 9) Add(new Picker.Sel { kind = Picker.K.Body, body = b, idx = -1 }, 1000 * f - 500 - Math.Log10(Math.Max(1, b.Radius)), b == FlightGlobals.Bodies[0] ? "our star" : "at home");
            }
            foreach (KCPlanets.Body b in KCPlanets.Visible) { int f = Fits(Small(b.name + "/" + KCNames.Body(b)), q); if (f < 9) Add(new Picker.Sel { kind = Picker.K.Planet, idx = -1, name = b.name, pb = b }, 1000 * f - 400, b.parent != null ? "moon here" : "planet here"); }
            if (ready)
            {
                for (int i = 0; i < dsos.Length; i++) { int f = named.Count > 0 && named.Contains(KCCatalog.DsoName(i)) ? 0 : Fits(dsos[i], q, q2); if (f == 9 || KCCatalog.DKind[i] > 5) continue; double d = KCCatalog.DsoBase(i).magnitude, m = KCCatalog.DAbsMag[i] > 90 ? 14 : KCCatalog.DAbsMag[i] + 5 * Math.Log10(Math.Max(1e-3, d) / 10); Add(Picker.GalaxySel(i), 1000 * f + 10 * m - 60, null); }
                if (q.Length > 1) for (int i = 0; i < stars.Length; i++) { if (i == KCCatalog.SolIndex) continue; int f = named.Count > 0 && named.Contains(KCCatalog.StarName(i)) ? 0 : Fits(stars[i], q, q2); if (f == 9) continue; double d = Math.Sqrt(KCCatalog.X[i] * KCCatalog.X[i] + KCCatalog.Y[i] * KCCatalog.Y[i] + KCCatalog.Z[i] * KCCatalog.Z[i]), m = KCCatalog.AbsMag[i] > 90 ? 15 : KCCatalog.AbsMag[i] + 5 * Math.Log10(Math.Max(1e-3, d) / 10); double rank = 1000 * f + 10 * m; if (hits.Count >= 8 && rank >= hits[hits.Count - 1].rank) continue; Add(Picker.StarSel(i), rank, null); }
            }
            Elsewhere(q);
        }
        // planets of stars that are not in view: of stars where craft wait, of every star of the catalogs ("tau ceti e": the last word or two is the
        // planet), and all places the player has been to (most stars have made up names, only the list of places knows where they are)
        void Elsewhere(string q)
        {
            try
            {
                foreach (KCPlanets.Sys s in KCProxies.Kept) if (s != KCProxies.Bound) foreach (KCPlanets.Body b in s.bodies) { int f = Fits(Small(b.name + "/" + KCNames.Body(b)), q); if (f < 9) AddPlace(new KCPlaces.Place { name = s.starName, path = s.path, origin = s.starOrigin, local = s.starLocal, turn = KCTime.Years, planet = b.name }, b.name, 1000 * f - 350, "your craft's system"); }
                foreach (KCPlaces.Place p in KCPlaces.All) { int f = Fits(Small(p.name + (p.planet != null ? "/" + p.planet : "")), q); if (f < 9) AddPlace(p, p.planet != null && p.fav ? p.name + " (" + p.planet + ")" : p.planet ?? p.name, 1000 * f - 300, "you were there"); }
                string[] w = text.Trim().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                for (int cut = 1; ready && cut <= 2 && cut < w.Length; cut++)
                {
                    string rest = string.Join(" ", w, w.Length - cut, cut), of = Small(string.Join(" ", w, 0, w.Length - cut)).Trim('/').Replace("/", ""); if (rest.Length > 6 || of.Length < 3) continue; int st = -1; double best = 1e9;
                    for (int i = 0; i < stars.Length; i++) if (i != KCCatalog.SolIndex && KCCatalog.Kind[i] < 4 && Fits(stars[i], of) == 0 && KCCatalog.AbsMag[i] < best) { best = KCCatalog.AbsMag[i]; st = i; }
                    if (st < 0) continue; Picker.Sel star = Picker.StarSel(st); KCPlaces.Place p = Picker.PlaceFor(star); if (p == null) continue; KCPlanets.StarData known;
                    if (!KCPlanets.LookOf(st, out known)) KCPlanets.Seen(st, KCPlanets.DataOf(st, KCCatalog.Display(KCCatalog.StarName(st)), KCCatalog.AbsMag[st], KCCatalog.Teff[st], KCCatalog.Kind[st], false, star.path));
                    KCPlanets.Sys s = KCPlanets.Get(st); if (s == null) continue;
                    foreach (KCPlanets.Body b in s.bodies) { string own = b.name.StartsWith(s.starName + " ", StringComparison.Ordinal) ? b.name.Substring(s.starName.Length + 1) : b.name; if (own.StartsWith(rest, StringComparison.OrdinalIgnoreCase)) AddPlace(new KCPlaces.Place { name = p.name, kind = p.kind, stop = p.stop, turn = p.turn, path = p.path, origin = p.origin, local = p.local, planet = b.name }, b.name, (own.Length == rest.Length ? 0 : 1000) - 200 + own.Length, b.parent != null ? "moon" : "planet"); }
                }
            }
            catch (Exception e) { Debug.LogWarning("[KerbalCosmos.Find] " + e); }
        }
        void AddPlace(KCPlaces.Place p, string name, double rank, string more)
        {
            if (hits.Count >= 8 && rank >= hits[hits.Count - 1].rank || hits.Exists(h => h.name == name)) return; int k = hits.Count; while (k > 0 && hits[k - 1].rank > rank) k--; hits.Insert(k, new Hit { place = p, rank = rank, name = name, more = more }); if (hits.Count > 8) hits.RemoveAt(8);
        }
        void Add(Picker.Sel s, double rank, string more)
        {
            if (hits.Count >= 8 && rank >= hits[hits.Count - 1].rank) return; int k = hits.Count; while (k > 0 && hits[k - 1].rank > rank) k--;
            hits.Insert(k, new Hit { sel = s, rank = rank, name = Picker.NameOf(s), more = more ?? Picker.KindOf(s).ToLowerInvariant() }); if (hits.Count > 8) hits.RemoveAt(8);
        }
        void Take(int k) { if (k < 0 || k >= hits.Count) return; Picker.Sel s = hits[k].sel; KCPlaces.Place p = hits[k].place; End(); if (p != null) { KCPlaces.Go(p); return; } Picker.SelectThis(s); Picker.FlyTo(s); }

        void OnGUI()
        {
            if (!open || Picker.UiHidden) return; float u = KCGui.Scale; Event e = Event.current;
            if (box == null || made != u)
            {
                made = u; if (dark == null) { dark = new Texture2D(1, 1); dark.SetPixel(0, 0, new Color(0.02f, 0.04f, 0.08f, 0.85f)); dark.Apply(); lit = new Texture2D(1, 1); lit.SetPixel(0, 0, new Color(0.15f, 0.35f, 0.5f, 0.8f)); lit.Apply(); }
                int f = Mathf.RoundToInt(15 * u); box = new GUIStyle(GUI.skin.box); box.normal.background = dark; line = new GUIStyle(GUI.skin.label) { fontSize = f, alignment = TextAnchor.MiddleLeft, clipping = TextClipping.Clip, wordWrap = false }; line.normal.textColor = new Color(0.85f, 0.95f, 1f); line.padding = new RectOffset((int)(8 * u), (int)(8 * u), 0, 0);
                lineOn = new GUIStyle(line); lineOn.normal.background = lit; small = new GUIStyle(line) { fontSize = Mathf.RoundToInt(12 * u), alignment = TextAnchor.MiddleRight }; small.normal.textColor = new Color(0.6f, 0.75f, 0.85f); field = new GUIStyle(GUI.skin.textField) { fontSize = f, alignment = TextAnchor.MiddleLeft };
            }
            if (e.type == EventType.KeyDown)
            {
                if (e.keyCode == KeyCode.Escape) { e.Use(); End(); return; }
                if (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter) { e.Use(); if (text != asked) { asked = text; Search(); } if (hits.Count > 0) Take(at); return; }
                if (e.keyCode == KeyCode.DownArrow || e.keyCode == KeyCode.UpArrow) { if (hits.Count > 0) at = (at + (e.keyCode == KeyCode.DownArrow ? 1 : hits.Count - 1)) % hits.Count; e.Use(); }
            }
            float w = Mathf.Min(Screen.width - 20, 460 * u), row = 25 * u; int n = Math.Max(1, hits.Count); Rect all = new Rect((Screen.width - w) / 2, Screen.height * 0.32f, w, row * (n + 1) + 26 * u); KCGui.Add(all); GUI.Box(all, GUIContent.none, box);
            GUI.SetNextControlName("kcFind"); text = GUI.TextField(new Rect(all.x + 8 * u, all.y + 8 * u, w - 16 * u, row), text ?? "", 60, field); if (focus) { GUI.FocusControl("kcFind"); if (e.type == EventType.Repaint) focus = false; }
            float y = all.y + 14 * u + row;
            if (hits.Count == 0) GUI.Label(new Rect(all.x, y, w, row), string.IsNullOrEmpty(text) ? "Name of a planet, star, nebula or galaxy" : ready ? "Nothing has this name" : "One moment", line);
            for (int k = 0; k < hits.Count; k++)
            {
                Rect r = new Rect(all.x + 4 * u, y + k * row, w - 8 * u, row); if (r.Contains(e.mousePosition) && e.type == EventType.MouseMove) at = k;
                bool go = GUI.Button(r, hits[k].name, k == at ? lineOn : line); GUI.Label(r, hits[k].more, small); if (go) { Take(k); return; }
            }
            if (e.type == EventType.MouseDown && !all.Contains(e.mousePosition)) End();
        }
    }
}
