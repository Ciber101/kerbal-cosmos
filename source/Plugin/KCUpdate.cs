// KerbalCosmos: new versions, in KSP's main menu. The game asks GitHub once per start which versions there are (nothing about the player is sent),
// says so when there is a newer one, and lets the player choose any of them. It changes nothing itself: the setup program kept on this PC does,
// after a click, when KSP has closed. Without that setup (Linux, or put together by hand) there is only the link to the page.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using UnityEngine;
using UnityEngine.Networking;
using Debug = UnityEngine.Debug;

namespace KerbalCosmos
{
    [KSPAddon(KSPAddon.Startup.MainMenu, false)]
    public class KCUpdate : MonoBehaviour
    {
        const string LOCK = "KCUpdate"; static List<KCReleases.Release> all; static string trouble; static bool asked, said;
        public static Version Now; bool show, open, sure, locked, test, look; int at; Vector2 scroll, list; GUIStyle text, small, bad, head; string wrong; float leave, high = 300; static Texture2D back;
        static string Root { get { return KSPUtil.ApplicationRootPath; } }
        static bool On { get { return KCSet.Get("kcUpdateCheck") != "false"; } }

        void Start()
        {
            look = On; Now = Version_(); if (Now == null) { enabled = false; return; }
            try { File.WriteAllText(Path.Combine(Root, "GameData/KerbalCosmos/PluginData/started.txt"), Now + "\n"); } catch (Exception e) { Debug.LogWarning("[KerbalCosmos.Update] " + e.Message); }      // (the setup waits for this after a change of version)
            if (look && !asked) StartCoroutine(Ask()); else if (all != null) Tell();
        }
        void OnDestroy() { Unlock(); }
        static Version Version_() { try { Match m = Regex.Match(File.ReadAllText(Path.Combine(Root, "GameData/KerbalCosmos/KerbalCosmos.version")), "\"VERSION\"\\s*:\\s*\\{\\s*\"MAJOR\"\\s*:\\s*(\\d+)\\s*,\\s*\"MINOR\"\\s*:\\s*(\\d+)\\s*,\\s*\"PATCH\"\\s*:\\s*(\\d+)"); return m.Success ? KCReleases.Parse(m.Groups[1].Value + "." + m.Groups[2].Value + "." + m.Groups[3].Value) : null; } catch (Exception) { return null; } }

        IEnumerator Ask()
        {
            asked = true; trouble = null; using (UnityWebRequest q = UnityWebRequest.Get(KCReleases.LIST))
            {
                q.timeout = 15; q.SetRequestHeader("Accept", "application/vnd.github+json"); yield return q.SendWebRequest();
                if (q.isNetworkError || q.isHttpError) trouble = q.error; else try { all = KCReleases.Read(q.downloadHandler.text); } catch (Exception e) { trouble = e.Message; }
            }
            Debug.Log("[KerbalCosmos.Update] version " + Now + ", " + (all == null ? "GitHub not reached: " + trouble : all.Count + " versions to choose from")); if (all != null) Tell();
        }
        static KCReleases.Release Newest { get { return all == null ? null : all.Find(r => !r.Test); } }
        static bool Gone { get { return all != null && all.Count > 0 && Now >= KCReleases.First && Now < all[0].V && all.Find(r => r.V.Equals(Now)) == null; } }
        /// <summary>Opens by itself once per start, only for a newer version the player has not put aside.</summary>
        void Tell() { KCReleases.Release n = Newest; if (said || n == null || n.V <= Now || KCSet.Get("kcUpdateSkip") == n.V.ToString()) return; said = true; at = all.IndexOf(n); show = true; }

        /// <summary>The setup of the version in use: only where our own setup keeps it, never a path from a file.</summary>
        static string Setup { get { if (Application.platform != RuntimePlatform.WindowsPlayer) return null; string f = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KerbalCosmos", "versions", Now.ToString(), "setup", "Kerbal Cosmos Setup.exe"); return File.Exists(f) ? f : null; } }

        void Go(Version v)
        {
            try
            {
                string g = Path.GetFullPath(Root).TrimEnd('\\', '/'), s = Setup; if (g.IndexOf('"') >= 0) throw new Exception("the folder of the game has a name that does not work here");
                Process.Start(new ProcessStartInfo(s, "--switch " + v + " --game \"" + g + "\" --wait-for " + Process.GetCurrentProcess().Id + " --start") { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(s) });
                Debug.Log("[KerbalCosmos.Update] " + Now + " -> " + v + ": the setup takes over"); KCSet.Save(true); leave = Time.realtimeSinceStartup + 1f;
            }
            catch (Exception e) { wrong = "The setup does not start: " + e.Message; Debug.LogWarning("[KerbalCosmos.Update] " + e); }
        }
        void Update()
        {
            KCSet.Save(false); if (leave > 0 && Time.realtimeSinceStartup > leave) { leave = float.MaxValue; Application.Quit(); }
            if (show && !locked) { locked = true; InputLockManager.SetControlLock(ControlTypes.All, LOCK); } else if (!show) Unlock();
        }
        void Unlock() { if (locked) { locked = false; InputLockManager.RemoveControlLock(LOCK); } }

        static GUIStyle St(int size, Color c, bool bold) { var s = new GUIStyle(GUI.skin.label) { fontSize = size, wordWrap = true, richText = false, fontStyle = bold ? FontStyle.Bold : FontStyle.Normal }; s.normal.textColor = c; return s; }
        void OnGUI()
        {
            if (HighLogic.LoadedScene != GameScenes.MAINMENU) return; if (text == null) { text = St(13, new Color(0.88f, 0.94f, 1f), false); head = St(16, new Color(1f, 0.92f, 0.6f), true); small = St(11, new Color(0.7f, 0.8f, 0.88f), false); bad = St(12, new Color(1f, 0.6f, 0.45f), false); }
            KCGui.Begin(); KCReleases.Release n = Newest; bool news = n != null && n.V > Now;
            if (!show) { if (GUI.Button(new Rect(10, KCGui.H - 34, news ? 230 : 160, 24), "Kerbal Cosmos " + Now + (news ? ":  " + n.V + " is out" : ""))) { show = true; sure = open = false; if (!asked || all == null) StartCoroutine(Ask()); else at = Mathf.Max(0, all.IndexOf(n)); } return; }
            high = GUILayout.Window(0x5E0FB, new Rect((KCGui.W - 480) / 2, Mathf.Max(20, KCGui.H / 2 - 230), 480, 10), Win, "Kerbal Cosmos").height;
        }
        void Win(int id)
        {
            if (back == null) { back = new Texture2D(1, 1); back.SetPixel(0, 0, new Color(0.05f, 0.07f, 0.1f, 0.94f)); back.Apply(); } if (Event.current.type == EventType.Repaint) GUI.DrawTexture(new Rect(2, 18, 476, high - 20), back);      // KSP's menu does not shine through
            if (leave > 0) { GUILayout.Label("KSP closes now. The setup goes on, and starts KSP again when it is done.", head); return; }
            KCReleases.Release n = Newest; bool news = n != null && n.V > Now;
            if (all == null || all.Count == 0) { GUILayout.Label("You have version " + Now + ".", head); GUILayout.Label(all != null ? "There are no versions to choose from yet." : trouble != null ? "GitHub cannot be reached now (" + trouble + ")." : "Asking GitHub...", text); Foot(null); return; }
            at = Mathf.Clamp(at, 0, all.Count - 1); KCReleases.Release r = all[at]; bool older = r.V < Now, same = r.V.Equals(Now);
            GUILayout.Label(news ? "Version " + n.V + " is out. You have " + Now + "." : "You have version " + Now + (n != null && n.V.Equals(Now) ? ", the newest one." : "."), head);
            if (Gone) GUILayout.Label("The version you have is not offered any more. It may have a fault: better choose another one.", bad);
            GUILayout.BeginHorizontal(); GUILayout.Label("Version", text, GUILayout.Width(70)); if (GUILayout.Button(Name(r) + (open ? "   \u25B2" : "   \u25BC"))) open = !open; GUILayout.EndHorizontal();
            if (open)
            {
                list = GUILayout.BeginScrollView(list, GUILayout.Height(150)); for (int i = 0; i < all.Count; i++) if ((!all[i].Test || test || all[i].V.Equals(Now)) && GUILayout.Button(Name(all[i]))) { at = i; open = sure = false; wrong = null; } GUILayout.EndScrollView(); test = GUILayout.Toggle(test, " Show test versions");
            }
            else { scroll = GUILayout.BeginScrollView(scroll, GUILayout.Height(190)); GUILayout.Label(r.Notes == "" ? "(no description)" : r.Notes, text); GUILayout.EndScrollView(); }
            if (wrong != null) GUILayout.Label(wrong, bad); if (older) GUILayout.Label("This is an older version. It may not understand everything in saved games made with yours; you can take the saved games from before the update then.", bad);
            Foot(r);
        }
        string Name(KCReleases.Release r) { return r.V + (r.V.Equals(Now) ? "  (yours)" : r == Newest ? "  (newest)" : "") + (r.Test ? "  (test version)" : ""); }
        void Foot(KCReleases.Release r)
        {
            if (r != null && !r.V.Equals(Now))
            {
                if (Setup == null) { GUILayout.Label("This game was put together by hand or runs on Linux: download the version and copy it over yours.", small); if (GUILayout.Button("Open the download page", GUILayout.Height(30))) Application.OpenURL(KCReleases.PAGE + "/tag/v" + r.V); }
                else if (!sure) { if (GUILayout.Button(r.V > Now ? "Update to " + r.V : "Go back to " + r.V, GUILayout.Height(30))) sure = true; }
                else { GUILayout.Label("KSP closes, your saved games are backed up, version " + r.V + " is put in, and KSP starts again. Settings and places stay.", text); GUILayout.BeginHorizontal(); if (GUILayout.Button("Yes, do it", GUILayout.Height(30))) Go(r.V); if (GUILayout.Button("No", GUILayout.Height(30), GUILayout.Width(100))) sure = false; GUILayout.EndHorizontal(); }
            }
            bool l = GUILayout.Toggle(look, " Look for new versions when KSP starts"); if (l != look) { look = l; KCSet.Put("kcUpdateCheck", l ? "true" : "false"); }
            GUILayout.BeginHorizontal(); if (r != null && r.V > Now && r == Newest && GUILayout.Button("Skip this version")) { KCSet.Put("kcUpdateSkip", r.V.ToString()); show = false; } if (GUILayout.Button(r != null && r.V > Now ? "Later" : "Close")) show = false; GUILayout.EndHorizontal();
        }
    }
}
