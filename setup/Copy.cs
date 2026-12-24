// Kerbal Cosmos Setup, part 2: makes the separate game, a full copy of the player's KSP in a new folder.
// The player's own KSP is only read. Nothing in the copy points back to it: links and junctions are copied as what is in them, never as
// links, and everything that writes or deletes (Own) refuses any place outside of the new folder.
// Windows' own calls are used instead of .NET's: they know paths of any length, keep the times, show the progress of big files and can be stopped.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

class SetupStop : Exception { public SetupStop(string s) : base(s) { } }
class SetupCancel : Exception { public SetupCancel() : base("stopped by you") { } }

static class Win
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct FIND { public uint attr; public uint c0, c1, a0, a1, w0, w1; public uint sizeHi, sizeLo, r0, r1; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string name; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)] public string alt; }
    [StructLayout(LayoutKind.Sequential)]
    struct INFO { public uint attr, c0, c1, a0, a1, w0, w1, vol, sizeHi, sizeLo, links, idHi, idLo; }
    public delegate uint Progress(long size, long done, long ssize, long sdone, uint stream, uint why, IntPtr a, IntPtr b, IntPtr data);
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr FindFirstFileExW(string p, int level, out FIND f, int op, IntPtr z, int flags);
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool FindNextFileW(IntPtr h, out FIND f);
    [DllImport("kernel32")] static extern bool FindClose(IntPtr h);
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr CreateFileW(string p, uint access, uint share, IntPtr sec, uint how, uint flags, IntPtr t);
    [DllImport("kernel32")] static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32", SetLastError = true)] static extern bool GetFileInformationByHandle(IntPtr h, out INFO i);
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] static extern uint GetFinalPathNameByHandleW(IntPtr h, StringBuilder s, uint n, uint flags);
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool CopyFileExW(string from, string to, Progress p, IntPtr data, ref int cancel, uint flags);
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool CreateDirectoryW(string p, IntPtr sec);
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool SetFileAttributesW(string p, uint a);
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] static extern uint GetFileAttributesW(string p);
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool DeleteFileW(string p);
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool RemoveDirectoryW(string p);
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool GetDiskFreeSpaceExW(string p, out ulong free, out ulong all, out ulong total);

    public const uint READONLY = 1, HIDDEN = 2, SYSTEM = 4, DIR = 16, LINK = 1024; const uint NONE = 0xFFFFFFFF;
    public struct Entry { public string Name; public uint Attr; public long Size, Time; public bool Dir { get { return (Attr & DIR) != 0; } } }

    /// <summary>The form of a path that may be longer than 260 characters.</summary>
    public static string Long(string p) { if (p.Length == 2 && p[1] == ':') p += "\\"; return p.StartsWith(@"\\?\") ? p : p.StartsWith(@"\\") ? @"\\?\UNC\" + p.Substring(2) : @"\\?\" + p; }
    public static int Err { get { return Marshal.GetLastWin32Error(); } }

    public static List<Entry> List(string dir, out int error)
    {
        var l = new List<Entry>(); FIND f; error = 0; IntPtr h = FindFirstFileExW(Long(dir).TrimEnd('\\') + "\\*", 1, out f, 0, IntPtr.Zero, 2); if (h == (IntPtr)(-1)) { error = Err; if (error == 2) error = 0; return l; }
        try { do if (f.name != "." && f.name != "..") l.Add(new Entry { Name = f.name, Attr = f.attr, Size = (long)f.sizeHi << 32 | f.sizeLo, Time = (long)f.w1 << 32 | f.w0 }); while (FindNextFileW(h, out f)); if (Err != 18) error = Err; } finally { FindClose(h); }
        return l;
    }
    /// <summary>Which folder or file this really is, whatever way leads to it (null: not there). Opened without any rights: changes nothing.</summary>
    public static string Id(string p)
    {
        IntPtr h = CreateFileW(Long(p), 0, 7, IntPtr.Zero, 3, 0x02000000, IntPtr.Zero); if (h == (IntPtr)(-1)) return null;
        try { INFO i; return GetFileInformationByHandle(h, out i) ? i.vol + ":" + i.idHi + ":" + i.idLo : null; } finally { CloseHandle(h); }
    }
    /// <summary>The path without links in it.</summary>
    public static string Real(string p)
    {
        IntPtr h = CreateFileW(Long(p), 0, 7, IntPtr.Zero, 3, 0x02000000, IntPtr.Zero); if (h == (IntPtr)(-1)) return p; try { var s = new StringBuilder(32768); uint n = GetFinalPathNameByHandleW(h, s, 32768, 0); if (n == 0 || n > 32767) return p; string r = s.ToString(); return r.StartsWith(@"\\?\UNC\") ? @"\\" + r.Substring(8) : r.StartsWith(@"\\?\") ? r.Substring(4) : r; } finally { CloseHandle(h); }
    }
    public static bool Exists(string p) { return GetFileAttributesW(Long(p)) != NONE; }
    public static bool IsDir(string p) { uint a = GetFileAttributesW(Long(p)); return a != NONE && (a & DIR) != 0; }
    public static bool IsLink(string p) { uint a = GetFileAttributesW(Long(p)); return a != NONE && (a & LINK) != 0; }
    public static long Free(string p) { for (string d = p; d != null; d = Path.GetDirectoryName(d)) { ulong f, a, t; if (IsDir(d) && GetDiskFreeSpaceExW(Long(d).TrimEnd('\\') + "\\", out f, out a, out t)) return (long)Math.Min(f, long.MaxValue); } return -1; }
    public static int MakeDir(string p) { if (IsDir(p)) return 0; string up = Path.GetDirectoryName(p); if (up != null && !IsDir(up)) { int e = MakeDir(up); if (e != 0) return e; } return CreateDirectoryW(Long(p), IntPtr.Zero) ? 0 : Err == 183 ? 0 : Err; }
    /// <summary>Content, times and the mark "hidden" come along, "read only" does not (KSP could not save settings into such a file).</summary>
    public static int Copy(string from, string to, Progress p, ref int cancel) { if (!CopyFileExW(Long(from), Long(to), p, IntPtr.Zero, ref cancel, 8)) return Err; uint a = GetFileAttributesW(Long(to)); if (a != NONE && (a & READONLY) != 0) SetFileAttributesW(Long(to), a & ~READONLY); return 0; }
    public static void Writable(string p) { uint a = GetFileAttributesW(Long(p)); if (a != NONE && (a & (READONLY | HIDDEN | SYSTEM)) != 0) SetFileAttributesW(Long(p), a & ~(READONLY | HIDDEN | SYSTEM)); }
    public static int Delete(string p) { Writable(p); return DeleteFileW(Long(p)) ? 0 : Err; }
    public static int DeleteDir(string p) { Writable(p); return RemoveDirectoryW(Long(p)) ? 0 : Err; }

    public static string Why(int e)
    {
        switch (e)
        {
            case 5: return "Windows does not allow it (no rights, or a virus scanner)"; case 32: case 33: return "another program is using it"; case 39: case 112: return "the disk is full"; case 19: return "the disk is write protected";
            case 2: case 3: return "it is not there any more"; case 206: return "the path is too long"; case 225: case 226: return "the virus scanner says no"; case 223: return "the file is too large for this disk"; case 21: case 1117: case 1167: case 23: return "the disk does not answer or is damaged";
            default: return new System.ComponentModel.Win32Exception(e).Message.TrimEnd('.', ' ') + " (" + e + ")";
        }
    }
}

/// <summary>A copy of a KSP folder. Scan looks and counts, Run copies. A copy that was broken off goes on where it was.</summary>
class GameCopy
{
    public const string MARK = "KerbalCosmos.game"; const StringComparison IC = StringComparison.OrdinalIgnoreCase;
    public readonly string From, To; public bool Saves = true; bool all; public string Skip = null;                         // Skip: a folder in KSP that stays behind (the unzipped download)
    public HashSet<string> NotThese = new HashSet<string>(StringComparer.OrdinalIgnoreCase);                      // folders in GameData that stay behind (mods that do not go together with this one)
    public Action<string> Note = s => { }; public Action Tick = () => { }; public volatile bool Stop; public int StopAfter = int.MaxValue;
    public long Bytes, Done; public int Files, DoneFiles, Longest; public long Largest; public readonly List<string> Left = new List<string>(), Failed = new List<string>();
    struct Job { public string Rel; public long Size, Time; public string Src; }
    readonly List<Job> jobs = new List<Job>(); readonly List<string> dirs = new List<string>(); readonly HashSet<string> linked = new HashSet<string>(); int cancel; Win.Progress keep; long now;

    public GameCopy(string from, string to) { From = Path.GetFullPath(from).TrimEnd('\\'); To = to == null ? null : Path.GetFullPath(to).TrimEnd('\\'); }

    // ================================================================ what comes along
    /// <summary>Why something stays behind (null: it comes along). rel is written with \ from KSP's folder on.</summary>
    string Behind(string rel, bool dir)
    {
        if (all) return null; string l = rel.ToLowerInvariant(), n = Path.GetFileName(l); bool top = l.IndexOf('\\') < 0;
        if (dir)
        {
            if (top && l == "pdlauncher") return "KSP's launcher (the new game starts without it)"; if (top && l == "screenshots") return "your screenshots"; if (top && l == "logs") return "old logs";
            if (top && (l.StartsWith("gamedata") && l != "gamedata" || l.StartsWith("saves") && l != "saves" || l.Contains("backup"))) return "the folder " + rel + " (looks like a backup)";
            if (top && Win.Exists(From + "\\" + rel + "\\crash.dmp")) return "old crash reports";
            if (l == @"gamedata\kopernicus\cache" || l == @"gamedata\kerbalcosmos\plugindata\cache" || l == @"gamedata\kerbalcosmos\plugindata\build") return "caches (KSP makes them again)"; if (l == @"ckan\downloads") return "CKAN's old downloads";
            if (l.StartsWith(@"gamedata\") && l.LastIndexOf('\\') == 8 && NotThese.Contains(rel.Substring(9))) return "the mod " + rel.Substring(9) + " (does not go together with Kerbal Cosmos)";
            if (!Saves && l.StartsWith(@"saves\") && l.LastIndexOf('\\') == 5 && n != "scenarios" && n != "training" && n != "missions" && n != ".missions") return "your saved games (as you wished)";
            return Skip != null && Skip.Equals(From + "\\" + rel, IC) ? "the unzipped download of Kerbal Cosmos" : null;
        }
        if (top && (n == "ksp.log" || n == "steam_appid.txt" || n == MARK.ToLowerInvariant())) return "";                // (steam_appid.txt would tie the copy to the one in Steam)
        if (n == "steam_autocloud.vdf" || l == @"ckan\registry.locked" || n == "player.log" || n == "output_log.txt") return "";
        if (l.StartsWith(@"gamedata\modulemanager.") && !n.EndsWith(".dll") && !n.EndsWith(".cfg")) return "caches (KSP makes them again)";
        return null;
    }

    /// <summary>Lists everything there is to copy. Links are followed, but never round in a circle and never to a folder that has KSP itself in it.</summary>
    public void Scan()
    {
        jobs.Clear(); dirs.Clear(); Left.Clear(); linked.Clear(); Bytes = 0; Files = Longest = 0; Largest = 0; var way = new HashSet<string>(); for (string d = Path.GetDirectoryName(From); d != null; d = Path.GetDirectoryName(d)) { string i = Win.Id(d); if (i != null) way.Add(i); }
        if (!Win.IsDir(From)) throw new SetupStop("The folder " + From + " is not there."); Walk(From, "", way, 0);
    }
    void Walk(string dir, string rel, HashSet<string> way, int depth)
    {
        if (Stop) throw new SetupCancel(); string id = Win.Id(dir); if (id != null && !way.Add(id)) { Note("Left out: " + rel + " is a link that leads back to a folder above it"); return; } if (depth > 100) return;
        if (id != null && Win.IsLink(dir)) linked.Add(id); int error; List<Win.Entry> list = Win.List(dir, out error);
        if (error != 0) { Note("Left out: " + (rel == "" ? dir : rel) + " cannot be read, " + Win.Why(error)); if (id != null) way.Remove(id); return; }
        if (rel != "") dirs.Add(rel);
        foreach (Win.Entry e in list)
        {
            string r = rel == "" ? e.Name : rel + "\\" + e.Name, why = Behind(r, e.Dir); if (why != null) { if (why != "" && !Left.Contains(why)) Left.Add(why); continue; }
            if (e.Dir) { Walk(dir + "\\" + e.Name, r, way, depth + 1); continue; }
            jobs.Add(new Job { Rel = r, Src = dir + "\\" + e.Name, Size = e.Size, Time = e.Time }); Bytes += e.Size; Files++; Longest = Math.Max(Longest, r.Length); Largest = Math.Max(Largest, e.Size);
        }
        if (id != null) way.Remove(id);
    }

    // ================================================================ where it may go
    static bool Inside(string p, string dir) { return (p.TrimEnd('\\') + "\\").StartsWith(dir.TrimEnd('\\') + "\\", IC); }
    /// <summary>p lies in dir, also when links, short names or another drive letter hide it.</summary>
    public static bool Within(string p, string dir) { if (p == null || dir == null) return false; p = Path.GetFullPath(p); dir = Path.GetFullPath(dir); if (Inside(p, dir)) return true; string id = Win.Id(dir); if (id == null) return false; for (string d = p; d != null; d = Path.GetDirectoryName(d)) if (Win.Id(d) == id) return true; return false; }
    /// <summary>What speaks against this folder for the new game (null: nothing).</summary>
    public static string Problem(string to, string ksp, string se, string download)
    {
        string p; if (string.IsNullOrWhiteSpace(to)) return "Choose a folder for the new game."; try { if (!Path.IsPathRooted(to) || to.TrimEnd('\\').Length < 4 && !to.StartsWith(@"\\") || to.Length > 2 && to[1] != ':' && !to.StartsWith(@"\\")) return "Choose a folder for the new game, for example D:\\Games\\Kerbal Cosmos."; p = Path.GetFullPath(to); } catch (Exception) { return "This is not a folder name that Windows allows: " + to; }
        string drive = Path.GetPathRoot(p); if (!Win.IsDir(drive)) return "There is no drive " + drive; if (Win.Exists(p) && !Win.IsDir(p)) return p + " is a file, not a folder.";
        if (ksp != null && Within(p, ksp)) return "The new game must not lie inside your own KSP folder. Choose another place."; if (ksp != null && Within(ksp, p)) return "Your own KSP lies inside this folder. Choose a new, empty one.";
        if (se != null && (Within(p, se) || Within(se, p))) return "The new game must not lie in SpaceEngine's folder. Choose another place."; if (download != null && (Within(p, download) || Within(download, p))) return "The new game must not lie in the unzipped download. Choose another place.";
        if (Path.GetFileName(p).Equals("GameData", IC)) return "Choose a new folder for the game itself, not a GameData folder.";
        foreach (Environment.SpecialFolder f in new[] { Environment.SpecialFolder.Windows, Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 }) { string d = Environment.GetFolderPath(f); if (d != "" && Inside(p, d)) return "Windows protects " + d + ": KSP could not save there. Choose a folder like C:\\Games\\Kerbal Cosmos."; }
        if (State(p) == null && Win.IsDir(p)) { int e; if (Win.List(p, out e).Count > 0) return "This folder is not empty: " + p + ". Choose a new or an empty one."; if (e != 0) return p + ": " + Win.Why(e); }
        return null;
    }
    /// <summary>What still has to be written, with room for the data of Kerbal Cosmos and KSP's own caches.</summary>
    public long Need() { long n = Bytes + (3L << 30); if (To != null && State(To) == "copying") foreach (Job j in jobs) if (Same(j)) n -= j.Size; return n; }

    // ================================================================ the mark in the new game
    public static Dictionary<string, string> Mark(string game) { try { string f = Path.Combine(game, MARK); if (!File.Exists(f)) return null; var d = new Dictionary<string, string>(); foreach (string l in File.ReadAllLines(f)) { int i = l.IndexOf('='); if (i > 0) d[l.Substring(0, i)] = l.Substring(i + 1); } return d; } catch (Exception) { return null; } }
    public static string State(string game) { var m = Mark(game); string s; return m != null && m.TryGetValue("state", out s) ? s : null; }
    public static void SetMark(string game, string state, string from, bool saves) { File.WriteAllText(Path.Combine(game, MARK), "This game was made by the setup of Kerbal Cosmos. The setup needs this file to update it.\r\nstate=" + state + "\r\nfrom=" + from + "\r\nsaves=" + (saves ? "yes" : "no") + "\r\n", new UTF8Encoding(false)); }

    // ================================================================ the copying
    /// <summary>Everything that writes asks here first: only the new folder is ours.</summary>
    string Own(string rel) { string p = To + "\\" + rel; if (rel.Contains("..\\") || !Inside(p, To) || Inside(p, From)) throw new SetupStop("internal: " + p + " is not in the new game"); return p; }
    bool Same(Job j) { int e; string p = To + "\\" + j.Rel; Win.Entry? have = Find(p, out e); return have != null && have.Value.Size == j.Size && Math.Abs(have.Value.Time - j.Time) <= 20000000; }      // (two seconds: disks of the kind FAT)
    readonly Dictionary<string, Dictionary<string, Win.Entry>> seen = new Dictionary<string, Dictionary<string, Win.Entry>>(StringComparer.OrdinalIgnoreCase);
    Win.Entry? Find(string p, out int e) { e = 0; string d = Path.GetDirectoryName(p); Dictionary<string, Win.Entry> l; if (!seen.TryGetValue(d, out l)) { l = new Dictionary<string, Win.Entry>(StringComparer.OrdinalIgnoreCase); foreach (Win.Entry x in Win.List(d, out e)) l[x.Name] = x; seen[d] = l; } Win.Entry f; return l.TryGetValue(Path.GetFileName(p), out f) ? f : (Win.Entry?)null; }

    public void Run()
    {
        for (string d = To; d != null; d = Path.GetDirectoryName(d)) { string i = Win.Id(d); if (i != null && linked.Contains(i)) throw new SetupStop("The new game must not lie in " + d + ": a link in your KSP leads there. Choose another place."); }
        bool on = State(To) == "copying"; int e = Win.MakeDir(To); if (e != 0) throw new SetupStop("The folder " + To + " cannot be made: " + Win.Why(e)); try { SetMark(To, "copying", From, Saves); } catch (Exception x) { throw new SetupStop("Nothing can be written into " + To + ": " + x.Message); }
        seen.Clear(); Done = 0; DoneFiles = 0; foreach (string d in dirs) if ((e = Win.MakeDir(Own(d))) != 0) throw new SetupStop("The folder " + To + "\\" + d + " cannot be made: " + Win.Why(e));
        keep = (size, done, a, b, c, why, h1, h2, z) => { now = done; Tick(); return Stop ? 1u : 0u; };                  // (kept in a field: Windows goes on calling it)
        foreach (Job j in jobs)
        {
            if (Stop || DoneFiles >= StopAfter) throw new SetupCancel(); if (on && Same(j)) { Done += j.Size; DoneFiles++; continue; }
            string to = Own(j.Rel); for (int n = 1; ; n++)
            {
                now = 0; e = Win.Copy(j.Src, to, keep, ref cancel); if (e == 0) break; if (Stop || e == 1235) { Win.Delete(to); throw new SetupCancel(); }
                if (e == 5) Win.Writable(to); if (n < 4 && (e == 5 || e == 32 || e == 33 || e == 1224)) { Thread.Sleep(400 * n); continue; }
                bool needed = j.Rel.StartsWith("KSP_x64", IC) || j.Rel.IndexOf('\\') < 0 && j.Rel.EndsWith(".dll", IC) || j.Rel.StartsWith(@"GameData\Squad\", IC);
                if (needed || e != 5 && e != 32 && e != 33 && e != 225 && e != 226 && e != 2 && e != 3 && e != 1920 || Failed.Count >= 50) throw new SetupStop("Copying " + j.Src + " failed: " + Win.Why(e) + ".");
                Win.Delete(to); Failed.Add(j.Rel + ": " + Win.Why(e)); break;
            }
            now = 0; Done += j.Size; DoneFiles++; Tick();
        }
        // looked at once more, whole and complete: a virus scanner may have taken something right after it was written
        seen.Clear(); foreach (Job j in jobs) if (!Same(j) && !Failed.Exists(f => f.StartsWith(j.Rel + ":"))) { if (Failed.Count >= 50) throw new SetupStop("Many copied files have vanished again. A virus scanner may have taken them: allow the folder " + To + " there."); Failed.Add(j.Rel + ": it has vanished or changed right after it was copied (KSP or a virus scanner?)"); }
    }
    public long Now { get { return Done + now; } }

    /// <summary>Takes a copy away that was not finished. Only a folder with our mark in it that says so; a link is taken away itself, never what it leads to.</summary>
    public static void Clean(string game) { if (State(game) != "copying") throw new SetupStop(game + " is not an unfinished copy"); int bad = 0; Empty(game, ref bad); if (bad > 0) throw new SetupStop(bad + " files in " + game + " could not be deleted. Delete this folder yourself."); Win.Delete(Path.Combine(game, MARK)); Win.DeleteDir(game); }
    static void Empty(string dir, ref int bad)
    {
        int e; foreach (Win.Entry x in Win.List(dir, out e)) { string p = dir + "\\" + x.Name; if (x.Name == MARK) continue; if (!x.Dir) { if (Win.Delete(p) != 0) bad++; } else { if ((x.Attr & Win.LINK) == 0) Empty(p, ref bad); if (Win.DeleteDir(p) != 0) bad++; } }
    }

    // ================================================================ saves
    /// <summary>A copy of the saved games before something is changed in a game that is there already. The newest three are kept.</summary>
    public static string Backup(string game, Action<string> say)
    {
        string s = Path.Combine(game, "saves"), top = Path.Combine(game, "saves_backup_KerbalCosmos"); if (!Directory.Exists(s) || Directory.GetFileSystemEntries(s).Length == 0) return null; string to = Path.Combine(top, DateTime.Now.ToString("yyyy-MM-dd_HHmmss", System.Globalization.CultureInfo.InvariantCulture));
        var c = new GameCopy(s, to) { all = true }; var way = new HashSet<string>(); c.Note = say; c.Walk(c.From, "", way, 0); if (Win.Free(game) < c.Bytes + (100L << 20)) throw new SetupStop("There is not enough room on the disk for a backup of your saved games (" + (c.Bytes >> 20) + " MB).");
        int e = Win.MakeDir(to); if (e != 0) throw new SetupStop(to + " cannot be made: " + Win.Why(e)); foreach (string d in c.dirs) Win.MakeDir(to + "\\" + d); foreach (Job j in c.jobs) if ((e = Win.Copy(j.Src, to + "\\" + j.Rel, null, ref c.cancel)) != 0) throw new SetupStop("The backup of your saved games failed at " + j.Rel + ": " + Win.Why(e));
        string[] old = Directory.GetDirectories(top).Where(d => System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(d), @"^\d{4}-\d\d-\d\d_\d{6}$")).OrderBy(d => d, StringComparer.Ordinal).ToArray(); int bad = 0; for (int i = 0; i < old.Length - 3; i++) { Empty(old[i], ref bad); Win.DeleteDir(old[i]); }
        return to;
    }
}
