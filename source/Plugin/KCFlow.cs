// KerbalCosmos: the galaxies move too. Seen in the frame where the Milky Way's centre rests (KCNav, "still"):
//  * a small galaxy near a big one goes round it (the Magellanic Clouds round the Milky Way, M 32 round Andromeda), under the pull the big one
//    has out there: a circle through the place where the catalog has it, once in some hundred million to several billion years;
//  * two of about the same size near each other go round their common centre, and that centre goes its way;
//  * every other galaxy, of the catalogs or made up, falls through its group on a long and narrow way at 200 to 400 km/s: millions of light
//    years, once there and back in twelve to thirty billion years. That too comes out of its place alone, so nothing has to be kept, and the shader of the far galaxies (kc_galaxy_point.hlsl)
//    works out the same way for all of them at once.
// At year 0 all are where the tables have them. KCCatalog.DX, DY, DZ are the places NOW (renewed while the clock runs), DsoBase those of year 0.
using System;
using System.Collections.Generic;
using UnityEngine;

namespace KerbalCosmos
{
    public static class KCFlow
    {
        /// <summary>How a galaxy moves: an ellipse a (cos - 1) + b sin, and with the one it goes round (up). Never changed once made.</summary>
        public class Sway
        {
            public Vector3d a, b; public double w, cf, sf; public Sway up; public int host = -1; public bool pair;
            /// <summary>How far it has gone since year 0, pc.</summary>
            public Vector3d At(double y) { double x = w * y, s = Math.Sin(x), q = Math.Sin(0.5 * x), c = -2 * q * q; Vector3d r = a * (cf * c - sf * s) + b * (sf * c + cf * s); return up != null ? r + up.At(y) : r; }
            /// <summary>How fast it goes, pc a year.</summary>
            public Vector3d Rate(double y) { double x = w * y, s = Math.Sin(x), c = Math.Cos(x); Vector3d r = (b * (cf * c - sf * s) - a * (sf * c + cf * s)) * w; return up != null ? r + up.Rate(y) : r; }
            /// <summary>What bends its own way (without that of the one it goes round; of a pair: with that of their centre).</summary>
            public Vector3d Bend(double y) { double x = w * y, s = Math.Sin(x), c = Math.Cos(x); Vector3d r = (a * (cf * c - sf * s) + b * (sf * c + cf * s)) * (-w * w); return pair ? r + up.Bend(y) : r; }
        }
        static Sway[] of; static readonly Dictionary<double, int> byX = new Dictionary<double, int>();
        public static double[] X0, Y0, Z0; static double done; static int n; public static int Moves;      // Moves: counts the times the places have changed

        /// <summary>After the catalog has been read.</summary>
        public static void Init()
        {
            try
            {
                n = KCCatalog.DsoCount; X0 = (double[])KCCatalog.DX.Clone(); Y0 = (double[])KCCatalog.DY.Clone(); Z0 = (double[])KCCatalog.DZ.Clone(); of = new Sway[n]; done = 0; byX.Clear(); var id = new List<int>();
                for (int i = 0; i < n; i++) if (KCCatalog.DKind[i] <= 1 && KCCatalog.DRadius[i] > 0) { id.Add(i); byX[X0[i]] = i; }
                // the big ones first: whoever has no bigger one to go round can be gone round
                id.Sort((p, q) => KCCatalog.DRadius[q].CompareTo(KCCatalog.DRadius[p])); var big = new List<int>(); int mw = KCCatalog.MilkyWay; if (mw >= 0) big.Add(mw); int moons = 0, pairs = 0;
                foreach (int i in id)
                {
                    if (i == mw) continue; double R = KCCatalog.DRadius[i], best = 0; int host = -1;
                    foreach (int k in big)
                    {
                        double H = KCCatalog.DRadius[k], x = X0[i] - X0[k], q = 20 * H; if (x > q || x < -q) continue; double y = Y0[i] - Y0[k], z = Z0[i] - Z0[k], d2 = x * x + y * y + z * z; if (d2 > q * q || !(H > 1.5 * R) || d2 == 0) continue;
                        double w = 2 * Math.PI / KCTime.PeriodOf(H), pull = w * w * H * H * H / d2; if (pull > best) { best = pull; host = k; }
                    }
                    if (host < 0)
                    {
                        of[i] = Alone(X0[i], Y0[i], Z0[i]); if (R <= 6000) continue;
                        // one of about its size close by, and that one has no partner yet: a pair
                        int with = -1; double near = 15 * R; foreach (int k in big) { if (of[k] == null || of[k].up != null || k == mw || KCCatalog.DRadius[k] > 1.5 * R) continue; double x = X0[i] - X0[k]; if (x > near || x < -near) continue; double d = new Vector3d(x, Y0[i] - Y0[k], Z0[i] - Z0[k]).magnitude; if (d < near && d > 0) { near = d; with = k; } }
                        big.Add(i); if (with >= 0) { Pair(with, i); pairs++; } continue;
                    }
                    of[i] = Round(new Vector3d(X0[i] - X0[host], Y0[i] - Y0[host], Z0[i] - Z0[host]), KCCatalog.DRadius[host], X0[i], Y0[i], Z0[i]); of[i].up = of[host]; of[i].host = host; moons++;
                }
                Debug.Log("[KerbalCosmos.Flow] " + id.Count + " galaxies move, " + moons + " of them round a bigger one, " + pairs + " pairs");
            }
            catch (Exception e) { Debug.LogError("[KerbalCosmos.Flow] " + e); of = null; }
        }
        static uint Mix(uint h) { unchecked { h ^= h >> 16; h *= 0x7feb352du; h ^= h >> 15; h *= 0x846ca68bu; h ^= h >> 16; return h; } }
        static double U(uint h) { return (h >> 8) * (1.0 / 16777216.0); } static uint Bits(double v) { return BitConverter.ToUInt32(BitConverter.GetBytes((float)v), 0); }
        static uint Seed(double x, double y, double z) { unchecked { return Mix(Mix(Mix(Bits(x) ^ 0x9E3779B9u) + Bits(y)) + Bits(z)); } }
        // two round their common centre: circles in one plane, each as big as the other is heavy
        static void Pair(int i, int j)
        {
            Func<int, double> mass = k => { double H = KCCatalog.DRadius[k], q = 2 * Math.PI / KCTime.PeriodOf(H); return q * q * H * H * H; };
            Vector3d a = new Vector3d(X0[i], Y0[i], Z0[i]), r = new Vector3d(X0[j], Y0[j], Z0[j]) - a; double mi = mass(i), mj = mass(j), f = mj / (mi + mj), d = r.magnitude, w = Math.Sqrt((mi + mj) / (d * d * d)); Vector3d c = a + r * f;
            Sway whole = Alone(c.x, c.y, c.z), one = Round(r, d, c.x, c.y, c.z);
            of[i] = new Sway { a = one.a * -f, b = one.b * -f, w = w, cf = 1, sf = 0, up = whole, host = j, pair = true }; of[j] = new Sway { a = one.a * (1 - f), b = one.b * (1 - f), w = w, cf = 1, sf = 0, up = whole, host = i, pair = true };
        }
        /// <summary>A galaxy by itself. The shader has the same.</summary>
        static Sway Alone(double x, double y, double z) { return Alone(x, y, z, 12e9, 18e9, 0.15, 0.5); }
        /// <summary>How far a galaxy (its place at year 0) and how fast it had gone by the first rule (saves with flow = 1).</summary>
        public static bool First(Vector3d at, double t, bool known, out Vector3d c0, out Vector3d far, out Vector3d fast)
        {
            c0 = at; far = fast = Vector3d.zero; if (of == null) return false; Sway s = null;
            if (known) { int i; if (byX.TryGetValue(at.x, out i) && i == KCCatalog.MilkyWay) return false; s = Old(at); }
            else
            {
                double best = 4; for (int i = 0; i < n; i++) { double R = KCCatalog.DRadius[i]; if (KCCatalog.DKind[i] > 1 || !(R > 0)) continue; var c = new Vector3d(X0[i], Y0[i], Z0[i]); if (i == KCCatalog.MilkyWay) { if ((at - c).magnitude < best * R) return false; continue; } if (Math.Abs(at.x - c.x) > 5e6) continue; Sway q = Old(c); double d = (at - c - q.At(t)).magnitude / R; if (d < best) { best = d; c0 = c; s = q; } }
            }
            if (s == null) return false; far = s.At(t); fast = s.Rate(t); return true;
        }
        static Sway Old(Vector3d c) { int i; if (byX.TryGetValue(c.x, out i) && of[i] != null && of[i].host >= 0 && !(of[i].up != null && of[of[i].host] != null && of[of[i].host].host == i)) { Sway m = of[i]; int h = m.host; return new Sway { a = m.a, b = m.b, w = m.w, cf = m.cf, sf = m.sf, host = h, up = h == KCCatalog.MilkyWay ? null : Old(new Vector3d(X0[h], Y0[h], Z0[h])) }; } return Alone(c.x, c.y, c.z, 2.5e9, 4e9, 0.4, 0.6); }
        static Sway Alone(double x, double y, double z, double T0, double T1, double b0, double b1)
        {
            uint h = Seed(x, y, z), h1 = Mix(h + 1), h2 = Mix(h + 2), h3 = Mix(h + 3), h4 = Mix(h + 4), h5 = Mix(h + 5), h6 = Mix(h + 6); double w = 2 * Math.PI / (T0 + T1 * U(h1)), A = (2e-4 + 2e-4 * U(h2)) / w, c = 2 * U(h3) - 1, s = Math.Sqrt(Math.Max(0, 1 - c * c)), p = 2 * Math.PI * U(h4), f = 2 * Math.PI * U(h6);
            var e = new Vector3d(s * Math.Cos(p), s * Math.Sin(p), c); Vector3d g = Vector3d.Cross(e, Math.Abs(c) < 0.9 ? new Vector3d(0, 0, 1) : new Vector3d(1, 0, 0)).normalized; return new Sway { a = e * A, b = g * (A * (b0 + b1 * U(h5))), w = w, cf = Math.Cos(f), sf = Math.Sin(f) };
        }
        // round a bigger one: a circle, its plane as chance has it
        static Sway Round(Vector3d r, double H, double x, double y, double z)
        {
            double d = r.magnitude, w = 2 * Math.PI / KCTime.PeriodOf(H) * Math.Min(1, Math.Pow(H / d, 1.5)), p = 2 * Math.PI * U(Seed(x, y, z)); Vector3d u = r / d, e = Vector3d.Cross(u, Math.Abs(u.z) < 0.9 ? new Vector3d(0, 0, 1) : new Vector3d(1, 0, 0)).normalized, g = Vector3d.Cross(u, e);
            return new Sway { a = r, b = (e * Math.Cos(p) + g * Math.Sin(p)) * d, w = w, cf = 1, sf = 0 };
        }
        /// <summary>The way of a galaxy of the table or a slot (null: it rests, as the Milky Way does here).</summary>
        public static Sway Of(int i) { return of == null || i < 0 || i >= n || i == KCCatalog.MilkyWay ? null : of[i]; }
        /// <summary>By its place at year 0 (saved games hold that).</summary>
        public static Sway At(Vector3d c0) { int i; if (of == null) return null; if (byX.TryGetValue(c0.x, out i) && Y0[i] == c0.y && Z0[i] == c0.z) return Of(i); return Alone(c0.x, c0.y, c0.z); }
        /// <summary>A made up galaxy has come into a slot of the table (its place of year 0 is in DX, DY, DZ).</summary>
        public static void Slot(int i)
        {
            if (of == null) return; X0[i] = KCCatalog.DX[i]; Y0[i] = KCCatalog.DY[i]; Z0[i] = KCCatalog.DZ[i]; of[i] = Alone(X0[i], Y0[i], Z0[i]); if (done != 0) Put(i, done);
        }
        static void Put(int i, double y) { Sway s = of[i]; if (s == null) return; Vector3d m = s.At(y); KCCatalog.DX[i] = X0[i] + m.x; KCCatalog.DY[i] = Y0[i] + m.y; KCCatalog.DZ[i] = Z0[i] + m.z; }
        /// <summary>Once a frame, when the clock has moved: all places as of now (to a hundredth of a parsec).</summary>
        public static void Tick(double y)
        {
            if (of == null || Math.Abs(y - done) < 30) return; done = y; Moves++; int mw = KCCatalog.MilkyWay;
            for (int i = 0; i < n; i++) if (i != mw && of[i] != null && KCCatalog.DKind[i] <= 1) Put(i, y);
        }
        /// <summary>Where a galaxy is at any time (still frame).</summary>
        public static Vector3d Place(int i, double y) { if (X0 == null) return KCCatalog.DsoBase(i); var c = new Vector3d(X0[i], Y0[i], Z0[i]); Sway s = Of(i); return s != null ? c + s.At(y) : c; }
        /// <summary>The time the table's places are of.</summary>
        public static double Now { get { return done; } }
        /// <summary>The galaxy that is nearest for its size, to go along with from outside too (12 radii), and how much: all up to 4 radii.</summary>
        public static KCTime.Gal Company(Vector3d p, double y, out double part)
        {
            part = 0; int best = -1; double f = 12; if (KCCatalog.DX == null) return new KCTime.Gal(); double dy = Math.Abs(y - done) < 100 ? 0 : 6e5;
            for (int i = 0; i < KCCatalog.DsoCount; i++)
            {
                double R = KCCatalog.DRadius[i]; if (KCCatalog.DKind[i] > 1 || !(R > 0)) continue; double q = f * R + dy, a = p.x - KCCatalog.DX[i]; if (a > q || a < -q) continue; double b = p.y - KCCatalog.DY[i], c = p.z - KCCatalog.DZ[i]; if (b > q || b < -q || c > q || c < -q) continue;
                double d = dy == 0 ? Math.Sqrt(a * a + b * b + c * c) : (p - Place(i, y)).magnitude; if (d < f * R) { f = d / R; best = i; }
            }
            if (best < 0) return new KCTime.Gal(); part = Wide(f, 4, 12); return KCTime.GalOf(best);
        }
        /// <summary>1 up to lo, 0 from hi on.</summary>
        public static double Wide(double q, double lo, double hi) { if (q <= lo) return 1; if (q >= hi) return 0; q = (hi - q) / (hi - lo); return q * q * (3 - 2 * q); }
    }
}
