// KerbalCosmos: the shapes of the ground between ten kilometres and a few steps: rolling land and hills, valleys with their side
// valleys, table mountains, dunes, grooved ice, wrinkled lava plains, craters down to a hundred metres. Only the real ground
// has them (KCGroundMod); maps and discs show what terrain_core.kcs makes, which is all one can see from up there.
// Worlds of saves from before this (gen 1) keep the ground they had: see KCGroundMod.Detail.
using System;

namespace KerbalCosmos
{
    public static partial class KCTerrain
    {
        /// <summary>What a world's ground is made with: its size and the scale of its heights.</summary>
        public sealed class Ground { public double R, relief, datum, lam, cell; public bool water, air, raw; }        // raw: heights as they come, below 0 too
        /// <summary>Metres above altitude 0 in a direction (this thread's numbers, SetParams), and the height in relief units.</summary>
        public static double Metres(double x, double y, double z, Ground g, out double h) { return S.Real(x, y, z, g, out h); }
        /// <summary>The point Metres or PackIce has just been asked for lies on sea ice.</summary>
        public static bool OnIce { get { return S.fIce; } }
        /// <summary>Frozen seas: the ice the map shows (white, SurfaceKC) stands a step out of the water. m: the sea floor there.</summary>
        public static double PackIce(double x, double y, double z, double m, double R) { return S.Ice(x, y, z, m, R); }
        /// <summary>Colour and material of the real ground where Metres has just been asked for: the map's colours, a little greener or
        /// paler along valleys, bare rock where it is steep.</summary>
        public static void Colour(double x, double y, double z, double h, float oct, out float r, out float g, out float b, out float a)
        {
            State s = S; s.SurfaceKC(x, y, z, h, oct); double v = s.fValley, k = s.sW > 0.5 ? 0 : 1;
            if (s.look > 1.5 && s.look < 2.5) { s.sR *= 1 - 0.16 * v * k; s.sG *= 1 - 0.05 * v * k; s.sB *= 1 - 0.14 * v * k; } else { double q = 1 + (0.10 * v - 0.09 * s.fSteep) * k; s.sR *= q; s.sG *= q; s.sB *= q; }
            a = (float)Math.Max(0, Math.Min(1, s.sA + (0.42 * s.fSteep - 0.25 * v) * k)); r = (float)s.sR; g = (float)s.sG; b = (float)s.sB;
        }

        /// <summary>The height (relief units) a dry world counts its altitudes from: all its ground but a few holes lies above.</summary>
        public static double Lowest(float[] p, Ground g, double drop, Func<double> rnd)
        {
            State s = S; s.Set(p); s.datum = g.datum; double was = s.lodDrop; s.lodDrop = drop; g.raw = true; const int N = 900; var v = new double[N]; double h;
            for (int i = 0; i < N; i++) { double z = 2 * rnd() - 1, a = 2 * Math.PI * rnd(), q = Math.Sqrt(1 - z * z); v[i] = s.Real(q * Math.Cos(a), z, q * Math.Sin(a), g, out h); }
            g.raw = false; s.lodDrop = was; Array.Sort(v); return Math.Max(0, g.datum + (v[2] - 90) / g.relief);
        }

        // ---- the numbers of worlds from saves made before the last two groups of them: their ground stays what it was
        const string Sig1 = "8e942a95"; const int N1 = 76;
        /// <summary>A world's numbers as a saved game has them; null: made in a way nobody knows any more.</summary>
        public static float[] FromText(string t)
        {
            if (t == null) return null; int c = t.IndexOf(':'); if (c < 0) return null; string sig = t.Substring(0, c); string[] q = t.Substring(c + 1).Split(',');
            if (!(sig == Sig && q.Length == NumParams) && !(sig == Sig1 && q.Length == N1)) return null;
            var p = new float[NumParams]; for (int i = 0; i < q.Length; i++) p[i] = float.Parse(q[i], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture);
            if (q.Length == N1) { p[I_gen] = 1; p[I_craterFine] = 1; } return p;
        }

        sealed partial class State
        {
            internal bool fIce; internal double fValley, fSteep;                                                    // 0..1 on a valley floor, 0..1 how steep the shapes of Fine are here

            internal double Real(double x, double y, double z, Ground g, out double h)
            {
                fIce = false; gFine = g.cell; h = HeightKC(x, y, z); gFine = 0; double m = (h - datum) * g.relief; m += Fine(x, y, z, m, g);
                // KSP takes ground below altitude 0 for the bottom of a sea: the deepest crater floors of dry worlds are flat instead
                if (g.water) return m < 2 ? Ice(x, y, z, m, g.R) : m;
                if (!g.raw && m < 120) m = 120 * Math.Exp((m - 120) / 120); return m;
            }

            internal double Ice(double x, double y, double z, double m, double R)
            {
                fIce = false; if (m >= 2 || look < 1.5 || look > 2.5 || iceLat > 1.05) return m; double lat = Math.Asin(Math.Min(1, Math.Abs(y))) * 0.63661977; if (lat < iceLat - 0.17) return m; uint s = (uint)seed; double sx = x + offX, sy = y + offY, sz = z + offZ;
                // (the same edge as SurfaceKC draws)
                double cold = smoothstep(iceLat - 0.02, iceLat + 0.03, lat + 0.06 * Fbm(sx, sy, sz, provFreq, 6, 0.55, s + 201u) + 0.05 * Fbm(sx, sy, sz, 13, 6, 0.55, s + 211u) + 0.03 * Fbm(sx, sy, sz, 190, 7, 0.62, s + 223u)); if (cold <= 0.4) return m;
                double k = R / 340, top = 1.6 + 1.1 * Noise(x * k, y * k, z * k, s + 7101u) + 0.8 * Math.Max(0, Noise(x * k * 3.1, y * k * 3.1, z * k * 3.1, s + 7102u)); fIce = true; return Math.Max(m, m + (top - m) * Sm(0.40, 0.55, cold));
            }

            // gradient noise as Noise, with how it changes along x, y and z
            static unsafe double NoiseD(double x, double y, double z, uint s, out double gx, out double gy, out double gz)
            {
                int ix = (int)x, iy = (int)y, iz = (int)z; if (x < ix) ix--; if (y < iy) iy--; if (z < iz) iz--;
                double dx = x - ix, dy = y - iy, dz = z - iz, ex = dx - 1, ey = dy - 1, ez = dz - 1; s *= 0x9e3779b9u;
                uint x0 = (uint)ix * 0x8da6b343u, x1 = x0 + 0x8da6b343u, y0 = (uint)iy * 0xd8163841u, y1 = y0 + 0xd8163841u, z0 = ((uint)iz * 0xcb1ab31fu) ^ s, z1 = ((uint)(iz + 1) * 0xcb1ab31fu) ^ s;
                double u = dx * dx * dx * (dx * (dx * 6 - 15) + 10), v = dy * dy * dy * (dy * (dy * 6 - 15) + 10), w = dz * dz * dz * (dz * (dz * 6 - 15) + 10), du = 30 * dx * dx * (dx * (dx - 2) + 1), dv = 30 * dy * dy * (dy * (dy - 2) + 1), dw = 30 * dz * dz * (dz * (dz - 2) + 1);
                fixed (double* t = GRAD)
                {
                    double* a = t + (Mix32(x0 ^ y0 ^ z0) & 15u) * 3, b = t + (Mix32(x1 ^ y0 ^ z0) & 15u) * 3, c = t + (Mix32(x0 ^ y1 ^ z0) & 15u) * 3, d = t + (Mix32(x1 ^ y1 ^ z0) & 15u) * 3;
                    double* e = t + (Mix32(x0 ^ y0 ^ z1) & 15u) * 3, f = t + (Mix32(x1 ^ y0 ^ z1) & 15u) * 3, g = t + (Mix32(x0 ^ y1 ^ z1) & 15u) * 3, h = t + (Mix32(x1 ^ y1 ^ z1) & 15u) * 3;
                    double va = a[0] * dx + a[1] * dy + a[2] * dz, vb = b[0] * ex + b[1] * dy + b[2] * dz, vc = c[0] * dx + c[1] * ey + c[2] * dz, vd = d[0] * ex + d[1] * ey + d[2] * dz;
                    double ve = e[0] * dx + e[1] * dy + e[2] * ez, vf = f[0] * ex + f[1] * dy + f[2] * ez, vg = g[0] * dx + g[1] * ey + g[2] * ez, vh = h[0] * ex + h[1] * ey + h[2] * ez;
                    double k1 = vb - va, k2 = vc - va, k3 = ve - va, k4 = va - vb - vc + vd, k5 = va - vc - ve + vg, k6 = va - vb - ve + vf, k7 = vb + vc + ve + vh - va - vd - vf - vg;
                    double wa = (1 - u) * (1 - v) * (1 - w), wb = u * (1 - v) * (1 - w), wc = (1 - u) * v * (1 - w), wd = u * v * (1 - w), we = (1 - u) * (1 - v) * w, wf = u * (1 - v) * w, wg = (1 - u) * v * w, wh = u * v * w;
                    gx = wa * a[0] + wb * b[0] + wc * c[0] + wd * d[0] + we * e[0] + wf * f[0] + wg * g[0] + wh * h[0] + du * (k1 + k4 * v + k6 * w + k7 * v * w);
                    gy = wa * a[1] + wb * b[1] + wc * c[1] + wd * d[1] + we * e[1] + wf * f[1] + wg * g[1] + wh * h[1] + dv * (k2 + k5 * w + k4 * u + k7 * w * u);
                    gz = wa * a[2] + wb * b[2] + wc * c[2] + wd * d[2] + we * e[2] + wf * f[2] + wg * g[2] + wh * h[2] + dw * (k3 + k6 * u + k5 * v + k7 * u * v);
                    return va + k1 * u + k2 * v + k3 * w + k4 * u * v + k5 * v * w + k6 * w * u + k7 * u * v * w;
                }
            }
            static double Sm(double a, double b, double x) { double t = (x - a) / (b - a); return t <= 0 ? 0 : t >= 1 ? 1 : t * t * (3 - 2 * t); }

            double Fine(double x, double y, double z, double alt, Ground g)
            {
                double R = g.R, gx, gy, gz, sum = 0, flat = 0, region = Math.Min(95e3, 0.45 * R); uint s = (uint)seed + 7001u; fValley = fSteep = 0;
                double px = x * R, py = y * R, pz = z * R, near = 1; if (g.water) { double c = Math.Min(1, Math.Abs(alt) / 350.0); near = c * c * (3 - 2 * c); }      // the coast stays where the map has it
                bool sea = g.water && alt < 0;
                // from lowlands flat to the horizon to hill country, a day's drive apart
                double f = 1 / region, reg = 1.6 * Noise(px * f, py * f, pz * f, s) + 0.7 * Noise(px * f * 2.7, py * f * 2.7, pz * f * 2.7, s + 1) + 0.45 * Noise(px * f * 9.1, py * f * 9.1, pz * f * 9.1, s + 2), hills = Sm(-0.35, 0.62, reg);
                double lava = gMare, wild = Math.Max(0, Math.Min(1, (gRough - 0.32) / 0.36)), rough = (0.028 + 0.235 * Math.Pow(hills, 1.6)) * hilly * (1 - 0.92 * lava); wild *= wild * (3 - 2 * wild); if (sea) rough *= 0.4;
                rough = Math.Max(rough, Math.Max(wild, Sm(0.10, 0.45, gVolc) * 0.24) * (0.35 + 0.65 * gRough));

                // valleys: lines where a bent noise crosses zero, flat floors, slopes that open out; side valleys half as deep. Dry worlds
                // have old ones here and there. Never down to the sea
                if (valley > 0 && alt > 40 && !sea)
                {
                    double q = 1 / 14e3; NoiseD(px * q, py * q, pz * q, s + 11, out gx, out gy, out gz); double bx = px + gx * 2600, by = py + gy * 2600, bz = pz + gz * 2600;
                    double L = 27e3, n = NoiseD(bx / L, by / L, bz / L, s + 12, out gx, out gy, out gz), d = Math.Abs(n) / Math.Sqrt(gx * gx + gy * gy + gz * gz + 0.12) * L, wide = 2900 * (0.6 + 0.8 * hills);
                    double v1 = 1 - Sm(260, wide, d), d1 = d; L = 8.3e3; n = NoiseD(bx / L, by / L, bz / L, s + 13, out gx, out gy, out gz); d = Math.Abs(n) / Math.Sqrt(gx * gx + gy * gy + gz * gz + 0.12) * L;
                    // (a line on its own is a ring in the plain: valleys begin somewhere and get deeper, side valleys are found along the big ones)
                    double along = Sm(-0.35, 0.45, 1.6 * Noise(px / 46e3, py / 46e3, pz / 46e3, s + 15)); v1 *= along; double v2 = (1 - Sm(70, 0.36 * wide, d)) * (1 - 0.6 * wild) * (0.12 + 0.88 * (1 - Sm(0.8 * wide, 3.4 * wide, d1))) * (0.25 + 0.75 * along), deep = Math.Min(0.42 * alt, 22 + 175 * hills + 160 * wild) * valley * (g.water ? 1 : Sm(-0.1, 0.35, 1.5 * Noise(px * f * 0.8, py * f * 0.8, pz * f * 0.8, s + 14)));
                    double both = 1 - (1 - v1) * (1 - 0.5 * v2); sum -= deep * both; fValley = Math.Min(1, both * 1.15) * Math.Min(1, deep / 30); flat = Math.Max(flat, 0.9 * Math.Max(v1 * v1, 0.6 * v2 * v2));
                }
                // table mountains and their stumps: hard layers over soft ones, on dry worlds with air
                if (mesa > 0)
                {
                    double m = Sm(0.02, 0.30, 1.6 * Noise(px * f * 0.7, py * f * 0.7, pz * f * 0.7, s + 21)) * (1 - wild);
                    if (m > 0)
                    {
                        double n = 1.6 * Noise(px / 7.4e3, py / 7.4e3, pz / 7.4e3, s + 22) + 0.5 * Noise(px / 2.1e3, py / 2.1e3, pz / 2.1e3, s + 23) + 0.17 * Noise(px / 640, py / 640, pz / 640, s + 24), t1 = Sm(0.20, 0.27, n), t2 = Sm(0.47, 0.53, n), hm = m * (70 + 190 * mesa);
                        sum += hm * (0.30 * Sm(-0.12, 0.20, n) + 0.62 * t1 + 0.55 * t2); fSteep = Math.Max(fSteep, m * 2 * Math.Max(t1 * (1 - t1), t2 * (1 - t2)) * 2); flat = Math.Max(flat, 0.7 * m * Math.Max(Sm(0.9, 1, t1) * (1 - Sm(0, 0.1, t2)), Sm(0.9, 1, t2)));
                    }
                }
                // hills and mountainsides, coarse to fine: crests in the mountains, rounded tops over creased hollows in hill country with
                // weather; what is steep already gets less of the finer shapes, as slopes that shed their rubble do
                {
                    double a = g.lam * 0.05 * rough * (1 - 0.5 * wild), lam = g.lam * 0.5, w = 1, sx = 0, sy = 0, sz = 0, creek = g.air ? 0.75 * Sm(0.08, 0.22, rough) * (1 - wild) : 0, hsum = 0, steep = 0; if (g.water) a *= 0.15 + 0.85 * near;
                    for (int k = 0; k < 9 && lam >= 70; k++)
                    {
                        double q = 1 / lam, v = 1.55 * NoiseD(px * q + 17.3 * k, py * q - 5.1 * k, pz * q + 9.7 * k, s + 31u + (uint)k, out gx, out gy, out gz), t = 1.55, b = lam < 290 ? 0.55 : 1;
                        if (wild > 0) { double r = Math.Sqrt(v * v + 0.0016); t *= 1 - wild - wild * 2.1 * v / r; v = v * (1 - wild) + wild * (0.62 - 2.1 * r); }
                        if (creek > 0) { double r = Math.Sqrt(v * v + 0.02); t *= 1 - creek + creek * 1.7 * v / r; v = v * (1 - creek) + creek * (1.7 * r - 0.62); }
                        gx *= t; gy *= t; gz *= t; double o = gx * x + gy * y + gz * z; sx += b * (gx - o * x); sy += b * (gy - o * y); sz += b * (gz - o * z); double s2 = sx * sx + sy * sy + sz * sz;
                        hsum += a * b * w * v / (1 + (0.02 + 0.03 * wild) * s2); steep = s2; if (wild > 0) w *= 1 - wild * (1 - Math.Max(0.3, Math.Min(1.3, 0.85 + 0.7 * v)));
                        a *= 0.5 + 0.07 * wild; lam *= 0.5;
                    }
                    sum += hsum * (1 - flat); steep = Math.Sqrt(steep) * 0.1 * rough * (1 - flat); fSteep = Math.Max(fSteep, Sm(0.22, 0.62, steep));
                }
                // dunes: long backs up the wind, steep fronts, in the dry lowlands
                if (dunes > 0 && !sea)
                {
                    double m = Sm(0.05, 0.45, 1.6 * Noise(px * f * 1.3, py * f * 1.3, pz * f * 1.3, s + 51) + 0.9 * dunes - 0.45) * (1 - wild) * (1 - fValley) * (1 - 0.8 * hills);
                    if (m > 0)
                    {
                        double L = 430 + 260 * dunes, u = (x * Math.Cos(duneDir) + z * Math.Sin(duneDir)) * R / L + 2.1 * Noise(px / (6 * L), py / (6 * L), pz / (6 * L), s + 52) + 0.55 * Noise(px / (1.9 * L), py / (1.9 * L), pz / (1.9 * L), s + 53), t = u - Math.Floor(u);
                        double p = t < 0.72 ? t / 0.72 : (1 - t) / 0.28; p = p * p * (3 - 2 * p); sum += m * (14 + 26 * dunes) * p * (0.62 + 0.55 * Noise(px / (2.6 * L), py / (2.6 * L), pz / (2.6 * L), s + 54)); fSteep *= 1 - m;
                    }
                }
                // lava plains: low winding wrinkles
                if (lava > 0.3) { double L = 31e3, n = NoiseD(px / L, py / L, pz / L, s + 61, out gx, out gy, out gz), d = Math.Abs(n) / Math.Sqrt(gx * gx + gy * gy + gz * gz + 0.1) * L, r = Math.Max(0, 1 - d / 1100); sum += (lava - 0.3) * 95 * r * r * (0.6 + 0.8 * Noise(px / 9e3, py / 9e3, pz / 9e3, s + 62)); }
                // ice under strain: lanes a day's drive long, each a bundle of ridges side by side, younger lanes across the older ones
                if (grooved > 0)
                    for (int k = 0; k < 2; k++)
                    {
                        double L = k == 0 ? 170e3 : 118e3, n = NoiseD(px / L + 3.7 * k, py / L, pz / L - 2.1 * k, s + 71u + (uint)k, out gx, out gy, out gz), d = n / Math.Sqrt(gx * gx + gy * gy + gz * gz + 0.05) * L, wide = (k == 0 ? 17e3 : 9e3) * (0.6 + 0.5 * grooved); if (Math.Abs(d) > wide) continue;
                        double m = (1 - Sm(0.78, 1, Math.Abs(d) / wide)) * Sm(-0.25, 0.15, 1.6 * Noise(px / 75e3, py / 75e3, pz / 75e3, s + 73u + (uint)k)), u = d / 1900 + 0.9 * Noise(px / 14e3, py / 14e3, pz / 14e3, s + 75u + (uint)k), p = 0.5 + 0.5 * Math.Sin(6.2831853 * u);
                        double tall = 0.5 + 0.9 * Noise(px / 4e3 , py / 4e3, pz / 4e3, s + 77u + (uint)k); sum = sum * (1 - 0.6 * m) + m * grooved * (p * p * 120 * tall - 95); fSteep = Math.Max(fSteep, 0.4 * m * grooved * p);
                    }
                return sum;
            }
        }
    }
}
