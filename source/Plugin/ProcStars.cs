// KerbalCosmos: the stars beyond the catalog. A galaxy has billions; the ones bright enough to see from where the
// camera is are worked out on the spot, always the same ones at the same places.
//  * Milky Way: an exponential disc (scale length 2.6 kpc, scale heights by brightness) and a bulge around the galaxy's
//    centre, with the local V-band luminosity function scaled so that the number of stars brighter than magnitude 6 / 7.5
//    seen from the Sun matches the catalog (5,007 / 25,248).
//  * Every other galaxy is a scaled copy: spirals disc + bulge, irregulars disc only, ellipticals a spheroid; sized by the
//    galaxy's radius, as bright as the galaxy is, lying as it lies.
//  * Stars sit in cells (one grid per absolute-magnitude bin, a cell a third of the distance they can be seen from) seeded
//    by a hash of the cell, so they are the same whenever the camera comes by. A cell of the brightest stars is kiloparsecs
//    wide, so within it they are placed by the density itself (hugging the disc, crowding to the centre). Near the Sun the
//    ones the catalog has (brighter than magnitude 8 from here) are left out.
//  * Deep in a galaxy far more stars can be seen than can be drawn: the limit then comes down until the brightest MAX are left.
//  * Everything here is the galaxy at year 0, in its own frame. The galaxy's turning is a turn of the camera (KCTime), and
//    the stars' own motion comes in 64 streams (bin x 4): each stream is a rigid field that sways as one, so a star is found
//    by shifting the camera by its stream's displacement. Each galaxy whose stars reach the camera (up to 4) has a part of
//    the set to itself, with its own turning.
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace KerbalCosmos
{
    public static class ProcStars
    {
        // absolute magnitude bins [M, M+1): local density (stars / pc^3 / mag) and disk scale height (pc)
        const int BINS = 16;
        static readonly float[] BinM = { -7, -6, -5, -4, -3, -2, -1, 0, 1, 2, 3, 4, 5, 6, 7, 8 };
        static readonly double[] Phi = { 2.2e-9, 1.1e-8, 5.5e-8, 2.2e-7, 8.8e-7, 3.3e-6, 1.65e-5, 6.6e-5, 2.2e-4, 6.6e-4, 1.65e-3, 3.85e-3, 7.7e-3, 1.21e-2, 1.65e-2, 2.2e-2 };
        static readonly double[] H = { 60, 60, 70, 80, 90, 110, 200, 250, 250, 230, 250, 280, 300, 300, 300, 300 };
        const double SCALE_R = 2600.0, BULGE_R = 500.0, BULGE_K = 100.0, CATALOG_LIMIT = 8.0;
        const double PHI_SCALE = 1.5;                      // calibration: counts seen from the Sun, V<6 / V<7.5, within ~20 % of the catalog
        const float GRID_LIMIT = 9f;                       // the cells' size goes with this magnitude, never with the exposure: stars never reshuffle
        public const int MAX = 400000, MAX_HOSTS = 4;

        /// <summary>One galaxy's stars: the model, and the cells made so far.</summary>
        public class Host
        {
            public KCTime.Gal g; public ulong salt; public bool home; public int dso; public string name;
            internal Vector3d N; internal double S, Disk, Bulge, Sph, SphR, Rd; internal bool Ell;
            internal readonly Pool[] pools = MakePools(); public int lastUsed;
        }
        /// <summary>A galaxy's share of a set: stars first .. first + n - 1, places from O (year-0 frame of that galaxy).</summary>
        public class Part
        {
            public Host h; public Vector3d O; public int first, n;
            internal Vector3d a, b; internal KCTime.Motion m0, m1;                             // the camera's way through it while the set is in use
        }
        public class StarSet
        {
            public int n; public Part[] parts = new Part[0]; public bool cut; public float limit = 9f;      // limit: magnitude down to which it is complete
            public double[] x = new double[4096], y = new double[4096], z = new double[4096];
            public float[] m = new float[4096], teff = new float[4096]; public long[] id = new long[4096]; public byte[] stream = new byte[4096];
            internal void Room(int need)
            {
                if (need <= x.Length) return; int c = x.Length; while (c < need) c *= 2;
                x = new double[c]; y = new double[c]; z = new double[c]; m = new float[c]; teff = new float[c]; id = new long[c]; stream = new byte[c];
            }
            public Part PartOf(int p) { for (int k = 0; k < parts.Length; k++) if (p >= parts[k].first && p < parts[k].first + parts[k].n) return parts[k]; return null; }
        }
        /// <summary>The set in use (main thread), and the one a scan is filling.</summary>
        public static StarSet Cur = new StarSet(), Next = new StarSet();
        public static int N { get { return Cur.n; } }
        public static void Publish() { StarSet t = Cur; Cur = Next; Next = t; }

        public static KCTime.Path PathOf(int p)
        {
            StarSet s = Cur; Part pt = p < s.n ? s.PartOf(p) : null; if (pt == null) return new KCTime.Path { star = -1, comp = -1, stream = -1 };
            return KCTime.Path.Proc(pt.h.g, s.stream[p], pt.O, new Vector3d(s.x[p], s.y[p], s.z[p]));
        }
        /// <summary>The stream a star of this name and brightness belongs to (saves made before streams were stored).</summary>
        public static int StreamOf(long id, double absMag) { int b = Math.Max(0, Math.Min(BINS - 1, (int)Math.Floor(absMag - BinM[0]))); return b * 4 + (int)(id & 3); }

        // ================================================================ galaxies
        static bool init; static Vector3d C0, N0; static double Rsun, Zsun;
        static void Init()
        {
            init = true; KCTime.Gal g = KCTime.Home;
            if (g.ok) { C0 = g.C; N0 = g.ez; } else { C0 = new Vector3d(-575, -7492, -4151); N0 = new Vector3d(0.8624, 0.1904, -0.4691); }
            Vector3d s = -C0; Zsun = Vector3d.Dot(s, N0); Rsun = Math.Sqrt(Math.Max(0, s.sqrMagnitude - Zsun * Zsun));
            Debug.Log("[KerbalCosmos] procedural stars: Milky Way centre " + C0.magnitude.ToString("0") + " pc, Sun R " + Rsun.ToString("0") + " z " + Zsun.ToString("0.0") + " pc");
        }
        static readonly List<Host> hosts = new List<Host>(); static string hostLog = "";
        static ulong Salt(Vector3d c)
        {
            ulong h = 1469598103934665603UL;
            foreach (double v in new[] { c.x, c.y, c.z }) h = (h ^ (ulong)BitConverter.DoubleToInt64Bits(v)) * 1099511628211UL;
            h ^= h >> 31; return h | 1;
        }
        static Host HostOf(int i)
        {
            KCTime.Gal g = KCTime.GalOf(i);
            foreach (Host o in hosts) if (o.dso == i && o.g.C == g.C && o.g.R == g.R) return o;
            var h = new Host { g = g, dso = i, home = g.home, salt = g.home ? 0 : Salt(g.C), N = g.ez, name = KCCatalog.Display(KCCatalog.DsoName(i)) };
            if (!h.home)
            {
                int mw = KCCatalog.MilkyWay; h.S = g.R / Math.Max(1.0, KCCatalog.DRadius[mw]);
                double lum = Math.Pow(10, 0.4 * (KCCatalog.DAbsMag[mw] - KCCatalog.DAbsMag[i]));                  // light relative to the Milky Way
                string t = KCCatalog.DTypeIdx[i] >= 0 ? KCCatalog.DStrings[KCCatalog.DTypeIdx[i]].Trim() : "";
                h.Ell = t.StartsWith("E") || t.StartsWith("dE") || t.StartsWith("dSph");                           // S0 / SB0 are discs
                // the Milky Way model's totals for a 250 pc scale height: disc 4 pi Rd^2 h e^(Rsun/Rd + |zsun|/h), bulge 8 pi K Rb^3
                double hz = 250.0, disk = 4 * Math.PI * SCALE_R * SCALE_R * hz * Math.Exp(Rsun / SCALE_R + Math.Abs(Zsun) / hz), bulge = 8 * Math.PI * BULGE_K * Math.Pow(BULGE_R, 3);
                bool irr = t.StartsWith("Irr") || t.StartsWith("I") && !t.StartsWith("IC");
                // stars all over the galaxy that is seen (its glow and theirs end together), holding its light in total
                if (h.Ell) { h.SphR = g.R / 3.0; h.Sph = lum * (disk + bulge) / (8 * Math.PI * Math.Pow(h.SphR, 3)); }
                else
                {
                    h.Rd = g.R / (irr ? 1.6 : 2.5); double sR = h.Rd / SCALE_R, sZ = Math.Sqrt(h.S), share = irr ? (disk + bulge) / disk : 1.0;
                    h.Disk = share * lum * Math.Exp(Rsun / SCALE_R) / (sR * sR * sZ); h.Bulge = irr ? 0 : lum * BULGE_K / (h.S * h.S * h.S);
                }
                Debug.Log("[KerbalCosmos] procedural stars: " + h.name + " (" + t + ", radius " + g.R.ToString("0") + " pc, " + lum.ToString("0.###") + " x Milky Way, " +
                          (h.Ell ? "spheroid scale " + h.SphR.ToString("0") : "disc scale " + h.Rd.ToString("0")) + " pc)");
            }
            hosts.Add(h); return h;
        }

        /// <summary>Main thread, before a scan: which galaxies' stars reach the camera, and the camera's way through each of
        /// them until the set after this one is ready. O + cam: the camera (pc from the Sun), move: how far it goes, y0, y1: the
        /// universe's years now and then.</summary>
        public static Part[] Prepare(Vector3d O, Vector3d cam, Vector3d move, double y0, double y1)
        {
            if (!init) Init();
            Vector3d c = O + cam - KCTime.ShiftAt(y0); var cand = new List<KeyValuePair<double, int>>();
            for (int i = 0; i < KCCatalog.DsoCount; i++)
            {
                if (KCCatalog.DKind[i] > 1 || !(KCCatalog.DRadius[i] > 0) || (KCCatalog.DAbsMag[i] > 90 && i != KCCatalog.MilkyWay)) continue;
                double dx = KCCatalog.DX[i] - c.x, dy = KCCatalog.DY[i] - c.y, dz = KCCatalog.DZ[i] - c.z, R = KCCatalog.DRadius[i], q = 3.2 * R;
                if (dx > q || dx < -q || dy > q || dy < -q || dz > q || dz < -q) continue;
                double f = Math.Sqrt(dx * dx + dy * dy + dz * dz) / R; if (f < 3.2) cand.Add(new KeyValuePair<double, int>(f, i));
            }
            cand.Sort((p, q) => p.Key.CompareTo(q.Key)); if (cand.Count > MAX_HOSTS) cand.RemoveRange(MAX_HOSTS, cand.Count - MAX_HOSTS);
            var parts = new Part[cand.Count]; string log = "";
            for (int k = 0; k < parts.Length; k++)
            {
                Host h = HostOf(cand[k].Value); h.lastUsed = scanNo; log += h.name + " ";
                var p = new Part { h = h, m0 = KCTime.At(h.g, y0), m1 = KCTime.At(h.g, y1) }; Vector3d O1, l1;
                KCTime.ToBase(p.m0, O, cam, out p.O, out p.a); KCTime.ToBase(p.m1, O, cam + move, out O1, out l1); p.b = (O1 - p.O) + l1;
                parts[k] = p;
            }
            for (int k = hosts.Count - 1; k >= 0; k--) if (scanNo - hosts[k].lastUsed > 100) hosts.RemoveAt(k);       // far behind: its cells go
            if (log != hostLog) { hostLog = log; Debug.Log("[KerbalCosmos] stars of: " + (log == "" ? "none (between the galaxies)" : log)); }
            return parts;
        }

        // density relative to the solar neighbourhood, d: from the galaxy's centre
        static double Density(Host g, double dx, double dy, double dz, double h)
        {
            double r2 = dx * dx + dy * dy + dz * dz, r = Math.Sqrt(r2), z = dx * g.N.x + dy * g.N.y + dz * g.N.z;
            return DensityAt(g, r, Math.Sqrt(Math.Max(0, r2 - z * z)), Math.Abs(z), h);
        }
        // r: from the centre, R: from the axis, z: from the plane. Falls with each of them
        static double DensityAt(Host g, double r, double R, double z, double h)
        {
            if (g.home)
            {
                double disk = Math.Exp((Rsun - R) / SCALE_R - (z - Math.Abs(Zsun)) / h);
                if (R > 2.0 * 19330) disk *= Math.Exp(-(R - 2.0 * 19330) / 2000.0);
                return disk + BULGE_K * Math.Exp(-r / BULGE_R);
            }
            double cut = r > 1.25 * g.g.R ? Math.Exp(-(r - 1.25 * g.g.R) / (0.12 * g.g.R)) : 1; if (cut < 1e-9) return 0;
            if (g.Ell) return g.Sph * Math.Exp(-r / g.SphR) * cut;
            return (g.Disk * Math.Exp(Math.Abs(Zsun) / h - R / g.Rd - z / (h * Math.Sqrt(g.S))) + g.Bulge * Math.Exp(-r / (BULGE_R * g.S))) * cut;
        }
        // the most it can be anywhere in a cell (centre d from the galaxy's, half a side s)
        static double DensityTop(Host g, double dx, double dy, double dz, double s, double h)
        {
            double r2 = dx * dx + dy * dy + dz * dz, z = dx * g.N.x + dy * g.N.y + dz * g.N.z, w = s * 1.7320508, r = Math.Sqrt(r2);
            return DensityAt(g, Math.Max(0, r - w), Math.Max(0, Math.Sqrt(Math.Max(0, r2 - z * z)) - w), Math.Max(0, Math.Abs(z) - s * (Math.Abs(g.N.x) + Math.Abs(g.N.y) + Math.Abs(g.N.z))), h);
        }

        // ================================================================ random numbers of a cell
        static ulong Rnd(ref ulong st) { st ^= st << 13; st ^= st >> 7; st ^= st << 17; return st; }
        static double U01(ref ulong st) { return (Rnd(ref st) >> 11) * (1.0 / 9007199254740992.0); }
        static int Poisson(double lambda, ref ulong st)
        {
            if (lambda > 30) { double g = Math.Sqrt(-2 * Math.Log(Math.Max(1e-12, U01(ref st)))) * Math.Cos(2 * Math.PI * U01(ref st)); return Math.Max(0, (int)Math.Round(lambda + Math.Sqrt(lambda) * g)); }
            double L = Math.Exp(-lambda), p = 1; int k = 0;
            do { k++; p *= U01(ref st); } while (p > L);
            return k - 1;
        }
        static ulong Hash(ulong salt, int b, long i, long j, long k)
        {
            ulong h = 1469598103934665603UL ^ salt;
            h = (h ^ (ulong)b) * 1099511628211UL; h = (h ^ (ulong)i) * 1099511628211UL; h = (h ^ (ulong)j) * 1099511628211UL; h = (h ^ (ulong)k) * 1099511628211UL;
            h ^= h >> 33; h *= 0xff51afd7ed558ccdUL; h ^= h >> 33; return h == 0 ? 1 : h;
        }
        static readonly float[] TMag = { 1, 1.9f, 2.5f, 3.4f, 4.4f, 5.1f, 5.9f, 7.3f, 8.9f };
        static readonly float[] TTeff = { 9700, 8100, 7220, 6550, 5920, 5660, 5280, 4450, 3850 };
        static float TeffFor(float mag, ref ulong st)
        {
            double r = U01(ref st);
            if (mag < -3) return r < 0.3 ? 3600f + (float)(U01(ref st) * 600) : 18000f + (float)(U01(ref st) * 17000);           // red supergiants / OB
            if (mag < 1) return r < 0.6 ? 4000f + (float)(U01(ref st) * 1100) : 9500f + (float)((1 - mag) * 2500 * U01(ref st)); // K giants / B-A
            float[] mm = TMag, tt = TTeff;
            for (int i = 0; i < mm.Length - 1; i++) if (mag <= mm[i + 1]) return Mathf.Lerp(tt[i], tt[i + 1], (mag - mm[i]) / (mm[i + 1] - mm[i]));
            return 3600f;
        }

        // ================================================================ cells
        // A cell's stars depend only on the galaxy, the bin and the cell: made once, later scans copy and filter them. Storage is
        // pooled (flat arrays, struct dictionary values): one small array a cell made Unity's collector stop the game for seconds.
        const int POOL_MAX = 1500000;                      // stars kept per bin at most (22 bytes each, x2 while packing)
        internal struct CellKey : IEquatable<CellKey>
        {
            public long i, j, k;
            public bool Equals(CellKey o) { return i == o.i && j == o.j && k == o.k; }
            public override bool Equals(object o) { return o is CellKey && Equals((CellKey)o); }
            public override int GetHashCode() { unchecked { return (int)(i * 73856093L ^ j * 19349663L ^ k * 83492791L); } }
        }
        internal struct Cell { public int start, n, use; }
        internal class Pool
        {
            public readonly Dictionary<CellKey, Cell> cells = new Dictionary<CellKey, Cell>();
            public float[] u = new float[3 * 1024], m = new float[1024], t = new float[1024]; public ushort[] s = new ushort[1024]; public int top;
            float[] u2, m2, t2; ushort[] s2; public readonly List<CellKey> keys = new List<CellKey>();
            // room for more stars: forget cells unused for a while (oldest first if still short), pack, grow if needed
            public void Reserve(int need, int scan)
            {
                if (top + need <= m.Length) return;
                keys.Clear(); long all = 0; foreach (var kv in cells) { keys.Add(kv.Key); all += kv.Value.n; }
                int cap = m.Length; while (cap < POOL_MAX && cap < 2 * (all + need)) cap = Math.Min(POOL_MAX, cap * 2); cap = Math.Max(cap, need);
                if (u2 == null || m2.Length != cap) { u2 = new float[3 * cap]; m2 = new float[cap]; t2 = new float[cap]; s2 = new ushort[cap]; }
                int w = 0;
                for (int pass = 0; pass < 2; pass++)                                            // cells in use first, then older ones while there is room
                    foreach (var key in keys)
                    {
                        Cell c; if (!cells.TryGetValue(key, out c) || c.n == 0) continue;
                        if ((scan - c.use <= 2) != (pass == 0)) continue;
                        if (w + c.n + need > cap) { cells.Remove(key); continue; }
                        Array.Copy(u, 3 * c.start, u2, 3 * w, 3 * c.n); Array.Copy(m, c.start, m2, w, c.n); Array.Copy(t, c.start, t2, w, c.n); Array.Copy(s, c.start, s2, w, c.n);
                        c.start = w; w += c.n; cells[key] = c;
                    }
                var fu = u; u = u2; u2 = fu; var fm = m; m = m2; m2 = fm; var ft = t; t = t2; t2 = ft; var fs = s; s = s2; s2 = fs; top = w;
                if (u2.Length != u.Length) { u2 = null; m2 = null; t2 = null; s2 = null; }
            }
        }
        static Pool[] MakePools() { var c = new Pool[BINS]; for (int i = 0; i < c.Length; i++) c[i] = new Pool(); return c; }
        static int scanNo;
        public static int CachedStars { get { int n = 0; foreach (Host h in hosts) foreach (Pool p in h.pools) n += p.top; return n; } }

        [ThreadStatic] static float[] tu, tm, tt; [ThreadStatic] static ushort[] ts;
        static Cell MakeCell(Host g, int b, long i, long j, long k, double cell, double cat2, int scan)
        {
            // as many as the densest spot of the cell would give, each kept as likely as its own spot is dense
            double cx = (i + 0.5) * cell - g.g.C.x, cy = (j + 0.5) * cell - g.g.C.y, cz = (k + 0.5) * cell - g.g.C.z, h = H[b], top = DensityTop(g, cx, cy, cz, 0.5 * cell, h), lambda = PHI_SCALE * Phi[b] * top * cell * cell * cell;
            if (lambda < 1e-7) return new Cell();
            ulong ch = Hash(g.salt, b, i, j, k), st = ch; int n = Math.Min(Poisson(lambda, ref st), 65535); if (n == 0) return new Cell();
            if (tm == null || tm.Length < n) { int c = Math.Max(n, 1024); tu = new float[3 * c]; tm = new float[c]; tt = new float[c]; ts = new ushort[c]; }
            int w = 0;
            for (int q = 0; q < n; q++)
            {
                double ux = U01(ref st), uy = U01(ref st), uz = U01(ref st), u = U01(ref st), keep = U01(ref st);
                if (keep * top > Density(g, cx + (ux - 0.5) * cell, cy + (uy - 0.5) * cell, cz + (uz - 0.5) * cell, h)) continue;
                if (cat2 > 0)
                {
                    double ax = (i + ux) * cell, ay = (j + uy) * cell, az = (k + uz) * cell;
                    if (ax * ax + ay * ay + az * az < cat2 * Math.Exp(-0.92103403719761836 * u)) continue;              // the catalog has it
                }
                float mag = BinM[b] + (float)u; ulong tsd = ch ^ ((ulong)(q + 1) * 0x9E3779B97F4A7C15UL); if (tsd == 0) tsd = 1;
                tu[3 * w] = (float)ux; tu[3 * w + 1] = (float)uy; tu[3 * w + 2] = (float)uz; tm[w] = mag; tt[w] = TeffFor(mag, ref tsd); ts[w] = (ushort)q; w++;
            }
            if (w == 0) return new Cell();
            Pool pl = g.pools[b]; pl.Reserve(w, scan); int s0 = pl.top;
            Array.Copy(tu, 0, pl.u, 3 * s0, 3 * w); Array.Copy(tm, 0, pl.m, s0, w); Array.Copy(tt, 0, pl.t, s0, w); Array.Copy(ts, 0, pl.s, s0, w);
            pl.top += w; return new Cell { start = s0, n = w };
        }

        // ================================================================ a scan
        // one output block per galaxy and bin, reused (no garbage)
        class BinOut
        {
            public int n; public double[] x = new double[256], y = new double[256], z = new double[256]; public float[] m = new float[256], t = new float[256]; public long[] id = new long[256]; public byte[] s = new byte[256];
            public readonly Vector3d[] a = new Vector3d[4];
            public void Grow() { int c = x.Length * 2; Array.Resize(ref x, c); Array.Resize(ref y, c); Array.Resize(ref z, c); Array.Resize(ref m, c); Array.Resize(ref t, c); Array.Resize(ref id, c); Array.Resize(ref s, c); }
        }
        static readonly BinOut[] outs = MakeOuts();
        static BinOut[] MakeOuts() { var o = new BinOut[BINS * MAX_HOSTS]; for (int i = 0; i < o.Length; i++) o[i] = new BinOut(); return o; }

        static float less; static int tally; static volatile bool full;                         // magnitudes the limit is lowered by among too many stars
        /// <summary>Worker: fills Next with the stars brighter than 'limit' as seen from anywhere on the camera's way (or the MAX
        /// brightest of them).</summary>
        public static void Generate(Part[] parts, float limit)
        {
            StarSet S = Next; S.n = 0; S.parts = parts; S.cut = false; int jobs = parts.Length * BINS, total = 0; float want = limit;
            // two cores stay free and the threads run below normal: a dense galaxy takes a while and used to starve the game itself
            var po = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 2) };
            for (int go = 0; go < 14; go++)
            {
                scanNo++; tally = 0; full = false; limit = want - less; float lm = limit;
                Parallel.For(0, jobs, po, k =>
                {
                    Thread th = Thread.CurrentThread; var pr = th.Priority;
                    try { th.Priority = System.Threading.ThreadPriority.BelowNormal; } catch (Exception) { }
                    try { GenBin(parts[k / BINS], k % BINS, outs[k], lm); }
                    catch (Exception e) { Debug.LogWarning("[KerbalCosmos] procedural bin: " + e); outs[k].n = 0; }
                    finally { try { th.Priority = pr; } catch (Exception) { } }
                });
                if (!full) break; less += 0.8f;                                                  // far too many: at once with a lower limit
            }
            for (int k = 0; k < jobs; k++) total += outs[k].n;
            if (total > 1.15 * MAX) less += (float)(Math.Log10(total / (1.05 * MAX)) / 0.6);
            else if (less > 0 && total < 0.9 * MAX) less = Math.Max(0, less - (float)Math.Min(0.3, Math.Log10(MAX / Math.Max(1000.0, total)) / 0.6));
            S.limit = limit; float lim = float.MaxValue;
            if (total > MAX)
            {
                // the MAX brightest as seen from the camera. The faint ones far along the way go first; the next set has them
                S.cut = true; const int HB = 512; const float LO = -10f, W = 0.05f; var hist = new int[HB];
                for (int k = 0; k < jobs; k++) { BinOut o = outs[k]; for (int q = 0; q < o.n; q++) hist[Math.Max(0, Math.Min(HB - 1, (int)((App(o, q) - LO) / W)))]++; }
                int cum = 0, cb = HB; for (int h = 0; h < HB; h++) { if (cum + hist[h] > MAX) { cb = h; break; } cum += hist[h]; }
                lim = LO + cb * W; S.limit = Math.Min(S.limit, lim);
            }
            S.Room(Math.Min(total, MAX)); int n = 0;
            for (int p = 0; p < parts.Length; p++)
            {
                parts[p].first = n;
                for (int b = 0; b < BINS; b++)
                {
                    BinOut o = outs[p * BINS + b];
                    if (lim == float.MaxValue)
                    {
                        Array.Copy(o.x, 0, S.x, n, o.n); Array.Copy(o.y, 0, S.y, n, o.n); Array.Copy(o.z, 0, S.z, n, o.n); Array.Copy(o.m, 0, S.m, n, o.n);
                        Array.Copy(o.t, 0, S.teff, n, o.n); Array.Copy(o.id, 0, S.id, n, o.n); Array.Copy(o.s, 0, S.stream, n, o.n); n += o.n; continue;
                    }
                    for (int q = 0; q < o.n && n < MAX; q++)
                    {
                        if (App(o, q) >= lim) continue;
                        S.x[n] = o.x[q]; S.y[n] = o.y[q]; S.z[n] = o.z[q]; S.m[n] = o.m[q]; S.teff[n] = o.t[q]; S.id[n] = o.id[q]; S.stream[n] = o.s[q]; n++;
                    }
                }
                parts[p].n = n - parts[p].first;
            }
            S.n = n;
        }
        static float App(BinOut o, int q)
        {
            Vector3d a = o.a[o.s[q] & 3]; double dx = o.x[q] - a.x, dy = o.y[q] - a.y, dz = o.z[q] - a.z;
            return (float)(o.m[q] + 2.5 * Math.Log10(Math.Max(dx * dx + dy * dy + dz * dz, 1e-12) / 100.0));
        }

        // i * cell - o without the rounding of the product (Dekker): cell edges stay exact however far the origin is
        static double Off(long i, double cell, double o)
        {
            double a = i, p = a * cell; const double SPLIT = 134217729.0;
            double t = SPLIT * a, ah = t - (t - a), al = a - ah; t = SPLIT * cell; double bh = t - (t - cell), bl = cell - bh;
            return (p - o) + (((ah * bh - p) + ah * bl + al * bh) + al * bl);
        }
        static double SegDist2(double x, double y, double z, Vector3d a, Vector3d ab, double ab2)
        {
            double px = x - a.x, py = y - a.y, pz = z - a.z, t = ab2 > 0 ? Math.Max(0, Math.Min(1, (px * ab.x + py * ab.y + pz * ab.z) / ab2)) : 0;
            px -= t * ab.x; py -= t * ab.y; pz -= t * ab.z; return px * px + py * py + pz * pz;
        }

        /// <summary>How far a star of this bin is seen at a visibility limit, pc.</summary>
        public static double Reach(int bin, float limit) { return 10.0 * Math.Pow(10, (limit - BinM[bin]) / 5.0); }

        static void GenBin(Part pt, int b, BinOut o, float limit)
        {
            o.n = 0; Host g = pt.h; Pool pl = g.pools[b]; var dict = pl.cells; Vector3d O = pt.O;
            double cell = Reach(b, GRID_LIMIT) / 3.0, r = Reach(b, limit), r2 = r * r;
            double cat2 = g.home ? 100.0 * Math.Pow(10, 0.4 * (CATALOG_LIMIT - BinM[b])) : 0;     // (distance from the Sun)^2 below which the catalog has it
            // each of the four streams' own way through the star field. At most 4 reaches long: a faint dwarf is seen from under
            // a parsec, and a whole flight boxed in its cells would be 1e16 of them; the next sets cover the rest in time
            var sa = o.a; var sb = new Vector3d[4]; var ab = new Vector3d[4]; var ab2 = new double[4]; Vector3d ma = Vector3d.zero, mb = Vector3d.zero;
            for (int q = 0; q < 4; q++)
            {
                Vector3d a = pt.a - KCTime.Stream(pt.m0, 4 * b + q), e = pt.b - KCTime.Stream(pt.m1, 4 * b + q); double L = (e - a).magnitude; if (L > 4 * r) e = a + (e - a) * (4 * r / L);
                sa[q] = a; sb[q] = e; ab[q] = e - a; ab2[q] = ab[q].sqrMagnitude; ma += a * 0.25; mb += e * 0.25;
            }
            double spread = 0; for (int q = 0; q < 4; q++) spread = Math.Max(spread, Math.Max((sa[q] - ma).magnitude, (sb[q] - mb).magnitude));
            bool one = spread < 0.3 * cell; int passes = one ? 1 : 4;
            for (int ps = 0; ps < passes; ps++)
            {
                Vector3d a = one ? ma : sa[ps], e = one ? mb : sb[ps], d = e - a; double d2 = d.sqrMagnitude, reach = r + cell * 0.8661 + (one ? spread : 0), reach2 = reach * reach;
                double far = (g.home ? 3.2 : 2.2) * g.g.R + reach; Vector3d gc = g.g.C - O; if (SegDist2(gc.x, gc.y, gc.z, a, d, d2) > far * far) continue;     // nowhere near it
                Vector3d aA = O + a, bA = O + e;
                long i0 = (long)Math.Floor((Math.Min(aA.x, bA.x) - reach) / cell) - 1, i1 = (long)Math.Floor((Math.Max(aA.x, bA.x) + reach) / cell) + 1;
                long j0 = (long)Math.Floor((Math.Min(aA.y, bA.y) - reach) / cell) - 1, j1 = (long)Math.Floor((Math.Max(aA.y, bA.y) + reach) / cell) + 1;
                long k0 = (long)Math.Floor((Math.Min(aA.z, bA.z) - reach) / cell) - 1, k1 = (long)Math.Floor((Math.Max(aA.z, bA.z) + reach) / cell) + 1;
                for (long i = i0; i <= i1; i++)
                {
                    double lx = Off(i, cell, O.x); if (full) return;
                    for (long j = j0; j <= j1; j++)
                    {
                        double ly = Off(j, cell, O.y);
                        for (long k = k0; k <= k1; k++)
                        {
                            double lz = Off(k, cell, O.z);
                            if (SegDist2(lx + 0.5 * cell, ly + 0.5 * cell, lz + 0.5 * cell, a, d, d2) > reach2) continue;
                            var key = new CellKey { i = i, j = j, k = k }; Cell c; bool had = dict.TryGetValue(key, out c);
                            if (!had) c = MakeCell(g, b, i, j, k, cell, cat2, scanNo);
                            if (!had || c.use != scanNo) { c.use = scanNo; dict[key] = c; }
                            if (c.n == 0) continue; int was = o.n;
                            ulong idBase = (Hash(g.salt, b, i, j, k) & 0xFFFFFFFFFFUL) * 64; float[] U = pl.u, Mg = pl.m, T = pl.t; ushort[] Q = pl.s;
                            for (int w = 0, s = c.start; w < c.n; w++, s++)
                            {
                                int q = Q[s] & 3; if (!one && q != ps) continue;
                                double px = lx + U[3 * s] * cell, py = ly + U[3 * s + 1] * cell, pz = lz + U[3 * s + 2] * cell, ds = SegDist2(px, py, pz, sa[q], ab[q], ab2[q]);
                                if (ds < 1e-18 || ds > r2 * Math.Exp(-0.92103403719761836 * (Mg[s] - BinM[b]))) continue;          // fainter than the limit
                                if (o.n >= o.x.Length) o.Grow();
                                o.x[o.n] = px; o.y[o.n] = py; o.z[o.n] = pz; o.m[o.n] = Mg[s]; o.t[o.n] = T[s]; o.id[o.n] = (long)(idBase + Q[s]); o.s[o.n] = (byte)(4 * b + q); o.n++;
                            }
                            if (Interlocked.Add(ref tally, o.n - was) > 3 * MAX) { full = true; return; }
                        }
                    }
                }
            }
            // the index itself: forget cells unused for a long time once it gets big (their stars' places go at the next packing)
            if (dict.Count > 300000 && (scanNo & 31) == 0)
            {
                pl.keys.Clear(); foreach (var kv in dict) if (scanNo - kv.Value.use > 64) pl.keys.Add(kv.Key);
                foreach (var kk in pl.keys) dict.Remove(kk);
            }
        }

        // ================================================================ stars along a path
        /// <summary>Finds the procedural stars a path passes close by. Its own cells: it works beside the scans.</summary>
        public class Lanes
        {
            readonly List<Host> mine = new List<Host>(); int no;
            public Part[] parts;                                                               // set on the main thread (Prepare): the galaxies the path goes through
            /// <summary>Main thread: the galaxies along the path.</summary>
            public void Prepare(List<KCNav.State> path)
            {
                var list = new List<Part>(); if (!init) Init(); no++;
                for (int i = 0; i < KCCatalog.DsoCount && list.Count < MAX_HOSTS; i++)
                {
                    double R = KCCatalog.DRadius[i], q = 1.6 * R; if (KCCatalog.DKind[i] > 1 || !(R > 0) || (KCCatalog.DAbsMag[i] > 90 && i != KCCatalog.MilkyWay)) continue; bool on = false;
                    for (int k = 0; k < path.Count && !on; k += 4) { Vector3d p = path[k].P; double dx = p.x - KCCatalog.DX[i], dy = p.y - KCCatalog.DY[i], dz = p.z - KCCatalog.DZ[i], q2 = dx * dx + dy * dy + dz * dz; if (q2 > 1e12) continue; on = Math.Abs(path[k].t - KCFlow.Now) < 1000 ? q2 < q * q : (p - KCFlow.Place(i, path[k].t)).sqrMagnitude < q * q; }
                    if (!on) continue; KCTime.Gal g = KCTime.GalOf(i); Host h = mine.Find(o => o.dso == i && o.g.C == g.C);
                    if (h == null) { Host t = HostOf(i); h = new Host { g = t.g, dso = i, home = t.home, salt = t.salt, name = t.name, N = t.N, S = t.S, Disk = t.Disk, Bulge = t.Bulge, Sph = t.Sph, SphR = t.SphR, Rd = t.Rd, Ell = t.Ell }; mine.Add(h); }
                    h.lastUsed = no; list.Add(new Part { h = h });
                }
                mine.RemoveAll(o => no - o.lastUsed > 30); parts = list.ToArray();
            }
            /// <summary>Worker.</summary>
            public void Along(List<KCNav.State> path, double near, List<KCNav.Pass> found)
            {
                if (parts == null) return; int n = path.Count; var b0 = new Vector3d[n]; var m = new KCTime.Motion[n];
                foreach (Part pt in parts)
                {
                    Host h = pt.h; Vector3d O = KCTime.Grid(path[0].P); { KCTime.Motion m0 = KCTime.At(h.g, path[0].t); Vector3d a, b; KCTime.ToBase(m0, path[0].O, path[0].l + KCTime.ShiftAt(path[0].t), out a, out b); O = a; }
                    for (int k = 0; k < n; k++) { m[k] = KCTime.At(h.g, path[k].t); Vector3d a, b; KCTime.ToBase(m[k], path[k].O, path[k].l + KCTime.ShiftAt(path[k].t), out a, out b); b0[k] = (a - O) + b; }
                    for (int bin = 0; bin < BINS; bin++)
                    {
                        double cell = Reach(bin, GRID_LIMIT) / 3.0, cat2 = h.home ? 100.0 * Math.Pow(10, 0.4 * (CATALOG_LIMIT - BinM[bin])) : 0; Pool pl = h.pools[bin]; var seen = new HashSet<CellKey>(); int budget = 4000;
                        for (int q = 0; q < 4; q++)
                        {
                            var w = new Vector3d[n]; for (int k = 0; k < n; k++) w[k] = b0[k] - KCTime.Stream(m[k], 4 * bin + q); seen.Clear();
                            for (int k = 1; k < n && budget > 0; k++)
                            {
                                Vector3d a = w[k - 1], d = w[k] - a; double L = d.magnitude; int parts_ = Math.Max(1, (int)Math.Ceiling(L / (0.5 * cell))); if (parts_ > 200) continue;     // crossed too fast to mean anything
                                for (int s = 0; s <= parts_ && budget > 0; s++)
                                {
                                    Vector3d p = O + a + d * ((double)s / parts_); double g = near + 0.25 * L / parts_;
                                    long i0 = (long)Math.Floor((p.x - g) / cell), i1 = (long)Math.Floor((p.x + g) / cell), j0 = (long)Math.Floor((p.y - g) / cell), j1 = (long)Math.Floor((p.y + g) / cell), k0 = (long)Math.Floor((p.z - g) / cell), k1 = (long)Math.Floor((p.z + g) / cell);
                                    for (long i = i0; i <= i1; i++) for (long j = j0; j <= j1; j++) for (long kk = k0; kk <= k1; kk++)
                                    {
                                        var key = new CellKey { i = i, j = j, k = kk }; if (!seen.Add(key)) continue; budget--;
                                        Cell c; if (!pl.cells.TryGetValue(key, out c)) c = MakeCell(h, bin, i, j, kk, cell, cat2, no); c.use = no; pl.cells[key] = c;
                                        double lx = Off(i, cell, O.x), ly = Off(j, cell, O.y), lz = Off(kk, cell, O.z); ulong idBase = (Hash(h.salt, bin, i, j, kk) & 0xFFFFFFFFFFUL) * 64;
                                        for (int e = c.start; e < c.start + c.n; e++)
                                        {
                                            if ((pl.s[e] & 3) != q) continue; var x = new Vector3d(lx + pl.u[3 * e] * cell, ly + pl.u[3 * e + 1] * cell, lz + pl.u[3 * e + 2] * cell); double best = near * near, bt = 0; bool hit = false;
                                            for (int z = 1; z < n; z++)
                                            {
                                                Vector3d d0 = x - w[z - 1], dd = w[z - 1] - w[z]; double LL = dd.sqrMagnitude, u = LL > 0 ? Math.Max(0, Math.Min(1, -Vector3d.Dot(d0, dd) / LL)) : 0, r2 = (d0 + dd * u).sqrMagnitude;
                                                if (r2 < best) { best = r2; bt = path[z - 1].t + (path[z].t - path[z - 1].t) * u; hit = true; }
                                            }
                                            if (hit) { long id = (long)(idBase + pl.s[e]); found.Add(new KCNav.Pass { star = KCTime.Path.Proc(h.g, 4 * bin + q, O, x), key = (1L << 56) ^ id, name = Name(id), t = bt, dist = Math.Sqrt(best), absMag = pl.m[e], teff = pl.t[e] }); }
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
            }
        }

        public static string Name(long id) { return "RS " + (id >> 6).ToString("X") + "-" + (id & 63); }
        public static double Radius(float mag, float teff)
        {
            double T = teff > 0 ? teff : 5772, L = Math.Pow(10, -0.4 * (mag - 4.83)) * KCPlanets.AllLight(T);
            return Math.Max(0.05, Math.Min(1500, Math.Sqrt(L) * (5772.0 / T) * (5772.0 / T))) * KCCatalog.RSUN;
        }
    }
}
