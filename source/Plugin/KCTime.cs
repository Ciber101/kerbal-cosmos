// KerbalCosmos: the universe clock, and how everything moves with it. Universe time = KSP's game time + an offset that only
// the universe controls add to (up to billions of years), so galaxies and stars can be watched moving without pushing KSP's
// own clock past what its physics can hold (~95,000 years, see KCWarpCap).
//
// The motion is one law, the same for what is drawn, what is clicked, where a bound star is and where a craft drifts:
//  * Galaxies go round each other, slowly (KCFlow); the frame they are counted in rests with the Milky Way's centre ("still"). Inside a galaxy gravity grows with the distance from its centre (its mass is spread through the
//    disc), so everything on a circular orbit goes round in the same time: the galaxy turns like a wheel, once in the
//    period of its disc at half its radius (220 km/s for a Milky Way sized galaxy).
//  * Every star has a little motion of its own on top (20 km/s in the Milky Way): in that gravity it is a small ellipse
//    around its average place, twice for every turn of the galaxy, and a slow bobbing through the plane.
//  * The Sun goes round too. KSP keeps it at the origin, so seen from it the Milky Way's stars turn about the Sun (it has
//    no motion of its own) and the galaxies slide the other way (Shift).
//
// Nothing in the star and galaxy tables is ever moved: they hold year 0. What changes is the point of view. For each galaxy
// the camera is turned back to year 0 and the picture turned forward (KCStars, KCGalaxies), and the stars' own motion
// is worked out where it is needed (in the shader for all of them, here for single ones). So it is smooth at any rate, exact,
// and costs nothing. Procedural stars move in 64 streams (magnitude bin x 4), each a rigid field, so the star field can be
// made around the camera at any time.
using System;
using UnityEngine;

namespace KerbalCosmos
{
    public static class KCTime
    {
        public static double Offset;                 // universe seconds ahead of KSP's game time
        public static double Rate;                   // universe seconds added per real second (0 = universe runs with KSP)
        public const double YEAR = 365.25 * 86400.0;
        const double PCM = 3.0856775814913673e16;
        public static double Now { get { return (Planetarium.fetch != null ? Planetarium.GetUniversalTime() : 0) + Offset; } }
        public static double Years { get { return Now / YEAR; } }
        /// <summary>The angle clock of the galaxies: the same as Years (kept apart in saved games).</summary>
        public static double TurnYears { get { return Years; } }

        // ================================================================ a galaxy that turns
        /// <summary>A galaxy's place and turning, by value (a generated galaxy leaves its slot, its stars' law must not).</summary>
        public struct Gal
        {
            public bool ok, home;                    // home: the Milky Way, which turns about the Sun as seen from it
            public Vector3d C, ex, ey, ez;           // centre (year 0, pc from the Sun), axes (ez: the way it turns about)
            public double period, R;                 // years a turn, radius pc
            public KCFlow.Sway sway;                 // how its centre moves (null: it rests)
            /// <summary>Its centre at a time (still frame), how far that is from C, how fast it goes (pc a year).</summary>
            public Vector3d CAt(double y) { return sway != null ? C + sway.At(y) : C; } public Vector3d Move(double y) { return sway != null ? sway.At(y) : Vector3d.zero; } public Vector3d Go(double y) { return sway != null ? sway.Rate(y) : Vector3d.zero; }
            public double Omega { get { return period > 0 ? 2 * Math.PI / period : 0; } }
            /// <summary>Size of the stars' own ellipses (pc): a tenth of the orbital speed, wherever the galaxy.</summary>
            public double A { get { return 0.0212 * R; } }
        }
        /// <summary>A galaxy at a time.</summary>
        public struct Motion
        {
            public Gal g; public double years, co, si, ck, sk, cz, sz, A, Az; public bool still; public Vector3d mv;      // mv: how far its centre has gone
            public Vector3d Turn(Vector3d r) { return still ? r : Rot(r, g.ez, co, si); }                 // year 0 -> now (about the centre; the Milky Way about the Sun)
            public Vector3d Back(Vector3d r) { return still ? r : Rot(r, g.ez, co, -si); }                // now -> year 0
            /// <summary>A star's own motion since year 0, in year-0 axes, from its four numbers (Epi).</summary>
            public Vector3d Own(double ec, double es, double vc, double vs)
            {
                if (still) return Vector3d.zero;
                return g.ex * (A * (ec * ck - es * sk)) - g.ey * (A * (es * ck + ec * sk)) + g.ez * (Az * (vc * cz - vs * sz));
            }
            /// <summary>Its rate of change, pc a year.</summary>
            public Vector3d OwnRate(double ec, double es, double vc, double vs)
            {
                double k = 2 * g.Omega, kz = ZK * g.Omega;
                return g.ex * (-A * k * (ec * sk + es * (1 + ck))) - g.ey * (A * k * (ec * (1 + ck) - es * sk)) + g.ez * (-Az * kz * (vc * sz + vs * (1 + cz)));
            }
        }
        const double ZK = 3.3;                       // bobs through the plane for every turn (the disc is flat: a stiffer pull than towards the centre)
        static Vector3d Rot(Vector3d r, Vector3d ax, double c, double s) { return r * c + Vector3d.Cross(ax, r) * s + ax * (Vector3d.Dot(ax, r) * (1 - c)); }

        // at rates where a star would run round its little ellipse several times a second, the ellipses shrink (a blur of
        // flickering points otherwise); they are back as soon as the clock slows down
        static double damp = 1; static readonly System.Threading.Thread mainT = System.Threading.Thread.CurrentThread;
        public static Motion At(Gal g, double years)
        {
            var m = new Motion { g = g, years = years, co = 1 };
            double w = g.ok ? g.Omega * years : 0;
            if (w == 0) { m.still = true; return m; } if (g.sway != null) m.mv = g.sway.At(years);
            m.co = Math.Cos(w); m.si = Math.Sin(w); double h = w;                       // (cos x - 1 without losing the small ones)
            m.sk = Math.Sin(2 * w); m.ck = -2 * Math.Sin(h) * Math.Sin(h);
            m.sz = Math.Sin(ZK * w); double q = Math.Sin(0.5 * ZK * w); m.cz = -2 * q * q;
            double f = damp; m.A = g.A * f; m.Az = 0.35 * g.A * f; return m;
        }

        /// <summary>The four numbers of a star's own motion (amplitude x cos / sin of its phases), from its id. The shader has the same.</summary>
        public static void Epi(uint id, out double ec, out double es, out double vc, out double vs)
        {
            uint h1 = Mix(id * 2654435769u + 0x9E3779B9u), h2 = Mix(h1 + 0x85EBCA6Bu), h3 = Mix(h2 + 0xC2B2AE35u), h4 = Mix(h3 + 0x27D4EB2Fu);
            double a = 0.35 + 1.3 * U(h1), p = 6.283185307179586 * U(h2), b = 0.35 + 1.3 * U(h3), q = 6.283185307179586 * U(h4);
            ec = a * Math.Cos(p); es = a * Math.Sin(p); vc = b * Math.Cos(q); vs = b * Math.Sin(q);
        }
        static uint Mix(uint h) { unchecked { h ^= h >> 16; h *= 0x7feb352du; h ^= h >> 15; h *= 0x846ca68bu; h ^= h >> 16; return h; } }
        static double U(uint h) { return (h >> 8) * (1.0 / 16777216.0); }
        public const uint STREAM_ID = 0x51ED0000u; public const int STREAMS = 64;
        /// <summary>Displacement of a stream of procedural stars since year 0 (year-0 axes, pc).</summary>
        public static Vector3d Stream(Motion m, int stream)
        {
            if (m.still) return Vector3d.zero;
            double a, b, c, d; Epi(STREAM_ID + (uint)stream, out a, out b, out c, out d); return m.Own(a, b, c, d);
        }

        // ================================================================ the galaxies
        /// <summary>Rotation period (years) of a galaxy: its disk at half its radius.</summary>
        public static double GalaxyPeriod(int i) { return PeriodOf(KCCatalog.DRadius[i]); }
        public static double PeriodOf(double radius)
        {
            double R = Math.Max(100, radius), v = 220e3 * Math.Pow(R / 15000, 0.25);                                     // m/s
            return 2 * Math.PI * (0.5 * R * PCM) / v / YEAR;
        }
        /// <summary>A galaxy of the catalog or a slot (not ok: not a galaxy).</summary>
        public static Gal GalOf(int i)
        {
            var g = new Gal { ex = new Vector3d(1, 0, 0), ey = new Vector3d(0, 1, 0), ez = new Vector3d(0, 0, 1) };
            if (i < 0 || KCCatalog.DU == null || i >= KCCatalog.DsoCount || KCCatalog.DKind[i] > 1 || !(KCCatalog.DRadius[i] > 0)) return g;
            Vector3 u = KCCatalog.DU[i], v = KCCatalog.DV[i]; Vector3d x = new Vector3d(u.x, u.y, u.z), y = new Vector3d(v.x, v.y, v.z);
            if (x.sqrMagnitude < 1e-12) x = new Vector3d(1, 0, 0); x = x.normalized; y = y - x * Vector3d.Dot(x, y);
            if (y.sqrMagnitude < 1e-12) y = Vector3d.Cross(Math.Abs(x.z) < 0.9 ? new Vector3d(0, 0, 1) : new Vector3d(0, 1, 0), x); y = y.normalized;
            g.ex = x; g.ey = y; g.ez = Vector3d.Cross(x, y).normalized; g.C = KCCatalog.DsoBase(i); g.R = KCCatalog.DRadius[i];
            g.period = PeriodOf(g.R); g.ok = true; g.home = i == KCCatalog.MilkyWay; g.sway = KCFlow.Of(i); return g;
        }
        static Gal homeG; static bool homeTried;
        /// <summary>The Milky Way.</summary>
        public static Gal Home { get { if (!homeG.ok && (!homeTried || KCCatalog.MilkyWay >= 0)) { homeTried = true; homeG = GalOf(KCCatalog.MilkyWay); homeG.home = true; } return homeG; } }

        // this frame's state (main thread); jobs get their own copy
        static double mYears = double.NaN; static Motion mHome; static Vector3d mShift;
        static void Refresh() { double y = Years; if (y == mYears) return; mYears = y; mHome = At(Home, y); mShift = ShiftAt(y); if (!homeG.ok) mYears = double.NaN; }
        public static Motion HomeNow { get { Refresh(); return mHome; } }
        /// <summary>Where the still frame of the galaxies lies as seen from the Sun now (pc): the Sun has gone round by minus this.</summary>
        public static Vector3d Shift { get { Refresh(); return mShift; } }
        public static Vector3d ShiftAt(double years)
        {
            Gal g = Home; if (!g.ok) return Vector3d.zero; double w = g.Omega * years; if (w == 0) return Vector3d.zero;
            double s = Math.Sin(w), q = Math.Sin(0.5 * w), v = 2 * q * q;                      // R C - C, without the difference of two large vectors
            return Vector3d.Cross(g.ez, g.C) * s - (g.C - g.ez * Vector3d.Dot(g.ez, g.C)) * v;
        }

        // ---- frames. p0: place at year 0 as seen from the Sun of year 0 (what the tables hold), p: seen from the Sun now.
        /// <summary>A point carried round by a galaxy (or, not ok, standing still among the galaxies): year 0 -> now, from the Sun.</summary>
        public static Vector3d ToNow(Motion m, Vector3d p0)
        {
            if (!m.g.ok) return p0 + ShiftAt(m.years);
            if (m.still) return p0;
            return m.g.home ? m.Turn(p0) : ShiftAt(m.years) + m.mv + m.g.C + m.Turn(p0 - m.g.C);
        }
        public static Vector3d ToBase(Motion m, Vector3d p)
        {
            if (!m.g.ok) return p - ShiftAt(m.years);
            if (m.still) return p;
            return m.g.home ? m.Back(p) : m.g.C + m.Back(p - ShiftAt(m.years) - m.mv - m.g.C);
        }
        /// <summary>The same with grid origin + local parts, exact when nothing has turned. The result's origin is on the same grid.</summary>
        public static void ToBase(Motion m, Vector3d O, Vector3d local, out Vector3d O0, out Vector3d local0)
        {
            O0 = O; local0 = local; if (m.years == 0 || (m.g.ok && m.still)) return;
            if (m.g.ok && m.g.home) { Split(m.Back(O + local), out O0, out local0); return; }
            Vector3d sh = ShiftAt(m.years);
            if (!m.g.ok) { local0 = local - sh; Vector3d g0 = Grid(local0); O0 = O + g0; local0 -= g0; return; }
            Vector3d r = m.Back((O - m.g.C) - sh - m.mv + local); O0 = Grid(m.g.C + r); local0 = (m.g.C - O0) + r;
        }
        /// <summary>The other way: a year-0 place (grid origin + local) -> now, from the Sun, again as grid origin + local.</summary>
        public static void ToNow(Motion m, Vector3d O0, Vector3d l0, out Vector3d O, out Vector3d l)
        {
            O = O0; l = l0; if (m.years == 0 || (m.g.ok && m.still)) { Tidy(ref O, ref l); return; }
            if (m.g.ok && m.g.home) { Split(m.Turn(O0 + l0), out O, out l); return; }
            Vector3d sh = ShiftAt(m.years);
            if (!m.g.ok) { l = l0 + sh; Tidy(ref O, ref l); return; }
            Vector3d r = m.Turn((O0 - m.g.C) + l0) + (sh + m.mv); O = Grid(m.g.C + r); l = (m.g.C - O) + r;
        }
        const double GRID = 1024.0;
        public static Vector3d Grid(Vector3d p) { return new Vector3d(Math.Round(p.x / GRID) * GRID, Math.Round(p.y / GRID) * GRID, Math.Round(p.z / GRID) * GRID); }
        static void Split(Vector3d p, out Vector3d O, out Vector3d l) { O = Grid(p); l = p - O; }
        static void Tidy(ref Vector3d O, ref Vector3d l) { if (Math.Abs(l.x) <= GRID && Math.Abs(l.y) <= GRID && Math.Abs(l.z) <= GRID) return; Vector3d g = Grid(l); O += g; l -= g; }

        // ================================================================ how one star moves
        /// <summary>The law of one star: a catalog star, a component of a multiple star, a procedural star (its stream), or just
        /// a place that its galaxy carries round. Holds everything it needs: lists and slots may change behind it.</summary>
        public struct Path
        {
            public bool ok; public int star, comp, stream;                                   // -1: not that kind
            public Gal g; public Vector3d O, l;                                              // year-0 place without its own motion
            public static Path Star(int i) { return new Path { ok = true, star = i, comp = -1, stream = -1, g = Home }; }
            public static Path Comp(int node) { return new Path { ok = true, star = -1, comp = node, stream = -1, g = Home }; }
            public static Path Proc(Gal g, int stream, Vector3d O, Vector3d l) { return new Path { ok = true, star = -1, comp = -1, stream = stream, g = g, O = O, l = l }; }
            /// <summary>From where it is at a given time (pc from the Sun then).</summary>
            public static Path From(Vector3d O, Vector3d l, double years, Gal g, int stream)
            {
                Motion m = KCTime.At(g, years); var p = Proc(g, stream, O, l); Vector3d a, b; ToBase(m, O, l, out a, out b);
                if (stream >= 0) b -= Stream(m, stream); Tidy(ref a, ref b); p.O = a; p.l = b; return p;
            }
            /// <summary>Its place at a time, to the last digit (At: now, the stars of a close pair as they are drawn, see KCMulti.Pos).</summary>
            public void Exact(double years, out Vector3d O1, out Vector3d l1) { if (comp >= 0) KCMulti.At(comp, years, out O1, out l1); else At(years, out O1, out l1); }
            /// <summary>Its place at a time, pc from the Sun then: grid origin + local.</summary>
            public void At(double years, out Vector3d O1, out Vector3d l1)
            {
                if (comp >= 0) { if (years != Years || System.Threading.Thread.CurrentThread != mainT) { KCMulti.At(comp, years, out O1, out l1); return; } double x, y, z; KCMulti.Pos(comp, out x, out y, out z); Split(new Vector3d(x, y, z), out O1, out l1); return; }
                Motion m = g.home && years == Years ? HomeNow : KCTime.At(g, years);
                if (star >= 0) { Split(StarAt(m, star), out O1, out l1); return; }
                ToNow(m, O, stream >= 0 ? l + Stream(m, stream) : l, out O1, out l1);
            }
            public Vector3d Now { get { Vector3d a, b; At(Years, out a, out b); return a + b; } }
            /// <summary>How fast it moves as seen from the Sun, pc a year.</summary>
            public Vector3d Velocity { get { return VelocityAt(Years); } }
            public Vector3d VelocityAt(double y)
            {
                {
                    double h = 50; int c = comp >= 0 ? KCMulti.System(comp) : star; Vector3d a, b, d, e;
                    if (c >= 0) { Motion m0 = KCTime.At(Home, y - h), m1 = KCTime.At(Home, y + h); return (StarAt(m1, c) - StarAt(m0, c)) / (2 * h) + (comp >= 0 ? KCMulti.OrbitVel(comp, y) : Vector3d.zero); }
                    At(y - h, out a, out b); At(y + h, out d, out e); return ((d - a) + (e - b)) / (2 * h);
                }
            }
            public void Save(ConfigNode n)
            {
                var C = System.Globalization.CultureInfo.InvariantCulture; Func<Vector3d, string> V = v => v.x.ToString("R", C) + "," + v.y.ToString("R", C) + "," + v.z.ToString("R", C);
                n.AddValue("star", star); n.AddValue("comp", comp); n.AddValue("stream", stream);
                if (star >= 0 || comp >= 0) return;
                n.AddValue("O", V(O)); n.AddValue("l", V(l)); if (!g.ok) return;
                n.AddValue("home", g.home); n.AddValue("C", V(g.C)); n.AddValue("ex", V(g.ex)); n.AddValue("ey", V(g.ey)); n.AddValue("ez", V(g.ez));
                n.AddValue("R", g.R.ToString("R", C)); n.AddValue("period", g.period.ToString("R", C));
            }
            public static Path Load(ConfigNode n)
            {
                var p = new Path { star = -1, comp = -1, stream = -1 }; if (n == null) return p;
                var C = System.Globalization.CultureInfo.InvariantCulture; bool good = true;
                Func<string, double> D = k => { double x; if (!double.TryParse(n.GetValue(k), System.Globalization.NumberStyles.Float, C, out x)) { good = false; return 0; } return x; };
                Func<string, Vector3d> V = k => { string t = n.GetValue(k); string[] a = t != null ? t.Split(',') : new string[0]; double x = 0, y = 0, z = 0;
                    if (a.Length != 3 || !double.TryParse(a[0], System.Globalization.NumberStyles.Float, C, out x) || !double.TryParse(a[1], System.Globalization.NumberStyles.Float, C, out y) || !double.TryParse(a[2], System.Globalization.NumberStyles.Float, C, out z)) good = false; return new Vector3d(x, y, z); };
                p.star = (int)D("star"); p.comp = (int)D("comp"); p.stream = (int)D("stream"); if (!good) return new Path { star = -1, comp = -1, stream = -1 };
                if (p.star >= KCCatalog.StarCount || p.comp >= KCMulti.Count) return new Path { star = -1, comp = -1, stream = -1 };
                if (p.star >= 0 || p.comp >= 0) { p.g = Home; p.ok = true; return p; }
                p.O = V("O"); p.l = V("l");
                if (n.HasValue("C"))
                {
                    p.g.C = V("C"); p.g.ex = V("ex"); p.g.ey = V("ey"); p.g.ez = V("ez"); p.g.R = D("R"); p.g.period = D("period"); p.g.ok = true;
                    bool h; p.g.home = bool.TryParse(n.GetValue("home"), out h) && h; if (p.g.home) p.g = Home; else p.g.sway = KCFlow.At(p.g.C);
                }
                p.ok = good; return p;
            }
        }

        // ================================================================ catalog stars
        static float[] epi;                          // four numbers a star
        public static float[] CatalogEpi()
        {
            int n = KCCatalog.StarCount; if (epi != null && epi.Length == 4 * n) return epi;
            var e = new float[4 * n];
            for (int i = 0; i < n; i++)
            {
                if (i == KCCatalog.SolIndex) continue;                                          // the Sun: none, by definition
                double a, b, c, d; Epi((uint)i, out a, out b, out c, out d); e[4 * i] = (float)a; e[4 * i + 1] = (float)b; e[4 * i + 2] = (float)c; e[4 * i + 3] = (float)d;
            }
            epi = e; return e;
        }
        /// <summary>A catalog star now (pc from the Sun).</summary>
        public static Vector3d StarNow(int i) { return StarAt(HomeNow, i); }
        public static Vector3d StarAt(Motion m, int i)
        {
            var p = new Vector3d(KCCatalog.X[i], KCCatalog.Y[i], KCCatalog.Z[i]); if (m.still) return p;
            float[] e = CatalogEpi(); return m.Turn(p + m.Own(e[4 * i], e[4 * i + 1], e[4 * i + 2], e[4 * i + 3]));
        }
        /// <summary>Its velocity as seen from the Sun, pc a year.</summary>
        public static Vector3d StarVel(int i)
        {
            Motion m = HomeNow; if (!m.g.ok || i == KCCatalog.SolIndex) return Vector3d.zero; float[] e = CatalogEpi(); int q = 4 * i;
            if (m.still) m = At(m.g, 1e-6);
            var p = new Vector3d(KCCatalog.X[i], KCCatalog.Y[i], KCCatalog.Z[i]) + m.Own(e[q], e[q + 1], e[q + 2], e[q + 3]);
            return m.Turn(Vector3d.Cross(m.g.ez, p) * m.g.Omega + m.OwnRate(e[q], e[q + 1], e[q + 2], e[q + 3]));
        }

        // ================================================================ objects of the deep-sky table
        /// <summary>A galaxy, or a nebula or cluster (turns with the Milky Way) now, pc from the Sun.</summary>
        public static Vector3d DsoNow(int i)
        {
            Vector3d p = KCCatalog.DsoStill(i); return KCCatalog.DKind[i] <= 1 ? p + Shift : HomeNow.Turn(p);
        }
        /// <summary>A galaxy's axes now (its table holds year 0).</summary>
        public static void Axes(int i, out Vector3d U, out Vector3d V)
        {
            Vector3 u = KCCatalog.DU[i], v = KCCatalog.DV[i]; U = new Vector3d(u.x, u.y, u.z); V = new Vector3d(v.x, v.y, v.z);
            double y = Years; if (y == 0 || !(KCCatalog.DRadius[i] > 0)) return;
            if (KCCatalog.DKind[i] > 1) { Motion m = HomeNow; U = m.Turn(U); V = m.Turn(V); return; }
            double w = 2 * Math.PI * y / GalaxyPeriod(i), c = Math.Cos(w), s = Math.Sin(w); Vector3d a = U * c + V * s; V = V * c - U * s; U = a;
        }

        // ================================================================ whose stars surround a place
        /// <summary>The galaxy whose disc carries a place (still frame) now or at a time: the Milky Way, a catalog galaxy or a slot. Not ok: between them.</summary>
        public static Gal HostAt(Vector3d p, out int index) { return HostAt(p, KCFlow.Now, out index); }
        public static Gal HostAt(Vector3d p, double years, out int index)
        {
            index = -1; double best = 1.5; if (KCCatalog.DX == null) return new Gal(); if (Math.Abs(years - KCFlow.Now) > 100) { double part; Gal c = KCFlow.Company(p, years, out part); if (!c.ok || (p - c.CAt(years)).magnitude >= 1.5 * c.R) return new Gal(); for (int i = 0; i < KCCatalog.DsoCount; i++) if (KCCatalog.DKind[i] <= 1 && KCCatalog.DsoBase(i) == c.C) { index = i; break; } return c; }
            for (int i = 0; i < KCCatalog.DsoCount; i++)
            {
                if (KCCatalog.DKind[i] > 1 || !(KCCatalog.DRadius[i] > 0)) continue;
                double dx = p.x - KCCatalog.DX[i], dy = p.y - KCCatalog.DY[i], dz = p.z - KCCatalog.DZ[i], R = KCCatalog.DRadius[i], q = 1.5 * R;
                if (dx > q || dx < -q || dy > q || dy < -q || dz > q || dz < -q) continue;
                double f = Math.Sqrt(dx * dx + dy * dy + dz * dz) / R; if (f < best) { best = f; index = i; }
            }
            return index >= 0 ? GalOf(index) : new Gal();
        }
        /// <summary>A place saved at universe year yThen (pc from the Sun then), where it is now: carried round by its galaxy, or
        /// standing still between the galaxies.</summary>
        public static Vector3d Carry(Vector3d p, double yThen) { return Carry(p, yThen, new Gal(), false); }
        public static void Carry(Vector3d O, Vector3d l, double yThen, out Vector3d O1, out Vector3d l1)
        {
            O1 = O; l1 = l; if (double.IsNaN(yThen)) yThen = 0; if (Years == yThen) return;
            int k; Gal g = HostAt(O + l - ShiftAt(yThen), yThen, out k); ToBase(At(g, yThen), O, l, out O1, out l1); Vector3d a = O1, b = l1; ToNow(At(g, Years), a, b, out O1, out l1);
        }
        public static Vector3d Carry(Vector3d p, double yThen, Gal g, bool known)
        {
            if (double.IsNaN(yThen)) yThen = 0; double now = Years; if (now == yThen) return p;
            if (!known) { int k; g = HostAt(p - ShiftAt(yThen), yThen, out k); }
            return ToNow(At(g, now), ToBase(At(g, yThen), p));
        }

        // ================================================================ the clock
        static float dtS; static double lastYears = double.NaN;
        /// <summary>Real seconds this frame, evened out (measured frame times wobble by 20 %, which would show as uneven motion).</summary>
        public static float Dt { get { return dtS; } }
        static double speed;
        /// <summary>Universe seconds a real second as it runs just now: Rate, but it takes up speed smoothly and slows down ahead of things.</summary>
        public static double Speed { get { return speed; } }
        public static void Tick()
        {
            float dt = Mathf.Min(Time.unscaledDeltaTime, 0.1f); dtS = dtS <= 0 ? dt : dtS + (dt - dtS) * (1f - Mathf.Exp(-dt / 0.3f));
            if (Rate == 0) speed = 0; else { double want_ = KCMap.Slow(Rate); speed = want_ <= speed ? want_ : Math.Min(want_, Math.Max(speed, 86400) * Math.Exp(8 * dtS)); if (Rate == 0) speed = 0; if (!FlightDriver.Pause) Offset = Math.Max(-Now + Offset, Offset + speed * dtS); }
            Gal g = Home; double turn = g.ok ? 2 * g.Omega * speed * dtS / YEAR : 0, want = 1 / (1 + turn * turn * 1.5);     // radians of a star's ellipse a frame
            damp = Math.Abs(damp - want) < 1e-3 ? want : damp + (want - damp) * (1 - Math.Exp(-dtS / 0.4)); if (damp != want) mYears = double.NaN;
            try { KCSafety.Crumb = "KCTime.Tick"; KCFlow.Tick(Years); KCWarp.Tick(dtS); KCProxies.Follow(); Moved(); KCSafety.Crumb = "-"; } catch (Exception e) { Debug.LogError("[KerbalCosmos.Time] " + e); Rate = 0; }
        }
        // what rides along: the bound system with its star; the free camera with the star it is at, the disc it is in, or, out
        // between the galaxies, with them
        const double AT_STAR = 0.05;                 // pc: at a star
        static Path held; static bool holding;
        static void Moved()
        {
            double y = Years, was = lastYears; lastYears = y;
            if (y != was) KCMulti.Invalidate();
            if (!KCCam.Active || !KCCam.InDeepFrame) { if (holding) { holding = false; KCCam.ReleaseStar(); } return; }
            Vector3d l, O = KCCam.OriginPc; if (!KCCam.TryGetLocalPc(out l)) return;
            if ((O + l).sqrMagnitude < 0.1 * 0.1) { if (holding) { holding = false; KCCam.ReleaseStar(); } return; }   // at the Sun, which stands still here
            // at a star: the camera counts from it, so that nothing of the great distances shakes what is seen there
            Vector3d a, b; Path p; double d;
            if (holding)
            {
                held.At(double.IsNaN(was) ? y : was, out a, out b);
                if (((O - a) + (l - b)).magnitude > 1.6 * AT_STAR) { holding = false; KCCam.ReleaseStar(); }
            }
            if (!holding && KCStars.NearestStar(out p, out d) && d < AT_STAR) { holding = true; held = p; if (!double.IsNaN(was)) { held.At(was, out a, out b); KCCam.HoldStar(a, b); } }
            if (holding) { held.At(y, out a, out b); KCCam.HoldStar(a, b); return; }
            if (y == was || double.IsNaN(was)) return;
            Vector3d m = RideAlong(O + l, was, y);
            if (m.sqrMagnitude > 0 && !double.IsNaN(m.x)) KCCam.Carry(KCCam.RelDirFromEq(m) * PCM);
        }
        /// <summary>Universe years that pass in a real second at the present warp.</summary>
        public static double YearsPerSecond { get { return (speed + (TimeWarp.fetch != null && Planetarium.fetch != null ? TimeWarp.CurrentRate : 0)) / YEAR; } }
        /// <summary>How far the view (O + cam) will be carried between two times by what it rides on.</summary>
        public static Vector3d Drift(Vector3d O, Vector3d cam, double y0, double y1)
        {
            if (y0 == y1) return Vector3d.zero; Path p;
            if (KCMap.Eye) return KCMap.Drift(y0, y1);
            if (KCCam.RidesProxy || KCCam.ProxyView) { if (KCProxies.CruiseOn) return KCProxies.CruiseDrift(y0, y1); p = KCProxies.BoundPath; } else if (KCCam.InDeepFrame && holding) p = held;
            else return KCCam.InDeepFrame && (O + cam).sqrMagnitude > 0.01 ? RideAlong(O + cam, y0, y1) : Vector3d.zero;
            if (!p.ok) return Vector3d.zero; Vector3d a, b, c, d; p.At(y0, out a, out b); p.At(y1, out c, out d); return (c - a) + (d - b);
        }
        /// <summary>How far a free camera at p (pc from the Sun) moves with its surroundings between two times: with the stars
        /// inside a galaxy's disc, with the galaxies outside, smoothly between.</summary>
        public static Vector3d RideAlong(Vector3d p, double y0, double y1)
        {
            Vector3d s0 = ShiftAt(y0), s1 = ShiftAt(y1), still = s1 - s0, c = p - s0; double part; Gal g = KCFlow.Company(c, y0, out part);
            if (!g.ok) return still; Vector3d at = g.CAt(y0); if (g.sway != null) still += (g.Move(y1) - g.Move(y0)) * part;      // (and along with a galaxy that goes its way)
            double f = (c - at).magnitude / g.R, w = f <= 1.0 ? 1 : f >= 1.5 ? 0 : (1.5 - f) / 0.5; w = w * w * (3 - 2 * w);
            if (w <= 0) return still;
            double a = g.Omega * (y1 - y0) * w, q = Math.Sin(0.5 * a); Vector3d r = c - at;
            if (g.home && w >= 1) r = p;                                                     // about the Sun: the same turn, and exact close to it
            Vector3d turn = Vector3d.Cross(g.ez, r) * Math.Sin(a) - (r - g.ez * Vector3d.Dot(g.ez, r)) * (2 * q * q);
            return g.home && w >= 1 ? turn : still + turn;
        }

        public static string Format(double s)
        {
            double y = Math.Abs(s) / YEAR; string t;
            if (y < 1) t = (Math.Abs(s) / 86400).ToString("0.#") + " days";
            else if (y < 1e6) t = y.ToString("#,0") + " years";
            else if (y < 1e9) t = (y / 1e6).ToString("#,0.##") + " million years";
            else t = (y / 1e9).ToString("#,0.###") + " billion years";
            return (s < 0 ? "-" : "") + t;
        }
    }

    /// <summary>The universe clock: with the free camera (F7), in the galaxy map and between the stars. Bottom left.</summary>
    [KSPAddon(KSPAddon.Startup.Flight, false)]
    public class KCTimeUI : MonoBehaviour
    {
        static readonly double[] Rates = { 0, 1, 10, 1e2, 1e3, 1e4, 1e5, 1e6, 1e7, 1e8, 1e9 };                // years a second
        static readonly string[] Labels = { "Stop", "1", "10", "100", "1k", "10k", "100k", "1M", "10M", "100M", "1B" }; const float BW = 32; readonly KCGui.Panel place = new KCGui.Panel("clock");
        bool uiHidden; GUIStyle box, line, btn;
        void Awake() { GameEvents.onHideUI.Add(H); GameEvents.onShowUI.Add(S); }
        void OnDestroy() { GameEvents.onHideUI.Remove(H); GameEvents.onShowUI.Remove(S); KCTime.Rate = 0; InputLockManager.RemoveControlLock("KCClock"); }
        void H() { uiHidden = true; } void S() { uiHidden = false; }
        // (in the craft's own view also when it is on its way out to the stars: the clock takes it there)
        static bool goes; static float nextGoes;
        static bool Goes() { if (Time.unscaledTime > nextGoes) { nextGoes = Time.unscaledTime + 0.5f; goes = FlightGlobals.ready && KCProxies.CanLeave(FlightGlobals.ActiveVessel); } return goes; }
        static bool Shown { get { return KCProxies.CruiseOn || KCMap.Deep || Goes() || (KCCam.Active && !MapView.MapIsEnabled); } }
        bool held; float told;
        void Update()
        {
            if (!Shown && KCTime.Rate != 0) KCTime.Rate = 0;
            if (KCTime.Rate != 0 && !KCProxies.CruiseOn && !KCCam.Active && FlightGlobals.ready) KCProxies.LeaveNow(FlightGlobals.ActiveVessel);
            // one clock at a time: while the universe clock runs KSP's own time warp is off
            bool runs = KCTime.Rate != 0 && HighLogic.LoadedSceneIsFlight; if (runs && TimeWarp.fetch != null && TimeWarp.CurrentRateIndex > 0) { TimeWarp.SetRate(0, true, false); if (Time.unscaledTime > told) { told = Time.unscaledTime + 5; ScreenMessages.PostScreenMessage("The universe clock is running: press its Stop first to use KSP's time warp", 4f); } }
            // with Shift these keys are the universe clock's: KSP's own time warp listens to them too and does not look at Shift
            bool ours = Shown && !KCCam.TypingLock && (Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift)); if ((ours || runs) != held) { held = ours || runs; if (held) InputLockManager.SetControlLock(ControlTypes.TIMEWARP, "KCClock"); else InputLockManager.RemoveControlLock("KCClock"); }
            if (ours)
            {
                int d = (Input.GetKeyDown(KeyCode.Period) ? 1 : 0) - (Input.GetKeyDown(KeyCode.Comma) ? 1 : 0);
                if (d != 0) { int k = 0; for (int i = 0; i < Rates.Length; i++) if (KCTime.Rate >= Rates[i] * KCTime.YEAR * 0.999) k = i; KCTime.Rate = Rates[Mathf.Clamp(k + d, 0, Rates.Length - 1)] * KCTime.YEAR; }
            }
            KCTime.Tick();
        }
        void OnGUI()
        {
            if (uiHidden || !Shown || KCGui.Loading) return;
            if (box == null)
            {
                var bg = new Texture2D(1, 1); bg.SetPixel(0, 0, new Color(0.02f, 0.04f, 0.08f, 0.75f)); bg.Apply(); box = new GUIStyle(GUI.skin.box); box.normal.background = bg;
                line = new GUIStyle(GUI.skin.label) { fontSize = 12, wordWrap = false, clipping = TextClipping.Clip }; line.normal.textColor = new Color(0.85f, 0.93f, 1f); btn = new GUIStyle(GUI.skin.button) { fontSize = 10, padding = new RectOffset(1, 1, 2, 2) };
            }
            KCGui.Begin(); bool cr = KCProxies.CruiseOn, map = MapView.MapIsEnabled; string way = cr ? KCMap.RoundText : ""; bool two = way.Length > 0; float w = 9 + Rates.Length * (BW + 2), h = 64 + (cr ? 18 : 0) + (two ? 18 : 0) + (KCTime.Offset != 0 ? 20 : 0); Rect r = place.At(new Rect(KCCam.Active && !map ? 10 : 78, KCGui.H - h - 8 - (KCCam.Active && !map ? 0 : 135), w, h)); KCGui.AddK(r); GUI.Box(r, GUIContent.none, box); float y = r.y + 5;
            if (cr) { GUI.Label(new Rect(r.x + 8, y, r.width - 12, 20), KCProxies.CruiseInfo, line); y += 18; if (two) { GUI.Label(new Rect(r.x + 8, y, r.width - 12, 20), way, line); y += 18; } }
            if (Event.current.type == EventType.Repaint && Time.unscaledTime > nextTxt) { nextTxt = Time.unscaledTime + 0.1f; txt = KCTime.Rate == 0 ? "Universe clock, years a second" : "Universe clock: " + Rate_(KCTime.Speed); ahead = KCTime.Format(KCTime.Offset) + " ahead of today"; }
            GUI.Label(new Rect(r.x + 8, y, r.width - 12, 20), txt, line); if (KCTime.Offset != 0) { y += 20; GUI.Label(new Rect(r.x + 8, y, r.width - 112, 20), ahead, line); }
            // (the clock stays where it was stopped; back to KSP's own year only when asked twice: everything goes back with it, a craft out here along its own way)
            if (KCTime.Offset != 0 && GUI.Button(new Rect(r.xMax - 100, y, 94, 19), Time.unscaledTime < sure ? "Sure? Go back" : "Back to today", btn)) { if (Time.unscaledTime < sure) { KCTime.Rate = 0; KCTime.Offset = 0; sure = 0; } else sure = Time.unscaledTime + 3; } y += 22;
            float x = r.x + 5;
            for (int i = 0; i < Rates.Length; i++)
            {
                double q = Rates[i] * KCTime.YEAR; bool now = Math.Abs(KCTime.Rate - q) <= 1e-6 * q;
                if (GUI.Toggle(new Rect(x, y, BW, 24), now, tips[i], btn) && !now) KCTime.Rate = q; x += BW + 2;
            }
            place.Drag(r);
        }
        float nextTxt, sure; string txt = "", ahead = "";
        static readonly GUIContent[] tips = Array.ConvertAll(Labels, s => new GUIContent(s));
        static string Rate_(double s) { double y = s / KCTime.YEAR; return s < 86400 ? (s / 3600).ToString("0") + " hours/s" : y < 1 ? (s / 86400).ToString("0") + " days/s" : y < 1e6 ? y.ToString("#,0") + " years/s" : y < 1e9 ? (y / 1e6).ToString("#,0.#") + " million years/s" : "a billion years/s"; }
    }
}
