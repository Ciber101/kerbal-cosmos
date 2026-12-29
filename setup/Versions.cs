// Kerbal Cosmos Setup, part 5: choosing a version. The versions used on this PC stay in %LOCALAPPDATA%\KerbalCosmos\versions, so that going back works
// without the internet and even when KSP does not start any more. Each version is put in by its own setup.
//   --switch <version> --game <folder>   gets that version and lets its setup do the change (the game's main menu calls this)
//   --wait-for <process>                 not before this program (KSP) has ended
//   --before <version>                   what was in the game before          --start   starts the game afterwards and looks whether it gets to the main menu
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Windows.Forms;

partial class KCSetup
{
    const string EXE = "Kerbal Cosmos Setup.exe";
    static string Store { get { return Path.Combine(Home, "versions"); } }
    static string StoreOf(Version v) { return Path.Combine(Store, v.ToString()); }
    static string ModOf(string dir) { return Path.Combine(dir, "GameData", "KerbalCosmos"); }
    /// <summary>This folder holds all of that version.</summary>
    static bool Whole(string dir, Version v) { return File.Exists(Path.Combine(dir, "setup", EXE)) && File.Exists(Path.Combine(dir, "setup", "setup.py")) && File.Exists(Path.Combine(ModOf(dir), "Plugins", "KerbalCosmos.dll")) && ModVersion(ModOf(dir)) == v.ToString(); }
    static List<Version> Kept() { try { return Directory.GetDirectories(Store).Select(d => KCReleases.Parse(Path.GetFileName(d))).Where(v => v != null && Whole(StoreOf(v), v)).OrderByDescending(v => v).ToList(); } catch (Exception) { return new List<Version>(); } }

    static void CopyTree(string from, string to, Func<string, bool> take)
    {
        foreach (string f in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
        {
            string r = f.Substring(from.Length).TrimStart('\\', '/').Replace('\\', '/'); if (!take(r)) continue; string t = Path.Combine(to, r.Replace('/', Path.DirectorySeparatorChar)); Directory.CreateDirectory(Path.GetDirectoryName(t));
            using (FileStream i = File.OpenRead(f)) using (FileStream o = File.Create(t)) i.CopyTo(o);
        }
    }
    static void DropDir(string d) { if (!Directory.Exists(d)) return; foreach (string f in Directory.GetFiles(d, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal); Directory.Delete(d, true); }

    /// <summary>The version this setup belongs to is kept, so that one can come back to it. Nothing is lost when that fails.</summary>
    void Keep(Version before)
    {
        try
        {
            Version v = KCReleases.Parse(ModVersion(ModOf(root))); if (v == null || v < KCReleases.First) return; string to = StoreOf(v);
            if (!Inside(root, Store)) { string tmp = to + ".new"; DropDir(tmp); CopyTree(ModOf(root), ModOf(tmp), Ships); CopyTree(Path.Combine(root, "setup"), Path.Combine(tmp, "setup"), r => !r.StartsWith("python/") && !r.StartsWith("__pycache__")); if (!Whole(tmp, v)) throw new IOException("not complete"); DropDir(to); Directory.Move(tmp, to); }
            File.WriteAllText(Path.Combine(to, "used.txt"), DateTime.UtcNow.ToString("s"));
            foreach (Version old in Kept().Where(x => !x.Equals(v) && !x.Equals(before)).OrderByDescending(x => File.Exists(Path.Combine(StoreOf(x), "used.txt")) ? File.GetLastWriteTimeUtc(Path.Combine(StoreOf(x), "used.txt")) : DateTime.MinValue).Skip(2)) DropDir(StoreOf(old));
        }
        catch (Exception e) { Say("This version could not be kept for going back to it later: " + e.Message, NOTE); }
    }

    // ================================================================ getting one
    List<KCReleases.Release> Releases()
    {
        ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072; var q = (HttpWebRequest)WebRequest.Create(KCReleases.LIST); q.UserAgent = "KerbalCosmosSetup"; q.Accept = "application/vnd.github+json"; q.Timeout = q.ReadWriteTimeout = 20000; if (q.Proxy != null) q.Proxy.Credentials = CredentialCache.DefaultCredentials;
        using (WebResponse r = q.GetResponse()) using (var s = new StreamReader(r.GetResponseStream(), Encoding.UTF8)) { var b = new char[4 << 20]; int n = s.ReadBlock(b, 0, b.Length); return KCReleases.Read(new string(b, 0, n)); }
    }
    /// <summary>That version complete on this PC: kept from before, or downloaded, checked and unpacked. Its folder.</summary>
    string Obtain(Version v)
    {
        string to = StoreOf(v); if (Whole(to, v)) { Say("Version " + v + " is on this PC already."); return to; }
        KCReleases.Release r = Releases().FirstOrDefault(x => x.V.Equals(v)); if (r == null) throw new SetupStop("Version " + v + " is not offered (any more) on " + KCReleases.PAGE);
        Directory.CreateDirectory(Store); string z = to + ".zip", tmp = to + ".new"; if (File.Exists(z)) File.Delete(z);
        try
        {
        Fetch(r.Url, z, r.Sha, "Kerbal Cosmos " + v); if (new FileInfo(z).Length != r.Size) throw new SetupStop("The download does not have the right size. Nothing was changed.");
        Say("The download is whole (checksum " + r.Sha.Substring(0, 12) + "...)."); DropDir(tmp); Unpack(z, tmp, "Kerbal-Cosmos-" + v + "/"); if (!Whole(tmp, v)) { DropDir(tmp); throw new SetupStop("The download of version " + v + " is not complete. Nothing was changed."); }
        DropDir(to); Directory.Move(tmp, to); return to;
        }
        finally { try { if (File.Exists(z)) File.Delete(z); DropDir(tmp); } catch (Exception) { } }
    }
    /// <summary>Only what lies in the one folder of the zip, and never outside of the target.</summary>
    static void Unpack(string zip, string to, string top)
    {
        string full = Path.GetFullPath(to).TrimEnd('\\', '/') + Path.DirectorySeparatorChar; long all = 0; int n = 0;
        using (ZipArchive a = ZipFile.OpenRead(zip))
            foreach (ZipArchiveEntry e in a.Entries)
            {
                string r = e.FullName.Replace('\\', '/'); if (r.EndsWith("/")) continue; all += e.Length; if (++n > 5000 || all > 3 * KCReleases.MOST) throw new SetupStop("The zip is too large. Nothing was changed.");
                if (!r.StartsWith(top, StringComparison.Ordinal) || r.IndexOf(':') >= 0 || r.Split('/').Any(x => x == ".." || x == "." || x == "")) throw new SetupStop("There is something in the zip that does not belong there (" + r + "). Nothing was changed.");
                string f = Path.GetFullPath(Path.Combine(to, r.Substring(top.Length).Replace('/', Path.DirectorySeparatorChar))); if (!f.StartsWith(full, IC)) throw new SetupStop("There is a file in the zip that would go elsewhere. Nothing was changed.");
                Directory.CreateDirectory(Path.GetDirectoryName(f)); using (Stream i = e.Open()) using (FileStream o = File.Create(f)) i.CopyTo(o);
            }
    }

    // ================================================================ the change
    /// <summary>Gets a version and hands over to its setup. start: KSP is started when it is done.</summary>
    void Switch(string game, Version v, bool start, int waitFor)
    {
        if (busy) return; game = KspRoot(game); if (game == null) { Say("STOPPED: the game was not found."); failed = 1; return; }
        string had = ModVersion(ModOf(game)), s = SeRoot(se.Text) ?? SeRoot(Last(1) ?? ""); busy = true; stopping = false; foreach (Control c in new Control[] { check, away, mods, models, play, versions, go }) c.Enabled = false; Bar(-1); Say("Kerbal Cosmos " + had + "  ->  " + v + "\n" + game + "\n");
        worker = new Thread(() =>
        {
            string wrong = null, dir = null; try { dir = Obtain(v); WaitForKsp(waitFor); } catch (WebException e) { wrong = "GitHub could not be reached: " + e.Message; } catch (Exception e) { wrong = e.Message; }
            try
            {
                BeginInvoke(new Action(() =>
                {
                    busy = false; Bar(-2); Status(""); foreach (Control c in new Control[] { check, away, mods, models, play, versions, go }) c.Enabled = true;
                    if (wrong == null)
                        try
                        {
                            string a = "--auto " + (GameCopy.State(game) == "done" ? "--update" : "--into") + " " + Quote(game) + (s != null ? " --se " + Quote(s) : " --no-se") + (had != null ? " --before " + had : "") + (start ? " --start" : "") + (batch ? " --batch" : "");
                            if (file != null) { file.Dispose(); file = null; } Process p = Process.Start(new ProcessStartInfo(Path.Combine(dir, "setup", EXE), a) { UseShellExecute = false, WorkingDirectory = Path.Combine(dir, "setup") }); if (batch) { p.WaitForExit(); failed = p.ExitCode; } Close(); return;
                        }
                        catch (Exception e) { wrong = "the setup of version " + v + " does not start: " + e.Message; }
                    failed = 1; Say("\nSTOPPED: " + wrong + "\nNothing was changed: the game still has version " + had + "."); if (batch) { Close(); return; }
                    if (start && MessageBox.Show("The change to version " + v + " did not work:\n" + wrong + "\n\nNothing was changed. Start the game with version " + had + "?", Text, MessageBoxButtons.YesNo) == DialogResult.Yes) { Run(game); Close(); }
                }));
            }
            catch (Exception) { }
        }) { IsBackground = true }; worker.Start();
    }
    static string Quote(string p) { return "\"" + p.TrimEnd('\\') + "\""; }
    void WaitForKsp(int id)
    {
        Status("waiting for KSP to close..."); try { if (id > 0) using (Process p = Process.GetProcessById(id)) if (p.ProcessName.StartsWith("KSP", IC)) p.WaitForExit(90000); } catch (ArgumentException) { }
        for (int i = 0; i < 180 && Running("KSP_x64", "KSP"); i++) { if (stopping) throw new SetupCancel(); if (i == 40) Say("KSP is still running. Close it, then it goes on by itself.", NOTE); Thread.Sleep(500); } Status(""); if (Running("KSP_x64", "KSP")) throw new SetupStop("KSP is still running."); Thread.Sleep(700);
    }
    void Run(string game) { try { Process.Start(new ProcessStartInfo(Path.Combine(game, "KSP_x64.exe")) { WorkingDirectory = game, UseShellExecute = false }); } catch (Exception e) { MessageBox.Show("The game does not start: " + e.Message, Text); } }

    // ================================================================ does it start
    static string Started(string game) { return Path.Combine(ModOf(game), "PluginData", "started.txt"); }
    /// <summary>Starts the game and stays in the background until it is at the main menu. When KSP ends before that, the way back is offered.</summary>
    void Watch(string game, Version before)
    {
        try { File.Delete(Started(game)); } catch (Exception) { } Run(game); Hide(); ShowInTaskbar = false; var since = Stopwatch.StartNew(); bool seen = false; var t = new System.Windows.Forms.Timer { Interval = 1500 };
        t.Tick += (s, e) =>
        {
            if (File.Exists(Started(game)) || since.Elapsed.TotalMinutes > 60) { t.Stop(); Close(); return; } bool on = Running("KSP_x64"); if (on) seen = true; if (on || !seen && since.Elapsed.TotalSeconds < 90) return; t.Stop();
            Version now = KCReleases.Parse(ModVersion(ModOf(game))); bool back = before != null && !before.Equals(now) && (before >= KCReleases.First);
            if (back && MessageBox.Show("KSP closed before it reached the main menu.\n\nIf you closed it yourself, all is well. If it crashed, version " + now + " may not work on this PC.\n\nGo back to version " + before + "?", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes) { Show(); ShowInTaskbar = true; Switch(game, before, true, 0); return; }
            Close();
        }; t.Start();
    }

    // ================================================================ saved games on the way back
    /// <summary>Going back to an older version: the saved games as they were with it, if the player wants them. The present ones are kept beside.</summary>
    void OlderSaves(string game, Version now, Version before)
    {
        if (batch || before == null || now == null || before <= now) return; string top = Path.Combine(game, "saves_backup_KerbalCosmos"), best = null; if (!Directory.Exists(top)) return;
        foreach (string d in Directory.GetDirectories(top).OrderBy(x => x, StringComparer.Ordinal)) { string f = Path.Combine(d, "version.txt"); Version v = File.Exists(f) ? KCReleases.Parse(File.ReadAllText(f).Trim()) : null; if (v != null && v <= now) best = d; } if (best == null) return;
        DialogResult r = DialogResult.Yes; string day = Path.GetFileName(best); Invoke(new Action(() => { r = MessageBox.Show(this, "Your saved games have been used with the newer version " + before + ". Version " + now + " may not understand everything in them.\n\nKeep them as they are now?\n\nYes: keep them (usually right).\nNo: take the copy from " + day.Substring(0, 10) + ", made before the update. What you have now is kept in another folder.", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question); })); if (r == DialogResult.Yes) return;
        string s = Path.Combine(game, "saves"), aside = Path.Combine(game, "saves_from_" + before + "_" + DateTime.Now.ToString("yyyy-MM-dd_HHmmss")), fresh = s + ".new"; DropDir(fresh); CopyTree(best, fresh, x => x != "version.txt"); Directory.Move(s, aside); try { Directory.Move(fresh, s); } catch (Exception) { Directory.Move(aside, s); throw; } Say("The saved games from " + day.Substring(0, 10) + " are back. The later ones are in " + aside, OK);
    }

    // ================================================================ the window with the versions
    readonly Button versions = Big("Versions...", 90);
    void Versions()
    {
        string game = Target; if (game == null) return; Version now = KCReleases.Parse(ModVersion(ModOf(game))); var all = new List<KCReleases.Release>(); string err = null; Cursor = Cursors.WaitCursor; try { all = Releases(); } catch (Exception e) { err = e.Message; } Cursor = Cursors.Default; List<Version> kept = Kept();
        using (var f = new Form { Text = "Versions of Kerbal Cosmos", Width = 560, Height = 420, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false, StartPosition = FormStartPosition.CenterParent, Font = Font })
        {
            var box = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Left = 14, Top = 40, Width = 300 }; var test = new CheckBox { Text = "Show test versions", Left = 330, Top = 42, AutoSize = true }; var notes = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Left = 14, Top = 74, Width = 516, Height = 250, BackColor = Color.White };
            var use = new Button { Text = "Use this version", Left = 270, Top = 336, Width = 150, Height = 30 }; var no = new Button { Text = "Cancel", Left = 430, Top = 336, Width = 100, Height = 30, DialogResult = DialogResult.Cancel }; f.CancelButton = no; var pick = new List<Version>();
            f.Controls.Add(new Label { Left = 14, Top = 14, Width = 516, Text = "This game has version " + (now == null ? "?" : now.ToString()) + "." + (err != null ? "  GitHub could not be reached: only versions on this PC." : "") }); f.Controls.AddRange(new Control[] { box, test, notes, use, no });
            Action fill = () => { pick.Clear(); box.Items.Clear(); foreach (Version v in all.Where(r => !r.Test || test.Checked).Select(r => r.V).Union(kept).OrderByDescending(v => v)) { KCReleases.Release r = all.FirstOrDefault(x => x.V.Equals(v)); pick.Add(v); box.Items.Add(v + (v.Equals(now) ? "   (in use)" : "") + (r != null && r.Test ? "   (test version)" : "") + (kept.Contains(v) ? "   (on this PC)" : "")); } if (box.Items.Count > 0) box.SelectedIndex = 0; else { notes.Text = "No other versions can be reached now."; use.Enabled = false; } };
            box.SelectedIndexChanged += (s, e) => { Version v = pick[box.SelectedIndex]; KCReleases.Release r = all.FirstOrDefault(x => x.V.Equals(v)); notes.Text = (r != null ? r.Notes : "Kept on this PC.").Replace("\n", "\r\n"); use.Enabled = !v.Equals(now); }; test.CheckedChanged += (s, e) => fill(); use.Click += (s, e) => { f.DialogResult = DialogResult.OK; }; fill();
            if (f.ShowDialog(this) != DialogResult.OK || box.SelectedIndex < 0) return; Switch(game, pick[box.SelectedIndex], false, 0);
        }
    }
}
