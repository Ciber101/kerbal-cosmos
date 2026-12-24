// KerbalCosmos: finished planet maps are kept on the disk (PluginData/Cache/Maps), so that a planet is sharp at once when you come back to it, as
// KSP's own planets are. A map is found by everything that goes into it; the ones not looked at for longest go when the store is full
// (setting kcMapStoreGB, 3 when it is not given, 0 switches it off) or when the disk is.
using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using UnityEngine;

namespace KerbalCosmos
{
    public static class KCMapStore
    {
        const int MAGIC = 0x314D434B, VERSION = 1; static string dir; static byte[] made; static long most; static bool on; static readonly object one = new object();
        public static bool On { get { return on; } }
        /// <summary>Main thread, once.</summary>
        public static void Init(string pluginData)
        {
            try
            {
                float gb = 3, x; string s = KCSet.Get("kcMapStoreGB"); if (s != null && float.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out x)) gb = x; most = (long)(Mathf.Clamp(gb, 0, 200) * 1073741824.0); if (most < 200000000) return;
                dir = Path.Combine(Path.Combine(pluginData, "Cache"), "Maps"); Directory.CreateDirectory(dir); foreach (string t in Directory.GetFiles(dir, "*.tmp")) File.Delete(t);
                string f = Path.Combine(pluginData, "Shaders/kc_planet_terrain.hlsl"); using (var h = MD5.Create()) made = h.ComputeHash(File.Exists(f) ? File.ReadAllBytes(f) : new byte[1]); on = true;
            }
            catch (Exception e) { on = false; Debug.LogWarning("[KerbalCosmos.Maps] no store for planet maps: " + e.Message); }
        }
        public static string Key(KCPlanets.Body b, KCGroundMod.MapSpec m, int W, int H, int su, double ou, int sv)
        {
            if (!on) return null;
            using (var ms = new MemoryStream()) using (var w = new BinaryWriter(ms))
            {
                w.Write(VERSION); w.Write(made); w.Write(W); w.Write(H); w.Write(su); w.Write(Math.Round(ou, 4)); w.Write(sv); w.Write(b.R); w.Write(KCBake.Ready);
                if (m != null) { w.Write(m.water); w.Write(m.relief); w.Write(m.sea); w.Write(m.drop); foreach (float f in m.sp) w.Write(f); } else foreach (float f in KCScaledMaps.GiantParams(b)) w.Write(f);
                w.Flush(); using (var h = MD5.Create()) { var s = new StringBuilder(); foreach (byte q in h.ComputeHash(ms.ToArray())) s.Append(q.ToString("x2")); return s.ToString(); }
            }
        }
        static string Name(string key) { return Path.Combine(dir, key + ".kcm"); }
        public static bool Has(string key) { return on && key != null && File.Exists(Name(key)); }
        public static bool Load(string key, out byte[] a, out byte[] b, out byte[] c, out byte[] d, out int w, out int h)
        {
            a = b = c = d = null; w = h = 0; if (!Has(key)) return false; string f = Name(key);
            try
            {
                lock (one) using (var s = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.SequentialScan)) using (var r = new BinaryReader(s))
                {
                    if (r.ReadInt32() != MAGIC || r.ReadInt32() != VERSION) throw new IOException("another kind of file"); w = r.ReadInt32(); h = r.ReadInt32(); var n = new int[4]; long all = 32; for (int i = 0; i < 4; i++) { n[i] = r.ReadInt32(); if (n[i] < 0 || n[i] > 400000000) throw new IOException("broken"); all += n[i]; } if (all != s.Length) throw new IOException("cut off");
                    a = r.ReadBytes(n[0]); b = r.ReadBytes(n[1]); if (n[2] > 0) c = r.ReadBytes(n[2]); if (n[3] > 0) d = r.ReadBytes(n[3]);
                }
                try { File.SetLastWriteTimeUtc(f, DateTime.UtcNow); } catch (Exception) { }
                return true;
            }
            catch (Exception e) { a = b = c = d = null; Debug.Log("[KerbalCosmos.Maps] a map in the store cannot be used (" + e.Message + "): made anew"); try { File.Delete(f); } catch (Exception) { } return false; }
        }
        public static void Save(string key, byte[] a, byte[] b, byte[] c, byte[] d, int w, int h)
        {
            if (!on || key == null || a == null || b == null || Has(key)) return;
            try
            {
                lock (one)
                {
                    long need = 32L + a.Length + b.Length + (c != null ? c.Length : 0) + (d != null ? d.Length : 0); Room(need); if (new DriveInfo(Path.GetPathRoot(Path.GetFullPath(dir))).AvailableFreeSpace < need + 5000000000L) return;
                    string t = Name(key) + ".tmp"; using (var s = new FileStream(t, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20)) using (var o = new BinaryWriter(s))
                    { o.Write(MAGIC); o.Write(VERSION); o.Write(w); o.Write(h); o.Write(a.Length); o.Write(b.Length); o.Write(c != null ? c.Length : 0); o.Write(d != null ? d.Length : 0); o.Write(a); o.Write(b); if (c != null) o.Write(c); if (d != null) o.Write(d); }
                    if (File.Exists(Name(key))) File.Delete(t); else File.Move(t, Name(key));
                }
            }
            catch (Exception e) { on = false; Debug.LogWarning("[KerbalCosmos.Maps] planet maps cannot be kept: " + e.Message); }
        }
        static void Room(long need)
        {
            var l = new List<FileInfo>(new DirectoryInfo(dir).GetFiles("*.kcm")); long all = need; foreach (FileInfo f in l) all += f.Length; if (all <= most) return; l.Sort((p, q) => p.LastWriteTimeUtc.CompareTo(q.LastWriteTimeUtc));
            foreach (FileInfo f in l) { if (all <= most * 9 / 10) break; all -= f.Length; try { f.Delete(); } catch (Exception) { } }
        }
    }
}
