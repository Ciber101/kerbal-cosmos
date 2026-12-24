// KerbalCosmos: galaxies and nebulae up close as 3D sprite clouds, rendered natively.
// setup's harvest script), read at startup. Nothing of them ships with Kerbal Cosmos.
// Model file (as found on disk): 4-byte tag GM01 (galaxy) or NM01 (nebula); floats at 0x40 and 0x68: level-of-detail
// scales; floats at 0x50 / 0x54: emission / absorption brightness; int at 0x98: node count; int at 0xB8: particle
// count; particles from 0xC0 + nodes x 24, each 4 vertices x 16 bytes: half4 (x, y, z, size), unorm4 (r, g, b,
// brightness), unorm4 (atlas tile / 256, corner, rotation, 1 = glowing / 0 = dust). Sprite atlases: Textures/sprites_gal.png and sprites_neb.png (also from setup).
// Rendering: kc_galaxy_model.hlsl through KCRender.dll into the HDR layer, premultiplied, sorted far to near.
// Brightness conserves light: the model's integrated light equals the catalog magnitude at any distance (the same flux
// as its point far away), so surface brightness is constant; GalaxyGain / NebulaGain are the per-family calibrations.
// LOD: far away only every k-th particle is drawn (at most ~3 per square pixel of the object), sprites enlarged by sqrt k.
// Inside a galaxy the model is rendered into a 6-face RGBA16F sky cube that is re-rendered when the camera has moved,
// and drawn as the background of the HDR layer every frame.
// Orientation: model x, y = the catalog's in-plane axes U, V, z = U x V.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEngine;

namespace KerbalCosmos
{
    public static class KCGalaxies
    {
        public static float GalaxyGain = 1f, NebulaGain = 1f, BulgeGain = 1f, DustGain = 1f;
        public static int CubeSize = 0; public static bool Enabled = true;   // 0 = CubeResolution of the window, at most CubeMaxSize
        public static float CubeResolution = 0.75f, CubeThreshold = 0.0005f, CubeMinFOV = 10f; public static int CubeMaxSize = 2048;

        class Model
        {
            public string file, path; public int dso; public bool neb; public float em, ab = 1f, light; public int n;
            public float[] px, py, pz; public int vb = -1, ib = -1; public uint[] idx; public float[] keys; public int[] order; public int nIdx;
            public double lod = -1; public Vector3d lastCm = new Vector3d(double.NaN, 0, 0);
            public double R; public Vector3d C, X, Y, Z; public double lastPix; public float lastFade;
            public Model tpl; public float lastSeen;                                  // pooled instance: shares tpl's vertex data
            public bool template, loaded, loading; public float lastUsed; public int vbCap, ibCap;   // on-demand data
            public volatile bool readDone; public byte[] pendVerts; public float[] pendX, pendY, pendZ; public int pendN; public float pendEm;
        }
        // model presets (dso_models.cfg): model name -> catalog object / galaxy type pool, and all its parameters
        static readonly Dictionary<string, string> presetObject = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        static readonly Dictionary<string, string> presetType = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        // preset "Radius (disk radius, bulge radius, bulge thickness)" and bParticleColor of SpiralGalaxy models: their bulge is
        // drawn by KCBulges over the sprites
        static readonly Dictionary<string, Vector4> presetBulge = new Dictionary<string, Vector4>(StringComparer.OrdinalIgnoreCase);
        static readonly Dictionary<string, Vector3> presetBulgeCol = new Dictionary<string, Vector3>(StringComparer.OrdinalIgnoreCase);
        public struct BulgeInfo { public int dso; public Vector3d C, X, Y, Z; public double a, c; public Vector3 col; public float fade; public double R; }
        /// <summary>Bulges of the galaxy models (not the Milky Way from inside: its look there is the sprites alone).</summary>
        public static void GetBulges(List<BulgeInfo> list, Vector3d cam, float spriteScale)
        {
            list.Clear(); if (!ok) return;
            foreach (Model m in models)
            {
                if (m.neb || (m.dso == KCCatalog.MilkyWay && Inside)) continue;   // outside, the Milky Way's bulge is drawn too (dso_models: Radius 1 0.15 0.08, bParticleColor)
                string f = m.tpl != null ? m.tpl.file : m.file; Vector4 b; Vector3 col;
                if (!presetBulge.TryGetValue(f, out b) || !presetBulgeCol.TryGetValue(f, out col)) continue;
                double disk = Math.Max(0.1, b.x);
                list.Add(new BulgeInfo { dso = m.dso, C = m.C, X = m.X, Y = m.Y, Z = m.Z, a = m.R * b.y / disk, c = m.R * b.z / disk, col = col, R = m.R, fade = Level(m, m.R / Math.Max(1e-9, (m.C - cam).magnitude) * spriteScale) });
            }
        }
        static readonly Dictionary<string, List<Model>> typePool = new Dictionary<string, List<Model>>(StringComparer.OrdinalIgnoreCase);
        static int[] pooledDso; static Model[] pooledTpl; static float nextPoolScan;
        const int MAX_INSTANCES = 48;
        static readonly List<Model> models = new List<Model>();
        static readonly Dictionary<int, Model> byDso = new Dictionary<int, Model>();
        static int pGal = -1, pNeb = -1, pOcc = -1, pSky = -1, texGal = -1, texNeb = -1;
        static bool ok; static string dir;
        static readonly float[] cb = new float[48], sky = new float[20];
        public static bool Active { get { return ok; } }
        /// <summary>True when the catalog object i is drawn by this renderer (DeepSky then skips it).</summary>
        public static bool DrawsNatively(int i) { return ok && (byDso.ContainsKey(i) || i == KCCatalog.MilkyWay || HasTypeModel(i) || (KCCatalog.IsProcSlot(i) && KCCatalog.DTypeIdx[i] >= 0 && PoolType(KCCatalog.DStrings[KCCatalog.DTypeIdx[i]]) != null)); }
        public static bool Inside;   // camera inside the Milky Way model this frame
        public static void Shutdown() { ok = false; }
        /// <summary>Once a frame, first: where every model is and how it lies this moment (KCTime), in the frame where the
        /// galaxies stand still (from the Sun of year 0). Cameras given to this class are in the same frame.</summary>
        public static void Place(Vector3d cam) { if (!ok) return; foreach (Model m in models) Place(m); Model mw; if (byDso.TryGetValue(KCCatalog.MilkyWay, out mw)) Inside = (cam - mw.C).magnitude < 1.5 * mw.R; }
        static void Place(Model m)
        {
            Vector3d U, V; KCTime.Axes(m.dso, out U, out V); m.X = U.normalized; m.Y = (V - m.X * Vector3d.Dot(V, m.X)).normalized; m.Z = Vector3d.Cross(m.X, m.Y).normalized;
            m.C = KCCatalog.DKind[m.dso] <= 1 ? KCCatalog.DsoStill(m.dso) : KCTime.DsoNow(m.dso) - KCTime.Shift;
        }

        public static void Init(string pluginDir)
        {
            dir = pluginDir;
            try
            {
                foreach (ConfigNode node in KCSet.Nodes())
                {
                    bool b; float v; int iv;
                    if (node.HasValue("kcLiveGalaxies") && bool.TryParse(node.GetValue("kcLiveGalaxies"), out b)) Enabled = b;
                    if (node.HasValue("kcGalaxyGain") && float.TryParse(node.GetValue("kcGalaxyGain"), NumberStyles.Float, CultureInfo.InvariantCulture, out v)) GalaxyGain = v;
                    if (node.HasValue("kcNebulaGain") && float.TryParse(node.GetValue("kcNebulaGain"), NumberStyles.Float, CultureInfo.InvariantCulture, out v)) NebulaGain = v;
                    if (node.HasValue("kcBulgeGain") && float.TryParse(node.GetValue("kcBulgeGain"), NumberStyles.Float, CultureInfo.InvariantCulture, out v)) BulgeGain = v;
                    if (node.HasValue("kcDustGain") && float.TryParse(node.GetValue("kcDustGain"), NumberStyles.Float, CultureInfo.InvariantCulture, out v)) DustGain = v;
                    if (node.HasValue("kcGalaxyCubeSize") && int.TryParse(node.GetValue("kcGalaxyCubeSize"), out iv)) CubeSize = iv <= 0 ? 0 : Mathf.Clamp(iv, 256, 4096);
                }
                if (!Enabled) { Debug.Log("[KerbalCosmos.KCGalaxies] disabled (kcLiveGalaxies = false): baked sky kept"); return; }
                string src = File.ReadAllText(Path.Combine(dir, "Shaders/kc_galaxy_model.hlsl"));
                pGal = KCR.KCR_CreateProgram("kc_galaxy_model", src, "h,c,c", 0);
                pNeb = KCR.KCR_CreateProgram("kc_nebula_model", "#define NEBULA 1\n" + src, "h,c,c", 0);
                pOcc = KCR.KCR_CreateProgram("kc_galaxy_occlude", "#define OCCLUDE 1\n" + src, "h,c,c", 0);   // < 0: no extra blocking
                pSky = KCR.KCR_CreateProgram("kc_sky_cube", File.ReadAllText(Path.Combine(dir, "Shaders/kc_sky_cube.hlsl")), "", 0);
                if (pGal < 0 || pNeb < 0 || pSky < 0) { Debug.LogError("[KerbalCosmos.KCGalaxies] shader compile failed: " + KCR.LastError()); return; }
                texGal = LoadAtlas(Path.Combine(dir, "Textures/sprites_gal.png")); texNeb = LoadAtlas(Path.Combine(dir, "Textures/sprites_neb.png"));
                if (texGal < 0 || texNeb < 0) { Debug.LogError("[KerbalCosmos.KCGalaxies] sprite atlases missing: " + KCR.LastError()); return; }
                LoadPresets(Path.Combine(dir, "dso_models.cfg"));
                string cache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Cosmographic/SpaceEngine/models");
                LoadModels(Path.Combine(dir, "Models/galaxies"), false); LoadModels(Path.Combine(dir, "Models/nebulae"), true);
                LoadModels(Path.Combine(cache, "galaxies"), false); LoadModels(Path.Combine(cache, "nebulae"), true);
                BuildPools();
                if (!byDso.ContainsKey(KCCatalog.MilkyWay)) { Debug.LogError("[KerbalCosmos.KCGalaxies] Milky Way model missing: baked sky kept"); return; }
                if (CubeSize <= 0) CubeSize = Mathf.Clamp(Mathf.RoundToInt((SystemInfo.graphicsMemorySize < 5000 ? 0.5f : CubeResolution) * Mathf.Max(Screen.width, Screen.height)), 256, CubeMaxSize);
                foreach (SkyBox b in skies) b.cube = KCR.KCR_CreateCubeTarget(CubeSize);
                if (skies[0].cube < 0 || skies[1].cube < 0) { Debug.LogError("[KerbalCosmos.KCGalaxies] cube target: " + KCR.LastError()); return; }
                ok = true;
                Debug.Log("[KerbalCosmos.KCGalaxies] galaxy/nebula models ready: " + models.Count + " models, cube " + CubeSize + " px");
            }
            catch (Exception e) { Debug.LogError("[KerbalCosmos.KCGalaxies] init failed, baked sky kept: " + e); ok = false; }
        }

        static int LoadAtlas(string path)
        {
            if (!File.Exists(path)) return -1;
            var t = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            if (!ImageConversion.LoadImage(t, File.ReadAllBytes(path), false)) return -1;
            int w = t.width, h = t.height; Color32[] px = t.GetPixels32();
            var data = new byte[w * h];
            for (int y = 0; y < h; y++)                       // Unity rows are bottom-up: store the PNG's top row first
            {
                int src = (h - 1 - y) * w, dst = y * w;
                for (int x = 0; x < w; x++) data[dst + x] = px[src + x].r;
            }
            UnityEngine.Object.Destroy(t);
            if (tileMean == null)                              // (the galaxies' atlas is loaded first) mean of each of the 4 x 4 sprites
            {
                var tm = new float[16]; for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) tm[Math.Min(3, y * 4 / h) * 4 + Math.Min(3, x * 4 / w)] += data[y * w + x]; for (int k = 0; k < 16; k++) tm[k] /= 255f * w * h / 16f; tileMean = tm;
            }
            return KCR.KCR_CreateTexture2D(w, h, 1, data, w, 1);
        }

        // ---- model name -> catalog object
        static readonly Dictionary<string, string> NebNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
            { "BarnardsLoop", "Barnard's Loop" }, { "california", "California Nebula" }, { "carina", "Carina Nebula" }, { "cocoon", "Cocoon Nebula" },
            { "crescent", "Crescent Nebula" }, { "Flame", "Flame Nebula" }, { "heart", "Heart Nebula" }, { "Horse", "Horsehead Nebula" },
            { "lagoon", "Lagoon Nebula" }, { "north", "North America Nebula" }, { "pacman", "Pacman Nebula" }, { "rhooph", "Rho Ophiuchi" },
            { "rosette", "Rosette Nebula" }, { "soul", "Soul Nebula" }, { "wizard", "Wizard Nebula" }, { "Trifid", "Trifid Nebula" },
            { "Pleiades", "Pleiades" }, { "Milkyway", "Milky Way" } };
        static string Norm(string s) { var b = new System.Text.StringBuilder(); foreach (char ch in s) if (char.IsLetterOrDigit(ch)) b.Append(char.ToLowerInvariant(ch)); return b.ToString(); }
        static Dictionary<string, int> aliasIndex;
        static int FindDso(string stem)
        {
            if (stem.Equals("Milkyway", StringComparison.OrdinalIgnoreCase)) return KCCatalog.MilkyWay;
            if (aliasIndex == null)
            {
                aliasIndex = new Dictionary<string, int>();
                for (int i = 0; i < KCCatalog.DsoCount; i++)
                    foreach (string a in KCCatalog.Aliases(KCCatalog.DsoName(i))) { string k = Norm(a); if (k.Length > 0 && !aliasIndex.ContainsKey(k)) aliasIndex[k] = i; }
            }
            string name; int idx;
            if (presetObject.TryGetValue(stem, out name) && aliasIndex.TryGetValue(Norm(name), out idx)) return idx;
            if (NebNames.TryGetValue(stem, out name) && aliasIndex.TryGetValue(Norm(name), out idx)) return idx;
            if (aliasIndex.TryGetValue(Norm(stem), out idx)) return idx;
            if (aliasIndex.TryGetValue(Norm(stem + " nebula"), out idx)) return idx;
            return -1;
        }

        static void LoadModels(string folder, bool neb)
        {
            if (!Directory.Exists(folder)) { Debug.Log("[KerbalCosmos.KCGalaxies] no model folder " + folder); return; }
            int nHead = 0;
            foreach (string f in Directory.GetFiles(folder, "*.nm"))
            {
                string stem = Path.GetFileNameWithoutExtension(f);
                if (loadedStems.Contains(stem)) continue;
                int dso = FindDso(stem);
                bool template = dso < 0 && !neb && presetType.ContainsKey(stem);
                if (dso < 0 && !template) continue;
                if (dso >= 0 && byDso.ContainsKey(dso)) continue;
                try
                {
                    byte[] d = new byte[0xC0];
                    using (var fs = new FileStream(f, FileMode.Open, FileAccess.Read)) { if (fs.Read(d, 0, 0xC0) != 0xC0) continue; }
                    string tag = System.Text.Encoding.ASCII.GetString(d, 0, 4);
                    if (tag != "GM01" && tag != "NM01") continue;
                    var m = new Model { file = stem, dso = dso, neb = tag == "NM01", path = f, template = template, vb = -1, ib = -1 };

                    m.em = BitConverter.ToSingle(d, 0x50); m.ab = BitConverter.ToSingle(d, 0x54);
                    m.n = BitConverter.ToInt32(d, 0xB8);
                    if (m.n <= 0) continue;
                    loadedStems.Add(stem); nHead++;
                    string ty; if (!neb && presetType.TryGetValue(stem, out ty)) { List<Model> pl; if (!typePool.TryGetValue(ty, out pl)) typePool[ty] = pl = new List<Model>(); pl.Add(m); }
                    if (template) { m.dso = -1; templates.Add(m); continue; }
                    m.R = KCCatalog.DRadius[dso]; Place(m);
                    models.Add(m); byDso[dso] = m;
                    if (dso == KCCatalog.MilkyWay) { ReadData(m); FinishLoad(m); }          // always resident
                }
                catch (Exception e) { Debug.LogWarning("[KerbalCosmos.KCGalaxies] " + stem + ": " + e.Message); }
            }
            Debug.Log("[KerbalCosmos.KCGalaxies] " + nHead + " " + (neb ? "nebula" : "galaxy") + " models found in " + folder);
        }
        static void ReadData(Model m)
        {
            byte[] d = File.ReadAllBytes(m.path);
            int nodes = BitConverter.ToInt32(d, 0x98), n = BitConverter.ToInt32(d, 0xB8), off = 0xC0 + nodes * 24;
            if (n != m.n || off + n * 64 > d.Length) throw new Exception(m.file + ": unexpected sizes");
            var verts = new byte[n * 64]; Buffer.BlockCopy(d, off, verts, 0, verts.Length);
            float[] x = new float[n], y = new float[n], z = new float[n];
            for (int p = 0; p < n; p++)
            {
                int o = off + p * 64;
                x[p] = HalfToFloat(BitConverter.ToUInt16(d, o)); y[p] = HalfToFloat(BitConverter.ToUInt16(d, o + 2)); z[p] = HalfToFloat(BitConverter.ToUInt16(d, o + 4));
            }
            // its light from far away: every glowing sprite's area x colour x brightness x the mean of its picture (kc_galaxy_model.hlsl)
            double light = 0; for (int p = 0; p < n && !m.neb; p++)
            {
                int o = off + p * 64; if (d[o + 15] < 128) continue; float s = HalfToFloat(BitConverter.ToUInt16(d, o + 6)); int tile = d[o + 12] & 15;
                light += 4.0 * s * s * (0.2126 * d[o + 8] + 0.7152 * d[o + 9] + 0.0722 * d[o + 10]) * d[o + 11] / 65025.0 * (tileMean != null ? tileMean[tile] : 0.3f);
            }
            m.light = (float)light; m.pendVerts = verts; m.pendX = x; m.pendY = y; m.pendZ = z; m.pendN = n; m.pendEm = m.em;
        }


        // ---- on-demand model data (worker reads, main thread uploads; GPU buffers are recycled, never freed)
        static readonly List<int[]> freeVB = new List<int[]>(), freeIBs = new List<int[]>();   // {id, capacity}
        static long residentVerts; static int loadsRunning; static float nextEvict;
        const long BUDGET_VERTS = 6000000;                                                   // GPU budget for resident models
        static float HalfToFloat(ushort h)                                                  // thread-safe (Mathf.HalfToFloat is main-thread Unity)
        {
            int sign = (h >> 15) & 1, e = (h >> 10) & 31, f = h & 1023;
            float v = e == 0 ? f * (1f / 16777216f) : e == 31 ? float.MaxValue : (float)((1.0 + f / 1024.0) * Math.Pow(2, e - 15));
            return sign != 0 ? -v : v;
        }
        static void StartLoad(Model m)
        {
            if (m.loaded || m.loading || loadsRunning >= 2) return;
            m.loading = true; m.readDone = false; loadsRunning++;
            Model mm = m;
            System.Threading.ThreadPool.QueueUserWorkItem(_ =>
            {
                try { ReadData(mm); } catch (Exception e) { Debug.LogWarning("[KerbalCosmos.KCGalaxies] load " + mm.file + ": " + e.Message); mm.pendVerts = null; }
                mm.readDone = true;
            });
            pending.Add(m);
        }
        static readonly List<Model> pending = new List<Model>();
        static void FinishLoads()
        {
            for (int k = pending.Count - 1; k >= 0; k--)
            {
                Model m = pending[k]; if (!m.readDone) continue;
                pending.RemoveAt(k); loadsRunning--; m.loading = false;
                if (m.pendVerts != null) FinishLoad(m);
            }
            if (Time.realtimeSinceStartup >= nextEvict) { nextEvict = Time.realtimeSinceStartup + 1f; Evict(); }
        }
        static void FinishLoad(Model m)
        {
            m.n = m.pendN; m.em = m.pendEm;
            m.vb = TakeBuf(freeVB, m.n * 4, true, out m.vbCap);
            if (m.vb < 0) { m.pendVerts = null; return; }
            KCR.KCR_UploadVB(m.vb, m.pendVerts, m.n * 4);
            if (!m.template)
            {
                m.ib = TakeBuf(freeIBs, m.n * 6, false, out m.ibCap);
                m.idx = new uint[m.n * 6]; m.keys = new float[m.n]; m.order = new int[m.n];
            }
            m.px = m.pendX; m.py = m.pendY; m.pz = m.pendZ; m.pendVerts = null; m.pendX = m.pendY = m.pendZ = null;
            m.lod = -1; m.lastCm = new Vector3d(double.NaN, 0, 0); m.loaded = true; m.lastUsed = Time.realtimeSinceStartup;
            residentVerts += m.n * 4;
        }
        static int TakeBuf(List<int[]> free, int need, bool vb, out int cap)
        {
            int best = -1;
            for (int i = 0; i < free.Count; i++) if (free[i][1] >= need && (best < 0 || free[i][1] < free[best][1])) best = i;
            if (best >= 0) { int[] e = free[best]; free.RemoveAt(best); cap = e[1]; return e[0]; }
            cap = need;
            int id = vb ? KCR.KCR_CreateVB(16, need) : KCR.KCR_CreateIB(need);
            if (id < 0) Debug.LogWarning("[KerbalCosmos.KCGalaxies] buffer: " + KCR.LastError());
            return id;
        }
        static void Unload(Model m)
        {
            if (!m.loaded || m.dso == KCCatalog.MilkyWay) return;
            if (m.vb >= 0) freeVB.Add(new[] { m.vb, m.vbCap });
            if (!m.template && m.ib >= 0) freeIBs.Add(new[] { m.ib, m.ibCap });
            m.vb = -1; if (!m.template) m.ib = -1;
            m.px = m.py = m.pz = null; m.idx = null; m.keys = null; m.order = null; m.loaded = false;
            residentVerts -= m.n * 4;
        }
        static void Evict()
        {
            if (residentVerts <= BUDGET_VERTS) return;
            var cand = new List<Model>();
            foreach (Model m in models) if (m.loaded && m.tpl == null && m.dso != KCCatalog.MilkyWay) cand.Add(m);
            foreach (Model m in templates) if (m.loaded) cand.Add(m);
            cand.Sort((a, b) => a.lastUsed.CompareTo(b.lastUsed));
            float now = Time.realtimeSinceStartup;
            foreach (Model m in cand)
            {
                if (residentVerts <= BUDGET_VERTS) break;
                if (now - m.lastUsed < 3f) break;
                Unload(m);
            }
        }
        /// <summary>True when the model's data is on the GPU; otherwise starts loading it.</summary>
        static bool Ready(Model m)
        {
            float now = Time.realtimeSinceStartup;
            if (m.tpl != null)
            {
                Model t = m.tpl; t.lastUsed = now; m.lastSeen = now;
                if (!t.loaded) { StartLoad(t); return false; }
                if (m.n != t.n || m.idx == null || m.idx.Length < t.n * 6)
                {   // the template was built after this instance was made: index buffer and sort arrays to its size
                    if (m.ib >= 0) freeIBs.Add(new[] { m.ib, m.ibCap });
                    m.n = t.n; m.em = t.em; m.ab = t.ab;
                    m.ib = TakeBuf(freeIBs, Math.Max(6, t.n * 6), false, out m.ibCap);
                    m.idx = new uint[t.n * 6]; m.keys = new float[t.n]; m.order = new int[t.n]; m.lod = -1;
                }
                if (m.vb != t.vb || m.px != t.px) { m.vb = t.vb; m.px = t.px; m.py = t.py; m.pz = t.pz; m.lod = -1; m.lastCm = new Vector3d(double.NaN, 0, 0); }
                return m.ib >= 0;
            }
            m.lastUsed = now;
            if (!m.loaded) { StartLoad(m); return false; }
            return true;
        }

        static readonly HashSet<string> loadedStems = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        static readonly List<Model> templates = new List<Model>();
        static void LoadPresets(string path)
        {
            try
            {
                if (!File.Exists(path)) return;
                ConfigNode root = ConfigNode.Load(path);
                foreach (ConfigNode n in root.GetNodes("KC_DSO_MODEL"))
                {
                    string m = n.GetValue("model"); if (string.IsNullOrEmpty(m)) continue;
                    string o = n.GetValue("UseForObject"), t = n.GetValue("UseForType");
                    if (!string.IsNullOrEmpty(o) && !presetObject.ContainsKey(m)) presetObject[m] = o;
                    if (n.GetValue("kind") == "GalaxyModel" && !string.IsNullOrEmpty(t) && !presetType.ContainsKey(m)) presetType[m] = t;
                    if (n.GetValue("kind") == "GalaxyModel" && n.GetValue("Method") == "SpiralGalaxy" && !presetBulge.ContainsKey(m))
                    {
                        float[] r = Floats(n.GetValue("Radius")), c = Floats(n.GetValue("bParticleColor")), s = Floats(n.GetValue("BulgeRadius"));
                        if (r != null && r.Length >= 3 && c != null && c.Length >= 3 && c[0] + c[1] + c[2] > 0)
                        {
                            float sx = s != null && s.Length >= 3 ? s[0] : 1f, sz = s != null && s.Length >= 3 ? s[2] : 1f;
                            presetBulge[m] = new Vector4(r[0], r[1] * sx, r[2] * sz, 0); presetBulgeCol[m] = new Vector3(c[0], c[1], c[2]);
                        }
                    }
                }
            }
            catch (Exception e) { Debug.LogWarning("[KerbalCosmos.KCGalaxies] presets: " + e.Message); }
        }
        static float[] Floats(string s)
        {
            if (string.IsNullOrEmpty(s)) return null;
            var parts = s.Split(new[] { ' ', ',', '\t', '(', ')' }, StringSplitOptions.RemoveEmptyEntries); var r = new float[parts.Length];
            for (int k = 0; k < parts.Length; k++) if (!float.TryParse(parts[k], NumberStyles.Float, CultureInfo.InvariantCulture, out r[k])) return null;
            return r;
        }
        // catalog galaxies without their own model take one of the models made for their type (stable choice per galaxy)
        static string PoolType(string t)
        {
            t = (t ?? "").Trim(); if (t.Length == 0) return null;
            if (typePool.ContainsKey(t)) return t;
            if (t.StartsWith("SBab") && typePool.ContainsKey("SBb")) return "SBb";
            if (t.StartsWith("Sab") && typePool.ContainsKey("Sb")) return "Sb";
            if ((t.StartsWith("Sd") || t.StartsWith("Sm")) && typePool.ContainsKey("Sc")) return "Sc";
            if ((t.StartsWith("SBd") || t.StartsWith("SBm")) && typePool.ContainsKey("SBc")) return "SBc";
            if (t.StartsWith("I") && typePool.ContainsKey("Irr")) return "Irr";
            return null;
        }
        static void BuildPools()
        {
            var ds = new List<int>(); var ts = new List<Model>(); int per = 0;
            for (int i = 0; i < KCCatalog.DsoCount; i++)
            {
                if (KCCatalog.DKind[i] > 1 || byDso.ContainsKey(i) || i == KCCatalog.MilkyWay) continue;
                string pt = PoolType(KCCatalog.DTypeIdx[i] >= 0 ? KCCatalog.DStrings[KCCatalog.DTypeIdx[i]] : null);
                if (pt == null) continue;
                List<Model> pl = typePool[pt];
                uint h = 2166136261u; foreach (char ch in KCCatalog.DsoName(i)) { h ^= ch; h *= 16777619u; }
                ds.Add(i); ts.Add(pl[(int)(h % (uint)pl.Count)]); per++;
            }
            pooledDso = ds.ToArray(); pooledTpl = ts.ToArray();
            var sb = new System.Text.StringBuilder(); foreach (var kv in typePool) sb.Append(kv.Key).Append(' ').Append(kv.Value.Count).Append("  ");
            Debug.Log("[KerbalCosmos.KCGalaxies] type models: " + sb + "-> " + per + " catalog galaxies use them up close");
        }
        /// <summary>Instances of type models for catalog galaxies that are large on screen (created and dropped as needed).</summary>
        static int[] slotGen;
        static void UpdatePooled(Vector3d cam, double spriteScale, float H)
        {
            if (pooledDso == null || Time.realtimeSinceStartup < nextPoolScan) return;
            nextPoolScan = Time.realtimeSinceStartup + 0.25f;
            double minPix = 7.0 * Math.Max(1.0, H / 1080.0);
            for (int q = 0; q < pooledDso.Length; q++)
            {
                int i = pooledDso[q];
                double dx = KCCatalog.DX[i] - cam.x, dy = KCCatalog.DY[i] - cam.y, dz = KCCatalog.DZ[i] - cam.z;
                double d = Math.Sqrt(dx * dx + dy * dy + dz * dz), R = KCCatalog.DRadius[i];
                if (Math.Atan(R / Math.Max(d, 1e-9)) * spriteScale < minPix) continue;
                Model inst;
                if (byDso.TryGetValue(i, out inst)) { inst.lastSeen = Time.realtimeSinceStartup; continue; }
                int live = 0; Model oldest = null;
                foreach (Model m in models) if (m.tpl != null) { live++; if (oldest == null || m.lastSeen < oldest.lastSeen) oldest = m; }
                if (live >= MAX_INSTANCES) { if (oldest == null || Time.realtimeSinceStartup - oldest.lastSeen < 2f) continue; DropInstance(oldest); }
                MakeInstance(i, pooledTpl[q]);
            }
            // procedural galaxy slots (KCGalaxyPoints): a type model as soon as one is large on screen
            if (KCCatalog.ProcSlotBase >= 0)
            {
                if (slotGen == null) slotGen = new int[KCCatalog.PROC_SLOTS];
                for (int k = 0; k < KCCatalog.PROC_SLOTS; k++)
                {
                    int i = KCCatalog.ProcSlotBase + k; Model inst;
                    bool have = byDso.TryGetValue(i, out inst);
                    if (have && (slotGen[k] != KCCatalog.SlotGen[k] || KCCatalog.DKind[i] != 0)) { DropInstance(inst); have = false; }
                    slotGen[k] = KCCatalog.SlotGen[k];
                    if (KCCatalog.DKind[i] != 0) continue;
                    double dx = KCCatalog.DX[i] - cam.x, dy = KCCatalog.DY[i] - cam.y, dz = KCCatalog.DZ[i] - cam.z;
                    double d = Math.Sqrt(dx * dx + dy * dy + dz * dz);
                    if (Math.Atan(KCCatalog.DRadius[i] / Math.Max(d, 1e-9)) * spriteScale < minPix) continue;
                    if (have) { inst.lastSeen = Time.realtimeSinceStartup; continue; }
                    string pt = PoolType(KCCatalog.DStrings[KCCatalog.DTypeIdx[i]]); if (pt == null) continue;     // ellipticals: KCBulges
                    List<Model> pl = typePool[pt];
                    uint h = 2166136261u; foreach (char ch in KCCatalog.DsoName(i)) { h ^= ch; h *= 16777619u; }
                    int live = 0; Model oldest = null;
                    foreach (Model m in models) if (m.tpl != null) { live++; if (oldest == null || m.lastSeen < oldest.lastSeen) oldest = m; }
                    if (live >= MAX_INSTANCES) { if (oldest == null || Time.realtimeSinceStartup - oldest.lastSeen < 2f) continue; DropInstance(oldest); }
                    MakeInstance(i, pl[(int)(h % (uint)pl.Count)]);
                }
            }
            for (int k = models.Count - 1; k >= 0; k--)
                if (models[k].tpl != null && Time.realtimeSinceStartup - models[k].lastSeen > 5f) DropInstance(models[k]);
        }
        static void MakeInstance(int dso, Model t)
        {
            var m = new Model { file = t.file, dso = dso, neb = false, em = t.em, ab = t.ab, n = t.n, px = t.px, py = t.py, pz = t.pz, vb = t.vb, tpl = t, loaded = true };
            m.ib = TakeBuf(freeIBs, t.n * 6, false, out m.ibCap); if (m.ib < 0) return;
            m.idx = new uint[m.n * 6]; m.keys = new float[m.n]; m.order = new int[m.n];
            m.R = KCCatalog.DRadius[dso]; Place(m);
            m.lastSeen = Time.realtimeSinceStartup;
            models.Add(m); byDso[dso] = m;
        }
        static void DropInstance(Model m)
        {
            models.Remove(m); byDso.Remove(m.dso);
            if (m.ib >= 0) freeIBs.Add(new[] { m.ib, m.ibCap });
        }
        /// <summary>A catalog galaxy drawn with one of the type models (largest of the pool), for the automated test.</summary>
        public static int SampleTypeModelGalaxy()
        {
            if (pooledDso == null || pooledDso.Length == 0) return -1;
            int best = -1; double br = 0;
            foreach (int i in pooledDso) if (KCCatalog.DRadius[i] > br && KCCatalog.DRadius[i] < 40000) { br = KCCatalog.DRadius[i]; best = i; }
            return best;
        }
        public static bool HasTypeModel(int i)
        {
            if (!ok || pooledDso == null) return false;
            return Array.BinarySearch(pooledDso, i) >= 0;
        }

        // ---- per frame (called from KCStars.Record between BeginFrame and the star draws)
        public static void Record(Matrix4x4 MR, Matrix4x4 P, Vector3d cam, float spriteScale, float H, float exposure, float E)
        {
            if (!ok) return;
            FinishLoads();
            UpdatePooled(cam, spriteScale, H);
            // the galaxy the camera is in, as a picture of the whole sky (two cubes: one is shown while the other is renewed, a face
            // a frame). It is renewed after moving CubeThreshold * R; while moving faster than that per second, or zoomed in below
            // CubeMinFOV, and until the first picture is there, the model is drawn straight to the screen. The picture is the view at
            // year 0: as the galaxy turns, the camera turned back with it (cam0) stays where it was, and so does the picture
            Model host = Host(cam); KCTime.Motion turn = new KCTime.Motion(); Vector3d cam0 = cam; bool boxed = false;      // cam0: from its centre
            if (host != null)
            {
                turn = host.dso == KCCatalog.MilkyWay ? KCTime.HomeNow : KCTime.At(KCTime.GalOf(host.dso), KCTime.Years); cam0 = turn.Back(cam - host.C); double thr = CubeThreshold * host.R; float now = Time.realtimeSinceStartup;
                if (Time.frameCount != speedFrame)
                {
                    speedFrame = Time.frameCount;
                    if (prevHost == host && (cam0 - prevCam).magnitude / Math.Max(1e-3, Time.unscaledDeltaTime) > thr) fastUntil = now + 0.5f;
                    prevCam = cam0; prevHost = host;
                }
                float fovDeg = 2f * Mathf.Atan(1f / Mathf.Max(1e-6f, P.m11)) * Mathf.Rad2Deg;
                if (now >= fastUntil && fovDeg >= CubeMinFOV)
                {
                    SkyBox a = skies[shown], b = skies[1 - shown]; double moved = a.m == host ? (cam0 - a.cam).magnitude : double.MaxValue;
                    if (nextFace > 5 && moved > thr && (a.m != host || now - cubeTime > 0.25f)) { b.m = host; b.cam = cam0; nextFace = 0; }
                    if (nextFace <= 5 && b.m != host) nextFace = 6;                                    // another galaxy meanwhile
                    if (nextFace <= 5)
                    {
                        int f = nextFace++; Vector3d x1 = host.X, y1 = host.Y, z1 = host.Z; host.X = turn.g.ex; host.Y = turn.g.ey; host.Z = turn.g.ez;
                        Vector3d eye = host.C + b.cam; SortModel(host, eye, 1.0, false); KCR.KCR_ClearTarget(1000 + b.cube * 6 + f, 0, 0, 0, 0);
                        FillModelCB(host, FaceView(f), FaceProj(), eye, 1.0, EmBright(host, spriteScale, exposure), host.ab * DustGain);
                        KCR.KCR_DrawIndexed(pGal, host.vb, host.ib, 0, host.nIdx, KCR.BLEND_PREMUL, cb, cb.Length * 4, texGal, -1, -1, -1, 1000 + b.cube * 6 + f);
                        host.X = x1; host.Y = y1; host.Z = z1;
                        if (nextFace > 5) { shown = 1 - shown; a = b; cubeTime = now; moved = (cam0 - a.cam).magnitude; }
                    }
                    boxed = a.m == host && moved < 12 * thr;                                           // after a jump: straight to the screen
                }
                if (boxed)
                {
                    Matrix4x4 inv = (MR * KCStars.TurnMatrix(turn)).transpose; inv.m30 = inv.m31 = inv.m32 = 0; inv.m03 = inv.m13 = inv.m23 = 0; inv.m33 = 1;
                    for (int r = 0; r < 4; r++) for (int k = 0; k < 4; k++) sky[r * 4 + k] = inv[r, k];
                    sky[16] = 1f / P.m00; sky[17] = 1f / P.m11; sky[18] = E; sky[19] = 0;
                }
            }

            // every other model (and this one when there is no picture of it), drawn directly, far to near
            drawList.Clear();
            foreach (Model m in models)
            {
                if (m == host && boxed) continue;
                Vector3d rel = m.C - cam; double d = rel.magnitude;
                Vector3 vdir = MR.MultiplyVector(new Vector3((float)(rel.x / d), (float)(rel.y / d), (float)(rel.z / d)));
                double angR = Math.Atan(m.R / Math.Max(d, 1e-9));
                if (d > 1.2 * m.R && vdir.z > Math.Sin(angR) + 0.02f) continue;         // fully behind the camera
                double pix = angR * spriteScale;
                if (pix < 6.0 * Math.Max(1.0, H / 1080.0)) continue;
                if (!Ready(m)) continue;                                                    // data still loading (begins ~2 px before fade-in)
                float fadeIn = KCGalaxyPoints.Hand(pix);
                if (fadeIn <= 0) continue;
                drawList.Add(new KeyValuePair<double, Model>(d, m));
                m.lastPix = pix; m.lastFade = fadeIn;
            }
            drawList.Sort((a, b) => b.Key.CompareTo(a.Key));
            // the picture of the galaxy the camera is in goes over the galaxies behind it, and under the nebulae inside it
            for (int turnOf = boxed ? 0 : 1; turnOf < 2; turnOf++)
            {
            if (boxed && turnOf == 1) KCR.KCR_Draw(pSky, -1, 0, 3, KCR.TOPO_TRIS, KCR.BLEND_PREMUL, sky, sky.Length * 4, skies[shown].cube, -1, -1, -1, KCR.TARGET_HDR);
            foreach (var kv in drawList)
            {
                Model m = kv.Value; double pix = m.lastPix; if (boxed && (turnOf == 0) == m.neb) continue;
                double lod = Thin(m, cam, pix, H);
                SortModel(m, cam, lod, false);
                float emB = EmBright(m, spriteScale, exposure) * Level(m, m.R / Math.Max(1e-9, kv.Key) * spriteScale);
                FillModelCB(m, MR, P, cam, lod, emB * (m.neb ? E * KCStars.Nebula : E), m.ab * DustGain * m.lastFade * (m.neb ? 1f : KCGalaxyPoints.Dust(pix)));
                if (!m.neb && pOcc >= 0) KCR.KCR_DrawIndexed(pOcc, m.vb, m.ib, 0, m.nIdx, KCR.BLEND_PREMUL, cb, cb.Length * 4, texGal, -1, -1, -1, KCR.TARGET_HDR);   // hide what is behind it
                KCR.KCR_DrawIndexed(m.neb ? pNeb : pGal, m.vb, m.ib, 0, m.nIdx, KCR.BLEND_PREMUL, cb, cb.Length * 4, m.neb ? texNeb : texGal, -1, -1, -1, KCR.TARGET_HDR);
            }
            }
        }
        sealed class SkyBox { public int cube = -1; public Model m; public Vector3d cam; }
        static readonly SkyBox[] skies = { new SkyBox(), new SkyBox() }; static int shown, nextFace = 6; static float cubeTime = -10f; static Model prevHost;
        /// <summary>The galaxy model the camera is in (loaded), or null.</summary>
        static Model Host(Vector3d cam)
        {
            Model best = null; double bd = 1.5; foreach (Model m in models) { if (m.neb || !(m.R > 0)) continue; double f = (cam - m.C).magnitude / m.R; if (f < bd) { bd = f; best = m; } }
            return best != null && Ready(best) ? best : null;
        }
        static Vector3d prevCam = new Vector3d(double.NaN, 0, 0); static int speedFrame = -1; static float fastUntil = -10f;
        static readonly List<KeyValuePair<double, Model>> drawList = new List<KeyValuePair<double, Model>>();
        // a small picture of a galaxy needs fewer particles: all of them from a quarter of the screen's height on, below that every n-th (n grows as
        // the width shrinks, in steps of a quarter octave, so that they do not flicker), each a little larger (FillModelCB)
        static double Thin(Model m, Vector3d cam, double pix, float H)
        {
            double full = 0.25 * H; if (pix >= full || d_inside(m, cam)) return 1.0; return Math.Pow(2, 0.25 * Math.Floor(2 * Math.Log(full / Math.Max(pix, 1e-6), 2)));
        }
        static bool d_inside(Model m, Vector3d cam) { return (cam - m.C).magnitude < m.R; }

        // emission scale: total light = the point's (flux x 2 pi sigma^2), whatever the distance (surface brightness conserved).
        // flux = coef L / d^2 and the model spans R spriteScale / d pixels, so d cancels. Sprite quads are (2 size)^2 with an
        // atlas mean of about 0.3.
        // here: the model's own brightness (from its file) x one number for galaxies and one for nebulae (constant surface brightness at any distance)
        public static float GalaxyBright = 0.0566f, NebulaBright = 0.0453f;
        const float DUST_LOSS = 0.7f, GLOW_GAIN = 1.75f;       // light that gets past the galaxy's own dust; the shader's gain
        static float[] tileMean;
        /// <summary>Brightness of a galaxy's model at an apparent radius of r pixels over its own: it fades in with the light of the point it replaces.</summary>
        static float Level(Model m, double r)
        {
            if (m.neb) return KCGalaxyPoints.Hand(r);
            return KCGalaxyPoints.Hand(r) * KCGalaxyPoints.Match(m.dso, r, GalaxyBright * GalaxyGain * GLOW_GAIN * DUST_LOSS * m.em * (m.tpl ?? m).light);
        }
        static float EmBright(Model m, float spriteScale, float exposure)
        {
            return (m.neb ? NebulaBright * NebulaGain : GalaxyBright * GalaxyGain) * exposure * m.em;
        }

        // model -> view: Vview = V * (C + R (x X + y Y + z Z) - cam)
        static void FillModelCB(Model m, Matrix4x4 V, Matrix4x4 P, Vector3d cam, double lod, float emB, float absB)
        {
            Vector3d t = m.C - cam;
            Matrix4x4 M = Matrix4x4.identity;
            M.m00 = (float)(m.X.x * m.R); M.m01 = (float)(m.Y.x * m.R); M.m02 = (float)(m.Z.x * m.R);
            M.m10 = (float)(m.X.y * m.R); M.m11 = (float)(m.Y.y * m.R); M.m12 = (float)(m.Z.y * m.R);
            M.m20 = (float)(m.X.z * m.R); M.m21 = (float)(m.Y.z * m.R); M.m22 = (float)(m.Z.z * m.R);
            Matrix4x4 MV = V * M;
            Vector3 tv = V.MultiplyVector(new Vector3((float)t.x, (float)t.y, (float)t.z));
            MV.m03 = tv.x; MV.m13 = tv.y; MV.m23 = tv.z;
            for (int r = 0; r < 4; r++) for (int k = 0; k < 4; k++) { cb[r * 4 + k] = MV[r, k]; cb[16 + r * 4 + k] = P[r, k]; }
            cb[32] = m.neb ? emB : emB; cb[33] = absB; cb[34] = (float)(Math.Sqrt(lod) * m.R); cb[35] = 3.0e13f;                 // nothing closer than ~1 km
            cb[36] = 1; cb[37] = 1; cb[38] = 1; cb[39] = 1;                               // reddening (none for nearby galaxies)
            cb[40] = 0; cb[41] = 0; cb[42] = 0; cb[43] = 0;
        }

        // index list: LOD stride through the particles, then far-to-near by distance from the camera
        static void SortModel(Model m, Vector3d cam, double lod, bool force)
        {
            Vector3d rel = cam - m.C;
            Vector3d cm = new Vector3d(Vector3d.Dot(rel, m.X), Vector3d.Dot(rel, m.Y), Vector3d.Dot(rel, m.Z)) / m.R;
            if (!force && lod == m.lod && !double.IsNaN(m.lastCm.x) && (cm - m.lastCm).magnitude < 3e-3 * Math.Max(cm.magnitude, 0.05)) return;
            m.lod = lod; m.lastCm = cm;
            if (cm.magnitude > 100) cm = cm * (100 / cm.magnitude);
            float cx = (float)cm.x, cy = (float)cm.y, cz = (float)cm.z;
            int k = 0;
            for (double s = 0; s < m.n - 0.5; s += lod)
            {
                int p = (int)s; float dx = m.px[p] - cx, dy = m.py[p] - cy, dz = m.pz[p] - cz;
                m.keys[k] = -(dx * dx + dy * dy + dz * dz); m.order[k] = p; k++;
            }
            Array.Sort(m.keys, m.order, 0, k);                                           // ascending -key = far first
            for (int q = 0; q < k; q++)
            {
                uint b = (uint)(m.order[q] * 4); int o = q * 6;
                m.idx[o] = b; m.idx[o + 1] = b + 1; m.idx[o + 2] = b + 2; m.idx[o + 3] = b + 2; m.idx[o + 4] = b + 1; m.idx[o + 5] = b + 3;
            }
            m.nIdx = k * 6;
            KCR.KCR_UploadIB(m.ib, m.idx, m.nIdx);
        }

        // D3D cube addressing per face (major axis ma, s axis sc, t axis tc); proper view rows (-sc, -tc, -ma), x mirrored in FaceProj
        static readonly Vector3[] MA = { new Vector3(1, 0, 0), new Vector3(-1, 0, 0), new Vector3(0, 1, 0), new Vector3(0, -1, 0), new Vector3(0, 0, 1), new Vector3(0, 0, -1) };
        static readonly Vector3[] SC = { new Vector3(0, 0, -1), new Vector3(0, 0, 1), new Vector3(1, 0, 0), new Vector3(1, 0, 0), new Vector3(1, 0, 0), new Vector3(-1, 0, 0) };
        static readonly Vector3[] TC = { new Vector3(0, -1, 0), new Vector3(0, -1, 0), new Vector3(0, 0, 1), new Vector3(0, 0, -1), new Vector3(0, -1, 0), new Vector3(0, -1, 0) };
        static Matrix4x4 FaceView(int f)
        {
            Matrix4x4 v = Matrix4x4.identity;
            Vector3 a = -SC[f], b = -TC[f], c = -MA[f];
            v.m00 = a.x; v.m01 = a.y; v.m02 = a.z; v.m10 = b.x; v.m11 = b.y; v.m12 = b.z; v.m20 = c.x; v.m21 = c.y; v.m22 = c.z;
            return v;
        }
        static Matrix4x4 FaceProj()
        {
            Matrix4x4 p = Matrix4x4.zero; float n = 1e-3f, fa = 1e9f;
            p.m00 = -1; p.m11 = 1; p.m22 = -(fa + n) / (fa - n); p.m23 = -2 * fa * n / (fa - n); p.m32 = -1;
            return p;
        }
    }
}
