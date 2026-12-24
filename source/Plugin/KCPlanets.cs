// KerbalCosmos: procedural planetary systems (skeleton) for every star except the Sun.
// Each star near the camera gets a deterministic system seeded by its id: planets (and moons of the giants) on Keplerian
// orbits around it, moving with KSP's universal time. Far away a planet is a point of reflected starlight (in the NEAR
// star pass); once its disc is resolved it is drawn as a lit sphere (kc_planet.hlsl) and the camera cannot enter it.
// Planets are selectable (Picker) and reachable with G like any star.
// The generator follows published exoplanet statistics (see Generate); surfaces come from KCTerrain.
using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using KerbalCosmos;

namespace KerbalCosmos
{
    public static partial class KCPlanets
    {
        public class Body
        {
            public string name; public int type;            // 0 rocky, 1 icy, 2 gas giant, 3 lava, 4 ice giant
            public double a, e, inc, node, argp, M0, periodDays; // a in AU (moons: about their planet)
            public double R, massE, teq; public float albedo, water, icecap, atmo, bands, seed;
            public Color c1, c2, ca, c3, c4, cloudTint = Color.white, plantTint = Color.white; public float cloudCover = 1f, rockAmt = 1f, plantAmt = 1f, treeAmt = 1f; public Body parent; public List<Body> moons = new List<Body>();
            public Vector3d pos;                             // frame-local pc, this frame (coarse: picking)
            public Vector3d off;                             // metres from the star, equatorial axes (precise)
            public Vector3d rel;                             // pc from the camera, equatorial axes (precise: drawing)
            public Sys sys;
            public float[] sp;   // terrain parameters (KCTerrain.SetParams order); null: no solid surface
            public Vector3d axis = new Vector3d(0, 0, 1);            // a giant's axis (equatorial axes); all others turn about the pole, as KSP has it
            public bool ring; public double rIn, rOut; public Vector3d ru, rv, rn; public Color rc; public float rOpac;
            public double pix;
        }
        public class Sys { public KCTime.Path path; public int star; public long key; public Vector3d starLocal, starOrigin; public string starName; public double massSol, L, Lv, teff; public int gen = 1;            // L: all of its light, Lv: the visible part
             public Vector3d n, u, v; public List<Body> bodies = new List<Body>(); }

        static readonly Dictionary<long, Sys> cache = new Dictionary<long, Sys>();   // by a stable star key (proc indices change with every scan)
        public static readonly List<Body> Visible = new List<Body>();       // this frame: all bodies of the systems near the camera
        static readonly List<Sys> active = new List<Sys>();
        /// <summary>Systems within 0.05 pc of the camera this frame (with or without planets).</summary>
        public static List<Sys> Active { get { return active; } }
        static int prog = -1, vb = -1, ib = -1, nIdx, pMask = -1, pRing = -1, rvb = -1, rib = -1, rIdx; static bool ok;
        // a planet's constant buffer (kc_planet.hlsl): 48 floats of view, light and colour, BodyRot, the ring
        const int C_ROT = 48, C_RING = 64, C_SUN = 72, C_SIZE = 76; static readonly float[] air = new float[16];
        const double AU_PC = 1.0 / 206264.80624709636, RE = 6.371e6;

        public static void Init(string dir)
        {
            try
            {
                string sf = Path.Combine(dir, "Shaders/kc_planet.hlsl");
                if (!File.Exists(sf)) { Debug.Log("[KerbalCosmos.KCPlanets] shader missing: planets stay points"); }
                else
                {
                    string src = File.ReadAllText(sf);
                    prog = KCR.KCR_CreateProgram("kc_planet", src, "3", 0); pMask = KCR.KCR_CreateProgram("kc_planet_mask", "#define MASK 1\n" + src, "3", 0);
                    if (prog < 0 || pMask < 0) { prog = -1; Debug.LogWarning("[KerbalCosmos.KCPlanets] " + KCR.LastError()); }
                    pRing = KCR.KCR_CreateProgram("kc_planet_ring", "#define RING 1\n" + src, "3", 0); KCMapStore.Init(dir); KCBake.Init(dir);
                    if (pRing < 0) Debug.LogWarning("[KerbalCosmos.KCPlanets] ring: " + KCR.LastError());
                    // ring annulus: (cos, sin, 0 inner / 1 outer)
                    const int NS = 256; var rv = new List<float>(); var ri = new List<uint>();
                    for (int k = 0; k <= NS; k++) { double t = 2 * Math.PI * k / NS; float c = (float)Math.Cos(t), sn = (float)Math.Sin(t); rv.Add(c); rv.Add(sn); rv.Add(0); rv.Add(c); rv.Add(sn); rv.Add(1); }
                    for (int k = 0; k < NS; k++) { uint p0 = (uint)(2 * k); ri.Add(p0); ri.Add(p0 + 1); ri.Add(p0 + 2); ri.Add(p0 + 2); ri.Add(p0 + 1); ri.Add(p0 + 3); }
                    int rn = rv.Count / 3; rIdx = ri.Count; rvb = KCR.KCR_CreateVB(12, rn); rib = KCR.KCR_CreateIB(rIdx);
                    var rbytes = new byte[rn * 12]; Buffer.BlockCopy(rv.ToArray(), 0, rbytes, 0, rbytes.Length);
                    KCR.KCR_UploadVB(rvb, rbytes, rn); KCR.KCR_UploadIB(rib, ri.ToArray(), rIdx);
                }
                const int NLAT = 64, NLON = 128;
                var vv = new List<float>(); var idx = new List<uint>();
                for (int a = 0; a <= NLAT; a++)
                {
                    double th = Math.PI * a / NLAT;
                    for (int b = 0; b <= NLON; b++) { double ph = 2 * Math.PI * b / NLON; vv.Add((float)(Math.Sin(th) * Math.Cos(ph))); vv.Add((float)(Math.Sin(th) * Math.Sin(ph))); vv.Add((float)Math.Cos(th)); }
                }
                for (int a = 0; a < NLAT; a++)
                    for (int b = 0; b < NLON; b++)
                    {
                        uint p = (uint)(a * (NLON + 1) + b), q = p + NLON + 1;
                        idx.Add(p); idx.Add(q); idx.Add(p + 1); idx.Add(p + 1); idx.Add(q); idx.Add(q + 1);
                    }
                int nv = vv.Count / 3; nIdx = idx.Count;
                vb = KCR.KCR_CreateVB(12, nv); ib = KCR.KCR_CreateIB(nIdx);
                var bytes = new byte[nv * 12]; Buffer.BlockCopy(vv.ToArray(), 0, bytes, 0, bytes.Length);
                KCR.KCR_UploadVB(vb, bytes, nv); KCR.KCR_UploadIB(ib, idx.ToArray(), nIdx);
                ok = vb >= 0 && ib >= 0;
                KCDiscAir.Init(dir);
                Debug.Log("[KerbalCosmos.KCPlanets] procedural planets ready" + (prog >= 0 ? "" : " (points only)"));
            }
            catch (Exception e) { Debug.LogWarning("[KerbalCosmos.KCPlanets] init failed: " + e.Message); }
        }

        // ---------------- generation ----------------
        // Kerbal Cosmos system generator, built from published exoplanet statistics:
        //   occurrence: most Sun-like and cooler stars host planets (Kepler); hot massive stars keep them less often;
        //   number: surveys miss most small and far planets, so systems go up to what the Solar System has, and beyond;
        //   inner edge: where dust sublimates (~1500 K, a = 0.034 AU sqrt(L)), never inside 3 stellar radii;
        //   spacing: neighbouring orbits log-normal around a ratio of 1.7 in distance (period ratio ~2.2, as in the Solar
        //   System and wide Kepler pairs), never closer than ~10 mutual Hill radii;
        //   masses: small rocky planets and super-Earths dominate inside the snow line (2.7 AU sqrt(L)), giants appear
        //   mostly beyond it, hot Jupiters are rare; radii from the Chen & Kipping (2017) mass-radius relation;
        //   eccentricities and inclinations: Rayleigh distributions (sigma 0.04 and 1.5 degrees) as in compact multis;
        //   moons of giants: a few large moons from 5 to 40 planet radii carrying ~1e-4 of the planet's mass (Canup & Ward);
        //   moons of rocky planets: now and then one or two, left by great impacts, well inside the planet's Hill sphere.
        static ulong st;
        static double U() { st ^= st << 13; st ^= st >> 7; st ^= st << 17; return (st >> 11) * (1.0 / 9007199254740992.0); }
        static double Gauss() { return Math.Sqrt(-2 * Math.Log(Math.Max(1e-12, U()))) * Math.Cos(2 * Math.PI * U()); }
        static double Clamp(double x, double lo, double hi) { return x < lo ? lo : (x > hi ? hi : x); }
        static double Rayleigh(double sigma) { return sigma * Math.Sqrt(-2 * Math.Log(Math.Max(1e-12, U()))); }
        static double LogU(double lo, double hi) { return lo * Math.Pow(hi / lo, U()); }
        static Color Col(double r, double g, double b) { return new Color((float)r, (float)g, (float)b); }
        static Color Jit(Color c, double j) { return new Color(Mathf.Clamp01(c.r + (float)((U() - 0.5) * j)), Mathf.Clamp01(c.g + (float)((U() - 0.5) * j)), Mathf.Clamp01(c.b + (float)((U() - 0.5) * j))); }
        static readonly string[] Letters = { "b", "c", "d", "e", "f", "g", "h", "i", "j", "k", "l", "m" };
        static readonly string[] Roman = { "I", "II", "III", "IV", "V", "VI", "VII", "VIII" };

        /// <summary>Chen and Kipping (2017): radius in Earth radii from mass in Earth masses (terran, neptunian, jovian).</summary>
        public static double RadiusE(double M)
        {
            if (M <= 2.04) return 1.008 * Math.Pow(M, 0.279);
            if (M <= 131.6) return 0.808 * Math.Pow(M, 0.589);
            return 17.74 * Math.Pow(M, -0.044);
        }

        /// <summary>The planets of a star, always the same ones. L: its visible light.</summary>
        static Sys Generate(long key, int star, string starName, double L, double teff, double massSol)
        {
            Sys s; if (kept.TryGetValue(key, out s)) { if (star >= 0) s.star = star; return s; }
            s = OldAgain(key, star); if (s != null) return s;
            return Old(key, starName) ? First(key, star, starName, L, teff, Math.Pow(Math.Max(L, 1e-4), 1 / 3.5)) : Second(key, star, starName, L, teff, massSol);
        }
        // the first edition: not to be changed (saved games of its time)
        static Sys First(long key, int star, string starName, double L, double teff, double massSol)
        {
            Sys s;
            s = new Sys { star = star, key = key, starName = starName, L = Math.Max(L, 1e-6), Lv = L, teff = teff, massSol = Math.Max(0.08, massSol) };
            st = 0x9E3779B97F4A7C15UL ^ ((ulong)key * 0xBF58476D1CE4E5B9UL) ^ ((ulong)key >> 29); if (st == 0) st = 1; for (int k = 0; k < 4; k++) U();
            // orbital plane: a random orientation
            double z = 2 * U() - 1, ph = 2 * Math.PI * U(), rr = Math.Sqrt(1 - z * z);
            s.n = new Vector3d(rr * Math.Cos(ph), rr * Math.Sin(ph), z);
            s.u = Math.Abs(s.n.z) < 0.9 ? Vector3d.Cross(s.n, new Vector3d(0, 0, 1)).normalized : Vector3d.Cross(s.n, new Vector3d(1, 0, 0)).normalized;
            s.v = Vector3d.Cross(s.n, s.u);
            if (teff > 35000 || U() < (teff > 10000 ? 0.35 : teff > 7000 ? 0.15 : 0.06)) return s;         // no planets
            int n = Math.Min(Letters.Length, 3 + (int)(-Math.Log(Math.Max(1e-9, U())) * 3.4));
            double Rsun = Math.Sqrt(Math.Max(s.L, 1e-6)) * Math.Pow(5772.0 / Math.Max(1000, teff), 2);      // R* in Sun radii (L = R^2 T^4)
            double aIn = Math.Max(0.034 * Math.Sqrt(s.L), 3 * Rsun * 0.00465047);
            double snow = 2.7 * Math.Sqrt(s.L), a = aIn * LogU(1.5, 12);
            double prevM = 0;
            for (int k = 0; k < n && k < Letters.Length && s.bodies.Count < MOST; k++)
            {
                var b = new Body { name = starName + " " + Letters[k] };
                double teq = 278.6 * Math.Pow(s.L, 0.25) / Math.Sqrt(a);
                double pGiant = a > snow ? 0.3 : 0.012, pIce = a > snow ? 0.3 : 0.12, r = U(), lm;
                if (r < pGiant) { b.type = 2; lm = Clamp(2.5 + 0.35 * Gauss(), 1.9, 3.7); }
                else if (r < pGiant + pIce) { b.type = 4; lm = Clamp(1.2 + 0.25 * Gauss(), 0.6, 1.8); }
                else { b.type = 0; lm = Clamp(-0.2 + 0.6 * Gauss(), -2.0, 1.0); }
                b.massE = Math.Pow(10, lm);
                // stability: at least ~10 mutual Hill radii from the previous planet
                if (k > 0)
                {
                    double mu = (b.massE + prevM) * 3.0034e-6 / s.massSol, rh = Math.Pow(mu / 3, 1.0 / 3);
                    a = Math.Max(a, s.bodies[s.bodies.Count - 1].a * (1 + 10 * rh) / (1 - 5 * rh));
                    teq = 278.6 * Math.Pow(s.L, 0.25) / Math.Sqrt(a);
                }
                b.a = a; b.e = Math.Min(0.5, Rayleigh(0.04)); b.inc = Rayleigh(1.5) * Math.PI / 180; b.node = 2 * Math.PI * U(); b.argp = 2 * Math.PI * U(); b.M0 = 2 * Math.PI * U();
                b.periodDays = 365.25 * Math.Sqrt(a * a * a / s.massSol);
                b.teq = teq;
                if (b.type == 0) b.type = b.teq > 900 ? 3 : b.teq < 150 ? 1 : 0;
                Dress(b);
                s.bodies.Add(b); b.sys = s; prevM = b.massE;
                if ((b.type == 2 || b.type == 4) && U() < (b.type == 2 ? 0.35 : 0.6))                     // rings
                {
                    b.ring = true; b.rIn = 1.2 + 0.5 * U(); b.rOut = b.rIn + 0.4 + 1.4 * U();
                    double ob = (b.type == 4 ? 90 : 30) * U() * Math.PI / 180, oa = 2 * Math.PI * U();
                    b.rn = (s.n * Math.Cos(ob) + (s.u * Math.Cos(oa) + s.v * Math.Sin(oa)) * Math.Sin(ob)).normalized;
                    b.ru = Math.Abs(b.rn.z) < 0.9 ? Vector3d.Cross(b.rn, new Vector3d(0, 0, 1)).normalized : Vector3d.Cross(b.rn, new Vector3d(1, 0, 0)).normalized;
                    b.rv = Vector3d.Cross(b.rn, b.ru);
                    b.rc = Jit(Color.Lerp(b.c1, new Color(0.8f, 0.75f, 0.65f), 0.5f), 0.15); b.rOpac = (float)(0.4 + 0.6 * U());
                    b.rc = Color.Lerp(b.rc, new Color(0.82f, 0.76f, 0.66f), 0.5f);                         // water ice rings: pale, the planet's tint only
                }
                double hill = b.a * (1 - b.e) * Math.Pow(b.massE * 3.0034e-6 / (3 * s.massSol), 1.0 / 3) * KCCatalog.AU, far = 0.3 * hill;      // moons farther out than this get lost
                if (b.type == 2 || b.type == 4)                                                 // regular moons of the giants
                {
                    int nm = Math.Min(Roman.Length, (b.type == 2 ? 2 : 1) + (int)(U() * (b.type == 2 ? 6 : 4)));
                    double ma = b.R * (5 + 4 * U()), share = b.massE * 2e-4;
                    for (int q = 0; q < nm && ma < Math.Min(far, b.R * 60); q++)
                    {
                        Moon(s, b, q, ma, Clamp(share / nm * Math.Exp(0.8 * Gauss()), 1e-5, 0.3), 0.008, 0.5);
                        ma *= Math.Pow(Clamp(Math.Exp(Math.Log(2.0) + 0.2 * Gauss()), 1.4, 3.5), 2.0 / 3);   // period ratios near 2 (resonant chains)
                    }
                }
                else if (b.massE > 0.05 && U() < 0.42)
                {
                    int nm = U() < 0.3 ? 2 : 1; double ma = b.R * LogU(9, 45);
                    for (int q = 0; q < nm && ma < far; q++) { Moon(s, b, q, ma, b.massE * LogU(2e-5, 0.02), 0.02, 4); ma *= 1.7 + 1.5 * U(); }
                }
                a *= Clamp(Math.Exp(Math.Log(1.7) + 0.3 * Gauss()), 1.2, 4.0);
            }
            Grounds(s); return s;
        }

        const int MOST = 24;                                                                    // as many bodies as KSP can hold for a system (KCProxies' pool)
        static void Moon(Sys s, Body b, int q, double ma, double mass, double ecc, double inc)
        {
            if (s.bodies.Count >= MOST) return; var m = new Body { name = b.name + " " + Roman[q], parent = b };
            m.a = ma / KCCatalog.AU; m.e = Math.Min(0.1, Rayleigh(ecc)); m.inc = Rayleigh(inc) * Math.PI / 180; m.node = 2 * Math.PI * U(); m.argp = 2 * Math.PI * U(); m.M0 = 2 * Math.PI * U();
            m.periodDays = 365.25 * Math.Sqrt(m.a * m.a * m.a / (b.massE * 3.0034e-6));             // (the planet's mass in Suns)
            m.teq = b.teq; m.massE = mass; m.type = m.teq < 200 ? 1 : m.teq > 900 ? 3 : 0;
            Dress(m); b.moons.Add(m); s.bodies.Add(m); m.sys = s;
        }

        // ---- systems a saved game has craft in keep the planets they had, whatever a later version makes of the star
        static readonly Dictionary<long, Sys> kept = new Dictionary<long, Sys>();
        /// <summary>Another saved game: nothing is kept but what it brings.</summary>
        public static void Forget() { kept.Clear(); cache.Clear(); looks.Clear(); }
        public static void Keep(Sys s) { if (s != null) { kept[s.key] = s; cache[s.key] = s; } }
        static readonly System.Globalization.CultureInfo IC = System.Globalization.CultureInfo.InvariantCulture;
        static string Join(params double[] v) { var t = new System.Text.StringBuilder(); foreach (double x in v) { if (t.Length > 0) t.Append(','); t.Append(x.ToString("R", IC)); } return t.ToString(); }
        static string Join(params Color[] v) { var t = new System.Text.StringBuilder(); foreach (Color c in v) { if (t.Length > 0) t.Append(','); t.Append(c.r.ToString("R", IC)).Append(',').Append(c.g.ToString("R", IC)).Append(',').Append(c.b.ToString("R", IC)); } return t.ToString(); }
        static double[] Split(ConfigNode n, string key, int need)
        {
            string t = n.GetValue(key); if (t == null) throw new Exception("no " + key); string[] q = t.Split(','); if (q.Length < need) throw new Exception(key + " is too short"); var r = new double[q.Length]; for (int i = 0; i < r.Length; i++) r[i] = double.Parse(q[i], System.Globalization.NumberStyles.Float, IC); return r;
        }
        static Color C3(double[] v, int i) { return new Color((float)v[i], (float)v[i + 1], (float)v[i + 2]); }
        static Vector3d V3(double[] v, int i) { return new Vector3d(v[i], v[i + 1], v[i + 2]); }
        public static void Write(ConfigNode n, Sys s)
        {
            n.AddValue("gen", s.gen.ToString(IC)); n.AddValue("Lv", s.Lv.ToString("R", IC)); n.AddValue("plane", Join(s.n.x, s.n.y, s.n.z, s.u.x, s.u.y, s.u.z, s.v.x, s.v.y, s.v.z));
            for (int i = 0; i < s.bodies.Count; i++)
            {
                Body b = s.bodies[i]; ConfigNode c = n.AddNode("BODY"); c.AddValue("name", b.name); if (b.parent != null) c.AddValue("of", s.bodies.IndexOf(b.parent).ToString(IC)); c.AddValue("type", b.type.ToString(IC));
                c.AddValue("orbit", Join(b.a, b.e, b.inc, b.node, b.argp, b.M0, b.periodDays)); c.AddValue("size", Join(b.R, b.massE, b.teq)); c.AddValue("state", Join((double)b.albedo, b.water, b.icecap, b.atmo, b.bands, b.seed));
                c.AddValue("colours", Join(b.c1, b.c2, b.ca, b.c3, b.c4, b.cloudTint, b.plantTint)); c.AddValue("cover", Join((double)b.cloudCover, b.rockAmt, b.plantAmt, b.treeAmt));
                if (b.axis.z != 1) c.AddValue("axis", Join(b.axis.x, b.axis.y, b.axis.z));
                if (b.ring) c.AddValue("ring", Join(b.rIn, b.rOut, b.rn.x, b.rn.y, b.rn.z, b.ru.x, b.ru.y, b.ru.z, b.rv.x, b.rv.y, b.rv.z, b.rc.r, b.rc.g, b.rc.b, b.rOpac));
                if (b.sp != null) { var g = new double[b.sp.Length]; for (int k = 0; k < g.Length; k++) g[k] = b.sp[k]; c.AddValue("ground", KCTerrain.Sig + ":" + Join(g)); }
            }
        }
        /// <summary>The planets a saved game has written down for a star (null: none written).</summary>
        static Sys Read(ConfigNode n, long key, string starName, double L, double teff, double massSol)
        {
            ConfigNode[] bs = n != null ? n.GetNodes("BODY") : null; if (bs == null || (bs.Length == 0 && !n.HasValue("plane"))) return null;
            var s = new Sys { star = -1, key = key, starName = starName, L = Math.Max(L, 1e-6), teff = teff, massSol = Math.Max(0.02, massSol) }; double[] v = n.HasValue("Lv") ? Split(n, "Lv", 1) : new[] { L }; s.Lv = v[0]; int.TryParse(n.GetValue("gen") ?? "1", out s.gen); v = Split(n, "plane", 9); s.n = V3(v, 0); s.u = V3(v, 3); s.v = V3(v, 6);
            foreach (ConfigNode c in bs)
            {
                var b = new Body { name = c.GetValue("name"), type = int.Parse(c.GetValue("type"), IC), sys = s }; int of; if (int.TryParse(c.GetValue("of") ?? "", out of) && of >= 0 && of < s.bodies.Count) { b.parent = s.bodies[of]; b.parent.moons.Add(b); }
                v = Split(c, "orbit", 7); b.a = v[0]; b.e = v[1]; b.inc = v[2]; b.node = v[3]; b.argp = v[4]; b.M0 = v[5]; b.periodDays = v[6]; v = Split(c, "size", 3); b.R = v[0]; b.massE = v[1]; b.teq = v[2];
                v = Split(c, "state", 6); b.albedo = (float)v[0]; b.water = (float)v[1]; b.icecap = (float)v[2]; b.atmo = (float)v[3]; b.bands = (float)v[4]; b.seed = (float)v[5];
                v = Split(c, "colours", 21); b.c1 = C3(v, 0); b.c2 = C3(v, 3); b.ca = C3(v, 6); b.c3 = C3(v, 9); b.c4 = C3(v, 12); b.cloudTint = C3(v, 15); b.plantTint = C3(v, 18); v = Split(c, "cover", 4); b.cloudCover = (float)v[0]; b.rockAmt = (float)v[1]; b.plantAmt = (float)v[2]; b.treeAmt = (float)v[3];
                if (c.HasValue("axis")) { v = Split(c, "axis", 3); b.axis = V3(v, 0); }
                if (c.HasValue("ring")) { v = Split(c, "ring", 15); b.ring = true; b.rIn = v[0]; b.rOut = v[1]; b.rn = V3(v, 2); b.ru = V3(v, 5); b.rv = V3(v, 8); b.rc = C3(v, 11); b.rOpac = (float)v[14]; }
                if (b.type == 0 || b.type == 1 || b.type == 3)
                {
                    // the ground as it was; if the ground is made in another way by now, new ground for the same planet
                    b.sp = KCTerrain.FromText(c.GetValue("ground"));
                }
                s.bodies.Add(b);
            }
            Grounds(s); return s;
        }

        // ---- terrain parameters (KCTerrain) from what the body is: size, gravity, temperature, air, water.
        // Craters: simple bowls with depth/diameter ~1/5 up to a transition diameter that scales with 1/g (15 km on the Moon),
        // shallower complex craters above it; airless old surfaces are saturated, air, water and young ice erase them.
        // Mountains need tectonics (large, warm, wet worlds); canyons, dunes and polar caps need air; icy moons crack.
        static float[] TerrainParams(Body b)
        {
            var p = new float[KCTerrain.NumParams];
            ulong vh = (ulong)(b.seed * 2654435761.0) ^ 0xC0FFEE1234567UL; HU(ref vh);
            Func<double> R = () => HU(ref vh);
            Func<double, double, double> Rg = (lo, hi) => lo + (hi - lo) * R();
            Action<int, double> S = (i, v) => p[i] = (float)v;
            double Rm = b.R, mu = b.massE * 3.986004418e14, g = mu / (Rm * Rm);
            double relief = KCGround.ReliefM(b), Rr = Rm / relief;
            bool air = b.atmo > 0, wet = b.water > 0, icy = b.type == 1, lava = b.type == 3;
            bool big = b.massE > 0.3;
            S(KCTerrain.I_offX, Rg(-0.9, 0.9)); S(KCTerrain.I_offY, Rg(-0.9, 0.9)); S(KCTerrain.I_offZ, Rg(-0.9, 0.9));
            S(KCTerrain.I_seed, Math.Floor(R() * 8000000));
            double baseF = Rg(1.0, 2.2);
            S(KCTerrain.I_baseFreq, baseF); S(KCTerrain.I_detailOct, Math.Log(Rm / 80.0 / baseF, 2));
            S(KCTerrain.I_warp, Rg(0.15, 0.4)); S(KCTerrain.I_shelf, Rg(0.03, 0.08));
            S(KCTerrain.I_contMagn, wet ? Rg(0.22, 0.3) : icy ? Rg(0.03, 0.08) : air ? Rg(0.15, 0.25) : Rg(0.06, 0.14));
            S(KCTerrain.I_contSharp, Rg(0, 0.5));
            S(KCTerrain.I_terrace, R() < 0.1 ? Rg(0.3, 0.7) : 0);
            // mountains: tectonic belts on big wet worlds, lower and rarer elsewhere
            double mm = wet && big ? Rg(0.32, 0.55) : air ? (R() < 0.7 ? Rg(0.1, 0.3) : 0) : icy ? (R() < 0.3 ? Rg(0.01, 0.05) : 0) : (R() < 0.35 ? Rg(0.03, 0.12) : 0);
            S(KCTerrain.I_mountMagn, mm); S(KCTerrain.I_mountFreq, Rg(3, 6)); S(KCTerrain.I_mountFrac, Rg(0.2, 0.4)); S(KCTerrain.I_mountSharp, Rg(0.3, 0.7));
            S(KCTerrain.I_hillMagn, R() < 0.1 ? 0 : Rg(0.02, 0.07)); S(KCTerrain.I_hillFreq, Rg(15, 40)); S(KCTerrain.I_hillFrac, Rg(0.3, 0.8));
            S(KCTerrain.I_erosion, air ? Rg(0.4, 0.8) : Rg(0, 0.2));
            if (R() < (air && !wet ? 0.6 : 0.3)) { S(KCTerrain.I_canyonMagn, Rg(0.04, 0.15)); S(KCTerrain.I_canyonFreq, Rg(2, 7)); S(KCTerrain.I_canyonFrac, Rg(0.1, 0.35)); S(KCTerrain.I_canyonWidth, Rg(0.04, 0.1)); }
            if (icy && R() < 0.7) { S(KCTerrain.I_crackMagn, Rg(0.005, 0.02)); S(KCTerrain.I_crackWidth, Rg(0.006, 0.02)); S(KCTerrain.I_crackOct, Math.Floor(Rg(2, 4.99))); }
            else if (!air && R() < 0.2) { S(KCTerrain.I_crackMagn, Rg(0.003, 0.008)); S(KCTerrain.I_crackWidth, Rg(0.003, 0.008)); S(KCTerrain.I_crackOct, 2); }
            // craters
            double cd = wet ? Rg(0.002, 0.008) : icy ? 0.01 * Math.Pow(45, R()) : air ? Rg(0.06, 0.2) : Rg(0.25, 0.5);
            if (lava) cd *= 0.1;
            S(KCTerrain.I_craterMagn, 0.4 * Rr); S(KCTerrain.I_craterFreq, Rg(3, 7)); S(KCTerrain.I_craterDensity, cd);
            S(KCTerrain.I_craterOct, wet ? 3 : 12); S(KCTerrain.I_craterAge, air ? Rg(2.5, 4) : Rg(1.6, 3.2));
            S(KCTerrain.I_craterTrans, 7.5e3 * (1.62 / Math.Max(0.05, g)) / Rm);
            if (!air && !icy && R() < 0.5) { S(KCTerrain.I_basinFreq, Rg(1.2, 2.2)); S(KCTerrain.I_basinDensity, Rg(0.2, 0.4)); S(KCTerrain.I_basinMagn, 0.4 * Rr); S(KCTerrain.I_mareLevel, Rg(0.4, 0.46)); }
            // volcanoes: shields on mid-size rocky worlds, everywhere on lava worlds
            if (lava) { S(KCTerrain.I_volcMagn, 0.04 * Rr); S(KCTerrain.I_volcFreq, Rg(3, 6)); S(KCTerrain.I_volcDensity, Rg(0.1, 0.3)); S(KCTerrain.I_volcRadius, Rg(0.05, 0.12)); }
            else if (!icy && b.massE > 0.05 && R() < 0.4) { S(KCTerrain.I_volcMagn, 0.07 * Rr); S(KCTerrain.I_volcFreq, Rg(2, 4)); S(KCTerrain.I_volcDensity, Rg(0.02, 0.08)); S(KCTerrain.I_volcRadius, Rg(0.05, 0.12)); }
            // dunes on dry worlds with air: 15-60 m high, 200-600 m apart
            if (air && !wet && !icy && R() < 0.5) { S(KCTerrain.I_duneMagn, Rg(15, 60) / relief); S(KCTerrain.I_duneFreq, Rm / Rg(200, 600)); S(KCTerrain.I_duneFrac, Rg(0.1, 0.4)); S(KCTerrain.I_duneDir, Rg(0, Math.PI)); }
            if ((icy || !air) && R() < 0.05) { S(KCTerrain.I_ridgeMagn, Rg(0.05, 0.15)); S(KCTerrain.I_ridgeWidth, Rg(0.03, 0.08)); }
            // ice and snow (fractions of 90 degrees latitude; snow line in fractions of the land's height range)
            double iceLat = 1.6, snowL = 1.6, iceH = 0;
            if (icy) { iceLat = 0; snowL = 0; }
            else if (wet) { iceLat = Clamp(0.95 - (300 - b.teq) / 200.0 + Rg(-0.05, 0.05), 0.55, 0.95); snowL = Rg(0.55, 0.85); iceH = Rg(0.01, 0.04); }
            else if (b.teq < 240 && (air || R() < 0.55)) { iceLat = Math.Max(0.3, 0.9 - (240 - b.teq) / 150.0); iceH = air ? Rg(0.01, 0.03) : 0; }
            if (air && !wet && !icy && R() < 0.5) snowL = Rg(0.6, 0.9);
            S(KCTerrain.I_iceLat, iceLat); S(KCTerrain.I_snowLevel, snowL); S(KCTerrain.I_iceHeight, iceH);
            S(KCTerrain.I_kind, wet ? 0 : icy ? 2 : air ? 0 : 1);
            KCGround.Newer(b, p);
            // sea level: the height below which the water fraction of the surface lies (sampled); on dry worlds the same
            // split marks lowlands from uplands for the ground colours
            KCTerrain.SetParams(p); KCTerrain.lodDrop = Math.Max(0, p[KCTerrain.I_detailOct] - 5);
            const int NS = 600; var hs = new float[NS]; var px = new float[NS]; var py = new float[NS]; var pz = new float[NS];
            for (int i = 0; i < NS; i++)
            {
                double zz = 2 * HU(ref vh) - 1, pp = 2 * Math.PI * HU(ref vh), q = Math.Sqrt(1 - zz * zz);
                px[i] = (float)(q * Math.Cos(pp)); py[i] = (float)zz; pz[i] = (float)(q * Math.Sin(pp));
            }
            double frac = wet ? b.water : Rg(0.1, 0.3);
            // (the sea keeps mountains down below it, so where it stands changes the heights a little: again with the level found)
            for (int pass = 0; pass < (mm > 0 ? 3 : 1); pass++)
            {
                KCTerrain.seaLevel = p[KCTerrain.I_seaLevel];
                for (int i = 0; i < NS; i++) hs[i] = KCTerrain.Height(px[i], py[i], pz[i]);
                Array.Sort(hs); S(KCTerrain.I_seaLevel, hs[Math.Min(NS - 1, (int)(frac * NS))]);
            }
            KCTerrain.lodDrop = 0;
            // altitude 0: the sea, or just below the lowest ground (KSP's own dry worlds have no negative altitudes)
            S(KCTerrain.I_datum, wet ? p[KCTerrain.I_seaLevel] : KCGround.Lowest(b, p, () => HU(ref vh)));
            return p;
        }

        // The ground's colours and climate (SurfaceKC in terrain_core.kcs) from the planet's look: c1 lowlands, c2 uplands
        // (Look), and from them the dark provinces, the accent (sulphates, sulphur, stained cracks, desert sand) and forests.
        static void Palette(Body b)
        {
            float[] p = b.sp; if (p == null) return;
            ulong h = (ulong)(b.seed * 104729.0) ^ 0x7E57C0105UL; HU(ref h);
            Func<double, double, double> Rg = (lo, hi) => lo + (hi - lo) * HU(ref h);
            Action<int, Color> P3 = (i, c) => { p[i] = Mathf.Clamp01(c.r); p[i + 1] = Mathf.Clamp01(c.g); p[i + 2] = Mathf.Clamp01(c.b); };
            Func<Color, float, Color> Grey = (c, k) => { float l = c.r * 0.3f + c.g * 0.59f + c.b * 0.11f; return Color.Lerp(c, new Color(l, l, l), k); };
            bool air = b.atmo > 0, wet = b.water > 0;
            double g = b.massE / ((b.R / RE) * (b.R / RE)), P0 = air ? KCAtmo.Pressure0(b) : 0;                // kPa
            int look = b.type == 3 ? 4 : b.type == 1 ? 3 : wet ? 2 : !air ? 0 : P0 > 300 || b.teq < 120 ? 5 : 1;
            Color lo1 = b.c1, hi1 = b.c2, dk, ac, vg = b.c1 * 0.55f; double prov = Rg(0.35, 0.95), acc = 0, veg = 0, ray = 0, ct = 0, cs = 0, mo = 0;
            switch (look)
            {
                case 0:
                    lo1 = Color.Lerp(b.c1, b.c2, 0.25f); dk = Grey(b.c1, 0.35f) * 0.55f; ac = b.c2; ray = Rg(0.6, 1.0); break;
                case 1:
                    lo1 = Color.Lerp(b.c1, b.c2, 0.45f); dk = Grey(b.c1, 0.3f) * 0.62f; ac = Color.Lerp(b.c2, new Color(0.86f, 0.80f, 0.68f), 0.6f); acc = HU(ref h) < 0.6 ? Rg(0.25, 0.7) : 0; ray = 0.25; break;
                case 2:
                    // c1 the plants, c2 the soil: grassland is the plants' colour dried a little, forest its shade
                    lo1 = Color.Lerp(b.c1, new Color(0.40f, 0.41f, 0.20f), 0.35f); vg = b.c1 * (float)Rg(0.42, 0.62);
                    ac = Color.Lerp(b.c2, new Color(0.80f, 0.66f, 0.45f), 0.62f); dk = Color.Lerp(b.c2, new Color(0.40f, 0.38f, 0.36f), 0.7f) * 0.88f;
                    ct = Math.Max(0.17, (KCAtmo.SurfaceT(b) + 12 - 273) / 100.0); cs = Rg(0.42, 0.62); mo = 0.22 + 0.4 * b.water + Rg(-0.08, 0.10); veg = Rg(0.7, 1.0); break;
                case 3:
                {
                    Color[] st = { new Color(0.50f, 0.31f, 0.22f), new Color(0.60f, 0.42f, 0.30f), new Color(0.52f, 0.62f, 0.72f), new Color(0.45f, 0.36f, 0.33f) };
                    dk = Color.Lerp(b.c2 * 0.72f, new Color(0.46f, 0.36f, 0.28f), (float)Rg(0.1, 0.7)); ac = st[(int)(HU(ref h) * st.Length) % st.Length]; acc = Rg(0.45, 0.95); prov = Rg(0.2, 0.85); ray = Rg(0.3, 0.8); break;
                }
                case 4:
                {
                    Color[] cr = { new Color(0.62f, 0.55f, 0.24f), new Color(0.46f, 0.22f, 0.10f), new Color(0.40f, 0.37f, 0.33f), new Color(0.70f, 0.46f, 0.20f) };
                    dk = cr[(int)(HU(ref h) * cr.Length) % cr.Length]; ac = b.c2; acc = Rg(0.6, 1.0); prov = Rg(0.2, 0.8); break;
                }
                default:
                    lo1 = Color.Lerp(b.c1, b.c2, 0.4f); dk = Grey(b.c1, 0.2f) * 0.6f; ac = b.c2; break;
            }
            P3(KCTerrain.I_loR, lo1); P3(KCTerrain.I_hiR, hi1); P3(KCTerrain.I_dkR, dk); P3(KCTerrain.I_acR, ac); P3(KCTerrain.I_vgR, vg);
            p[KCTerrain.I_provAmt] = (float)prov; p[KCTerrain.I_provFreq] = (float)Rg(1.3, 2.8); p[KCTerrain.I_rayAmt] = (float)ray; p[KCTerrain.I_accAmt] = (float)acc; p[KCTerrain.I_vegAmt] = (float)veg;
            p[KCTerrain.I_look] = look; p[KCTerrain.I_climT] = (float)ct; p[KCTerrain.I_climSpan] = (float)cs; p[KCTerrain.I_moist] = (float)mo;
        }
        public static float Datum(Body b) { return b.sp != null ? b.sp[KCTerrain.I_datum] : 0f; }
        public static float SeaLevel(Body b) { return b.sp != null ? b.sp[KCTerrain.I_seaLevel] : 0f; }
        public static float IceLat(Body b) { return b.sp != null ? b.sp[KCTerrain.I_iceLat] : 2f; }
        public static float SnowLevel(Body b) { return b.sp != null ? b.sp[KCTerrain.I_snowLevel] : 2f; }

        static void Dress(Body b)
        {
            double M = b.massE;
            b.R = RE * RadiusE(M);
            b.seed = (float)(U() * 1000);
            b.bands = (float)(6 + 10 * U());
            switch (b.type)
            {
                case 0:   // rocky: temperate ones get oceans
                    b.c1 = Jit(Col(0.45, 0.36, 0.28), 0.25); b.c2 = Jit(Col(0.62, 0.55, 0.45), 0.25);
                    bool temperate = b.teq > 240 && b.teq < 340 && M > 0.1;
                    b.water = temperate ? (float)(0.3 + 0.5 * U()) : 0f;
                    if (temperate) { b.c1 = Jit(Col(0.25, 0.38, 0.18), 0.15); b.c2 = Jit(Col(0.55, 0.48, 0.36), 0.2); }
                    b.icecap = (float)(b.teq < 260 ? 0.5 : b.teq < 320 ? 0.82 : 1.1);
                    b.atmo = M > 0.3 ? (float)(0.3 + 0.6 * U()) : temperate ? 0.32f + 0.25f * (b.seed % 1f) : 0f; b.ca = temperate ? Col(0.35, 0.55, 1.0) : Jit(Col(0.8, 0.6, 0.45), 0.2);
                    b.albedo = temperate ? 0.3f : (float)(0.1 + 0.2 * U()); break;
                case 1:   // icy
                    b.c1 = Jit(Col(0.85, 0.88, 0.92), 0.1); b.c2 = Jit(Col(0.6, 0.62, 0.7), 0.2); b.icecap = 0f;
                    b.atmo = M > 0.5 ? 0.3f : M > 0.012 && b.teq < 130 && U() < 0.3 ? 0.55f + 0.2f * (b.seed % 1f) : 0f; b.ca = Col(0.6, 0.75, 1.0);          // (a Titan now and then)
                    b.albedo = (float)(0.5 + 0.3 * U()); break;
                case 2:   // gas giant: colour by temperature
                    if (b.teq < 150) { b.c1 = Jit(Col(0.85, 0.75, 0.55), 0.15); b.c2 = Jit(Col(0.65, 0.45, 0.3), 0.15); }
                    else if (b.teq < 400) { b.c1 = Jit(Col(0.9, 0.9, 0.95), 0.1); b.c2 = Jit(Col(0.7, 0.75, 0.85), 0.1); }
                    else { b.c1 = Jit(Col(0.3, 0.32, 0.45), 0.1); b.c2 = Jit(Col(0.15, 0.12, 0.2), 0.1); }
                    b.atmo = 0.6f; b.ca = Col(0.7, 0.8, 1.0); b.albedo = b.teq < 400 ? 0.5f : 0.1f; break;
                case 3:   // lava world
                    b.c1 = Jit(Col(0.12, 0.1, 0.09), 0.05); b.c2 = Col(1.0, 0.35, 0.05); b.atmo = 0.2f; b.ca = Col(1.0, 0.5, 0.3); b.albedo = 0.08f; break;
                case 4:   // ice giant
                    b.c1 = Jit(Col(0.55, 0.78, 0.9), 0.1); b.c2 = Jit(Col(0.35, 0.55, 0.85), 0.1); b.atmo = 0.6f; b.ca = Col(0.6, 0.85, 1.0); b.albedo = 0.45f; break;
            }
            if (b.type == 2 || b.type == 4) GiantLook(b);
            Look(b);
        }
        // the ground of a system's solid bodies, on all cores (each body's numbers come from its own seed)
        static void Grounds(Sys s)
        {
            var l = s.bodies.FindAll(b => b.sp == null && (b.type == 0 || b.type == 1 || b.type == 3)); if (l.Count == 0) return;
            System.Threading.Tasks.Parallel.ForEach(l, b => { b.sp = TerrainParams(b); Palette(b); });
        }

        // ---- v58 giants: a four-colour palette per planet, from its temperature class and its own seed (a separate hash, so
        // classes: cold ammonia giants (Jupiter, Saturn), warm water-cloud giants (pale, tinted), hot giants (dark, alkali
        // and silicate hazes), ice giants (methane blues and teals), and now and then an exotic one.
        static double HU(ref ulong h) { h ^= h >> 33; h *= 0xff51afd7ed558ccdUL; h ^= h >> 33; h *= 0xc4ceb9fe1a85ec53UL; h ^= h >> 33; return (h >> 11) * (1.0 / 9007199254740992.0); }
        static Color HSV(double hue, double s, double v) { hue -= Math.Floor(hue); return Color.HSVToRGB((float)hue, (float)Math.Max(0, Math.Min(1, s)), (float)Math.Max(0, Math.Min(1, v))); }
        // ---- v58 variety: every planet's own look from its seed (a hash of its own, the system's random sequence untouched)
        // and its conditions: ground minerals or vegetation, sky colour, cloud tint and cover, how many rocks, plants, trees.
        static Color Pick(ref ulong h, Color[] lo, Color[] hi, out Color high, double hueJ, double valJ, double[] weight = null)
        {
            double r = HU(ref h); int k = (int)(r * lo.Length) % lo.Length; if (weight != null) for (k = 0; k < lo.Length - 1 && (r -= weight[k]) > 0; ) k++;
            float dh = (float)((HU(ref h) - 0.5) * hueJ), dv = (float)(1 + (HU(ref h) - 0.5) * valJ);
            high = Shift(hi[k], dh, dv); return Shift(lo[k], dh, dv);
        }
        static Color Shift(Color c, float dh, float dv) { float H, S, V; Color.RGBToHSV(c, out H, out S, out V); H += dh; H -= Mathf.Floor(H); return Color.HSVToRGB(H, S, Mathf.Clamp01(V * dv)); }
        static void Look(Body b)
        {
            ulong h = (ulong)(b.seed * 7919.0 + b.massE * 1e3) ^ 0x51ED270BUL; HU(ref h);
            bool temperate = b.type == 0 && b.water > 0;
            switch (b.type)
            {
                case 0:
                    if (temperate)
                    {   // living worlds: the lowland (vegetation) hue varies, rarely alien reds and purples
                        Color[] veg = { Col(0.22, 0.36, 0.15), Col(0.3, 0.38, 0.12), Col(0.16, 0.33, 0.24), Col(0.38, 0.4, 0.16), Col(0.2, 0.3, 0.12), Col(0.42, 0.2, 0.18), Col(0.32, 0.2, 0.36) };
                        Color[] soil = { Col(0.55, 0.48, 0.36), Col(0.5, 0.45, 0.38), Col(0.48, 0.47, 0.42), Col(0.6, 0.5, 0.35), Col(0.45, 0.4, 0.33), Col(0.55, 0.45, 0.4), Col(0.5, 0.46, 0.45) };
                        double r = HU(ref h); int k = r < 0.8 ? (int)(r / 0.8 * 5) : r < 0.92 ? 5 : 6;
                        float dh = (float)((HU(ref h) - 0.5) * 0.05), dv = (float)(0.85 + 0.3 * HU(ref h));
                        b.c1 = Shift(veg[k], dh, dv); b.c2 = Shift(soil[k], dh * 0.5f, dv);
                        b.plantTint = Color.Lerp(Color.white, b.c1 * 2.2f, 0.45f);
                    }
                    else
                    {   // mineral worlds: basalt, rust, ochre, chocolate, sulfur (hot), salt, olivine, carbon, rare exotic
                        Color[] lo = { Col(0.33, 0.32, 0.31), Col(0.45, 0.22, 0.12), Col(0.55, 0.42, 0.2), Col(0.3, 0.2, 0.14), Col(0.62, 0.58, 0.25), Col(0.72, 0.7, 0.66), Col(0.34, 0.39, 0.29), Col(0.14, 0.13, 0.13), Col(0.4, 0.32, 0.42) };
                        Color[] hi = { Col(0.55, 0.53, 0.5), Col(0.72, 0.47, 0.32), Col(0.76, 0.66, 0.46), Col(0.52, 0.4, 0.3), Col(0.85, 0.8, 0.5), Col(0.9, 0.88, 0.85), Col(0.56, 0.58, 0.48), Col(0.36, 0.34, 0.31), Col(0.62, 0.56, 0.62) };
                        // dead rock is mostly grey, brown and dark; wind and water leave rust and ochre
                        double[] bare = { 0.3, 0.1, 0.1, 0.15, 0.05, 0.06, 0.06, 0.13, 0.05 }, air = { 0.15, 0.25, 0.2, 0.13, 0.06, 0.05, 0.06, 0.05, 0.05 };
                        Color c2; b.c1 = Pick(ref h, lo, hi, out c2, 0.035, 0.3, b.atmo > 0 ? air : bare); b.c2 = c2;
                    }
                    break;
                case 1:
                {   // ices: white, blue-white, cream, tholin pink and tan
                    Color[] lo = { Col(0.82, 0.84, 0.88), Col(0.7, 0.8, 0.9), Col(0.85, 0.8, 0.68), Col(0.8, 0.66, 0.62), Col(0.66, 0.55, 0.42) };
                    Color[] hi = { Col(0.62, 0.64, 0.7), Col(0.5, 0.62, 0.78), Col(0.7, 0.62, 0.5), Col(0.62, 0.45, 0.42), Col(0.48, 0.38, 0.28) };
                    Color c2; b.c1 = Pick(ref h, lo, hi, out c2, 0.03, 0.2); b.c2 = c2; break;
                }
                case 3:
                {   // lava: crust black, red-brown or grey; glow orange, yellow or red
                    Color[] lo = { Col(0.1, 0.09, 0.08), Col(0.18, 0.08, 0.06), Col(0.2, 0.2, 0.2) };
                    Color[] hi = { Col(1.0, 0.35, 0.05), Col(1.0, 0.6, 0.1), Col(0.9, 0.15, 0.05) };
                    Color c2; b.c1 = Pick(ref h, lo, hi, out c2, 0.02, 0.2); b.c2 = c2; break;
                }
            }
            if (b.atmo > 0 && b.type != 2 && b.type != 4)
            {
                Color[] sky;
                if (temperate) sky = new[] { Col(0.35, 0.55, 1.0), Col(0.3, 0.45, 0.95), Col(0.3, 0.65, 0.85), Col(0.45, 0.45, 1.0), Col(0.4, 0.6, 0.9) };
                else if (b.type == 3 || b.teq > 400) sky = new[] { Col(0.95, 0.85, 0.6), Col(0.95, 0.75, 0.45), Col(0.9, 0.9, 0.75), Col(0.85, 0.6, 0.4) };
                else if (b.teq < 200 || b.type == 1) sky = new[] { Col(0.85, 0.6, 0.3), Col(0.7, 0.65, 0.35), Col(0.6, 0.45, 0.3), Col(0.6, 0.7, 0.85) };
                else sky = new[] { Col(0.8, 0.6, 0.45), Col(0.85, 0.55, 0.5), Col(0.75, 0.65, 0.55), Col(0.6, 0.6, 0.65), Col(0.85, 0.7, 0.45) };
                Color s2; b.ca = Pick(ref h, sky, sky, out s2, 0.04, 0.15);
            }
            // clouds: water-white with a hint of the sky, dust from the ground, haze from the sky; cover 35-130 %
            b.cloudTint = temperate ? Color.Lerp(Color.white, b.ca, 0.12f) : b.teq < 200 ? Color.Lerp(new Color(0.93f, 0.95f, 1f), b.ca, 0.25f) : Color.Lerp(Color.Lerp(b.c1, new Color(0.85f, 0.7f, 0.55f), 0.5f), b.ca, 0.25f);
            b.cloudCover = (float)(temperate ? 0.5 + 0.7 * HU(ref h) : 0.35 + 0.95 * HU(ref h));
            // ground clutter: none on some worlds, sparse to dense on others; trees not everywhere plants grow
            double rr = HU(ref h); b.rockAmt = rr < 0.1 ? 0f : (float)(0.3 + 1.7 * HU(ref h));
            b.plantAmt = (float)(0.3 + 1.3 * HU(ref h));
            b.treeAmt = HU(ref h) < 0.25 ? 0f : (float)(0.4 + 1.2 * HU(ref h));
        }

        static void GiantLook(Body b)
        {
            ulong h = (ulong)(b.seed * 1000003.0) ^ 0xA5A5F00DUL; HU(ref h);
            double hue, sat, val, spread; double r = HU(ref h);
            if (b.type == 4)
            {   // ice giants: methane blue/cyan/teal, sometimes sea-green or deep indigo
                hue = r < 0.4 ? 0.52 : r < 0.7 ? 0.58 : r < 0.85 ? 0.47 : r < 0.95 ? 0.63 : 0.42;
                sat = 0.45 + 0.4 * HU(ref h); val = 0.55 + 0.35 * HU(ref h); spread = 0.04;
            }
            else if (b.teq < 150)
            {   // cold: Jupiter (cream, tan, rust) or Saturn (butter, gold); a few odd ones
                if (r < 0.5) { hue = 0.07 + 0.03 * HU(ref h); sat = 0.5 + 0.3 * HU(ref h); val = 0.6 + 0.3 * HU(ref h); spread = 0.05; }
                else if (r < 0.85) { hue = 0.11 + 0.03 * HU(ref h); sat = 0.42 + 0.25 * HU(ref h); val = 0.7 + 0.25 * HU(ref h); spread = 0.03; }
                else { hue = HU(ref h); sat = 0.45 + 0.35 * HU(ref h); val = 0.55 + 0.3 * HU(ref h); spread = 0.08; }
            }
            else if (b.teq < 400)
            {   // warm: water clouds, pale but tinted (cream, pale blue, mint, lilac, peach)
                double[] hs = { 0.1, 0.55, 0.4, 0.78, 0.05, 0.6 };
                hue = hs[(int)(r * hs.Length) % hs.Length] + 0.03 * (HU(ref h) - 0.5); sat = 0.32 + 0.3 * HU(ref h); val = 0.72 + 0.2 * HU(ref h); spread = 0.05;
            }
            else
            {   // hot: dark blues, maroon, charcoal with orange, deep purple
                double[] hs = { 0.62, 0.0, 0.07, 0.75, 0.95 };
                hue = hs[(int)(r * hs.Length) % hs.Length] + 0.03 * (HU(ref h) - 0.5); sat = 0.5 + 0.35 * HU(ref h); val = 0.35 + 0.3 * HU(ref h); spread = 0.05;
            }
            // four band colours around the base: lighter zones, darker belts, one accent
            b.c1 = HSV(hue, sat * 0.7, Math.Min(1, val * 1.15));                                      // zones (light)
            b.c2 = HSV(hue + spread * (HU(ref h) - 0.3), sat * 1.2, val * 0.7);                       // belts (dark)
            b.c3 = HSV(hue + spread * 2 * (HU(ref h) - 0.5), sat, val * 0.9);                         // mid tone
            b.c4 = HSV(hue + 0.5 * spread + 0.15 * (HU(ref h) - 0.5), Math.Min(1, sat * 1.5 + 0.1), val * 0.8);   // storms, accent
            b.bands = (float)(6 + 14 * HU(ref h));
        }

        /// <summary>The same system again (deterministic): used when a saved game had it bound to KSP bodies.</summary>
        public static Sys Regenerate(long key, string starName, double L, double teff, double massSol, Vector3d starOrigin, Vector3d starLocal, ConfigNode saved = null)
        {
            Sys s = null; try { s = Read(saved, key, starName, L, teff, massSol); } catch (Exception e) { Debug.LogWarning("[KerbalCosmos.Planets] " + starName + ": saved planets not readable (" + e.Message + "), made again"); }
            if (s != null) { kept[key] = s; if (s.gen == 1) KeepOld(s); } else { if (saved != null) { oldKeys.Add(key); kept[key] = s = First(key, -1, starName, L, teff, massSol); } else s = Generate(key, -1, starName, L, teff, massSol); }
            s.starOrigin = starOrigin; s.starLocal = starLocal;
            cache[key] = s; return s;
        }
        /// <summary>Position relative to the parent (star, or planet for a moon), metres, equatorial axes, at game time 'days'.</summary>
        public static Vector3d RelPosM(Body b, double days) { return Orbit(b, b.sys, days) * KCCatalog.AU; }
        /// <summary>The star's radius, m: the one it is drawn with (from the star tables, else from its light and temperature).</summary>
        public static double StarRadiusM(Sys s) { double r = KnownRadius(s.key); return r > 0 ? r : Math.Max(0.008, Math.Sqrt(Math.Max(s.Lv * AllLight(s.teff), 1e-7)) * Math.Pow(5772.0 / Math.Max(1000, s.teff), 2)) * 6.957e8; }
        // ---- systems by their star's number: whoever has seen a star leaves its data here (the near stars, those a path passes)
        public struct StarData { public string name; public double L, Lv, teff, massSol; public KCTime.Path path; }
        static readonly Dictionary<long, StarData> looks = new Dictionary<long, StarData>();
        /// <summary>The numbers a star's planets are made from: the same ones wherever the star is seen from.</summary>
        public static StarData DataOf(long key, string name, double absMag, double teff, int kind, bool comp, KCTime.Path path)
        {
            float L = kind == 5 || (kind == 4 && comp) ? 0f : KCStars.Lum((float)absMag); double T = teff > 0 ? teff : 5772, all = L * AllLight(T), m = KnownMass(key); var d = new StarData { name = name, Lv = L, L = all, teff = T, massSol = m > 0 ? m : MassOf(Math.Max(all, 1e-7), T, kind), path = path }; As(key, ref d); return d;
        }
        // where the system has been made (or comes from an older game) its own numbers count
        static void As(long key, ref StarData d) { Sys s; ConfigNode c; if (cache.TryGetValue(key, out s) || kept.TryGetValue(key, out s)) { d.L = s.L; d.massSol = s.massSol; } else if (oldSys.TryGetValue(key, out c)) { double.TryParse(c.GetValue("L"), System.Globalization.NumberStyles.Float, IC, out d.L); double.TryParse(c.GetValue("massSol"), System.Globalization.NumberStyles.Float, IC, out d.massSol); } else if (Old(key, d.name)) { d.L = d.Lv; d.massSol = Math.Pow(Math.Max(d.Lv, 1e-4), 1 / 3.5); } }
        public static void Seen(long key, StarData l) { if (looks.Count > 4000) looks.Clear(); looks[key] = l; }
        public static bool LookOf(long key, out StarData l) { if (!looks.TryGetValue(key, out l)) return false; As(key, ref l); return true; }
        /// <summary>The system of a star seen before (made now if need be), or null.</summary>
        public static Sys Get(long key)
        {
            Sys s; if (cache.TryGetValue(key, out s)) return s; StarData l; if (!looks.TryGetValue(key, out l)) return null; Tidy();
            s = Generate(key, -1, l.name, l.Lv, l.teff, l.massSol); s.path = l.path; Vector3d O, p; l.path.At(KCTime.Years, out O, out p); s.starOrigin = O; s.starLocal = p; cache[key] = s; return s;
        }
        static void Tidy() { if (cache.Count > 64) { cache.Clear(); if (KCProxies.Bound != null) cache[KCProxies.Bound.key] = KCProxies.Bound; } }
        /// <summary>Nearest system with planets this frame (within 0.05 pc of the camera), distance in pc.</summary>
        public static Sys Nearest; public static double NearestPc;

        // ---------------- per frame ----------------
        /// <summary>Systems of the near stars within ~0.05 pc; positions at the current UT. Appends planet points to the NEAR
        /// pass constant buffer (returns how many).</summary>
        public static int Update(int[] nearId, int nNear, int nCat, Vector3d camL, Matrix4x4 P, float H, float[] ncb, int cbPos, int cbCol, int first, int max)
        {
            Visible.Clear(); active.Clear(); Nearest = null; NearestPc = double.MaxValue;
            if (nNear == 0) return 0;
            double jdDays = NowDays();
            double pixPerRad = P[1, 1] * H * 0.5;
            for (int k = 0; k < nNear && active.Count < 3; k++)
            {
                int id = nearId[k]; if (id == KCCatalog.SolIndex) continue;
                if (KCStars.KindOf(id) >= 4) continue;                                        // neutron stars, black holes
                double x, y, z; KCStars.StarPos(id, out x, out y, out z);
                Vector3d sp = new Vector3d(x, y, z); double d = (sp - camL).magnitude;
                if (d > 0.05) continue;
                Sys s; long key = KCStars.KeyOf(id);
                if (!cache.TryGetValue(key, out s))
                {
                    StarData sd = DataOf(key, KCStars.NameOf(id), KCStars.AbsMagOf(id), KCStars.TeffOf(id), KCStars.KindOf(id), id >= KCMulti.BASE, new KCTime.Path()); Tidy();
                    s = Generate(key, id, sd.name, sd.Lv, sd.teff, sd.massSol);
                    cache[key] = s;
                }
                bool bound = s == KCProxies.Bound;
                s.star = id;
                if (!bound) { s.starLocal = sp; s.starOrigin = StarField.Origin(); s.path = KCStars.PathOf(id); }     // the bound star: KCProxies.MoveBound
                // camera relative to the star in metres from Free camera's own (precise) position: local pc are quantised to
                // ~3 km at 700 pc from the frame origin, which shook planets seen from close by. Stock camera in the bound
                // system: from KSP's positions (precise there, the craft anchors the world).
                Vector3d camFromStar; bool fromKsp = false;
                if (KCMap.Deep) camFromStar = ((KCMap.EyeO - s.starOrigin) + (KCMap.EyeL - s.starLocal)) * KCCatalog.PC;
                else if (KCCam.Active)
                {
                    Vector3d starRel = KCCam.RelFromLocalPc(s.starLocal + (s.starOrigin - KCCam.OriginPc));
                    camFromStar = KCCam.EqFromRelDir(KCCam.CamRel - starRel);
                    fromKsp = bound && KCCam.ProxyKspPrecise;                                   // KSP's own positions (where KSP draws the planets)
                }
                else if (bound && KCCam.ProxyView) { camFromStar = KCCam.EqFromRelDir(KCCam.StockViewWorld() - KCCam.ProxyStar.position); fromKsp = true; }
                else continue;
                active.Add(s);
                if (s.bodies.Count > 0 && d < NearestPc) { NearestPc = d; Nearest = s; }
                foreach (Body b in s.bodies)
                {
                    b.sys = s; CelestialBody pcb;
                    if (fromKsp && KCProxies.TryGet(b, out pcb)) b.off = KCCam.EqFromRelDir(pcb.position - KCCam.ProxyStar.position);
                    else b.off = (b.parent != null ? b.parent.off : Vector3d.zero) + Orbit(b, s, jdDays) * KCCatalog.AU;
                    b.rel = (b.off - camFromStar) / KCCatalog.PC;
                    b.pos = camL + b.rel;
                    Visible.Add(b);
                }
            }
            CarryCamera();
            // points (reflected light) for the unresolved ones
            int n = 0;
            foreach (Sys s in active)
            {
                foreach (Body b in s.bodies)
                {
                    Vector3d toCam = -b.rel, toStar = -b.off / KCCatalog.PC; double D = toCam.magnitude * KCCatalog.PC, ds = toStar.magnitude * KCCatalog.PC;
                    if (D <= b.R || ds <= 0) { b.pix = 1e9; continue; }
                    b.pix = b.R / D * pixPerRad;
                    // the bright dot becomes a world without a dark moment between: the disc is there as soon as it is a pixel wide, and the dot
                    // stays behind it as a glow that goes down as the disc grows
                    float fade = b.pix < 0.6 ? 1f : (float)Math.Pow(10, -0.62 * (b.pix - 0.6)); if (b.pix > 7 || first + n >= max) continue;
                    double ca = Vector3d.Dot(toCam.normalized, toStar.normalized), al = Math.Acos(Math.Max(-1, Math.Min(1, ca)));
                    double phase = (Math.Sin(al) + (Math.PI - al) * Math.Cos(al)) / Math.PI;
                    double L = s.Lv * b.albedo * phase * (b.R / ds) * (b.R / ds) * fade;
                    if (b.type == 3) L += s.Lv * 1e-12 * (b.R / RE) * (b.R / RE);                // lava glow
                    if (!(L > 0)) continue;
                    int k = first + n, o = cbPos + 4 * k, oc = cbCol + 4 * k;
                    ncb[o] = (float)b.rel.x; ncb[o + 1] = (float)b.rel.y; ncb[o + 2] = (float)b.rel.z; ncb[o + 3] = (float)L;
                    Color cc = Color.Lerp(b.c1, b.c2, 0.4f); ncb[oc] = cc.r; ncb[oc + 1] = cc.g; ncb[oc + 2] = cc.b; ncb[oc + 3] = 0f;
                    n++;
                }
            }
            return n;
        }

        static Vector3d Orbit(Body b, Sys s, double days)
        {
            double M = b.M0 + 2 * Math.PI * days / Math.Max(1e-6, b.periodDays), e = b.e;
            M %= 2 * Math.PI;
            double E = M; for (int k = 0; k < 12; k++) { double dE = (E - e * Math.Sin(E) - M) / (1 - e * Math.Cos(E)); E -= dE; if (Math.Abs(dE) < 1e-12) break; }
            double xo = b.a * (Math.Cos(E) - e), yo = b.a * Math.Sqrt(1 - e * e) * Math.Sin(E);
            double cw = Math.Cos(b.argp), sw = Math.Sin(b.argp), cO = Math.Cos(b.node), sO = Math.Sin(b.node), ci = Math.Cos(b.inc), si = Math.Sin(b.inc);
            double x1 = xo * cw - yo * sw, y1 = xo * sw + yo * cw;
            double X = x1 * cO - y1 * ci * sO, Y = x1 * sO + y1 * ci * cO, Z = y1 * si;
            return s.u * X + s.v * Y + s.n * Z;
        }

        // what is to be drawn this frame, far to near
        class Shape { public Body b; public readonly float[] cb = new float[C_SIZE]; public int mc, mn, ring; public double order; public float fade; public Matrix4x4 mvp; public Vector3d eye, light; public bool globe; }
        static readonly List<Shape> shapes = new List<Shape>(), spare = new List<Shape>();
        /// <summary>The resolved bodies (after the NEAR pass): the stars' layer loses what lies behind them; keeps the camera outside them. They
        /// themselves are drawn by Finish, onto the finished sky, with KSP's own light: no other colours than on arrival.</summary>
        public static void Draw(Matrix4x4 MR, Matrix4x4 P, Vector3d camL, float exposure)
        {
            foreach (Shape s in shapes) spare.Add(s); shapes.Clear(); if (!ok || prog < 0 || Visible.Count == 0) return;
            foreach (Body b in Visible)
            {
                Sys s = b.sys; if (b.pix < 0.5 || s == null) continue;
                // close to a bound body KSP's own ground is there; and wherever KSP draws the bound system itself (its globe with the same maps, its
                // ring) ours behind it only showed round its edges and through the ground's fade: a second planet inside the first
                CelestialBody pcb; bool bound = KCProxies.TryGet(b, out pcb);
                bool globe = bound && KCCam.KspDrawsBound && (KCScaledMaps.Showing(pcb) || !MapView.MapIsEnabled && KCProxies.GroundOpaque(pcb, b.rel.magnitude * KCCatalog.PC - b.R)); if (globe && b.pix < 2) continue;      // (only what lies behind it goes out of the stars' layer: no glow of a star through the ground)
                double Rpc = b.R / KCCatalog.PC; Vector3d rel = b.rel; double d = rel.magnitude;
                if (!globe && d < 1.0005 * Rpc && KCCam.PushOutRel(TargetRel(b), b.R * 1.0005)) { rel = rel.normalized * (1.0005 * Rpc); d = rel.magnitude; }
                if (globe) { if (d < 1.0000005 * Rpc) continue; } else if (d <= Rpc) continue;
                Shape o; if (spare.Count > 0) { o = spare[spare.Count - 1]; spare.RemoveAt(spare.Count - 1); } else o = new Shape();
                float[] cb = o.cb; Array.Clear(cb, 0, C_SIZE); o.b = b; o.globe = globe; o.order = d; o.fade = Mathf.Clamp01((float)((b.pix - 0.5) / 0.7));
                double sc = 1.0 / d, a = Rpc * sc; Vector3d t = rel * sc;                                       // (lengths in units of the distance)
                Matrix4x4 Mm = Matrix4x4.identity; Mm.m00 = (float)a; Mm.m11 = (float)a; Mm.m22 = (float)a; Matrix4x4 MV = MR * Mm;
                Vector3 tv = MR.MultiplyVector(new Vector3((float)t.x, (float)t.y, (float)t.z)); MV.m03 = tv.x; MV.m13 = tv.y; MV.m23 = tv.z;
                Matrix4x4 Mvp = o.mvp = P * MV; for (int r = 0; r < 4; r++) for (int q = 0; q < 4; q++) cb[r * 4 + q] = Mvp[r, q];
                Set(cb, 16, t / a, 1.02f + 4f / Mathf.Max(1f, (float)b.pix)); o.eye = -t / a;
                Vector3d ld = o.light = (-b.off).normalized; Set(cb, 20, ld, KCSuns.SCALED_LIGHT); bool giant = b.type == 2 || b.type == 4;
                Set(cb, C_SUN, -b.off / b.R, (float)(StarRadiusM(s) / b.R)); Set(cb, 28, Pole(b), (float)Flat(b)); cb[38] = o.fade; if (globe) { shapes.Add(o); continue; }
                Color c = giant ? Color.Lerp(Color.Lerp(b.c1, b.c2, 0.45f), b.c3, 0.3f) : b.water > 0 ? Color.Lerp(Color.Lerp(b.c1, b.c2, 0.4f), new Color(0.03f, 0.08f, 0.16f), b.water) : b.type == 3 ? b.c1 * 1.5f : Color.Lerp(b.c1, b.c2, 0.4f); cb[24] = c.r; cb[25] = c.g; cb[26] = c.b;
                bool shell = KCAir.Scatterer && KCDiscAir.Has(b); Color rim = giant ? Color.Lerp(b.c1, b.ca, 0.3f) : b.ca; cb[32] = rim.r; cb[33] = rim.g; cb[34] = rim.b; cb[35] = b.atmo <= 0 ? 0 : shell ? 0 : KCScaledMaps.RIM;
                float msu, mou, msv; bool map = KCScaledMaps.DiscMap(b, out o.mc, out o.mn, out msu, out mou, out msv); cb[36] = map ? 1 : 0; cb[37] = giant ? 1 : 0; cb[38] = o.fade; if (!map) o.mc = o.mn = -1;
                Color sl = KCSuns.LightColor(s.teff); cb[40] = sl.r; cb[41] = sl.g; cb[42] = sl.b; cb[43] = 0.06f; cb[44] = msu; cb[45] = mou; cb[46] = msv; BodyRot(b, cb, C_ROT);
                o.ring = b.ring && pRing >= 0 && rvb >= 0 ? KCRings.Tex(b) : -1; if (o.ring >= 0) { cb[C_RING] = (float)b.rIn; cb[C_RING + 1] = (float)b.rOut; cb[C_RING + 2] = RingDensity(b); cb[C_RING + 3] = 1; Set(cb, C_RING + 4, b.rn, 0); }
                shapes.Add(o);
            }
            shapes.Sort(farFirst); foreach (Shape o in shapes) KCR.KCR_DrawIndexed(pMask, vb, ib, 0, nIdx, KCR.BLEND_PREMUL, o.cb, C_SIZE * 4, -1, -1, -1, -1, KCR.TARGET_HDR);
        }
        static readonly Comparison<Shape> farFirst = (p, q) => q.order.CompareTo(p.order);
        /// <summary>After the tone curve: the planets, their air and their rings.</summary>
        public static void Finish(Matrix4x4 MR, Matrix4x4 P)
        {
            foreach (Shape o in shapes)
            {
                if (o.globe) continue; KCR.KCR_DrawIndexed(prog, vb, ib, 0, nIdx, KCR.BLEND_PREMUL, o.cb, C_SIZE * 4, o.mc, o.mn, o.ring, -1, KCR.TARGET_CAMERA);
                if (KCAir.Scatterer) KCDiscAir.Draw(o.b, o.mvp, o.eye, o.light, 1f, o.fade, vb, ib, nIdx);
                if (o.ring < 0) continue; Color rc = KCRings.Tint(o.b); o.cb[24] = rc.r; o.cb[25] = rc.g; o.cb[26] = rc.b;
                KCR.KCR_DrawIndexed(pRing, rvb, rib, 0, rIdx, KCR.BLEND_PREMUL, o.cb, C_SIZE * 4, -1, -1, o.ring, -1, KCR.TARGET_CAMERA);
            }
        }
        static void Set(float[] c, int o, Vector3d v, float w) { c[o] = (float)v.x; c[o + 1] = (float)v.y; c[o + 2] = (float)v.z; c[o + 3] = w; }
        /// <summary>How much of a ring's picture shows (KSP's ring gets the same).</summary>
        public static float RingDensity(Body b) { return Mathf.Clamp01(0.55f + 0.45f * b.rOpac); }
        /// <summary>The spin axis, equatorial axes. In KSP every planet turns about the same direction; giants, which have no ground, are shown tilted (KCProxies.Tilt).</summary>
        public static Vector3d Pole(Body b) { return b.axis; }
        /// <summary>Seconds it takes to turn once: moons always show their planet the same side.</summary>
        public static double Spin(Body b) { return b.parent != null ? b.periodDays * 86400.0 : (b.type == 2 || b.type == 4 ? 9.5 + 6.0 * Frac(b.seed) : 12.0 + 60.0 * Frac(b.seed * 7.13f)) * 3600.0; }
        static double Frac(float x) { return x - Math.Floor(x); }
        /// <summary>How much a giant is flattened by its spin (0: a ball): q = w^2 R^3 / GM, f about 0.75 q (Jupiter: 0.065), at most a fifth.</summary>
        public static double Flat(Body b)
        {
            if (b.type != 2 && b.type != 4) return 0; double w = 2 * Math.PI / Math.Max(1.0, Spin(b)), f = Math.Min(0.2, 0.75 * w * w * b.R * b.R * b.R / Math.Max(1.0, b.massE * 3.986004418e14)); return f < 0.003 ? 0 : f;
        }
        /// <summary>The terrain frame for the disc shader (row-major 4x4 at cb[o]): equatorial unit vector -> the body's own
        /// frame, y = rotation axis. A bound body uses its KSP rotation, so the disc shows the same ground as its PQS terrain.</summary>
        static void BodyRot(Body b, float[] c, int o)
        {
            for (int i = 0; i < 16; i++) c[o + i] = 0;
            c[o + 15] = 1;
            CelestialBody pcb;
            if (KCProxies.TryGet(b, out pcb) && Planetarium.fetch != null)
            {
                Transform t = pcb.pqsController != null ? pcb.pqsController.transform : pcb.transform;
                QuaternionD inv = QuaternionD.Inverse((QuaternionD)t.rotation);
                for (int col = 0; col < 3; col++)
                {
                    Vector3d e = new Vector3d(col == 0 ? 1 : 0, col == 1 ? 1 : 0, col == 2 ? 1 : 0);
                    Vector3d l = inv * KCCam.RelDirFromEq(Upright(b, e));
                    c[o + col] = (float)l.x; c[o + 4 + col] = (float)l.y; c[o + 8 + col] = (float)l.z;
                }
                return;
            }
            // not a KSP body yet: turned as it will be when it becomes one (CelestialBody.CBUpdate), so that arriving changes nothing
            double turn = 0; if (Planetarium.fetch != null) { if (KCProxies.Pool.Count > 0 && KCProxies.Pool[0] != null) first = KCProxies.Pool[0].initialRotation; turn = (first + 360.0 / Spin(b) * Planetarium.GetUniversalTime()) % 360.0; }
            var f = new Planetarium.CelestialFrame(); Planetarium.CelestialFrame.PlanetaryFrame(0, 90, turn - Planetarium.InverseRotAngle, ref f); QuaternionD back = QuaternionD.Inverse(f.Rotation.swizzle);
            for (int col = 0; col < 3; col++) { Vector3d l = back * KCCam.RelDirFromEq(Upright(b, new Vector3d(col == 0 ? 1 : 0, col == 1 ? 1 : 0, col == 2 ? 1 : 0))); c[o + col] = (float)l.x; c[o + 4 + col] = (float)l.y; c[o + 8 + col] = (float)l.z; }
        }
        static double first;
        /// <summary>A direction (equatorial axes) as it is for a body whose axis stands upright.</summary>
        static Vector3d Upright(Body b, Vector3d v) { if (b.axis.z == 1) return v; Vector3d t = new Vector3d(0, 0, 1), f = b.axis, w = Vector3d.Cross(f, t); double c = Vector3d.Dot(f, t); if (c < -0.9999) return new Vector3d(v.x, -v.y, -v.z); return v * c + Vector3d.Cross(w, v) + w * (Vector3d.Dot(w, v) / (1 + c)); }
        /// <summary>The body's position in Free camera's target space (metres, precise): go-to, push-out.</summary>
        public static Vector3d TargetRel(Body b)
        {
            if (b.sys == null) return KCCam.CamRel;
            CelestialBody pcb;   // a bound body: where KSP has it (and draws it)
            if (b.sys == KCProxies.Bound && KCCam.ProxyKspPrecise && KCProxies.TryGet(b, out pcb)) return KCCam.RelFromWorld(pcb.position);
            Vector3d local = b.sys.starLocal + (b.sys.starOrigin - KCCam.OriginPc);          // grid origins: exact difference
            return KCCam.RelFromLocalPc(local) + KCCam.RelDirFromEq(OffAt(b, NowDays()));
        }
        /// <summary>From its star, equatorial metres, now.</summary>
        public static Vector3d OffNow(Body b) { return OffAt(b, NowDays()); }
        static Vector3d OffAt(Body b, double days) { return (b.parent != null ? OffAt(b.parent, days) : Vector3d.zero) + Orbit(b, b.sys, days) * KCCatalog.AU; }
        /// <summary>Game time in days, smooth between physics steps (UT advances in FixedUpdate steps: planets stuttered).</summary>
        static double NowDays()
        {
            if (Planetarium.fetch == null) return 0;
            double ut = Planetarium.GetUniversalTime() + Math.Max(0, Math.Min(Time.fixedDeltaTime, Time.time - Time.fixedTime)) * TimeWarp.CurrentRate;
            return ut / 86400.0;
        }
        // the camera rides along with the procedural body it is parked at (as Free camera does with KSP's bodies)
        static Body carryBody; static Vector3d carryPrev;
        static void CarryCamera()
        {
            Body best = null; double bestD = double.MaxValue;
            foreach (Body b in Visible) { double d = b.rel.magnitude * KCCatalog.PC; if (d < 60 * b.R && d < bestD) { bestD = d; best = b; } }
            if (best == null || !KCCam.Active || KCCam.IsGoingTo || KCCam.RidesProxyBody) { carryBody = null; return; }   // a KSP body frame already carries it
            Vector3d now = OffAt(best, NowDays());                                          // eq metres from the star (KCTime carries the camera along with the star itself)
            if (best == carryBody)
            {
                Vector3d d = KCCam.RelDirFromEq(now - carryPrev);
                if (d.magnitude < 1e7)
                {
                    KCCam.Carry(d);
                    Vector3d dq = (now - carryPrev) / KCCatalog.PC;                     // this frame's positions follow the camera
                    foreach (Body b in Visible) b.rel -= dq;
                }
            }
            carryBody = best; carryPrev = now;
        }

        // ---------------- picking support ----------------
        public static Body Find(string name) { foreach (Sys s in cache.Values) foreach (Body b in s.bodies) if (b.name == name) return b; return null; }
        public static string Describe(Body b)
        {
            string[] tn = { "Rocky planet", "Icy world", "Gas giant", "Lava world", "Ice giant" };
            string t = (b.parent != null ? "Moon of " + b.parent.name + " (" : "") + tn[b.type] + (b.parent != null ? ")" : "") + (b.type == 0 && b.water > 0 ? ", oceans" : "");
            return t;
        }
    }
}
