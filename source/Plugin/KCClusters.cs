// KerbalCosmos: star clusters and the nebulae that have no model of their own.
//  * A cluster is a cloud of stars (kc_star_point.hlsl), the same cloud for all of a kind, turned and sized for each: they come out one by
//    one when the view is zoomed in or comes near, as in a telescope. What stays too faint to be seen singly is a soft glow.
//  * Nebulae are gas in an ellipsoid (kc_nebula_glow.hlsl): shells of dying stars, torn remnants of exploded ones, hydrogen clouds.
// Everything moves with the Milky Way's turning (KCTime). A small one is never smaller than a few pixels and keeps its light.
using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace KerbalCosmos
{
    public static class KCClusters
    {
        public static bool Enabled = true; static bool ok; static int vbS = -1, ibS = -1, nIdx, vbGlob = -1, vbOpen = -1; static readonly int[] prog = { -1, -1, -1, -1 };     // globular, shell, remnant, cloud
        struct Obj { public int i; public byte kind; public float L, spin; public Vector3 col; }                                          // kind: 0 globular, 1 shell, 2 remnant, 3 cloud, 4 open cluster
        static Obj[] objs = new Obj[0];
        const int GLOB = 9000, OPEN = 260; const float MIN_PX = 2.2f;
        static readonly float[] cb = new float[24], sc = new float[660];

        public static void Init(string dir)
        {
            try
            {
                string f = Path.Combine(dir, "Shaders/kc_nebula_glow.hlsl"); if (!File.Exists(f)) return; string src = File.ReadAllText(f); string[] d = { "GLOBULAR", "SHELL", "REMNANT", "CLOUD" };
                for (int k = 0; k < 4; k++) { prog[k] = KCR.KCR_CreateProgram("kc_nebula_glow_" + d[k].ToLowerInvariant(), "#define " + d[k] + " 1\n" + src, "3", 0); if (prog[k] < 0) { Debug.LogWarning("[KerbalCosmos.KCClusters] " + KCR.LastError()); return; } }
                KCBulges.Sphere(20, 40, out vbS, out ibS, out nIdx); vbGlob = Cloud(GLOB, false); vbOpen = Cloud(OPEN, true); if (vbS < 0 || ibS < 0 || vbGlob < 0 || vbOpen < 0) return;
                var l = new List<Obj>();
                for (int i = 0; i < KCCatalog.DsoCount; i++)
                {
                    byte kd = KCCatalog.DKind[i]; if (kd < 2 || kd > 5 || kd == 4 || KCGalaxies.DrawsNatively(i)) continue; float M = KCCatalog.DAbsMag[i], R = KCCatalog.DRadius[i]; double from = KCCatalog.DsoBase(i).magnitude;
                    string t = KCCatalog.DTypeIdx[i] >= 0 ? KCCatalog.DStrings[KCCatalog.DTypeIdx[i]] : ""; var o = new Obj { i = i, spin = (float)((i * 0.61803398875) % 1.0) };
                    if (kd == 2) { if (from < 600 || !(R > 0)) continue; o.kind = 4; o.L = KCStars.Lum(M > 90 ? -4.5f : M); }                           // near ones: the catalog has their stars
                    else if (kd == 3) { o.kind = 0; o.L = KCStars.Lum(M > 90 ? -7f : M); o.col = new Vector3(1f, 0.90f, 0.74f); }
                    else { if (M > 90 || R > 500) continue; o.kind = t == "Planetary" ? (byte)1 : t == "SNR" ? (byte)2 : (byte)3; o.L = KCStars.Lum(M); o.col = Vector3.one; }
                    l.Add(o);
                }
                objs = l.ToArray(); ok = true; Debug.Log("[KerbalCosmos.KCClusters] " + objs.Length + " clusters and nebulae without a model of their own");
            }
            catch (Exception e) { Debug.LogWarning("[KerbalCosmos.KCClusters] init failed: " + e.Message); ok = false; }
        }
        static double Size(int i) { float r = KCCatalog.DRadius[i]; return r > 1e-3f ? r : KCCatalog.DKind[i] == 5 ? 0.05 : 5; }

        // The stars of a cluster of radius 1 and light 1: crowded to the middle, many faint ones for each bright one
        static int Cloud(int n, bool open)
        {
            var r = new System.Random(open ? 7 : 11); var b = new byte[n * KCStars.STRIDE]; var p = new Vector3d[n]; var m = new double[n]; double sum = 0;
            for (int k = 0; k < n; k++)
            {
                double a = open ? 0.35 : 0.13, u = r.NextDouble() * 0.96, q = a / Math.Sqrt(Math.Pow(Math.Max(1e-6, u), -2.0 / 3) - 1), z = 2 * r.NextDouble() - 1, h = 2 * Math.PI * r.NextDouble(), s = Math.Sqrt(1 - z * z); q = Math.Min(q, 1.1);
                p[k] = new Vector3d(q * s * Math.Cos(h), q * s * Math.Sin(h), q * z); double v = r.NextDouble();
                m[k] = open ? 5 + Math.Log10(Math.Max(1e-4, v)) / 0.32 : 4.2 + Math.Log10(Math.Max(1e-3, v)) / 0.42; sum += Math.Pow(10, -0.4 * m[k]);
            }
            double share = open ? 1 : 0.55;                                                       // the rest is the glow of the faint ones
            for (int k = 0; k < n; k++)
            {
                float T = open ? (m[k] < -1 && r.NextDouble() < 0.25 ? 4200f : (float)Math.Max(4500, 24000 * Math.Pow(10, -0.12 * (m[k] + 4)))) : m[k] < 0.8 ? (r.NextDouble() < 0.15 ? 9000f : (float)(4300 + 280 * m[k])) : (float)(5000 + 380 * (m[k] - 0.8));
                KCStars.Put(b, k, p[k].x, p[k].y, p[k].z, (float)(share * Math.Pow(10, -0.4 * m[k]) / sum), 0f, KCStars.StarColor(T));
            }
            int vb = KCR.KCR_CreateVB(KCStars.STRIDE, n); if (vb >= 0) KCR.KCR_UploadVB(vb, b, n); return vb;
        }

        /// <summary>After the galaxies, before the stars. star: the star pass's numbers, reused with each cluster's size and light.</summary>
        public static void Record(Matrix4x4 MR, Matrix4x4 P, Vector3d cam, float spriteScale, float coef, float E, float[] star, int pStream, float exposure)
        {
            if (!ok || !Enabled || !(E > 0)) return; KCTime.Motion h = KCTime.HomeNow; if (h.g.ok && (cam - h.g.C).magnitude > 40 * h.g.R) return; float sg = Mathf.Sqrt(star[50]); double cull = 0;
            for (int q = 0; q < objs.Length; q++)
            {
                int i = objs[q].i; Vector3d b = KCCatalog.DsoBase(i), C = h.still ? b - KCTime.Shift : h.Turn(b) - KCTime.Shift, rel = cam - C; double d = rel.magnitude, R = Size(i), px = R / Math.Max(d, 1e-9) * spriteScale; byte kind = objs[q].kind;
                if (px < (kind == 4 ? 6 : 0.02)) continue; if (d > 1.2 * R) { Vector3 v = MR.MultiplyVector(new Vector3((float)(-rel.x / d), (float)(-rel.y / d), (float)(-rel.z / d))); cull = Math.Min(1, R / d + 0.02); if (v.z > cull) continue; }
                double a = Math.Max(R, MIN_PX * d / spriteScale), L = coef * objs[q].L; if (kind != 4 && L / (d * d) < 0.003 && px < 4) continue;
                // a rotation of its own, carried round with the galaxy
                double w = 2 * Math.PI * objs[q].spin; Vector3d Z = new Vector3d(Math.Cos(w * 7) * 0.8, Math.Sin(w * 7) * 0.8, 0.6), X = Vector3d.Cross(Z, new Vector3d(0, 0, 1)).normalized, Y = Vector3d.Cross(Z, X); if (!h.still) { X = h.Turn(X); Y = h.Turn(Y); Z = h.Turn(Z); }
                if (kind != 4)
                {
                    // light of the glow for each pixel, held together so that a bright one is not a lamp and a faint one is still seen
                    double sb = L * 2 * Math.PI * sg * sg / (a * a * (double)spriteScale * spriteScale); if (kind == 0) sb *= 0.45; else if (px > 4) { double T = 0.12, k = Math.Min(1, (px - 4) / 8); sb = Math.Pow(sb, 1 - k) * Math.Pow(T * Math.Pow(Math.Max(1e-9, sb) / T, 0.35), k); }
                    float s = (float)(sb * exposure * (kind == 0 ? E : E * KCStars.Nebula)); if (s < 1e-6f) goto stars;
                    cb[20] = s * objs[q].col.x; cb[21] = s * objs[q].col.y; cb[22] = s * objs[q].col.z; cb[23] = (float)px; cb[16] = (float)(-Vector3d.Dot(rel, X) / a); cb[17] = (float)(-Vector3d.Dot(rel, Y) / a); cb[18] = (float)(-Vector3d.Dot(rel, Z) / a); cb[19] = objs[q].spin;
                    Matrix4x4 M = Matrix4x4.identity; M.m00 = (float)(X.x * a); M.m01 = (float)(Y.x * a); M.m02 = (float)(Z.x * a); M.m10 = (float)(X.y * a); M.m11 = (float)(Y.y * a); M.m12 = (float)(Z.y * a); M.m20 = (float)(X.z * a); M.m21 = (float)(Y.z * a); M.m22 = (float)(Z.z * a);
                    Matrix4x4 MV = MR * M; Vector3 tv = MR.MultiplyVector(new Vector3((float)-rel.x, (float)-rel.y, (float)-rel.z)); MV.m03 = tv.x; MV.m13 = tv.y; MV.m23 = tv.z; Matrix4x4 Mvp = P * MV; for (int r = 0; r < 4; r++) for (int c = 0; c < 4; c++) cb[r * 4 + c] = Mvp[r, c];
                    KCR.KCR_DrawIndexed(prog[kind], vbS, ibS, 0, nIdx, KCR.BLEND_ADD, cb, cb.Length * 4, -1, -1, -1, -1, KCR.TARGET_HDR);
                }
                stars:
                if ((kind != 0 && kind != 4) || px < 6) continue;
                // distances in radii of the cluster: so is the light
                Array.Copy(star, sc, 68); sc[48] = (float)(star[48] * objs[q].L / (R * R)); sc[55] = (float)(R / 0.02); sc[64] = 0; sc[65] = 0; for (int k = 16; k < 32; k++) sc[k] = 0;
                Matrix4x4 B = Matrix4x4.identity; B.m00 = (float)X.x; B.m01 = (float)Y.x; B.m02 = (float)Z.x; B.m10 = (float)X.y; B.m11 = (float)Y.y; B.m12 = (float)Z.y; B.m20 = (float)X.z; B.m21 = (float)Y.z; B.m22 = (float)Z.z; B = MR * B; for (int r = 0; r < 4; r++) for (int c = 0; c < 4; c++) sc[32 + r * 4 + c] = B[r, c];
                Vector3d e = new Vector3d(Vector3d.Dot(rel, X), Vector3d.Dot(rel, Y), Vector3d.Dot(rel, Z)) / R; float hx = (float)e.x, hy = (float)e.y, hz = (float)e.z; float f = Mathf.Clamp01((float)((px - 6) / 14)) / (1 + (float)px / 200);      // near: the eye does not let the crowd in the middle run into one white spot
                sc[132] = hx; sc[133] = hy; sc[134] = hz; sc[135] = 0; sc[132 + 256] = (float)(e.x - hx); sc[132 + 257] = (float)(e.y - hy); sc[132 + 258] = (float)(e.z - hz); sc[132 + 259] = f;
                KCR.KCR_Draw(pStream, kind == 0 ? vbGlob : vbOpen, 0, -1, KCR.TOPO_POINTS, KCR.BLEND_ADD, sc, (132 + 512) * 4, -1, -1, -1, -1, KCR.TARGET_HDR);
            }
        }
    }
}
