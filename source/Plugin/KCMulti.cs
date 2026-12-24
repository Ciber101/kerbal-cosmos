// Star / Barycenter objects with ParentBody chains and Keplerian orbits. Near the system the barycenter is replaced by
// its component stars, placed on their orbits at the current game time.
//   AscendingNode, ArgOfPericenter, MeanAnomaly at Epoch (JD, default J2000).
//   RefPlane default for stars and barycenters "Extrasolar": the sky plane seen from Earth (spaceengine.org manual);
//   elements in the visual-binary convention (node from north through east, z along the line of sight away from Sol).
//   KSP UT 0 = RSS epoch 1951-01-01 00:00 (JD 2433282.5). They go round with the universe clock (KCTime).
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;

namespace KerbalCosmos
{
    public static class KCMulti
    {
        public const int BASE = 1 << 30;                    // near-set ids of component stars: BASE + node
        public static int Count;
        static int[] sys, parent; static byte[] bary, kind; static float[] absMag, teff, radSol, massSol;
        static double[] P, A, E, I, W, Om, M0, Ep; static byte[] refp; static int[] nameIdx; static string[] names;
        static readonly Dictionary<int, List<int>> bySys = new Dictionary<int, List<int>>();   // system -> star nodes
        static double[] px, py, pz; static int[] posFrame; static int frame = 1;

        public static void Load(string dir)
        {
            string path = Path.Combine(dir, "multistars.bin");
            if (!File.Exists(path)) { Debug.Log("[KerbalCosmos.KCMulti] multistars.bin missing: systems stay single points"); return; }
            try
            {
                using (var r = new BinaryReader(File.OpenRead(path)))
                {
                    if (Encoding.ASCII.GetString(r.ReadBytes(4)) != "KCMS" || r.ReadUInt32() != 1) throw new Exception("bad header");
                    int n = (int)r.ReadUInt32();
                    sys = new int[n]; parent = new int[n]; bary = new byte[n]; kind = new byte[n]; absMag = new float[n]; teff = new float[n]; radSol = new float[n]; massSol = new float[n];
                    P = new double[n]; A = new double[n]; E = new double[n]; I = new double[n]; Om = new double[n]; W = new double[n]; M0 = new double[n]; Ep = new double[n];
                    refp = new byte[n]; nameIdx = new int[n];
                    for (int i = 0; i < n; i++)
                    {
                        sys[i] = r.ReadInt32(); parent[i] = r.ReadInt32(); bary[i] = r.ReadByte(); kind[i] = r.ReadByte();
                        absMag[i] = r.ReadSingle(); teff[i] = r.ReadSingle(); radSol[i] = r.ReadSingle(); massSol[i] = r.ReadSingle();
                        P[i] = r.ReadDouble(); A[i] = r.ReadDouble(); E[i] = r.ReadDouble(); I[i] = r.ReadDouble(); Om[i] = r.ReadDouble(); W[i] = r.ReadDouble();
                        M0[i] = r.ReadDouble(); Ep[i] = r.ReadDouble(); refp[i] = r.ReadByte(); nameIdx[i] = r.ReadInt32();
                    }
                    int ns = (int)r.ReadUInt32(); names = new string[ns];
                    for (int i = 0; i < ns; i++) { int len = r.ReadUInt16(); names[i] = Encoding.UTF8.GetString(r.ReadBytes(len)); }
                    Count = n;
                }
                for (int i = 0; i < Count; i++)
                {
                    if (bary[i] != 0 || sys[i] < 0 || sys[i] >= KCCatalog.StarCount) continue;
                    List<int> l; if (!bySys.TryGetValue(sys[i], out l)) bySys[sys[i]] = l = new List<int>();
                    l.Add(i);
                }
                // a system needs two or more component stars to split
                var drop = new List<int>(); foreach (var kv in bySys) if (kv.Value.Count < 2) drop.Add(kv.Key);
                foreach (int k in drop) bySys.Remove(k);
                px = new double[Count]; py = new double[Count]; pz = new double[Count]; posFrame = new int[Count];
                Debug.Log("[KerbalCosmos.KCMulti] " + Count + " components, " + bySys.Count + " multiple-star systems");
            }
            catch (Exception e) { Count = 0; bySys.Clear(); Debug.LogWarning("[KerbalCosmos.KCMulti] load failed: " + e.Message); }
        }

        public static bool IsSystem(int star) { return bySys.ContainsKey(star); }
        public static List<int> Stars(int star) { List<int> l; return bySys.TryGetValue(star, out l) ? l : null; }
        public static string Name(int node) { return names != null && nameIdx[node] >= 0 && nameIdx[node] < names.Length ? names[nameIdx[node]] : "?"; }
        public static int System(int node) { return sys[node]; }

        const double DAY_Y = 1 / 365.25, YEAR0 = 2433282.5; static double shownYears = double.NaN; static int shownFrame = -1; static double stepY; static double[] shT; static int[] shF;
        /// <summary>Positions recomputed on the next Pos (the clock went on).</summary>
        public static void Invalidate() { frame++; }
        /// <summary>Call once per frame before Pos.</summary>
        public static void BeginFrame()
        {
            if (Time.frameCount == shownFrame) return; shownFrame = Time.frameCount; double y = KCTime.Years; if (y != shownYears) { stepY = double.IsNaN(shownYears) ? 0 : y - shownYears; shownYears = y; frame++; } else stepY = 0;
        }

        /// <summary>Component position now, pc (equatorial B1950, relative to Sol), as it is drawn: when the universe clock runs so fast
        /// that a pair would go round many times a second it goes round once a second (a flicker otherwise). Main thread.</summary>
        public static void Pos(int node, out double x, out double y, out double z)
        {
            BeginFrame(); if (posFrame[node] != frame)
            {
                double now = KCTime.Years; Vector3d c = KCTime.StarNow(sys[node]); if (shT == null || shT.Length != Count) { shT = new double[Count]; shF = new int[Count]; }
                for (int n = node, k = 0; n >= 0 && k < 9; n = parent[n], k++)
                {
                    if (!(A[n] > 0 && P[n] > 0)) continue; double py_ = P[n] * DAY_Y, most = 1.2 * py_ * Math.Max(0.005, KCTime.Dt), t = shT[n];
                    if (shF[n] != frame)
                    {
                        if (shF[n] < frame - 3 || Math.Abs(now - t) <= most) t = now;                                 // not seen just now, or slow enough: as it is
                        else if (Math.Abs(stepY) > most) t += Math.Sign(stepY) * most;
                        else { double d = now - t; d -= py_ * Math.Round(d / py_); t = Math.Abs(d) <= most ? now : now - d + Math.Sign(d) * most; }      // slow again: round to where it is
                        shT[n] = t; shF[n] = frame;
                    }
                    c += Off(n, t);
                }
                px[node] = c.x; py[node] = c.y; pz[node] = c.z; posFrame[node] = frame;
            }
            x = px[node]; y = py[node]; z = pz[node];
        }
        /// <summary>Where a component is at a universe year, pc from the Sun then (grid origin + local). Any thread.</summary>
        public static void At(int node, double years, out Vector3d O, out Vector3d l)
        {
            Vector3d p = KCTime.StarAt(KCTime.At(KCTime.Home, years), sys[node]); O = KCTime.Grid(p); l = p - O;
            for (int n = node, k = 0; n >= 0 && k < 9; n = parent[n], k++) l += Off(n, years);
        }
        /// <summary>Its speed on its orbits around the others, pc a year.</summary>
        public static Vector3d OrbitVel(int node, double years)
        {
            Vector3d v = Vector3d.zero; for (int n = node, k = 0; n >= 0 && k < 9; n = parent[n], k++) if (A[n] > 0 && P[n] > 0) { double h = 1e-4 * P[n] * DAY_Y; v += (Off(n, years + h) - Off(n, years - h)) / (2 * h); } return v;
        }
        // from the middle of its orbit at a universe year, pc
        static Vector3d Off(int n, double years)
        {
            if (!(A[n] > 0 && P[n] > 0)) return Vector3d.zero; int s = sys[n];
            double turns = (years * 365.25 + (YEAR0 - Ep[n])) / P[n], M = (M0[n] / 360.0 + (turns - Math.Floor(turns))) * 2 * Math.PI, e = Math.Min(E[n], 0.999);
            M = M % (2 * Math.PI);
            double Ea = e < 0.8 ? M : Math.PI;
            for (int k = 0; k < 30; k++) { double dE = (Ea - e * Math.Sin(Ea) - M) / (1 - e * Math.Cos(Ea)); Ea -= dE; if (Math.Abs(dE) < 1e-12) break; }
            double xo = A[n] * (Math.Cos(Ea) - e), yo = A[n] * Math.Sqrt(1 - e * e) * Math.Sin(Ea);
            double w = W[n] * Math.PI / 180, O = Om[n] * Math.PI / 180, inc = I[n] * Math.PI / 180;
            double cw = Math.Cos(w), sw = Math.Sin(w), cO = Math.Cos(O), sO = Math.Sin(O), ci = Math.Cos(inc), si = Math.Sin(inc);
            // perifocal -> reference plane (x toward the node origin, y 90 deg along, z normal)
            double x1 = xo * cw - yo * sw, y1 = xo * sw + yo * cw;
            double X = x1 * cO - y1 * ci * sO, Y = x1 * sO + y1 * ci * cO, Z = y1 * si;
            const double AU = 1.0 / 206264.80624709636;
            if (refp[n] == 5 || refp[n] == 0 || refp[n] == 1)
            {
                // sky plane at the system: X = north, Y = east, Z = away from Sol
                double ux = KCCatalog.X[s], uy = KCCatalog.Y[s], uz = KCCatalog.Z[s], ul = Math.Sqrt(ux * ux + uy * uy + uz * uz);
                if (ul > 0) { ux /= ul; uy /= ul; uz /= ul; } else { ux = 1; uy = 0; uz = 0; }
                double ex = -uy, ey = ux, ez = 0, el = Math.Sqrt(ex * ex + ey * ey);       // east = z_pole x u
                if (el < 1e-9) { ex = 0; ey = 1; el = 1; }
                ex /= el; ey /= el;
                double nx = uy * ez - uz * ey, ny = uz * ex - ux * ez, nz = ux * ey - uy * ex;   // north = u x east
                return new Vector3d((X * nx + Y * ex + Z * ux) * AU, (X * ny + Y * ey + Z * uy) * AU, (X * nz + Y * ez + Z * uz) * AU);
            }
            if (refp[n] == 3)
            {
                const double eps = 23.4457889 * Math.PI / 180;                              // B1950 obliquity
                return new Vector3d(X * AU, (Y * Math.Cos(eps) - Z * Math.Sin(eps)) * AU, (Y * Math.Sin(eps) + Z * Math.Cos(eps)) * AU);
            }
            return new Vector3d(X * AU, Y * AU, Z * AU);
        }

        /// <summary>The closest another star of its system comes to this one, AU.</summary>
        public static double Nearest(int node)
        {
            double best = double.MaxValue; for (int n = node, k = 0; n >= 0 && k < 9; n = parent[n], k++) { if (!(A[n] > 0)) continue; double other = 0; for (int i = 0; i < Count; i++) if (i != n && sys[i] == sys[n] && parent[i] == parent[n] && A[i] > 0) other = Math.Max(other, A[i]); best = Math.Min(best, (A[n] + other) * (1 - Math.Min(0.99, E[n]))); } return best;
        }

        public static float AbsMag(int node) { return absMag[node]; }
        public static float Teff(int node) { return teff[node] > 0 ? teff[node] : 5772f; }
        public static byte Kind(int node) { return kind[node]; }
        public static double MassSol(int node) { return massSol[node]; }
        /// <summary>Radius in metres: catalog RadSol, else from luminosity and temperature.</summary>
        public static double Radius(int node)
        {
            if (radSol[node] > 0) return radSol[node] * KCCatalog.RSUN;
            switch (kind[node]) { case 2: return 0.0125 * KCCatalog.RSUN; case 4: return 1.2e4; case 5: return 3e4; }
            return ProcStars.Radius(absMag[node], Teff(node));
        }
    }
}
