// KerbalCosmos: the rings of our giants. Each has a picture of its own, made from the planet's number: broad dense and faint zones, gaps
// that moons have swept, ringlets down to the finest line (ice giants: a few narrow dark ones). The same picture goes on the ring that
// KSP shows (Kopernicus' ring, KCProxies) and on the one our own sky draws from afar, so that nothing changes on arrival.
using System;
using System.Collections.Generic;
using UnityEngine;

namespace KerbalCosmos
{
    public static class KCRings
    {
        const int N = 2048, SLOTS = 6;
        static double H(ref ulong h) { h ^= h >> 33; h *= 0xff51afd7ed558ccdUL; h ^= h >> 33; h *= 0xc4ceb9fe1a85ec53UL; h ^= h >> 33; return (h >> 11) * (1.0 / 9007199254740992.0); }
        static double N1(double x, ulong s) { double f = Math.Floor(x), t = x - f; ulong a = (ulong)((long)f * 73856093L) ^ s, b = (ulong)(((long)f + 1) * 73856093L) ^ s; double p = H(ref a), q = H(ref b); t = t * t * (3 - 2 * t); return p + (q - p) * t; }
        static double Step(double a, double b, double x) { double t = Math.Max(0, Math.Min(1, (x - a) / (b - a))); return t * t * (3 - 2 * t); }
        /// <summary>From the inner edge (first texel) to the outer one: colour, and how dense (alpha).</summary>
        static byte[] Make(KCPlanets.Body b)
        {
            ulong h = (ulong)(b.seed * 7919317.0) ^ 0xD1B54A32D192ED03UL, s = h | 1; H(ref h); var o = new byte[N * 4]; bool thin = b.type == 4 && H(ref h) < 0.75;
            int zones = 4 + (int)(4 * H(ref h)); var edge = new double[zones + 1]; var dens = new double[zones]; for (int i = 1; i < zones; i++) edge[i] = (i + 0.75 * (H(ref h) - 0.5)) / zones; edge[zones] = 1;
            for (int i = 0; i < zones; i++) dens[i] = i == 0 ? 0.08 + 0.12 * H(ref h) : H(ref h) < 0.68 ? 0.62 + 0.36 * H(ref h) : 0.12 + 0.2 * H(ref h);
            int gaps = thin ? 0 : 1 + (int)(4 * H(ref h)), lets = 5 + (int)(8 * H(ref h)); var gc = new double[gaps]; var gw = new double[gaps]; for (int i = 0; i < gaps; i++) { gc[i] = i == 0 ? 0.52 + 0.25 * H(ref h) : 0.2 + 0.77 * H(ref h); gw[i] = i == 0 ? 0.012 + 0.02 * H(ref h) : 0.0015 + 0.005 * H(ref h); }
            var rc = new double[lets]; var rw = new double[lets]; var rd = new double[lets]; for (int i = 0; i < lets; i++) { rc[i] = 0.06 + 0.9 * H(ref h); rw[i] = 0.002 + 0.008 * H(ref h) * H(ref h); rd[i] = 0.35 + 0.6 * H(ref h); } rc[0] = 0.965; rd[0] = 0.95; rw[0] = 0.011;
            for (int k = 0; k < N; k++)
            {
                double u = (k + 0.5) / N, d, fine = 0, amp = 0.5, f = 34; for (int j = 0; j < 6; j++) { fine += amp * (N1(u * f + 11.3 * j, s + (ulong)j * 977) - 0.5) * 2; amp *= 0.78; f *= 2.13; }
                if (thin) { d = 0.035 * (0.5 + N1(u * 9, s)); for (int i = 0; i < lets; i++) { double q = (u - rc[i]) / rw[i]; d = Math.Max(d, rd[i] * Math.Exp(-q * q)); } d *= 1 + 0.15 * fine; }
                else
                {
                    int z = 0; while (z < zones - 1 && u > edge[z + 1]) z++; double w = 0.004 + 0.01 * N1(z * 3.3, s), below = z > 0 ? dens[z - 1] : 0; d = below + (dens[z] - below) * Step(edge[z] - 1e-6, edge[z] + w, u);
                    double faint = 1 - Step(0.2, 0.55, d); d *= 1 + fine * (0.22 + 0.55 * faint); d += faint * 0.5 * Step(0.72, 0.8, N1(u * 260, s + 5)) * dens[z];      // (in the faint parts single dense ringlets)
                    for (int i = 0; i < gaps; i++) { double q = Math.Abs(u - gc[i]) / gw[i]; d *= 0.03 + 0.97 * Step(0.75, 1.0, q); }
                }
                d *= Step(0, 0.006, u) * (1 - Step(0.994, 1, u)); d = Math.Max(0, Math.Min(0.985, d)); double lum = (thin ? 0.55 : 0.80) + 0.17 * Math.Min(1, d) + 0.05 * fine, warm = 0.10 + 0.10 * N1(u * 5, s + 9) + 0.04 * fine;
                o[4 * k] = B(lum); o[4 * k + 1] = B(lum * (1 - 0.45 * warm)); o[4 * k + 2] = B(lum * (1 - 1.15 * warm)); o[4 * k + 3] = B(d);
            }
            return o;
        }
        static byte B(double v) { return v <= 0 ? (byte)0 : v >= 1 ? (byte)255 : (byte)(v * 255 + 0.5); }

        /// <summary>The picture for KSP's ring: its u runs from the outer edge (0) to the inner one (1).</summary>
        public static Texture2D Picture(KCPlanets.Body b)
        {
            byte[] p = Make(b); const int R = 4; var px = new Color32[N * R]; for (int x = 0; x < N; x++) { int k = 4 * (N - 1 - x); var c = new Color32(p[k], p[k + 1], p[k + 2], p[k + 3]); for (int y = 0; y < R; y++) px[y * N + x] = c; }
            var t = new Texture2D(N, R, TextureFormat.RGBA32, true) { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Trilinear, anisoLevel = 8, name = "KC ring " + b.name }; t.SetPixels32(px); t.Apply(true, true); return t;
        }

        /// <summary>The ring's own colour over its picture: pale, a breath of the planet's.</summary>
        public static Color Tint(KCPlanets.Body b) { Color c = b.rc; float m = Mathf.Max(0.05f, Mathf.Max(c.r, Mathf.Max(c.g, c.b))); return Color.Lerp(Color.white, new Color(c.r / m, c.g / m, c.b / m), 0.5f); }

        static readonly int[] tex = new int[SLOTS]; static readonly KCPlanets.Body[] who = new KCPlanets.Body[SLOTS]; static readonly int[] used = new int[SLOTS]; static bool made, ok;
        /// <summary>Its texture in our renderer, or -1.</summary>
        public static int Tex(KCPlanets.Body b)
        {
            const int R = 4; if (!made) { made = true; ok = KCR.KCR_UpdateTexture2D != null; var zero = new byte[N * R * 4]; for (int i = 0; i < SLOTS && ok; i++) { tex[i] = KCR.KCR_CreateTexture2D(N, R, 0, zero, N * 4, 1); ok = tex[i] >= 0; } } if (!ok) return -1;
            int old = 0; for (int i = 0; i < SLOTS; i++) { if (who[i] == b) { used[i] = Time.frameCount; return tex[i]; } if (used[i] < used[old]) old = i; }
            byte[] p = Make(b), q = new byte[p.Length * R]; for (int y = 0; y < R; y++) Buffer.BlockCopy(p, 0, q, y * p.Length, p.Length); KCR.KCR_UpdateTexture2D(tex[old], q, N * 4, R); who[old] = b; used[old] = Time.frameCount; return tex[old];
        }
    }
}
