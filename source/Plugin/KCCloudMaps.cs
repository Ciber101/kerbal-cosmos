// KerbalCosmos: the weather maps of the bound system's planets as textures for the cloud mod.
// Every planet of a system gets a small set of maps (KCCloudGen) at once, so its clouds are there long before you are;
// the fine set follows when you come within a thousand radii and takes the place of the small one in everything that shows
// it, all maps in the same frame (same weather, only sharper: nothing blinks). Made on worker threads, packed into compressed textures there too, and
// handed to KSP a few megabytes a frame. They live in KSP's texture database under fixed names, one set per proxy body
// (KerbalCosmos/Runtime/<body>/...), where every version of the cloud mod finds them.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

namespace KerbalCosmos
{
    /// <summary>Block compression on worker threads (Unity's own needs the main thread): BC4 (one channel) and BC3 (colour + alpha).</summary>
    public static class KCBlocks
    {
        static void Alpha(byte[] v, byte[] o, int at)                                           // 16 values -> 8 bytes
        {
            int mn = 255, mx = 0; for (int i = 0; i < 16; i++) { if (v[i] < mn) mn = v[i]; if (v[i] > mx) mx = v[i]; }
            o[at] = (byte)mx; o[at + 1] = (byte)mn;
            ulong bits = 0;
            if (mx > mn)
            {
                float k = 7f / (mx - mn);
                for (int i = 15; i >= 0; i--) { int r = (int)((v[i] - mn) * k + 0.5f); int idx = r >= 7 ? 0 : r <= 0 ? 1 : 8 - r; bits = (bits << 3) | (uint)idx; }
            }
            for (int i = 0; i < 6; i++) { o[at + 2 + i] = (byte)bits; bits >>= 8; }
        }
        static ushort C565(int r, int g, int b) { return (ushort)(((r * 31 + 127) / 255) << 11 | ((g * 63 + 127) / 255) << 5 | ((b * 31 + 127) / 255)); }
        static void Colour(byte[] rgb, byte[] o, int at)                                        // 16 rgb -> 8 bytes, along the brightness axis
        {
            int lo = 0, hi = 0, ln = int.MaxValue, hn = -1;
            for (int i = 0; i < 16; i++) { int l = rgb[i * 3] * 2 + rgb[i * 3 + 1] * 5 + rgb[i * 3 + 2]; if (l < ln) { ln = l; lo = i; } if (l > hn) { hn = l; hi = i; } }
            ushort a = C565(rgb[hi * 3], rgb[hi * 3 + 1], rgb[hi * 3 + 2]), b = C565(rgb[lo * 3], rgb[lo * 3 + 1], rgb[lo * 3 + 2]);
            uint bits = 0;
            if (hn > ln && a != b)
            {
                float k = 3f / (hn - ln);
                for (int i = 15; i >= 0; i--) { int l = rgb[i * 3] * 2 + rgb[i * 3 + 1] * 5 + rgb[i * 3 + 2]; int t = (int)((hn - l) * k + 0.5f); bits = (bits << 2) | (uint)(t <= 0 ? 0 : t >= 3 ? 1 : t + 1); }
                if (a < b) { ushort s = a; a = b; b = s; uint nb = 0; for (int i = 0; i < 16; i++) { uint q = (bits >> (2 * i)) & 3; q = q == 0 ? 1u : q == 1 ? 0u : q == 2 ? 3u : 2u; nb |= q << (2 * i); } bits = nb; }   // BC1 data keeps its four colour mode
            }
            o[at] = (byte)a; o[at + 1] = (byte)(a >> 8); o[at + 2] = (byte)b; o[at + 3] = (byte)(b >> 8);
            o[at + 4] = (byte)bits; o[at + 5] = (byte)(bits >> 8); o[at + 6] = (byte)(bits >> 16); o[at + 7] = (byte)(bits >> 24);
        }
        static int MipCount(int w, int h, bool mips) { if (!mips) return 1; int n = 1; while (w > 4 || h > 4) { w = Math.Max(1, w / 2); h = Math.Max(1, h / 2); n++; } while (w > 1 || h > 1) { w = Math.Max(1, w / 2); h = Math.Max(1, h / 2); n++; } return n; }
        static byte[] Half(byte[] s, int w, int h, int ch)
        {
            int W = Math.Max(1, w / 2), H = Math.Max(1, h / 2); var o = new byte[W * H * ch];
            for (int y = 0; y < H; y++) { int y0 = Math.Min(h - 1, y * 2), y1 = Math.Min(h - 1, y * 2 + 1); for (int x = 0; x < W; x++) { int x0 = Math.Min(w - 1, x * 2), x1 = Math.Min(w - 1, x * 2 + 1); for (int c = 0; c < ch; c++) o[(y * W + x) * ch + c] = (byte)((s[(y0 * w + x0) * ch + c] + s[(y0 * w + x1) * ch + c] + s[(y1 * w + x0) * ch + c] + s[(y1 * w + x1) * ch + c] + 2) >> 2); } }
            return o;
        }
        static int Size(int w, int h, int n, int bb) { int t = 0; for (int i = 0; i < n; i++) { t += Math.Max(1, (w + 3) / 4) * Math.Max(1, (h + 3) / 4) * bb; w = Math.Max(1, w / 2); h = Math.Max(1, h / 2); } return t; }

        /// <summary>One channel, row 0 = the texture's first row.</summary>
        public static byte[] BC4(byte[] src, int w, int h, bool mips, int threads)
        {
            int n = MipCount(w, h, mips); var o = new byte[Size(w, h, n, 8)]; int at = 0;
            for (int l = 0; l < n; l++)
            {
                int bw = Math.Max(1, (w + 3) / 4), bh = Math.Max(1, (h + 3) / 4), a0 = at, W = w, H = h; byte[] s = src;
                Rows(bh, threads, by =>
                {
                    var v = new byte[16];
                    for (int bx = 0; bx < bw; bx++)
                    {
                        for (int k = 0; k < 16; k++) v[k] = s[Math.Min(H - 1, by * 4 + (k >> 2)) * W + Math.Min(W - 1, bx * 4 + (k & 3))];
                        Alpha(v, o, a0 + (by * bw + bx) * 8);
                    }
                });
                at += bw * bh * 8; if (l < n - 1) { src = Half(src, w, h, 1); w = Math.Max(1, w / 2); h = Math.Max(1, h / 2); }
            }
            return o;
        }
        /// <summary>RGB + alpha (4 bytes a texel).</summary>
        public static byte[] BC3(byte[] rgba, int w, int h, bool mips, int threads) { return Two(rgba, w, h, mips, threads, true); }
        /// <summary>RGB only (alpha ignored).</summary>
        public static byte[] BC1(byte[] rgba, int w, int h, bool mips, int threads) { return Two(rgba, w, h, mips, threads, false); }
        /// <summary>RGB + alpha with mips from a function (x, y, texel): the full size picture is never held uncompressed.</summary>
        public static byte[] BC3(Action<int, int, byte[]> texel, int w, int h, int threads)
        {
            int n = MipCount(w, h, true), bw = (w + 3) / 4, bh = (h + 3) / 4, W2 = w / 2, H2 = h / 2; var o = new byte[Size(w, h, n, 16)]; var half = new byte[W2 * H2 * 4];
            Rows(bh, threads, by =>
            {
                var v = new byte[16]; var c = new byte[48]; var t = new byte[4]; var sum = new int[bw * 2 * 2 * 4];
                for (int bx = 0; bx < bw; bx++)
                {
                    for (int k = 0; k < 16; k++) { texel(bx * 4 + (k & 3), by * 4 + (k >> 2), t); c[k * 3] = t[0]; c[k * 3 + 1] = t[1]; c[k * 3 + 2] = t[2]; v[k] = t[3]; int q = ((k >> 3) * bw * 2 + bx * 2 + ((k & 3) >> 1)) * 4; sum[q] += t[0]; sum[q + 1] += t[1]; sum[q + 2] += t[2]; sum[q + 3] += t[3]; }
                    int b = (by * bw + bx) * 16; Alpha(v, o, b); Colour(c, o, b + 8);
                }
                for (int yy = 0; yy < 2; yy++) for (int i = 0; i < W2 * 4; i++) half[(by * 2 + yy) * W2 * 4 + i] = (byte)((sum[yy * bw * 2 * 4 + i] + 2) >> 2);
            });
            byte[] rest = Two(half, W2, H2, true, threads, true); Buffer.BlockCopy(rest, 0, o, bw * bh * 16, Math.Min(rest.Length, o.Length - bw * bh * 16)); return o;
        }
        static byte[] Two(byte[] src, int w, int h, bool mips, int threads, bool alpha)
        {
            int bb = alpha ? 16 : 8, n = MipCount(w, h, mips); var o = new byte[Size(w, h, n, bb)]; int at = 0;
            for (int l = 0; l < n; l++)
            {
                int bw = Math.Max(1, (w + 3) / 4), bh = Math.Max(1, (h + 3) / 4), a0 = at, W = w, H = h; byte[] s = src;
                Rows(bh, threads, by =>
                {
                    var v = new byte[16]; var c = new byte[48];
                    for (int bx = 0; bx < bw; bx++)
                    {
                        for (int k = 0; k < 16; k++) { int q = (Math.Min(H - 1, by * 4 + (k >> 2)) * W + Math.Min(W - 1, bx * 4 + (k & 3))) * 4; c[k * 3] = s[q]; c[k * 3 + 1] = s[q + 1]; c[k * 3 + 2] = s[q + 2]; v[k] = s[q + 3]; }
                        int b = a0 + (by * bw + bx) * bb; if (alpha) { Alpha(v, o, b); Colour(c, o, b + 8); } else Colour(c, o, b);
                    }
                });
                at += bw * bh * bb; if (l < n - 1) { src = Half(src, w, h, 4); w = Math.Max(1, w / 2); h = Math.Max(1, h / 2); }
            }
            return o;
        }
        static void Rows(int n, int threads, Action<int> f)
        {
            if (n < 16 || threads <= 1) { for (int i = 0; i < n; i++) f(i); return; }
            System.Threading.Tasks.Parallel.For(0, n, new System.Threading.Tasks.ParallelOptions { MaxDegreeOfParallelism = threads }, f);
        }
    }

    public static class KCCloudMaps
    {
        public const string ROOT = "KerbalCosmos/Runtime/"; const int QUICK = 2048, FINE = 2;                 // px of the small set; how many planets keep their fine maps
        class Tex { public string name; public int w, h; public TextureFormat fmt; public bool mips, linear; public byte[] data; }
        class Small { public byte[] d; public int w, h; }
        class Set
        {
            public CelestialBody cb; public KCPlanets.Body b; public KCCloudGen.Spec spec; public int gen, have, making, full, tries;       // px: on the graphics card, being made or handed over, wanted up close
            public readonly Queue<Tex> tex = new Queue<Tex>(); public readonly Dictionary<string, Small> small = new Dictionary<string, Small>(); public List<Tex> quick; public long bytes; public double dist = 1e9; public readonly List<Texture2D> old = new List<Texture2D>(), now = new List<Texture2D>();
        }
        static readonly Dictionary<CelestialBody, Set> sets = new Dictionary<CelestialBody, Set>();
        static readonly ConcurrentQueue<Set> done = new ConcurrentQueue<Set>();
        static readonly Dictionary<string, GameDatabase.TextureInfo> infos = new Dictionary<string, GameDatabase.TextureInfo>();
        static readonly Dictionary<Texture2D, Small> small = new Dictionary<Texture2D, Small>();
        static int gen; static int building; static float nextLook;

        // the pictures all planets' orbit layers share (KCCloudGen.Fray, Warp): made once, on a worker
        const string COMMON = ROOT + "common/"; static volatile byte[] detail, warp, veil; static bool asked;
        /// <summary>Name of the fine structure of clouds seen from orbit ("detail"; "veil": of a closed deck, without holes) or of the picture that frays their edges ("warp"); null: not there (yet).</summary>
        public static string Common(string what) { GameDatabase.TextureInfo ti; return infos.TryGetValue(COMMON + what, out ti) && ti.texture != null ? COMMON + what : null; }
        const int DN = 1024, WN = 512;
        static bool CommonReady()
        {
            if (!asked) { asked = true; ThreadPool.QueueUserWorkItem(_ => { try { byte[] px = KCCloudGen.Fray(DN, Threads), d = (byte[])px.Clone(); for (int i = 0; i < px.Length; i++) px[i] = (i & 3) == 3 ? (byte)255 : (byte)(255 - (255 - px[i]) * 45 / 100); veil = px; warp = KCCloudGen.Warp(WN); detail = d; } catch (Exception e) { Debug.LogWarning("[KerbalCosmos.Clouds] detail: " + e.Message); detail = new byte[0]; } }); }
            if (detail == null) return false; if (detail.Length == 0) return true;
            One("detail", DN, TextureFormat.RGBA32, true, detail); One("veil", DN, TextureFormat.RGBA32, true, veil); One("warp", WN, TextureFormat.RGBA32, false, warp); return true;
        }
        static void One(string what, int n, TextureFormat f, bool mips, byte[] data)
        {
            string url = COMMON + what; GameDatabase.TextureInfo ti; if (!infos.TryGetValue(url, out ti)) infos[url] = ti = new GameDatabase.TextureInfo(null, null, false, false, true) { name = url };
            if (!GameDatabase.Instance.databaseTexture.Contains(ti)) GameDatabase.Instance.databaseTexture.Add(ti); if (ti.texture != null) return;
            var tex = new Texture2D(n, n, f, mips, true) { name = "KC " + what, wrapMode = TextureWrapMode.Repeat, filterMode = mips ? FilterMode.Trilinear : FilterMode.Bilinear, anisoLevel = mips ? 6 : 1 }; if (mips) { var c = new Color32[n * n]; for (int i = 0; i < c.Length; i++) c[i] = new Color32(data[i * 4], data[i * 4 + 1], data[i * 4 + 2], data[i * 4 + 3]); tex.SetPixels32(c); } else tex.LoadRawTextureData(data); tex.Apply(mips, true); ti.texture = tex;      // (not compressed: its greys came out green and violet)
        }

        public static int Threads { get { return Math.Max(1, Environment.ProcessorCount - 3); } }
        public static string Name(CelestialBody cb, string map) { return ROOT + cb.bodyName + "/" + map; }
        public static bool Ready(CelestialBody cb) { Set s; return cb != null && sets.TryGetValue(cb, out s) && s.have > 0; }
        /// <summary>Width in pixels of the maps a body has now (0: none yet).</summary>
        public static int Size(CelestialBody cb) { Set s; return cb != null && sets.TryGetValue(cb, out s) ? s.have : 0; }

        /// <summary>A new system: these bodies have weather, all others have none.</summary>
        public static void Begin(List<KeyValuePair<CelestialBody, KeyValuePair<KCPlanets.Body, KCCloudGen.Spec>>> list)
        {
            gen++; sets.Clear(); nextLook = 0; int vram = SystemInfo.graphicsMemorySize;
            foreach (var kv in list) { double R = kv.Value.Key.R; sets[kv.Key] = new Set { cb = kv.Key, b = kv.Value.Key, spec = kv.Value.Value, gen = gen, full = R > 2.2e6 && vram >= 5500 ? 8192 : R > 7e5 && vram >= 3000 ? 4096 : QUICK }; }
        }
        /// <summary>The bodies without weather give their textures back (after their cloud layers were taken off).</summary>
        public static void FreeUnused()
        {
            foreach (var kv in infos)
            {
                if (kv.Key.StartsWith(COMMON)) continue; string b = kv.Key.Substring(ROOT.Length); b = b.Substring(0, b.IndexOf('/')); bool used = false; foreach (Set s in sets.Values) if (s.cb != null && s.cb.bodyName == b) used = true;
                if (!used) Drop(kv.Value);
            }
        }
        static void Drop(GameDatabase.TextureInfo ti) { if (ti == null || ti.texture == null) return; small.Remove(ti.texture); UnityEngine.Object.Destroy(ti.texture); ti.texture = null; }

        /// <summary>Every frame: makes the maps that are missing, nearest planet first, and gives finished ones to KSP a little at a time.</summary>
        public static void Tick()
        {
            Set s;
            while (done.TryDequeue(out s)) { Interlocked.Exchange(ref building, 0); if (s.gen != gen) continue; if (s.tex.Count == 0) { s.making = 0; s.tries++; } }
            foreach (Set u in sets.Values)
                if (u.making > 0 && u.tex.Count > 0 && building == 0)
                {
                    try { long left = 9 << 20; while (u.tex.Count > 0 && left > 0) left -= Upload(u); }
                    catch (Exception e) { Debug.LogWarning("[KerbalCosmos.Clouds] " + u.b.name + ": " + e.Message); u.tex.Clear(); u.making = 0; u.tries++; return; }
                    if (u.tex.Count == 0)
                    {
                        bool first = u.have == 0; if (u.old.Count > 0) { if (KCVisuals.SwapCloudMaps != null) KCVisuals.SwapCloudMaps(u.cb, u.old, u.now); foreach (Texture2D t in u.old) { small.Remove(t); UnityEngine.Object.Destroy(t, 1f); } u.old.Clear(); u.now.Clear(); }
                        u.have = u.making; u.making = 0; Debug.Log("[KerbalCosmos.Clouds] weather of " + u.b.name + " ready (" + u.have + " px, " + (u.bytes >> 20) + " MB)");
                        if (first) KCVisuals.CloudsReady(u.cb);
                    }
                    return;
                }
            if (building != 0 || Time.unscaledTime < nextLook || sets.Count > 0 && !CommonReady()) return;
            nextLook = Time.unscaledTime + 0.25f;
            Vector3d eye; bool look = Eye(out eye); Set best = null; double bd = double.MaxValue; int fine = 0; Set far = null; Vessel v = FlightGlobals.ActiveVessel;
            foreach (Set u in sets.Values)
            {
                if (u.cb == null || u.tries > 2) continue; double d = look ? (u.cb.position - eye).magnitude / Math.Max(1, u.cb.Radius) : 1e8;
                if (v != null && v.mainBody == u.cb) d = Math.Min(d, (v.GetWorldPos3D() - u.cb.position).magnitude / u.cb.Radius); if (d > 3 && KCScaledMaps.Picked(u.cb)) d = 3; u.dist = d;
                if (u.have > QUICK) { fine++; if (d > 1500 && (far == null || d > far.dist)) far = u; }
                double want = u.have == 0 ? d : u.have < u.full && d < 1000 ? 1e6 + d : double.MaxValue;              // a planet without any weather comes before a sharper one
                if (want < bd && !(u.have == 0 && !look)) { bd = want; best = u; }
            }
            // the fine maps of planets left behind go, their small ones come back (the cloud mod took its layers off long before)
            if (fine > FINE && far != null && far.quick != null) { foreach (Tex t in far.quick) far.tex.Enqueue(t); far.making = QUICK; far.have = 0; far.bytes = 0; foreach (Tex t in far.quick) { far.bytes += t.data.Length; GameDatabase.TextureInfo ti; if (infos.TryGetValue(Name(far.cb, t.name), out ti)) Drop(ti); } return; }
            if (best == null || bd == double.MaxValue) return;
            best.making = best.have == 0 ? QUICK : best.full; best.bytes = 0; building = 1; Set job = best; int W = best.making;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                try { Build(job, W); Debug.Log("[KerbalCosmos.Clouds] weather of " + job.b.name + " (" + job.spec.climate + ", " + W + " px): " + sw.ElapsedMilliseconds + " ms"); }
                catch (Exception e) { Debug.LogWarning("[KerbalCosmos.Clouds] weather of " + job.b.name + ": " + e); job.tex.Clear(); }
                done.Enqueue(job);
            });
        }
        /// <summary>Where you look from, KSP world position.</summary>
        public static bool Eye(out Vector3d eye)
        {
            eye = Vector3d.zero;
            if (KCCam.Active) return KCCam.TryGetWorldPos(out eye);
            if (HighLogic.LoadedSceneIsFlight && FlightCamera.fetch != null) { eye = KCCam.StockViewWorld(); return true; }
            if (PlanetariumCamera.fetch != null && PlanetariumCamera.Camera != null) { eye = ScaledSpace.ScaledToLocalSpace(PlanetariumCamera.Camera.transform.position); return true; }
            return false;
        }

        // ---------------------------------------------------------------- worker
        static void Build(Set s, int W)
        {
            int H = W / 2, T = Threads; KCCloudGen.Maps m = KCCloudGen.Build(s.spec, W, H, T); s.tex.Clear();
            bool thick = s.spec.climate == KCCloudGen.Climate.Thick, thin = s.spec.climate == KCCloudGen.Climate.Thin;
            int half = W / m.S, hh = half / 2, S = m.S; double texel = 2 * Math.PI * s.b.R / half / 1000.0; byte[] covS = Down(m.cov, W, H, S);
            Map(s, "cov", m.cov, W, H, T); Map(s, "type", m.type, half, hh, T); Map(s, "top", m.top, half, hh, T); Map(s, "toptype", m.topType, half, hh, T);
            // the layer seen from orbit: brightness from the depth of the cloud, opacity from how much there is
            Add(s, "main", W, H, KCBlocks.BC3((x, y, o) => Look(m.cov[y * W + x], m.type[y / S * half + x / S], thick ? 1 : thin ? 2 : 0, o), W, H, T), TextureFormat.DXT5, true, false);
            Add(s, "topmain", half, hh, KCBlocks.BC3((x, y, o) => Look(m.top[y * half + x], m.topType[y * half + x], 2, o), half, hh, T), TextureFormat.DXT5, true, false);
            Add(s, "bump", half, hh, KCBlocks.BC3(Normals(covS, m.type, half, hh, (float)Math.Min(4.0, 15.7 / texel), T), half, hh, true, T), TextureFormat.DXT5, true, true);
            if (!thick && !thin)
            {   // rain and snow under the deep clouds: small maps, soft edges
                int k = Math.Max(1, W / 2048), rw = W / k, rh = rw / 2; byte[] c = Down(m.cov, W, H, k), t = Down(m.type, half, hh, k / S); var r = new byte[rw * rh]; var rt = new byte[rw * rh]; var sn = new byte[rw * rh]; float line = s.spec.ice - 0.12f, dry = s.spec.sea ? 1f : 0.45f;
                for (int y = 0; y < rh; y++)
                {
                    float sinLat = (float)Math.Abs(Math.Cos(Math.PI * (y + 0.5) / rh)); bool snow = sinLat > line;
                    // nothing falls right on the snow line: the kinds of the weather layer lie on one scale (rain 0.25, thunder 0.5, fog 0.75, snow 1), and a texel between rain and snow would thunder
                    float gap = Mathf.Clamp01(Math.Abs(sinLat - line) * rh / Mathf.PI / Mathf.Max(0.05f, Mathf.Sqrt(1f - sinLat * sinLat)) - 1.5f);
                    for (int x = 0; x < rw; x++)
                    {
                        int i = y * rw + x; float cc = c[i] / 255f, ty = t[i] / 255f, tower = Mathf.Clamp01((ty - 0.42f) / 0.26f) * Mathf.Clamp01(cc * 1.4f), grey = Mathf.Clamp01((cc - 0.72f) / 0.18f) * Mathf.Clamp01((ty - 0.22f) / 0.14f) * 0.55f;       // showers from towers, steady rain from the deep grey of the fronts
                        r[i] = (byte)(255 * Mathf.Max(tower, grey) * gap * dry); sn[i] = snow ? r[i] : (byte)0; rt[i] = (byte)(snow ? 255 : ty > 0.62f ? 128 : 64);
                    }
                }
                Map(s, "rain", r, rw, rh, T); Map(s, "snow", sn, rw, rh, T); Map(s, "raintype", rt, rw, rh, T);
            }
            if (W == QUICK) s.quick = new List<Tex>(s.tex);
        }
        // a map for the volumetric clouds, with a small copy for questions on the processor (does it rain here, how loud)
        static void Map(Set s, string name, byte[] d, int w, int h, int T)
        {
            Add(s, name, w, h, KCBlocks.BC4(d, w, h, false, T), TextureFormat.BC4, false, true); int k = Math.Max(1, w / 1024); var q = new Small { d = k == 1 ? d : Down(d, w, h, k), w = w / k, h = h / k };
            lock (s.small) s.small[name] = q;
        }
        static void Add(Set s, string name, int w, int h, byte[] data, TextureFormat f, bool mips, bool linear) { s.tex.Enqueue(new Tex { name = name, w = w, h = h, data = data, fmt = f, mips = mips, linear = linear }); s.bytes += data.Length; }
        static byte[] Down(byte[] src, int W, int H, int k)
        {
            if (k <= 1) return src; int w = W / k, h = H / k; var o = new byte[w * h]; int kk = k * k;
            for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) { int sum = 0; for (int b = 0; b < k; b++) { int q = (y * k + b) * W + x * k; for (int a = 0; a < k; a++) sum += src[q + a]; } o[y * w + x] = (byte)((sum + kk / 2) / kk); }
            return o;
        }
        /// <summary>How a cloud looks from far away: grey value and opacity (0..255) from coverage and type. kind: 0 weather, 1 closed deck, 2 high ice cloud.
        /// The free camera's planet discs use it too, so both show the same clouds.</summary>
        public static void Look(byte cov, byte type, int kind, byte[] o)
        {
            float c = cov * (1f / 255f), t = type * (1f / 255f), l, a;
            if (kind == 1) { l = 0.70f + 0.30f * t; a = 0.93f + 0.07f * c; }                         // its streaks in the brightness
            else if (kind == 2) { l = 0.94f + 0.06f * t; a = Mathf.Clamp01(c * (0.65f + 0.45f * t)); }
            else { l = 0.72f + 0.28f * Mathf.Clamp01(0.25f + 0.95f * t + 0.25f * c); a = Mathf.Clamp01((c - 0.28f) / (0.26f - 0.06f * t)); a = a * a * (3f - 2f * a) * (0.92f + 0.08f * t); }      // as much of the sky as the volumetric clouds fill there: next to nothing below 0.3, closed from about 0.5; measured over HIP 17797 f, 230 km up: a mean cover of 0.33 is a fifth of the sky there
            o[0] = o[1] = o[2] = (byte)(l * 255f); o[3] = (byte)(a * 255f);
        }
        // cloud tops as relief, packed x in alpha, y in green (what the normal unpacking of both cloud mod versions reads)
        static byte[] Normals(byte[] cov, byte[] typ, int w, int h, float deep, int T)
        {
            var o = new byte[w * h * 4];
            System.Threading.Tasks.Parallel.For(0, h, new System.Threading.Tasks.ParallelOptions { MaxDegreeOfParallelism = T }, y =>
            {
                int yu = Math.Max(0, y - 1), yd = Math.Min(h - 1, y + 1);
                for (int x = 0; x < w; x++)
                {
                    int l = (x + w - 1) % w, r = (x + 1) % w;
                    float hx = H1(cov, typ, y * w + r) - H1(cov, typ, y * w + l), hy = H1(cov, typ, yd * w + x) - H1(cov, typ, yu * w + x);
                    float nx = -hx * deep, ny = -hy * deep, q = 1f / (float)Math.Sqrt(nx * nx + ny * ny + 1f); int i = (y * w + x) * 4;
                    byte b = (byte)(ny * q * 127f + 128f); o[i] = 255; o[i + 1] = b; o[i + 2] = 255; o[i + 3] = (byte)(nx * q * 127f + 128f);
                }
            });
            return o;
        }
        static float H1(byte[] cov, byte[] typ, int i) { return cov[i] / 255f * (0.45f + 0.9f * typ[i] / 255f); }

        // ---------------------------------------------------------------- main thread
        static long Upload(Set s)
        {
            Tex t = s.tex.Dequeue(); string url = Name(s.cb, t.name); GameDatabase.TextureInfo ti;
            if (!infos.TryGetValue(url, out ti)) { ti = new GameDatabase.TextureInfo(null, null, false, false, true) { name = url }; infos[url] = ti; }
            if (!GameDatabase.Instance.databaseTexture.Contains(ti)) GameDatabase.Instance.databaseTexture.Add(ti);                       // (KSP's own reload of its database empties the list)
            var tex = new Texture2D(t.w, t.h, t.fmt, t.mips, t.linear) { name = "KC " + t.name + " " + s.b.name };
            if (ti.texture != null && s.have > 0) { s.old.Add(ti.texture); s.now.Add(tex); } else Drop(ti); ti.texture = tex;             // in use: the old ones stay until all the new ones are here
            tex.wrapModeU = TextureWrapMode.Repeat; tex.wrapModeV = TextureWrapMode.Clamp; tex.filterMode = t.mips ? FilterMode.Trilinear : FilterMode.Bilinear; tex.anisoLevel = t.mips ? 6 : 1;
            tex.LoadRawTextureData(t.data); tex.Apply(false, true);
            Small q; lock (s.small) if (s.small.TryGetValue(t.name, out q)) small[tex] = q; return t.data.Length;
        }
        /// <summary>One of our maps at a texture coordinate, from a small copy kept in memory (the textures themselves are only
        /// on the graphics card). Below 0: not one of ours.</summary>
        public static float Sample(Texture2D tex, float u, float v)
        {
            Small s; if (tex == null || !small.TryGetValue(tex, out s)) return -1f;
            float fx = (u - (float)Math.Floor(u)) * s.w - 0.5f, fy = Mathf.Clamp01(v) * s.h - 0.5f; int x0 = (int)Math.Floor(fx), y0 = (int)Math.Floor(fy); float tx = fx - x0, ty = fy - y0;
            int xa = (x0 + s.w) % s.w, xb = (x0 + 1) % s.w, ya = Math.Max(0, Math.Min(s.h - 1, y0)), yb = Math.Max(0, Math.Min(s.h - 1, y0 + 1));
            float a = s.d[ya * s.w + xa], b = s.d[ya * s.w + xb], c = s.d[yb * s.w + xa], d = s.d[yb * s.w + xb];
            return ((a + (b - a) * tx) * (1 - ty) + (c + (d - c) * tx) * ty) / 255f;
        }
    }
}
