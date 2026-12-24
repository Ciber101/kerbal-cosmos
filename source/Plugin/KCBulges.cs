// KerbalCosmos: elliptical galaxies and spiral bulges as glowing ellipsoids (kc_galaxy_bulge.hlsl), rendered natively.
// A unit sphere scaled to the galaxy (a = b = catalog radius, c = a (1 - n/10) for type En, oriented by the catalog axes),
// drawn from its far side; the shader integrates a two-Plummer star density along each line of sight.
// Surface brightness does not depend on the distance (from inside it is the light of what lies ahead); while the galaxy is
// small it follows the light curve of its point (KCGalaxyPoints.Match); redshift reddens and dims far ones.
using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace KerbalCosmos
{
    public static class KCBulges
    {
        public static bool Active { get { return ok; } }
        static bool ok; static int prog = -1, vb = -1, ib = -1, nIdx;
        static int[] ell; static float[] flat;
        static readonly float[] cb = new float[24];

        public static bool IsElliptical(int i)
        {
            if (i < 0 || KCCatalog.DKind[i] > 1) return false;
            string t = KCCatalog.DTypeIdx[i] >= 0 ? KCCatalog.DStrings[KCCatalog.DTypeIdx[i]].Trim() : "";
            return t.StartsWith("E") || t.StartsWith("dE") || t.StartsWith("dSph");
        }
        static float Flattening(string t)
        {
            if (t.StartsWith("E") && t.Length > 1 && char.IsDigit(t[1])) return 1f - (t[1] - '0') / 10f;
            if (t.StartsWith("dSph")) return 0.75f;
            if (t.StartsWith("dE")) return 0.7f;
            return 0.85f;
        }

        /// <summary>A unit sphere of triangles on the GPU.</summary>
        public static void Sphere(int NLAT, int NLON, out int vb, out int ib, out int nIdx)
        {
            var v = new List<float>(); var idx = new List<uint>();
            for (int a = 0; a <= NLAT; a++)
            {
                double th = Math.PI * a / NLAT;
                for (int b = 0; b <= NLON; b++) { double ph = 2 * Math.PI * b / NLON; v.Add((float)(Math.Sin(th) * Math.Cos(ph))); v.Add((float)(Math.Sin(th) * Math.Sin(ph))); v.Add((float)Math.Cos(th)); }
            }
            for (int a = 0; a < NLAT; a++) for (int b = 0; b < NLON; b++) { uint p = (uint)(a * (NLON + 1) + b), q = p + (uint)NLON + 1; idx.Add(p); idx.Add(q); idx.Add(p + 1); idx.Add(p + 1); idx.Add(q); idx.Add(q + 1); }
            int nv = v.Count / 3; nIdx = idx.Count; vb = KCR.KCR_CreateVB(12, nv); ib = KCR.KCR_CreateIB(nIdx); if (vb < 0 || ib < 0) return;
            var bytes = new byte[nv * 12]; Buffer.BlockCopy(v.ToArray(), 0, bytes, 0, bytes.Length); KCR.KCR_UploadVB(vb, bytes, nv); KCR.KCR_UploadIB(ib, idx.ToArray(), nIdx);
        }

        public static void Init(string dir)
        {
            try
            {
                string sf = Path.Combine(dir, "Shaders/kc_galaxy_bulge.hlsl");
                if (!File.Exists(sf)) { Debug.Log("[KerbalCosmos.KCBulges] shader missing: ellipticals stay points"); return; }
                prog = KCR.KCR_CreateProgram("kc_galaxy_bulge", File.ReadAllText(sf), "3", 0);
                if (prog < 0) { Debug.LogWarning("[KerbalCosmos.KCBulges] " + KCR.LastError()); return; }
                Sphere(24, 48, out vb, out ib, out nIdx); if (vb < 0 || ib < 0) { Debug.LogWarning("[KerbalCosmos.KCBulges] buffers: " + KCR.LastError()); return; }
                var list = new List<int>(); var fl = new List<float>();
                for (int i = 0; i < KCCatalog.DsoCount; i++)
                {
                    if (i == KCCatalog.MilkyWay || !IsElliptical(i) || !(KCCatalog.DRadius[i] > 0) || KCCatalog.DAbsMag[i] > 90) continue;
                    list.Add(i); fl.Add(Flattening(KCCatalog.DStrings[KCCatalog.DTypeIdx[i]].Trim()));
                }
                ell = list.ToArray(); flat = fl.ToArray();
                ok = true;
                Debug.Log("[KerbalCosmos.KCBulges] elliptical galaxies ready: " + ell.Length + " catalog ellipticals");
            }
            catch (Exception e) { Debug.LogWarning("[KerbalCosmos.KCBulges] init failed: " + e.Message); ok = false; }
        }

        // one bulge to draw: an elliptical (whole galaxy) or a spiral model's bulge (preset Radius / bParticleColor)
        // share of the galaxy's light in this glow: a spiral's bulge holds a small part (its disc is the particle model),
        // an elliptical all of it (dimmed: the eye sees their wide faint halo as much darker than its core)
        public static float SpiralBulgeShare = 0.12f, EllipticalShare = 0.45f;
        struct Cand { public int dso; public double d, rpx, a, c; public Vector3d C, X, Y, Z; public Vector3 col; public float share, fade; }
        static readonly List<Cand> cands = new List<Cand>();
        static readonly List<KCGalaxies.BulgeInfo> spiral = new List<KCGalaxies.BulgeInfo>();
        static void Frame(int i, out Vector3d X, out Vector3d Y, out Vector3d Z)
        {
            KCTime.Axes(i, out X, out Y); if (X.sqrMagnitude < 1e-12 || Y.sqrMagnitude < 1e-12) { X = new Vector3d(1, 0, 0); Y = new Vector3d(0, 1, 0); }
            X = X.normalized; Y = (Y - X * Vector3d.Dot(X, Y)).normalized; Z = Vector3d.Cross(X, Y).normalized;
        }
        static void AddElliptical(int i, float fl, Vector3d cam, float spriteScale)
        {
            if (KCGalaxies.DrawsNatively(i)) return;
            double dx = KCCatalog.DX[i] - cam.x, dy = KCCatalog.DY[i] - cam.y, dz = KCCatalog.DZ[i] - cam.z;
            double d = Math.Sqrt(dx * dx + dy * dy + dz * dz), rpx = KCCatalog.DRadius[i] / Math.Max(d, 1e-9) * spriteScale; float hand = KCGalaxyPoints.Hand(rpx);
            if (hand <= 0) return;
            Vector3d X, Y, Z; Frame(i, out X, out Y, out Z);
            cands.Add(new Cand { dso = i, d = d, rpx = rpx, a = KCCatalog.DRadius[i], c = KCCatalog.DRadius[i] * fl, C = KCCatalog.DsoStill(i), X = X, Y = Y, Z = Z, col = new Vector3(1f, 0.84f, 0.66f), share = EllipticalShare, fade = hand * KCGalaxyPoints.Match(i, rpx, 0.93 * EllipticalShare * KCGalaxies.BulgeGain * KCGalaxyPoints.PointLight(i, KCCatalog.DRadius[i])) });
        }
        public static void Record(Matrix4x4 MR, Matrix4x4 P, Vector3d cam, float spriteScale, float exposure, float E)
        {
            if (!ok) return;
            cands.Clear();
            for (int k = 0; k < ell.Length; k++) AddElliptical(ell[k], flat[k], cam, spriteScale);
            if (KCCatalog.ProcSlotBase >= 0)
                for (int k = 0; k < KCCatalog.PROC_SLOTS; k++)
                {
                    int i = KCCatalog.ProcSlotBase + k;
                    if (KCCatalog.DKind[i] == 0 && IsElliptical(i)) AddElliptical(i, Flattening(KCCatalog.DStrings[KCCatalog.DTypeIdx[i]].Trim()), cam, spriteScale);
                }
            KCGalaxies.GetBulges(spiral, cam, spriteScale);
            foreach (var b in spiral)
            {
                double d = (b.C - cam).magnitude, rpx = b.a / Math.Max(d, 1e-9) * spriteScale; float fade = b.fade * Mathf.Clamp01((float)((rpx - 2.0) / 3.0));
                if (fade <= 0) continue;
                cands.Add(new Cand { dso = b.dso, d = d, rpx = rpx, a = b.a, c = b.c, C = b.C, X = b.X, Y = b.Y, Z = b.Z, col = b.col, share = SpiralBulgeShare, fade = fade });
            }
            if (cands.Count == 0) return;
            if (cands.Count > 64) { cands.Sort((a, b) => b.rpx.CompareTo(a.rpx)); cands.RemoveRange(64, cands.Count - 64); }
            foreach (Cand c in cands)
            {
                int i = c.dso;
                float h = (float)(c.d / 4.2e9);                                           // redshift z ~ d / Hubble distance
                float s = (float)(KCGalaxyPoints.PointLight(i, c.a) / ((1 + h) * (1 + h))) * exposure * KCGalaxies.BulgeGain * E * c.share * c.fade;
                if (!(s > 1e-5f)) continue;
                cb[20] = s * c.col.x; cb[21] = s * Mathf.Clamp01(1 - 0.8f * h) * c.col.y; cb[22] = s * Mathf.Clamp01(1 - 1.6f * h) * c.col.z; cb[23] = 1;
                Vector3d X = c.X, Y = c.Y, Z = c.Z; double a = c.a, cz = c.c;
                Vector3d rel = cam - c.C;
                cb[16] = (float)(-Vector3d.Dot(rel, X) / a); cb[17] = (float)(-Vector3d.Dot(rel, Y) / a); cb[18] = (float)(-Vector3d.Dot(rel, Z) / cz); cb[19] = 0;
                Matrix4x4 M = Matrix4x4.identity;
                M.m00 = (float)(X.x * a); M.m01 = (float)(Y.x * a); M.m02 = (float)(Z.x * cz);
                M.m10 = (float)(X.y * a); M.m11 = (float)(Y.y * a); M.m12 = (float)(Z.y * cz);
                M.m20 = (float)(X.z * a); M.m21 = (float)(Y.z * a); M.m22 = (float)(Z.z * cz);
                Matrix4x4 MV = MR * M;
                Vector3 tv = MR.MultiplyVector(new Vector3((float)-rel.x, (float)-rel.y, (float)-rel.z));
                MV.m03 = tv.x; MV.m13 = tv.y; MV.m23 = tv.z;
                Matrix4x4 Mvp = P * MV;
                for (int r = 0; r < 4; r++) for (int q = 0; q < 4; q++) cb[r * 4 + q] = Mvp[r, q];
                KCR.KCR_DrawIndexed(prog, vb, ib, 0, nIdx, KCR.BLEND_PREMUL, cb, cb.Length * 4, -1, -1, -1, -1, KCR.TARGET_HDR);
            }
        }
    }
}
