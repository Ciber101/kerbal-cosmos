// Kerbal Cosmos Setup: makes a game of its own for the mod. The player's KSP is copied into a new folder, Kerbal Cosmos goes into the copy,
// and its data is built there from the player's own SpaceEngine. KSP and SpaceEngine themselves are only read, never changed.
//  * "new game" (the normal way): Copy.cs   * "update": a game this setup made before   * "existing": straight into a KSP that is there (saves are backed up first)
// Command line:  --new <folder> | --update <folder> | --into <folder>    what to do (none: the window asks)
//                --ksp <folder> --se <folder>     your KSP and SpaceEngine (none: looked for)      --no-se    without SpaceEngine
//                --no-saves   --keep-clashes   --no-shortcut   --force (build the data again)   --remove (takes the mod out of --into / --update)
//                --auto  starts at once, closes when all is well       --batch  the same without any question (exit code 0: well, 1: wrong, 2: stopped)
//                --mods everything|full|small|needed    gets the other mods as well (Mods.cs), into the new game or the one to update
//                --switch <version> --game <folder> --wait-for <process> --before <version> --start     changing the version (Versions.cs)
//                --stop-after <n>  breaks a copy off after n files (for tests)
// Build: build.sh (mcs, and windres for the icon and the manifest: without one Windows takes everything called "Setup" for an installer
// and asks for administrator rights).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyTitle("Kerbal Cosmos Setup")]
[assembly: AssemblyProduct("Kerbal Cosmos")]

partial class KCSetup : Form
{
    const string PYTHON = "https://www.python.org/ftp/python/3.12.8/python-3.12.8-embed-amd64.zip", PYPI = "https://files.pythonhosted.org/packages/";
    static readonly string[,] LIBS =                                        // for Python 3.12, 64 bit: name, address, SHA-256
    {
        { "numpy", PYPI + "36/fa/8c9210162ca1b88529ab76b41ba02d433fd54fecaf6feb70ef9f124683f1/numpy-2.2.6-cp312-cp312-win_amd64.whl", "c1f9540be57940698ed329904db803cf7a402f3fc200bfe599334c9bd84a40b2" },
        { "pillow", PYPI + "8c/ce/e7dfc873bdd9828f3b6e5c2bbb74e47a98ec23cc5c74fc4e54462f0d9204/pillow-11.3.0-cp312-cp312-win_amd64.whl", "a6444696fce635783440b7f7a9fc24b3ad10a9ea3f0ab66c5905be1c19ccf17d" }
    };
    static readonly string Home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KerbalCosmos");
    static readonly StringComparison IC = StringComparison.OrdinalIgnoreCase;
    enum Way { New, Update, Into }

    readonly RadioButton wNew = new RadioButton { Text = "Make a new game for Kerbal Cosmos: a copy of my KSP. My own KSP stays exactly as it is.  (recommended)", AutoSize = true };
    readonly RadioButton wUp = new RadioButton { Text = "Update a Kerbal Cosmos game that this setup made", AutoSize = true };
    readonly RadioButton wInto = new RadioButton { Text = "Put the mod straight into a KSP that is there already (only if you keep a separate KSP for mods)", AutoSize = true };
    readonly ComboBox ksp = new ComboBox(), se = new ComboBox(), dest = new ComboBox(); readonly Label lKsp = Name0(), lSe = Name0(), lDest = Name0(); readonly Button bKsp = Browse(), bSe = Browse(), bDest = Browse();
    readonly CheckBox saves = new CheckBox { Text = "Bring copies of my saved games", AutoSize = true, Checked = true }, fit = new CheckBox { AutoSize = true, Checked = true, Visible = false }, icon = new CheckBox { Text = "Icon on the desktop", AutoSize = true, Checked = true }, anew = new CheckBox { Text = "Build the star data again", AutoSize = true };
    readonly Label room = new Label { AutoSize = true, Margin = new Padding(3, 5, 0, 5) }, status = new Label { AutoSize = true, Margin = new Padding(8, 12, 0, 0) }; readonly RichTextBox log = new RichTextBox(); readonly ProgressBar bar = new ProgressBar { Width = 160, Height = 18, Margin = new Padding(12, 10, 0, 0), Visible = false };
    readonly Button go = Big("Make the game", 130), check = Big("Check again", 95), play = Big("Start the game", 110), models = Big("Galaxies up close...", 130), away = Big("Remove...", 80), mods = Big("Get the mods...", 120); readonly TableLayoutPanel table = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, Padding = new Padding(10) };
    readonly System.Windows.Forms.Timer look = new System.Windows.Forms.Timer { Interval = 600 }; readonly string[] args; readonly string root; bool auto, busy, guessed = true, filling; readonly bool batch; volatile bool stopping; int failed; Process child; StreamWriter file; GameCopy scan; bool scanned; Thread worker; string ready;

    static Label Name0() { return new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft }; }
    static Button Browse() { return new Button { Text = "Browse...", Dock = DockStyle.Fill }; }
    static Button Big(string t, int w) { return new Button { Text = t, Width = w, Height = 30 }; }

    [STAThread]
    static int Main(string[] a)
    {
        Application.EnableVisualStyles(); Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException); KCSetup f = null;
        Application.ThreadException += (s, e) => { if (f != null) { f.failed = 1; f.Say("STOPPED: " + e.Exception.Message + "\n" + e.Exception.StackTrace); if (f.batch) f.Close(); } };
        f = new KCSetup(a); Application.Run(f); return f.failed;
    }

    KCSetup(string[] a)
    {
        args = a; batch = Has("--batch"); auto = batch || Has("--auto"); Text = "Kerbal Cosmos Setup"; Width = 860; Height = 680; MinimumSize = new Size(760, 520); Font = new Font("Segoe UI", 9f); StartPosition = FormStartPosition.CenterScreen;
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch (Exception) { }
        root = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\', '/'); if (!Directory.Exists(Path.Combine(root, "GameData")) && Directory.Exists(Path.Combine(root, "..", "GameData"))) root = Path.GetFullPath(Path.Combine(root, ".."));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 190)); table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 90)); int r = 0;
        var w = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Margin = new Padding(0, 0, 0, 6) }; w.Controls.AddRange(new Control[] { wNew, wUp, wInto }); Line(r++, w);
        Row(r++, lKsp, ksp, bKsp, "The folder with KSP_x64.exe in it"); Row(r++, lSe, se, bSe, "The SpaceEngine folder (with \"data\" and \"system\" in it)"); Row(r++, lDest, dest, bDest, "The folder for the new game (new or empty)");
        var c = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 4, 0, 0) }; c.Controls.AddRange(new Control[] { saves, icon, anew, fit }); Line(r++, c); Line(r++, room);
        log.ReadOnly = true; log.Dock = DockStyle.Fill; log.Font = new Font("Consolas", 9.5f); log.BackColor = Color.White; log.DetectUrls = true; log.LinkClicked += (s, e) => { try { Process.Start(e.LinkText); } catch (Exception) { } }; table.Controls.Add(log, 0, r); table.SetColumnSpan(log, 3); table.RowStyles.Add(new RowStyle(SizeType.Percent, 100)); r++;
        var b = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 6, 0, 0) }; b.Controls.AddRange(new Control[] { go, check, play, mods, versions, models, away, bar, status }); Line(r++, b); Controls.Add(table); AcceptButton = go; play.Visible = models.Visible = away.Visible = mods.Visible = false; versions.Visible = false; versions.Click += (s, e) => { if (!busy) Versions(); }; mods.Click += (s, e) => Mods();
        go.Click += (s, e) => { if (busy) Break(); else Start(false); }; check.Click += (s, e) => { if (!busy) Checks(true); }; away.Click += (s, e) => { if (!busy) Start(true); }; play.Click += (s, e) => Play(); models.Click += (s, e) => Models();
        look.Tick += (s, e) => { look.Stop(); if (!busy) Checks(true); }; EventHandler again = (s, e) => { if (!filling) { look.Stop(); look.Start(); } }; saves.CheckedChanged += again; fit.CheckedChanged += again;
        foreach (RadioButton x in new[] { wNew, wUp, wInto }) x.CheckedChanged += (s, e) => { if (((RadioButton)s).Checked) { Mode(); again(s, e); } };
        Shown += (s, e) =>
        {
            try { Directory.CreateDirectory(Home); file = new StreamWriter(Path.Combine(Home, "setup.log"), false, new UTF8Encoding(false)) { AutoFlush = true }; } catch (Exception) { }
            Begin2(); look.Stop(); Version to = KCReleases.Parse(Arg("--switch")); if (to != null) { int id; int.TryParse(Arg("--wait-for") ?? "", out id); Switch(Arg("--game"), to, Has("--start"), id); return; }
            if (auto) WaitShort(); Checks(true); if (auto) Start(Has("--remove"));
        };
        FormClosing += (s, e) =>
        {
            if (scan != null) scan.Stop = true; if (!busy) return; if (!batch && MessageBox.Show("The setup is still working. Stop it? You can start it again later and it goes on where it was.", Text, MessageBoxButtons.YesNo) != DialogResult.Yes) { e.Cancel = true; return; }
            stopping = true; if (copying != null) copying.Stop = true; Kill(); if (worker != null) worker.Join(5000);
        };
    }
    void Line(int r, Control c) { table.RowStyles.Add(new RowStyle(SizeType.AutoSize)); table.Controls.Add(c, 0, r); table.SetColumnSpan(c, 3); }
    void Row(int r, Label l, ComboBox box, Button b, string what)
    {
        table.RowStyles.Add(new RowStyle(SizeType.AutoSize)); box.Dock = DockStyle.Fill; box.Margin = new Padding(3, 4, 3, 3); b.Height = 25; table.Controls.Add(l, 0, r); table.Controls.Add(box, 1, r); table.Controls.Add(b, 2, r);
        b.Click += (s, e) =>
        {
            using (var d = new FolderBrowserDialog { ShowNewFolderButton = box == dest, Description = what })
            {
                try { if (Directory.Exists(box.Text)) d.SelectedPath = box.Text; } catch (Exception) { } if (d.ShowDialog() != DialogResult.OK) return; string p = d.SelectedPath;
                if (box == dest && Is == Way.New && GameCopy.State(p) == null) try { if (p.Length < 4 || Directory.GetFileSystemEntries(p).Length > 0) p = Path.Combine(p, "Kerbal Cosmos"); } catch (Exception) { }          // (a folder like D:\Games: a new one in it)
                box.Text = p;
            }
        };
        box.TextChanged += (s, e) => { if (filling) return; if (box == dest) guessed = false; look.Stop(); look.Start(); };
    }
    bool Has(string n) { return Array.IndexOf(args, n) >= 0; }
    string Arg(string n) { int i = Array.IndexOf(args, n); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
    static string[] Lines(string name) { try { return File.ReadAllLines(Path.Combine(Home, name)); } catch (Exception) { return new string[0]; } }
    static string Last(int k) { string[] l = Lines("folders.txt"); return k < l.Length ? l[k] : null; }
    /// <summary>The games this setup has made on this PC (also half finished ones).</summary>
    static List<string> Games() { return Lines("games.txt").Where(g => GameCopy.State(g) != null).ToList(); }
    static void Remember(string game) { try { Directory.CreateDirectory(Home); File.WriteAllLines(Path.Combine(Home, "games.txt"), new[] { game }.Concat(Games().Where(g => !g.Equals(game, IC)))); } catch (Exception) { } }

    Way Is { get { return wUp.Checked ? Way.Update : wInto.Checked ? Way.Into : Way.New; } }
    void Begin2()
    {
        filling = true; string into = Arg("--into"), up = Arg("--update"), nw = Arg("--new"); List<string> games = Games(); string half = games.FirstOrDefault(g => GameCopy.State(g) == "copying"), done = games.FirstOrDefault(g => GameCopy.State(g) == "done");
        if (nw != null && GameCopy.State(nw) == "done") { up = nw; nw = null; } if (Has("--no-saves")) saves.Checked = false; if (Has("--keep-clashes")) fit.Checked = false; if (Has("--no-shortcut")) icon.Checked = false; if (Has("--force")) anew.Checked = true;
        Fill(ksp, into ?? Arg("--ksp"), Last(0), KspFolders().Where(f => GameCopy.State(f) == null), KspRoot); if (Has("--no-se")) se.Text = ""; else Fill(se, Arg("--se"), Last(1), SeFolders(), SeRoot);
        (into != null ? wInto : up != null || nw == null && half == null && done != null ? wUp : wNew).Checked = true; filling = true;
        foreach (string g in games.Where(g => GameCopy.State(g) == "done")) dest.Items.Add(g);
        if (Is == Way.Update) dest.Text = up ?? done; else if (Is == Way.New) { dest.Text = nw ?? half ?? Suggest(40L << 30); guessed = nw == null && half == null; if (nw == null && half != null) { string f; if (GameCopy.Mark(half).TryGetValue("from", out f) && KspRoot(f) != null) ksp.Text = f; } }
        filling = false; Mode();
    }
    /// <summary>A place for the new game: the drive KSP is on when it has room, otherwise the one with the most.</summary>
    string Suggest(long need)
    {
        string best = null; long most = -1; try { string k = KspRoot(ksp.Text), own = k == null ? null : Path.GetPathRoot(k); foreach (DriveInfo d in DriveInfo.GetDrives()) { if (d.DriveType != DriveType.Fixed || !d.IsReady) continue; long f = d.AvailableFreeSpace; if (f > need && d.Name.Equals(own, IC)) f = long.MaxValue; if (f > most) { most = f; best = d.Name; } } } catch (Exception) { }
        string at = Path.Combine(best ?? "C:\\", "Games", "Kerbal Cosmos"), p = at; for (int i = 2; i < 100 && Directory.Exists(p) && GameCopy.Problem(p, null, null, null) != null; i++) p = at + " " + i; return p;
    }
    void Mode()
    {
        Way w = Is; bool n = w == Way.New, u = w == Way.Update; lKsp.Text = n ? "Your KSP (only read)" : "KSP to put it into"; lSe.Text = "Your SpaceEngine (only read)"; lDest.Text = n ? "Where the new game goes" : "Kerbal Cosmos game"; foreach (Control c in new Control[] { lKsp, ksp, bKsp }) c.Visible = !u; foreach (Control c in new Control[] { lDest, dest, bDest }) c.Visible = n || u;
        saves.Visible = icon.Visible = n; anew.Visible = !n; away.Visible = !n; room.Text = ""; go.Text = n ? "Make the game" : u ? "Update" : "Install / Update"; bool f = filling; filling = true; if (u && GameCopy.State(dest.Text) != "done" && dest.Items.Count > 0) dest.Text = (string)dest.Items[0]; if (n && GameCopy.State(dest.Text) == "done") { dest.Text = Suggest(40L << 30); guessed = true; } filling = f;
    }
    static void Fill(ComboBox box, string given, string last, IEnumerable<string> found, Func<string, string> rootOf)
    {
        var l = new List<string>(); foreach (string f in new[] { given, last }.Concat(found)) { string r = rootOf(f); if (r != null && !l.Exists(x => x.Equals(r, IC))) l.Add(r); }
        foreach (string f in l) box.Items.Add(f); box.Text = given ?? (l.Count > 0 ? l[0] : "");
    }

    // ================================================================ what is said
    static readonly Color OK = Color.FromArgb(20, 120, 40), BAD = Color.FromArgb(190, 30, 30), NOTE = Color.FromArgb(160, 95, 0), PLAIN = Color.FromArgb(30, 30, 30);
    void Say(string s) { Say(s, s.StartsWith("STOPPED") ? BAD : s.StartsWith("ONE MORE STEP") || s.StartsWith("Left out") ? NOTE : PLAIN); }
    void Say(string s, Color c)
    {
        if (InvokeRequired) { try { BeginInvoke(new Action<string, Color>(Say), s, c); } catch (Exception) { } return; }
        if (file != null) try { file.WriteLine(s); } catch (Exception) { } if (batch) Console.WriteLine(s); if (IsDisposed) return;
        log.SelectionStart = log.TextLength; log.SelectionLength = 0; log.SelectionColor = c; log.AppendText(s + "\n"); log.ScrollToCaret();
    }
    void Bar(int percent) { if (InvokeRequired) { try { BeginInvoke(new Action<int>(Bar), percent); } catch (Exception) { } return; } bar.Visible = percent != -2; bar.Style = percent < 0 ? ProgressBarStyle.Marquee : ProgressBarStyle.Continuous; if (percent >= 0) bar.Value = Math.Min(100, percent); }
    void Status(string s) { if (InvokeRequired) { try { BeginInvoke(new Action<string>(Status), s); } catch (Exception) { } return; } status.Text = s; }
    void Room(string s, bool bad) { if (InvokeRequired) { try { BeginInvoke(new Action<string, bool>(Room), s, bad); } catch (Exception) { } return; } room.Text = s; room.ForeColor = bad ? BAD : PLAIN; }
    static string GB(long b) { return b < 1L << 30 ? (b >> 20) + " MB" : (b / 1073741824.0).ToString("0.0", CultureInfo.InvariantCulture) + " GB"; }
    static string N(long n) { return n.ToString("#,0", CultureInfo.InvariantCulture); }

    // ================================================================ is everything there
    /// <summary>The game that gets the mod: the new one, the one to update, or the player's.</summary>
    string Target { get { if (Is == Way.Into) return KspRoot(ksp.Text); string d = dest.Text.Trim().Trim('"'); try { return d == "" ? null : Path.GetFullPath(d).TrimEnd('\\'); } catch (Exception) { return null; } } }
    /// <summary>Looks at all folders. False: it cannot be done like this.</summary>
    bool Checks(bool speak)
    {
        bool good = true; Action<bool, string> line = (ok, s) => { if (!ok) good = false; if (speak) Say((ok ? " ok       " : " PROBLEM  ") + s, ok ? OK : BAD); }; Action<string> note = s => { if (speak) Say(" note     " + s, NOTE); };
        Way w = Is; string k = KspRoot(ksp.Text), s0 = SeRoot(se.Text), t = Target, from = w == Way.Update ? t : k; bool made = w != Way.New && t != null || GameCopy.State(t ?? "") == "done"; ready = null;
        if (speak)
        {
            log.Clear(); Say("Kerbal Cosmos " + (ModVersion(Path.Combine(root, "GameData", "KerbalCosmos")) ?? "") + (w == Way.New ? "\nCopies your KSP into a new folder and puts the mod there. Your KSP and your SpaceEngine are only read.\nTo get rid of it later, delete the new folder.\n" : w == Way.Update ? "\nBrings a Kerbal Cosmos game up to date. Settings, places and saved games stay (the saved games are backed up first).\n" : "\nChanges the KSP you choose. Its saved games are backed up first. If this is your only KSP, take the first choice at the top.\n"));
        }
        if (!Directory.Exists(Path.Combine(root, "GameData", "KerbalCosmos")) || !File.Exists(Path.Combine(root, "setup", "setup.py"))) { line(false, "The other files of the download are not here. Unzip the whole download first (right click on the zip,"); if (speak) Say("          Extract All), then start the setup in the unzipped folder.", BAD); }
        if (w == Way.Update && (t == null || !File.Exists(Path.Combine(t, "KSP_x64.exe")) || GameCopy.State(t) != "done")) { line(false, t != null && GameCopy.State(t) == "copying" ? "The copy in this folder is not finished: take the first choice at the top to go on with it." : "Choose the folder of a game that this setup has made (for any other KSP take the third choice)."); from = null; }
        else if (w != Way.Update && k == null) line(false, ksp.Text.Trim() == "" ? "Kerbal Space Program was not found. Press Browse and choose the folder with KSP_x64.exe in it." : "There is no KSP_x64.exe in " + ksp.Text.Trim());
        if (from != null)
        {
            string v = KspVersion(from); bool right = v == null || v.StartsWith("1.12"); line(right, "Kerbal Space Program " + v + (right ? "" : ": Kerbal Cosmos needs version 1.12.5")); if (right && v != null && v != "1.12.5") note("Kerbal Cosmos was made for KSP 1.12.5");
            List<string> cl = Clashes(from); string names = string.Join(", ", cl.Select(ClashName)); if (w == Way.New && cl.Count > 0) { fit.Text = "Leave out what does not go together with it: " + names; fit.Visible = true; } else fit.Visible = false; if (cl.Count > 0 && (w != Way.New || !fit.Checked)) note(names + ": does not go together with Kerbal Cosmos (it changes the home planets)");
            List<string[]> miss = Missing(from); if (miss.Count == 0) line(true, "Real Solar System, Kopernicus and the other mods it needs");
            else if (speak)
            {
                bool n = w == Way.New; Color col = n ? NOTE : BAD; foreach (string[] m in miss) Say((n ? " to add   " : " missing  ") + m[0] + "   " + m[1], col);
                Say("          KSP needs all of them with Kerbal Cosmos." + (n ? " Your KSP does not have them, so they have to go into the NEW game\n          when it is made (not into your own KSP)." : ""), col);
                Say(n ? "          Make the game first. Then press \"Get the mods...\" here: that gets them all." : "          Press \"Get the mods...\" below: that gets them all. (Or use CKAN yourself, see MODS.md.)", col);
            }
            var nice = new List<string>(); for (int i = 0; i < NICE.GetLength(0); i++) if (!Any(from, NICE[i, 0])) nice.Add(NICE[i, 1]); if (nice.Count > 0) note("Planets look much better with " + string.Join(", ", nice) + " (free: \"Get the mods...\"" + (w == Way.New ? " when the game is made" : "") + ", or see MODS.md)");
            if (Inside(root, Path.Combine(from, "GameData"))) line(false, "The unzipped download lies in KSP's GameData folder: KSP would load it twice. Move it somewhere else.");
            if (w == Way.New && saves.Checked && !HasRss(from) && Directory.Exists(Path.Combine(from, "saves"))) note("Your saved games are from the small Kerbin. In the new game the real Earth is in its place, and craft on it or near\n          it would be inside the Earth. For a clean start take the tick at \"saved games\" away. (Your own KSP keeps them.)");
            if (miss.Count == 0 && made) ready = t;
        }
        if (s0 == null) { if (se.Text.Trim() == "") note("SpaceEngine was not found. Press Browse and choose its folder (the version on Steam). Without it there are no real stars,\n          galaxies and nebulae. You can also add it later."); else line(false, "This is not the SpaceEngine that Kerbal Cosmos needs (the version on Steam): there is no data\\catalogs\\Catalogs.pak in\n          " + se.Text.Trim()); } else line(true, "SpaceEngine");
        if (w == Way.New && k != null)
        {
            string p = GameCopy.Problem(dest.Text.Trim().Trim('"'), k, s0, root); if (p != null) line(false, p);
            else { string st = GameCopy.State(t), had; bool half = st == "copying"; saves.Enabled = !half; if (st == "done") line(false, "There is a finished Kerbal Cosmos game in this folder: take the second choice to update it, or another folder."); if (half) { note("A copy was begun here and not finished. Press the button and it goes on."); bool f = filling; filling = true; if (GameCopy.Mark(t).TryGetValue("saves", out had)) saves.Checked = had == "yes"; filling = f; } if (t.IndexOf("OneDrive", IC) >= 0) note("This folder is in OneDrive, which would upload the whole game. Another place is better."); if (st != "done") Measure(k, t); }
        }
        else if (scan != null) { scan.Stop = true; scan = null; }
        if (speak) Say(ready != null && ModVersion(Path.Combine(ready, "GameData", "KerbalCosmos")) != null && w != Way.New ? "\nThis game has everything it needs." : ""); play.Visible = ready != null && Directory.Exists(Path.Combine(ready, "GameData", "KerbalCosmos", "Plugins")); models.Visible = made && s0 != null && Script(t) != null; mods.Visible = made && w != Way.New; versions.Visible = w != Way.New && t != null && KCReleases.Parse(ModVersion(ModOf(t))) != null; return good;
    }

    GameCopy Plan(string k, string t) { var c = new GameCopy(k, t) { Saves = saves.Checked, Skip = root }; if (fit.Visible && fit.Checked) foreach (string x in Clashes(k)) c.NotThese.Add(x); return c; }
    /// <summary>Counts what has to be copied, beside the window.</summary>
    void Measure(string k, string t)
    {
        if (busy) return; if (scan != null) scan.Stop = true; GameCopy c = scan = Plan(k, t); scanned = false; Room("Looking how large your KSP is...", false); if (batch) return;
        new Thread(() =>
        {
            try
            {
                c.Scan(); long need = c.Need(); BeginInvoke(new Action(() =>
                {
                    if (scan != c || busy) return; scanned = true; long free = Win.Free(t); if (guessed && free >= 0 && free < need) { string b = Suggest(need); if (!b.Equals(t, IC) && Win.Free(b) > free) { filling = true; dest.Text = b; filling = false; look.Stop(); look.Start(); return; } }
                    Tell(c, need, free);
                }));
            }
            catch (SetupCancel) { }
            catch (Exception e) { Room(e.Message, true); }
        }) { IsBackground = true }.Start();
    }
    void Tell(GameCopy c, long need, long free) { bool bad = free >= 0 && free < need; Room("The copy: " + N(c.Files) + " files, " + GB(c.Bytes) + ". It needs " + GB(Math.Max(0, need)) + " with the star data. Free on " + Path.GetPathRoot(c.To) + " " + (free < 0 ? "unknown" : GB(free)) + (bad ? ": TOO LITTLE. Choose another drive." : "."), bad); }

    // ================================================================ the work
    volatile GameCopy copying;
    /// <summary>The setup that called this one is on its way out, and so may KSP be.</summary>
    static void WaitShort() { for (int i = 0; i < 20 && Running("KSP_x64", "KSP"); i++) Thread.Sleep(250); }
    void Kill() { try { if (child != null && !child.HasExited) child.Kill(); } catch (Exception) { } }
    void Break() { if (MessageBox.Show("Stop now? You can go on later where it was.", Text, MessageBoxButtons.YesNo) != DialogResult.Yes || !busy) return; stopping = true; if (copying != null) copying.Stop = true; Kill(); Status("stopping..."); }
    static bool Running(params string[] names) { foreach (string n in names) try { if (Process.GetProcessesByName(n).Length > 0) return true; } catch (Exception) { } return false; }

    void Start(bool remove)
    {
        if (busy) return; string k = KspRoot(ksp.Text), s = SeRoot(se.Text), t = Target; Way w = Is; bool clean = false, force = anew.Checked, link = icon.Checked;
        if (remove)
        {
            if (t == null || w == Way.New) { Checks(true); failed = 1; if (auto) Close(); return; }
            if (!batch) { if (w == Way.Update) { DialogResult d = MessageBox.Show("To get rid of the whole game just delete its folder:\n" + t + "\nYour own KSP does not need it.\n\nTake only the mod out of this game and leave the rest?", Text, MessageBoxButtons.YesNo); if (d != DialogResult.Yes) return; } DialogResult q = MessageBox.Show("Take Kerbal Cosmos out of " + t + "? Its saved games still open afterwards; craft at other stars wait in them until the mod is back.\n\nKeep your places and settings for later?", Text, MessageBoxButtons.YesNoCancel); if (q == DialogResult.Cancel) return; clean = q == DialogResult.No; }
        }
        else
        {
            if (!Checks(true) || s == null && batch && !Has("--no-se")) { failed = 1; if (batch) { if (s == null) Say("STOPPED: no SpaceEngine (--no-se goes on without it)"); Close(); } return; }
            if (s == null && !batch && !Has("--no-se") && MessageBox.Show("SpaceEngine was not found. Without it Kerbal Cosmos has no real stars, galaxies and nebulae.\n\nGo on without it? You can add it later: start this setup again and choose \"Update\".", Text, MessageBoxButtons.OKCancel) != DialogResult.OK) return;
            if (w == Way.Into && !auto && MessageBox.Show("This changes the KSP in\n" + t + "\n\nIts saved games are backed up first. Go on?", Text, MessageBoxButtons.OKCancel) != DialogResult.OK) return;
        }
        GameCopy plan = w == Way.New && !remove ? scan != null && scanned && t.Equals(scan.To, IC) ? scan : Plan(k, t) : null; bool have = plan != null && plan == scan && scanned; if (!have && scan != null) scan.Stop = true; scan = null;
        busy = true; stopping = false; foreach (Control c in new Control[] { check, away, anew, ksp, se, dest, bKsp, bSe, bDest, saves, fit, icon, wNew, wUp, wInto, play, models, mods, versions }) c.Enabled = false; if (!auto) go.Text = "Stop"; else go.Enabled = false; Bar(-1);
        worker = new Thread(() =>
        {
            string wrong = null; bool admin = false, stopped = false;
            try
            {
                if (Running("KSP_x64", "KSP")) throw new SetupStop("KSP is running. Close it, then press the button again."); try { Directory.CreateDirectory(Home); File.WriteAllLines(Path.Combine(Home, "folders.txt"), new[] { w == Way.Update ? Last(0) ?? "" : k, s ?? Last(1) ?? "" }); } catch (Exception) { }
                if (remove) Remove(t, s, clean);
                else
                {
                    if (plan != null) CopyGame(plan, have); else { string was = ModVersion(ModOf(t)), b = GameCopy.Backup(t, x => { }); if (b != null) { if (was != null) File.WriteAllText(Path.Combine(b, "version.txt"), was); Say("Backup of the saved games: " + b); } }
                    PutIn(t, s, force); Version bef = KCReleases.Parse(Arg("--before")); Keep(bef); OlderSaves(t, KCReleases.Parse(ModVersion(ModOf(t))), bef); if (plan != null) { GameCopy.SetMark(t, "done", plan.From, plan.Saves); Remember(t); if (link) Shortcut(t); } else if (GameCopy.State(t) != null) Remember(t);
                    string set = Arg("--mods"); if (set == ALL_OF_IT || set == FULL || set == SMALL || set == NEEDED_ONLY) GetMods(t, set); else if (set != null) throw new SetupStop("--mods needs one of: everything, full, small, needed");
                }
            }
            catch (SetupCancel) { stopped = true; }
            catch (UnauthorizedAccessException e) { admin = w == Way.Into; wrong = "Windows does not let the setup write there: " + e.Message; }
            catch (IOException e) { int h = e.HResult & 0xFFFF; wrong = h == 0x70 || h == 0x27 ? "The disk is full: " + e.Message : h == 0x20 || h == 0x21 ? "A file is in use. Is KSP still running? " + e.Message : e.Message; }
            catch (Exception e) { wrong = e.Message; }
            copying = null; try { BeginInvoke(new Action(() => End(wrong, stopped, admin, remove, t, w))); } catch (Exception) { }
        }) { IsBackground = true }; worker.Start();
    }

    void CopyGame(GameCopy c, bool scanned)
    {
        copying = c; c.Note = Say; c.Stop = stopping; int n; if (int.TryParse(Arg("--stop-after") ?? "", out n)) c.StopAfter = n; if (!scanned) { Say("Looking what is in " + c.From); c.Scan(); }
        long need = c.Need(), free = Win.Free(c.To); if (free >= 0 && free < need) throw new SetupStop("The new game needs " + GB(need) + " but only " + GB(free) + " are free on " + Path.GetPathRoot(c.To) + ". Choose another drive or make room.");
        if (c.To.Length + 1 + c.Longest > 258) Say("The folder of the new game has a long name. KSP cannot open files with more than 259 letters in their path: a shorter one like C:\\Games\\KC is safer.", NOTE);
        Say("Copying " + N(c.Files) + " files (" + GB(c.Bytes) + ")\n  from " + c.From + "  (only read)\n  to   " + c.To); if (c.Left.Count > 0) Say("  staying behind: " + string.Join(", ", c.Left)); Remember(c.To);
        var clock = Stopwatch.StartNew(); long last = -1000, start = -1; c.Tick = () => { long ms = clock.ElapsedMilliseconds; if (ms - last < 300) return; last = ms; long have = c.Now; if (start < 0) start = have; double sp = ms > 4000 && have > start ? (have - start) / (double)ms : 0; Bar(c.Bytes > 0 ? (int)(100.0 * have / c.Bytes) : 0); Status(N(c.DoneFiles) + " of " + N(c.Files) + " files, " + GB(have) + " of " + GB(c.Bytes) + (sp > 0 ? ", " + TimeLeft((c.Bytes - have) / sp / 1000) : "")); };
        c.Run(); Remember(c.To); Bar(-1); Status(""); Say("Copied. " + (c.Failed.Count == 0 ? "All files are there." : c.Failed.Count + " files are not in the copy:"), c.Failed.Count == 0 ? OK : NOTE); foreach (string f in c.Failed) Say("  " + f, NOTE);
    }
    static string TimeLeft(double s) { return s < 60 ? "less than a minute left" : "about " + (int)Math.Ceiling(s / 60) + " minutes left"; }

    void End(string wrong, bool stopped, bool admin, bool remove, string t, Way w)
    {
        busy = false; child = null; Bar(-2); Status(""); foreach (Control c in new Control[] { go, check, away, anew, ksp, se, dest, bKsp, bSe, bDest, saves, fit, icon, wNew, wUp, wInto, play, models, mods, versions }) c.Enabled = true; failed = wrong != null ? 1 : stopped ? 2 : 0; Mode();
        if (stopped)
        {
            Say("\nStopped. Press the button to go on."); if (!batch && w == Way.New && GameCopy.State(t) == "copying" && MessageBox.Show("Keep what was copied so far, so that you can go on later?\n\n\"No\" deletes the unfinished copy in " + t + ". Your own KSP is not touched.", Text, MessageBoxButtons.YesNo) == DialogResult.No) { try { Cursor = Cursors.WaitCursor; GameCopy.Clean(t); Say("The unfinished copy is deleted."); } catch (Exception e) { Say("STOPPED: " + e.Message); } Cursor = Cursors.Default; }
        }
        else if (wrong != null)
        {
            Say("\nSTOPPED: " + wrong); Say((w == Way.New ? "Your own KSP has not been changed. " : "") + "When it is solved press the button again: it goes on where it was.\nThis text is also in " + Path.Combine(Home, "setup.log"));
            if (admin && !batch && MessageBox.Show("Windows does not let the setup write into this KSP. Start it again as administrator?", Text, MessageBoxButtons.YesNo) == DialogResult.Yes)
                try { Process.Start(new ProcessStartInfo(Application.ExecutablePath, "--into \"" + t.TrimEnd('\\') + "\" --se \"" + se.Text.TrimEnd('\\') + "\"" + (remove ? "" : " --auto")) { UseShellExecute = true, Verb = "runas" }); auto = true; } catch (Exception) { return; }
            else if (!batch) { if (Has("--before") && ModVersion(ModOf(t)) == Arg("--before")) Say("The game still has version " + Arg("--before") + " and can be used as before.", NOTE); return; }
        }
        else if (!remove)
        {
            // from now on the window is about the finished game
            if (w == Way.New) { filling = true; if (!dest.Items.Contains(t)) dest.Items.Insert(0, t); wUp.Checked = true; dest.Text = t; filling = false; } Mode(); string had = log.Text; List<string[]> miss = Missing(t);
            Say("\n" + (w == Way.New ? "The new game is made: " + t : "Kerbal Cosmos is up to date in " + t), OK); if (w == Way.New) Say("Your own KSP was only read. To get rid of the new game, delete its folder. The new game does not need Steam.");
            if (miss.Count > 0) { Say("\nBEFORE YOU START IT, these mods have to go into " + t, BAD); foreach (string[] m in miss) Say("  " + m[0] + "   " + m[1], BAD); Say("Press \"Get the mods...\" below: that gets them all, and the ones for the full look too.", BAD); }
            else Say("\nPress \"Start the game\"" + (w == Way.New && icon.Checked ? " or the icon \"" + LinkName(t) + "\" on your desktop" : "") + ". The first start takes some minutes longer than later ones.", OK);
            Say("In flight press F7 to leave your craft and fly to any star. The star button in KSP's toolbar has the help and the settings."); play.Visible = miss.Count == 0; mods.Visible = true; models.Visible = Script(t) != null; look.Stop();
        }
        if (auto && Has("--start") && wrong == null && !stopped && !remove) { Watch(t, KCReleases.Parse(Arg("--before"))); return; }
        if (auto) Close();
    }

    // ================================================================ the finished game
    void Play() { string t = Target; try { Process.Start(new ProcessStartInfo(Path.Combine(t, "KSP_x64.exe")) { WorkingDirectory = t, UseShellExecute = false }); } catch (Exception e) { Say("STOPPED: the game does not start: " + e.Message); } }
    static string LinkName(string game) { string n = Path.GetFileName(game); return n.IndexOf("Kerbal Cosmos", IC) >= 0 ? n : "Kerbal Cosmos (" + n + ")"; }
    [ComImport, Guid("00021401-0000-0000-C000-000000000046")] class ShellLink { }
    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
    interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder f, int n, IntPtr d, int flags); void GetIDList(out IntPtr l); void SetIDList(IntPtr l); void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder s, int n); void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string s);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder s, int n); void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string s); void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder s, int n); void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string s);
        void GetHotkey(out short k); void SetHotkey(short k); void GetShowCmd(out int c); void SetShowCmd(int c); void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder s, int n, out int i); void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string s, int i);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string s, int r); void Resolve(IntPtr h, int f); void SetPath([MarshalAs(UnmanagedType.LPWStr)] string s);
    }
    /// <summary>An icon on the desktop that starts the copy itself: not Steam, not KSP's launcher.</summary>
    void Shortcut(string game)
    {
        string f = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), LinkName(game) + ".lnk"); string err = null;
        var t = new Thread(() => { try { var l = (IShellLinkW)new ShellLink(); l.SetPath(Path.Combine(game, "KSP_x64.exe")); l.SetWorkingDirectory(game); l.SetDescription("Kerbal Space Program with Kerbal Cosmos"); ((System.Runtime.InteropServices.ComTypes.IPersistFile)l).Save(f, true); } catch (Exception e) { err = e.Message; } }); t.SetApartmentState(ApartmentState.STA); t.Start(); t.Join(15000);
        if (File.Exists(f)) Say("Icon on the desktop: " + LinkName(game)); else Say("No icon could be put on the desktop (" + (err ?? "no answer from Windows") + "). Start " + Path.Combine(game, "KSP_x64.exe") + " instead.", NOTE);
    }
    const string SCRIPT = "KerbalCosmos_ModelHarvest";
    static string Script(string game) { if (game == null) return null; string f = Path.Combine(game, "GameData", "KerbalCosmos", "PluginData", SCRIPT + ".se"); return File.Exists(f) ? f : null; }
    /// <summary>SpaceEngine saves its galaxy models only while it shows them. A script of ours can fly it past all of them, but it has to lie in SpaceEngine's own folder:
    /// the only thing that is ever written there, and only after this question.</summary>
    void Models()
    {
        string s = SeRoot(se.Text), f = Script(Target); if (s == null || f == null) return; string to = Path.Combine(s, "addons", "scripts", SCRIPT + ".se");
        if (MessageBox.Show("Galaxies and nebulae up close, and the band of the Milky Way, need models that SpaceEngine makes and saves while it shows them. Once is enough.\n\nMay the setup put one small text file into SpaceEngine? Nothing else is changed there, and you can delete it afterwards:\n" + to + "\n\nThen start SpaceEngine, press ~ (the console opens), type\n     run " + SCRIPT + "\nand leave it running until it is back at the Earth (30 to 60 minutes). Kerbal Cosmos finds the models by itself.", Text, MessageBoxButtons.OKCancel) != DialogResult.OK) return;
        try { Directory.CreateDirectory(Path.GetDirectoryName(to)); File.Copy(f, to, true); Say("The script is in SpaceEngine. Start SpaceEngine, press ~ and type:  run " + SCRIPT, OK); } catch (Exception e) { Say("STOPPED: the script could not be put there (" + e.Message + "). Copy it yourself from " + f); }
    }
}
