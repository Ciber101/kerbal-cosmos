// Kerbal Cosmos: the list of released versions on GitHub, read by the game (which only shows it) and by the setup (which downloads).
// What comes from the internet is not trusted: only this project's own releases, only names and addresses made here from the version number.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

internal static class KCReleases
{
    public const string REPO = "Ciber101/kerbal-cosmos", PAGE = "https://github.com/" + REPO + "/releases";
#if KCTEST
    public const string LIST = "http://127.0.0.1:8123/releases", FILES = "http://127.0.0.1:8123/download/";
#else
    public const string LIST = "https://api.github.com/repos/" + REPO + "/releases?per_page=60", FILES = "https://github.com/" + REPO + "/releases/download/";
#endif
    /// <summary>The first version that can be changed by itself: older ones know nothing of it.</summary>
    public static readonly Version First = new Version(1, 0, 4);
    public const long MOST = 200L << 20;

    public class Release { public Version V; public string Sha, Notes; public long Size; public bool Test; public string Url { get { return FILES + "v" + V + "/" + File(V); } } }
    public static string File(Version v) { return "Kerbal-Cosmos-" + v + ".zip"; }
    /// <summary>"1.0.4" or "v1.0.4" and nothing else, or null.</summary>
    public static Version Parse(string s) { Match m = Regex.Match(s ?? "", @"^v?(\d{1,4})\.(\d{1,4})\.(\d{1,4})$"); return m.Success ? new Version(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value)) : null; }

    /// <summary>All releases that can be used, newest first. A release without a finished file or its checksum is left out.</summary>
    public static List<Release> Read(string json)
    {
        var l = new List<Release>(); var all = new Json(json).Value() as List<object>; if (all == null) throw new FormatException("this is not a list of releases");
        foreach (object o in all)
        {
            var r = o as Dictionary<string, object>; if (r == null || Is(r, "draft")) continue; Version v = Parse(Text(r, "tag_name")); object a; if (v == null || v < First || !r.TryGetValue("assets", out a) || !(a is List<object>)) continue;
            foreach (object q in (List<object>)a)
            {
                var f = q as Dictionary<string, object>; if (f == null || Text(f, "name") != File(v)) continue; string sha = Text(f, "digest") ?? ""; object size; if (!Regex.IsMatch(sha, "^sha256:[0-9a-f]{64}$") || !f.TryGetValue("size", out size) || !(size is double) || (double)size < 1 || (double)size > MOST) continue;
                l.Add(new Release { V = v, Sha = sha.Substring(7), Size = (long)(double)size, Test = Is(r, "prerelease"), Notes = Plain(Text(r, "body")) }); break;
            }
        }
        l.Sort((x, y) => y.V.CompareTo(x.V)); return l;
    }
    static string Text(Dictionary<string, object> d, string k) { object o; return d.TryGetValue(k, out o) ? o as string : null; }
    static bool Is(Dictionary<string, object> d, string k) { object o; return d.TryGetValue(k, out o) && o is bool && (bool)o; }
    /// <summary>The notes without GitHub's marks, and not longer than a window can take.</summary>
    static string Plain(string s)
    {
        s = (s ?? "").Replace("\r", ""); s = Regex.Replace(s, @"!?\[([^\]]*)\]\([^)]*\)", "$1"); s = Regex.Replace(s, @"(?m)^#+\s*", ""); s = s.Replace("**", "").Replace("`", ""); s = Regex.Replace(s, @"(?m)^\s*[*-]\s+", "- "); s = Regex.Replace(s, "\n{3,}", "\n\n").Trim(); return s.Length > 1500 ? s.Substring(0, 1500) + "..." : s;
    }

    /// <summary>A small JSON reader: objects as dictionaries, arrays as lists, numbers as double.</summary>
    class Json
    {
        readonly string s; int i, deep; public Json(string t) { s = t ?? ""; }
        void Gap() { while (i < s.Length && char.IsWhiteSpace(s[i])) i++; }
        char Next() { Gap(); if (i >= s.Length) throw new FormatException("the list ends too early"); return s[i]; }
        void Must(char c) { if (Next() != c) throw new FormatException("'" + c + "' expected at " + i); i++; }
        public object Value()
        {
            char c = Next(); if (++deep > 40) throw new FormatException("too deep"); object r;
            if (c == '{') { var d = new Dictionary<string, object>(); i++; if (Next() == '}') i++; else while (true) { Next(); string k = Str(); Must(':'); d[k] = Value(); if (Next() == ',') { i++; continue; } Must('}'); break; } r = d; }
            else if (c == '[') { var l = new List<object>(); i++; if (Next() == ']') i++; else while (true) { l.Add(Value()); if (Next() == ',') { i++; continue; } Must(']'); break; } r = l; }
            else if (c == '"') r = Str(); else if (Word("true")) r = true; else if (Word("false")) r = false; else if (Word("null")) r = null;
            else { int a = i; while (i < s.Length && "+-0123456789.eE".IndexOf(s[i]) >= 0) i++; r = double.Parse(s.Substring(a, i - a), NumberStyles.Float, CultureInfo.InvariantCulture); }
            deep--; return r;
        }
        bool Word(string w) { if (string.CompareOrdinal(s, i, w, 0, w.Length) != 0) return false; i += w.Length; return true; }
        string Str()
        {
            Must('"'); var b = new StringBuilder();
            while (true)
            {
                if (i >= s.Length) throw new FormatException("a text without an end"); char c = s[i++]; if (c == '"') return b.ToString(); if (c != '\\') { b.Append(c); continue; } if (i >= s.Length) continue; c = s[i++];
                switch (c) { case 'n': b.Append('\n'); break; case 't': b.Append('\t'); break; case 'r': b.Append('\r'); break; case 'b': case 'f': break; case 'u': if (i + 4 > s.Length) throw new FormatException("\\u"); b.Append((char)int.Parse(s.Substring(i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture)); i += 4; break; default: b.Append(c); break; }
            }
        }
    }
}
