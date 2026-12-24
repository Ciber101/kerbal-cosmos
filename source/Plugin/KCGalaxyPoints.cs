// KerbalCosmos - distant galaxies as points (kc_galaxy_point.hlsl).
//  * every catalog galaxy (~11k) is one point; the point fades out as the galaxy's own disc grows past 20 px (the model
//    takes over);
//  * dark adaptation: far from any big galaxy the eye (exposure) adapts to the dark: the galaxy brightness is multiplied by
//    1 / (B + 1 / MaxBoost), B = sum over the galaxies drawn as models of 0.012 R^2 / max(d^2, 2 R^2) (how much of the sky
//    their light fills), eased over a fraction of a second;
//  * procedural galaxies fill the universe beyond the catalogs: number densities from the Schechter luminosity function
//    (phi* 0.005 / Mpc^3, M* -20.8, alpha -1.25), arranged in a cosmic web of walls and filaments around voids ~25 Mpc
//    across (two ridged noise fields: their crests are walls, where both crest are filaments). Ten luminosity levels,
//    each generated out to where its brightest galaxies fade below the visibility limit.
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using UnityEngine;

namespace KerbalCosmos
{
    public static class KCGalaxyPoints
    {
        public static float AdaptSpeed = 10f, MaxBoostSetting = 2000f; public static bool DarkAdaptation = true, Procedural = true;
        public static float GalaxyBrightMin { get { return 124f * Mathf.Pow(10f, -0.4f * (KCStars.LimitMag + 0.17f)); } }
        static bool ok; static int prog = -1, vbCat = -1, nCat; static byte[] catBuf; static int[] catIdx; static float[] catLum, catRad; static Color32[] catCol; static Vector3d catOrigin = new Vector3d(double.NaN, 0, 0);
        const float StarFadeDuration = 0.5f;   // fade-in of newly generated blocks of galaxies
        static readonly float[] cb = new float[56];
        public static bool Active { get { return ok; } }
        public static float Boost = 1f; static double xCur = 1e6; static int boostFrame = -1;

        public static void Init(string dir)
        {
            try
            {
                foreach (ConfigNode n in KCSet.Nodes())
                {
                    bool b;
                    if (n.HasValue("kcGalaxyPoints") && bool.TryParse(n.GetValue("kcGalaxyPoints"), out b) && !b) return;
                    if (n.HasValue("kcProceduralGalaxies") && bool.TryParse(n.GetValue("kcProceduralGalaxies"), out b)) Procedural = b;
                    if (n.HasValue("kcDarkAdaptation") && bool.TryParse(n.GetValue("kcDarkAdaptation"), out b)) DarkAdaptation = b;
                }
                string path = Path.Combine(dir, "Shaders/kc_galaxy_point.hlsl");
                if (!File.Exists(path)) return;
                prog = KCR.KCR_CreateProgram("kc_galaxy_point", File.ReadAllText(path), "3,3,2,c", 1);
                if (prog < 0) { Debug.LogWarning("[KerbalCosmos.KCGalaxyPoints] shader: " + KCR.LastError()); return; }
                // catalog galaxies (uploaded relative to an origin near the camera: float precision far from Sol)
                int N = KCCatalog.DsoCount; var idx = new List<int>();
                for (int i = 0; i < N; i++)
                    if (KCCatalog.DKind[i] <= 1 && KCCatalog.DAbsMag[i] < 90) idx.Add(i);   // the Milky Way too: a point from far away (it fades out above 20 px, so never from inside)
                catIdx = idx.ToArray(); nCat = catIdx.Length; catBuf = new byte[Math.Max(1, nCat) * KCStars.STRIDE];
                catLum = new float[nCat]; catRad = new float[nCat]; catCol = new Color32[nCat];
                for (int q = 0; q < nCat; q++)
                {
                    int i = catIdx[q];
                    catLum[q] = Lum(KCCatalog.DAbsMag[i]); catRad[q] = (float)KCCatalog.DRadius[i];
                    catCol[q] = TypeColor(KCCatalog.DTypeIdx[i] >= 0 ? KCCatalog.DStrings[KCCatalog.DTypeIdx[i]] : "");
                }
                vbCat = KCR.KCR_CreateVB(KCStars.STRIDE, Math.Max(1, nCat));
                if (vbCat < 0) { Debug.LogWarning("[KerbalCosmos.KCGalaxyPoints] buffers: " + KCR.LastError()); return; }
                UploadCatalog();
                if (Procedural && !InitBins()) Procedural = false;
                ok = true;
                Debug.Log("[KerbalCosmos.KCGalaxyPoints] galaxy points ready: " + nCat + " catalog galaxies, procedural " + Procedural +
                          ", dark adaptation " + DarkAdaptation);
            }
            catch (Exception e) { Debug.LogWarning("[KerbalCosmos.KCGalaxyPoints] init failed: " + e.Message); ok = false; }
        }

        static float Lum(float absMag) { return (float)Math.Pow(10.0, 0.4 * (4.83 - absMag)); }

        // ---------------------------------------------------------------- one light curve for every galaxy, whatever draws it
        // By its apparent radius r (pixels). A tiny one is a point, as bright as the dark adapted view makes it. As it grows its light
        // stops rising (a small glow, not a lamp), until the surface brightness of its model takes over. Point and model have the
        // same light where one hands over to the other, so nothing flares up or goes out on the way in.
        const double POINT_LEVEL = 2, GLOW_PX = 16;      // light of a galaxy about to be resolved over its light without adaptation; px at 1080p
        static float scrH = 1080f, sprS = 935f, sigA = 3.26f, coefU = 124f;
        /// <summary>Apparent radius (pixels) from which the model alone is drawn; the point fades out over the last 28 % below it.</summary>
        public static float HandPx { get { return 11f * Mathf.Max(1f, scrH / 1080f); } }
        static double Smooth(double t) { t = t < 0 ? 0 : t > 1 ? 1 : t; return t * t * (3 - 2 * t); }
        /// <summary>How far the model has taken over from the point (0..1), the complement of the point's own fade.</summary>
        public static float Hand(double r) { double h = HandPx; return (float)Smooth((r - 0.72 * h) / (0.28 * h)); }
        /// <summary>Dust lanes of a small galaxy are thinner than a pixel: they only dim it, and come out as it grows.</summary>
        public static float Dust(double r) { return 0.3f + 0.7f * (float)Smooth(Math.Log(Math.Max(1, r / HandPx)) / Math.Log(8)); }
        /// <summary>Light of a galaxy's point without adaptation for each pixel^2 of its apparent radius squared.</summary>
        public static double PointLight(int dso, double R) { return coefU * Lum(KCCatalog.DAbsMag[dso]) * sigA / (R * R * (double)sprS * sprS); }
        /// <summary>What to multiply a model's light with: at the hand-over it has the light of the point it replaces, from four times
        /// that size on its own. natural: the model's light for each pixel^2 of r^2.</summary>
        public static float Match(int dso, double r, double natural)
        {
            if (!ok || !(natural > 0) || !(r > 0)) return 1f;
            double w = 1 - Smooth(Math.Log(r / HandPx) / Math.Log(4)); if (w <= 0) return 1f;
            double q = r / (GLOW_PX * Math.Max(1, scrH / 1080)), k = POINT_LEVEL / Math.Max(1f, Boost); q *= q;
            double want = PointLight(dso, KCCatalog.DRadius[dso]) * POINT_LEVEL * Math.Sqrt(1 + 1 / (q * q + k * k));
            return want > 0 ? (float)Math.Pow(Math.Max(1e-3, Math.Min(1e3, want / natural)), w) : 1f;
        }
        static void Put(byte[] b, int k, double x, double y, double z, float lum, float rad, Color32 c) { KCStars.Put(b, k, x, y, z, lum, rad, c); }
        static Color32 TypeColor(string t)
        {
            t = (t ?? "").Trim();
            if (t.StartsWith("E") || t.StartsWith("S0") || t.StartsWith("SB0")) return new Color32(255, 214, 170, 255);
            if (t.StartsWith("Sa") || t.StartsWith("SBa") || t.StartsWith("Sb") || t.StartsWith("SBb")) return new Color32(255, 230, 200, 255);
            if (t.StartsWith("S") || t.StartsWith("I")) return new Color32(214, 226, 255, 255);
            return new Color32(255, 236, 216, 255);
        }

        // ---------------------------------------------------------------- per frame
        public static void Record(Matrix4x4 MR, Matrix4x4 P, Vector3d camPc, float spriteScale, float H, float starCoef, float E, float exposure)
        {
            if (!ok) return;
            UpdateBoost(camPc);
            starCoef /= Math.Max(1e-6f, exposure);                                   // the exposure scales the image, not the cutoff
            if (Procedural) UpdateProcedural(camPc);   // uses coefNow of the previous frame
            if (Procedural && Time.realtimeSinceStartup >= nextSlots) { nextSlots = Time.realtimeSinceStartup + 0.5f; AssignSlots(camPc, spriteScale); }
            float link = KCStars.LinkScaleToScreenRes ? H / 1080f : 1f;
            float coef = starCoef;                                                   // galaxies follow the stars' photometry
            coefNow = Math.Max(coef, 20f);                                           // daylight sky fade must not empty the blocks
            for (int r = 0; r < 4; r++) for (int k = 0; k < 4; k++) cb[r * 4 + k] = P[r, k];
            float sg = KCStars.CoreSigmaPx * link;
            scrH = H; sprS = spriteScale; sigA = 2f * Mathf.PI * sg * sg; coefU = coef; float r0 = (float)GLOW_PX * Mathf.Max(1f, H / 1080f), kb = (float)POINT_LEVEL / Mathf.Max(1f, Boost);
            cb[32] = coef; PointCoef = coef * Boost; cb[33] = GalaxyBrightMin; cb[34] = sg * sg; cb[35] = Mathf.Pow(10f, 0.4f * KCStars.FadeMags);
            cb[36] = HandPx; cb[37] = 1f / spriteScale; cb[38] = exposure; cb[39] = 60f;
            cb[40] = kb * kb; cb[41] = 4.2e9f; cb[42] = 1f / (r0 * r0); cb[43] = (float)POINT_LEVEL;                     // Hubble distance c / H0 ~ 4.2 Gpc
            cb[44] = MR.m02; cb[45] = MR.m12; cb[46] = MR.m22; cb[47] = E;
            for (int r = 0; r < 4; r++) for (int k = 0; k < 4; k++) cb[16 + r * 4 + k] = MR[r, k];
            KCStars.PutCam(cb, 48, camPc);                                         // positions are split absolute: no re-basing. The camera is given in the frame the galaxies are counted in
            if (moves != KCFlow.Moves) { moves = KCFlow.Moves; UploadCatalog(); } cb[55] = 0;
            if (nCat > 0) { KCR.KCR_Draw(prog, vbCat, 0, -1, KCR.TOPO_POINTS, KCR.BLEND_ADD, cb, cb.Length * 4, -1, -1, -1, -1, KCR.TARGET_HDR); }
            if (!Procedural || bins == null) return;
            float now = Time.realtimeSinceStartup; cb[55] = (float)(KCTime.Years / 1e9);                       // their own ways: in the shader
            foreach (Bin bn in bins)
            {
                // each block cross-fades: the new set fades in while the previous one fades out
                float t = Mathf.Clamp01((now - bn.fadeStart) / StarFadeDuration);
                for (int q = 0; q < 2; q++)
                {
                    int k = q == 0 ? bn.cur : 1 - bn.cur; float w = q == 0 ? t : 1f - t;
                    if (bn.n[k] <= 0 || w <= 0.001f) continue;
                    cb[47] = E * w;
                    KCR.KCR_Draw(prog, bn.vb[k], 0, -1, KCR.TOPO_POINTS, KCR.BLEND_ADD, cb, cb.Length * 4, -1, -1, -1, -1, KCR.TARGET_HDR);
                }
            }
        }
        static int moves;
        static void UploadCatalog()
        {
            for (int q = 0; q < nCat; q++)
            {
                int i = catIdx[q];
                Put(catBuf, q, KCCatalog.DX[i], KCCatalog.DY[i], KCCatalog.DZ[i], catLum[q], catRad[q], catCol[q]);
            }
            KCR.KCR_UploadVB(vbCat, catBuf, nCat);
        }

        // ---- procedural galaxy slots
        static float nextSlots; static readonly ulong[] slotKey = new ulong[KCCatalog.PROC_SLOTS]; static readonly double[] slotScore = new double[KCCatalog.PROC_SLOTS];
        static readonly Dictionary<ulong, int> keySlot = new Dictionary<ulong, int>();
        static readonly List<NearG> top = new List<NearG>();
        // how far a made up galaxy has gone by now (only asked of those near enough for it to matter)
        static Vector3d Gone(Vector3d p, Vector3d cam) { double y = KCTime.Years; if (y < 1e5 || (p - cam).sqrMagnitude > 1e16) return Vector3d.zero; KCFlow.Sway s = KCFlow.At(p); return s != null ? s.At(y) : Vector3d.zero; }
        static void AssignSlots(Vector3d cam, float spriteScale)
        {
            if (bins == null || KCCatalog.ProcSlotBase < 0) return;
            top.Clear();
            foreach (Bin b in bins)
                for (int k = 0; k < b.nearMainN; k++)
                {
                    NearG g = b.nearMain[k]; double d = (g.p + Gone(g.p, cam) - cam).magnitude;
                    g.score = g.rad / Math.Max(d, 1);                                     // the nearest become real galaxies (named, clickable, hosts), even as points
                    top.Add(g);
                }
            top.Sort((x, y) => y.score.CompareTo(x.score));
            int keep = Math.Min(top.Count, KCCatalog.PROC_SLOTS * 3 / 4);
            var want = new HashSet<ulong>();
            for (int t = 0; t < keep; t++) want.Add(top[t].key);
            foreach (ulong pk in pinned) want.Add(pk);
            // free the slots nobody wants any more (far behind)
            for (int k = 0; k < KCCatalog.PROC_SLOTS; k++)
                if (slotKey[k] != 0 && !want.Contains(slotKey[k]))
                {
                    keySlot.Remove(slotKey[k]); slotKey[k] = 0; KCCatalog.ClearSlot(k);
                }
            int free = 0;
            for (int t = 0; t < keep; t++)
            {
                NearG g = top[t];
                if (keySlot.ContainsKey(g.key)) continue;
                while (free < KCCatalog.PROC_SLOTS && slotKey[free] != 0) free++;
                if (free >= KCCatalog.PROC_SLOTS) break;
                slotKey[free] = g.key; keySlot[g.key] = free; FillSlot(free, g);
            }
        }

        // dark adaptation: boost = 1 / (B + 1 / MaxBoost), B eased toward its target
        public static float BoostTarget = 1f, PointCoef = 0f; static double coefNow = 70;
        static void UpdateBoost(Vector3d cam)
        {
            if (Time.frameCount == boostFrame) return; boostFrame = Time.frameCount;
            if (!DarkAdaptation) { xCur = 1e6; Boost = BoostTarget = 1f; return; }
            double xT = XTarget(cam), K = 1.0 / MaxBoost;
            double a = 1.0 - Math.Exp(-Time.unscaledDeltaTime * AdaptSpeed);
            xCur += (xT - xCur) * a;
            Boost = (float)Math.Max(1.0, 1.0 / (xCur + K));
            BoostTarget = (float)Math.Max(1.0, 1.0 / (xT + K));
        }
        // how much of the sky the big galaxies' light fills
        static double XTarget(Vector3d cam)
        {
            double x = 0;
            int mw = KCCatalog.MilkyWay;
            if (mw >= 0) x += XTerm(KCCatalog.DX[mw] - cam.x, KCCatalog.DY[mw] - cam.y, KCCatalog.DZ[mw] - cam.z, KCCatalog.DRadius[mw]);
            for (int q = 0; q < nCat; q++)
            {
                int i = catIdx[q]; if (i == mw) continue;                                   // counted above
                x += XTerm(KCCatalog.DX[i] - cam.x, KCCatalog.DY[i] - cam.y, KCCatalog.DZ[i] - cam.z, catRad[q]);
            }
            if (KCCatalog.ProcSlotBase >= 0)
                for (int k = 0; k < KCCatalog.PROC_SLOTS; k++)
                {
                    int i = KCCatalog.ProcSlotBase + k; if (KCCatalog.DKind[i] != 0) continue;
                    x += XTerm(KCCatalog.DX[i] - cam.x, KCCatalog.DY[i] - cam.y, KCCatalog.DZ[i] - cam.z, KCCatalog.DRadius[i]);
                }
            return x;
        }
        static double XTerm(double dx, double dy, double dz, double R)
        {
            if (!(R > 0)) return 0;
            double d2 = dx * dx + dy * dy + dz * dz, r2 = R * R;
            if (d2 > 1e8 * r2) return 0;
            return 0.012 * r2 / Math.Max(d2, 2 * r2);
        }
        public static float MaxBoost { get { return MaxBoostSetting; } }

        // ---------------------------------------------------------------- procedural galaxies (background threads)
        // One block per luminosity level. A level is generated out to the distance where its brightest galaxies fall below
        // GalaxyBrightMin at the current target boost (x 1.15 margin, capped at the cosmological horizon; the shader decides
        // what shows) and regenerated after the camera moved 20% of that reach or the reach grew. Cells have a fixed size per
        // level, so a regenerated block reproduces the same galaxies.
        class Bin
        {
            public int level; public double Mlo, Mhi, Lb, Rmax, dens, cell, cdfLo, cdfHi; public int cap;
            public readonly int[] vb = { -1, -1 }, n = { 0, 0 }; public int cur;
            public readonly Vector3d[] origin = { Vector3d.zero, Vector3d.zero }; public float fadeStart = -10f;
            public Vector3d gen = new Vector3d(double.NaN, 0, 0); public double genR; public byte[] buf, pick; public int pickN;
            public volatile bool busy, done; public int jobN; public Vector3d jobOrigin;
            public volatile bool nearDone; public Vector3d nearAt; public double nearTo = -1; public float nextNear;
            public readonly NearG[] near = new NearG[NEAR_PER_BIN], nearMain = new NearG[NEAR_PER_BIN]; public int nearN, nearMainN;
        }
        // the procedural galaxies largest in the sky from where a block was made: they become catalog slots (models,
        // bulges, host stars, picking)
        static void FillSlot(int slot, NearG g)
        {
            ulong h = g.key; double r1 = (h >> 11) * (1.0 / 9007199254740992.0); h = h * 6364136223846793005UL + 1442695040888963407UL;
            double r2 = (h >> 11) * (1.0 / 9007199254740992.0); h = h * 6364136223846793005UL + 1442695040888963407UL;
            double r3 = (h >> 11) * (1.0 / 9007199254740992.0); h = h * 6364136223846793005UL + 1442695040888963407UL;
            double r4 = (h >> 11) * (1.0 / 9007199254740992.0);
            // type: early -> ellipticals E0..E7 / lenticulars, late -> spirals / barred / irregular
            int type;
            if (g.early) type = r1 < 0.65 ? (int)(r2 * 8) : 8;
            else { double c = r1; type = c < 0.15 ? 9 : c < 0.40 ? 10 : c < 0.60 ? 11 : c < 0.65 ? 12 : c < 0.80 ? 13 : c < 0.95 ? 14 : 15; }
            // orientation: a random disk plane
            double th = Math.Acos(2 * r3 - 1), ph = 2 * Math.PI * r4;
            Vector3d n = new Vector3d(Math.Sin(th) * Math.Cos(ph), Math.Sin(th) * Math.Sin(ph), Math.Cos(th));
            Vector3d u = Vector3d.Cross(n, Math.Abs(n.z) < 0.9 ? new Vector3d(0, 0, 1) : new Vector3d(1, 0, 0)).normalized;
            double rot = 2 * Math.PI * r2; Vector3d v0 = Vector3d.Cross(n, u);
            Vector3d U = u * Math.Cos(rot) + v0 * Math.Sin(rot), V = Vector3d.Cross(n, U);
            KCCatalog.SetSlot(slot, g.p, g.rad, g.M, new Vector3((float)U.x, (float)U.y, (float)U.z), new Vector3((float)V.x, (float)V.y, (float)V.z), type, GalName(g.key));
        }
        public static string GalName(ulong key) { return "RSG " + ((key >> 40) & 0xFFFF).ToString("X4") + "-" + ((key >> 20) & 0xFFFFF).ToString("X5") + "-" + (key & 0xFFFFF).ToString("X5"); }
        // positions as the GPU block stores them (hi + lo floats), so the key read back from a block matches the generated one
        static Vector3d Stored(double x, double y, double z)
        {
            float hx = (float)x, hy = (float)y, hz = (float)z;
            return new Vector3d((double)hx + (double)(float)(x - hx), (double)hy + (double)(float)(y - hy), (double)hz + (double)(float)(z - hz));
        }
        static ulong PosKey(Vector3d p)
        {
            ulong h = 1469598103934665603UL;
            foreach (double v in new[] { p.x, p.y, p.z }) { ulong b = (ulong)BitConverter.DoubleToInt64Bits(v); for (int k = 0; k < 8; k++) { h ^= (b >> (8 * k)) & 0xFF; h *= 1099511628211UL; } }
            return h == 0 ? 1 : h;
        }

        /// <summary>A procedural galaxy point under the cursor (every block shown, not only the slots).</summary>
        public struct PGal { public Vector3d p; public float L, rad; public bool early; public ulong key; public double ang, mag; }
        public static bool PickPoint(Vector3d camPc, Vector3d rayEq, double reach, out PGal best)
        {
            best = default(PGal); bool found = false; double bestS = double.MaxValue;
            if (!ok || !Procedural || bins == null) return false;
            double cosR = Math.Cos(reach);
            foreach (Bin b in bins)
            {
                byte[] buf = b.pick; int n = b.pickN;
                for (int q = 0; q < n; q++)
                {
                    int o = q * KCStars.STRIDE;
                    double x = (double)BitConverter.ToSingle(buf, o) + BitConverter.ToSingle(buf, o + 12);
                    double y = (double)BitConverter.ToSingle(buf, o + 4) + BitConverter.ToSingle(buf, o + 16);
                    double z = (double)BitConverter.ToSingle(buf, o + 8) + BitConverter.ToSingle(buf, o + 20);
                    Vector3d gone = Gone(new Vector3d(x, y, z), camPc); double dx = x + gone.x - camPc.x, dy = y + gone.y - camPc.y, dz = z + gone.z - camPc.z, d2 = dx * dx + dy * dy + dz * dz;
                    if (d2 <= 0) continue;
                    double d = Math.Sqrt(d2), dot = (dx * rayEq.x + dy * rayEq.y + dz * rayEq.z) / d;
                    if (dot < cosR) continue;
                    if (d < BitConverter.ToSingle(buf, o + 28)) continue;                        // the galaxy the camera is in: not a point from here
                    float L = BitConverter.ToSingle(buf, o + 24);
                    if (PointCoef * L / d2 < GalaxyBrightMin) continue;                     // not drawn (below the cutoff)
                    double ang = Math.Acos(Math.Min(1, dot)), m = 4.83 - 2.5 * Math.Log10(L) + 5 * Math.Log10(d / 10);
                    double sc = ang / reach * 10 + 0.5 * m;
                    if (sc < bestS)
                    {
                        bestS = sc; found = true;
                        best = new PGal { p = new Vector3d(x, y, z), L = L, rad = BitConverter.ToSingle(buf, o + 28), early = buf[o + 33] == 214, ang = ang, mag = m };
                        best.key = PosKey(best.p);
                    }
                }
            }
            return found;
        }
        /// <summary>Keep a selected slot galaxy in its slot.</summary>
        public static void PinSlot(int dso)
        {
            if (!KCCatalog.IsProcSlot(dso)) return;
            ulong k = slotKey[dso - KCCatalog.ProcSlotBase]; if (k == 0) return;
            pinned.Remove(k); pinned.Add(k); if (pinned.Count > 16) pinned.RemoveAt(0);
        }
        /// <summary>Make a picked procedural galaxy a slot (kept while selected): returns its DSO index.</summary>
        static readonly List<ulong> pinned = new List<ulong>();
        public static int Pin(PGal g)
        {
            if (KCCatalog.ProcSlotBase < 0) return -1;
            pinned.Remove(g.key); pinned.Add(g.key); if (pinned.Count > 16) pinned.RemoveAt(0);
            int slot;
            if (!keySlot.TryGetValue(g.key, out slot))
            {
                slot = -1;
                for (int k = 0; k < KCCatalog.PROC_SLOTS; k++) if (slotKey[k] == 0) { slot = k; break; }
                if (slot < 0) for (int k = 0; k < KCCatalog.PROC_SLOTS; k++) if (!pinned.Contains(slotKey[k])) { keySlot.Remove(slotKey[k]); slot = k; break; }
                if (slot < 0) return -1;
                slotKey[slot] = g.key; keySlot[g.key] = slot;
                double M = 4.83 - 2.5 * Math.Log10(Math.Max(1e-30, g.L));
                FillSlot(slot, new NearG { p = g.p, L = g.L, rad = g.rad, M = (float)M, early = g.early, key = g.key });
            }
            return KCCatalog.ProcSlotBase + slot;
        }

        struct NearG { public Vector3d p; public float L, rad, M, typeR; public bool early; public double score; public ulong key; }
        const int NEAR_PER_BIN = 24;
        static void KeepNear(Bin bn, NearG g)
        {
            if (bn.nearN < NEAR_PER_BIN) { bn.near[bn.nearN++] = g; return; }
            int lo = 0; for (int k = 1; k < NEAR_PER_BIN; k++) if (bn.near[k].score < bn.near[lo].score) lo = k;
            if (g.score > bn.near[lo].score) bn.near[lo] = g;
        }
        static Bin[] bins; static int running;
        const double MARGIN = 1.15, REGEN = 0.2, HORIZON = 4.2e9;
        // Schechter (1976) luminosity function in absolute magnitudes, local universe (h = 0.7)
        const double PHI_STAR = 5e-21, M_STAR = -20.8, ALPHA = -1.25, M_BRIGHT = -24.5, M_FAINT = -14.5;
        const int LEVELS = 10, CDF_N = 256;
        static double Schechter(double M) { double x = Math.Pow(10, 0.4 * (M_STAR - M)); return 0.4 * Math.Log(10) * PHI_STAR * Math.Pow(x, ALPHA + 1) * Math.Exp(-x); }
        static double[][] cdf;

        static bool InitBins()
        {
            var list = new List<Bin>(); long total = 0;
            accMean = MeanAcceptance();
            double coefMax = 135.0 * MaxBoost, step = (M_FAINT - M_BRIGHT) / LEVELS;
            cdf = new double[LEVELS][];
            for (int k = 0; k < LEVELS; k++)
            {
                Bin b = new Bin { level = k };
                b.Mlo = M_BRIGHT + k * step; b.Mhi = b.Mlo + step;
                // number density of the slice and its cumulative table (for drawing magnitudes)
                var c = new double[CDF_N + 1]; double sum = 0, dm = step / CDF_N;
                for (int q = 0; q < CDF_N; q++) { c[q] = sum; sum += Schechter(b.Mlo + (q + 0.5) * dm) * dm; }
                c[CDF_N] = sum; for (int q = 0; q <= CDF_N; q++) c[q] /= sum; cdf[k] = c;
                b.cdfLo = 0; b.cdfHi = 1;
                b.Lb = Math.Pow(10, 0.4 * (4.83 - b.Mlo));
                b.Rmax = Math.Min(Math.Sqrt(b.Lb * coefMax / GalaxyBrightMin) * MARGIN, HORIZON);
                b.dens = sum / Math.Max(1e-6, accMean);                               // candidates per pc^3 before the web test
                b.cell = b.Rmax / 3.0;
                double expect = sum * 4.18879 * b.Rmax * b.Rmax * b.Rmax;
                b.cap = (int)Math.Min(3000000, expect * 1.2 + 2000);
                b.vb[0] = KCR.KCR_CreateVB(KCStars.STRIDE, b.cap); b.vb[1] = KCR.KCR_CreateVB(KCStars.STRIDE, b.cap);
                if (b.vb[0] < 0 || b.vb[1] < 0) { Debug.LogWarning("[KerbalCosmos.KCGalaxyPoints] procedural buffers: " + KCR.LastError()); return false; }
                b.buf = new byte[Math.Min(b.cap, 2048) * KCStars.STRIDE]; b.pick = new byte[Math.Min(b.cap, 2048) * KCStars.STRIDE];      // (they grow to what is used)
                total += b.cap;
                list.Add(b);
            }
            bins = list.ToArray();
            Debug.Log("[KerbalCosmos.KCGalaxyPoints] procedural galaxy levels: " + bins.Length + ", capacity " + total + " galaxies");
            return true;
        }
        static double DrawMag(int level, double u)
        {
            double[] c = cdf[level]; int lo = 0, hi = CDF_N;
            while (hi - lo > 1) { int m = (lo + hi) >> 1; if (c[m] <= u) lo = m; else hi = m; }
            double f = (u - c[lo]) / Math.Max(1e-12, c[hi] - c[lo]), step = (M_FAINT - M_BRIGHT) / LEVELS;
            return M_BRIGHT + level * step + (lo + f) * step / CDF_N;
        }

        static void UpdateProcedural(Vector3d cam)
        {
            if (bins == null) return;
            int maxJobs = Math.Max(1, SystemInfo.processorCount - 2);
            foreach (Bin b in bins)
            {
                if (b.done)
                {
                    b.done = false; b.busy = false; Interlocked.Decrement(ref running);
                    if (Time.realtimeSinceStartup - b.fadeStart >= StarFadeDuration) { b.cur = 1 - b.cur; b.fadeStart = Time.realtimeSinceStartup; }
                    byte[] t = b.pick; b.pick = b.buf; b.buf = t; b.pickN = b.jobN;                         // the shown set stays on the CPU for picking
                    b.n[b.cur] = b.jobN; b.origin[b.cur] = b.jobOrigin; KCR.KCR_UploadVB(b.vb[b.cur], b.pick, b.jobN);   // else replace the set still fading in
                    TakeNear(b, b.jobOrigin);
                }
                if (b.nearDone) { b.nearDone = false; b.busy = false; Interlocked.Decrement(ref running); TakeNear(b, b.jobOrigin); }
                if (b.busy || running >= maxJobs) continue;
                double reach = Math.Min(b.Rmax, Math.Sqrt(b.Lb * coefNow * 1.2 * Math.Max(1.0, BoostTarget) / GalaxyBrightMin) * MARGIN);
                if (reach < 2e4 && b.genR < 2e4 && !double.IsNaN(b.gen.x)) continue;                      // nothing of this level visible
                bool need = double.IsNaN(b.gen.x) || reach > b.genR * 1.1 || reach < b.genR * 0.25 || (cam - b.gen).magnitude > REGEN * b.genR;
                if (!need)
                {
                    // the set is good for a long way, but which of them are the nearest is not: without this a far galaxy one had flown to was not there, only the star
                    if (b.nearTo > 0 && b.pickN > 0 && Time.realtimeSinceStartup > b.nextNear && (cam - b.nearAt).magnitude > 0.2 * b.nearTo)
                    {
                        b.nextNear = Time.realtimeSinceStartup + 0.4f; b.busy = true; Interlocked.Increment(ref running); Bin bq = b; Vector3d at = cam;
                        ThreadPool.QueueUserWorkItem(_ => { try { Nearest(bq, at); } catch (Exception e) { Debug.LogWarning("[KerbalCosmos.KCGalaxyPoints] nearest: " + e.Message); bq.nearN = 0; } bq.jobOrigin = at; bq.nearDone = true; });
                    }
                    continue;
                }
                b.gen = cam; b.genR = reach; b.busy = true; Interlocked.Increment(ref running);
                Bin bb = b; Vector3d c = cam; double R = reach;
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    try { bb.jobN = Generate(bb, c, R); }
                    catch (Exception e) { Debug.LogWarning("[KerbalCosmos.KCGalaxyPoints] procedural: " + e.Message); bb.jobN = 0; }
                    bb.jobOrigin = c; bb.done = true;
                });
            }
        }

        static void TakeNear(Bin b, Vector3d at)
        {
            Array.Copy(b.near, b.nearMain, b.nearN); b.nearMainN = b.nearN; nextSlots = 0; b.nearAt = at; double far = 0; for (int i = 0; i < b.nearN; i++) far = Math.Max(far, (b.near[i].p - at).magnitude); b.nearTo = far;
        }
        // which galaxies of a set are the largest in the sky from here (another thread; the set stays as it is while busy)
        static void Nearest(Bin b, Vector3d cam)
        {
            byte[] buf = b.pick; int n = b.pickN; b.nearN = 0; double worst = 0; double y = KCTime.Years;
            for (int q = 0; q < n; q++)
            {
                int o = q * KCStars.STRIDE; double x = (double)BitConverter.ToSingle(buf, o) + BitConverter.ToSingle(buf, o + 12), dx = x - cam.x; float rad = BitConverter.ToSingle(buf, o + 28);
                if (b.nearN == NEAR_PER_BIN && Math.Abs(dx) * worst > 1.5 * rad && Math.Abs(dx) > 5e6) continue;
                double yy = (double)BitConverter.ToSingle(buf, o + 4) + BitConverter.ToSingle(buf, o + 16), z = (double)BitConverter.ToSingle(buf, o + 8) + BitConverter.ToSingle(buf, o + 20); var p = new Vector3d(x, yy, z);
                Vector3d r = p - cam; if (y > 1e5 && r.sqrMagnitude < 1e16) { KCFlow.Sway s = KCFlow.At(p); if (s != null) r += s.At(y); }
                double sc = rad / Math.Max(1, r.magnitude); if (b.nearN == NEAR_PER_BIN && sc <= worst) continue; float L = BitConverter.ToSingle(buf, o + 24);
                KeepNear(b, new NearG { p = p, L = L, rad = rad, M = (float)(4.83 - 2.5 * Math.Log10(Math.Max(1e-30, L))), early = buf[o + 33] == 214, score = sc, key = PosKey(p) });
                if (b.nearN == NEAR_PER_BIN) { worst = double.MaxValue; for (int k = 0; k < NEAR_PER_BIN; k++) worst = Math.Min(worst, b.near[k].score); }
            }
        }

        const double CAT_LIMIT = 13.5;
        static double accMean = -1;
        static int Generate(Bin bn, Vector3d cam, double R)
        {
            if (accMean < 0) accMean = MeanAcceptance();
            int n = 0; bn.nearN = 0; if (R < 2e4) return 0;
            double cell = bn.cell, LbR2 = bn.Lb / (R * R);
            long i0 = (long)Math.Floor((cam.x - R) / cell), i1 = (long)Math.Floor((cam.x + R) / cell);
            long j0 = (long)Math.Floor((cam.y - R) / cell), j1 = (long)Math.Floor((cam.y + R) / cell);
            long k0 = (long)Math.Floor((cam.z - R) / cell), k1 = (long)Math.Floor((cam.z + R) / cell);
            ulong binKey = (ulong)bn.level;
            double mean = bn.dens * cell * cell * cell;
            for (long i = i0; i <= i1; i++) for (long j = j0; j <= j1; j++) for (long k = k0; k <= k1; k++)
            {
                // skip cells entirely outside the reach sphere
                double cx = (i + 0.5) * cell - cam.x, cy = (j + 0.5) * cell - cam.y, cz = (k + 0.5) * cell - cam.z;
                if (cx * cx + cy * cy + cz * cz > (R + cell * 0.8661) * (R + cell * 0.8661)) continue;
                ulong s = Hash(binKey, i, j, k);
                int cnt = Poisson(mean, ref s);
                for (int q = 0; q < cnt && n < bn.cap; q++)
                {
                    double px = (i + U01(ref s)) * cell, py = (j + U01(ref s)) * cell, pz = (k + U01(ref s)) * cell;
                    double uM = U01(ref s), typeR = U01(ref s), acc = U01(ref s);
                    double dx = px - cam.x, dy = py - cam.y, dz = pz - cam.z, d2 = dx * dx + dy * dy + dz * dz;
                    if (d2 > R * R) continue;
                    double M = DrawMag(bn.level, uM);
                    double L = Math.Pow(10, 0.4 * (4.83 - M));
                    if (d2 > R * R * (L / bn.Lb)) continue;                                // fainter than the level's brightest: shorter reach
                    double ds = Math.Sqrt(px * px + py * py + pz * pz);
                    if (M + 5 * Math.Log10(Math.Max(ds, 1) / 10) < CAT_LIMIT) continue;   // bright enough from Sol: the catalog has it
                    if (Web(px, py, pz) < acc) continue;                                      // cosmic web
                    bool early = typeR < 0.2 + 0.4 * Math.Max(0, Math.Min(1, (-M - 19) / 4));
                    float rad = (float)(12000 * Math.Pow(L / 1.2e10, 0.35) * (early ? 0.7 : 1.0));
                    if ((n + 1) * KCStars.STRIDE > bn.buf.Length) { var g = new byte[Math.Min(bn.cap, 2 * (bn.buf.Length / KCStars.STRIDE)) * KCStars.STRIDE]; Buffer.BlockCopy(bn.buf, 0, g, 0, n * KCStars.STRIDE); bn.buf = g; }
                    Put(bn.buf, n++, px, py, pz, (float)L, rad, early ? new Color32(255, 214, 170, 255) : new Color32(222, 230, 255, 255));
                    KeepNear(bn, new NearG { p = Stored(px, py, pz), L = (float)L, rad = rad, M = (float)M, typeR = (float)typeR, early = early, score = rad / Math.Sqrt(Math.Max(d2, 1)), key = PosKey(Stored(px, py, pz)) });
                }
            }
            return n;
        }
        // ---- cosmic web: two warped ridged fields; where one crests lie walls, where both crest lie filaments, elsewhere voids
        const double WEB_SCALE = 1.0 / 2.5e7, WEB_MAX = 3.6;
        static double Web(double x, double y, double z)
        {
            double sx = x * WEB_SCALE, sy = y * WEB_SCALE, sz = z * WEB_SCALE;
            double wx = sx + 0.35 * Perlin(sx * 0.5 + 11.3, sy * 0.5, sz * 0.5), wy = sy + 0.35 * Perlin(sx * 0.5, sy * 0.5 + 27.1, sz * 0.5), wz = sz + 0.35 * Perlin(sx * 0.5, sy * 0.5, sz * 0.5 + 41.9);
            double a = 1 - Math.Abs(Perlin(wx, wy, wz)), b = 1 - Math.Abs(Perlin(wx * 1.07 + 17.3, wy * 1.07 - 4.1, wz * 1.07 + 9.7));
            double wall = Math.Pow(a, 8), fil = Math.Pow(a * b, 6);
            return Math.Min(1.0, (0.06 + 0.5 * wall + 3.0 * fil) / WEB_MAX);
        }
        static double MeanAcceptance()
        {
            ulong s = 12345; double sum = 0; int N = 20000;
            for (int i = 0; i < N; i++) sum += Web((U01(ref s) - 0.5) * 2e9, (U01(ref s) - 0.5) * 2e9, (U01(ref s) - 0.5) * 2e9);
            return sum / N;
        }
        // classic improved Perlin noise (Ken Perlin's reference permutation)
        static readonly int[] perm = BuildPerm();
        static int[] BuildPerm()
        {
            int[] p = { 151,160,137,91,90,15,131,13,201,95,96,53,194,233,7,225,140,36,103,30,69,142,8,99,37,240,21,10,23,190,6,148,247,120,234,75,0,26,197,62,94,252,219,203,117,35,11,32,57,177,33,88,237,149,56,87,174,20,125,136,171,168,68,175,74,165,71,134,139,48,27,166,77,146,158,231,83,111,229,122,60,211,133,230,220,105,92,41,55,46,245,40,244,102,143,54,65,25,63,161,1,216,80,73,209,76,132,187,208,89,18,169,200,196,135,130,116,188,159,86,164,100,109,198,173,186,3,64,52,217,226,250,124,123,5,202,38,147,118,126,255,82,85,212,207,206,59,227,47,16,58,17,182,189,28,42,223,183,170,213,119,248,152,2,44,154,163,70,221,153,101,155,167,43,172,9,129,22,39,253,19,98,108,110,79,113,224,232,178,185,112,104,218,246,97,228,251,34,242,193,238,210,144,12,191,179,162,241,81,51,145,235,249,14,239,107,49,192,214,31,181,199,106,157,184,84,204,176,115,121,50,45,127,4,150,254,138,236,205,93,222,114,67,29,24,72,243,141,128,195,78,66,215,61,156,180 };
            int[] r = new int[512]; for (int i = 0; i < 512; i++) r[i] = p[i & 255]; return r;
        }
        static double Fade(double t) { return t * t * t * (t * (t * 6 - 15) + 10); }
        static double Grad(int h, double x, double y, double z) { h &= 15; double u = h < 8 ? x : y, v = h < 4 ? y : (h == 12 || h == 14 ? x : z); return ((h & 1) == 0 ? u : -u) + ((h & 2) == 0 ? v : -v); }
        static double Perlin(double x, double y, double z)
        {
            int X = (int)Math.Floor(x) & 255, Y = (int)Math.Floor(y) & 255, Z = (int)Math.Floor(z) & 255;
            x -= Math.Floor(x); y -= Math.Floor(y); z -= Math.Floor(z);
            double u = Fade(x), v = Fade(y), w = Fade(z);
            int A = perm[X] + Y, AA = perm[A] + Z, AB = perm[A + 1] + Z, B = perm[X + 1] + Y, BA = perm[B] + Z, BB = perm[B + 1] + Z;
            return Lerp(w, Lerp(v, Lerp(u, Grad(perm[AA], x, y, z), Grad(perm[BA], x - 1, y, z)), Lerp(u, Grad(perm[AB], x, y - 1, z), Grad(perm[BB], x - 1, y - 1, z))),
                           Lerp(v, Lerp(u, Grad(perm[AA + 1], x, y, z - 1), Grad(perm[BA + 1], x - 1, y, z - 1)), Lerp(u, Grad(perm[AB + 1], x, y - 1, z - 1), Grad(perm[BB + 1], x - 1, y - 1, z - 1))));
        }
        static double Lerp(double t, double a, double b) { return a + t * (b - a); }

        static ulong Hash(ulong b, long i, long j, long k)
        {
            ulong h = 1469598103934665603UL ^ (b * 0x9E3779B97F4A7C15UL);
            h = (h ^ (ulong)i) * 1099511628211UL; h = (h ^ (ulong)j) * 1099511628211UL; h = (h ^ (ulong)k) * 1099511628211UL;
            h ^= h >> 29; h *= 0xBF58476D1CE4E5B9UL; h ^= h >> 32; return h | 1;
        }
        static double U01(ref ulong s) { s ^= s << 13; s ^= s >> 7; s ^= s << 17; return (s >> 11) * (1.0 / 9007199254740992.0); }
        static int Poisson(double mean, ref ulong s)
        {
            if (mean <= 0) return 0;
            if (mean > 30) { double g = Math.Sqrt(-2 * Math.Log(Math.Max(1e-12, U01(ref s)))) * Math.Cos(6.283185307 * U01(ref s)); return Math.Max(0, (int)Math.Round(mean + g * Math.Sqrt(mean))); }
            double L = Math.Exp(-mean), p = 1; int k = 0;
            do { k++; p *= U01(ref s); } while (p > L);
            return k - 1;
        }
    }
}
