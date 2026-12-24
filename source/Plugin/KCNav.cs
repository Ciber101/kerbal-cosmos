// KerbalCosmos: finding the way between the stars. Pure mathematics, no game objects:
//  * free flight under the gravity of the galaxy around the craft (its mass spread through the disc: inside, the pull grows
//    with the distance from the centre, so a circular orbit goes round with the stars; outside, that of its whole mass)
//    and of the stars it comes near. It is worked out to the last digits whatever the step (Step), so that the way ahead,
//    the planner and the flight itself agree, however fast the universe clock runs;
//  * the path ahead; the closest approach to anything that moves; the stars the path passes;
//  * the velocity that brings a craft to a (moving) target in a given time, found by shooting;
//  * the burn that leaves a planet or a star in a wanted direction (hyperbolic departure).
// Places are in the frame that rests with the Milky Way's centre ("still", KCTime.Shift away from the Sun's), grid origin + local
// in parsecs; speeds in parsecs a year; times in universe years.
using System;
using System.Collections.Generic;
using UnityEngine;

namespace KerbalCosmos
{
    public static class KCNav
    {
        public const double GPC = 4.498502151469554e-15;                   // G in pc^3 / (Msun yr^2)
        public const double KMS = 1.0227121650537077e-6;                   // 1 km/s in pc / yr
        public const double PCM = 3.0856775814913673e16, YEAR = 365.25 * 86400.0, C = 299792.458 * KMS, AU_PC = 4.84813681109536e-6;

        /// <summary>A craft on its way: place (grid origin + local), velocity, at a universe year.</summary>
        public struct State { public Vector3d O, l, v; public double t; public Vector3d P { get { return O + l; } } }

        /// <summary>A star that is felt when the craft is near it.</summary>
        public struct Star
        {
            public KCTime.Path path; public double gm, reach; public long key;                 // reach: its whole pull up to here, nothing from three times as far on
            public static Star Of(KCTime.Path p, double massSol, long key) { return new Star { path = p, gm = GPC * massSol, key = key, reach = 0.1 * Math.Max(0.5, Math.Pow(Math.Max(1e-3, massSol), 1.0 / 3)) }; }
        }
        /// <summary>What pulls on it.</summary>
        public class Field
        {
            public KCTime.Gal g;
            /// <summary>All galaxies felt on the way, g among them (null: g alone).</summary>
            public KCTime.Gal[] near; public double scale = 1;                                  // (1: the pull as it is)
            /// <summary>The stars that are felt (the first n). Far from all of them their pulls even out: that is the galaxy's.</summary>
            public Star[] stars = new Star[8]; public int n;
            public void Add(Star s) { if (!s.path.ok || !(s.gm > 0)) return; for (int i = 0; i < n; i++) if (stars[i].key == s.key) return; if (n == stars.Length) Array.Resize(ref stars, 2 * n); stars[n++] = s; }
            public Field Copy() { return new Field { g = g, near = near, scale = scale, stars = (Star[])stars.Clone(), n = n }; }
            public double Mass { get { return g.ok ? g.Omega * g.Omega * g.R * g.R * g.R / GPC : 0; } }        // Suns
        }
        /// <summary>The galaxy whose pull counts at a place: the one that pulls hardest within 30 radii.</summary>
        public static KCTime.Gal Puller(Vector3d p)
        {
            int best = -1; double bestA = 0; if (KCCatalog.DX == null) return new KCTime.Gal();
            for (int i = 0; i < KCCatalog.DsoCount; i++)
            {
                double R = KCCatalog.DRadius[i]; if (KCCatalog.DKind[i] > 1 || !(R > 0)) continue;
                double dx = p.x - KCCatalog.DX[i], dy = p.y - KCCatalog.DY[i], dz = p.z - KCCatalog.DZ[i], q = 30 * R;
                if (dx > q || dx < -q || dy > q || dy < -q || dz > q || dz < -q) continue;
                double r2 = dx * dx + dy * dy + dz * dz, w = 2 * Math.PI / KCTime.PeriodOf(R), a = r2 < R * R ? w * w * Math.Sqrt(r2) : w * w * R * R * R / r2; if (r2 > q * q) continue;
                if (r2 < R * R) a *= 1000;                                                    // inside one: that one
                if (a > bestA) { bestA = a; best = i; }
            }
            return best >= 0 ? KCTime.GalOf(best) : new KCTime.Gal();
        }
        /// <summary>The same with all galaxies where they were at year 0 (older saves).</summary>
        public static KCTime.Gal PullerThen(Vector3d p)
        {
            int best = -1; double f = 12; for (int i = 0; i < KCCatalog.DsoCount; i++) { double R = KCCatalog.DRadius[i]; if (KCCatalog.DKind[i] > 1 || !(R > 0)) continue; double d = (KCCatalog.DsoBase(i) - p).magnitude / R; if (d < f) { f = d; best = i; } }
            return best >= 0 ? KCTime.GalOf(best) : new KCTime.Gal();
        }
        /// <summary>The galaxies felt anywhere on the way from a to b: those that pull hardest at their nearest.</summary>
        public static KCTime.Gal[] Near(Vector3d a, Vector3d b)
        {
            if (KCCatalog.DX == null) return null; const int N = 24; var id = new int[N]; var f = new double[N]; int n = 0; Vector3d ab = b - a; double L2 = ab.sqrMagnitude;
            for (int i = 0; i < KCCatalog.DsoCount; i++)
            {
                double R = KCCatalog.DRadius[i]; if (KCCatalog.DKind[i] > 1 || !(R > 0)) continue; double x = KCCatalog.DX[i] - a.x, y = KCCatalog.DY[i] - a.y, z = KCCatalog.DZ[i] - a.z, u = L2 > 0 ? (x * ab.x + y * ab.y + z * ab.z) / L2 : 0; u = u < 0 ? 0 : u > 1 ? 1 : u;
                x -= ab.x * u; y -= ab.y * u; z -= ab.z * u; double d2 = x * x + y * y + z * z; if (d2 > 1e4 * R * R) continue; double w = 2 * Math.PI / KCTime.PeriodOf(R), pull = w * w * R * R * R / Math.Max(d2, R * R); if (n == N && pull <= f[N - 1]) continue;
                int k = n < N ? n++ : N - 1; while (k > 0 && f[k - 1] < pull) { f[k] = f[k - 1]; id[k] = id[k - 1]; k--; } f[k] = pull; id[k] = i;
            }
            var r = new KCTime.Gal[n]; for (int i = 0; i < n; i++) r[i] = KCTime.GalOf(id[i]); return r;
        }
        /// <summary>What pulls on something that is at a (and is to go to b).</summary>
        public static Field FieldAt(Vector3d a) { return FieldAt(a, a); }
        public static Field FieldAt(Vector3d a, Vector3d b) { return new Field { g = Puller(a), near = Near(a, b) }; }
        /// <summary>Where a star (or anything with a Path) is in the still frame at a time.</summary>
        public static void Cosmic(KCTime.Path p, double t, out Vector3d O, out Vector3d l) { p.Exact(t, out O, out l); l -= KCTime.ShiftAt(t); }
        /// <summary>The Sun's velocity in the still frame.</summary>
        public static Vector3d SunVel(double t)
        {
            KCTime.Gal g = KCTime.Home; return g.ok ? Vector3d.Cross(g.ez, -KCTime.ShiftAt(t) - g.C) * g.Omega : Vector3d.zero;
        }
        /// <summary>A way round a galaxy: lowest and highest point (pc from its centre), years until it is there, years once round, tilt to the disc (degrees), speed (pc a year).</summary>
        public struct Round { public bool ok; public double pe, ap, tPe, tAp, period, incl, speed, at; }
        /// <summary>The way round a galaxy that something is on, by its energy and swing (its pull as in Pull, nothing else counted).</summary>
        public static Round RoundOf(State s, KCTime.Gal g)
        {
            var o = new Round(); if (!g.ok) return o; Vector3d r = s.P - g.CAt(s.t), v = s.v - g.Go(s.t), h = Vector3d.Cross(r, v); double w2 = g.Omega * g.Omega, R = g.R, at = r.magnitude, L = h.magnitude, vr = at > 0 ? Vector3d.Dot(r, v) / at : 0; if (!(at > 0) || at > 30 * R || double.IsNaN(L)) return o;
            Func<double, double> Phi = q => q < R ? w2 * (0.5 * q * q - 1.5 * R * R) : -w2 * R * R * R / q; double E = 0.5 * v.sqrMagnitude + Phi(at); Func<double, double> F = q => 2 * (E - Phi(q)) - L * L / (q * q);
            // the round orbit with this swing, between the two
            double rc = L <= Math.Sqrt(w2) * R * R ? Math.Sqrt(L / Math.Sqrt(w2)) : L * L / (w2 * R * R * R), lo = 0, hi = Math.Min(at, rc); if (F(hi) < 0) o.pe = hi; else { for (int i = 0; i < 80; i++) { double m = 0.5 * (lo + hi); if (F(m) > 0) hi = m; else lo = m; } o.pe = hi; }
            o.ok = true; o.at = at; o.speed = v.magnitude; o.incl = L > 0 ? Math.Acos(Math.Max(-1, Math.Min(1, Vector3d.Dot(h / L, g.ez)))) * 180 / Math.PI : 90;
            if (E >= 0) { o.ap = double.PositiveInfinity; o.tAp = o.period = double.PositiveInfinity; o.tPe = vr < 0 ? Between(F, o.pe, 1.0001 * at, at, o.pe) : double.NaN; return o; }
            lo = Math.Max(at, rc); hi = Math.Max(2 * lo, -2 * w2 * R * R * R / E); if (F(lo) < 0) o.ap = lo; else { for (int i = 0; i < 90; i++) { double m = 0.5 * (lo + hi); if (F(m) > 0) lo = m; else hi = m; } o.ap = lo; }
            double turn, half, up; if (o.ap - o.pe < 1e-9 * o.ap) { o.period = 2 * Math.PI * at / Math.Max(1e-30, v.magnitude); o.tAp = o.tPe = 0; return o; }
            half = Sweep(F, o.pe, o.ap, Math.PI, L, out turn); up = Sweep(F, o.pe, o.ap, Math.Acos(Math.Max(-1, Math.Min(1, ((o.ap + o.pe) * 0.5 - at) / ((o.ap - o.pe) * 0.5)))), L, out rc);
            if (vr >= 0) { o.tAp = half - up; o.tPe = 2 * half - up; } else { o.tPe = up; o.tAp = half + up; } o.period = turn > 0 ? half * 2 * Math.PI / turn : 2 * half; return o;
        }
        // years from the lowest point up to a phase (0 lowest, pi highest), and the angle it goes round meanwhile
        static double Sweep(Func<double, double> F, double pe, double ap, double to, double L, out double turn)
        {
            const int N = 96; double m = 0.5 * (ap + pe), a = 0.5 * (ap - pe), t = 0; turn = 0; for (int i = 0; i < N; i++) { double u = to * (i + 0.5) / N, r = m - a * Math.Cos(u), f = F(r); if (!(f > 0)) continue; double dt = a * Math.Sin(u) / Math.Sqrt(f) * to / N; t += dt; turn += L / (r * r) * dt; } return t;
        }
        // years between two distances on the way in (open orbits)
        static double Between(Func<double, double> F, double pe, double top, double from, double to) { double t = 0; const int N = 200; for (int i = 0; i < N; i++) { double u = (i + 0.5) / N, r = pe + (from - pe) * u * u, f = F(r); if (f > 0) t += 2 * u * (from - pe) / N / Math.Sqrt(f); } return t; }
        /// <summary>How space around a place moves: with the stars of a galaxy's disc, around it with the galaxy, at rest between them.</summary>
        public static Vector3d Local(KCTime.Gal g, Vector3d p, double t)
        {
            if (!g.ok) return Vector3d.zero; Vector3d r = p - g.CAt(t); double f = r.magnitude / g.R, w = f <= 1 ? 1 : f >= 1.5 ? 0 : (1.5 - f) / 0.5; w = w * w * (3 - 2 * w);
            Vector3d v = w > 0 ? Vector3d.Cross(g.ez, r) * (g.Omega * w) : Vector3d.zero; return g.sway != null && f < 12 ? v + g.Go(t) * KCFlow.Wide(f, 4, 12) : v;
        }
        // how much a galaxy keeps to itself what is in it: a thousandth inside, all from three radii on
        static double Open(double q) { if (q >= 3) return 1; if (q <= 1) return 1e-3; q = 0.5 * (q - 1); return 1e-3 + 0.999 * q * q * (3 - 2 * q); }
        // the pull at a place; live: which of the stars to count (bits); time: the shortest time in which it changes there (a turn of a galaxy / 2 pi)
        [ThreadStatic] static Vector3d[] cr;                                                 // from each galaxy's centre
        static Vector3d Pull(Field f, Vector3d O, Vector3d l, double t, int live, out double time)
        {
            Vector3d a = Vector3d.zero; time = double.MaxValue; KCTime.Gal[] n = f.near; int N = n != null ? n.Length : 0;
            if (N > 1)
            {
                // galaxies stand still here, and what is inside one falls along with it in the pull of the others: only its own counts there
                double lo = 1, wide = 0; int own = -1, top = -1; if (cr == null || cr.Length < N) cr = new Vector3d[N + 8];
                for (int i = 0; i < N; i++)
                {
                    Vector3d r = (O - n[i].C) + l; if (n[i].sway != null) r -= n[i].sway.At(t); cr[i] = r; double q = r.magnitude / n[i].R; if (q < 3) { double o = Open(q); if (o < lo) { lo = o; own = i; } }
                    if (q < 20 && n[i].sway != null && n[i].sway.up == null && n[i].sway.host < 0) { double k = KCFlow.Wide(q, 6, 20); if (k > wide) { wide = k; top = i; } }
                }
                // what bends a galaxy's own way takes along what belongs to it
                if (top >= 0) a += n[top].sway.Bend(t) * wide; if (own >= 0 && n[own].sway != null && n[own].sway.host >= 0) a += n[own].sway.Bend(t) * (1 - lo);
                for (int i = 0; i < N; i++)
                {
                    Vector3d r = cr[i]; double w2 = n[i].Omega * n[i].Omega, R = n[i].R, d2 = r.sqrMagnitude, q = Math.Sqrt(d2) / R, k = lo / Open(q); a += r * (d2 <= R * R ? -w2 * k : -w2 * k / (q * q * q));
                    if (k > 0.01) time = Math.Min(time, q <= 1 ? 1 / n[i].Omega : q * Math.Sqrt(q) / n[i].Omega);
                }
            }
            else if (f.g.ok)
            {
                Vector3d r = (O - f.g.C) + l; if (f.g.sway != null) { r -= f.g.sway.At(t); a = f.g.sway.Bend(t); } double w2 = f.g.Omega * f.g.Omega, R = f.g.R, d2 = r.sqrMagnitude, q = Math.Sqrt(d2) / R;
                a += r * (q <= 1 ? -w2 : -w2 / (q * q * q)); time = q <= 1 ? 1 / f.g.Omega : q * Math.Sqrt(q) / f.g.Omega;
            }
            for (int i = 0; live != 0; i++, live >>= 1)
            {
                if ((live & 1) == 0) continue; Vector3d sO, sl; Cosmic(f.stars[i].path, t, out sO, out sl); Vector3d r = (O - sO) + (l - sl); double d2 = r.sqrMagnitude + 1e-18, d = Math.Sqrt(d2), far = 0.5 * (d / f.stars[i].reach - 1);
                if (far >= 1) continue; double k = f.stars[i].gm / (d2 * d); if (far > 0) k *= 1 - far * far * far * (10 - far * (15 - 6 * far)); a -= r * k;
            }
            return f.scale == 1 ? a : a * f.scale;
        }
        const double GRID = 1024;
        static void Tidy(ref State s)
        {
            if (Math.Abs(s.l.x) < 0.75 * GRID && Math.Abs(s.l.y) < 0.75 * GRID && Math.Abs(s.l.z) < 0.75 * GRID) return;
            Vector3d g = KCTime.Grid(s.l); s.O += g; s.l -= g;
        }

        // One long step: made with 1, 2, 3 ... parts and carried on to infinitely many (Stoermer's rule, Bulirsch and Stoer). False: too long.
        const int ROWS = 9; [ThreadStatic] static Vector3d[] rx, rv;
        static bool Leap(ref State s, double H, Field f, int live, Vector3d a0, double tol, out int rows)
        {
            Vector3d[] X = rx ?? (rx = new Vector3d[ROWS]), V = rv ?? (rv = new Vector3d[ROWS]); double no, was = double.MaxValue; rows = 0;
            for (int j = 0; j < ROWS; j++)
            {
                int n = j + 1; double h = H / n; Vector3d A = a0 * 0.5, x = (s.v + A * h) * h;
                for (int i = 1; i < n; i++) { A += Pull(f, s.O, s.l + x, s.t + i * h, live, out no); x += (s.v + A * h) * h; }
                Vector3d u = (A + Pull(f, s.O, s.l + x, s.t + H, live, out no) * 0.5) * h, ex = x, eu = u;
                for (int k = 1; k <= j; k++) { double q = n / (double)(n - k); q = 1 / (q * q - 1); ex = x - X[k - 1]; eu = u - V[k - 1]; X[k - 1] = x; V[k - 1] = u; x += ex * q; u += eu * q; ex *= q; eu *= q; }
                X[j] = x; V[j] = u; rows = n; double err = Math.Max(ex.magnitude, eu.magnitude * Math.Abs(H)); if (double.IsNaN(err)) return false;
                if (j > 0 && (err <= tol || (j == ROWS - 1 && err <= 20 * tol))) { s.l += x; s.v += u; s.t += H; return true; }
                if (j >= 4 && err > 0.3 * was && err > 1e3 * tol) return false; was = err;                                  // it gets no better: shorter
            }
            return false;
        }
        /// <summary>On in time. The step follows the pull (long ones out in the open, short ones by a star), its error stays under a thousandth
        /// of an astronomical unit. At most 'max' steps; what is left is returned. way: the places in between are added to it.</summary>
        public static double Step(ref State s, double years, Field f, int max = 4000, List<State> way = null)
        {
            if (years == 0 || double.IsNaN(years)) return 0; double rem = years, sg = Math.Sign(years), H = double.MaxValue, no; int n = 0, all = Math.Min(f.n, 30);
            while (rem != 0 && n < max)
            {
                double h = Math.Min(H, Math.Abs(rem)), gal, tol = 1e-12 + 2e-13 * (f.g.ok ? ((s.O - f.g.C) + s.l).magnitude : 1e4), vr = -1; int live = 0; Pull(f, s.O, s.l, s.t, 0, out gal); h = Math.Min(h, 0.8 * gal);
                for (int i = 0; i < all; i++)
                {
                    // how long until a star matters, or how fast its pull changes
                    Vector3d sO, sl; Cosmic(f.stars[i].path, s.t, out sO, out sl); double d = Math.Max(1e-9, ((s.O - sO) + (s.l - sl)).magnitude), R = f.stars[i].reach, gap = d - 3 * R; if (vr < 0) vr = (s.v - Local(f.g, s.P, s.t)).magnitude + 6e-5;
                    if (gap > 0 && gap / vr > h) continue;
                    if (gap > 0) h = Math.Min(h, Math.Max(gap, 0.3 * R) / vr); else { h = Math.Min(h, 0.4 * Math.Min(d / vr, Math.Sqrt(d * d * d / f.stars[i].gm))); tol = Math.Min(tol, Math.Max(3e-13, 1e-9 * d)); } live |= 1 << i;
                }
                Vector3d a = Pull(f, s.O, s.l, s.t, live, out no); int rows; bool end = h >= Math.Abs(rem) * (1 - 1e-12); if (end) h = Math.Abs(rem); n++;
                if (!Leap(ref s, end ? rem : h * sg, f, live, a, tol, out rows)) { H = 0.3 * h; if (H > 1e-9) continue; s.l += s.v * (h * sg) + a * (0.5 * h * h); s.v += a * (h * sg); s.t += h * sg; }      // (closer than anything can be to a star: on, somehow)
                rem = end ? 0 : rem - h * sg; H = rows <= 5 ? 3 * h : rows <= 7 ? 1.5 * h : 0.8 * h; Tidy(ref s); if (way != null && rem != 0) way.Add(s);
            }
            return rem;
        }
        /// <summary>The path for the next 'years': n places evenly in time and, where it bends by a star, as many as it takes.</summary>
        public static List<State> Predict(State s, Field f, double years, int n)
        {
            var r = new List<State>(n + 64) { s }; double t0 = s.t;
            for (int i = 1; i <= n && r.Count < 6 * n; i++) { if (Step(ref s, years * i / n - (s.t - t0), f, 3000, r) != 0) break; r.Add(s); }
            return r;
        }
        /// <summary>Between two places of a path (cubic: place and velocity at both ends).</summary>
        public static State Between(State a, State b, double u)
        {
            double h = b.t - a.t; Vector3d p1 = (b.O - a.O) + (b.l - a.l), m0 = a.v * h, m1 = b.v * h; double u2 = u * u, u3 = u2 * u;
            var s = new State { O = a.O, l = a.l + m0 * (u3 - 2 * u2 + u) + p1 * (-2 * u3 + 3 * u2) + m1 * (u3 - u2), t = a.t + h * u };
            s.v = h != 0 ? (m0 * (3 * u2 - 4 * u + 1) + p1 * (6 * u - 6 * u2) + m1 * (3 * u2 - 2 * u)) / h : a.v; return s;
        }

        public delegate void Mover(double t, out Vector3d O, out Vector3d l);            // where something is (still frame)
        /// <summary>Closest approach of a path to a moving thing: time, distance (pc), relative speed (pc/yr). A path that comes back
        /// again and again: the first time it comes about as near as it ever does, or within 'near' of it.</summary>
        public static bool Closest(List<State> path, Mover what, double near, out double t, out double dist, out double speed, out State at)
        {
            t = dist = speed = 0; at = new State(); if (path == null || path.Count < 2) return false; double best = double.MaxValue; const int SUB = 4; int bi = 0, n = (path.Count - 1) * SUB + 1; const double G = 0.6180339887498949;
            Func<double, double> D = x => { int k = Math.Min(path.Count - 2, (int)x); State s = Between(path[k], path[k + 1], x - k); Vector3d a, b; what(s.t, out a, out b); return ((s.O - a) + (s.l - b)).magnitude; };
            var ds = new double[n]; for (int i = 0; i < n; i++) { double d = ds[i] = D((double)i / SUB); if (d < best) { best = d; bi = i; } }
            for (int i = 1; i < bi; i++) if (ds[i] <= ds[i - 1] && ds[i] <= ds[i + 1] && ds[i] < Math.Max(near, 3 * best)) { bi = i; break; }
            // golden section between the neighbours
            double lo = Math.Max(0, bi - 1) / (double)SUB, hi = Math.Min(n - 1, bi + 1) / (double)SUB;
            double c = hi - G * (hi - lo), e = lo + G * (hi - lo), fc = D(c), fe = D(e);
            for (int k = 0; k < 60 && hi - lo > 1e-9; k++) { if (fc < fe) { hi = e; e = c; fe = fc; c = hi - G * (hi - lo); fc = D(c); } else { lo = c; c = e; fc = fe; e = lo + G * (hi - lo); fe = D(e); } }
            double u = 0.5 * (lo + hi); int j = Math.Min(path.Count - 2, (int)u); at = Between(path[j], path[j + 1], u - j); t = at.t; dist = D(u);
            Vector3d o0, l0, o1, l1; double h = Math.Max(1e-3, 1e-4 * Math.Abs(path[path.Count - 1].t - path[0].t)); what(t - h, out o0, out l0); what(t + h, out o1, out l1);
            speed = (at.v - ((o1 - o0) + (l1 - l0)) / (2 * h)).magnitude; return true;
        }

        /// <summary>The velocity now that arrives at a moving target after 'years'. Shooting: a first guess, corrected by how far off
        /// it comes out; where that leads nowhere the pull is turned up bit by bit from none, where the way is a straight line.
        /// guess: a velocity that is nearly right (for a slightly different time). False: no solution.</summary>
        public static bool Aim(State s, Field f, Mover target, double years, out Vector3d vel, out Vector3d arrive, Vector3d? guess = null, bool quick = false)
        {
            vel = arrive = Vector3d.zero; if (!(years > 0)) return false; Vector3d tO, tl; target(s.t + years, out tO, out tl); Vector3d goal = (tO - s.O) + (tl - s.l), line = goal / years;
            if (guess.HasValue && Shoot(s, f, guess.Value, years, tO, tl, goal, out vel, out arrive)) return true; if (quick && guess.HasValue) return false;
            Vector3d v = line;
            if (f.g.ok)
            {
                // inside a galaxy the pull is linear: the answer is exact (r = r0 cos wt + v0/w sin wt)
                Vector3d r0 = (s.O - f.g.C) - f.g.Move(s.t) + s.l, r1 = (tO - f.g.C) - f.g.Move(s.t + years) + tl; double w = f.g.Omega, sn = Math.Sin(w * years);
                if (r0.magnitude < f.g.R && r1.magnitude < f.g.R && Math.Abs(sn) > 0.02) v = (r1 - r0 * Math.Cos(w * years)) * (w / sn) + f.g.Go(s.t);
            }
            if (Shoot(s, f, v, years, tO, tl, goal, out vel, out arrive)) return true;
            var g = f.Copy(); Vector3d a = line, was = line; double k = 0, kw = 0, dk = 0.2;
            for (int n = 0; n < 60 && k < 1; n++)
            {
                double q = Math.Min(1, k + dk); g.scale = q; Vector3d from = k > kw ? a + (a - was) * ((q - k) / (k - kw)) : a;
                if (Shoot(s, g, from, years, tO, tl, goal, out v, out arrive) || (from != a && Shoot(s, g, a, years, tO, tl, goal, out v, out arrive))) { was = a; kw = k; a = v; k = q; dk *= 1.6; } else { dk *= 0.4; if (dk < 2e-3) return false; }
            }
            vel = a; return k >= 1;
        }
        /// <summary>The same past a star: so that its pull takes the craft round it with 'low' pc as its lowest point, the way its planets go
        /// round (n), as it stands where the star's own system begins (edge, pc). f: what pulls on the way without that star and those that go round with it (there). arrive: its velocity from the star before that pull is felt; beside: where that way would pass the star without its pull.</summary>
        public static bool AimPast(State s, Field f, Star star, Field there, double low, Vector3d n, double edge, double years, out Vector3d vel, out Vector3d arrive, out Vector3d beside, Vector3d? guess = null)
        {
            Vector3d off = Vector3d.zero, arr, v; beside = off; KCTime.Path p = star.path; Mover to = (double t, out Vector3d O, out Vector3d l) => { Cosmic(p, t, out O, out l); l += off; };
            arrive = Vector3d.zero; if (!Aim(s, f, to, years, out vel, out arr, guess)) return false; double t1 = s.t + years; Vector3d sv = p.VelocityAt(t1) + SunVel(t1); arrive = arr - sv; double vi = arrive.magnitude; if (!(vi > 0)) return true;
            // far out it has to fly by at 'b' for that; then what it really comes to with everything that pulls, and the rest put right
            Vector3d side = Vector3d.Cross(arrive, n); if (side.magnitude < 1e-3 * vi) side = Vector3d.Cross(arrive, Math.Abs(arrive.x) < 0.8 * vi ? new Vector3d(1, 0, 0) : new Vector3d(0, 1, 0)); Vector3d want = side.normalized * (low * Math.Sqrt(1 + 2 * star.gm / (low * vi * vi))); off = want; beside = off;
            Field all = f.Copy(); all.Add(star); for (int i = 0; i < there.n; i++) all.Add(there.stars[i]); double before = Math.Min(0.1 * years, 2.5 * edge / vi); double lastMiss = double.MaxValue;
            for (int k = 0; k < 8; k++)
            {
                if (!Aim(s, f, to, years, out v, out arr, vel, true)) return true; State q = s; q.v = v; if (Step(ref q, years - before, all, 20000) != 0) return true; Vector3d O, l, is_; Cosmic(p, q.t, out O, out l); double d = ((q.O - O) + (q.l - l)).magnitude, was;
                for (int i = 0; i < 400 && d > edge; i++) { was = d; if (Step(ref q, Math.Max(0.02 * edge, 0.5 * (d - edge)) / Math.Max(vi, (q.v - p.VelocityAt(q.t) - SunVel(q.t)).magnitude), all, 4000) != 0) break; Cosmic(p, q.t, out O, out l); d = ((q.O - O) + (q.l - l)).magnitude; if (d > was) break; }
                if (!Asymptote((q.O - O) + (q.l - l), q.v - p.VelocityAt(q.t) - SunVel(q.t), star.gm, out is_)) return true; Vector3d miss = is_ - want; if (miss.magnitude < lastMiss) { vel = v; beside = off; lastMiss = miss.magnitude; } if (miss.magnitude < 0.003 * want.magnitude) return true; off -= miss * (k < 2 ? 1 : 0.6);
            }
            return true;
        }
        /// <summary>Where the straight line a craft comes in on far out passes a star (from the star, at right angles to it).</summary>
        static bool Asymptote(Vector3d r, Vector3d v, double gm, out Vector3d b)
        {
            b = Vector3d.zero; double E = 0.5 * v.sqrMagnitude - gm / r.magnitude; if (!(E > 0)) return false; Vector3d L = Vector3d.Cross(r, v), ev = Vector3d.Cross(v, L) / gm - r / r.magnitude; double e = ev.magnitude; if (!(e > 1) || L.magnitude == 0) return false;
            Vector3d x = ev / e, y = Vector3d.Cross(L, x).normalized, S = x / e + y * Math.Sqrt(1 - 1 / (e * e)); b = Vector3d.Cross(S, L) / Math.Sqrt(2 * E); return true;
        }
        // Newton's way from a first guess, never further off than before
        static bool Shoot(State s, Field f, Vector3d v, double years, Vector3d tO, Vector3d tl, Vector3d goal, out Vector3d vel, out Vector3d arrive)
        {
            double scale = Math.Max(1e-12, goal.magnitude), fine = Math.Max(1e-9, 1e-12 * scale), cap = 3 * scale / years; vel = v; Vector3d miss = Miss(s, f, v, years, tO, tl, out arrive); double m = miss.magnitude; if (double.IsNaN(m)) return false;
            for (int it = 0; it < 30 && m > fine; it++)
            {
                double h = Math.Max(1e-13, 1e-6 * v.magnitude); Vector3d q; var J = new double[3, 3];
                for (int k = 0; k < 3; k++) { Vector3d dv = k == 0 ? new Vector3d(h, 0, 0) : k == 1 ? new Vector3d(0, h, 0) : new Vector3d(0, 0, h); Vector3d d = (Miss(s, f, v + dv, years, tO, tl, out q) - miss) / h; J[0, k] = d.x; J[1, k] = d.y; J[2, k] = d.z; }
                Vector3d step; if (!Solve(J, miss, out step)) return false; if (step.magnitude > cap) step *= cap / step.magnitude; bool better = false;
                for (double part = 1; part > 0.05; part *= 0.5) { Vector3d w = v - step * part, x = Miss(s, f, w, years, tO, tl, out q); double e = x.magnitude; if (!(e < m * (1 - 0.1 * part))) continue; v = w; miss = x; m = e; arrive = q; better = true; break; }
                if (!better) break;
            }
            vel = v; return m < 1e-7 * scale;
        }
        static Vector3d Miss(State s, Field f, Vector3d v, double years, Vector3d tO, Vector3d tl, out Vector3d arrive)
        {
            s.v = v; if (Step(ref s, years, f, 20000) != 0) s.l.x = double.NaN; arrive = s.v; return (s.O - tO) + (s.l - tl);
        }
        static bool Solve(double[,] m, Vector3d b, out Vector3d x)
        {
            double d = m[0, 0] * (m[1, 1] * m[2, 2] - m[1, 2] * m[2, 1]) - m[0, 1] * (m[1, 0] * m[2, 2] - m[1, 2] * m[2, 0]) + m[0, 2] * (m[1, 0] * m[2, 1] - m[1, 1] * m[2, 0]); x = Vector3d.zero;
            if (d == 0 || double.IsNaN(d)) return false;
            x.x = (b.x * (m[1, 1] * m[2, 2] - m[1, 2] * m[2, 1]) - m[0, 1] * (b.y * m[2, 2] - m[1, 2] * b.z) + m[0, 2] * (b.y * m[2, 1] - m[1, 1] * b.z)) / d;
            x.y = (m[0, 0] * (b.y * m[2, 2] - m[1, 2] * b.z) - b.x * (m[1, 0] * m[2, 2] - m[1, 2] * m[2, 0]) + m[0, 2] * (m[1, 0] * b.z - b.y * m[2, 0])) / d;
            x.z = (m[0, 0] * (m[1, 1] * b.z - b.y * m[2, 1]) - m[0, 1] * (m[1, 0] * b.z - b.y * m[2, 0]) + b.x * (m[1, 0] * m[2, 1] - m[1, 1] * m[2, 0])) / d; return true;
        }

        // ================================================================ leaving a planet or a star
        /// <summary>The velocity at r (from the body's centre) whose hyperbola ends up flying along vInf (metres, seconds; any axes).</summary>
        public static Vector3d Departure(Vector3d r, Vector3d vInf, double mu)
        {
            double rm = r.magnitude, v = vInf.magnitude; if (v < 1e-9) return r / rm * Math.Sqrt(2 * mu / rm);
            Vector3d u = r / rm, w = vInf / v; double c = Vector3d.Dot(u, w), D = Math.Sqrt(mu / (rm * Math.Max(1e-9, 1 + c)) + 0.25 * v * v);
            return w * (D + 0.5 * v) + u * (D - 0.5 * v);
        }
        /// <summary>Lowest point of an orbit (metres from the centre).</summary>
        public static double Periapsis(Vector3d r, Vector3d v, double mu)
        {
            double h2 = Vector3d.Cross(r, v).sqrMagnitude, E = 0.5 * v.sqrMagnitude - mu / r.magnitude, e = Math.Sqrt(Math.Max(0, 1 + 2 * E * h2 / (mu * mu))); return h2 / (mu * (1 + e));
        }

        // ================================================================ stars along a path
        public class Pass { public KCTime.Path star; public long key; public string name; public double t, dist, absMag, teff; }
        /// <summary>Stars that a path passes within 'near' pc, in order of time (worker: uses its own cells).</summary>
        public static List<Pass> Passes(List<State> path, double near, ProcStars.Lanes lanes)
        {
            var r = new List<Pass>(); if (path == null || path.Count < 2) return r;
            KCTime.Gal home = KCTime.Home; int n = path.Count; double[] X = KCCatalog.X, Y = KCCatalog.Y, Z = KCCatalog.Z;
            // the catalog: the path as the Milky Way's year-0 frame sees it, each star with its own little motion
            var q = new Vector3d[n]; var m = new KCTime.Motion[n]; Vector3d lo = Vector3d.zero, hi = lo; bool any = false;
            for (int i = 0; i < n; i++)
            {
                m[i] = KCTime.At(home, path[i].t); q[i] = KCTime.ToBase(m[i], path[i].P + KCTime.ShiftAt(path[i].t));
                if (i == 0) { lo = hi = q[0]; } lo = new Vector3d(Math.Min(lo.x, q[i].x), Math.Min(lo.y, q[i].y), Math.Min(lo.z, q[i].z)); hi = new Vector3d(Math.Max(hi.x, q[i].x), Math.Max(hi.y, q[i].y), Math.Max(hi.z, q[i].z)); any |= q[i].magnitude < 5e4;
            }
            if (any && home.ok)
            {
                double pad = near, a = 0; for (int i = 0; i < n; i++) a = Math.Max(a, 3 * m[i].A * (Math.Abs(m[i].ck) + Math.Abs(m[i].sk))); pad += a; float[] e = KCTime.CatalogEpi();
                for (int i = 0; i < KCCatalog.StarCount; i++)
                {
                    double x = X[i], y = Y[i], z = Z[i]; if (x < lo.x - pad || x > hi.x + pad || y < lo.y - pad || y > hi.y + pad || z < lo.z - pad || z > hi.z + pad) continue;
                    var p = new Vector3d(x, y, z); double best = near * near, bt = 0; bool hit = false; Vector3d d0 = p + m[0].Own(e[4 * i], e[4 * i + 1], e[4 * i + 2], e[4 * i + 3]) - q[0];
                    for (int k = 1; k < n; k++)
                    {
                        Vector3d d1 = p + m[k].Own(e[4 * i], e[4 * i + 1], e[4 * i + 2], e[4 * i + 3]) - q[k], d = d1 - d0; double L = d.sqrMagnitude, u = L > 0 ? Math.Max(0, Math.Min(1, -Vector3d.Dot(d0, d) / L)) : 0, s = (d0 + d * u).sqrMagnitude;
                        if (s < best) { best = s; bt = path[k - 1].t + (path[k].t - path[k - 1].t) * u; hit = true; } d0 = d1;
                    }
                    if (hit) r.Add(new Pass { star = KCTime.Path.Star(i), key = i, name = null, t = bt, dist = Math.Sqrt(best), absMag = KCCatalog.AbsMag[i], teff = KCCatalog.Teff[i] });
                }
            }
            if (lanes != null) lanes.Along(path, near, r);
            r.Sort((p, s) => p.t.CompareTo(s.t)); return r;
        }
    }
}
