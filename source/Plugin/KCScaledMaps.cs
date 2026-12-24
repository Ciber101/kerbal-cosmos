// KerbalCosmos: the bound system's planets drawn by KSP itself, as the home planets are.
// From orbit KSP shows a planet with its scaled mesh (a textured sphere in scaled space) and hands over to the PQS ground
// on the way down; EVE's clouds and Scatterer's sky are drawn against that sphere's depth. The proxy bodies had their
// same heights and colours the PQS ground uses), built on worker threads after the system is bound, and its scaled mesh
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using KerbalCosmos;

namespace KerbalCosmos
{
    public static class KCScaledMaps
    {
        class Job
        {
            public int gen; public CelestialBody cb; public KCPlanets.Body b; public KCGroundMod.MapSpec spec;
            public double R; public int W, H, su, sv; public double ou;
            public bool hd;        // the sharp one, for the body you are at
            public byte[] col, nrm, colBC, nrmBC; public int w, h; public Disc.Pic pic;                    // col, nrm: w x h texels, the map itself or a smaller one; pic: for its disc
            public volatile bool only;      // made ahead, for the store on the disk (KCMapStore): nothing is shown
            public bool preview;   // a body of a system you are looking at (not bound): for the F7 disc only
        }
        /// <summary>A giant's clouds as numbers for giant_core.kcs: seed, belts, kind (0 lively, 1 hazy, 2 ice giant, 3 hot), storms, colours.</summary>
        public static float[] GiantParams(KCPlanets.Body b)
        {
            Func<float, float> U = k => { float x = b.seed * k; return x - Mathf.Floor(x); }; bool ice = b.type == 4; float kind = ice ? 2 : b.teq >= 400 ? 3 : U(5.317f) < 0.6f ? 0 : 1;
            Color c1 = Quiet(b.c1), c2 = Quiet(b.c2), c3 = Quiet(b.c3), c4 = Quiet(b.c4);
            return new[] { Mathf.Floor(b.seed * 1000f), Mathf.Clamp(b.bands, 6f, 20f), kind, 0.35f + 0.65f * U(3.77f), c1.r, c1.g, c1.b, c4.r, c2.r, c2.g, c2.b, c4.g, c3.r, c3.g, c3.b, c4.b };
        }
        // clouds of ammonia, water and sulphur are cream, brown, rust and blue; greens and purples are never strong
        static Color Quiet(Color c) { float h, s, v; Color.RGBToHSV(c, out h, out s, out v); float odd = h > 0.16f && h < 0.45f ? Mathf.Clamp01(Mathf.Min(h - 0.16f, 0.45f - h) / 0.06f) : h > 0.68f && h < 0.98f ? Mathf.Clamp01(Mathf.Min(h - 0.68f, 0.98f - h) / 0.06f) : 0; return Color.HSVToRGB(h, s * (1 - 0.42f * odd), v); }

        static int gen;
        static readonly ConcurrentQueue<Job> done = new ConcurrentQueue<Job>(), todoPreview = new ConcurrentQueue<Job>();
        // what is still to be made: the quick small maps first, then the body you are near, then the others in order
        static readonly List<Job> todo = new List<Job>(); static volatile CelestialBody near;
        static bool Take(out Job j)
        {
            lock (todo)
            {
                j = null; if (todo.Count == 0) return false; int k = todo.FindIndex(q => q.W <= 128); CelestialBody n = near;
                if (k < 0 && !ReferenceEquals(n, null)) k = todo.FindIndex(q => ReferenceEquals(q.cb, n) && !q.only); if (k < 0) k = todo.FindIndex(q => !q.only); if (k < 0) k = 0;
                j = todo[k]; todo.RemoveAt(k); return true;
            }
        }
        static void Put(Job j) { lock (todo) todo.Add(j); }
        static bool Empty { get { lock (todo) return todo.Count == 0; } }
        /// <summary>Width of a planet's map in texels (the body you are at gets twice that). Settings: kcPlanetMapSize.</summary>
        static int MapSize { get { if (mapSize == 0) { float f = 2048; foreach (ConfigNode n in KCSet.Nodes()) { float x; if (float.TryParse(n.GetValue("kcPlanetMapSize") ?? "", System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out x)) f = x; } mapSize = Mathf.ClosestPowerOfTwo((int)Mathf.Clamp(f, 256, 4096)); } return mapSize; } }
        static int mapSize; static string shownSet = "";
        static readonly Dictionary<CelestialBody, Material> shown = new Dictionary<CelestialBody, Material>();
        static readonly Dictionary<CelestialBody, bool> state = new Dictionary<CelestialBody, bool>();
        static readonly List<UnityEngine.Object> made = new List<UnityEngine.Object>();
        static int working; static volatile Job now; static volatile bool hurry; public static volatile float Budget = 4f;                 // ms of the graphics card's time a frame
        static readonly HashSet<string> ahead = new HashSet<string>(); static string Mark(CelestialBody b) { return shownSet.GetHashCode() + b.bodyName; }

        public static bool Ready(CelestialBody cb) { return cb != null && shown.ContainsKey(cb); }

        /// <summary>A new system is bound: drop the old maps and start building the new ones.</summary>
        public static void Begin(Dictionary<KCPlanets.Body, CelestialBody> map)
        {
            // the same system again (a quickload, another scene): its maps stay, the ones in the making go on
            var sb = new System.Text.StringBuilder(); foreach (KeyValuePair<KCPlanets.Body, CelestialBody> kv in map) if (kv.Value != null) sb.Append(kv.Value.bodyName).Append('=').Append(kv.Key.name).Append('/').Append(kv.Value.Radius.ToString("0")).Append('#').Append(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(kv.Key)).Append(';');
            if (sb.Length > 0 && sb.ToString() == shownSet) { state.Clear(); return; } shownSet = sb.ToString();
            gen++;
            Job j; lock (todo) todo.Clear(); while (done.TryDequeue(out j)) { }
            shown.Clear(); state.Clear(); width.Clear(); first.Clear();
            foreach (UnityEngine.Object o in made) if (o != null) UnityEngine.Object.Destroy(o);
            made.Clear(); owned.Clear(); sharp.Clear();
            var jobs = new List<Job>();
            foreach (KeyValuePair<KCPlanets.Body, CelestialBody> kv in map)
            {
                CelestialBody cb = kv.Value; if (cb == null || cb.scaledBody == null) continue;
                try
                {
                    // Kopernicus' on-demand loader would put the template's (Moon's) textures back on the mesh
                    foreach (Component c in cb.scaledBody.GetComponents<Component>())
                        if (c != null && c.GetType().Name == "ScaledSpaceOnDemand") UnityEngine.Object.Destroy(c);
                    MeshFilter mf = cb.scaledBody.GetComponent<MeshFilter>();
                    int su, sv; double ou;
                    if (mf == null || mf.sharedMesh == null || !FitUV(mf.sharedMesh, out su, out ou, out sv)) { Debug.LogWarning("[KerbalCosmos.Maps] " + cb.bodyName + ": no usable scaled mesh"); continue; }
                    KCGroundMod mod = KCGround.ModOf(cb);
                    KCGroundMod.MapSpec spec = mod != null ? mod.Spec() : null;
                    int W = KCBake.Ready ? (cb.Radius > 4e5 ? MapSize : MapSize / 2) : spec == null || cb.Radius <= 1.5e6 && cb.Radius > 3e5 ? MapSize / 2 : cb.Radius > 1.5e6 ? MapSize : MapSize / 4;       // the body you are at gets a sharper one (Sharpen)
                    jobs.Add(new Job { gen = gen, cb = cb, b = kv.Key, spec = spec, R = cb.Radius, W = W, H = W / 2, su = su, sv = sv, ou = ou });
                }
                catch (Exception e) { Debug.LogWarning("[KerbalCosmos.Maps] " + cb.bodyName + ": " + e.Message); }
            }
            // the planets first, nearest the active craft first
            Vessel av = FlightGlobals.ActiveVessel;
            jobs.Sort((a, c) =>
            {
                if (av != null) { if (av.mainBody == a.cb) return -1; if (av.mainBody == c.cb) return 1; }
                return (a.b.parent != null).CompareTo(c.b.parent != null);
            });
            // v58: a quick 128 x 64 map of every terrain body first (a fraction of a second each), then the full ones. Until its
            // map is in, a body's KSP sphere is hidden: with ~7 s per full map that left planets invisible for a minute, and a
            foreach (Job jb in jobs)
                if (jb.spec != null)
                    Put(new Job { gen = jb.gen, cb = jb.cb, b = jb.b, spec = jb.spec, R = jb.R, W = 128, H = 64, su = jb.su, sv = jb.sv, ou = jb.ou });
            foreach (Job jb in jobs) { Put(jb); first[jb.cb] = new Job { gen = jb.gen, cb = jb.cb, b = jb.b, spec = jb.spec, R = jb.R, su = jb.su, sv = jb.sv, ou = jb.ou }; }
            if (Interlocked.CompareExchange(ref working, 1, 0) == 0) Task.Run(new Action(Worker));
        }

        // ---------------------------------------------------------------- worker threads
        static void Worker()
        {
            try
            {
                Job j;
                while (Take(out j) || todoPreview.TryDequeue(out j))
                {
                    if (!j.preview && j.gen != gen) continue;
                    var sw = System.Diagnostics.Stopwatch.StartNew(); string key = null; bool kept = false; now = j; hurry = false;
                    try
                    {
                        if (j.W > 128 && !j.preview) { key = KCMapStore.Key(j.b, j.spec, j.W, j.H, j.su, j.ou, j.sv); if (j.only && KCMapStore.Has(key) && j.only) continue; if (!j.only && KCMapStore.Load(key, out j.colBC, out j.nrmBC, out j.col, out j.nrm, out j.w, out j.h)) { kept = true; if (j.col != null) j.pic = Disc.Make(j.b, j.col, j.nrm, j.w, j.h, j.su, j.ou, j.sv); j.col = j.nrm = null; } }
                        if (!kept) {
                        Build(j); if (j.only && j.colBC == null) { lock (ahead) ahead.Remove(Mark(j.cb)); continue; } if (!j.preview && j.gen != gen) continue; if (j.W > 128 || j.preview) j.pic = Disc.Make(j.b, j.col, j.nrm, j.w, j.h, j.su, j.ou, j.sv); 
                        if (key != null && j.colBC != null && j.gen == gen) { byte[] k1 = j.colBC, k2 = j.nrmBC, k3 = j.W <= 2048 ? j.col : null, k4 = j.W <= 2048 ? j.nrm : null; int kw = j.w, kh = j.h; j.col = j.nrm = null; bool early = j.only; if (!early) { done.Enqueue(j); Say(j, sw, ""); } KCMapStore.Save(key, k1, k2, k3, k4, kw, kh); if (early) { Say(j, sw, "ahead, "); if (!j.only && j.gen == gen) done.Enqueue(j); } continue; }
                        j.col = j.nrm = null; }
                    }
                    catch (Exception e) { Debug.LogWarning("[KerbalCosmos.Maps] build " + j.b.name + ": " + e.Message); continue; }
                    if (j.preview || j.gen == gen) { done.Enqueue(j); Say(j, sw, j.preview ? "preview " : kept ? "from the store, " : ""); }
                }
            }
            finally { now = null; Interlocked.Exchange(ref working, 0); if ((!Empty || !todoPreview.IsEmpty) && Interlocked.CompareExchange(ref working, 1, 0) == 0) Task.Run(new Action(Worker)); }
        }

        static void Say(Job j, System.Diagnostics.Stopwatch sw, string how) { if (j.W > 128) Debug.Log("[KerbalCosmos.Maps] " + how + j.b.name + (j.cb != null ? " (" + j.cb.bodyName + ")" : "") + ": " + j.W + "x" + j.H + " in " + sw.ElapsedMilliseconds + " ms"); }
        static byte B(float v) { return v <= 0 ? (byte)0 : v >= 1 ? (byte)255 : (byte)(v * 255f + 0.5f); }
        static void Build(Job j)
        {
            int W = j.W, H = j.H, N = W * H, g0 = j.gen, threads = Math.Max(1, j.only ? Environment.ProcessorCount / 3 : Environment.ProcessorCount - 3); if (W >= 512 && OnCard(j, threads) || j.only) return; if (j.hd && W > 4096) { W = j.W = 4096; H = j.H = 2048; N = W * H; }
            var col = new byte[N * 4]; var nrm = new byte[N * 4]; j.w = W; j.h = H;
            KCPlanets.Body b = j.b; var po = new ParallelOptions { MaxDegreeOfParallelism = threads };
            if (j.spec == null)
            {   // no ground (gas and ice giants): belts and storms, no relief
                float[] gp = GiantParams(b); double fine = 2 * Math.PI / W;
                Parallel.For(0, H, po, () => { KCTerrain.SetGiant(gp); return 0; }, (y, st, l0) =>
                {
                    if (!j.preview && gen != g0) { st.Stop(); return l0; }
                    double lat = Lat(j, y), cl = Math.Cos(lat), sl = Math.Sin(lat);
                    for (int x = 0; x < W; x++)
                    {
                        double lon = Lon(j, x); int i = (y * W + x) * 4; float r, g, bl; KCTerrain.Giant(cl * Math.Cos(lon), sl, cl * Math.Sin(lon), fine, out r, out g, out bl);
                        col[i] = B(r); col[i + 1] = B(g); col[i + 2] = B(bl); col[i + 3] = 20;
                        nrm[i] = 255; nrm[i + 1] = 128; nrm[i + 2] = 255; nrm[i + 3] = 128;
                    }
                    return l0;
                }, l0 => { });
                j.col = col; j.nrm = nrm; Pack(j, threads); return;
            }
            // the ground's own height and colour, with the detail a texel can show
            KCGroundMod.MapSpec m = j.spec; var h = new float[N]; float sea = (float)m.sea; double px = 2 * Math.PI / W;
            Parallel.For(0, H, po, () =>
            {
                KCTerrain.SetParams(m.sp); float oct = KCTerrain.OctFor(px);
                KCTerrain.lodDrop = Math.Max(m.drop, m.sp[KCTerrain.I_detailOct] - oct - 0.8f); return oct;
            }, (y, st, oct) =>
            {
                if (!j.preview && gen != g0) { st.Stop(); return oct; }
                double lat = Lat(j, y), cl = Math.Cos(lat), sl = Math.Sin(lat);
                for (int x = 0; x < W; x++)
                {
                    double lon = Lon(j, x); float X = (float)(cl * Math.Cos(lon)), Y = (float)sl, Z = (float)(cl * Math.Sin(lon)), r, g, bl, a, w; int i = y * W + x;
                    float v = KCTerrain.Height(X, Y, Z); KCTerrain.Surface(X, Y, Z, v, oct, out r, out g, out bl, out a, out w);
                    h[i] = m.water && v < sea ? sea : v; i *= 4;
                    col[i] = B(r); col[i + 1] = B(g); col[i + 2] = B(bl); col[i + 3] = (byte)(w > 0.5f ? 255 : 20); if (w <= 0.5f) KCGroundMod.Lit(col, i);
                }
                return oct;
            }, l => { KCTerrain.lodDrop = 0; });
            if (!j.preview && gen != g0) return;
            double relief = m.relief, R = j.R;
            Parallel.For(0, H, po, y =>
            {
                double lat = Lat(j, y), dxm = Math.Max(1.0, R * Math.Cos(lat) * 2 * Math.PI / W), dym = R * Math.PI / H; int yu = Math.Min(H - 1, y + 1), yd = Math.Max(0, y - 1);
                for (int x = 0; x < W; x++)
                {
                    double nx = -(h[y * W + (x + 1) % W] - h[y * W + (x + W - 1) % W]) / (2 * dxm) * EXAGGERATE * relief, ny = -(h[yu * W + x] - h[yd * W + x]) / ((yu - yd) * dym) * EXAGGERATE * relief;
                    double L = 1 / Math.Sqrt(nx * nx + ny * ny + 1); int i = (y * W + x) * 4;
                    // r = 1 and a = x: read right by both UnpackNormal flavours (RG*A and the DXT5nm AG one)
                    nrm[i] = 255; nrm[i + 1] = B((float)(ny * L * 0.5 + 0.5)); nrm[i + 2] = B((float)(L * 0.5 + 0.5)); nrm[i + 3] = B((float)(nx * L * 0.5 + 0.5));
                }
            });
            j.col = col; j.nrm = nrm; Pack(j, threads);
        }
        const double EXAGGERATE = 1.5;                                                              // a texel evens out the slopes inside it
        // The same map made on the graphics card, a strip of rows after the other: large ones never lie in memory as a whole (only
        // compressed, and at half the size for the smaller mips and the disc).
        static byte[] stripC, stripN; static float[] stripH;
        static bool OnCard(Job j, int threads)
        {
            if (!KCBake.Ready) return false; int W = j.W, H = j.H, S = Math.Min(512, H), g0 = j.gen; bool ground = j.spec != null; KCGroundMod.MapSpec m = j.spec; float[] gp = ground ? null : GiantParams(j.b); float oct = 0, drop = 0;
            if (ground) { KCTerrain.SetParams(m.sp); oct = KCTerrain.OctFor(2 * Math.PI / W); drop = Math.Max(m.drop, m.sp[KCTerrain.I_detailOct] - oct - 0.8f); }
            if (stripH == null || stripH.Length != W * (S + 2)) { stripC = new byte[W * (S + 2) * 4]; stripH = new float[W * (S + 2)]; stripN = new byte[W * (S + 2) * 4]; } byte[] c = stripC, n = stripN; float[] h = stripH;
            int W2 = W / 2, H2 = H / 2, level0 = (W / 4) * (H / 4) * 16; bool whole = j.preview; byte[] c2 = new byte[whole ? W * H * 4 : W2 * H2 * 4], n2 = new byte[c2.Length], cb = null, nb = null; float sea = ground ? (float)m.sea : 0;
            var po = new ParallelOptions { MaxDegreeOfParallelism = threads };
            for (int y0 = 0; y0 < H; y0 += S)
            {
                int first = y0; if (!KCBake.Strip(ground ? m.sp : null, gp, W, H, y0 - 1, S + 2, j.su, j.ou, j.sv, oct, drop, c, h, () => !j.preview && gen != g0 || j.only && hurry)) return !j.preview && gen != g0 || j.only && hurry;
                if (ground && m.water) for (int i = 0; i < h.Length; i++) if (h[i] < sea) h[i] = sea;
                Parallel.For(0, S, po, y =>
                {
                    double lat = Lat(j, first + y), kx = 0, ky = 0; if (ground) { kx = EXAGGERATE * m.relief / (2 * Math.Max(1.0, j.R * Math.Cos(lat) * 2 * Math.PI / W)); ky = EXAGGERATE * m.relief / (2 * j.R * Math.PI / H); } int row = (y + 1) * W;
                    for (int x = 0; x < W; x++)
                    {
                        int i = (row + x) * 4; bool dry = ground && c[i + 3] <= 127; c[i + 3] = (byte)(ground && c[i + 3] > 127 ? 255 : 20); if (dry) KCGroundMod.Lit(c, i); if (!ground) { n[i] = 255; n[i + 1] = 128; n[i + 2] = 255; n[i + 3] = 128; continue; }
                        double nx = -(h[row + (x + 1 == W ? 0 : x + 1)] - h[row + (x == 0 ? W - 1 : x - 1)]) * kx, ny = -(h[row + W + x] - h[row - W + x]) * ky, L = 1 / Math.Sqrt(nx * nx + ny * ny + 1);
                        n[i] = 255; n[i + 1] = B((float)(ny * L * 0.5 + 0.5)); n[i + 2] = B((float)(L * 0.5 + 0.5)); n[i + 3] = B((float)(nx * L * 0.5 + 0.5));
                    }
                });
                if (whole) { Buffer.BlockCopy(c, W * 4, c2, y0 * W * 4, S * W * 4); Buffer.BlockCopy(n, W * 4, n2, y0 * W * 4, S * W * 4); continue; }
                Halve(c, W, S, c2, y0 / 2, po); Halve(n, W, S, n2, y0 / 2, po);
                byte[] part = new byte[W * S * 4]; Buffer.BlockCopy(c, W * 4, part, 0, part.Length); byte[] q = KCBlocks.BC3(part, W, S, false, threads); if (cb == null) { int all = Chain(W, H); cb = new byte[all]; nb = new byte[all]; } Buffer.BlockCopy(q, 0, cb, y0 / 4 * (W / 4) * 16, q.Length);
                for (int i = 0; i < part.Length; i += 4) { int k = W * 4 + i; part[i] = part[i + 1] = part[i + 2] = n[k + 1]; part[i + 3] = n[k + 3]; } q = KCBlocks.BC3(part, W, S, false, threads); Buffer.BlockCopy(q, 0, nb, y0 / 4 * (W / 4) * 16, q.Length);
            }
            if (whole) { j.col = c2; j.nrm = n2; j.w = W; j.h = H; return true; }
            byte[] r = KCBlocks.BC3(c2, W2, H2, true, threads); Buffer.BlockCopy(r, 0, cb, level0, Math.Min(r.Length, cb.Length - level0)); r = KCBlocks.BC3(Swap(n2), W2, H2, true, threads); Buffer.BlockCopy(r, 0, nb, level0, Math.Min(r.Length, nb.Length - level0));
            j.colBC = cb; j.nrmBC = nb; j.col = c2; j.nrm = n2; j.w = W2; j.h = H2; if (W > 4096) { stripC = stripN = null; stripH = null; } return true;
        }
        static int Chain(int w, int h) { int t = 0; for (;;) { t += Math.Max(1, (w + 3) / 4) * Math.Max(1, (h + 3) / 4) * 16; if (w == 1 && h == 1) return t; w = Math.Max(1, w / 2); h = Math.Max(1, h / 2); } }
        // S rows (after the first, which belongs to the strip before) at half the size into the picture o from its row at on
        static void Halve(byte[] s, int W, int S, byte[] o, int at, ParallelOptions po)
        {
            int W2 = W / 2; Parallel.For(0, S / 2, po, y => { int a = (2 * y + 1) * W * 4, b = a + W * 4, k = (at + y) * W2 * 4; for (int x = 0; x < W2; x++, a += 8, b += 8, k += 4) for (int q = 0; q < 4; q++) o[k + q] = (byte)((s[a + q] + s[a + 4 + q] + s[b + q] + s[b + 4 + q] + 2) >> 2); });
        }
        // compressed on the worker threads: four times the texels in the same graphics memory
        static void Pack(Job j, int threads)
        {
            if (j.preview) return;
            j.colBC = KCBlocks.BC3(j.col, j.W, j.H, true, threads); j.nrmBC = KCBlocks.BC3(Swap(j.nrm), j.W, j.H, true, threads);
        }
        // the block compressor works along the brightness of a block: x in alpha, y in all three colours
        static byte[] Swap(byte[] n) { var o = new byte[n.Length]; for (int i = 0; i < n.Length; i += 4) { o[i] = o[i + 1] = o[i + 2] = n[i + 1]; o[i + 3] = n[i + 3]; } return o; }
        // texel centre -> latitude / longitude in the body frame, by the mesh's own UV layout (FitUV)
        static double Lat(Job j, int y) { return ((y + 0.5) / j.H - 0.5) * Math.PI * j.sv; }
        static double Lon(Job j, int x) { return ((x + 0.5) / j.W - j.ou) * 2 * Math.PI * j.su; }

        /// <summary>How the scaled mesh lays the sphere on its texture: u = su * lon / 2pi + ou, v = 0.5 + sv * lat / pi.</summary>
        static bool FitUV(Mesh mesh, out int su, out double ou, out int sv)
        {
            su = 1; ou = 0; sv = 1;
            Vector3[] v = mesh.vertices; Vector2[] uv = mesh.uv;
            if (v == null || uv == null || v.Length < 50 || uv.Length != v.Length) return false;
            double best = -1, corr = 0;
            for (int s = -1; s <= 1; s += 2)
            {
                double cs = 0, sn = 0; int n = 0;
                for (int i = 0; i < v.Length; i += 3)
                {
                    Vector3 p = v[i].normalized; if (Math.Abs(p.y) > 0.9f) continue;
                    double lon = Math.Atan2(p.z, p.x), a = 2 * Math.PI * (uv[i].x - s * lon / (2 * Math.PI));
                    cs += Math.Cos(a); sn += Math.Sin(a); n++;
                }
                if (n == 0) return false;
                double r = Math.Sqrt(cs * cs + sn * sn) / n;
                if (r > best) { best = r; su = s; ou = Math.Atan2(sn, cs) / (2 * Math.PI); }
            }
            for (int i = 0; i < v.Length; i += 3) { Vector3 p = v[i].normalized; corr += (uv[i].y - 0.5) * Math.Asin(Mathf.Clamp(p.y, -1f, 1f)); }
            sv = corr >= 0 ? 1 : -1;
            if (ou < 0) ou += 1;
            Debug.Log("[KerbalCosmos.Maps] scaled mesh UV: u = " + su + " lon/2pi + " + ou.ToString("0.###") + " (fit " + best.ToString("0.###") + "), v = 0.5 " + (sv > 0 ? "+" : "-") + " lat/pi");
            return best > 0.9;
        }

        // v60: the scaled material of the real planet most like this one (RSS: Earth and Mars "Atmospheric" with a rim glow
        // from orbit, Jupiter and Neptune for giants, the Moon or Mercury for airless ones), our maps on it; the glow in the
        // planet's own sky colour. The template's (the Mun's) vacuum material had no glow at all.
        static Material DonorScaled(KCPlanets.Body b, CelestialBody cb)
        {
            try
            {
                if (b == null || FlightGlobals.Bodies == null) return null;
                string dn = KCGround.Like(b);
                if (dn == null) return null;
                CelestialBody d = FlightGlobals.Bodies.Find(x => x != null && x.bodyName == dn);
                Renderer dr = d != null && d.scaledBody != null ? d.scaledBody.GetComponent<Renderer>() : null;
                Material m = dr != null ? dr.sharedMaterial : null;
                if (m == null || m.shader == null || m.shader.name.IndexOf("Scatterer", StringComparison.OrdinalIgnoreCase) >= 0) return null;
                if (!loggedDonor.Contains(dn)) { loggedDonor.Add(dn); Debug.Log("[KerbalCosmos.Maps] scaled material of " + dn + ": " + m.shader.name); }
                return m;
            }
            catch (Exception) { return null; }
        }
        // the glowing rim of a planet with air is brightest towards its own star (KSP's component for the real planets; without it
        // the borrowed material keeps the real planet's last light direction: a lit night side)
        static void Rim(CelestialBody cb)
        {
            Sun st = KCSuns.Of(KCProxies.Star); if (st == null || cb.scaledBody == null) return;
            var d = cb.scaledBody.GetComponent<MaterialSetDirection>(); if (d == null) d = cb.scaledBody.AddComponent<MaterialSetDirection>();
            d.valueName = "_localLightDirection"; d.target = st.transform;
        }
        public const float RIM = 0.8f; static readonly Dictionary<CelestialBody, int> width = new Dictionary<CelestialBody, int>(); static float nextSharp;
        static int SHARP { get { return KCBake.Ready && MapSize >= 2048 && SystemInfo.graphicsMemorySize >= 5000 && SystemInfo.systemMemorySize >= 12000 ? Math.Min(8192, MapSize * 4) : Math.Min(4096, MapSize * 2); } }
        // the body you are at (or look at from close by): a sharper map, once
        static readonly List<CelestialBody> sharp = new List<CelestialBody>(); static readonly Dictionary<CelestialBody, List<UnityEngine.Object>> owned = new Dictionary<CelestialBody, List<UnityEngine.Object>>();
        /// <summary>The planet you picked (you are most likely on the way to it): its fine maps are made before you arrive, not in front of your eyes.</summary>
        public static bool Picked(CelestialBody cb) { KCPlanets.Body b = Picker.SelectedPlanet; CelestialBody p; return b != null ? KCProxies.TryGet(b, out p) && ReferenceEquals(p, cb) : ReferenceEquals(Picker.SelectedKspBody, cb) && !ReferenceEquals(cb, null); }
        static void Sharpen()
        {
            if (Time.unscaledTime < nextSharp) return; nextSharp = Time.unscaledTime + 1f;
            Vector3d eye; if (!KCCloudMaps.Eye(out eye)) return;
            if (working != 0)
            {
                CelestialBody c = null; double cd = double.MaxValue; foreach (CelestialBody q in first.Keys) if (q != null) { double d = (q.position - eye).magnitude / Math.Max(1, q.Radius); if (d > 3 && Picked(q)) d = 3; if (d < cd) { cd = d; c = q; } }
                near = c;
                // a map made ahead must not stand in the way of the planet you come to: that very one is shown when it is done, another waits
                Job w = now; int cw; if (w != null && w.only && c != null && cd < 200 && width.TryGetValue(c, out cw) && cw < SHARP) { if (ReferenceEquals(w.cb, c)) { w.only = false; width[c] = SHARP; if (!sharp.Contains(c)) sharp.Add(c); } else hurry = true; }
                return;
            }
            CelestialBody best = null; double bd = 200;
            foreach (KeyValuePair<CelestialBody, Material> kv in shown)
            {
                int w; if (kv.Key == null || !width.TryGetValue(kv.Key, out w) || w >= SHARP || !first.ContainsKey(kv.Key)) continue;
                double d = (kv.Key.position - eye).magnitude / Math.Max(1, kv.Key.Radius); if (d > 3 && Picked(kv.Key)) d = 3; if (d < bd) { bd = d; best = kv.Key; }
            }
            if (best == null) { Ahead(eye); return; }
            Job f; if (!first.TryGetValue(best, out f) || f.gen != gen || SystemInfo.graphicsMemorySize < 2500) return;
            // the sharpest maps only for the few bodies closest by: the farthest one of them goes back to its ordinary one
            if (SHARP > MapSize && sharp.Count >= (SystemInfo.graphicsMemorySize >= 7500 ? 4 : 2))
            {
                CelestialBody o = null; double od = bd; foreach (CelestialBody q in sharp) { double d = q != null ? (q.position - eye).magnitude / Math.Max(1, q.Radius) : 1e99; if (d > od) { od = d; o = q; } } Job g; if (ReferenceEquals(o, null)) return; sharp.Remove(o);
                if (o != null && first.TryGetValue(o, out g) && g.gen == gen) { width[o] = MapSize; Put(new Job { gen = gen, cb = g.cb, b = g.b, spec = g.spec, R = g.R, W = MapSize, H = MapSize / 2, su = g.su, sv = g.sv, ou = g.ou }); }
            }
            width[best] = SHARP; sharp.Add(best);
            Put(new Job { gen = gen, cb = f.cb, b = f.b, spec = f.spec, R = f.R, W = SHARP, H = SHARP / 2, su = f.su, sv = f.sv, ou = f.ou, hd = true });
            if (Interlocked.CompareExchange(ref working, 1, 0) == 0) Task.Run(new Action(Worker));
        }
        // Nothing to do: the sharp maps of the other planets here are made for the store, the nearest first, so that they are ready like KSP's own when you get there
        static void Ahead(Vector3d eye)
        {
            if (!KCBake.Ready || !KCMapStore.On || SHARP <= MapSize || Time.timeSinceLevelLoad < 20) return; CelestialBody best = null; double bd = double.MaxValue;
            foreach (KeyValuePair<CelestialBody, Job> kv in first) { CelestialBody b = kv.Key; Job q = kv.Value; if (b == null || q.gen != gen || b.Radius < 4e5) continue; int w; if (width.TryGetValue(b, out w) && w >= SHARP) continue; lock (ahead) if (ahead.Contains(Mark(b))) continue; double d = (b.position - eye).sqrMagnitude; if (d < bd) { bd = d; best = b; } }
            if (best == null) return; lock (ahead) { if (ahead.Count > 400) ahead.Clear(); ahead.Add(Mark(best)); } Job f = first[best]; near = null;
            Put(new Job { gen = gen, cb = f.cb, b = f.b, spec = f.spec, R = f.R, W = SHARP, H = SHARP / 2, su = f.su, sv = f.sv, ou = f.ou, hd = true, only = true }); if (Interlocked.CompareExchange(ref working, 1, 0) == 0) Task.Run(new Action(Worker));
        }
        static readonly Dictionary<CelestialBody, Job> first = new Dictionary<CelestialBody, Job>();
        static readonly HashSet<string> loggedDonor = new HashSet<string>();
        // the colours of the air at the limb, as the shader reads them: 0 the side of the star, about 0.4 where the sun sets, from 0.6
        // on the night: black (until now the ramp ran the other way round, and it was the night side that glowed)
        static Texture2D Ramp(Color c, bool giant)
        {
            var t = new Texture2D(256, 4, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, name = "KC rim" };
            var px = new Color[256 * 4]; Color day = Color.Lerp(c, Color.white, 0.15f) * (giant ? 0.5f : 0.7f), dusk = giant ? day * 0.35f : Color.Lerp(day * 0.35f, new Color(0.22f, 0.13f, 0.05f), 0.6f); float d = giant ? 0.2f : 0.3f, n = giant ? 0.45f : 0.6f;
            for (int x = 0; x < 256; x++)
            {
                float u = x / 255f;
                Color k = u < d ? Color.Lerp(day, dusk, u / d) : Color.Lerp(dusk, Color.black, (u - d) / (n - d)); k.a = 1;
                for (int y = 0; y < 4; y++) px[y * 256 + x] = k;
            }
            t.SetPixels(px); t.Apply(false, true); return t;
        }

        // ---------------------------------------------------------------- main thread
        /// <summary>Every frame, any scene: finished maps become textures, and each bound body's mesh is shown or hidden.</summary>
        public static void Tick()
        {
            Job j; Budget = QualitySettings.vSyncCount >= 2 || Application.targetFrameRate > 0 && Application.targetFrameRate <= 35 && QualitySettings.vSyncCount == 0 ? 8f : 4f; Sharpen();
            while (done.TryDequeue(out j))
            {
                if (j.pic != null) Disc.Show(j.b, j.pic); if (j.preview) continue;                  // the disc of this body in our own sky uses the same maps
                if (j.gen != gen || j.cb == null || j.cb.scaledBody == null) continue;
                try
                {
                    Renderer r = j.cb.scaledBody.GetComponent<Renderer>();
                    Material orig = DonorScaled(j.b, j.cb) ?? KCProxies.OrigMaterial(r);
                    if (r == null || orig == null) continue;
                    var ct = new Texture2D(j.W, j.H, TextureFormat.DXT5, true) { wrapModeU = TextureWrapMode.Repeat, wrapModeV = TextureWrapMode.Clamp, filterMode = FilterMode.Trilinear, anisoLevel = 8, name = "KC map " + j.b.name };
                    ct.LoadRawTextureData(j.colBC); ct.Apply(false, true);
                    var nt = new Texture2D(j.W, j.H, TextureFormat.DXT5, true, true) { wrapModeU = TextureWrapMode.Repeat, wrapModeV = TextureWrapMode.Clamp, filterMode = FilterMode.Trilinear, anisoLevel = 8, name = "KC normals " + j.b.name };
                    nt.LoadRawTextureData(j.nrmBC); nt.Apply(false, true);
                    j.colBC = j.nrmBC = null;
                    var mine = new List<UnityEngine.Object>(); var mat = new Material(orig) { name = "KC scaled " + j.b.name };
                    if (mat.HasProperty("_MainTex")) mat.SetTexture("_MainTex", ct);
                    if (mat.HasProperty("_BumpMap")) mat.SetTexture("_BumpMap", nt);
                    if (mat.HasProperty("_Color")) mat.SetColor("_Color", Color.white);
                    bool giant = j.b.type == 2 || j.b.type == 4;
                    if (mat.HasProperty("_rimColorRamp") && (j.b.atmo > 0 || giant)) { Texture2D ramp = Ramp(giant ? Color.Lerp(j.b.c1, j.b.ca, 0.3f) : j.b.ca, giant); mat.SetTexture("_rimColorRamp", ramp); mine.Add(ramp); }
                    // KSP's glowing limb knows the side the star is on only for the planet as a whole: strong, it lit up the night side's edge as well
                    if (mat.HasProperty("_rimBlend") && (giant || !KCVisuals.Skies.Contains(j.cb))) { mat.SetFloat("_rimBlend", RIM); mat.SetFloat("_rimPower", 5f); }
                    if (mat.HasProperty("_rimBlend") && !giant && KCVisuals.Skies.Contains(j.cb)) { mat.SetFloat("_rimBlend", 0.2f); mat.SetFloat("_rimPower", 6f); }        // scatterer draws the air: what it sets on its own planets
                    // what it had before goes a moment later (a sharp map is a hundred megabytes on the card)
                    mine.Add(ct); mine.Add(nt); mine.Add(mat); List<UnityEngine.Object> before; if (owned.TryGetValue(j.cb, out before)) foreach (UnityEngine.Object o in before) { made.Remove(o); if (o != null) UnityEngine.Object.Destroy(o, 1f); } owned[j.cb] = mine; made.AddRange(mine);
                    shown[j.cb] = mat; state.Remove(j.cb); Rim(j.cb);
                    int had; width[j.cb] = Math.Max(j.W, width.TryGetValue(j.cb, out had) ? had : 0);
                }
                catch (Exception e) { Debug.LogWarning("[KerbalCosmos.Maps] texture " + j.cb.bodyName + ": " + e.Message); }
            }
        }

        static readonly HashSet<KCPlanets.Body> asked = new HashSet<KCPlanets.Body>(), askedBig = new HashSet<KCPlanets.Body>();
        /// <summary>The map of a body for the disc our own sky draws: its textures in KCRender, made if need be (a small one at once, a sharper
        /// one for a planet seen from close by).</summary>
        public static bool DiscMap(KCPlanets.Body b, out int texC, out int texN, out float su, out float ou, out float sv)
        {
            bool big, have = Disc.Get(b, out texC, out texN, out su, out ou, out sv, out big); if (b == null || !Disc.Ok) return have;
            CelestialBody pcb; bool bound = KCProxies.TryGet(b, out pcb);              // bound: the first ones come with its globe's map
            if (!have && !bound && asked.Add(b)) { Ask(b, 128); Ask(b, Disc.W); }
            if (have && !big && !bound && b.pix > 90 && KCBake.Ready && askedBig.Add(b)) Ask(b, Disc.BW);
            return have;
        }
        static void Ask(KCPlanets.Body b, int W)
        {
            KCGroundMod.MapSpec spec = b.sp == null ? null : new KCGroundMod.MapSpec { sp = b.sp, water = b.water > 0, relief = KCGround.ReliefM(b), sea = KCPlanets.SeaLevel(b), drop = (float)KCGroundMod.Drop(KCGroundMod.Shortest(b.R)) };
            todoPreview.Enqueue(new Job { b = b, spec = spec, R = b.R, W = W, H = W / 2, su = 1, ou = 0.5, sv = 1, preview = true }); if (Interlocked.CompareExchange(ref working, 1, 0) == 0) Task.Run(new Action(Worker));
        }

        public static void Apply(bool show)
        {
            if (shown.Count == 0) return;
            Material hid = KCProxies.HiddenMaterial;
            foreach (KeyValuePair<CelestialBody, Material> kv in shown)
            {
                bool cur; if (state.TryGetValue(kv.Key, out cur) && cur == show) continue;
                if (kv.Key == null || kv.Key.scaledBody == null) continue;
                Renderer r = kv.Key.scaledBody.GetComponent<Renderer>(); if (r == null) continue;
                if (show)
                {
                    // what other mods have put over the planet's own material stays (eclipse shadows, city lights)
                    var ms = new List<Material> { kv.Value }; foreach (Material m in r.sharedMaterials) if (m != null && m != kv.Value && m.shader != null && (m.shader.name.StartsWith("Scatterer") || m.shader.name.StartsWith("EVE"))) ms.Add(m);
                    r.sharedMaterials = ms.ToArray();
                }
                else if (hid != null) r.sharedMaterials = new[] { hid };
                state[kv.Key] = show;
            }
        }
        public static void Invalidate() { state.Clear(); }
        /// <summary>KSP is drawing this bound body's scaled sphere with its map right now.</summary>
        public static bool Showing(CelestialBody cb) { bool cur; return cb != null && shown.ContainsKey(cb) && state.TryGetValue(cb, out cur) && cur; }
        internal static void Forget(KCPlanets.Body b, bool big) { if (big) askedBig.Remove(b); else asked.Remove(b); }
    }

    [KSPAddon(KSPAddon.Startup.Instantly, true)]
    public class KCScaledMapsRunner : MonoBehaviour
    {
        void Awake() { DontDestroyOnLoad(gameObject); GameEvents.onGameSceneLoadRequested.Add(OnScene); }   // instance method: KSP's events need a target
        void OnScene(GameScenes s) { KCScaledMaps.Invalidate(); }
        void Update() { try { KCScaledMaps.Tick(); } catch (Exception e) { KCOops.Log("Maps", e); } }
        void LateUpdate()
        {
            try
            {
                // shown in F7 too: as at home, pressing F7 changes nothing near the planet (Free camera's far regime parks the
                if (HighLogic.LoadedSceneIsFlight) KCScaledMaps.Apply(true);
                else if (HighLogic.LoadedScene == GameScenes.TRACKSTATION) KCScaledMaps.Apply(true);
            }
            catch (Exception) { }
        }
    }

    /// <summary>Maps for the discs in our own sky, in KCRender: a fixed number of places used by the bodies drawn most recently, so the graphics
    /// memory stays bounded however far you fly: many small ones and a few large ones for what is close by.</summary>
    static class Disc
    {
        public const int W = 512, H = 256, BW = 2048, BH = 1024; const int SMALL = 32, BIG = 3;
        public class Pic { public byte[] col, nrm; public int w, h, su, sv, detail; public double ou; }
        class Slot { public int col = -1, nrm = -1; public KCPlanets.Body body; public float used, su, ou, sv; public bool ready; public int from; }
        static readonly Slot[] small = new Slot[SMALL], large = new Slot[BIG]; static readonly Dictionary<KCPlanets.Body, Slot> bySmall = new Dictionary<KCPlanets.Body, Slot>(), byLarge = new Dictionary<KCPlanets.Body, Slot>();
        static bool tried, ok;
        public static bool Ok { get { if (!tried) { tried = true; ok = KCR.KCR_UpdateTexture2D != null && KCR.KCR_CreateTexture2D != null; } return ok; } }
        public static bool Get(KCPlanets.Body b, out int c, out int n, out float su, out float ou, out float sv, out bool big)
        {
            c = n = -1; su = ou = sv = 0; big = false; Slot s = null; if (b == null) return false;
            if (byLarge.TryGetValue(b, out s) && s.ready) big = true; else if (!bySmall.TryGetValue(b, out s) || !s.ready) return false;
            s.used = Time.unscaledTime; c = s.col; n = s.nrm; su = s.su; ou = s.ou; sv = s.sv; return true;
        }
        static byte[] Fit(byte[] px, int w, int h, int W2, int H2)
        {
            var o = new byte[W2 * H2 * 4]; if (w < W2) { for (int y = 0; y < H2; y++) for (int x = 0; x < W2; x++) { double fx = (x + 0.5) * w / W2 - 0.5, fy = (y + 0.5) * h / H2 - 0.5; int x0 = (int)Math.Floor(fx), y0 = (int)Math.Floor(fy); double u = fx - x0, v = fy - y0; int xa = (x0 + w) % w, xb = (x0 + 1) % w, ya = Math.Max(0, y0), yb = Math.Min(h - 1, y0 + 1), i = (y * W2 + x) * 4; for (int q = 0; q < 4; q++) o[i + q] = (byte)((px[(ya * w + xa) * 4 + q] * (1 - u) + px[(ya * w + xb) * 4 + q] * u) * (1 - v) + (px[(yb * w + xa) * 4 + q] * (1 - u) + px[(yb * w + xb) * 4 + q] * u) * v + 0.5); } return o; }
            int f = w / W2, g = h / H2, k = f * g;                                               // whole-number downsampling (box)
            Parallel.For(0, H2, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 3) }, y =>
            {
                for (int x = 0; x < W2; x++)
                {
                    int r = 0, gr = 0, bl = 0, a = 0, i = (y * W2 + x) * 4; for (int yy = 0; yy < g; yy++) for (int xx = 0; xx < f; xx++) { int q = ((y * g + yy) * w + x * f + xx) * 4; r += px[q]; gr += px[q + 1]; bl += px[q + 2]; a += px[q + 3]; }
                    o[i] = (byte)(r / k); o[i + 1] = (byte)(gr / k); o[i + 2] = (byte)(bl / k); o[i + 3] = (byte)(a / k);
                }
            });
            return o;
        }
        /// <summary>Worker: the disc's picture from a map, with the planet's weather on it if a cloud mod shows it there too.</summary>
        public static Pic Make(KCPlanets.Body b, byte[] col, byte[] nrm, int w, int h, int su, double ou, int sv)
        {
            if (col == null || nrm == null) return null; int tw = w >= BW ? BW : W, th = tw / 2; var p = new Pic { col = Fit(col, w, h, tw, th), nrm = Fit(nrm, w, h, tw, th), w = tw, h = th, su = su, ou = ou, sv = sv };
            KCCloudGen.Spec cs = KCVisuals.SetBodyClouds != null ? KCVisuals.WeatherOf(b) : null; if (cs != null) Clouds.Composite(b, KCCloudGen.Build(cs, tw, th, KCCloudMaps.Threads), p.col, p.nrm, tw, th, su, ou, sv); p.detail = w; return p;
        }
        /// <summary>Main thread.</summary>
        public static void Show(KCPlanets.Body b, Pic p)
        {
            if (!Ok || b == null || p == null) return; bool big = p.w >= BW; Slot[] slots = big ? large : small; Dictionary<KCPlanets.Body, Slot> by = big ? byLarge : bySmall; Slot s;
            if (!by.TryGetValue(b, out s))
            {
                int pick = 0; for (int i = 0; i < slots.Length; i++) { if (slots[i] == null) { pick = i; break; } if (slots[i].used < slots[pick].used) pick = i; }
                if (slots[pick] == null)
                {
                    var zero = new byte[p.w * p.h * 4]; slots[pick] = new Slot { col = KCR.KCR_CreateTexture2D(p.w, p.h, 0, zero, p.w * 4, 1), nrm = KCR.KCR_CreateTexture2D(p.w, p.h, 0, zero, p.w * 4, 1) };
                    if (slots[pick].col < 0 || slots[pick].nrm < 0) { slots[pick] = null; if (!big) ok = false; Debug.LogWarning("[KerbalCosmos.Maps] disc textures: " + KCR.LastError()); return; }
                }
                s = slots[pick]; if (s.body != null) { by.Remove(s.body); KCScaledMaps.Forget(s.body, big); } s.body = b; by[b] = s; s.from = 0;
            }
            if (p.detail < s.from) return; s.from = p.detail; KCR.KCR_UpdateTexture2D(s.col, p.col, p.w * 4, p.h); KCR.KCR_UpdateTexture2D(s.nrm, p.nrm, p.w * 4, p.h);
            s.su = p.su; s.ou = (float)p.ou; s.sv = p.sv; s.ready = true; s.used = Time.unscaledTime;
        }
    }

    /// <summary>A planet's weather (KCCloudGen, the same maps its real clouds get up close) drawn into its F7 disc map.</summary>
    static class Clouds
    {
        public static void Composite(KCPlanets.Body b, KCCloudGen.Maps m, byte[] col, byte[] nrm, int W, int H, int su, double ou, int sv)
        {
            if (m == null) return;
            Color tint = m.thick ? KCVisuals.ThickTint(b.c1) : b.cloudTint; double drift = Planetarium.fetch != null ? KCVisuals.Drift(b, Planetarium.GetUniversalTime()) : 0; var k1 = new byte[4]; var k2 = new byte[4];   // where the wind has carried it by now, as the real clouds up close
            for (int y = 0; y < H; y++)
            {
                double lat = ((y + 0.5) / H - 0.5) * Math.PI * sv, cl = Math.Cos(lat); int my = Math.Max(0, Math.Min(m.H - 1, (int)((0.5 - lat / Math.PI) * m.H)));
                for (int x = 0; x < W; x++)
                {
                    double lon = ((x + 0.5) / W - ou) * 2 * Math.PI * su, u = 0.5 + Math.Atan2(cl * Math.Cos(lon), cl * Math.Sin(lon)) / (2 * Math.PI) + drift;
                    int mx = ((int)(u * m.W) % m.W + m.W) % m.W, q = my * m.W + mx, i = (y * W + x) * 4, q2 = my / m.S * (m.W / m.S) + mx / m.S;
                    KCCloudMaps.Look(m.cov[q], m.type[q2], m.thick ? 1 : m.thin ? 2 : 0, k1); KCCloudMaps.Look(m.top[q2], m.topType[q2], 2, k2);        // (the same look as the cloud mod's orbit layers)
                    float a1 = m.thin ? 0f : k1[3] / 255f, a2 = m.thick ? 0f : k2[3] / 255f, l1 = k1[0] / 255f, cov = 1f - (1f - a1) * (1f - a2); if (cov < 0.01f) continue;
                    float l = Mathf.Lerp(l1, 0.97f, a2 / Mathf.Max(0.01f, cov) * 0.7f);
                    col[i] = (byte)Mathf.Lerp(col[i], tint.r * l * 255f, cov); col[i + 1] = (byte)Mathf.Lerp(col[i + 1], tint.g * l * 255f, cov); col[i + 2] = (byte)Mathf.Lerp(col[i + 2], tint.b * l * 255f, cov);
                    if (cov > 0.4f) col[i + 3] = 20;                                            // no sea glint through clouds
                    nrm[i + 1] = (byte)Mathf.Lerp(nrm[i + 1], 128, cov); nrm[i + 3] = (byte)Mathf.Lerp(nrm[i + 3], 128, cov); nrm[i + 2] = (byte)Mathf.Lerp(nrm[i + 2], 255, cov);
                }
            }
        }
    }
}
