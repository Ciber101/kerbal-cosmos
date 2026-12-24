// KerbalCosmos: weather maps for procedural planets, made from the planet's own climate.
// One function of the planet's seed gives, for every point of the globe: how much cloud there is (coverage), what kind
// (0 = low stratus ... 1 = storm towers), and the high ice cloud above it. The cloud mod uses them for its volumetric
// clouds and its orbit layer, the F7 discs use the same maps, so a planet has the same weather from any distance.
//
// How: the latitudes give belts of rising and sinking air (more belts on fast spinning worlds, one big overturning cell on
// slow ones). Into them go real weather systems, each with its own shape: lows with a cloud shield round the centre, a front
// trailing towards the equator and a dry slot behind it, clusters of thunderstorms where the air rises near the equator, now
// and then a tropical storm with an eye, decks of stratocumulus made of cells, fields of fair weather cumulus, grey sheets
// near the poles, and streaks of ice cloud ahead of the fronts.
// Coverage is a height, not a mask: the volumetric clouds grow as tall as it says and break up where it is low. So it
// changes gently everywhere and is close to 1 only in the hearts of storms (a map of only 0 and 1 gives flat white slabs).
// Pure mathematics on worker threads, no Unity calls.
using System;
using System.Threading.Tasks;

namespace KerbalCosmos
{
    public static class KCCloudGen
    {
        public enum Climate { None, Thin, Temperate, Cold, Thick }

        public class Spec
        {
            public int seed; public Climate climate; public float cover = 0.55f;                // wanted share of the sky covered
            public float cells = 3f;                                                             // overturning cells per hemisphere (Earth 3)
            public float storms = 1f;                                                            // how stormy (lows, towers)
            public float ice = 2f;                                                               // |sin latitude| of the ice edge
            public double R = 6.371e6;                                                           // radius: a thunderstorm is as big on a small world as on a big one
            public bool sea = true;                                                              // tropical storms and cloud decks need open water
        }
        public class Maps
        {
            public int W, H, S = 1;                                                              // row 0 = north pole (v = acos(y)/pi); type, top, topType are 1/S as wide and high as cov
            public byte[] cov, type, top, topType;                                               // 0..255
            public bool thick, thin;
        }

        // ---------------------------------------------------------------- noise (gradient noise, own permutation per seed)
        struct Perm { public byte[] p; }
        static Perm MakePerm(int seed)
        {
            var p = new byte[512]; for (int i = 0; i < 256; i++) p[i] = (byte)i;
            uint s = (uint)seed * 2654435761u + 1u;
            for (int i = 255; i > 0; i--) { s ^= s << 13; s ^= s >> 17; s ^= s << 5; int j = (int)(s % (uint)(i + 1)); byte t = p[i]; p[i] = p[j]; p[j] = t; }
            for (int i = 0; i < 256; i++) p[256 + i] = p[i];
            return new Perm { p = p };
        }
        static float G(int h, float x, float y, float z)
        {
            switch (h & 15)
            {
                case 0: return x + y; case 1: return -x + y; case 2: return x - y; case 3: return -x - y;
                case 4: return x + z; case 5: return -x + z; case 6: return x - z; case 7: return -x - z;
                case 8: return y + z; case 9: return -y + z; case 10: return y - z; case 11: return -y - z;
                case 12: return y + x; case 13: return -y + z; case 14: return y - x; default: return -y - z;
            }
        }
        static float N(byte[] p, float x, float y, float z)
        {
            int xi = (int)x, yi = (int)y, zi = (int)z; if (x < xi) xi--; if (y < yi) yi--; if (z < zi) zi--;
            float fx = x - xi, fy = y - yi, fz = z - zi;
            float u = fx * fx * fx * (fx * (fx * 6 - 15) + 10), v = fy * fy * fy * (fy * (fy * 6 - 15) + 10), w = fz * fz * fz * (fz * (fz * 6 - 15) + 10);
            int X = xi & 255, Y = yi & 255, Z = zi & 255;
            int a = p[X] + Y, aa = p[a & 255] + Z, ab = p[(a + 1) & 255] + Z, b = p[(X + 1) & 255] + Y, ba = p[b & 255] + Z, bb = p[(b + 1) & 255] + Z;
            float n000 = G(p[aa & 255], fx, fy, fz), n100 = G(p[ba & 255], fx - 1, fy, fz), n010 = G(p[ab & 255], fx, fy - 1, fz), n110 = G(p[bb & 255], fx - 1, fy - 1, fz);
            float n001 = G(p[(aa + 1) & 255], fx, fy, fz - 1), n101 = G(p[(ba + 1) & 255], fx - 1, fy, fz - 1), n011 = G(p[(ab + 1) & 255], fx, fy - 1, fz - 1), n111 = G(p[(bb + 1) & 255], fx - 1, fy - 1, fz - 1);
            float x00 = n000 + (n100 - n000) * u, x10 = n010 + (n110 - n010) * u, x01 = n001 + (n101 - n001) * u, x11 = n011 + (n111 - n011) * u;
            float y0 = x00 + (x10 - x00) * v, y1 = x01 + (x11 - x01) * v;
            return y0 + (y1 - y0) * w;                                                           // about -1..1
        }
        static float Fbm(byte[] p, float x, float y, float z, int oct, float gain)
        {
            float a = 1, s = 0, t = 0;
            for (int i = 0; i < oct; i++) { s += a * N(p, x, y, z); t += a; a *= gain; x = x * 2.03f + 11.7f; y = y * 2.03f - 5.3f; z = z * 2.03f + 3.1f; }
            return s / t * 1.6f;
        }
        // cells: distance to the nearest of randomly placed points (about 0..0.9), and a number 0..1 that belongs to that point
        static float Cell(byte[] p, float x, float y, float z, out float id)
        {
            // (the grid behind them stands askew, or rows of clouds run along the meridians)
            float rx = 0.36f * x + 0.48f * y - 0.8f * z, ry = -0.8f * x + 0.6f * y; z = 0.48f * x + 0.64f * y + 0.6f * z; x = rx; y = ry;
            float bx = x - 0.5f, by = y - 0.5f, bz = z - 0.5f; int xi = (int)bx, yi = (int)by, zi = (int)bz; if (bx < xi) xi--; if (by < yi) yi--; if (bz < zi) zi--;
            float best = 9f; int bh = 0;
            for (int k = 0; k < 8; k++)
            {
                int cx = xi + (k & 1), cy = yi + ((k >> 1) & 1), cz = zi + (k >> 2), h = p[(p[(p[cx & 255] + cy) & 255] + cz) & 255], h2 = p[h + 31], h3 = p[h + 87];
                float dx = cx + 0.12f + 0.76f * h * (1f / 255f) - x, dy = cy + 0.12f + 0.76f * h2 * (1f / 255f) - y, dz = cz + 0.12f + 0.76f * h3 * (1f / 255f) - z, d = dx * dx + dy * dy + dz * dz;
                if (d < best) { best = d; bh = h2 ^ h3; }
            }
            id = (bh & 255) * (1f / 255f); return (float)Math.Sqrt(best);
        }
        static float Sat(float x) { return x < 0 ? 0 : x > 1 ? 1 : x; }
        static float Smooth(float a, float b, float x) { float t = Sat((x - a) / (b - a)); return t * t * (3 - 2 * t); }
        static float Lerp(float a, float b, float t) { return a + (b - a) * t; }
        static float Bump(float x, float c, float w) { float d = (x - c) / w; return d * d > 20f ? 0f : (float)Math.Exp(-d * d); }

        class Rng { uint s; public Rng(int seed) { s = (uint)seed * 747796405u + 2891336453u; if (s == 0) s = 1; } public float Next() { s ^= s << 13; s ^= s >> 17; s ^= s << 5; return (s >> 8) * (1f / 16777216f); } }

        // ---------------------------------------------------------------- what the maps are too coarse for
        // A texel of the finest map is five kilometres wide: seen from orbit every cloud was a blurred spot. Two small pictures that repeat
        // without a seam give the orbit layer its fine structure: one that frays the clouds (rgb: light and shade, a: how much is there,
        // both about 1 on average so that brightness and cover stay those of the maps), one that pushes the map's edges about.
        static float Tile(byte[] p, float x, float y, int per, int salt)                         // gradient noise that repeats after 'per' cells
        {
            int xi = (int)x, yi = (int)y; float fx = x - xi, fy = y - yi, u = fx * fx * fx * (fx * (fx * 6 - 15) + 10), v = fy * fy * fy * (fy * (fy * 6 - 15) + 10); int x0 = xi % per, y0 = yi % per, x1 = (x0 + 1) % per, y1 = (y0 + 1) % per;
            float a = Way(p, x0, y0, salt, fx, fy), b = Way(p, x1, y0, salt, fx - 1, fy), c = Way(p, x0, y1, salt, fx, fy - 1), d = Way(p, x1, y1, salt, fx - 1, fy - 1); a += (b - a) * u; c += (d - c) * u; return (a + (c - a) * v) * 1.4f;
        }
        static float Way(byte[] p, int x, int y, int salt, float fx, float fy) { int h = p[(p[(p[x & 255] + y) & 255] + salt + (x >> 8) * 31 + (y >> 8) * 57) & 255]; double a = h * (Math.PI / 128); return (float)(Math.Cos(a) * fx + Math.Sin(a) * fy); }
        static float TileFbm(byte[] p, float u, float v, int f, int oct, float gain, int salt, bool puffs)
        {
            float a = 1, s = 0, t = 0; for (int i = 0; i < oct; i++) { float n = Tile(p, u * f, v * f, f, salt + i * 17); s += a * (puffs ? 1f - 2.6f * Math.Abs(n) : n); t += a; a *= gain; f *= 2; }
            return s / t;
        }
        public const float DETAIL_MEAN = 0.5f;                                                   // the mean of its alpha
        public static byte[] Fray(int N, int threads)
        {
            byte[] p = MakePerm(4711).p; var f = new float[N * N]; var o = new byte[N * N * 4];
            Parallel.For(0, N, new ParallelOptions { MaxDegreeOfParallelism = threads }, y =>
            {
                for (int x = 0; x < N; x++)
                {
                    float u = (x + 0.5f) / N, v = (y + 0.5f) / N, wx = 0.02f * TileFbm(p, u, v, 6, 4, 0.55f, 3, false), wy = 0.02f * TileFbm(p, u, v, 6, 4, 0.55f, 91, false); u += wx + 1; v += wy + 1; u -= (int)u; v -= (int)v;
                    f[y * N + x] = 0.55f * TileFbm(p, u, v, 7, 6, 0.6f, 40, false) * 1.5f + 0.45f * TileFbm(p, u, v, 16, 5, 0.58f, 150, true);
                }
            });
            var q = (float[])f.Clone(); Array.Sort(q); float lo = q[(int)(q.Length * 0.03)], hi = q[(int)(q.Length * 0.97)]; double sum = 0; for (int i = 0; i < f.Length; i++) { f[i] = Smooth(lo, hi, f[i]); sum += f[i]; }
            float k = DETAIL_MEAN / (float)(sum / f.Length);
            for (int i = 0; i < f.Length; i++) { byte g = (byte)(255f * (0.78f + 0.22f * Sat(f[i] * 1.1f))); o[i * 4] = o[i * 4 + 1] = o[i * 4 + 2] = g; o[i * 4 + 3] = (byte)(255f * Sat(f[i] * k)); }
            return o;
        }
        public static byte[] Warp(int N)
        {
            byte[] p = MakePerm(1217).p; var o = new byte[N * N * 4];
            for (int y = 0; y < N; y++) for (int x = 0; x < N; x++)
            {
                float u = (x + 0.5f) / N, v = (y + 0.5f) / N; int i = (y * N + x) * 4; o[i] = (byte)(255f * Sat(0.5f + 0.9f * TileFbm(p, u, v, 40, 3, 0.6f, 5, false))); o[i + 1] = (byte)(255f * Sat(0.5f + 0.9f * TileFbm(p, u, v, 20, 4, 0.6f, 77, false))); o[i + 3] = 255;
            }
            return o;
        }

        // ---------------------------------------------------------------- weather systems
        // a low: its place, its own east and north (north = towards the nearer pole, so both hemispheres are mirror pictures),
        // its size, and how far it has wound up. Tropical storms are small, round and have an eye.
        struct Low { public float x, y, z, ex, ey, ez, nx, ny, nz, rad, cosFar, wind, arm, depth; public bool tropic; }
        static Low MakeLow(double lat, double lon, float rad, float depth, float wind, float arm, bool tropic)
        {
            var l = new Low { rad = rad, depth = depth, wind = wind, arm = arm, tropic = tropic, cosFar = (float)Math.Cos(Math.Min(3.0, rad * 2.4)) };
            l.x = (float)(Math.Cos(lat) * Math.Cos(lon)); l.y = (float)Math.Sin(lat); l.z = (float)(Math.Cos(lat) * Math.Sin(lon));
            // east on the maps: the maps run mirrored against x and z (u = atan2(x, z)), so east is towards smaller lon here
            l.ex = (float)Math.Sin(lon); l.ey = 0; l.ez = -(float)Math.Cos(lon); double s = lat < 0 ? -1 : 1;
            l.nx = (float)(-Math.Sin(lat) * Math.Cos(lon) * s); l.ny = (float)(Math.Cos(lat) * s); l.nz = (float)(-Math.Sin(lat) * Math.Sin(lon) * s);
            return l;
        }
        static Low[] MakeLows(Spec sp)
        {
            var r = new Rng(sp.seed * 31 + 7); var v = new System.Collections.Generic.List<Low>(); double D = Math.PI / 180;
            if (sp.climate == Climate.Thick || sp.climate == Climate.Thin) return v.ToArray();
            // storm tracks: at the latitudes where the belts have rising air outside the tropics (Earth: about 50 degrees)
            float size = 0.21f * (float)Math.Sqrt(3f / Math.Max(1f, sp.cells)) * (float)Math.Pow(6.371e6 / Math.Max(2e6, sp.R), 0.35);
            for (int belt = 1; belt <= 3; belt++)
            {
                double mid = 180.0 * belt / (2 * sp.cells) * 0.86; if (belt > 1 && mid > 68) break; if (mid > 62) mid = 62;
                for (int hemi = -1; hemi <= 1; hemi += 2)
                {
                    int n = (int)Math.Round((3.2 + 3.6 * r.Next()) * Math.Min(1.3, 0.55 + 0.45 * sp.storms) * Math.Cos(mid * D) / Math.Cos(48 * D) * 0.21 / size); n = Math.Max(1, Math.Min(9, n)); double lon0 = r.Next() * 360;
                    for (int i = 0; i < n; i++)
                    {
                        double lat = (mid + (r.Next() - 0.5) * 15) * hemi, lon = lon0 + (i + 0.55 * (r.Next() - 0.5)) * 360.0 / n; float age = r.Next();
                        v.Add(MakeLow(lat * D, lon * D, size * (0.62f + 0.62f * r.Next()), 0.55f + 0.45f * r.Next(), 0.7f + 1.5f * age, -0.5f - 0.8f * r.Next(), false));
                    }
                }
            }
            if (sp.climate == Climate.Temperate && sp.sea)
                for (int i = 0, n = (int)(5.5f * r.Next() * sp.storms); i < n; i++)
                    v.Add(MakeLow((10 + 14 * r.Next()) * (r.Next() < 0.5f ? -1 : 1) * D, r.Next() * 2 * Math.PI, (float)(420e3 * (0.7 + 0.8 * r.Next()) / sp.R), 1f, 2.6f + 1.2f * r.Next(), r.Next() * 6.28f, true));
            return v.ToArray();
        }

        // the large scale part of the weather on a coarse grid: read smoothly at every texel of the maps
        const int F_MASS = 0, F_CONV = 1, F_DECK = 2, F_CU = 3, F_GREY = 4, F_ICE = 5, F_OPEN = 6, F_FX = 7, F_FY = 8, F_FZ = 9, F_N = 10;

        /// <summary>The maps of a planet, W x W/2, row 0 at the north pole. Runs on the calling thread and 'threads' helpers.</summary>
        public static Maps Build(Spec sp, int W, int H, int threads)
        {
            int S = W >= 8192 ? 2 : 1, w1 = W / S, h1 = H / S;                                   // (the biggest maps: only the coverage needs every texel, the rest would be 100 MB more)
            var m = new Maps { W = W, H = H, S = S, cov = new byte[W * H], type = new byte[w1 * h1], top = new byte[w1 * h1], topType = new byte[w1 * h1], thick = sp.climate == Climate.Thick, thin = sp.climate == Climate.Thin };
            byte[] p = MakePerm(sp.seed).p, q = MakePerm(sp.seed * 7 + 3).p; Low[] lows = MakeLows(sp);
            var po = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, threads) };
            int gw = W >= 4096 ? 1536 : W >= 2048 ? 1024 : 512, gh = gw / 2 + 1; var g = new float[gw * gh * F_N]; var rg = new Rng(sp.seed * 13 + 5); float itcz = (rg.Next() - 0.4f) * 0.16f;
            Parallel.For(0, gh, po, j =>
            {
                double th = Math.PI * j / (gh - 1); float y0 = (float)Math.Cos(th), s0 = (float)Math.Sin(th);
                for (int i = 0; i < gw; i++) { double lon = 2 * Math.PI * i / gw; Large(sp, p, q, lows, itcz, s0 * (float)Math.Cos(lon), y0, s0 * (float)Math.Sin(lon), g, (j * gw + i) * F_N); }
            });
            // the threshold that gives the wanted share of solid cloud (every row weighted by its area)
            {
                const int B0 = 2000; var hist = new double[B0]; double all = 0;
                for (int j = 0; j < gh; j++) { double w = Math.Sin(Math.PI * j / (gh - 1)); for (int i = 0; i < gw; i += 2) { int k = (int)((g[(j * gw + i) * F_N + F_MASS] + 3f) * (B0 / 6f)); hist[k < 0 ? 0 : k >= B0 ? B0 - 1 : k] += w; all += w; } }
                double want = all * (1 - Sat(sp.cover * 0.62f)), sum = 0; int b = 0; while (b < B0 - 1 && sum + hist[b] < want) sum += hist[b++];
                float bias = b * (6f / B0) - 3f; for (int i = F_MASS; i < g.Length; i += F_N) g[i] -= bias;
            }
            // how fine the maps can show the weather: noise and cells smaller than two texels are left out
            double texel = 2 * Math.PI * sp.R / W; var d = new Detail { km = (float)(sp.R / 1000.0), oct = Math.Max(2, Math.Min(6, (int)(Math.Log(sp.R / 26.0 / (texel * 2.2)) / Math.Log(2.1)) + 1)), px = (float)(texel / 1000.0) };
            Parallel.For(0, h1, po, jj =>
            {
                var f = new float[F_N]; var sum = new float[w1 * 3]; float part = 1f / (S * S);
                for (int j = jj * S; j < jj * S + S; j++) {
                double th = Math.PI * (j + 0.5) / H; float y = (float)Math.Cos(th), s0 = (float)Math.Sin(th);
                double fv = th / Math.PI * (gh - 1); int gj = (int)fv; if (gj > gh - 2) gj = gh - 2; float tv = (float)(fv - gj);
                for (int i = 0; i < W; i++)
                {
                    // the cloud mod's layout: u = 0.5 + atan2(x, z) / 2pi, v = acos(y) / pi
                    double a = ((i + 0.5) / W - 0.5) * 2 * Math.PI; float x = s0 * (float)Math.Sin(a), z = s0 * (float)Math.Cos(a);
                    double lon = Math.PI / 2 - a; if (lon < 0) lon += 2 * Math.PI;                      // atan2(z, x)
                    double fu = lon / (2 * Math.PI) * gw; int gi = (int)fu; float tu = (float)(fu - gi); gi %= gw; int g1 = (gi + 1) % gw;
                    int A = (gj * gw + gi) * F_N, B1 = (gj * gw + g1) * F_N, C = A + gw * F_N, D1 = B1 + gw * F_N; float q0 = (1 - tu) * (1 - tv), q1 = tu * (1 - tv), q2 = (1 - tu) * tv, q3 = tu * tv;
                    for (int k = 0; k < F_N; k++) f[k] = g[A + k] * q0 + g[B1 + k] * q1 + g[C + k] * q2 + g[D1 + k] * q3;
                    float cov, typ, top, tt; Point(sp, p, q, d, x, y, z, f, out cov, out typ, out top, out tt);
                    m.cov[j * W + i] = B(cov); int o = i / S * 3; sum[o] += typ; sum[o + 1] += top; sum[o + 2] += tt;
                } }
                for (int i = 0; i < w1; i++) { int o = jj * w1 + i; m.type[o] = B(sum[i * 3] * part); m.top[o] = B(sum[i * 3 + 1] * part); m.topType[o] = B(sum[i * 3 + 2] * part); }
            });
            return m;
        }
        class Detail { public float km, px; public int oct; }
        static byte B(float v) { return (byte)(v <= 0 ? 0 : v >= 1 ? 255 : (int)(v * 255f + 0.5f)); }
        static void Rot(ref float x, ref float y, ref float z, float ax, float ay, float az, float an)
        {
            float c = (float)Math.Cos(an), s = (float)Math.Sin(an), d = (x * ax + y * ay + z * az) * (1 - c);
            float nx = x * c + (ay * z - az * y) * s + ax * d, ny = y * c + (az * x - ax * z) * s + ay * d, nz = z * c + (ax * y - ay * x) * s + az * d;
            x = nx; y = ny; z = nz;
        }
        static float Wrap(float a) { while (a > 3.14159265f) a -= 6.2831853f; while (a < -3.14159265f) a += 6.2831853f; return a; }

        // one point of the coarse grid: where the air came from, and which kind of weather is there
        static void Large(Spec sp, byte[] p, byte[] q, Low[] lows, float itcz, float x, float y, float z, float[] g, int o)
        {
            float X = x, Y = y, Z = z, lat = (float)Math.Asin(y < -1 ? -1 : y > 1 ? 1 : y), front = 0, dry = 0, eye = 0, cold = 0, storm = 0;
            for (int k = 0; k < lows.Length; k++)
            {
                float c = x * lows[k].x + y * lows[k].y + z * lows[k].z; if (c <= lows[k].cosFar) continue; Low l = lows[k];
                float e = X * l.ex + Y * l.ey + Z * l.ez, n = X * l.nx + Y * l.ny + Z * l.nz, r = (float)Math.Acos(Math.Min(1f, c)) / l.rad, az = (float)Math.Atan2(n, e);
                // the air winds around the low: everything read through it is drawn into its spiral
                float f = Sat(1f - r / 2.2f), turn = l.wind * f * f * (l.tropic ? 1.6f : 1f) * (l.y < 0 ? 1f : -1f); Rot(ref x, ref y, ref z, l.x, l.y, l.z, turn);
                if (l.tropic)
                {
                    float arm = 0.5f + 0.5f * (float)Math.Cos(2 * (az + l.arm + 2.9f * Math.Log(r + 0.12f))); float disc = (1f - Smooth(0.35f, 1.0f, r)); storm = Math.Max(storm, Math.Max(disc, 0.85f * arm * (1f - Smooth(0.9f, 2.0f, r))));
                    eye = Math.Max(eye, 1f - Smooth(0.03f, 0.085f, r)); continue;
                }
                // the front: a band that starts at the shield east of the centre and trails towards the equator and west
                float line = l.arm - 1.25f * (float)Math.Log(r / 0.55f + 0.12f) - 0.35f, off = Wrap(az - line), wd = 0.62f / (0.55f + r), band = (float)Math.Exp(-(off / wd) * (off / wd) * (off < 0 ? 2.6f : 1f));
                float reach = Smooth(0.10f, 0.35f, r) * (1f - Smooth(1.35f, 2.35f, r)), head = (1f - Smooth(0.25f, 0.85f, r)) * (0.55f + 0.45f * (float)Math.Cos(az - 1.6f));
                front += l.depth * (0.95f * band * reach + 0.75f * head); dry += l.depth * Bump(off, -1.35f * wd - 0.25f, 0.75f * wd) * reach;
                cold = Math.Max(cold, l.depth * Bump(off, -3.2f * wd, 1.7f * wd) * Smooth(0.35f, 0.7f, r) * (1f - Smooth(1.3f, 2.1f, r)));
            }
            // filaments: curl of a noise field (no sources, no sinks), gentle at large scale and a little at small scale
            for (int pass = 0; pass < 2; pass++)
            {
                float F = pass == 0 ? 1.9f : 6.1f, A = (pass == 0 ? 0.060f : 0.011f) * (sp.climate == Climate.Thick ? 2f : 1f); const float E = 0.05f;
                float px = x * F + 3.3f, py = y * F * 1.3f - 7.1f, pz = z * F + 1.9f;
                float n0 = N(q, px, py, pz), dx = (N(q, px + E, py, pz) - n0) / E, dy = (N(q, px, py + E, pz) - n0) / E, dz = (N(q, px, py, pz + E) - n0) / E;
                x += A * (y * dz - z * dy); y += A * (z * dx - x * dz); z += A * (x * dy - y * dx);
                float L = 1f / (float)Math.Sqrt(x * x + y * y + z * z); x *= L; y *= L; z *= L;
            }
            g[o + F_FX] = x; g[o + F_FY] = y; g[o + F_FZ] = z;
            if (sp.climate == Climate.Thick)
            {   // belts drawn out along the wind, bent like a sideways V, never a hole
                float n1 = Fbm(p, x * 1.7f, y * 5.5f, z * 1.7f, 3, 0.5f), n2 = Fbm(q, x * 5f, y * 17f, z * 5f, 4, 0.6f);
                g[o + F_MASS] = 0.6f * n1 + 0.45f * n2; g[o + F_CONV] = n1; g[o + F_DECK] = n2; g[o + F_ICE] = Fbm(p, x * 9f + 7f, y * 40f, z * 9f, 3, 0.55f); return;
            }
            float low1 = Fbm(p, x * 1.6f, y * 2.4f, z * 1.6f, 3, 0.55f), mid1 = Fbm(p, x * 5.2f + 4f, y * 7.4f, z * 5.2f, 4, 0.55f), wob = 0.11f * N(q, X * 1.7f + 9f, 0.3f, Z * 1.7f) + 0.05f * N(q, X * 4.1f, 2.3f, Z * 4.1f);
            if (sp.climate == Climate.Thin)
            {   // dust haze where the ground is warm and the wind strong, thin ice streaks higher up
                g[o + F_MASS] = 0.55f * low1 + 0.45f * mid1 + 0.20f * (float)Math.Cos(lat * 2.2f); g[o + F_ICE] = Fbm(p, x * 5f, y * 17f, z * 5f, 4, 0.6f); g[o + F_CONV] = low1; g[o + F_GREY] = Smooth(0.80f, 0.97f, Math.Abs(Y)); return;
            }
            float ay = Math.Abs(Y), belts = (float)Math.Cos(lat * 2 * sp.cells), warm = Bump(lat, itcz + wob, 0.11f + 0.06f / sp.cells), tropic = Bump(lat, itcz, 0.62f), pole = Smooth(0.84f, 0.99f, ay + 0.05f * low1);
            // the rising air near the equator is never one closed band: it gathers in clusters some 500 to 2000 km wide
            float knot = Fbm(q, x * 4.3f + 3f, y * 6.5f, z * 4.3f, 3, 0.6f), rise = Smooth(0.10f, 1.0f, warm * (0.42f + 1.15f * knot + 0.55f * low1) + 0.10f * warm) * Math.Min(1.25f, 0.6f + 0.45f * sp.storms);
            g[o + F_MASS] = 0.62f * low1 + 0.42f * mid1 + 0.10f * belts * (1f - tropic) + 0.95f * front - 0.75f * dry - 0.55f * tropic + 1.7f * storm - 6f * eye;
            g[o + F_CONV] = Sat(rise - 0.8f * dry + 0.55f * storm - 2f * eye + 0.16f * Smooth(0.1f, 0.7f, mid1 + low1) * tropic);
            // cloud decks: calm, sinking air over cool water, in patches; open cells in the cold air behind the fronts
            float sink = Smooth(0.25f, -0.55f, belts) * (1f - pole);
            g[o + F_DECK] = (Fbm(q, x * 2.3f + 9f, y * 3.1f, z * 2.3f, 4, 0.55f) + 0.22f * sink - 0.10f - 0.5f * warm) * (sp.sea ? 1f : 0.6f); g[o + F_OPEN] = cold;
            g[o + F_CU] = Sat(Smooth(-0.35f, 0.35f, N(q, x * 3.7f - 2f, y * 4.6f, z * 3.7f) + 0.35f * tropic) * Smooth(0.95f, 0.72f, ay));
            g[o + F_GREY] = Sat(pole * (0.75f + 0.9f * low1) + Smooth(0.55f, 0.8f, ay) * Smooth(0.0f, 0.55f, mid1 + 0.5f * low1) * 0.8f);
            g[o + F_ICE] = Fbm(p, x * 6f + 5f, y * 15f, z * 6f, 4, 0.6f) + 0.55f * Sat(front) + 0.35f * storm - 0.25f * dry;
        }

        // one texel: the kinds of cloud there, each with its own cells and edges
        static void Point(Spec sp, byte[] p, byte[] q, Detail d, float x, float y, float z, float[] f, out float cov, out float typ, out float top, out float tt)
        {
            float fx = f[F_FX], fy = f[F_FY], fz = f[F_FZ], id, id2;
            // fine structure from about 240 km down to a few texels: half of it moves with the air, half stands still (or the flow would comb it all into threads)
            float K = d.km / 240f, amp = 1f, fine = 0, tot = 0, last = 0; for (int i = 0; i < d.oct; i++) { last = (i & 1) == 0 ? N(q, fx * K, fy * K, fz * K) : N(p, x * K, y * K, z * K - 3f); fine += amp * last; tot += amp; amp *= 0.64f; K *= 2.13f; }
            fine *= 1.5f / tot;                                                                  // about -1..1
            float mass = f[F_MASS];
            switch (sp.climate)
            {
                case Climate.Thick:
                {   // a closed deck: thick and thin lanes in it, never a hole down to the ground
                    float s = Sat(0.5f + 0.5f * f[F_MASS] + 0.10f * fine); cov = Lerp(0.62f, 0.98f, s); typ = Sat(0.18f + 0.62f * s + 0.10f * fine);
                    top = Lerp(0.45f, 0.95f, Sat(0.5f + 0.45f * f[F_ICE] + 0.15f * fine)); tt = Sat(0.2f + 0.7f * s); return;
                }
                case Climate.Thin:
                {
                    top = Smooth(0.05f, 0.75f, f[F_ICE] + 0.5f * mass + 0.12f * fine) * 0.7f; top = Math.Max(top, f[F_GREY] * (0.45f + 0.25f * fine)); tt = Sat(0.25f + 0.4f * f[F_ICE]);
                    cov = Smooth(0.0f, 0.9f, mass + 0.16f * fine) * 0.75f; typ = Sat(0.5f + 0.4f * f[F_CONV]); return;
                }
            }
            // fronts and shields: grey and even inside, torn at the edge, deeper cloud built into them
            float e = mass + 0.30f * fine, c1 = Smooth(-0.06f, 0.62f, e), t1 = 0.06f + 0.40f * Smooth(0.25f, 1.0f, mass + 0.18f * fine); c1 *= 0.92f - 0.30f * Sat(0.55f - 0.9f * fine);
            // thunderstorm clusters: towers of 30 to 90 km that grow into each other where the air rises fastest
            float conv = f[F_CONV], c2 = 0, t2 = 0, tw = 0;
            if (conv > 0.02f)
            {
                // (never smaller than the maps can show, and pushed out of shape by the noise, or they look like beads)
                float s1 = Math.Max(95f, d.px * 3.2f), s2 = Math.Max(41f, d.px * 2.4f), k1 = d.km / s1, k2 = d.km / s2, wx = 0.42f * fine, wy = 0.42f * last, a = Cell(q, x * k1 + wx, y * k1 + wy, z * k1 - wx, out id), b = Cell(p, x * k2 - wy, y * k2 + wx, z * k2 + wy, out id2);
                float grow = Sat(conv * 1.7f - 0.85f * id), big = Sat(1.10f - a * 1.45f) * grow, small = Sat(1.02f - b * 1.55f) * Sat(conv * 1.9f - 1.0f * id2);
                tw = Sat(1.15f * big * (0.72f + 0.6f * small)); c2 = Sat(Smooth(0.0f, 0.85f, big * 0.85f + small * 0.50f + (0.16f * fine + 0.06f) * Sat(conv * 3f))) * 0.95f; t2 = 0.20f + 0.80f * Smooth(0.22f, 0.85f, tw + 0.12f * fine);
            }
            // decks of stratocumulus: closed cells with thin lines between them, or open cells (only their walls are cloud)
            float free = 1f - Sat(c1 * 1.4f), deck = Smooth(0.02f, 0.62f, f[F_DECK] + 0.22f * fine) * free, open = f[F_OPEN] * free, cu = f[F_CU] * (1f - Sat(c1 * 1.6f)), c3 = 0, t3 = 0.03f + 0.10f * Sat(0.4f + 0.6f * fine);
            if (deck > 0.01f || open > 0.02f || cu > 0.02f)
            {
                float s3 = Math.Max(33f, d.px * 2.5f), k3 = d.km / s3, cell = Cell(p, fx * k3 + 0.30f * fine, fy * k3 + 0.22f * last, fz * k3 - 0.30f * fine, out id);
                float closed = Sat(1.20f - 1.25f * cell), wall = Smooth(0.40f, 0.74f, cell); c3 = deck * (0.13f + 0.56f * closed + 0.14f * fine + 0.08f * id);
                float c3b = Smooth(0.15f, 0.7f, open + 0.15f * fine) * (0.58f * wall + 0.24f * id * closed); if (c3b > c3) { c3 = c3b; t3 = 0.16f; }
                // fair weather: scattered cumulus in patches and streets, in the calm air between the systems
                float patch = Smooth(-0.15f, 0.55f, fine * 0.8f + 0.35f * N(q, fx * 21f, fy * 33f, fz * 21f)), puff = Sat(1.06f - 1.42f * cell) * Smooth(0.15f, 0.75f, id * 0.55f + 0.45f * patch);
                float c4 = cu * (0.55f + 0.45f * Math.Min(1f, sp.cover * 1.6f)) * (0.58f * puff + 0.14f * patch * Sat(0.5f + last)); if (c4 > c3) { c3 = c4; t3 = 0.14f + 0.12f * Sat(0.5f + last); }
            }
            // grey sheets near the poles
            float c5 = f[F_GREY] * (0.62f + 0.20f * fine), t5 = 0.02f + 0.05f * Sat(0.5f + fine);
            cov = 1f - (1f - c1) * (1f - c2) * (1f - c3) * (1f - c5); float ws = c1 * c1 + 1.6f * c2 * c2 + c3 * c3 + c5 * c5 + 1e-4f; typ = (c1 * c1 * t1 + 1.6f * c2 * c2 * t2 + c3 * c3 * t3 + c5 * c5 * t5) / ws; if (cov > 0.97f) cov = 0.97f;
            // high ice cloud: anvils over the storms, streaks ahead of the fronts
            float anvil = Smooth(0.10f, 0.70f, conv * 1.15f - 0.10f + 0.25f * fine), streak = f[F_ICE] + 0.20f * N(q, fx * 38f, fy * 95f, fz * 38f) + 0.10f * fine, cirrus = Smooth(0.18f, 1.15f, streak) * 0.62f;
            top = Sat(Math.Max(anvil * 0.92f * (0.80f + 0.25f * fine), cirrus)); tt = tw > 0.45f && top > 0.3f ? Smooth(0.45f, 0.85f, tw) : 0f; tt = Math.Max(tt, 0.28f * Smooth(0.25f, 0.6f, anvil) * Sat(tw * 2.5f));
            if (sp.climate == Climate.Cold) { typ *= 0.8f; tt *= 0.7f; }
        }
    }
}
