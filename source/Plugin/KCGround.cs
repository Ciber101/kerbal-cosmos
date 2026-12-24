// KerbalCosmos stage 2: procedural terrain (KCTerrain) on the real (PQS) ground of the proxy bodies.
// A PQSMod on each pool body's PQS sphere. Before KSP builds a quad, all its vertex heights are computed in parallel
// (KCTerrain, the same function as the disc shader's); KSP then reads them
// per vertex. Anything else that asks for a height (PQS.GetSurfaceHeight: landing, altitude, camera) is computed on the spot.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using UnityEngine;
using KerbalCosmos;

namespace KerbalCosmos
{
    public class KCGroundMod : PQSMod
    {
        // the body this slot shows (null: flat, a parked spare)
        float[] sp; bool water; double relief, sea, datum; float iceLat, snowLevel;
        public CelestialBody body;   // the pool body this PQS belongs to
        PQ cq; int n; Vector3d[] dirs = new Vector3d[0]; double[] hs = new double[0]; Color[] cs = new Color[0];
        Vector3d lastDir; double lastH; bool lastOk;

        // v61: MeshCustomNormals too, as every stock height mod asks (PQSMod_VertexHeightMap: 66): KSP then lights the ground
        // from its real slopes (PQS.BuildNormals, seamless across quads) instead of a smooth sphere, and the triplanar shader
        // puts its steep texture on cliffs
        public override void OnSetup() { requirements = PQS.ModiferRequirements.MeshColorChannel | PQS.ModiferRequirements.MeshCustomNormals; }
        // v61: scatter lives on the quads (KCScatter)
        public override void OnQuadBuilt(PQ quad) { if (sp != null) KCShadows.Built(quad, Steepest(quad)); KCScatter.QuadBuilt(quad); }
        public override void OnQuadDestroy(PQ quad) { KCShadows.Gone(quad); KCScatter.QuadGone(quad); }
        // rise over run between neighbours, at the steepest place of a quad
        float Steepest(PQ q)
        {
            if (cq != q) return 9f; int N = PQS.cacheSideVertCount; double run = (dirs[1] - dirs[0]).magnitude * R0, most = 0;
            for (int y = 0; y < N; y++) for (int x = 0; x < N; x++) { int i = y * N + x; if (x + 1 < N) most = Math.Max(most, Math.Abs(hs[i + 1] - hs[i])); if (y + 1 < N) most = Math.Max(most, Math.Abs(hs[i + N] - hs[i])); }
            return (float)(1.42 * most / Math.Max(1e-3, run));
        }

        // ---- v60 the KSP way: KSP's planets are one smooth height function (a height map, ~1.3 km a pixel on the Moon) plus
        // small noise; every level of detail samples the same surface, so neighbouring quads agree. The generator is
        // band-limited once per body (shortest wavelength lamMin, like a height map's pixels), the same for every quad, the
        // scaled map and the physics; below that, KSP-style noise of small amplitude (VertexHeightNoise).
        double R0, lamMin, detA, pits; float bodyDrop; int dseed; KCTerrain.Ground gd;            // gd: null on worlds of saves from before KCRelief
        /// <summary>Show this body (null: flat ground). Relief in metres per unit of height.</summary>
        public static double Shortest(double R) { return Math.Max(1500.0, Math.Min(10000.0, 2 * Math.PI * R / 2500.0)); }
        public static double Drop(double lam) { return Math.Max(0, Math.Log(lam / 160.0, 2)); }                                     // KCTerrain's finest cells are ~80 m
        public void Set(KCPlanets.Body b, double reliefM, double R)
        {
            R0 = R;
            lamMin = Shortest(R); bodyDrop = (float)Drop(lamMin);
            detA = lamMin * 0.05;
            // how thickly the small craters lie: as the large ones where there is no air, few where wind and dust fill them, none in rain
            pits = b == null || b.sp == null || b.water > 0 || b.type == 3 ? 0 : b.sp[KCTerrain.I_craterDensity] * (b.atmo > 0 ? 0.35 : 1);
            dseed = b != null ? (int)(b.seed * 1000) : 0;
            sp = b != null ? b.sp : null; water = b != null && b.water > 0;
            relief = reliefM; sea = sp != null ? sp[KCTerrain.I_seaLevel] : 0; datum = sp != null ? sp[KCTerrain.I_datum] : 0;
            iceLat = sp != null ? sp[KCTerrain.I_iceLat] : 2f; snowLevel = sp != null ? sp[KCTerrain.I_snowLevel] : 2f;
            gd = sp != null && sp[KCTerrain.I_gen] > 1.5f ? Spec(b, R, reliefM, datum) : null;
            cq = null; lastOk = false;
        }
        public static KCTerrain.Ground Spec(KCPlanets.Body b, double R, double relief, double datum) { return new KCTerrain.Ground { R = R, relief = relief, datum = datum, lam = Shortest(R), cell = 230.0 / R, water = b.water > 0, air = b.atmo > 0 }; }
        public bool HasTerrain { get { return sp != null; } }
        /// <summary>Height units: the sea (on dry worlds, the split between lowlands and uplands).</summary>
        public float SeaLevel { get { return (float)sea; } }
        /// <summary>Height units: the level KSP calls altitude 0.</summary>
        public float Datum { get { return (float)datum; } }
        public double Relief { get { return relief; } }
        /// <summary>Altitude (m) of a height given as a fraction of the land's range (0 the sea or lowlands, 1 the top).</summary>
        public double AltOfUp(double up) { return (sea + up * (1 - sea) - datum) * relief; }
        public float IceLat { get { return iceLat; } }
        public float SnowLevel { get { return snowLevel; } }
        public bool Sea { get { return water; } }
        /// <summary>Height (units) at a PQS-frame direction, main thread.</summary>
        public float HeightAt(Vector3d dir) { if (sp == null) return 0; dir = dir.normalized; KCTerrain.SetParams(sp); KCTerrain.lodDrop = bodyDrop; float h = KCTerrain.Height((float)dir.x, (float)dir.y, (float)dir.z); KCTerrain.lodDrop = 0; return h; }
        /// <summary>The ground's colour (a: its material, 0 dust or sand .. 1 rock) at a PQS-frame direction, main thread; spacing: the detail wanted, m.</summary>
        public Color ColourAt(Vector3d dir, double spacing)
        {
            if (sp == null) return new Color(0.45f, 0.43f, 0.4f, 0.5f);
            dir = dir.normalized; KCTerrain.SetParams(sp); KCTerrain.lodDrop = bodyDrop; float h, r, g, b, a; double m = Metres(dir, out h); Colour(dir, h, m, KCTerrain.OctFor(spacing / Math.Max(1, R0)), out r, out g, out b, out a); KCTerrain.lodDrop = 0;
            return new Color(r, g, b, a);
        }
        public float BodyDrop { get { return bodyDrop; } }

        // ---- the ground between the generator's finest shapes (kilometres) and a few steps
        static ulong Mix(ulong h) { h ^= h >> 33; h *= 0xff51afd7ed558ccdUL; h ^= h >> 33; h *= 0xc4ceb9fe1a85ec53UL; h ^= h >> 33; return h; }
        static ulong Cell(long x, long y, long z, int s) { return Mix((ulong)(x * 73856093L ^ y * 19349663L ^ z * 83492791L) ^ ((ulong)(uint)s * 0x9E3779B97F4A7C15UL)); }
        static double U1(ulong h) { return (h >> 11) * (1.0 / 9007199254740992.0); }
        static double Hash3(long x, long y, long z, int s) { return U1(Cell(x, y, z, s)) * 2 - 1; }
        // smooth value noise (quintic), -1..1, and how it changes along x, y and z
        static double VNoise(double x, double y, double z, int s, out double gx, out double gy, out double gz)
        {
            double fx = Math.Floor(x), fy = Math.Floor(y), fz = Math.Floor(z); long xi = (long)fx, yi = (long)fy, zi = (long)fz; double t = x - fx, q = y - fy, r = z - fz;
            double u = t * t * t * (t * (t * 6 - 15) + 10), v = q * q * q * (q * (q * 6 - 15) + 10), w = r * r * r * (r * (r * 6 - 15) + 10);
            double du = 30 * t * t * (t * (t - 2) + 1), dv = 30 * q * q * (q * (q - 2) + 1), dw = 30 * r * r * (r * (r - 2) + 1);
            double a = Hash3(xi, yi, zi, s), b = Hash3(xi + 1, yi, zi, s), c = Hash3(xi, yi + 1, zi, s), d = Hash3(xi + 1, yi + 1, zi, s);
            double e = Hash3(xi, yi, zi + 1, s), f = Hash3(xi + 1, yi, zi + 1, s), g = Hash3(xi, yi + 1, zi + 1, s), h = Hash3(xi + 1, yi + 1, zi + 1, s);
            double k1 = b - a, k2 = c - a, k3 = e - a, k4 = a - b - c + d, k5 = a - c - e + g, k6 = a - b - e + f, k7 = b + c + e + h - a - d - f - g;
            gx = du * (k1 + k4 * v + k6 * w + k7 * v * w); gy = dv * (k2 + k5 * w + k4 * u + k7 * w * u); gz = dw * (k3 + k6 * u + k5 * v + k7 * u * v);
            return a + k1 * u + k2 * v + k3 * w + k4 * u * v + k5 * v * w + k6 * w * u + k7 * u * v * w;
        }
        // Gentle swells on plains; crests and gullies in the mountains (rough: KCTerrain.Rough there): valleys fill in, and what the
        // coarser octaves have made steep gets less of the finer ones, as slopes that shed their rubble do. Low along coasts, so
        // that they stay where the map has them. On worlds without weather, craters down to a few hundred metres.
        double Detail(Vector3d dir, double rough, double mare, double alt)
        {
            if (R0 <= 0) return 0;
            double a = detA * rough, lam = lamMin * 0.5, sum = 0, ridge = Math.Max(0, Math.Min(1, (rough - 0.32) / 0.36)), w = 1, sx = 0, sy = 0, sz = 0; ridge *= ridge * (3 - 2 * ridge);
            if (water) { double c = Math.Min(1, Math.Abs(alt) / 400.0); a *= 0.2 + 0.8 * c * c * (3 - 2 * c); }
            for (int k = 0; k < 6 && lam >= 300.0; k++)                                          // not finer than ~4 vertex spacings at full detail (KSP: no flicker)
            {
                double s = R0 / lam, gx, gy, gz, v = VNoise(dir.x * s + 17.3 * k, dir.y * s - 5.1 * k, dir.z * s + 9.7 * k, dseed + k, out gx, out gy, out gz);
                if (ridge > 0)
                {
                    double q = Math.Sqrt(v * v + 0.0016), t = 1 - ridge - ridge * 2.1 * v / q; v = v * (1 - ridge) + ridge * (0.62 - 2.1 * q); gx *= t; gy *= t; gz *= t;      // crests where the noise crosses zero
                    double g = gx * dir.x + gy * dir.y + gz * dir.z; sx += gx - g * dir.x; sy += gy - g * dir.y; sz += gz - g * dir.z;       // slope along the ground so far
                    sum += a * w * v / (1 + ridge * 0.035 * (sx * sx + sy * sy + sz * sz)); w *= 1 - ridge * (1 - Math.Max(0.3, Math.Min(1.3, 0.85 + 0.7 * v)));
                }
                else sum += a * v;
                a *= 0.5 + 0.07 * ridge; lam *= 0.5;
            }
            if (pits > 0) sum += Pits(dir, mare);
            return sum;
        }
        // craters below the generator's finest, one in a cell at most; each class half the size of the last. Bowls a fifth as deep as
        // wide when fresh, most of them worn down, a raised rim, ejecta to 1.6 radii.
        double Pits(Vector3d dir, double mare)
        {
            double sum = 0, cell = lamMin * 0.75, dens = pits * (1 - 0.85 * mare);
            for (int k = 0; k < 7 && cell >= 260.0; k++, cell *= 0.5, dens *= 1.12)
            {
                double f = R0 / cell, qx = dir.x * f, qy = dir.y * f, qz = dir.z * f; long x0 = (long)Math.Floor(qx), y0 = (long)Math.Floor(qy), z0 = (long)Math.Floor(qz); double dn = Math.Min(0.8, dens);
                for (long x = x0 - 1; x <= x0 + 1; x++) for (long y = y0 - 1; y <= y0 + 1; y++) for (long z = z0 - 1; z <= z0 + 1; z++)
                {
                    ulong h = Cell(x, y, z, dseed + 4001 + k); if (U1(h) >= dn) continue;
                    double cx = x + U1(Mix(h + 1)), cy = y + U1(Mix(h + 2)), cz = z + U1(Mix(h + 3)), r = 0.2 + 0.4 * U1(Mix(h + 4)), dl = Math.Sqrt(cx * cx + cy * cy + cz * cz) - f; if (Math.Abs(dl) >= r) continue;
                    double ox = qx - cx, oy = qy - cy, oz = qz - cz, rs2 = r * r - dl * dl, t2 = (ox * ox + oy * oy + oz * oz - dl * dl) / rs2; if (t2 >= 2.56) continue; if (t2 < 0) t2 = 0;
                    double fresh = U1(Mix(h + 5)); fresh = fresh * fresh * fresh; double rad = Math.Sqrt(rs2) * cell, dep = 0.4 * rad * (0.1 + 0.9 * fresh), rim = 0.07 * rad * (0.12 + 0.88 * fresh);
                    if (t2 >= 1) { double e = (1.6 - Math.Sqrt(t2)) / 0.6; sum += rim * e * e; } else sum += -dep + (dep + rim) * t2 * (1.6 - 0.6 * Math.Sqrt(t2));
                }
            }
            return sum;
        }

        // metres above altitude 0 (thread's KCTerrain parameters and lodDrop set). Below sea level the ground keeps going down:
        // the sea floor (KSP's ocean, cb.ocean, is the water surface at the radius)
        double Metres(Vector3d d, out float h)
        {
            if (gd != null) { double u, v = KCTerrain.Metres(d.x, d.y, d.z, gd, out u); h = (float)u; return v; }
            h = KCTerrain.Height((float)d.x, (float)d.y, (float)d.z); double m = (h - datum) * relief; m += Detail(d, KCTerrain.Rough, KCTerrain.Mare, m); return water ? KCTerrain.PackIce(d.x, d.y, d.z, m, R0) : m;
        }
        // m: the metres it really stands at. The hills of a few hundred metres that only the ground has lift low land out of a sea of the map and sink some:
        // painted by the map's height, islands and shore plains were as dark as the deep sea
        // Land in the sun was half as bright as RSS's Earth, Moon and Mars under the same sun: the planets' colours are those of soil in a table, the
        // brightness of KSP's grounds is what looks like it on the screen. Dark land gains half as much again, bright land less, snow next to nothing; the
        // hue stays. The map of the globe (KCScaledMaps) and the cliffs go through the same.
        public static void Lit(ref float r, ref float g, ref float b, float t)
        {
            float l = 0.3f * r + 0.59f * g + 0.11f * b; if (l <= 0.001f || t <= 0) return; float q = 1f - Mathf.Clamp01(l), k = 1f + t * ((1f - q * Mathf.Pow(q, 0.6f)) / l - 1f); if (k < 1f) return; float mx = Mathf.Max(r, Mathf.Max(g, b)); if (mx * k > 1f) k = Mathf.Max(1f, 1f / mx); r *= k; g *= k; b *= k;
        }
        static readonly byte[] lit = LitTable();
        static byte[] LitTable() { var o = new byte[256]; for (int i = 0; i < 256; i++) { float r = i / 255f, g = r, b = r; Lit(ref r, ref g, ref b, 1f); o[i] = (byte)Mathf.Min(255f, 64f * (i == 0 ? 1.6f : r * 255f / i)); } return o; }      // how much brighter, by brightness, 64 = as it is
        /// <summary>The same for a texel of a map.</summary>
        public static void Lit(byte[] c, int i)
        {
            int k = lit[(c[i] * 77 + c[i + 1] * 151 + c[i + 2] * 28) >> 8], mx = Math.Max(c[i], Math.Max(c[i + 1], c[i + 2])); if (mx * k > 255 * 64) k = Math.Max(64, 255 * 64 / Math.Max(1, mx)); for (int q = 0; q < 3; q++) c[i + q] = (byte)Math.Min(255, (c[i + q] * k + 32) >> 6);
        }
        void Colour(Vector3d d, float h, double m, float oct, out float r, out float g, out float b, out float a)
        {
            float w; if (water && relief > 0 && Math.Abs(h - sea) * relief < 900 && !KCTerrain.OnIce) h = (float)(sea + m / relief); if (gd != null) KCTerrain.Colour(d.x, d.y, d.z, h, oct, out r, out g, out b, out a); else KCTerrain.Surface((float)d.x, (float)d.y, (float)d.z, h, oct, out r, out g, out b, out a, out w);
            Lit(ref r, ref g, ref b, water ? Mathf.Clamp01((float)(m + 150) / 150f) : 1f);                // (the sea's floor stays dark: the water's colour)
        }

        // v57: a height that is not a number would make a NaN vertex: PhysX cooking the quad's collider can crash Unity's
        // worker thread (the Alt+O crashes died there, right after "Update Quads Init"). Replaced by altitude 0 and logged.
        int badN;
        void Bad(Vector3d dir, double h)
        {
            if (badN++ < 3) Debug.LogWarning("[KerbalCosmos.Terrain] " + (body != null ? body.bodyName : "?") + ": terrain height " + h + " at " + dir + " (replaced by 0)" + (badN == 3 ? " - further ones not logged" : ""));
        }

        public static double seaDeep = 0.04;                                                       // see below, metres of depth per metre between two points of the ground
        // Heights and colours of the whole quad at once, on all cores: the same function as the orbit map and the far disc.
        // A coarser quad leaves out the colour detail finer than its own vertices, so no level looks like squares.
        public override void OnQuadPreBuild(PQ quad)
        {
            cq = null;
            if (sp == null) return;
            n = PQS.cacheVertCount;
            if (dirs.Length < n) { dirs = new Vector3d[n]; hs = new double[n]; cs = new Color[n]; }
            KCPrecise.Dirs(quad, dirs, n);
            Vector3d[] d = dirs; double[] h = hs; Color[] c = cs; float[] spl = sp;
            float drop = bodyDrop;                                                              // the same surface at every level (v60)
            double spacing = 0.5 * Math.PI / Math.Pow(2, quad.subdivision) / Math.Max(4, PQS.cacheSideVertCount - 1);
            try
            {
                Parallel.For(0, n, () => { KCTerrain.SetParams(spl); KCTerrain.lodDrop = drop; return KCTerrain.OctFor(spacing); },   // parameters are per thread
                    (i, st, oct) =>
                    {
                        Vector3d v = d[i]; float u, r, g, b, a; h[i] = Metres(v, out u); Colour(v, u, h[i], oct, out r, out g, out b, out a); c[i] = new Color(r, g, b, a);
                        return oct;
                    }, l => { });
                for (int i = 0; i < n; i++) if (double.IsNaN(h[i]) || double.IsInfinity(h[i])) { Bad(d[i], h[i]); h[i] = 0; }
                // Far out the water's net has cells of 50 to 150 km, their middle lies up to some 100 m below the round sea, and shallow floor came
                // through it in light and dark blotches. Coarse squares (never those near the craft) have their sea floor that much deeper.
                double deep = water ? seaDeep * Math.Max(0, spacing * body.Radius - 200) : 0; if (deep > 0) for (int i = 0; i < n; i++) if (h[i] < 0) h[i] -= Math.Min(deep, -4 * h[i]);
                cq = quad;
            }
            catch (Exception e) { KCOops.Log("Terrain.Quad", e); }
            finally { KCTerrain.lodDrop = 0; }                                                  // the main thread worked too
        }
        bool Cached(PQS.VertexBuildData data, out int i) { i = data.vertIndex; return cq != null && data.buildQuad == cq && i >= 0 && i < n && dirs[i].x == data.directionFromCenter.x && dirs[i].y == data.directionFromCenter.y && dirs[i].z == data.directionFromCenter.z; }

        public override void OnVertexBuildHeight(PQS.VertexBuildData data)
        {
            if (sp == null) return;
            int i; if (Cached(data, out i)) { data.vertHeight += hs[i]; return; }
            if (!lastOk || data.directionFromCenter != lastDir)
            {
                KCTerrain.SetParams(sp); KCTerrain.lodDrop = bodyDrop; float u;
                lastDir = data.directionFromCenter; lastH = Metres(lastDir, out u); lastOk = true; KCTerrain.lodDrop = 0;
                if (double.IsNaN(lastH) || double.IsInfinity(lastH)) { Bad(lastDir, lastH); lastH = 0; }
            }
            data.vertHeight += lastH;
        }

        public override void OnVertexBuild(PQS.VertexBuildData data)
        {
            int i; if (sp != null && Cached(data, out i)) { data.vertColor = cs[i]; return; }
            data.vertColor = ColourAt(data.directionFromCenter, 100.0);
        }

        /// <summary>Everything the scaled-map builder needs to work on this body off the main thread.</summary>
        public class MapSpec { public float[] sp; public bool water; public double relief, sea; public float drop; }
        public MapSpec Spec() { return sp == null ? null : new MapSpec { sp = sp, water = water, relief = relief, sea = sea, drop = bodyDrop }; }

        public override double GetVertexMaxHeight() { return sp == null ? 0 : (1.0 - datum) * relief + 1.5 * detA; }
        public override double GetVertexMinHeight() { return sp == null ? 0 : -datum * relief - 2 * detA - (pits > 0 ? 0.2 * lamMin : 0); }
    }

    /// Seas, shores, lowlands, highlands, mountains and ice caps (airless bodies: lowlands, midlands, highlands, poles).</summary>
    public class KCBiomeMap : CBAttributeMapSO
    {
        public KCGroundMod mod; bool air;
        double lastLat = double.NaN, lastLon; MapAttribute last;
        static MapAttribute A(string n, Color c) { return new MapAttribute { name = n, displayname = n, localizationTag = n, value = 1f, mapColor = c }; }
        /// <summary>A biome's name as KSP has it in the names of science (without blanks), for people.</summary>
        public static string Shown(string n) { return n == "IceCaps" ? "Ice Caps" : n; }
        public void Setup(KCGroundMod m, bool atmosphere)
        {
            mod = m; air = atmosphere;
            Attributes = air || m.Sea
                ? new[] { A("Oceans", new Color(0.1f, 0.2f, 0.6f)), A("Shores", new Color(0.8f, 0.75f, 0.5f)), A("Lowlands", new Color(0.3f, 0.6f, 0.2f)), A("Highlands", new Color(0.5f, 0.45f, 0.3f)), A("Mountains", new Color(0.5f, 0.5f, 0.5f)), A("Ice Caps", Color.white) }
                : new[] { A("Lowlands", new Color(0.35f, 0.35f, 0.35f)), A("Midlands", new Color(0.5f, 0.5f, 0.5f)), A("Highlands", new Color(0.7f, 0.7f, 0.7f)), A("Poles", Color.white) };
            exactSearch = false; lastLat = double.NaN;
        }
        public override MapAttribute GetAtt(double lat, double lon)
        {
            if (Attributes == null || Attributes.Length == 0 || mod == null) return null;
            if (lat == lastLat && lon == lastLon && last != null) return last;
            double la = lat * Mathf.Rad2Deg, lo = lon * Mathf.Rad2Deg;
            Vector3d dir = QuaternionD.AngleAxis(lo, Vector3d.down) * QuaternionD.AngleAxis(la, Vector3d.forward) * Vector3d.right;
            float h = mod.HeightAt(dir), sea = mod.SeaLevel, up = Mathf.Clamp01((h - sea) / Mathf.Max(0.05f, 1f - sea));
            bool ice = Math.Abs(la) / 90.0 > mod.IceLat - 0.03;
            MapAttribute r;
            if (Attributes.Length == 6)
            {
                if (mod.Sea && h < sea) r = Attributes[0];
                else if (ice) r = Attributes[5];
                else if (mod.Sea && h < sea + 0.015f) r = Attributes[1];
                else r = up < 0.25f ? Attributes[2] : up < 0.55f ? Attributes[3] : Attributes[4];
            }
            else r = Math.Abs(la) > 70 ? Attributes[3] : up < 0.2f ? Attributes[0] : up < 0.45f ? Attributes[1] : Attributes[2];
            lastLat = lat; lastLon = lon; last = r;
            return r;
        }
    }

    public static class KCGround
    {
        // ---- quad guard (v56): a bound body's PQS may never build without limit. Alt+O onto a procedural planet froze the
        // game for ~50 s right after "Update Quads Init" and crashed (memory, the watchdog thread stalled too). KSP's own
        // quadCount only counts the 6 roots: live quads are counted here from Subdivide/Collapse.
        const int QUAD_CAP = 16000;
        static readonly Dictionary<PQS, int> quadN = new Dictionary<PQS, int>();
        static int capLog;
        static bool guardOn;
        public static void InstallGuard()
        {
            if (guardOn) return; guardOn = true;
            try
            {
                var h = new HarmonyLib.Harmony("KerbalCosmos.QuadGuard");
                h.Patch(HarmonyLib.AccessTools.Method(typeof(PQ), "Subdivide"), prefix: new HarmonyLib.HarmonyMethod(typeof(KCGround), "SubPre"), postfix: new HarmonyLib.HarmonyMethod(typeof(KCGround), "SubPost"));
                h.Patch(HarmonyLib.AccessTools.Method(typeof(PQ), "Collapse"), postfix: new HarmonyLib.HarmonyMethod(typeof(KCGround), "ColPost"));
                h.Patch(HarmonyLib.AccessTools.Method(typeof(PQS), "UpdateVisual"), postfix: new HarmonyLib.HarmonyMethod(typeof(KCGround), "VisPost"));
                foreach (string m in new[] { "ResetSphere", "RebuildSphere" }) h.Patch(HarmonyLib.AccessTools.Method(typeof(PQS), m), prefix: new HarmonyLib.HarmonyMethod(typeof(KCGround), "ResetPre"));
                Debug.Log("[KerbalCosmos.Terrain] quad guard: at most " + QUAD_CAP + " live quads per procedural body");
            }
            catch (Exception e) { Debug.LogWarning("[KerbalCosmos.Terrain] quad guard: " + e.Message); }
        }
        // ---- ground material: a copy of a real airless planet's (RSS: Kopernicus' AtmosphericTriplanarZoomRotation), then our own
        // non-repeating ground pictures and grading on it (KCGroundTex); the vertex colours tint it.
        static readonly Dictionary<CelestialBody, bool> ownMat = new Dictionary<CelestialBody, bool>();
        static void Material_(CelestialBody cb, PQS pqs, KCPlanets.Body b)
        {
            try
            {
                if (b == null || b.sp == null) return;
                if (!ownMat.ContainsKey(cb))
                {
                    PQS dp = null; string from = null;
                    foreach (string want in new[] { "Moon", "Mercury", "Mars", "Earth" })
                    {
                        CelestialBody d = FlightGlobals.Bodies != null ? FlightGlobals.Bodies.Find(x => x != null && x.bodyName == want) : null;
                        if (d != null && d.pqsController != null && d.pqsController.surfaceMaterial != null && KCGroundTex.Fits(d.pqsController.surfaceMaterial)) { dp = d.pqsController; from = want; break; }
                    }
                    if (dp == null) { Debug.Log("[KerbalCosmos.Terrain] no real planet with a zooming ground material: template kept"); return; }
                    pqs.surfaceMaterial = new Material(dp.surfaceMaterial);
                    if (dp.fallbackMaterial != null) pqs.fallbackMaterial = new Material(dp.fallbackMaterial);
                    if (dp.lowQualitySurfaceMaterial != null) pqs.lowQualitySurfaceMaterial = new Material(dp.lowQualitySurfaceMaterial);
                    if (dp.mediumQualitySurfaceMaterial != null) pqs.mediumQualitySurfaceMaterial = new Material(dp.mediumQualitySurfaceMaterial);
                    if (dp.highQualitySurfaceMaterial != null) pqs.highQualitySurfaceMaterial = new Material(dp.highQualitySurfaceMaterial);
                    if (dp.ultraQualitySurfaceMaterial != null) pqs.ultraQualitySurfaceMaterial = new Material(dp.ultraQualitySurfaceMaterial);
                    ownMat[cb] = true;
                    if (!matLogged) { matLogged = true; Debug.Log("[KerbalCosmos.Terrain] ground material from " + from + ": " + dp.surfaceMaterial.shader.name); }
                }
                KCGroundTex.Dress(cb, pqs, b);
            }
            catch (Exception e) { Debug.LogWarning("[KerbalCosmos.Terrain] ground material: " + e.Message); }
        }
        /// <summary>The real planet this one looks like from space (its orbit material: with a glowing rim or without).</summary>
        public static string Like(KCPlanets.Body b) { return b == null ? null : b.type == 2 ? "Jupiter" : b.type == 4 ? "Neptune" : b.atmo <= 0 ? "Moon" : b.water > 0 ? "Earth" : "Mars"; }

        // ---- horizon. KSP hides a ground quad when its CENTRE lies beyond a radius that is only right for quads much smaller than
        // the distance (and shrinks with height): from 250 km up, whole chunks at the horizon went missing. For our bodies the
        // radius reaches the true horizon, the peaks behind it and half a quad more.
        static void VisPost(PQS __instance)
        {
            if (!Ours(__instance)) return;
            double R = __instance.radius, h = Math.Max(1.0, __instance.visibleAltitude), lo = Math.Min(R, __instance.radiusMin), hi = Math.Max(R + 1, __instance.radiusMax);
            double ang = Math.Acos(Math.Min(1.0, lo / (R + h))) + Math.Acos(Math.Min(1.0, lo / hi));
            double want = 1.3 * R * Math.Min(Math.PI, 1.25 * ang + 0.16 * h / R + 0.02);
            if (want > __instance.visibleRadius) __instance.visibleRadius = want;
        }

        public static bool Ours(PQS s) { return s != null && s.name != null && s.name.StartsWith("KC_"); }
        static bool SubPre(PQ __instance, ref bool __result)
        {
            PQS s = __instance.sphereRoot; if (!Ours(s)) return true;
            int n; quadN.TryGetValue(s, out n);
            if (n < QUAD_CAP) return true;
            __result = false;
            if (capLog++ < 3)
                Debug.LogWarning("[KerbalCosmos.Terrain] " + s.name + ": " + n + " live quads, no more subdivision (level " + __instance.subdivision + "/" + s.maxLevel + "). PQS target " + (s.target != null ? s.target.name : "none") +
                                 " alt " + s.targetAltitude.ToString("0", CultureInfo.InvariantCulture) + " m, radius " + s.radius.ToString("0", CultureInfo.InvariantCulture) +
                                 ", relTarget " + s.relativeTargetPosition + ", visRad " + s.visRad.ToString("0", CultureInfo.InvariantCulture) + ", threshold " + s.subdivisionThreshold.ToString("0.###", CultureInfo.InvariantCulture));
            return false;
        }
        static void SubPost(PQ __instance, bool __result) { if (__result) { PQS s = __instance.sphereRoot; if (!Ours(s)) return; int n; quadN.TryGetValue(s, out n); quadN[s] = n + 4; } }
        static void ColPost(PQ __instance, bool __result) { if (__result) { PQS s = __instance.sphereRoot; if (!Ours(s)) return; int n; quadN.TryGetValue(s, out n); quadN[s] = Math.Max(0, n - 4); } }
        static void ResetPre(PQS __instance) { if (Ours(__instance)) quadN[__instance] = 0; }
        public static string QuadSummary()
        {
            try { var sb = new System.Text.StringBuilder(); foreach (var kv in quadN) if (kv.Value > 0) sb.Append(kv.Key.name).Append('=').Append(kv.Value).Append(' '); return sb.Length > 0 ? sb.ToString() : "none"; }
            catch (Exception) { return "?"; }
        }
        static readonly Dictionary<CelestialBody, KCGroundMod> mods = new Dictionary<CelestialBody, KCGroundMod>();
        static readonly Dictionary<CelestialBody, int> baseMax = new Dictionary<CelestialBody, int>();
        static bool matLogged;

        /// <summary>Metres per unit of the generator's height (0..1 is all of a planet's relief). Weak gravity carries taller
        /// mountains; worlds with seas or air have deep basins, plateaus and young ranges (Earth 20 km from the trenches to the
        /// peaks, Mars 29), dead ones less for their gravity (the Moon 20 km); never more than 2 % of the radius.</summary>
        public static double ReliefM(KCPlanets.Body b)
        {
            double g = b.massE * 3.986004418e14 / (b.R * b.R), r = (b.water > 0 ? 13e3 : b.atmo > 0 ? 11e3 : 7e3) * Math.Sqrt(9.81 / Math.Max(0.05, g));
            return Math.Min(Math.Max(r, 2.5e3), Math.Min(22e3, 0.02 * b.R));
        }

        // A world of an old save where nothing of the player's stands gets the newer ground; where something does, the ground stays as it
        // was to the metre (bases are built at fixed heights).
        static void Renewed(CelestialBody cb, KCPlanets.Body b)
        {
            if (b == null || b.sp == null || b.sys == null || b.sp[KCTerrain.I_gen] > 1.5f) return;
            try
            {
                if (KCLaunchSites.BuiltOn(cb, b.sys.key)) return; int ix = FlightGlobals.Bodies != null ? FlightGlobals.Bodies.IndexOf(cb) : -1; if (ix < 0) return;
                if (FlightGlobals.Vessels != null) foreach (Vessel v in FlightGlobals.Vessels) if (v != null && v.mainBody == cb && v.LandedOrSplashed) return;
                Game g = HighLogic.CurrentGame; if (g != null && g.flightState != null && g.flightState.protoVessels != null) foreach (ProtoVessel pv in g.flightState.protoVessels) if (pv != null && (pv.landed || pv.splashed) && pv.orbitSnapShot != null && pv.orbitSnapShot.ReferenceBodyIndex == ix) return;
                List<ConfigNode> back = KCProxies.ParkedCraft(b.sys.key); if (back != null) foreach (ConfigNode vn in back) { ConfigNode o = vn.GetNode("ORBIT"); if ((vn.GetValue("landed") == "True" || vn.GetValue("splashed") == "True") && o != null && o.GetValue("REF") == ix.ToString(CultureInfo.InvariantCulture)) return; }
                var p = (float[])b.sp.Clone(); Newer(b, p); if (!(b.water > 0)) { ulong h = (ulong)(b.seed * 7919.0) + 11; p[KCTerrain.I_datum] = (float)Lowest(b, p, () => { h += 0x9E3779B97F4A7C15UL; ulong z = (h ^ (h >> 30)) * 0xBF58476D1CE4E5B9UL; z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL; return ((z ^ (z >> 31)) >> 11) * (1.0 / 9007199254740992.0); }); }
                b.sp = p; Debug.Log("[KerbalCosmos.Terrain] " + b.name + ": nothing of yours stands there, it gets the newer ground");
            }
            catch (Exception e) { Debug.LogWarning("[KerbalCosmos.Terrain] newer ground: " + e.Message); }
        }
        /// <summary>Altitude 0 of a dry world, in relief units.</summary>
        public static double Lowest(KCPlanets.Body b, float[] p, Func<double> rnd) { double lam = KCGroundMod.Shortest(b.R); return KCTerrain.Lowest(p, KCGroundMod.Spec(b, b.R, ReliefM(b), 0.2), KCGroundMod.Drop(lam), rnd); }
        /// <summary>The numbers of the newer ground (KCRelief) for a world: from its own seed, nothing else of it changes.</summary>
        public static void Newer(KCPlanets.Body b, float[] p)
        {
            ulong h = (ulong)(b.seed * 15485863.0) ^ 0x3C6EF372FE94F82BUL; Func<double> R = () => { h ^= h >> 33; h *= 0xff51afd7ed558ccdUL; h ^= h >> 33; h *= 0xc4ceb9fe1a85ec53UL; h ^= h >> 33; h += 0x9E3779B97F4A7C15UL; return ((h ^ (h >> 31)) >> 11) * (1.0 / 9007199254740992.0); }; R();
            bool air = b.atmo > 0, wet = b.water > 0, icy = b.type == 1, lava = b.type == 3; Action<int, double> S = (i, v) => p[i] = (float)v;
            S(KCTerrain.I_gen, 2); S(KCTerrain.I_hilly, wet ? 0.8 + 0.6 * R() : air ? 0.45 + 0.9 * R() : icy ? 0.3 + 0.6 * R() : 0.4 + 0.5 * R());
            // most dead worlds have an old side full of craters and a younger one; a few are the same all over
            S(KCTerrain.I_craterVar, air ? 0.5 * R() : R() < 0.3 ? 0.15 * R() : 0.35 + 0.6 * R());
            // rain leaves no small craters, wind and dust few
            S(KCTerrain.I_craterFine, wet ? 0 : air ? 0.15 + 0.3 * R() : 1); if (!wet) S(KCTerrain.I_craterOct, air ? Math.Max(2, Math.Floor(Math.Log(b.R / Math.Max(1, p[KCTerrain.I_craterFreq]) / 14e3, 2)) + 1) : 15);
            S(KCTerrain.I_valley, wet ? 0.75 + 0.5 * R() : lava ? 0 : air && R() < 0.65 ? 0.5 + 0.8 * R() : 0);
            S(KCTerrain.I_mesa, air && !wet && !lava && R() < 0.6 ? 0.2 + 0.8 * R() : wet && R() < 0.2 ? 0.15 + 0.3 * R() : 0);
            S(KCTerrain.I_grooved, icy && !air && R() < 0.6 ? 0.25 + 0.75 * R() : 0);
            S(KCTerrain.I_dunes, air && !wet && !lava && R() < 0.65 ? 0.3 + 0.7 * R() : 0); if (p[KCTerrain.I_dunes] > 0) S(KCTerrain.I_duneMagn, 0);
        }

        // what PQS.StartSphere does (both private): pick up its mods as they are now, rebuild the vertex build path
        static void Rewire(PQS pqs)
        {
            var bf = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
            typeof(PQS).GetMethod("SetupMods", bf, null, Type.EmptyTypes, null).Invoke(pqs, null);
            typeof(PQS).GetMethod("SetupBuildDelegates", bf, null, new[] { typeof(bool) }, null).Invoke(pqs, new object[] { false });
        }
        static readonly Dictionary<CelestialBody, double> builtR = new Dictionary<CelestialBody, double>();
        // This body has another ground: what KSP has built of the old one goes, shown or not (KSP itself only forgets the ground
        // of a body the craft leaves while low over it). The new one is built at once under the craft, else when the craft gets there.
        static void Renew(CelestialBody cb, PQS pqs)
        {
            if (!pqs.isStarted && !pqs.isAlive) return;                                        // nothing built: it is waiting already
            if (pqs.isActive && FlightGlobals.currentMainBody == cb) pqs.RebuildSphere(); else pqs.ResetAndWait();
        }
        public static KCGroundMod ModOf(CelestialBody cb) { KCGroundMod m; return cb != null && mods.TryGetValue(cb, out m) ? m : null; }
        public static void Attach(CelestialBody cb, KCPlanets.Body b, double R, double mu)
        {
            InstallGuard();
            PQS pqs = cb != null ? cb.pqsController : null; if (pqs == null) return;
            try
            {
                Renewed(cb, b); KCGroundMod m;
                if (!mods.TryGetValue(cb, out m) || m == null)
                {
                    m = pqs.GetComponentInChildren<KCGroundMod>(true);
                    if (m == null)
                    {
                        var go = new GameObject("KCGround");
                        go.transform.parent = pqs.transform; go.transform.localPosition = Vector3.zero; go.transform.localRotation = Quaternion.identity;
                        go.layer = pqs.gameObject.layer;
                        m = go.AddComponent<KCGroundMod>();
                        m.sphere = pqs; m.modEnabled = true; m.order = 99999;                    // after the template's own, before Kerbal Konstructs' flattened ground (100000)
                        Rewire(pqs);
                    }
                    mods[cb] = m; m.body = cb; baseMax[cb] = pqs.maxLevel;
                }
                bool had = m.HasTerrain;
                double relief = b != null && b.sp != null ? ReliefM(b) : 0;
                m.Set(b != null && b.sp != null ? b : null, relief, R);
                // ~80 m between vertices at the finest level (a quad side is a quarter circumference / 2^level, 14 segments)
                // v61: ~20 m (was 80): with km-high crater walls the 80 m mesh sat up to 26 m below KSP's own terrain height
                // (PQS.GetSurfaceHeight: camera floor, landing, quickload), and finer ground looks like KSP's up close
                int lvl = (int)Math.Round(Math.Log(0.5 * Math.PI * R / (14 * 20.0), 2));
                int b0; baseMax.TryGetValue(cb, out b0);
                pqs.maxLevel = Math.Max(b0, Math.Min(17, lvl));                             // (17: the largest super-Earths; at 15 their ground had a corner every 70 m)
                // KSP lets the ground get finer only as far as the craft's speed allows (0.03 of the smallest piece a frame): at 30 frames a second, or in
                // time warp, a low orbit went over huge flat pieces. Ours builds quickly enough for more
                pqs.maxQuadLenghtsPerFrame = 0.12f;
                Material_(cb, pqs, b);
                if (KCLaunchSites.Decals(cb, b != null && b.sys != null ? b.sys.key : -1)) Rewire(pqs);
                pqs.mapMaxHeight = relief;
                // v60: KSP culls quads against the horizon of radiusMax (stock: radius + its mods' highest point); left at the
                // bare radius, mountains above it popped in and out
                if (m.HasTerrain) { pqs.radiusMin = R + Math.Max(-0.6 * relief, m.GetVertexMinHeight()) - 250; pqs.radiusMax = R + m.GetVertexMaxHeight() + 250; pqs.radiusDelta = pqs.radiusMax - pqs.radiusMin; pqs.radiusSquared = R * R; }
                // seas: KSP's own ocean (splashdown, buoyancy, underwater) at the radius; scatterer draws the water
                bool sea = b != null && b.sp != null && b.water > 0;
                cb.ocean = sea; if (sea) cb.oceanDensity = 1.0;
                double was; bool resized = !builtR.TryGetValue(cb, out was) || Math.Abs(was - R) > 1e-3; builtR[cb] = R;
                if (had || m.HasTerrain || resized) Renew(cb, pqs);
                // science biomes from the terrain
                if (m.HasTerrain) { var bm = ScriptableObject.CreateInstance<KCBiomeMap>(); bm.Setup(m, b != null && b.atmo > 0); cb.BiomeMap = bm; }
                else cb.BiomeMap = null;
                if (b != null) Debug.Log("[KerbalCosmos.Terrain] " + b.name + ": " + (m.HasTerrain ? "terrain, relief " + (relief / 1000).ToString("0.#") + " km/unit, sea " + (b.water > 0 ? "yes" : "no") : "no solid surface (gas)") + ", maxLevel " + pqs.maxLevel);
            }
            catch (Exception e) { Debug.LogError("[KerbalCosmos.Terrain] attach failed: " + e); }
        }

        public static bool SurfaceAlt(CelestialBody cb, Vector3d world, out double alt)
        {
            alt = 0; PQS pqs = cb != null ? cb.pqsController : null; if (pqs == null) return false;
            Vector3d rad = (world - cb.position).normalized;
            Vector3d local = QuaternionD.Inverse(pqs.transform.rotation) * rad;
            alt = pqs.GetSurfaceHeight(local) - cb.Radius;
            return true;
        }
    }
}

namespace KerbalCosmos
{
    /// <summary>v60: craft landed on a procedural body before its terrain changed (new relief, band-limited heights) are set
    /// back on the ground at their saved height above it when they load, instead of buried (exploding) or floating.</summary>
    [KSPAddon(KSPAddon.Startup.Flight, false)]
    public class KCGroundSnap : MonoBehaviour
    {
        float activeAt;
        // v61: instance handlers (KSP's EventData threw on a static method: the snap never ran)
        void Start() { GameEvents.onVesselLoaded.Add(OnLoaded); GameEvents.onCrewOnEva.Add(OnEva); activeAt = Time.time + 2f; }
        void OnDestroy() { GameEvents.onVesselLoaded.Remove(OnLoaded); GameEvents.onCrewOnEva.Remove(OnEva); }
        void OnLoaded(Vessel v) { Snap(v); }
        // on EVA from a craft on a proxy body, that craft becomes the target: KSP's target marker shows where it is
        void OnEva(GameEvents.FromToAction<Part, Part> a)
        {
            try
            {
                Vessel ship = a.from != null ? a.from.vessel : null;
                if (ship == null || ship.mainBody == null || !KCCam.IsProxy(ship.mainBody)) return;
                StartCoroutine(TargetLater(ship));
            }
            catch (Exception e) { Debug.LogWarning("[KerbalCosmos.Terrain] eva target: " + e.Message); }
        }
        System.Collections.IEnumerator TargetLater(Vessel ship)
        {
            yield return new WaitForSeconds(0.5f);
            if (ship != null && FlightGlobals.fetch != null && FlightGlobals.ActiveVessel != ship) FlightGlobals.fetch.SetVesselTarget(ship);
        }
        void Update()
        {
            if (activeAt > 0 && Time.time > activeAt) { activeAt = -1; Snap(FlightGlobals.ActiveVessel); }
        }
        // KSP lays the pictures of the ground by a place that it adds up while the origin moves with the craft, and gives it to the
        // graphics card in single precision. After an orbit's worth of flight that is a million metres, a quarter of a metre a step:
        // the ground turned into plain squares. The pictures of our planets repeat after 4 m times powers of 4 (KCGroundTex), so whole
        // multiples of a large one can be taken off without anything moving.
        void LateUpdate()
        {
            try
            {
                Vessel v = FlightGlobals.ActiveVessel; if (v == null || v.mainBody == null || KCGround.ModOf(v.mainBody) == null) return; if (FlightCamera.fetch != null && !KCCam.LocalParked) KCGroundTex.Height(Math.Max(0, v.mainBody.GetAltitude(FlightCamera.fetch.transform.position) - Math.Max(0, v.terrainAltitude))); Vector3d o = FloatingOrigin.TerrainShaderOffset; double P = v.altitude < 3e4 ? 65536 : 262144, m = 0.75 * P; if (Math.Abs(o.x) < m && Math.Abs(o.y) < m && Math.Abs(o.z) < m) return;
                FloatingOrigin.TerrainShaderOffset = new Vector3d(o.x - Math.Round(o.x / P) * P, o.y - Math.Round(o.y / P) * P, o.z - Math.Round(o.z / P) * P);
            }
            catch (Exception) { }
        }
        static void Snap(Vessel v)
        {
            try
            {
                if (v == null || !v.Landed || v.mainBody == null || !KCCam.IsProxy(v.mainBody) || !v.packed) return;
                KCGroundMod m = KCGround.ModOf(v.mainBody); if (m == null || !m.HasTerrain || v.mainBody.pqsController == null) return;
                double terr = v.mainBody.TerrainAltitude(v.latitude, v.longitude, false);
                double above = v.altitude - terr;
                double keep = v.protoVessel != null && v.protoVessel.height > 0 && v.protoVessel.height < 60 ? v.protoVessel.height : 2.0;
                bool near = above > -0.3 && above < keep + 25;
                if (near && (Math.Abs(above - keep) < 0.6 || KCLaunchSites.BaseNear(v.mainBody, v.latitude, v.longitude))) return;      // where it was, or on a building: fine
                v.PQSminLevel = v.PQSmaxLevel = 0;                                                   // KSP then puts it down on the ground itself when it wakes up
                if (near) return; double alt = terr + keep;
                Debug.Log("[KerbalCosmos.Terrain] " + v.vesselName + " landed on " + v.mainBody.bodyName + " " + above.ToString("0.0") + " m from the ground (terrain changed): set " + keep.ToString("0.0") + " m above it");
                v.altitude = alt; if (v.protoVessel != null) v.protoVessel.altitude = alt;
                v.SetPosition(v.mainBody.GetWorldSurfacePosition(v.latitude, v.longitude, alt));
            }
            catch (Exception e) { KCOops.Log("Terrain.Snap", e); }
        }
    }
}
