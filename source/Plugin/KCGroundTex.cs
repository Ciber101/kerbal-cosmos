// KerbalCosmos: ground textures that never repeat.
// Real Solar System's own ground pictures (the player has them: the mod needs it) are 1-2 m tiles. KSP's ground shader
// shows a tile at every scale (metres near you, kilometres from orbit), so the same stain or crack came back every few
// steps. Here each picture is cut into some seventy patches, each from another place of the picture, turned or mirrored,
// and grown together along ragged borders (the brighter grain wins, so no stone is half transparent) into a new
// picture four times as large that still tiles. Made on worker threads when a system is first shown, kept for the session.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace KerbalCosmos
{
    /// <summary>The picture work, no Unity in it (runs on worker threads).</summary>
    public static class KCGroundGen
    {
        public class Img { public int w, h; public byte[] px; }                                  // RGBA, rows as in the file

        /// <summary>DXT1 / DXT5 file, the first level not larger than max.</summary>
        public static Img Load(string path, int max)
        {
            byte[] f = File.ReadAllBytes(path);
            if (f.Length < 128 || f[0] != 'D' || f[1] != 'D' || f[2] != 'S') throw new Exception("not a DDS file");
            int h = BitConverter.ToInt32(f, 12), w = BitConverter.ToInt32(f, 16), mips = Math.Max(1, BitConverter.ToInt32(f, 28));
            string cc = System.Text.Encoding.ASCII.GetString(f, 84, 4); int bb = cc == "DXT1" ? 8 : cc == "DXT5" || cc == "DXT3" ? 16 : 0;
            if (bb == 0) throw new Exception("format " + cc);
            int at = 128;
            while (Math.Max(w, h) > max && mips > 1) { at += Math.Max(1, (w + 3) / 4) * Math.Max(1, (h + 3) / 4) * bb; w = Math.Max(1, w / 2); h = Math.Max(1, h / 2); mips--; }
            var o = new Img { w = w, h = h, px = new byte[w * h * 4] };
            int bw = Math.Max(1, (w + 3) / 4), bh = Math.Max(1, (h + 3) / 4); var c = new int[16]; var al = new int[8];
            for (int by = 0; by < bh; by++)
                for (int bx = 0; bx < bw; bx++)
                {
                    int p = at + (by * bw + bx) * bb; ulong ab = 0;
                    if (bb == 16)
                    {
                        al[0] = f[p]; al[1] = f[p + 1];
                        if (al[0] > al[1]) for (int i = 2; i < 8; i++) al[i] = ((8 - i) * al[0] + (i - 1) * al[1]) / 7;
                        else { for (int i = 2; i < 6; i++) al[i] = ((6 - i) * al[0] + (i - 1) * al[1]) / 5; al[6] = 0; al[7] = 255; }
                        for (int i = 5; i >= 0; i--) ab = (ab << 8) | f[p + 2 + i];
                        p += 8;
                    }
                    int a = f[p] | f[p + 1] << 8, b = f[p + 2] | f[p + 3] << 8; uint bits = BitConverter.ToUInt32(f, p + 4);
                    for (int k = 0; k < 2; k++) { int v = k == 0 ? a : b; c[k * 4] = (v >> 11) * 255 / 31; c[k * 4 + 1] = ((v >> 5) & 63) * 255 / 63; c[k * 4 + 2] = (v & 31) * 255 / 31; c[k * 4 + 3] = 255; }
                    bool four = bb == 16 || a > b;
                    for (int k = 0; k < 3; k++) { c[8 + k] = four ? (2 * c[k] + c[4 + k]) / 3 : (c[k] + c[4 + k]) / 2; c[12 + k] = four ? (c[k] + 2 * c[4 + k]) / 3 : 0; }
                    c[11] = 255; c[15] = 255;
                    for (int i = 0; i < 16; i++)
                    {
                        int x = bx * 4 + (i & 3), y = by * 4 + (i >> 2); if (x >= w || y >= h) continue;
                        int q = (int)((bits >> (2 * i)) & 3) * 4, d = (y * w + x) * 4;
                        o.px[d] = (byte)c[q]; o.px[d + 1] = (byte)c[q + 1]; o.px[d + 2] = (byte)c[q + 2];
                        o.px[d + 3] = bb == 16 ? (byte)al[(int)((ab >> (3 * i)) & 7)] : (byte)255;
                    }
                }
            return o;
        }

        /// <summary>Brings a picture to a common ground: large stains evened out (flat 0..1), mean brightness 0.5, the given contrast
        /// (standard deviation), a little of its own colour kept. Alpha becomes the smoothness.</summary>
        public static void Grade(Img m, float flat, float std, float chroma, float smooth)
        {
            int w = m.w, h = m.h, G = 32, cw = w / G, ch = h / G; var low = new float[G * G]; double sum = 0, sr = 0, sg = 0, sb = 0;
            for (int gy = 0; gy < G; gy++)
                for (int gx = 0; gx < G; gx++)
                {
                    double s = 0; int n = 0;
                    for (int y = gy * ch; y < (gy + 1) * ch; y += 2) for (int x = gx * cw; x < (gx + 1) * cw; x += 2) { int q = (y * w + x) * 4; s += Lum(m.px, q); sr += m.px[q]; sg += m.px[q + 1]; sb += m.px[q + 2]; n++; }
                    low[gy * G + gx] = (float)(s / n); sum += s / n;
                }
            float mean = (float)(sum / (G * G)); double tot = sr + sg + sb + 1; float mr = (float)(3 * sr / tot), mg = (float)(3 * sg / tot), mb = (float)(3 * sb / tot);
            for (int pass = 0; pass < 2; pass++)
            {
                var t = new float[G * G];
                for (int y = 0; y < G; y++) for (int x = 0; x < G; x++) { float s = 0; for (int j = -1; j <= 1; j++) for (int i = -1; i <= 1; i++) s += low[((y + j + G) % G) * G + (x + i + G) % G]; t[y * G + x] = s / 9f; }
                low = t;
            }
            // contrast after evening out
            double v2 = 0; int cnt = 0;
            for (int y = 0; y < h; y += 3) for (int x = 0; x < w; x += 3) { float l = Lum(m.px, (y * w + x) * 4) - (Low(low, G, x, y, cw, ch) - mean) * flat - mean; v2 += l * l; cnt++; }
            float k = std * 255f / (float)Math.Max(1.0, Math.Sqrt(v2 / cnt));
            k = Math.Min(k, 3f);
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int q = (y * w + x) * 4; float l = Lum(m.px, q), d = l - (Low(low, G, x, y, cw, ch) - mean) * flat - mean, o = 127.5f + d * k, r = l > 1 ? o / l : 0;
                    // the picture's own colour, taken out of its mean tint: brown stones on grey stay different, the tint itself is the planet's
                    m.px[q] = B(o + (m.px[q] / mr * r - o) * chroma); m.px[q + 1] = B(o + (m.px[q + 1] / mg * r - o) * chroma); m.px[q + 2] = B(o + (m.px[q + 2] / mb * r - o) * chroma);
                    m.px[q + 3] = B(255f * smooth * (0.7f + 0.6f * o / 255f));
                }
        }
        static float Lum(byte[] p, int q) { return p[q] * 0.299f + p[q + 1] * 0.587f + p[q + 2] * 0.114f; }
        static byte B(float v) { return v <= 0 ? (byte)0 : v >= 255 ? (byte)255 : (byte)(v + 0.5f); }
        static float Low(float[] low, int G, int x, int y, int cw, int ch)
        {
            float fx = (x + 0.5f) / cw - 0.5f, fy = (y + 0.5f) / ch - 0.5f; int ix = (int)Math.Floor(fx), iy = (int)Math.Floor(fy); fx -= ix; fy -= iy;
            int x0 = (ix + G) % G, x1 = (ix + 1) % G, y0 = (iy + G) % G, y1 = (iy + 1) % G;
            return (low[y0 * G + x0] * (1 - fx) + low[y0 * G + x1] * fx) * (1 - fy) + (low[y1 * G + x0] * (1 - fx) + low[y1 * G + x1] * fx) * fy;
        }

        static uint H(int x, int y, int s) { uint h = (uint)(x * 374761393 + y * 668265263 + s * 1274126177); h = (h ^ (h >> 13)) * 1274126177u; h ^= h >> 16; h *= 2246822519u; return h ^ (h >> 13); }
        static float R(int x, int y, int s) { return (H(x, y, s) & 0xFFFFFF) / 16777216f; }
        // value noise on a ring of p cells
        static float Vn(float x, float y, int p, int s)
        {
            int ix = (int)x, iy = (int)y; float fx = x - ix, fy = y - iy; fx = fx * fx * (3 - 2 * fx); fy = fy * fy * (3 - 2 * fy);
            int x0 = ix % p, x1 = (ix + 1) % p, y0 = iy % p, y1 = (iy + 1) % p;
            float a = R(x0, y0, s), b = R(x1, y0, s), c = R(x0, y1, s), d = R(x1, y1, s);
            return ((a + (b - a) * fx) * (1 - fy) + (c + (d - c) * fx) * fy) * 2 - 1;
        }

        /// <summary>An N x N picture that tiles, grown from patches of src (which tiles too). nrm: src is a normal map (x in alpha, y in green).
        /// guide: the graded colour picture that goes with it (the brighter grain wins where two patches meet), so both pictures of a pair
        /// are cut in the same places.</summary>
        public static byte[] Grow(Img src, Img guide, int N, int cells, int seed, bool nrm, float bump, float macro, int threads)
        {
            var o = new byte[N * N * 4]; int S = src.w, M = S - 1, gs = guide.w, gm = gs - 1; float cell = N / (float)cells, ic = 1f / cell;
            // guide may be of another size than src: both cover the same ground
            int up = S >= gs ? S / gs : 1, dn = gs > S ? gs / S : 1;
            // the ragged borders and the broad light and dark, on every fourth point (smooth in between)
            int per = 4 * cells, F = N / 4; float nk = per / (float)N; var fx4 = new float[F * F]; var fy4 = new float[F * F]; var fm = new float[F * F];
            Parallel.For(0, F, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, threads) }, y =>
            {
                float q = 4f / N, Y = y * q;
                for (int x = 0; x < F; x++)
                {
                    float X = x * q, qx = x * 4 * nk, qy = y * 4 * nk; int i = y * F + x;
                    fx4[i] = N9(qx, qy, per, seed + 10) * cell * 0.30f; fy4[i] = N9(qx, qy, per, seed + 20) * cell * 0.30f;
                    fm[i] = macro > 0 ? 1f + macro * (Vn(X * 3f, Y * 3f, 3, seed + 30) * 0.5f + Vn(X * 7f, Y * 7f, 7, seed + 31) * 0.35f + Vn(X * 17f, Y * 17f, 17, seed + 32) * 0.3f + Vn(X * 41f, Y * 41f, 41, seed + 33) * 0.2f) : 1f;
                }
            });
            Parallel.For(0, N / 16, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, threads) }, band =>
            {
                var cx = new int[9]; var cy = new int[9]; var px = new float[9]; var py = new float[9]; var ox = new int[9]; var oy = new int[9]; var tr = new int[9]; var wt = new float[9];
                for (int y = band * 16; y < band * 16 + 16; y++)
                {
                    int lastC = int.MinValue; float fy = y * ic; int iy = (int)fy;
                    for (int x = 0; x < N; x++)
                    {
                        int ix = (int)(x * ic);
                        if (ix != lastC)
                        {
                            lastC = ix; int k = 0;
                            for (int j = -1; j <= 1; j++) for (int i = -1; i <= 1; i++, k++)
                            {
                                int gx = ix + i, gy = iy + j, wx = (gx + cells) % cells, wy = (gy + cells) % cells;
                                px[k] = (gx + 0.15f + 0.7f * R(wx, wy, seed)) * cell; py[k] = (gy + 0.15f + 0.7f * R(wx, wy, seed + 1)) * cell;
                                ox[k] = (int)(R(wx, wy, seed + 2) * S); oy[k] = (int)(R(wx, wy, seed + 3) * S); tr[k] = (int)(H(wx, wy, seed + 4) & 7);
                            }
                        }
                        int fi = x >> 2, fj = y >> 2, fi1 = (fi + 1) % F, fj1 = (fj + 1) % F; float ta = (x & 3) * 0.25f, tb = (y & 3) * 0.25f, k00 = (1 - ta) * (1 - tb), k10 = ta * (1 - tb), k01 = (1 - ta) * tb, k11 = ta * tb;
                        int f00 = fj * F + fi, f10 = fj * F + fi1, f01 = fj1 * F + fi, f11 = fj1 * F + fi1;
                        float X = x + fx4[f00] * k00 + fx4[f10] * k10 + fx4[f01] * k01 + fx4[f11] * k11, Y = y + fy4[f00] * k00 + fy4[f10] * k10 + fy4[f01] * k01 + fy4[f11] * k11, best = 1e9f;
                        for (int k = 0; k < 9; k++) { float dx = X - px[k], dy = Y - py[k], d = (dx * dx + dy * dy) * ic * ic; wt[k] = d; if (d < best) best = d; }
                        float a0 = 0, a1 = 0, a2 = 0, a3 = 0, ws = 0, w2 = 0;
                        for (int k = 0; k < 9; k++)
                        {
                            float e = wt[k] - best; if (e > 0.35f) continue;
                            int u, v; int tx = x + ox[k], ty = y + oy[k]; Turn(tr[k], tx, ty, out u, out v);
                            int uu = u & M, vv = v & M, q = (vv * S + uu) * 4;
                            float g = guide.px[((((v / up) * dn) & gm) * gs + (((u / up) * dn) & gm)) * 4] * (1f / 255f) - 0.5f;
                            float w = (float)Math.Exp(-e * 16f + g * 5f); ws += w; w2 += w * w;
                            if (!nrm) { a0 += w * (src.px[q] - 127.5f); a1 += w * (src.px[q + 1] - 127.5f); a2 += w * (src.px[q + 2] - 127.5f); a3 += w * src.px[q + 3]; }
                            else
                            {
                                float nx = src.px[q + 3] - 127.5f, ny = src.px[q + 1] - 127.5f, rx, ry; Back(tr[k], nx, ny, out rx, out ry);
                                a0 += w * rx; a1 += w * ry;
                            }
                        }
                        int at = (y * N + x) * 4; float iw = 1f / ws, iv = 1f / (float)Math.Sqrt(w2);
                        if (!nrm)
                        {
                            float mk = fm[f00] * k00 + fm[f10] * k10 + fm[f01] * k01 + fm[f11] * k11;
                            o[at] = B((127.5f + a0 * iv) * mk); o[at + 1] = B((127.5f + a1 * iv) * mk); o[at + 2] = B((127.5f + a2 * iv) * mk); o[at + 3] = B(a3 * iw);
                        }
                        else
                        {
                            float nx = a0 * iv * bump, ny = a1 * iv * bump, l = nx * nx + ny * ny; if (l > 13500f) { l = (float)Math.Sqrt(13500f / l); nx *= l; ny *= l; }
                            byte g = B(127.5f + ny); o[at] = g; o[at + 1] = g; o[at + 2] = g; o[at + 3] = B(127.5f + nx);
                        }
                    }
                }
            });
            if (nrm) Level(o, N, threads); return o;
        }
        // Slopes as wide as a good part of the picture come out of a normal map: laid over a kilometre of level ground they were hills that are not there, and
        // under a low star black stains like shadows with nothing to throw them. The land's own shape is in its mesh; here only what is finer stays.
        static void Level(byte[] o, int N, int threads)
        {
            const int G = 32; int c = N / G; var lx = new float[G * G]; var ly = new float[G * G];
            for (int gy = 0; gy < G; gy++) for (int gx = 0; gx < G; gx++) { long a = 0, b = 0; int n = 0; for (int y = gy * c; y < (gy + 1) * c; y += 2) for (int x = gx * c; x < (gx + 1) * c; x += 2) { int q = (y * N + x) * 4; a += o[q + 3]; b += o[q + 1]; n++; } lx[gy * G + gx] = a / (float)n - 127.5f; ly[gy * G + gx] = b / (float)n - 127.5f; }
            Parallel.For(0, N, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, threads) }, y =>
            {
                for (int x = 0; x < N; x++) { int q = (y * N + x) * 4; o[q + 3] = B(o[q + 3] - 0.9f * Low(lx, G, x, y, c, c)); byte g = B(o[q + 1] - 0.9f * Low(ly, G, x, y, c, c)); o[q] = g; o[q + 1] = g; o[q + 2] = g; }
            });
        }
        static float N9(float x, float y, int p, int s) { return Vn(x, y, p, s) * 0.6f + Vn(x * 4, y * 4, p * 4, s + 1) * 0.3f + Vn(x * 16, y * 16, p * 16, s + 2) * 0.15f; }
        // the eight ways to lay a square: source position (u, v) = M (x, y)
        static void Turn(int t, int x, int y, out int u, out int v)
        {
            if ((t & 4) != 0) x = -x;
            switch (t & 3) { case 0: u = x; v = y; break; case 1: u = -y; v = x; break; case 2: u = -x; v = -y; break; default: u = y; v = -x; break; }
        }
        // a slope found there, turned back: M^T n
        static void Back(int t, float nx, float ny, out float rx, out float ry)
        {
            switch (t & 3) { case 0: rx = nx; ry = ny; break; case 1: rx = ny; ry = -nx; break; case 2: rx = -nx; ry = -ny; break; default: rx = -ny; ry = nx; break; }
            if ((t & 4) != 0) rx = -rx;
        }
    }
}

namespace KerbalCosmos
{
    /// <summary>The ground pictures of each kind of world, and KSP's ground material set up for them.</summary>
    public static class KCGroundTex
    {
        // key: RSS file (picture or normal map), evening out, contrast, own colour, smoothness, bump
        class Pic
        {
            public string file; public bool nrm; public string guide; public float flat, std, chroma, smooth, bump; public int seed;
            public int state;                                                                    // 0 wanted by nobody, 1 being made, 2 made, 3 texture there, 4 failed
            public byte[] data; public int size; public Texture2D tex;
        }
        static Pic C(string f, float flat, float std, float chroma, float smooth, int seed) { return new Pic { file = f, flat = flat, std = std, chroma = chroma, smooth = smooth, seed = seed }; }
        static Pic N(string f, string guide, float bump, int seed) { return new Pic { file = f, nrm = true, guide = guide, bump = bump, seed = seed }; }
        static readonly Dictionary<string, Pic> pics = new Dictionary<string, Pic>
        {
            { "dust", C("LunesSaturnes_Diffuse", 0.9f, 0.055f, 0.12f, 0.06f, 11) },
            { "regolith", C("Moon_Diffuse", 0.8f, 0.075f, 0.3f, 0.06f, 7) }, { "regolith_n", N("Moon_Normal", "Moon_Diffuse", 0.9f, 7) },
            { "stones", C("Pluton_Diffuse", 0.8f, 0.09f, 0.3f, 0.08f, 23) }, { "stones_n", N("Pluton_Normal", "Pluton_Diffuse", 0.8f, 23) },
            { "gravel", C("gravel00", 0.85f, 0.085f, 0.3f, 0.08f, 31) }, { "gravel_n", N("gravel01", "gravel00", 0.9f, 31) },
            { "debris", C("Deimos_Diffuse", 0.8f, 0.10f, 0.45f, 0.08f, 41) }, { "debris_n", N("Deimos_Normal", "Deimos_Diffuse", 0.8f, 41) },
            { "cracked", C("Phobos_Diffuse", 0.8f, 0.09f, 0.4f, 0.10f, 53) }, { "cracked_n", N("Phobos_Normal", "Phobos_Diffuse", 0.9f, 53) },
            { "crust", C("Io_Diffuse", 0.7f, 0.10f, 0.3f, 0.12f, 61) }, { "crust_n", N("Io_Normal", "Io_Diffuse", 0.8f, 61) },
            { "ice", C("Encelade_Diffuse", 0.85f, 0.07f, 0.35f, 0.45f, 71) }, { "ice_n", N("Encelade_Normal", "Encelade_Diffuse", 1.2f, 71) },
            { "oldice", C("Europe_Diffuse", 0.85f, 0.09f, 0.3f, 0.30f, 83) },
            { "mud", C("Venus_Diffuse", 0.9f, 0.095f, 0.3f, 0.08f, 97) }, { "mud_n", N("Venus_Normal", "Venus_Diffuse", 0.9f, 97) },
            { "rock", C("Rock00", 0.6f, 0.11f, 0.2f, 0.10f, 101) }, { "rock_n", N("Rock001", "Rock00", 1.1f, 101) },
        };
        // low (dust, sand, snow), middle, high (rocky) pictures, the normal map, for each SurfaceKC look and its variants
        static readonly string[][][] kinds =
        {
            new[] { new[] { "dust", "regolith", "stones", "regolith_n" }, new[] { "regolith", "stones", "gravel", "stones_n" } },      // airless
            new[] { new[] { "dust", "debris", "stones", "debris_n" }, new[] { "dust", "gravel", "debris", "gravel_n" }, new[] { "dust", "mud", "debris", "mud_n" } },   // dry, air
            new[] { new[] { "dust", "gravel", "stones", "gravel_n" } },                                                              // living
            new[] { new[] { "dust", "ice", "oldice", "ice_n" }, new[] { "ice", "oldice", "cracked", "ice_n" } },                      // ice
            new[] { new[] { "crust", "cracked", "stones", "cracked_n" }, new[] { "mud", "crust", "cracked", "crust_n" } },            // lava
            new[] { new[] { "dust", "mud", "gravel", "mud_n" }, new[] { "dust", "gravel", "stones", "gravel_n" } },                   // haze
        };
        class Job { public CelestialBody cb; public PQS pqs; public KCPlanets.Body b; public string[] set; public bool done, off; public readonly HashSet<int> put = new HashSet<int>(), graded = new HashSet<int>(); }
        static readonly List<Job> jobs = new List<Job>();
        static int size, busy; static bool told; static float next;
        static string Dir { get { return Path.Combine(KSPUtil.ApplicationRootPath, "GameData/RealSolarSystem/Terrain/PluginData"); } }

        /// <summary>A material this class can dress (KSP's zooming ground shader, or a rendering mod's version of it).</summary>
        public static bool Fits(Material m) { return m != null && m.HasProperty("_midTex") && m.HasProperty("_factor") && m.HasProperty("_steepTex"); }

        /// <summary>This body's ground materials get the pictures of its kind of world as soon as they are made.</summary>
        public static void Dress(CelestialBody cb, PQS pqs, KCPlanets.Body b)
        {
            if (size == 0)
            {
                int v = SystemInfo.graphicsMemorySize; size = v >= 5500 ? 4096 : v >= 2500 ? 2048 : 1024; float f;
                foreach (ConfigNode n in KCSet.Nodes()) if (float.TryParse(n.GetValue("kcGroundPictureSize") ?? "", System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out f) && f > 0) size = Mathf.ClosestPowerOfTwo((int)Mathf.Clamp(f, 512, 4096));
            }
            jobs.RemoveAll(j => j.cb == cb);
            int look = Mathf.Clamp((int)b.sp[KerbalCosmos.KCTerrain.I_look], 0, kinds.Length - 1); string[][] v2 = kinds[look];
            var job = new Job { cb = cb, pqs = pqs, b = b, set = v2[Mathf.Abs((int)(b.seed * 13f)) % v2.Length] };
            jobs.Add(job); Apply(job);
            foreach (string k in job.set) Want(k);
            Want("rock"); Want("rock_n");
        }
        // KSP makes a new copy of the material whenever it sets the sphere up (one per quality level to copy from): each gets the same
        static void Apply(Job j)
        {
            if (j.pqs == null || j.off) return; PQS q = j.pqs;
            foreach (Material m in new[] { q.surfaceMaterial, q.fallbackMaterial, q.lowQualitySurfaceMaterial, q.mediumQualitySurfaceMaterial, q.highQualitySurfaceMaterial, q.ultraQualitySurfaceMaterial })
            {
                if (m == null || !Fits(m)) continue; int id = m.GetInstanceID();
                if (j.graded.Add(id)) Grade(m, j.b);
                if (j.done && j.put.Add(id)) Put(m, j.set, j.b);
            }
        }
        static void Want(string k) { Pic p = pics[k]; if (p.state == 0) { p.state = 1; Pump(); } }

        // one picture at a time, each on all spare cores
        static void Pump()
        {
            if (busy != 0) return; string next = null;
            foreach (Job j in jobs) if (!j.done) { foreach (string k in j.set) if (pics[k].state == 1) { next = k; break; } if (next != null) break; }
            if (next == null) foreach (KeyValuePair<string, Pic> kv in pics) if (kv.Value.state == 1) { next = kv.Key; break; }
            if (next == null) return;
            Pic p = pics[next]; busy = 1; int N = size, th = KCCloudMaps.Threads; string dir = Dir;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                try
                {
                    int src = Math.Min(2048, N / 2);
                    Pic g = p; if (p.nrm) foreach (Pic q in pics.Values) if (!q.nrm && q.file == p.guide) g = q;
                    KCGroundGen.Img guide = KCGroundGen.Load(Path.Combine(dir, g.file + ".dds"), src); KCGroundGen.Grade(guide, g.flat, g.std, g.chroma, g.smooth);
                    KCGroundGen.Img s = p.nrm ? KCGroundGen.Load(Path.Combine(dir, p.file + ".dds"), src) : guide;
                    byte[] px = KCGroundGen.Grow(s, guide, N, 8, p.seed, p.nrm, p.bump, p.nrm ? 0f : 0.10f, th);
                    p.data = KCBlocks.BC3(px, N, N, true, th); p.size = N; p.state = 2;
                    Debug.Log("[KerbalCosmos.Ground] " + p.file + " " + N + " px: " + sw.ElapsedMilliseconds + " ms");
                }
                catch (Exception e) { p.state = 4; Debug.LogWarning("[KerbalCosmos.Ground] " + p.file + ": " + e.Message); }
                finally { Interlocked.Exchange(ref busy, 0); }
            });
        }

        /// <summary>Main thread, every frame: uploads one finished picture, dresses materials whose pictures are all there.</summary>
        public static void Tick()
        {
            if (jobs.Count == 0) return;
            foreach (Pic p in pics.Values)
                if (p.state == 2)
                {
                    try
                    {
                        // KSP's shader folds the coordinates tile by tile, and where they jump the graphics card takes the smallest size there is
                        // of the picture: with all of them that is its mean colour, a line along every tile. The smallest size here is still a picture
                        // (a normal map has all its sizes, down to a level one: a chance slope out of a small picture made a dashed line of dark or bright strokes there)
                        int mips = Math.Max(1, (int)Math.Round(Math.Log(p.size / (p.nrm ? 4.0 : 64.0), 2)) + 1); long need = 0; for (int k = 0, w = p.size; k < mips; k++, w /= 2) need += (long)w * w; if (p.data.Length != need) Array.Resize(ref p.data, (int)need);
                        var t = new Texture2D(p.size, p.size, TextureFormat.DXT5, mips, p.nrm) { wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Trilinear, anisoLevel = 8, name = "KC ground " + p.file };
                        t.LoadRawTextureData(p.data); t.Apply(false, true); p.tex = t; p.state = 3; soft = -1;
                    }
                    catch (Exception e) { p.state = 4; Debug.LogWarning("[KerbalCosmos.Ground] " + p.file + ": " + e.Message); }
                    p.data = null; break;
                }
            Pump();
            bool look = Time.unscaledTime > next; if (look) next = Time.unscaledTime + 0.5f;
            for (int i = 0; i < jobs.Count; i++)
            {
                Job j = jobs[i]; if (j.done) { if (look) Apply(j); continue; }
                bool all = true, bad = false; foreach (string k in j.set) { if (pics[k].state == 4) bad = true; else if (pics[k].state != 3) all = false; }
                if (!all) continue;
                foreach (string k in new[] { "rock", "rock_n" }) if (pics[k].state < 3) all = false;
                if (!all) continue;
                j.done = true;
                if (bad) { if (!told) { told = true; Debug.LogWarning("[KerbalCosmos.Ground] Real Solar System's ground pictures were not found: the ground keeps its own"); } j.off = true; continue; }
                Apply(j);
            }
        }

        // KSP's shader shows the same picture at every size: gravel under your feet, and from a hundred kilometres up the same gravel with stones as
        // large as towns. The higher one is, the softer the pictures get, until the land's own colours and slopes are what one sees.
        static float soft = -1;
        public static void Height(double h)
        {
            float b = Mathf.Clamp(0.85f * Mathf.Log10(Mathf.Max(1f, (float)h / 40f)), 0f, 2.6f); if (Mathf.Abs(b - soft) < 0.04f) return; soft = b;
            foreach (Pic p in pics.Values) if (p.tex != null) p.tex.mipMapBias = b; foreach (Texture2D t in tinted.Values) if (t != null) t.mipMapBias = b;
        }
        const float TILE = 4f;                                                                   // metres of ground on a picture, right at your feet
        // KSP's own shader reads position * 1e-5 * tiling / zoom, the one the Deferred mod puts in its place position * 2e-5 * tiling / zoom;
        // it also mixes 20 % of the plain ground colour into the picture
        static bool Replaced(Material m) { return !m.HasProperty("_factorBlendWidth"); }
        static void Set(Material m, string n, float v) { if (m.HasProperty(n)) m.SetFloat(n, v); }
        static void Tex(Material m, string n, Texture t) { if (m.HasProperty(n)) m.SetTexture(n, t); }
        static void Grade(Material m, KCPlanets.Body b)
        {
            Set(m, "_saturation", 1f); Set(m, "_contrast", 1f); if (m.HasProperty("_tintColor")) m.SetColor("_tintColor", new Color(0, 0, 0, 0));
            if (m.HasProperty("_specularColor")) m.SetColor("_specularColor", new Color(0, 0, 0, 0));
        }
        static void Put(Material m, string[] set, KCPlanets.Body b)
        {
            bool dfr = Replaced(m); float unit = (dfr ? 50000f : 100000f) / TILE;
            Tex(m, "_lowTex", pics[set[0]].tex); Tex(m, "_midTex", pics[set[1]].tex); Tex(m, "_highTex", pics[set[2]].tex); Tex(m, "_midBumpMap", pics[set[3]].tex);
            Tex(m, "_lowBumpMap", pics[set[3]].tex); Tex(m, "_highBumpMap", pics[set[3]].tex);
            Set(m, "_lowTiling", unit); Set(m, "_midTiling", unit); Set(m, "_highTiling", unit); Set(m, "_midBumpTiling", unit); Set(m, "_lowBumpTiling", unit); Set(m, "_highBumpTiling", unit);
            // each zoom level is four times the last and fades into the next over its whole range: a picture never spans less than
            // about a third of the view, so no tile is ever seen twice side by side
            Set(m, "_factor", 4f); Set(m, "_factorBlendWidth", 0.25f); Set(m, "_factorRotation", 90f);        // (right angles: KCGroundSnap.LateUpdate)
            // vertex alpha is the material (SurfaceKC): dust below 0.15-0.4, rock above 0.6-0.88
            Set(m, "_lowStart", 0.12f); Set(m, "_lowEnd", 0.42f); Set(m, "_highStart", 0.58f); Set(m, "_highEnd", 0.88f);
            // pictures have a mean of one half: this brings the ground to exactly its colour in the orbit map
            Set(m, "_albedoBrightness", dfr ? 1.64f : 1.95f);
            // cliffs. KSP's own shader lays the rock picture on them as it is (not tinted, tiled by latitude and longitude): it gets
            // a copy in the planet's rock colour
            Set(m, "_steepPower", 3f); Set(m, "_steepTexStart", 0f); Set(m, "_steepTexEnd", 150000f);
            if (dfr) { Set(m, "_steepTiling", unit * 0.5f); Tex(m, "_steepTex", pics["rock"].tex); }
            else { Set(m, "_steepNearTiling", 5000f); Set(m, "_steepTiling", 2500f); Tex(m, "_steepTex", Tinted(b)); }
            Tex(m, "_steepBumpMap", pics["rock_n"].tex);
            foreach (string k in new[] { "LOW_TEXTURING", "HIGH_TEXTURING", "STEEP_TEXTURING" }) { m.DisableKeyword(k + "_OFF"); m.EnableKeyword(k + "_ON"); }
            Grade(m, b);
        }

        static readonly Dictionary<KCPlanets.Body, Texture2D> tinted = new Dictionary<KCPlanets.Body, Texture2D>();
        static KCGroundGen.Img steep;
        static Texture Tinted(KCPlanets.Body b)
        {
            Texture2D t; if (tinted.TryGetValue(b, out t) && t != null) return t;
            try
            {
                if (steep == null) { Pic p = pics["rock"]; steep = KCGroundGen.Load(Path.Combine(Dir, p.file + ".dds"), 512); KCGroundGen.Grade(steep, p.flat, p.std, 0f, 0.05f); }
                float[] q = b.sp; Color c = new Color((q[KerbalCosmos.KCTerrain.I_hiR] + q[KerbalCosmos.KCTerrain.I_dkR]) * 0.5f, (q[KerbalCosmos.KCTerrain.I_hiG] + q[KerbalCosmos.KCTerrain.I_dkG]) * 0.5f, (q[KerbalCosmos.KCTerrain.I_hiB] + q[KerbalCosmos.KCTerrain.I_dkB]) * 0.5f);
                KCGroundMod.Lit(ref c.r, ref c.g, ref c.b, 1f); var px = new Color32[steep.w * steep.h]; int mips = Math.Max(1, (int)Math.Round(Math.Log(steep.w / 32.0, 2)) + 1);
                for (int i = 0; i < px.Length; i++) { float v = steep.px[i * 4]; px[i] = new Color32((byte)Mathf.Min(255f, v * c.r), (byte)Mathf.Min(255f, v * c.g), (byte)Mathf.Min(255f, v * c.b), 12); }
                t = new Texture2D(steep.w, steep.h, TextureFormat.RGBA32, mips, false) { wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Trilinear, anisoLevel = 4, name = "KC cliffs " + b.name };
                t.SetPixels32(px); t.Apply(true, false); t.Compress(false); t.Apply(false, true); tinted[b] = t; soft = -1; return t;
            }
            catch (Exception e) { Debug.LogWarning("[KerbalCosmos.Ground] cliffs: " + e.Message); return pics["rock"].tex; }
        }
        /// <summary>A new system: forget the last one's bodies (the pictures stay). Its own are dressed by then: they stay too (all of them went, and
        /// the ground kept the pictures and the grey of the KSP moon it was copied from: another colour than the planet's globe).</summary>
        public static void Forget(ICollection<KCPlanets.Body> stay)
        {
            jobs.RemoveAll(j => !stay.Contains(j.b)); foreach (KCPlanets.Body b in new List<KCPlanets.Body>(tinted.Keys)) if (!stay.Contains(b)) { if (tinted[b] != null) UnityEngine.Object.Destroy(tinted[b]); tinted.Remove(b); }
        }
    }
}
