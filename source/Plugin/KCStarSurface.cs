// KerbalCosmos: star surfaces up close, once a star's disc is resolved.
// For the NEAR pass stars whose disc spans >= 1.5 px: a unit sphere scaled to the star's radius with kc_star_surface.hlsl
// (granulation, supergranulation, starspots, limb darkening, black-body colour). Sol is left to KSP.
using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace KerbalCosmos
{
    public static class KCStarSurface
    {
        static bool ok; static int prog = -1, vb = -1, ib = -1, nIdx;
        static readonly float[] cb = new float[48];
        public static float SurfaceBright = 14f;       // was 4: the disk came out darker than the glow around it (a dark 'eclipse' centre)          // HDR value at the disk centre (AgX white point 16.3)

        public static void Init(string dir)
        {
            try
            {
                string sf = Path.Combine(dir, "Shaders/kc_star_surface.hlsl");
                if (!File.Exists(sf)) { Debug.Log("[KerbalCosmos.KCStarSurface] shader missing: stars stay points"); return; }
                prog = KCR.KCR_CreateProgram("kc_star_surface", File.ReadAllText(sf), "3", 0);
                if (prog < 0) { Debug.LogWarning("[KerbalCosmos.KCStarSurface] " + KCR.LastError()); return; }
                const int NLAT = 48, NLON = 96;
                var v = new List<float>(); var idx = new List<uint>();
                for (int a = 0; a <= NLAT; a++)
                {
                    double th = Math.PI * a / NLAT;
                    for (int b = 0; b <= NLON; b++)
                    {
                        double ph = 2 * Math.PI * b / NLON;
                        v.Add((float)(Math.Sin(th) * Math.Cos(ph))); v.Add((float)(Math.Sin(th) * Math.Sin(ph))); v.Add((float)Math.Cos(th));
                    }
                }
                for (int a = 0; a < NLAT; a++)
                    for (int b = 0; b < NLON; b++)
                    {
                        uint p = (uint)(a * (NLON + 1) + b), q = p + NLON + 1;
                        idx.Add(p); idx.Add(q); idx.Add(p + 1); idx.Add(p + 1); idx.Add(q); idx.Add(q + 1);
                    }
                int nv = v.Count / 3; nIdx = idx.Count;
                vb = KCR.KCR_CreateVB(12, nv); ib = KCR.KCR_CreateIB(nIdx);
                if (vb < 0 || ib < 0) { Debug.LogWarning("[KerbalCosmos.KCStarSurface] buffers: " + KCR.LastError()); return; }
                var vbytes = new byte[nv * 12]; Buffer.BlockCopy(v.ToArray(), 0, vbytes, 0, vbytes.Length);
                KCR.KCR_UploadVB(vb, vbytes, nv); KCR.KCR_UploadIB(ib, idx.ToArray(), nIdx);
                ok = true;
                Debug.Log("[KerbalCosmos.KCStarSurface] star surfaces ready");
            }
            catch (Exception e) { Debug.LogWarning("[KerbalCosmos.KCStarSurface] init failed: " + e.Message); }
        }

        /// <summary>Draws the surfaces of the near stars (ids: see KCStars.StarPos).</summary>
        public static void Record(Matrix4x4 MR, Matrix4x4 P, Vector3d camPc, float spriteScale, int[] ids, int n, int nCat)
        {
            if (!ok) return;
            for (int k = 0; k < n; k++)
            {
                int id = ids[k];
                if (id == KCCatalog.SolIndex) continue;                                   // KSP's own Sun
                if (KCStars.KindOf(id) >= 4) continue;                              // neutron stars, black holes
                double x, y, z, R = KCStars.RadiusOf(id), M = KCStars.MassOf(id); float T = (float)KCStars.TeffOf(id);
                KCStars.StarPos(id, out x, out y, out z);
                double Rpc = R / KCCatalog.PC;
                Vector3d rel = new Vector3d(x - camPc.x, y - camPc.y, z - camPc.z);
                double d = rel.magnitude;
                if (!(Rpc > 0)) continue;
                // the camera cannot enter a star; held just above its surface
                if (d < 1.002 * Rpc && KCCam.PushOutRel(KCCam.RelFromLocalPc(new Vector3d(x, y, z)), R * 1.002)) { rel = rel.normalized * (1.002 * Rpc); d = rel.magnitude; }
                if (d <= Rpc) continue;
                double rpx = Math.Atan(Rpc / d) * spriteScale;
                if (rpx < 1.5) continue;
                float fade = Mathf.Clamp01((float)((rpx - 1.5) / 1.5));
                // everything in units of the distance (perspective is scale free; keeps the matrices well conditioned)
                double s = 1.0 / d, a = Rpc * s;
                Vector3d t = rel * s;
                Matrix4x4 Mm = Matrix4x4.identity; Mm.m00 = (float)a; Mm.m11 = (float)a; Mm.m22 = (float)a;
                Matrix4x4 MV = MR * Mm;
                Vector3 tv = MR.MultiplyVector(new Vector3((float)t.x, (float)t.y, (float)t.z));
                MV.m03 = tv.x; MV.m13 = tv.y; MV.m23 = tv.z;
                Matrix4x4 Mvp = P * MV;
                for (int r = 0; r < 4; r++) for (int q = 0; q < 4; q++) cb[r * 4 + q] = Mvp[r, q];
                cb[16] = (float)(t.x / a); cb[17] = (float)(t.y / a); cb[18] = (float)(t.z / a);         cb[19] = Time.time;   // minus the camera position in unit-sphere coordinates
                cb[20] = T; cb[21] = 0; cb[22] = SurfaceBright * Adapt(rpx, T); cb[23] = fade;
                SurfParams(KCStars.KeyOf(id), T, R, M, cb, 28);
                Color32 c = KCStars.StarColor(T);
                float mx = Mathf.Max(1, Mathf.Max(c.r, Mathf.Max(c.g, c.b)));
                cb[24] = c.r / mx; cb[25] = c.g / mx; cb[26] = c.b / mx; cb[27] = 1;
                KCR.KCR_DrawIndexed(prog, vb, ib, 0, nIdx, KCR.BLEND_PREMUL, cb, cb.Length * 4, -1, -1, -1, -1, KCR.TARGET_HDR);
            }
        }

        /// <summary>The eye gets used to a star that fills the view: its surface shows structure and colour instead of plain white.</summary>
        static float Adapt(double rpx, float T) { float x = Mathf.Clamp01(((float)(rpx / Math.Max(1, Screen.height * 0.5)) - 0.1f) / 0.9f); x = x * x * (3 - 2 * x); return Mathf.Pow(Mathf.Lerp(0.15f, 0.55f, (T - 4000f) / 5500f), x); }

        // ---- photosphere parameters from the star's physics (kc_star_surface.hlsl)
        //   granules ~8 pressure scale heights across, H = k T / (mu m_H g), mu = 1.3 (the Sun: ~1000 km, ~650 per radius);
        //   granule contrast ~5 % in convective stars, gone above ~8000 K (radiative envelopes); lifetime ~8 min for 1000 km
        //   granules, longer for larger ones; spots only below 7000 K, in belts on Sun-like stars, anywhere on M dwarfs;
        //   quadratic limb darkening coefficients by temperature (V band, after Claret's tables: Sun u1 0.44, u2 0.24).
        static ulong rng;
        static double U() { rng ^= rng << 13; rng ^= rng >> 7; rng ^= rng << 17; return (rng >> 11) * (1.0 / 9007199254740992.0); }
        static double Lerp(double a, double b, double t) { return a + (b - a) * Math.Max(0, Math.Min(1, t)); }
        static void SurfParams(long id, float T, double Rm, double Msol, float[] o, int at)
        {
            rng = 0x9E3779B97F4A7C15UL ^ ((ulong)id * 0xBF58476D1CE4E5B9UL); if (rng == 0) rng = 1; U(); U();
            double g = 6.674e-11 * Math.Max(0.05, Msol) * 1.989e30 / Math.Max(1e3, Rm * Rm);
            double H = 1.380649e-23 * T / (1.3 * 1.6735e-27 * Math.Max(1e-4, g));            // m
            double size = 8 * H, cells = Math.Max(3, Math.Min(4000, Rm / size));
            bool giant = g < 30;                                                                // log g < 3.5 (cgs)
            double conv = 1 - Math.Max(0, Math.Min(1, (T - 6500) / 1500.0));
            double contrast = (giant ? 0.08 : 0.05) * conv;
            double life = 480 * Math.Max(0.3, size / 1.0e6);                                     // s
            o[at] = (float)(2 * U() - 1); o[at + 1] = (float)(2 * U() - 1); o[at + 2] = (float)(2 * U() - 1); o[at + 3] = (float)Math.Floor(U() * 8000000);
            o[at + 4] = (float)cells; o[at + 5] = (float)contrast; o[at + 6] = (float)(0.012 * conv); o[at + 7] = (float)(2 * Math.PI / life);
            double cover = 0, spotCells = 0, minL = 0, maxL = 0;
            if (T < 7000 && !giant)
            {
                double cool = Math.Max(0, Math.Min(1, (7000 - T) / 3500.0));
                cover = (0.01 + 0.07 * U()) * cool;
                spotCells = Math.Max(6, Math.Min(60, cells / (15 + 25 * U())));
                if (T < 4000) { minL = 0; maxL = 1.2; }                                         // M dwarfs: spots at any latitude
                else { minL = 0.06 + 0.08 * U(); maxL = 0.45 + 0.2 * U(); }
            }
            o[at + 8] = (float)cover; o[at + 9] = (float)spotCells; o[at + 10] = (float)minL; o[at + 11] = (float)maxL;
            double lt = Math.Log10(Math.Max(2000, Math.Min(40000, T)));
            double u1 = lt < 3.7613 ? Lerp(0.62, 0.44, (lt - 3.544) / 0.2173) : Lerp(0.44, 0.24, (lt - 3.7613) / 0.6397);
            double u2 = lt < 3.7613 ? Lerp(0.14, 0.24, (lt - 3.544) / 0.2173) : Lerp(0.24, 0.2, (lt - 3.7613) / 0.6397);
            o[at + 12] = (float)u1; o[at + 13] = (float)u2; o[at + 14] = 0.68f; o[at + 15] = 0.9f;
            o[at + 16] = 0; o[at + 17] = 0; o[at + 18] = 0; o[at + 19] = 0;
        }
    }
}
