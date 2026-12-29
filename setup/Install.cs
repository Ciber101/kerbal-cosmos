// Kerbal Cosmos Setup, part 3: where things are on this PC, what a game needs, the mod's files, and the data from SpaceEngine.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

partial class KCSetup
{
    // ================================================================ where things are
    static string Reg(string key, string name) { try { return Registry.GetValue(key, name, null) as string; } catch (Exception) { return null; } }
    /// <summary>KSP's folder from what was typed or chosen: itself, one it lies in (GameData chosen), or one that has it inside.</summary>
    static string KspRoot(string p) { return Around(p, "KSP_x64.exe", "Kerbal Space Program", Path.Combine("steamapps", "common", "Kerbal Space Program"), Path.Combine("common", "Kerbal Space Program")); }
    static string SeRoot(string p) { return Around(p, Path.Combine("data", "catalogs", "Catalogs.pak"), "SpaceEngine", Path.Combine("steamapps", "common", "SpaceEngine"), Path.Combine("common", "SpaceEngine")); }
    static string Around(string p, string what, params string[] inside)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(p)) return null; p = Path.GetFullPath(p.Trim().Trim('"')); for (string d = p; d != null; d = Path.GetDirectoryName(d)) if (File.Exists(Path.Combine(d, what))) return d;
            foreach (string s in inside) if (File.Exists(Path.Combine(p, s, what))) return Path.Combine(p, s);
        }
        catch (Exception) { }
        return null;
    }
    static List<string> SteamLibs()
    {
        var l = new List<string>(); Action<string> add = p => { try { p = Path.GetFullPath(p); if (!l.Exists(x => x.Equals(p, IC))) l.Add(p); } catch (Exception) { } };
        foreach (string s in new[] { Reg(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath"), Reg(@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath"), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam") })
        {
            if (string.IsNullOrEmpty(s) || !Directory.Exists(s)) continue; add(s);
            foreach (string v in new[] { "steamapps", "config" })
                try { string f = Path.Combine(s, v, "libraryfolders.vdf"); if (File.Exists(f)) foreach (Match m in Regex.Matches(File.ReadAllText(f), "\"(?:path|\\d+)\"\\s+\"([^\"]+)\"")) { string p = m.Groups[1].Value.Replace("\\\\", "\\"); if (p.IndexOfAny(new[] { '\\', '/' }) >= 0) add(p); } } catch (Exception) { }      // (older Steam writes "1" "D:\\Games")
        }
        return l;
    }
    static IEnumerable<string> SeFolders() { return SteamLibs().Select(l => Path.Combine(l, "steamapps", "common", "SpaceEngine")).Concat(Drives("SpaceEngine", "Games\\SpaceEngine")); }
    static IEnumerable<string> KspFolders()
    {
        var l = SteamLibs().Select(x => Path.Combine(x, "steamapps", "common", "Kerbal Space Program")).ToList();
        try { using (RegistryKey g = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\GOG.com\Games")) if (g != null) foreach (string n in g.GetSubKeyNames()) using (RegistryKey q = g.OpenSubKey(n)) l.Add(q.GetValue("path") as string); } catch (Exception) { }
        try { foreach (string f in Directory.GetFiles(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Epic", "EpicGamesLauncher", "Data", "Manifests"), "*.item")) l.Add(Json(File.ReadAllText(f), "InstallLocation").FirstOrDefault()); } catch (Exception) { }
        try { l.AddRange(Json(File.ReadAllText(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CKAN", "config.json")), "Path")); } catch (Exception) { }
        return l.Concat(Drives("Kerbal Space Program", "KSP", "Games\\Kerbal Space Program", "GOG Games\\Kerbal Space Program", "Epic Games\\KerbalSpaceProgram"));
    }
    static IEnumerable<string> Json(string t, string key) { foreach (Match m in Regex.Matches(t, "\"" + key + "\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\"")) yield return m.Groups[1].Value.Replace("\\\\", "\\").Replace("\\/", "/"); }
    static List<string> Drives(params string[] sub) { var l = new List<string>(); try { foreach (DriveInfo d in DriveInfo.GetDrives()) if (d.DriveType == DriveType.Fixed && d.IsReady) foreach (string s in sub) l.Add(Path.Combine(d.Name, s)); } catch (Exception) { } return l; }

    // ================================================================ is everything there
    static bool Any(string k, string what) { try { string d = Path.Combine(k, "GameData", Path.GetDirectoryName(what)); return Directory.Exists(d) && Directory.GetFileSystemEntries(d, Path.GetFileName(what)).Length > 0; } catch (Exception) { return false; } }
    static bool Mentions(string f, string word) { try { return File.Exists(f) && Encoding.GetEncoding(28591).GetString(File.ReadAllBytes(f)).IndexOf(word, StringComparison.Ordinal) >= 0; } catch (Exception) { return false; } }
    static string KspVersion(string k) { try { Match m = Regex.Match(File.ReadAllText(Path.Combine(k, "readme.txt")), @"^\s*Version\s+(\d+\.\d+\.\d+)", RegexOptions.Multiline); return m.Success ? m.Groups[1].Value : null; } catch (Exception) { return null; } }
    static string ModVersion(string kc) { try { Match m = Regex.Match(File.ReadAllText(Path.Combine(kc, "KerbalCosmos.version")), "\"VERSION\"\\s*:\\s*\\{([^}]*)\\}"); return m.Success ? string.Join(".", Regex.Matches(m.Groups[1].Value, @"\d+").Cast<Match>().Take(3).Select(x => x.Value)) : null; } catch (Exception) { return null; } }
    static readonly string[,] NEEDED =                                      // what to look for in GameData, its name, where it is
    {
        { "ModuleManager*.dll", "Module Manager", "https://ksp.sarbian.com/jenkins/job/ModuleManager/" }, { "000_Harmony/0Harmony.dll", "Harmony 2", "https://github.com/KSPModdingLibs/HarmonyKSP/releases" },
        { "Kopernicus/Plugins/Kopernicus.dll", "Kopernicus", "https://github.com/Kopernicus/Kopernicus/releases" }, { "ModularFlightIntegrator/*.dll", "Modular Flight Integrator", "https://ksp.sarbian.com/jenkins/job/ModularFlightIntegrator/" },
        { "RealSolarSystem/RealSolarSystem.cfg", "Real Solar System", "https://github.com/KSP-RO/RealSolarSystem/releases" }, { "RSS-Textures/*", "Real Solar System's textures (RSS-Textures)", "https://github.com/KSP-RO/RSS-Textures/releases" }
    };
    static readonly string[,] NICE = { { "ParallaxContinued/*", "Parallax Continued" }, { "Scatterer/config/config.cfg", "Scatterer (with its settings)" }, { "EnvironmentalVisualEnhancements/Plugins/*", "EVE Redux" }, { "RSSVE/*", "RSSVE" } };
    /// <summary>Mods that move or replace the home planets, by their folder in GameData.</summary>
    static readonly string[,] CLASH = { { "KSRSS", "KSRSS" }, { "JNSQ", "JNSQ" }, { "GPP", "Galileo's Planet Pack" }, { "GPP_Secondary", "GPP Secondary" }, { "OPM", "Outer Planets Mod" }, { "SigmaDimensions", "Sigma Dimensions" }, { "BeyondHome", "Beyond Home" }, { "MPE", "Minor Planets Expansion" }, { "Principia", "Principia" } };

    /// <summary>What a game still lacks: name and where to get it.</summary>
    static List<string[]> Missing(string k)
    {
        var l = new List<string[]>(); for (int i = 0; i < NEEDED.GetLength(0); i++) if (!Any(k, NEEDED[i, 0])) l.Add(new[] { NEEDED[i, 1], NEEDED[i, 2] });
        string kop = Path.Combine(k, "GameData", "Kopernicus", "Plugins", "Kopernicus.dll"); if (Mentions(kop, "KSPTextureLoader") && !Any(k, "KSPTextureLoader/*")) l.Add(new[] { "KSPTextureLoader", "https://github.com/Phantomical/KSPTextureLoader/releases" }); return l;
    }
    static List<string> Clashes(string k) { var l = new List<string>(); for (int i = 0; i < CLASH.GetLength(0); i++) if (Directory.Exists(Path.Combine(k, "GameData", CLASH[i, 0]))) l.Add(CLASH[i, 0]); return l; }
    static string ClashName(string dir) { for (int i = 0; i < CLASH.GetLength(0); i++) if (CLASH[i, 0] == dir) return CLASH[i, 1]; return dir; }
    static bool HasRss(string k) { return Any(k, "RealSolarSystem/RealSolarSystem.cfg"); }
    static bool Inside(string p, string dir) { char[] e = { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }; return (Path.GetFullPath(p).TrimEnd(e) + Path.DirectorySeparatorChar).StartsWith(Path.GetFullPath(dir).TrimEnd(e) + Path.DirectorySeparatorChar, IC); }

    // ================================================================ the mod and its data
    /// <summary>The mod into a game (the separate one, or one chosen by the player), then the data.</summary>
    void PutIn(string game, string s, bool force)
    {
        string src = Path.Combine(root, "GameData", "KerbalCosmos"), dst = Path.Combine(game, "GameData", "KerbalCosmos");
        if (!Inside(Win.Real(Directory.Exists(dst) ? dst : Path.Combine(game, "GameData")), Win.Real(game))) throw new SetupStop(dst + " is a link to another folder. Kerbal Cosmos does not write through links: remove it first.");
        if (!GameCopy.Within(src, dst)) { Say("Putting Kerbal Cosmos into " + dst); CopyMod(src, dst); }
        if (s == null) { Say("SpaceEngine is not here: no real stars, galaxies and nebulae yet. When you have it, start this setup again and choose Update.", NOTE); return; }
        string py = Python(); Say("Building the star data from your SpaceEngine. The first time this takes a few minutes.");
        var p = new ProcessStartInfo(py, "-u \"" + Path.Combine(root, "setup", "setup.py") + "\"" + (force ? " --force" : "")) { WorkingDirectory = Path.Combine(root, "setup") }; p.EnvironmentVariables["KC_SE"] = s; p.EnvironmentVariables["KC_KSP"] = game;
        int r = Exec(p, Say); if (stopping) throw new SetupCancel(); if (r != 0) throw new Exception("the star data could not be built (see above)");
        foreach (string f in new[] { "stars.bin", "dso.bin", "built.txt" }) if (!File.Exists(Path.Combine(dst, "PluginData", f))) throw new Exception("the star data is not complete: " + f + " is missing (see above)");
    }

    /// <summary>The mod's files into KSP. The player's own files are never touched, those of an older version that are gone now are taken away.</summary>
    static void CopyMod(string src, string dst)
    {
        string data = Path.Combine(dst, "PluginData"), list = Path.Combine(data, "files.txt"), mine = Path.Combine(data, "my_settings.cfg"), cfg = Path.Combine(dst, "Settings.cfg"), shipped = Path.Combine(data, "Settings.shipped.cfg"); Directory.CreateDirectory(data);
        string test = Path.Combine(data, "write.test"); File.WriteAllText(test, ""); File.Delete(test);
        // what was changed by hand in Settings.cfg since the last setup moves into the player's own file
        if (File.Exists(cfg) && File.Exists(shipped))
        {
            Dictionary<string, string> now = Values(cfg), then = Values(shipped), own = Values(mine); bool any = false; string w; foreach (KeyValuePair<string, string> v in now) if (then.TryGetValue(v.Key, out w) && w != v.Value) { own[v.Key] = v.Value; any = true; }
            if (any) File.WriteAllText(mine, "// Your own settings: they go before those in Settings.cfg and stay when Kerbal Cosmos is updated.\r\nKC_SETTINGS\r\n{\r\n" + string.Concat(own.Select(v => "\t" + v.Key + " = " + v.Value + "\r\n")) + "}\r\n");
        }
        string[] old = File.Exists(list) ? File.ReadAllLines(list) : new string[0]; var files = new List<string>(); string work = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(dst)), "KerbalCosmos_update"), fresh = Path.Combine(work, "new"), was = Path.Combine(work, "old");
        // all new files are laid out and compared first; only then they change places with the old ones, and if anything goes wrong the old ones come back
        Undo(work, dst); foreach (string f in Directory.GetFiles(src, "*", SearchOption.AllDirectories))
        {
            string r = f.Substring(src.Length).TrimStart('\\', '/').Replace('\\', '/'); if (!Ships(r)) continue; string to = Path.Combine(fresh, r.Replace('/', Path.DirectorySeparatorChar)); Directory.CreateDirectory(Path.GetDirectoryName(to));
            using (FileStream i = File.OpenRead(f)) using (FileStream o = File.Create(to)) { i.CopyTo(o); o.Flush(true); } if (Sha(f) != Sha(to)) throw new IOException(r + " was not copied right. The disk may have a fault."); files.Add(r);                 // (as a stream: without Windows' mark "from the internet")
        }
        File.WriteAllLines(Path.Combine(work, "going.txt"), files);
        try
        {
            foreach (string r in files) { string n = r.Replace('/', Path.DirectorySeparatorChar), to = Path.Combine(dst, n), b = Path.Combine(was, n); Directory.CreateDirectory(Path.GetDirectoryName(to)); if (File.Exists(to)) { File.SetAttributes(to, FileAttributes.Normal); Directory.CreateDirectory(Path.GetDirectoryName(b)); File.Move(to, b); } File.Move(Path.Combine(fresh, n), to); }
            foreach (string r in old) if (r != "" && !r.Contains("..") && !r.Contains(":") && !files.Contains(r)) { string n = r.Replace('/', Path.DirectorySeparatorChar), f = Path.Combine(dst, n), b = Path.Combine(was, n); if (File.Exists(f)) { File.SetAttributes(f, FileAttributes.Normal); Directory.CreateDirectory(Path.GetDirectoryName(b)); File.Move(f, b); } }
            Thread.Sleep(300); foreach (string r in files) if (!File.Exists(Path.Combine(dst, r.Replace('/', Path.DirectorySeparatorChar)))) throw new Exception(r + " has vanished right after it was copied. A virus scanner may have taken it: allow the folder " + dst + " there, then press the button again.");
        }
        catch (Exception) { Undo(work, dst); throw; }
        File.Delete(Path.Combine(work, "going.txt")); File.WriteAllLines(list, files); if (File.Exists(cfg)) File.Copy(cfg, shipped, true); try { DropDir(work); } catch (Exception) { }
    }
    /// <summary>What of the mod's folder comes with the mod (the rest of PluginData is made on this PC).</summary>
    static bool Ships(string r) { return !r.StartsWith("PluginData/") || r.StartsWith("PluginData/Shaders/") || r.EndsWith(".dll") || r.EndsWith(".png"); }
    /// <summary>An exchange of files that was not finished (also one cut off by a power failure) is taken back.</summary>
    static void Undo(string work, string dst)
    {
        string going = Path.Combine(work, "going.txt"), was = Path.Combine(work, "old"), fresh = Path.Combine(work, "new");
        if (File.Exists(going))
        {
            foreach (string r in File.ReadAllLines(going)) { if (r == "" || r.Contains("..") || r.Contains(":")) continue; string n = r.Replace('/', Path.DirectorySeparatorChar); if (!File.Exists(Path.Combine(fresh, n)) && File.Exists(Path.Combine(dst, n))) File.Delete(Path.Combine(dst, n)); }
            if (Directory.Exists(was)) foreach (string f in Directory.GetFiles(was, "*", SearchOption.AllDirectories)) { string to = Path.Combine(dst, f.Substring(was.Length).TrimStart('\\', '/')); Directory.CreateDirectory(Path.GetDirectoryName(to)); if (File.Exists(to)) File.Delete(to); File.Move(f, to); } File.Delete(going);
        }
        DropDir(work);
    }
    static Dictionary<string, string> Values(string f)
    {
        var d = new Dictionary<string, string>(); if (File.Exists(f)) foreach (string l in File.ReadAllLines(f)) { string t = l; int c = t.IndexOf("//", StringComparison.Ordinal); if (c >= 0) t = t.Substring(0, c); int e = t.IndexOf('='); if (e > 0) d[t.Substring(0, e).Trim()] = t.Substring(e + 1).Trim(); } return d;
    }

    void Remove(string k, string s, bool clean)
    {
        string dst = Path.Combine(k, "GameData", "KerbalCosmos"), data = Path.Combine(dst, "PluginData"); var keep = new Dictionary<string, byte[]>();
        if (!clean) foreach (string n in new[] { "places.cfg", "my_settings.cfg" }) { string f = Path.Combine(data, n); if (File.Exists(f)) keep[f] = File.ReadAllBytes(f); }
        if (Directory.Exists(dst)) { Say("Removing " + dst); foreach (string f in Directory.GetFiles(dst, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal); Directory.Delete(dst, true); }
        if (keep.Count > 0) { Directory.CreateDirectory(data); foreach (KeyValuePair<string, byte[]> f in keep) File.WriteAllBytes(f.Key, f.Value); Say("Kept: " + string.Join(", ", keep.Keys.Select(Path.GetFileName)) + " in " + data); }
        if (s != null) { string f = Path.Combine(s, "addons", "scripts", "KerbalCosmos_ModelHarvest.se"); if (File.Exists(f)) File.Delete(f); }
        string py = Path.Combine(Home, "python"); if (Directory.Exists(py)) { Say("Removing the private Python"); Directory.Delete(py, true); } Say("Kerbal Cosmos is removed. The other mods stay.", OK);
    }

    // ================================================================ Python
    string Python()
    {
        string own = Path.Combine(Home, "python"); foreach (string d in new[] { own, Path.Combine(root, "setup", "python") }) { string p = Path.Combine(d, "python.exe"); if (File.Exists(p) && Works(p)) return p; }
        foreach (string p in new[] { "python", "py", "python3" }) if (Works(p)) { Say("Using the Python that is on this PC already."); return p; }
        Say("Getting a private Python (30 MB, only this once) into " + own); string tmp = own + ".new", get = Path.Combine(Home, "download"); if (Directory.Exists(tmp)) Directory.Delete(tmp, true); Directory.CreateDirectory(tmp); Directory.CreateDirectory(get);
        string z = Path.Combine(get, "python.zip"), lib = Path.Combine(tmp, "Lib", "site-packages"); Fetch(PYTHON, z, null, "Python"); ZipFile.ExtractToDirectory(z, tmp); Directory.CreateDirectory(lib);
        for (int i = 0; i < LIBS.GetLength(0); i++) { z = Path.Combine(get, LIBS[i, 0] + ".zip"); Fetch(LIBS[i, 1], z, LIBS[i, 2], LIBS[i, 0]); ZipFile.ExtractToDirectory(z, lib); }
        foreach (string f in Directory.GetFiles(tmp, "python*._pth")) File.WriteAllText(f, File.ReadAllText(f).TrimEnd() + "\r\nLib\\site-packages\r\n");
        if (!Works(Path.Combine(tmp, "python.exe"))) throw new Exception("The private Python does not run on this PC. A virus scanner may block it: allow the folder " + Home + ", then press the button again. Or install Python from python.org, type \"python -m pip install numpy pillow\" into a command window, and press the button again.");
        if (Directory.Exists(own)) Directory.Delete(own, true); Directory.Move(tmp, own); Directory.Delete(get, true); return Path.Combine(own, "python.exe");
    }
    /// <summary>This Python is there and has what setup.py needs.</summary>
    bool Works(string py) { try { return Exec(new ProcessStartInfo(py, "-c \"import sys, numpy, PIL.Image; sys.exit(0 if sys.version_info >= (3, 8) else 1)\"") { WorkingDirectory = Path.GetTempPath() }, x => { }, 60000) == 0; } catch (Win32Exception) { return false; } }
    int Exec(ProcessStartInfo i, Action<string> say, int atMost = -1)
    {
        i.UseShellExecute = false; i.RedirectStandardOutput = i.RedirectStandardError = i.CreateNoWindow = true; i.StandardOutputEncoding = i.StandardErrorEncoding = Encoding.UTF8; i.EnvironmentVariables["PYTHONIOENCODING"] = "utf-8";
        using (Process p = Process.Start(i)) { child = p; p.OutputDataReceived += (o, e) => { if (e.Data != null) say(e.Data); }; p.ErrorDataReceived += (o, e) => { if (e.Data != null) say(e.Data); }; p.BeginOutputReadLine(); p.BeginErrorReadLine(); if (!p.WaitForExit(atMost)) { try { p.Kill(); } catch (Exception) { } child = null; return -1; } p.WaitForExit(); child = null; return p.ExitCode; }
    }
    void Fetch(string url, string to, string sha, string name)
    {
        if (sha != null && File.Exists(to) && Sha(to) == sha) return; ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072;      // TLS 1.2
        for (int n = 1; ; n++)
            try
            {
                Say("  downloading " + name + (n > 1 ? " (once more)" : "")); var q = (HttpWebRequest)WebRequest.Create(url); q.UserAgent = "KerbalCosmosSetup"; q.Timeout = q.ReadWriteTimeout = 30000; if (q.Proxy != null) q.Proxy.Credentials = CredentialCache.DefaultCredentials;
                using (WebResponse r = q.GetResponse()) { if (url.StartsWith("https:") && r.ResponseUri.Scheme != "https") throw new Exception("The download of " + name + " was led to an address that is not safe."); using (Stream i = r.GetResponseStream()) using (FileStream o = File.Create(to)) { var b = new byte[1 << 16]; long all = r.ContentLength, have = 0; int k, was = -1; while ((k = i.Read(b, 0, b.Length)) > 0) { o.Write(b, 0, k); have += k; int pc = all > 0 ? (int)(100 * have / all) : -1; if (pc != was) Bar(was = pc); } if (all > 0 && have != all) throw new WebException("the connection broke off"); } }
                Bar(-1); if (sha != null && Sha(to) != sha) throw new WebException("the file did not arrive whole"); return;
            }
            catch (WebException e) { Bar(-1); if (n == 3) throw new Exception("The download of " + name + " failed (" + e.Message + "). The first run needs the internet: look at the connection and the firewall, then press the button again."); Thread.Sleep(2000 * n); }
    }
    static string Sha(string f) { using (SHA256 h = SHA256.Create()) using (FileStream s = File.OpenRead(f)) return BitConverter.ToString(h.ComputeHash(s)).Replace("-", "").ToLowerInvariant(); }
}