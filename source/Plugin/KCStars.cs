// KerbalCosmos: the star renderer, running natively in KSP.
// The star shader (kc_star_point.hlsl) is compiled at runtime and drawn by KCRender.dll (D3D11, PluginData) on Unity's
// render thread from a command buffer on KSP's galaxy camera, into an HDR layer that kc_tone.hlsl (AgX) resolves into the
// camera target, with bloom (kc_bloom.hlsl) in between.
// Photometry: a star of luminosity L (Lsun) at d pc has flux L / d^2; FluxScale maps flux to the HDR value of the point's
// core (calibrated so a magnitude 0 star peaks near 116, and the faintest drawn, LimitMag, near 0.03). Colours are black
// bodies at the star's temperature (KCPhotometry). Zooming in gathers more light (brightness ~ (60 / fov)^1.5).
// Precision: the vertex buffers hold positions split into a float and its float remainder; the shader subtracts the camera
// position (split the same way) before rotating. Stars near the camera are drawn from camera-relative double positions in
// the constant buffer, so arriving at any star stays exact.
// Motion (KCTime): the buffers hold year 0 for ever. A galaxy's turning is a turned camera and matrix, and the stars' own
// motion is added in the shader, so they move smoothly at any rate of time and nothing is uploaded again for it.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;

namespace KerbalCosmos
{
    // KCRender.dll lives in PluginData (KSP's AssemblyLoader skips it); Mono's DllImport does not resolve it there
    // (DllNotFoundException even after LoadLibrary), so every export is bound through GetProcAddress + delegates.
    static class KCR
    {
        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] public static extern IntPtr LoadLibraryW(string path);
        [DllImport("kernel32", CharSet = CharSet.Ansi, ExactSpelling = true, SetLastError = true)] static extern IntPtr GetProcAddress(IntPtr module, string name);
        static IntPtr lib;
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate int DInit(IntPtr anyResource, [MarshalAs(UnmanagedType.LPStr)] string logPath);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate IntPtr DPtr();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate int DInt();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate int DProg([MarshalAs(UnmanagedType.LPStr)] string name, [MarshalAs(UnmanagedType.LPStr)] string src, [MarshalAs(UnmanagedType.LPStr)] string layout, int useGS);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate int DInt2(int a, int b);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate int DInt1(int a);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate void DVoid1(int a);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate void DUpVB(int id, byte[] data, int count);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate void DUpIB(int id, uint[] data, int count);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate void DBegin(float r, float g, float b, float a);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate void DClear(int target, float r, float g, float b, float a);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate void DDraw(int prog, int vb, int first, int count, int topo, int blend, float[] cb, int cbBytes, int tex0, int tex1, int tex2, int tex3, int target);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate void DDrawIdx(int prog, int vb, int ib, int firstIndex, int indexCount, int blend, float[] cb, int cbBytes, int tex0, int tex1, int tex2, int tex3, int target);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate void DBloomProgs(int first, int down, int blurH, int blurV, int sum);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate void DBloom(float threshold, float limitLuma);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate int DTex(int w, int h, int format, byte[] data, int rowPitch, int mips);
        public static DInit KCR_Init; public static DPtr KCR_LastError, KCR_GetRenderEventAndDataFunc; public static DProg KCR_CreateProgram;
        public static DInt2 KCR_CreateVB; public static DUpVB KCR_UploadVB; public static DBegin KCR_BeginFrame; public static DDraw KCR_Draw;
        public static DInt KCR_EndFrame, KCR_FramesRendered; public static DVoid1 KCR_SetFlipMode; public static DTex KCR_CreateTexture2D;
        public static DInt1 KCR_CreateIB, KCR_CreateCubeTarget; public static DUpIB KCR_UploadIB; public static DClear KCR_ClearTarget; public static DDrawIdx KCR_DrawIndexed;
        public static DBloomProgs KCR_SetBloomPrograms; public static DBloom KCR_Bloom;   // null with an older KCRender.dll
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate int DUpTex(int id, byte[] data, int rowPitch, int h);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate int DBake(int prog, float[] cb, int cbBytes, int w, int h, float ms); [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate int DFetch(byte[] rgba, float[] height);
        public static DBake KCR_BakeStart; public static DInt KCR_BakeState, KCR_BakeRow; public static DFetch KCR_BakeFetch;          // null with an older KCRender.dll
        public static DVoid2 KCR_ExpectSize; [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate void DVoid2(int a, int b);
        public static DUpTex KCR_UpdateTexture2D;                                                   // null with an older KCRender.dll

        static T Get<T>(string name) where T : class
        {
            IntPtr p = GetProcAddress(lib, name);
            if (p == IntPtr.Zero) throw new Exception("KCRender.dll has no export " + name);
            return Marshal.GetDelegateForFunctionPointer(p, typeof(T)) as T;
        }
        public static bool Bind(string path)
        {
            lib = LoadLibraryW(path);
            if (lib == IntPtr.Zero) return false;
            KCR_Init = Get<DInit>("KCR_Init"); KCR_LastError = Get<DPtr>("KCR_LastError"); KCR_CreateProgram = Get<DProg>("KCR_CreateProgram");
            KCR_CreateVB = Get<DInt2>("KCR_CreateVB"); KCR_UploadVB = Get<DUpVB>("KCR_UploadVB"); KCR_BeginFrame = Get<DBegin>("KCR_BeginFrame");
            KCR_Draw = Get<DDraw>("KCR_Draw"); KCR_EndFrame = Get<DInt>("KCR_EndFrame"); KCR_FramesRendered = Get<DInt>("KCR_FramesRendered");
            KCR_GetRenderEventAndDataFunc = Get<DPtr>("KCR_GetRenderEventAndDataFunc"); KCR_SetFlipMode = Get<DVoid1>("KCR_SetFlipMode");
            KCR_CreateTexture2D = Get<DTex>("KCR_CreateTexture2D"); KCR_CreateIB = Get<DInt1>("KCR_CreateIB"); KCR_UploadIB = Get<DUpIB>("KCR_UploadIB");
            KCR_CreateCubeTarget = Get<DInt1>("KCR_CreateCubeTarget"); KCR_ClearTarget = Get<DClear>("KCR_ClearTarget"); KCR_DrawIndexed = Get<DDrawIdx>("KCR_DrawIndexed");
            if (GetProcAddress(lib, "KCR_ExpectSize") != IntPtr.Zero) KCR_ExpectSize = Get<DVoid2>("KCR_ExpectSize");
            if (GetProcAddress(lib, "KCR_UpdateTexture2D") != IntPtr.Zero) KCR_UpdateTexture2D = Get<DUpTex>("KCR_UpdateTexture2D");
            if (GetProcAddress(lib, "KCR_BakeStart") != IntPtr.Zero) { KCR_BakeState = Get<DInt>("KCR_BakeState"); KCR_BakeRow = Get<DInt>("KCR_BakeRow"); KCR_BakeFetch = Get<DFetch>("KCR_BakeFetch"); KCR_BakeStart = Get<DBake>("KCR_BakeStart"); }
            if (GetProcAddress(lib, "KCR_Bloom") != IntPtr.Zero) { KCR_SetBloomPrograms = Get<DBloomProgs>("KCR_SetBloomPrograms"); KCR_Bloom = Get<DBloom>("KCR_Bloom"); }
            return true;
        }
        public static string LastError() { IntPtr p = KCR_LastError != null ? KCR_LastError() : IntPtr.Zero; return p == IntPtr.Zero ? "" : Marshal.PtrToStringAnsi(p); }
        public const int TOPO_POINTS = 0, TOPO_TRIS = 1, BLEND_ADD = 1, BLEND_PREMUL = 2, BLEND_SCREEN = 4, TEX_HDR = -2, TARGET_HDR = 0, TARGET_CAMERA = 1;
    }

    public static class KCStars
    {
        // ---- settings (SkyboxSettings.cfg, node KC_SETTINGS, keys kc*)
        public static float LimitMag = 9f, FadeMags = 0.6f, CoreSigmaPx = 0.72f, HaloStrength = 0.0025f, HaloWidthPx = 2.45f, HaloExponent = 1.1f,
                            PeakKnee = 100f, Exposure = 1f, ColorSaturation = 1f, FullColorMag = 6.5f,
                            Brightness = 1, Contrast = 1, Saturation = 0.5f, Gamma = 1;
        public static float BloomStrength = 0.12f, BloomThreshold = 0f, BloomLumaLimit = 50f; public static bool EnableBloom = true; static bool bloomOn;
        /// <summary>Exposure of the deep-sky layer (galaxies, nebulae) relative to the stars.</summary>
        public static float DeepSkyExposure { get { return 2f * Exposure; } }
        public static int FlipMode = -1; public static bool LinkScaleToScreenRes = true, ZoomBrightness = true, Enabled = true;
        public static float Gain = 1;

        public static bool Active { get { return ok && cam != null && cam.isActiveAndEnabled; } }
        public static float VisibleLimit = 9;           // faintest apparent magnitude drawn this frame (for procedural fill)

        static bool tried, ok; static int pStar = -1, pStream = -1, pNear = -1, pTone = -1, vbCat = -1, nCat, nProc; static readonly int[] vbProcB = { -1, -1 }; static int curP;
        static IntPtr eventFunc;
        static Camera cam; static CommandBuffer cmd; static Transform sky;
        static readonly float[] cb = new float[900], tone = new float[8];
        const int CB_EXCL = 68, CB_NEARPOS = 132, CB_NEARCOL = 132 + 96 * 4, MAX_NEAR = 63, MAX_EXCL = 64;
        static string dir;
        static int framesLogged;

        // ---------------------------------------------------------------- init
        public static bool Init()
        {
            if (tried) return ok; tried = true;
            try
            {
                LoadSettings();
                if (!Enabled) { Debug.Log("[KerbalCosmos.Stars] disabled in the settings: KSP's own sky stays"); return false; }
                if (SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D11)
                { Debug.Log("[KerbalCosmos.Stars] needs Direct3D 11 (running " + SystemInfo.graphicsDeviceType + "): KSP's own sky stays"); return false; }
                dir = Path.Combine(KSPUtil.ApplicationRootPath, "GameData/KerbalCosmos/PluginData");
                string dll = Path.Combine(dir, "KCRender.dll").Replace('/', '\\');
                if (!KCR.Bind(dll)) { Debug.LogError("[KerbalCosmos.Stars] cannot load " + dll + " (Win32 error " + Marshal.GetLastWin32Error() + ")"); return false; }
                var probe = new Texture2D(4, 4, TextureFormat.RGBA32, false); probe.Apply(false, false);
                IntPtr res = probe.GetNativeTexturePtr();
                if (KCR.KCR_Init(res, Path.Combine(dir, "KCRender.log")) == 0) { Debug.LogError("[KerbalCosmos.Stars] KCR_Init: " + KCR.LastError()); return false; }
                string sprite = File.ReadAllText(Path.Combine(dir, "Shaders/kc_star_point.hlsl"));
                string toneSrc = File.ReadAllText(Path.Combine(dir, "Shaders/kc_tone.hlsl"));
                pStar = KCR.KCR_CreateProgram("kc_star_point_catalog", sprite, "3,3,2,c,4", 1);
                pStream = KCR.KCR_CreateProgram("kc_star_point_streams", "#define STREAMS 1\n" + sprite, "3,3,2,c", 1);
                pNear = KCR.KCR_CreateProgram("kc_star_point_near", "#define NEAR 1\n" + sprite, "", 1);
                pTone = KCR.KCR_CreateProgram("kc_tone", toneSrc, "", 0);
                if (pStar < 0 || pStream < 0 || pNear < 0 || pTone < 0) { Debug.LogError("[KerbalCosmos.Stars] shader compile failed: " + KCR.LastError()); return false; }
                bloomOn = false;
                if (EnableBloom && KCR.KCR_Bloom != null && File.Exists(Path.Combine(dir, "Shaders/kc_bloom.hlsl")))
                {
                    string bsrc = File.ReadAllText(Path.Combine(dir, "Shaders/kc_bloom.hlsl"));
                    int b0 = KCR.KCR_CreateProgram("kc_bloom_first", "#define FIRST 1\n" + bsrc, "", 0), b1 = KCR.KCR_CreateProgram("kc_bloom_down", "#define DOWN 1\n" + bsrc, "", 0);
                    int b2 = KCR.KCR_CreateProgram("kc_bloom_hor", "#define HOR 1\n" + bsrc, "", 0), b3 = KCR.KCR_CreateProgram("kc_bloom_ver", "#define VER 1\n" + bsrc, "", 0);
                    int b4 = KCR.KCR_CreateProgram("kc_bloom_sum", "#define SUM 1\n" + bsrc, "", 0);
                    if (b0 >= 0 && b1 >= 0 && b2 >= 0 && b3 >= 0 && b4 >= 0) { KCR.KCR_SetBloomPrograms(b0, b1, b2, b3, b4); bloomOn = true; }
                    else Debug.LogWarning("[KerbalCosmos.Stars] bloom shaders failed, no bloom: " + KCR.LastError());
                }
                KCPhotometry.Saturation = ColorSaturation; KCPhotometry.Rebuild();
                nCat = KCCatalog.StarCount;
                vbCat = KCR.KCR_CreateVB(STRIDE + 16, Math.Max(1, nCat));
                vbProcB[0] = KCR.KCR_CreateVB(STRIDE, ProcStars.MAX); vbProcB[1] = KCR.KCR_CreateVB(STRIDE, ProcStars.MAX);
                if (vbCat < 0 || vbProcB[0] < 0 || vbProcB[1] < 0) { Debug.LogError("[KerbalCosmos.Stars] vertex buffers: " + KCR.LastError()); return false; }
                UploadCatalog();
                eventFunc = KCR.KCR_GetRenderEventAndDataFunc();
                KCR.KCR_SetFlipMode(FlipMode);
                Camera.onPreCull += OnPreCull;
                ok = true;
                KCGalaxies.Init(dir);
                KCGalaxyPoints.Init(dir);
                KCBulges.Init(dir);
                KCClusters.Init(dir);
                KCStarSurface.Init(dir);
                KCLensFlare.Init(dir);
                KCPlanets.Init(dir);
                Debug.Log("[KerbalCosmos.Stars] star renderer ready: " + nCat + " catalog stars, limit magnitude " + LimitMag + ", log " + Path.Combine(dir, "KCRender.log"));
            }
            catch (Exception e) { Debug.LogError("[KerbalCosmos.Stars] init failed, KSP's own sky stays: " + e); ok = false; }
            return ok;
        }

        static void LoadSettings()
        {
            foreach (ConfigNode n in KCSet.Nodes())
            {
                bool b;
                if (n.HasValue("kcNativeStars") && bool.TryParse(n.GetValue("kcNativeStars"), out b)) Enabled = b;
                if (n.HasValue("kcLinkScaleToScreenRes") && bool.TryParse(n.GetValue("kcLinkScaleToScreenRes"), out b)) LinkScaleToScreenRes = b;
                if (n.HasValue("kcZoomBrightness") && bool.TryParse(n.GetValue("kcZoomBrightness"), out b)) ZoomBrightness = b;
                F(n, "kcLimitMag", ref LimitMag); F(n, "kcFadeMags", ref FadeMags); F(n, "kcCoreSigmaPx", ref CoreSigmaPx);
                F(n, "kcHaloStrength", ref HaloStrength); F(n, "kcHaloWidthPx", ref HaloWidthPx); F(n, "kcHaloExponent", ref HaloExponent);
                F(n, "kcPeakKnee", ref PeakKnee); F(n, "kcExposure", ref Exposure); F(n, "kcColorSaturation", ref ColorSaturation); F(n, "kcFullColorMag", ref FullColorMag);
                F(n, "kcBloomStrength", ref BloomStrength); F(n, "kcBloomThreshold", ref BloomThreshold); F(n, "kcBloomLumaLimit", ref BloomLumaLimit); B(n, "kcEnableBloom", ref EnableBloom); B(n, "kcEyeAdaptation", ref EyeAdaptation);
                F(n, "kcBrightness", ref Brightness); F(n, "kcContrast", ref Contrast); F(n, "kcSaturation", ref Saturation); F(n, "kcGamma", ref Gamma);
                F(n, "kcStarGain", ref Gain);
                if (n.HasValue("kcFlipY")) { string v = n.GetValue("kcFlipY").Trim().ToLowerInvariant(); FlipMode = v == "true" ? 1 : v == "false" ? 0 : -1; }
            }
        }
        static void B(ConfigNode n, string key, ref bool v) { bool x; if (n.HasValue(key) && bool.TryParse(n.GetValue(key), out x)) v = x; }
        static void F(ConfigNode n, string key, ref float v)
        {
            float x; if (n.HasValue(key) && float.TryParse(n.GetValue(key), NumberStyles.Float, CultureInfo.InvariantCulture, out x)) v = x;
        }

        public static Color32 StarColor(float teff) { return KCPhotometry.StarColor(teff); }
        public static float Lum(float absMag) { return absMag > 90 ? 0f : (float)Math.Pow(10.0, 0.4 * (4.83 - absMag)); }

        public const int STRIDE = 36;
        public static void Put(byte[] buf, int k, double x, double y, double z, float lum, float rad2, Color32 c)
        {
            int o = k * STRIDE;
            float hx = (float)x, hy = (float)y, hz = (float)z;
            W(buf, o, hx); W(buf, o + 4, hy); W(buf, o + 8, hz);
            W(buf, o + 12, (float)(x - hx)); W(buf, o + 16, (float)(y - hy)); W(buf, o + 20, (float)(z - hz));
            W(buf, o + 24, lum); W(buf, o + 28, rad2);
            buf[o + 32] = c.r; buf[o + 33] = c.g; buf[o + 34] = c.b; buf[o + 35] = c.a;
        }
        /// <summary>Camera position split into a float and its float remainder (four floats each from offset o).</summary>
        public static void PutCam(float[] a, int o, Vector3d p)
        {
            float hx = (float)p.x, hy = (float)p.y, hz = (float)p.z;
            a[o] = hx; a[o + 1] = hy; a[o + 2] = hz; a[o + 3] = 0;
            a[o + 4] = (float)(p.x - hx); a[o + 5] = (float)(p.y - hy); a[o + 6] = (float)(p.z - hz); a[o + 7] = 0;
        }
        static unsafe void W(byte[] b, int o, float v) { uint u = *(uint*)&v; b[o] = (byte)u; b[o + 1] = (byte)(u >> 8); b[o + 2] = (byte)(u >> 16); b[o + 3] = (byte)(u >> 24); }

        static void UploadCatalog()
        {
            const int ST = STRIDE + 16; var one = new byte[STRIDE]; var buf = new byte[Math.Max(1, nCat) * ST]; float[] own = KCTime.CatalogEpi();
            for (int i = 0; i < nCat; i++)
            {
                byte kind = KCCatalog.Kind[i];
                float L = kind == 5 ? 0f : Lum(KCCatalog.AbsMag[i]);                          // black holes emit nothing
                Color32 c = kind == 4 ? new Color32(255, 255, 255, 255) : StarColor(KCCatalog.Teff[i]);
                Put(one, 0, KCCatalog.X[i], KCCatalog.Y[i], KCCatalog.Z[i], L, 0f, c);
                Buffer.BlockCopy(one, 0, buf, i * ST, STRIDE); Buffer.BlockCopy(own, 16 * i, buf, i * ST + STRIDE, 16);
            }
            KCR.KCR_UploadVB(vbCat, buf, nCat);
        }
        static byte[] procBuf; static int procBufN = -1;
        /// <summary>Worker, right after the scan: vertex data of the set it made (pow / log for 100k stars was 10+ ms on the main
        /// thread at every new set, a stutter several times a second in fast flight).</summary>
        public static void PrepareProcedural()
        {
            if (!ok) return;
            if (procBuf == null) procBuf = new byte[ProcStars.MAX * STRIDE];
            ProcStars.StarSet S = ProcStars.Next; long bk = KCProxies.Bound != null ? KCProxies.Bound.key : 0; bool found = false; long[] kk = KCProxies.KeptKeys; var have = new System.Collections.Generic.HashSet<long>();
            for (int p = 0; p < S.n; p++)
            {
                Put(procBuf, p, S.x[p], S.y[p], S.z[p], Lum(S.m[p]), S.stream[p], StarColor(S.teff[p]));
                long key = (1L << 56) ^ S.id[p]; if (key == bk) found = true; for (int k = 0; k < kk.Length; k++) if (kk[k] == key) have.Add(key);
            }
            procBufN = S.n; nextHasBound = found; nextHas = have;
        }
        static bool nextHasBound, setHasBound; static System.Collections.Generic.HashSet<long> nextHas = new System.Collections.Generic.HashSet<long>(), setHas = nextHas;     // (of the stars saved games know, those the set has)
        /// <summary>Main thread, after ProcStars.Publish: the new set to the GPU, and the stars near the camera found with it.</summary>
        public static void UploadProcedural()
        {
            if (!ok || procBuf == null) return;
            nProc = Math.Min(ProcStars.N, Math.Max(0, procBufN)); setHasBound = nextHasBound; setHas = nextHas;
            // every set holds the same stars at the same places, so a new one replaces the old at once. The two buffers take
            // turns: a frame still on its way to the screen keeps the one it was made with
            curP = 1 - curP; KCR.KCR_UploadVB(vbProcB[curP], procBuf, nProc);
            cand.Clear(); for (int k = 0; k < wCandN; k++) cand.Add(wCand[k]);
            var t = VisIdx; VisIdx = wVis; wVis = t; VisN = wVisN;
            NearestPc = wNearest; float now = Time.realtimeSinceStartup; if (lastSet > 0) setEvery = Mathf.Lerp(setEvery, Mathf.Clamp(now - lastSet, 0.03f, 1f), 0.3f); lastSet = now;
        }
        static float lastSet, setEvery = 0.1f;

        // ---------------------------------------------------------------- camera hook
        /// <summary>Attach to the scene's galaxy camera (sky cube host = the StarField child of the cube).</summary>
        public static void Attach(Camera galaxyCam, Transform skyHost)
        {
            if (!ok) return;
            if (cam != null && cmd != null) { try { cam.RemoveCommandBuffer(camEvent, cmd); } catch { } }
            cam = galaxyCam; sky = skyHost;
            if (cmd == null) cmd = new CommandBuffer { name = "KerbalCosmos stars" };
            cmd.Clear();
            // a camera that draws only the sky gets the stars after its transparents; one that also draws scenery (the main
            // menu camera) gets them first, so planets and the logo draw over them
            camEvent = CameraEvent.AfterForwardAlpha;
            if (cam != null && skyHost != null && HighLogic.LoadedScene == GameScenes.MAINMENU && (cam.cullingMask & ~(1 << skyHost.gameObject.layer)) != 0) camEvent = CameraEvent.BeforeForwardOpaque;
            if (cam != null && camEvent == CameraEvent.BeforeForwardOpaque && cam.clearFlags == CameraClearFlags.Skybox)
            { cam.clearFlags = CameraClearFlags.SolidColor; cam.backgroundColor = Color.black; }       // a skybox would paint over the stars
            if (cam != null) cam.AddCommandBuffer(camEvent, cmd);
            // always through a texture of Unity's own: drawn straight into the window's buffer the picture has to be the other way up, and
            // which of the two it is cannot be told everywhere (Wine and Proton: stars mirrored top to bottom)
            if (cam != null) cam.forceIntoRenderTexture = true;
            framesLogged = 0; framesAtAttach = cam != null ? -1 : int.MaxValue;
            Debug.Log("[KerbalCosmos.Stars] attached to camera '" + (cam != null ? cam.name : "null") + "' (hdr " + (cam != null && cam.allowHDR) + ", target " +
                      (cam != null && cam.targetTexture != null ? cam.targetTexture.format.ToString() : "screen") + ")");
        }
        static CameraEvent camEvent = CameraEvent.AfterForwardAlpha;
        public static Camera AttachedCamera { get { return cam; } }

        // near-star bookkeeping (double precision, camera relative). The worker lists the stars within 3 near-radii of the
        // camera's way through the stars while the set is in use
        static readonly int[] wCand = new int[4096]; static int wCandN; static double wNearest = 1;
        /// <summary>Worker. O + a, O + b: the camera now and when the next set is due, pc from the Sun then.</summary>
        public static void PrepareNear(Vector3d O, Vector3d a, Vector3d b, KCTime.Motion h0, KCTime.Motion h1, float limit)
        {
            if (!ok) return; if (wVis == null) { wVis = new int[nCat]; VisIdx = new int[nCat]; } int nv = 0;
            if (reach2 == null) { reach2 = new float[nCat]; for (int i = 0; i < nCat; i++) reach2[i] = KCCatalog.AbsMag[i] > 90 ? 0 : (float)(100 * Math.Pow(10, -0.4 * KCCatalog.AbsMag[i])); }
            double seen = Math.Pow(10, 0.4 * (limit + 0.3));
            double dNear = NearRadius((O + a).magnitude, h0), r2 = 9 * dNear * dNear, best = 1e12; int n = 0;
            Vector3d a0 = h0.Back(O + a), b0 = h1.Back(O + b);
            if ((a0 - h0.g.C).sqrMagnitude < 1e10 || a0.sqrMagnitude < 1e10)                    // within 100 kpc of the Milky Way
            {
                var X = KCCatalog.X; var Y = KCCatalog.Y; var Z = KCCatalog.Z; float[] e = KCTime.CatalogEpi();
                Vector3d ex = h0.g.ex, ey = h0.g.ey, ez = h0.g.ez; bool still = h0.still && h1.still;
                for (int i = 0; i < nCat; i++)
                {
                    double x = X[i], y = Y[i], z = Z[i], ax = x - a0.x, ay = y - a0.y, az = z - a0.z, bx = x - b0.x, by = y - b0.y, bz = z - b0.z;
                    if (!still)
                    {
                        double ec = e[4 * i], es = e[4 * i + 1], vc = e[4 * i + 2], vs = e[4 * i + 3];
                        double u = h0.A * (ec * h0.ck - es * h0.sk), v = -h0.A * (es * h0.ck + ec * h0.sk), w = h0.Az * (vc * h0.cz - vs * h0.sz);
                        ax += ex.x * u + ey.x * v + ez.x * w; ay += ex.y * u + ey.y * v + ez.y * w; az += ex.z * u + ey.z * v + ez.z * w;
                        u = h1.A * (ec * h1.ck - es * h1.sk); v = -h1.A * (es * h1.ck + ec * h1.sk); w = h1.Az * (vc * h1.cz - vs * h1.sz);
                        bx += ex.x * u + ey.x * v + ez.x * w; by += ex.y * u + ey.y * v + ez.y * w; bz += ex.z * u + ey.z * v + ez.z * w;
                    }
                    double d2 = ax * ax + ay * ay + az * az; if (d2 < best && d2 > 0) best = d2;
                    if (d2 < reach2[i] * seen) wVis[nv++] = i;
                    if (n < wCand.Length && Pass2(ax, ay, az, bx, by, bz) < r2) wCand[n++] = i;
                }
            }
            ProcStars.StarSet S = ProcStars.Next; var wa = new Vector3d[KCTime.STREAMS]; var wb = new Vector3d[KCTime.STREAMS];
            foreach (ProcStars.Part pt in S.parts)
            {
                for (int q = 0; q < wa.Length; q++) { wa[q] = pt.a - KCTime.Stream(pt.m0, q); wb[q] = pt.b - KCTime.Stream(pt.m1, q); }
                for (int p = pt.first; p < pt.first + pt.n; p++)
                {
                    int q = S.stream[p]; double x = S.x[p], y = S.y[p], z = S.z[p], ax = x - wa[q].x, ay = y - wa[q].y, az = z - wa[q].z;
                    double d2 = ax * ax + ay * ay + az * az; if (d2 < best && d2 > 0) best = d2;
                    if (n < wCand.Length && Pass2(ax, ay, az, x - wb[q].x, y - wb[q].y, z - wb[q].z) < r2) wCand[n++] = nCat + p;
                }
            }
            wCandN = n; wNearest = Math.Sqrt(best); wVisN = nv;
        }
        static float[] reach2;                       // (pc from which a catalog star has magnitude 0)^2
        static int[] wVis; static int wVisN; static int VisN; static int[] VisIdx;   // catalog stars bright enough to be seen (and picked)
        // squared distance of the origin from the segment a..b
        static double Pass2(double ax, double ay, double az, double bx, double by, double bz)
        {
            double dx = bx - ax, dy = by - ay, dz = bz - az, L = dx * dx + dy * dy + dz * dz, t = L > 0 ? Math.Max(0, Math.Min(1, -(ax * dx + ay * dy + az * dz) / L)) : 0;
            ax += t * dx; ay += t * dy; az += t * dz; return ax * ax + ay * ay + az * az;
        }
        // vanish there, and beyond 100 AU the scaled scene is hidden). Flux at the camera F = L_sun p Phi(a) R^2 / (4 pi d_s^2 D^2),
        // i.e. a source of L = p Phi(a) (R / d_s)^2 solar luminosities at the planet. p: geometric albedo, Phi: Lambert phase.
        static readonly System.Collections.Generic.Dictionary<string, float> albedo = new System.Collections.Generic.Dictionary<string, float>
        { { "Mercury", 0.142f }, { "Venus", 0.689f }, { "Earth", 0.367f }, { "Moon", 0.12f }, { "Mars", 0.17f }, { "Jupiter", 0.538f }, { "Saturn", 0.499f },
          { "Uranus", 0.488f }, { "Neptune", 0.442f }, { "Pluto", 0.52f }, { "Io", 0.63f }, { "Europa", 0.67f }, { "Ganymede", 0.43f }, { "Callisto", 0.22f },
          { "Titan", 0.22f }, { "Ceres", 0.09f }, { "Eris", 0.96f } };
        public static float Albedo(string body) { float p; return albedo.TryGetValue(body, out p) ? p : 0.3f; }
        static int PlanetPoints(Camera c, Matrix4x4 P, Vector3d camL, int nNear, float H)
        {
            // inside 100 AU KCPlanetPoints draws them in the scaled scene (depth-tested against planets and rings), and KSP's map
            // draws them itself; from everywhere else they are here, counted from the Sun (KSP's world may be anywhere then)
            if (!(KCCam.FarSky || KCMap.Deep) || FlightGlobals.Bodies == null || KCCatalog.SolIndex < 0) return 0;
            CelestialBody sun = FlightGlobals.Bodies[0]; Vector3d O = KCCam.OriginPc; if (KCMap.Eye) O = KCMap.EyeO; Vector3d camS = (O + camL) * KCCatalog.PC; if (camS.magnitude > 1e18) return 0;
            float sunL; Color32 sunCol; StarLook(KCCatalog.SolIndex, out sunL, out sunCol);
            int n = 0; double pixPerRad = P[1, 1] * H * 0.5;
            foreach (CelestialBody b in FlightGlobals.Bodies)
            {
                if (b == sun || b.Radius <= 0 || KCCam.IsProxy(b)) continue;                       // bound bodies: KCPlanets (KSP holds them near home)
                int k = nNear + n; if (k >= 96) break;
                Vector3d from = KCCam.EqFromRelDir(b.position - sun.position), toSun = -from, toCam = camS - from;
                double ds = toSun.magnitude, D = toCam.magnitude; if (ds <= 0 || D <= b.Radius) continue;
                double pix = b.Radius / D * pixPerRad;
                float fade = Mathf.Clamp01((float)((2.0 - pix) / 1.5));                             // above ~1 px KSP draws the planet itself
                if (fade <= 0) continue;
                double cosA = Vector3d.Dot(toSun, toCam) / (ds * D), a = Math.Acos(Math.Max(-1, Math.Min(1, cosA)));
                double phase = (Math.Sin(a) + (Math.PI - a) * Math.Cos(a)) / Math.PI;
                float p; if (!albedo.TryGetValue(b.bodyName, out p)) p = 0.3f;
                double L = p * phase * (b.Radius / ds) * (b.Radius / ds) * fade;
                if (L <= 0) continue;
                int o = CB_NEARPOS + 4 * k, oc = CB_NEARCOL + 4 * k; Vector3d pc = -toCam / KCCatalog.PC;
                cb[o] = (float)pc.x; cb[o + 1] = (float)pc.y; cb[o + 2] = (float)pc.z; cb[o + 3] = (float)L;
                cb[oc] = sunCol.r / 255f; cb[oc + 1] = sunCol.g / 255f; cb[oc + 2] = sunCol.b / 255f; cb[oc + 3] = 0f;
                n++;
            }
            return n;
        }

        /// <summary>Near-star radius: 1% of the distance from Sol (catalog precision near home), at most 1 pc. Positions are local
        /// to the frame origin now, so far from home it no longer grows with the distance (at 8 Gpc it was 1.6e13 AU and the
        /// 4096 candidate slots filled with stars millions of AU away: the star ahead never got its surface or push-out).</summary>
        static double NearR(double dist) { return Math.Min(Math.Max(1e-2 * dist, 1e-3), 1.0); }
        // ... and wide enough that the shader's single precision cannot be seen at its edge when the stars have moved
        static double NearRadius(double dist, KCTime.Motion h) { return Math.Max(NearR(dist), 2e-4 * h.A * (Math.Abs(h.ck) + Math.Abs(h.sk))); }
        static readonly List<int> cand = new List<int>();
        static readonly int[] nearId = new int[MAX_NEAR + 1]; static readonly double[] nearD = new double[MAX_NEAR + 1];
        public static double NearestPc = 1;

        static int failures, framesAtAttach = -1, given; static float waited;
        static void OnPreCull(Camera c)
        {
            if (!ok || c == null || c != cam || cmd == null) return;
            // KSP also renders this camera into its reflection cube map (2048 px faces): leave those renders starless
            if (c.targetTexture == null && (c.pixelWidth != Screen.width || c.pixelHeight != Screen.height)) { cmd.Clear(); return; }
            if (c.targetTexture != null && c.targetTexture.dimension == UnityEngine.Rendering.TextureDimension.Cube) { cmd.Clear(); return; }
            long t0 = KCProf.T();
            try { Record(c); }
            catch (Exception e)
            {
                Debug.LogError("[KerbalCosmos.Stars] frame failed: " + e); cmd.Clear();
                if (++failures >= 3) Disable("3 frame failures");
            }
            KCProf.Add(KCProf.REC, t0);
        }

        /// <summary>Gives the sky back to KSP if the render thread never draws (checked from StarField.LateUpdate).</summary>
        public static void CheckHealth()
        {
            if (!ok || cam == null) return;
            int f = KCR.KCR_FramesRendered();
            // counted in pictures given to the renderer, not in time: with the game minimised or in the background nothing is drawn for
            // minutes, and the stars were gone for good when one came back
            if (framesAtAttach < 0) { framesAtAttach = f; given = 0; waited = 0; return; }
            waited += Mathf.Min(0.1f, Time.unscaledDeltaTime);
            if (f == framesAtAttach && waited > 8f && given > 200 && Application.isFocused && cam.isActiveAndEnabled)
                Disable("the galaxy camera rendered for 8 s but KCRender drew no frame (" + KCR.LastError() + ")");
            else if (f != framesAtAttach) { framesAtAttach = int.MaxValue; }       // healthy: stop checking
        }

        static void Disable(string why)
        {
            Debug.LogError("[KerbalCosmos.Stars] star renderer OFF, KSP's own sky restored: " + why + ". Native log: " + Path.Combine(dir ?? "", "KCRender.log"));
            try { if (cam != null && cmd != null) cam.RemoveCommandBuffer(camEvent, cmd); } catch { }
            ok = false; KCGalaxies.Shutdown();
        }

        const int CB_EYE = 132;                      // STREAMS: the camera as each stream sees it (64 hi, 64 lo)
        static readonly double[] streamFade = new double[ProcStars.MAX_HOSTS * KCTime.STREAMS]; static readonly Vector3d[] eyeWas = new Vector3d[ProcStars.MAX_HOSTS * KCTime.STREAMS]; static readonly ProcStars.Host[] eyeHost = new ProcStars.Host[ProcStars.MAX_HOSTS];
        // The camera as each stream of a part sees it, and how much of the stream shows: when a stream's stars rush past faster
        // than new sets can be made (flight across a galaxy, a billion years a second) the faint, close ones fade out instead of
        // flickering in and out with every set.
        static void Eyes(int slot, ProcStars.Part pt, KCTime.Motion m, Vector3d cam)
        {
            float dt = Mathf.Max(1e-3f, KCTime.Dt > 0 ? KCTime.Dt : Time.unscaledDeltaTime); bool fresh = eyeHost[slot] != pt.h; eyeHost[slot] = pt.h; double ease = 1 - Math.Exp(-dt / 0.25);
            for (int q = 0; q < KCTime.STREAMS; q++)
            {
                Vector3d e = cam - KCTime.Stream(m, q), at = (pt.O - pt.h.g.C) + e; int f = slot * KCTime.STREAMS + q;
                double reach = ProcStars.Reach(q >> 2, VisibleLimit), want = 1;
                if (!fresh) { double hop = (at - eyeWas[f]).magnitude / dt * Math.Max(setEvery, 0.05f) / reach; want = Math.Max(0, Math.Min(1, (6 - hop) / 3)); }
                eyeWas[f] = at; streamFade[f] = fresh ? 1 : streamFade[f] + (want - streamFade[f]) * ease;
                int o = CB_EYE + 4 * q, l = o + 4 * KCTime.STREAMS; float hx = (float)e.x, hy = (float)e.y, hz = (float)e.z;
                cb[o] = hx; cb[o + 1] = hy; cb[o + 2] = hz; cb[o + 3] = 0;
                cb[l] = (float)(e.x - hx); cb[l + 1] = (float)(e.y - hy); cb[l + 2] = (float)(e.z - hz); cb[l + 3] = (float)streamFade[f];
            }
        }
        /// <summary>The turning of a galaxy since year 0 as a matrix (equatorial axes).</summary>
        public static Matrix4x4 TurnMatrix(KCTime.Motion m)
        {
            Matrix4x4 R = Matrix4x4.identity; if (m.still) return R;
            Vector3d a = m.Turn(new Vector3d(1, 0, 0)), b = m.Turn(new Vector3d(0, 1, 0)), c = m.Turn(new Vector3d(0, 0, 1));
            R.m00 = (float)a.x; R.m10 = (float)a.y; R.m20 = (float)a.z; R.m01 = (float)b.x; R.m11 = (float)b.y; R.m21 = (float)b.z; R.m02 = (float)c.x; R.m12 = (float)c.y; R.m22 = (float)c.z; return R;
        }
        static float seenLimit = 9f;
        static void Record(Camera c)
        {
            // camera position: the deep-space origin O (exact) + local offset camL (precise); camPc = O + camL is coarse far from
            // home and is only used for galaxy-scale work. Everything near the camera is local. camC: the camera among the
            // galaxies, which stand still while the Sun goes round (KCTime.Shift).
            Vector3d O = StarField.Origin(), camL = StarField.CameraLocal(); FrameO = O;
            Vector3d camPc = O + camL, camC = camPc - KCTime.Shift; KCTime.Motion home = KCTime.HomeNow; double years = KCTime.Years;
            double dist = camPc.magnitude, dNear = NearRadius(dist, home);
            float solFade = KCCatalog.SolIndex >= 0 ? SolFade() : 1f;
            bool hideSol = solFade <= 0f, boundSeen = false; KCPlanets.Sys bound = KCProxies.Bound;
            int nNear = 0; nSplit = 0;
            KCMulti.BeginFrame();
            foreach (int id0 in cand)
            {
                if (hideSol && id0 == KCCatalog.SolIndex) continue;
                if (id0 >= nCat + nProc) continue;
                // a multiple-star system in the near set is drawn as its component stars
                List<int> comps = id0 < nCat ? KCMulti.Stars(id0) : null;
                int nc = comps != null ? comps.Count : 1;
                if (comps != null) { double bx, by, bz; StarPos(id0, out bx, out by, out bz); double bd = Math.Sqrt((bx - camL.x) * (bx - camL.x) + (by - camL.y) * (by - camL.y) + (bz - camL.z) * (bz - camL.z)); if (bd < dNear && nSplit < split.Length) split[nSplit++] = id0; }
                for (int ci = 0; ci < nc; ci++)
                {
                    int id = comps != null ? KCMulti.BASE + comps[ci] : id0;
                    double x, y, z; StarPos(id, out x, out y, out z);
                    double dx = x - camL.x, dy = y - camL.y, dz = z - camL.z, d = Math.Sqrt(dx * dx + dy * dy + dz * dz);
                    if (d >= dNear) continue;
                    if (bound != null && KeyOf(id) == bound.key) boundSeen = true;
                    // keep the nearest, sorted ascending
                    if (nNear == MAX_NEAR && d >= nearD[MAX_NEAR - 1]) continue;
                    int k = nNear < MAX_NEAR ? nNear++ : MAX_NEAR - 1;
                    while (k > 0 && nearD[k - 1] > d) { nearD[k] = nearD[k - 1]; nearId[k] = nearId[k - 1]; k--; }
                    nearD[k] = d; nearId[k] = id;
                }
            }
            // the bound system's star is always there, even when the star field of this version does not have it (a saved game
            // of an older one): drawn from the system's own data
            if (bound != null && !boundSeen && !BoundInTables(bound)) AddNear(BOUND, camL, double.MaxValue, ref nNear);
            // so are the stars of the systems craft wait in
            for (int i = 0; i < KCProxies.Kept.Count; i++)
            {
                long key = KCProxies.Kept[i].key; bool seen = bound != null && bound.key == key || setHas.Contains(key); for (int k = 0; k < nNear && !seen; k++) seen = KeyOf(nearId[k]) == key; if (!seen) AddNear(KEPT + i, camL, 300, ref nNear);
            }

            // matrices: view (rotation only) * galaxy cube rotation * (equatorial -> cube local swizzle)
            // pure rotation (GL view space, -z forward) so no transform scale can leak into the distances
            Matrix4x4 V = Matrix4x4.Scale(new Vector3(1, 1, -1)) * Matrix4x4.Rotate(Quaternion.Inverse(c.transform.rotation));
            Quaternion q = sky != null ? sky.rotation : (GalaxyCubeControl.Instance != null ? GalaxyCubeControl.Instance.transform.rotation : Quaternion.identity);
            Matrix4x4 S = Matrix4x4.identity; S.m11 = 0; S.m12 = 1; S.m21 = 1; S.m22 = 0;
            Matrix4x4 MR = V * Matrix4x4.Rotate(q) * S;
            Matrix4x4 P = c.projectionMatrix;
            Mat(0, P);
            for (int k = 16; k < 32; k++) cb[k] = 0;
            if (KCWarp.On && !KCCam.Active && !KCMap.Deep) { Vector3 tr = MR.MultiplyVector((Vector3)(KCWarp.Going * (0.9 * KCTime.Dt))); if (tr.sqrMagnitude > 0) V4(24, tr.x, tr.y, tr.z, 1f); }      // stars leave tracks

            // star uniforms (kc_star_point.hlsl)
            float H = Mathf.Max(1, c.pixelHeight), fov = c.fieldOfView;
            float spriteScale = P.m11 * H * 0.5f;                                         // pixels per radian at the centre
            float link = LinkScaleToScreenRes ? H / 1080f : 1f;
            float zoom = ZoomBrightness ? Mathf.Pow(Mathf.Max(0.001f, fov) / 60f, -1.5f) : 1f;
            // E: the sky's own light (atmosphere, daylight) dims the stars
            float E = SkyFade();
            // flux scale: peak HDR value of 1 Lsun at 1 pc (magnitude -0.17); a magnitude 0 star then peaks near 116
            float coef = 124f * zoom * E * Exposure * Gain;
            float limFlux = 124f * Mathf.Pow(10f, -0.4f * (LimitMag + 0.17f));
            float sig = CoreSigmaPx * link, hw = HaloWidthPx * link, t2 = Mathf.Tan(2f / spriteScale);
            V4(48, coef, limFlux, sig * sig, Mathf.Pow(10f, 0.4f * FadeMags));
            V4(52, 1f / (t2 * t2), 1f / spriteScale, 124f * Mathf.Pow(10f, -0.4f * (FullColorMag + 0.17f)), (float)(1.0 / 3.2407792e-14));
            V4(56, HaloStrength, hw * hw, HaloExponent, PeakKnee);
            V4(60, MR.m02, MR.m12, MR.m22, 1f);
            VisibleLimit = Mathf.Min(10f, LimitMag + 2.5f * Mathf.Log10(Mathf.Max(1e-6f, coef / Mathf.Max(E, 1e-6f) / 124f))); seenLimit = VisibleLimit + 2.5f * Mathf.Log10(Mathf.Max(1e-4f, E));      // (the star field does not hang on the day's light)

            // exclusions: Sol near home (KSP draws the Sun) + every star drawn by the NEAR pass this frame
            int nEx = 0;
            if (solFade < 1f && KCCatalog.SolIndex >= 0) SetExcl(nEx++, KCCatalog.SolIndex);     // Sol only from the NEAR pass, faded
            for (int k = 0; k < nSplit && nEx < MAX_EXCL; k++) SetExcl(nEx++, split[k]);           // split systems: the barycenter point goes
            for (int k = 0; k < nNear && nEx < MAX_EXCL; k++) if (nearId[k] < KEPT) SetExcl(nEx++, nearId[k]);

            KCR.KCR_BeginFrame(0, 0, 0, 0); if (KCR.KCR_ExpectSize != null) KCR.KCR_ExpectSize(c.pixelWidth, c.pixelHeight);
            // distant galaxy points first, then the galaxy models over them: a model's dust absorbs what lies behind it
            // (points drawn after the Milky Way's model shone through its dust lanes)
            long tg = KCProf.T();
            KCGalaxies.Place(camC);
            KCGalaxyPoints.Record(MR, P, camC, spriteScale, H, coef / Gain * KCGalaxies.GalaxyGain, E, DeepSkyExposure);
            KCProf.Add(KCProf.GPT, tg); tg = KCProf.T();
            // bulges before the models: a bulge now hides what lies behind it (premultiplied), and drawn last it also blotted
            // out its own galaxy's disk and dust in front of it
            KCBulges.Record(MR, P, camC, spriteScale, DeepSkyExposure, E);
            KCGalaxies.Record(MR, P, camC, spriteScale, H, DeepSkyExposure, E);
            KCClusters.Record(MR, P, camC, spriteScale, coef / Gain, E, cb, pStream, DeepSkyExposure);
            KCProf.Add(KCProf.GAL, tg);
            // catalog stars: the camera turned back to year 0 about the Sun, the picture turned forward, each star's own motion
            // in the shader. From outside the Milky Way none of them can be seen one by one
            if (!home.g.ok || (camC - home.g.C).magnitude < 6 * home.g.R)
            {
                Mat(32, MR * TurnMatrix(home)); PutCam(cb, 16, home.still ? camPc : home.Back(camPc)); V4(64, 0, nEx, 0, 0);
                V4(132, (float)(home.A * home.ck), (float)(home.A * home.sk), (float)(home.Az * home.cz), (float)(home.Az * home.sz));
                V4(136, (float)home.g.ex.x, (float)home.g.ex.y, (float)home.g.ex.z, 0); V4(140, (float)home.g.ey.x, (float)home.g.ey.y, (float)home.g.ey.z, 0); V4(144, (float)home.g.ez.x, (float)home.g.ez.y, (float)home.g.ez.z, 0);
                KCR.KCR_Draw(pStar, vbCat, 0, -1, KCR.TOPO_POINTS, KCR.BLEND_ADD, cb, 148 * 4, -1, -1, -1, -1, KCR.TARGET_HDR);
            }
            // procedural stars: one draw for each galaxy whose stars are around, its 64 streams each from its own eye point
            ProcStars.Part[] parts = ProcStars.Cur.parts; float limAll = cb[49];
            cb[49] = Mathf.Max(limAll, coef * Mathf.Pow(10f, -0.4f * (ProcStars.Cur.limit + 0.17f)));      // where only the brightest are in the set they fade in at its own limit
            for (int k = 0; k < parts.Length && k < ProcStars.MAX_HOSTS; k++)
            {
                ProcStars.Part pt = parts[k]; int first = pt.first, n = Math.Min(pt.n, nProc - first); if (n <= 0) continue;
                KCTime.Motion m = pt.h.home ? home : KCTime.At(pt.h.g, years); Vector3d O0, l0; KCTime.ToBase(m, O, camL, out O0, out l0);
                Eyes(k, pt, m, (O0 - pt.O) + l0);
                Mat(32, MR * TurnMatrix(m)); V4(64, nCat + first, nEx, 0, 0);
                KCR.KCR_Draw(pStream, vbProcB[curP], first, n, KCR.TOPO_POINTS, KCR.BLEND_ADD, cb, (CB_EYE + 8 * KCTime.STREAMS) * 4, -1, -1, -1, -1, KCR.TARGET_HDR);
            }
            cb[49] = limAll; Mat(32, MR); for (int k = 16; k < 24; k++) cb[k] = 0; V4(64, 0, 0, 0, 0);

            // the near stars, and planets as points
            for (int k = 0; k < nNear; k++)
            {
                int id = nearId[k]; double x, y, z; StarPos(id, out x, out y, out z);
                float L; Color32 col; StarLook(id, out L, out col);
                if (id == KCCatalog.SolIndex) L *= solFade;
                int o = CB_NEARPOS + 4 * k, oc = CB_NEARCOL + 4 * k;
                cb[o] = (float)(x - camL.x); cb[o + 1] = (float)(y - camL.y); cb[o + 2] = (float)(z - camL.z); cb[o + 3] = L;
                cb[oc] = col.r / 255f; cb[oc + 1] = col.g / 255f; cb[oc + 2] = col.b / 255f; cb[oc + 3] = 0f;
            }
            int nPl = PlanetPoints(c, P, camL, nNear, H);
            nPl += KCPlanets.Update(nearId, nNear, nCat, camL, P, H, cb, CB_NEARPOS, CB_NEARCOL, nNear + nPl, 96);   // procedural planets' points

            if (nNear + nPl > 0) KCR.KCR_Draw(pNear, -1, 0, nNear + nPl, KCR.TOPO_POINTS, KCR.BLEND_ADD, cb, cb.Length * 4, -1, -1, -1, -1, KCR.TARGET_HDR);
            nNearPub = nNear;
            if (nNear > 0)
            {
                int id = nearId[0]; nearest = PathOf(id); nearestD = nearD[0]; nearestKey = KeyOf(id);
                if (nearestD < 1 && id != KCCatalog.SolIndex) KCPlanets.Seen(nearestKey, KCPlanets.DataOf(nearestKey, NameOf(id), AbsMagOf(id), TeffOf(id), KindOf(id), id >= KCMulti.BASE, nearest));
            }
            if (nNear > 0) KCStarSurface.Record(MR, P, camL, spriteScale, nearId, nNear, nCat);
            KCPlanets.Draw(MR, P, camL, 1f);
            if (bloomOn) KCR.KCR_Bloom(BloomThreshold, BloomLumaLimit);                 // bloom from the finished HDR layer
            KCLensFlare.BloomDynamicRange = BloomLumaLimit; KCLensFlare.Record(c, MR, P, camL, nearId, nNear, solFade);
            tone[0] = 1f; tone[1] = Exposure; tone[2] = bloomOn ? BloomStrength : 0f; tone[3] = 0;
            tone[4] = Brightness - 1f; tone[5] = Contrast; tone[6] = Saturation; tone[7] = 1f / Mathf.Max(0.01f, Gamma);
            KCR.KCR_Draw(pTone, -1, 0, 3, KCR.TOPO_TRIS, KCR.BLEND_SCREEN, tone, 32, KCR.TEX_HDR, bloomOn ? -3 : -1, -1, -1, KCR.TARGET_CAMERA);
            KCPlanets.Finish(MR, P);                                                    // planets and rings, as KSP itself would show them
            int slot = KCR.KCR_EndFrame(); given++;

            cmd.Clear();
            cmd.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
            cmd.IssuePluginEventAndData(eventFunc, 0x5E01, (IntPtr)slot);

            if (framesLogged < 3 || (framesLogged < 1000 && Time.frameCount % 600 == 0))
            {
                framesLogged++;
                Debug.Log("[KerbalCosmos.Stars] frame: camera " + dist.ToString("0.######", CultureInfo.InvariantCulture) + " pc from Sol, " + nCat + " catalog + " + nProc +
                          " procedural + " + nNear + " near stars, coef " + coef.ToString("0.0", CultureInfo.InvariantCulture) + ", visible to V " + VisibleLimit.ToString("0.0", CultureInfo.InvariantCulture) +
                          ", sky fade E " + E.ToString("0.00", CultureInfo.InvariantCulture) + ", " + c.pixelWidth + "x" + c.pixelHeight + " fov " + fov.ToString("0.0", CultureInfo.InvariantCulture) +
                          ", rendered " + KCR.KCR_FramesRendered() + (KCR.LastError().Length > 0 ? ", native: " + KCR.LastError() : ""));
            }
        }

        static void AddNear(int id, Vector3d camL, double within, ref int n)
        {
            double x, y, z; StarPos(id, out x, out y, out z); double d = Math.Sqrt((x - camL.x) * (x - camL.x) + (y - camL.y) * (y - camL.y) + (z - camL.z) * (z - camL.z)); if (!(d < within) || (n == MAX_NEAR && d >= nearD[MAX_NEAR - 1])) return;
            int k = n < MAX_NEAR ? n++ : MAX_NEAR - 1; while (k > 0 && nearD[k - 1] > d) { nearD[k] = nearD[k - 1]; nearId[k] = nearId[k - 1]; k--; } nearD[k] = d; nearId[k] = id;
        }
        static readonly int[] split = new int[16]; static int nSplit;
        /// <summary>The near set of the last frame (catalog ids, nCat + procedural, KCMulti.BASE + component).</summary>
        public static int NearCount { get { return nNearPub; } }
        public static int NearId(int k) { return nearId[k]; }
        public static bool IsSplit(int star) { for (int k = 0; k < nSplit; k++) if (split[k] == star) return true; return false; }
        static int nNearPub;
        /// <summary>Star position in equatorial pc relative to the frame origin (KCCam.OriginPc): precise near the camera.</summary>
        public static Vector3d FrameO;
        public static void StarPos(int id, out double x, out double y, out double z)
        {
            Vector3d O = StarField.Origin(), a, b;
            if (id >= KCMulti.BASE) { KCMulti.Pos(id - KCMulti.BASE, out x, out y, out z); x -= O.x; y -= O.y; z -= O.z; return; }
            if (id < nCat) { a = KCTime.StarNow(id); b = Vector3d.zero; }
            else if (id == BOUND) { KCPlanets.Sys s = KCProxies.Bound; a = s != null ? s.starOrigin : Vector3d.zero; b = s != null ? s.starLocal : Vector3d.zero; }      // (kept ones: by their path)
            else PathOf(id).At(KCTime.Years, out a, out b);
            x = (a.x - O.x) + b.x; y = (a.y - O.y) + b.y; z = (a.z - O.z) + b.z;
        }
        // ================================================================ which star is under the cursor
        /// <summary>The star nearest to a ray from the camera (score: lower is better; inside a disc always wins). px: radians a
        /// pixel, reach: how far off a point still counts. Everything is where it is drawn this moment.</summary>
        public static int PickStar(Vector3d ray, double px, double reach, bool noSol, ref double score)
        {
            if (!ok) return -1; Vector3d O = StarField.Origin(), camL = StarField.CameraLocal(); double cos2 = Math.Cos(Math.Min(1.2, reach * 3)); cos2 *= cos2; int best = -1; double years = KCTime.Years;
            KCTime.Motion h = KCTime.HomeNow; Vector3d c = h.Back(O + camL), r = h.Back(ray);
            if (VisIdx != null)
            {
                float[] e = KCTime.CatalogEpi(); var X = KCCatalog.X; var Y = KCCatalog.Y; var Z = KCCatalog.Z; Vector3d ex = h.g.ex, ey = h.g.ey, ez = h.g.ez;
                for (int k = 0; k < VisN; k++)
                {
                    int i = VisIdx[k]; double x = X[i] - c.x, y = Y[i] - c.y, z = Z[i] - c.z;
                    if (!h.still)
                    {
                        double ec = e[4 * i], es = e[4 * i + 1], u = h.A * (ec * h.ck - es * h.sk), v = -h.A * (es * h.ck + ec * h.sk), w = h.Az * (e[4 * i + 2] * h.cz - e[4 * i + 3] * h.sz);
                        x += ex.x * u + ey.x * v + ez.x * w; y += ex.y * u + ey.y * v + ez.y * w; z += ex.z * u + ey.z * v + ez.z * w;
                    }
                    double dot = x * r.x + y * r.y + z * r.z, d2 = x * x + y * y + z * z; if (dot <= 0 || dot * dot < cos2 * d2) continue;
                    if ((i == KCCatalog.SolIndex && noSol) || IsSplit(i)) continue;
                    if (Score(i, Math.Sqrt(d2), dot, px, reach, ref score)) best = i;
                }
            }
            ProcStars.StarSet S = ProcStars.Cur; var eye = new Vector3d[KCTime.STREAMS];
            foreach (ProcStars.Part pt in S.parts)
            {
                KCTime.Motion m = pt.h.home ? h : KCTime.At(pt.h.g, years); Vector3d O0, l0; KCTime.ToBase(m, O, camL, out O0, out l0); l0 += O0 - pt.O; r = m.Back(ray);
                for (int q = 0; q < eye.Length; q++) eye[q] = l0 - KCTime.Stream(m, q);
                for (int p = pt.first, n = Math.Min(pt.first + pt.n, nProc); p < n; p++)
                {
                    Vector3d a = eye[S.stream[p]]; double x = S.x[p] - a.x, y = S.y[p] - a.y, z = S.z[p] - a.z, dot = x * r.x + y * r.y + z * r.z, d2 = x * x + y * y + z * z;
                    if (dot <= 0 || dot * dot < cos2 * d2) continue;
                    if (Score(nCat + p, Math.Sqrt(d2), dot, px, reach, ref score)) best = nCat + p;
                }
            }
            // components of multiple stars nearby, and stars only a saved game knows
            for (int k = 0; k < nNearPub; k++)
            {
                int id = nearId[k]; if (id < KEPT) continue;
                double x, y, z; StarPos(id, out x, out y, out z); x -= camL.x; y -= camL.y; z -= camL.z; double dot = x * ray.x + y * ray.y + z * ray.z, d2 = x * x + y * y + z * z;
                if (dot <= 0 || dot * dot < cos2 * d2) continue;
                if (Score(id, Math.Sqrt(d2), dot, px, reach, ref score)) best = id;
            }
            return best;
        }
        static bool Score(int id, double d, double dot, double px, double reach, ref double best)
        {
            if (!(d > 0)) return false; double ang = Math.Acos(Math.Min(1, dot / d)), angR = Math.Atan(RadiusOf(id) / (d * KCCatalog.PC)), m = AbsMagOf(id) + 5 * Math.Log10(d / 10), s;
            if (m > seenLimit + 0.3 && ang > angR) return false;
            if (ang <= angR) s = -5e5 + m; else if (ang - angR <= reach) 
            // what the eye sees there: a star is as big as its glow, and within it the nearest to the cursor counts, hardly the brighter one
            // (a bright star half a finger away took the click from the one under the mouse)
            { double off = (ang - angR) / px, glow = Math.Max(0.5, Math.Min(5, 0.7 * (6 - m))); s = 2 * Math.Max(0, off - glow) + 0.35 * Math.Min(off, glow) + 0.3 * m; } else return false;
            if (s >= best) return false; best = s; return true;
        }

        /// <summary>Near-set ids of stars that only a saved game knows: the bound system's when no table has it (BOUND), and those
        /// of the systems craft wait in (KEPT + place in KCProxies.Kept).</summary>
        public const int BOUND = KCMulti.BASE - 1, MAX_KEPT = 16, KEPT = BOUND - MAX_KEPT;
        static KCPlanets.Sys SysOf(int id) { return id == BOUND ? KCProxies.Bound : id >= KEPT && id < BOUND && id - KEPT < KCProxies.Kept.Count ? KCProxies.Kept[id - KEPT] : null; }
        /// <summary>How a star of the near set moves (kept by whoever follows it: ids of procedural stars change with every set).</summary>
        public static KCTime.Path PathOf(int id)
        {
            if (id >= KCMulti.BASE) return KCTime.Path.Comp(id - KCMulti.BASE);
            if (id < nCat) return KCTime.Path.Star(id);
            if (id >= KEPT) { KCPlanets.Sys s = SysOf(id); return id == BOUND ? KCProxies.BoundPath : s != null ? s.path : new KCTime.Path { star = -1, comp = -1, stream = -1 }; } return ProcStars.PathOf(id - nCat);
        }
        static KCTime.Path nearest; static double nearestD; static long nearestKey;
        /// <summary>The star nearest to the camera (last frame), within the near radius.</summary>
        public static bool NearestStar(out KCTime.Path p, out double d) { long k; return NearestStar(out p, out d, out k); }
        public static bool NearestStar(out KCTime.Path p, out double d, out long key) { p = nearest; key = nearestKey; d = nNearPub > 0 ? nearestD : double.MaxValue; return nNearPub > 0 && p.ok; }
        /// <summary>A star's stable number: saves, planets and names hang on it.</summary>
        public static long KeyOf(int id)
        {
            if (id >= KCMulti.BASE) return (2L << 56) | (long)(id - KCMulti.BASE);
            if (id < nCat) return id;
            if (id >= KEPT) { KCPlanets.Sys s = SysOf(id); return s != null ? s.key : -1; }
            return (1L << 56) ^ ProcStars.Cur.id[id - nCat];
        }
        // the star field has this star: a catalog star, a component of a multiple star that is drawn split, or one of the set
        static bool BoundInTables(KCPlanets.Sys s) { return s.key < (1L << 56) || setHasBound; }
        public static string NameOf(int id)
        {
            if (id >= KCMulti.BASE) return KCMulti.Name(id - KCMulti.BASE);
            if (id < nCat) return KCCatalog.Display(KCCatalog.StarName(id));
            if (id >= KEPT) { KCPlanets.Sys s = SysOf(id); return s != null ? s.starName : "?"; }
            return ProcStars.Name(ProcStars.Cur.id[id - nCat]);
        }
        public static double TeffOf(int id)
        {
            if (id >= KCMulti.BASE) return KCMulti.Teff(id - KCMulti.BASE);
            if (id < nCat) return KCCatalog.Teff[id] > 0 ? KCCatalog.Teff[id] : 5772;
            if (id >= KEPT) { KCPlanets.Sys s = SysOf(id); return s != null ? s.teff : 5772; }
            float t = ProcStars.Cur.teff[id - nCat]; return t > 0 ? t : 5772;
        }
        public static double AbsMagOf(int id)
        {
            if (id >= KCMulti.BASE) return KCMulti.AbsMag(id - KCMulti.BASE);
            if (id < nCat) return KCCatalog.AbsMag[id];
            if (id >= KEPT) { KCPlanets.Sys s = SysOf(id); return s != null ? 4.83 - 2.5 * Math.Log10(Math.Max(1e-9, s.Lv)) : 4.83; }
            return ProcStars.Cur.m[id - nCat];
        }
        /// <summary>Radius, metres.</summary>
        public static double RadiusOf(int id)
        {
            if (id >= KCMulti.BASE) return KCMulti.Radius(id - KCMulti.BASE);
            if (id < nCat) return KCCatalog.StarRadius(id);
            return ProcStars.Radius((float)AbsMagOf(id), (float)TeffOf(id));
        }
        /// <summary>Mass, Suns (from the light where no table has it).</summary>
        public static double MassOf(int id)
        {
            double m = id >= KCMulti.BASE ? KCMulti.MassSol(id - KCMulti.BASE) : id < nCat ? KCCatalog.MassSol[id] : id >= KEPT && SysOf(id) != null ? SysOf(id).massSol : 0;
            return m > 0 ? m : Math.Pow(Math.Pow(10, 0.4 * (4.83 - AbsMagOf(id))), 1 / 3.5);
        }
        /// <summary>2 white dwarf, 3 brown dwarf, 4 neutron star, 5 black hole, else an ordinary star.</summary>
        public static int KindOf(int id) { return id >= KCMulti.BASE ? KCMulti.Kind(id - KCMulti.BASE) : id < nCat ? KCCatalog.Kind[id] : 1; }
        public static void StarLookPublic(int id, out float L, out Color32 c) { StarLook(id, out L, out c); }
        static void StarLook(int id, out float L, out Color32 c)
        {
            int kind = KindOf(id); L = kind == 5 || (kind == 4 && id >= KCMulti.BASE) ? 0f : Lum((float)AbsMagOf(id));
            c = kind == 4 && id < nCat ? new Color32(255, 255, 255, 255) : StarColor((float)TeffOf(id));
        }

        // as the camera turned: it is used only while the camera is inside an atmosphere (day sky), otherwise E = 1
        // A sunlit planet that fills the view, or a sun in it, closes the eye: fewer stars beside them, all of them again when one looks
        // away or stands on the night side. At most 2.2 magnitudes, so the sky never goes out
        public static bool EyeAdaptation = true;
        static float Glare()
        {
            if (cam == null || FlightGlobals.Bodies == null) return 1f; Vector3d w; if (KCCam.Active) { if (!KCCam.TryGetWorldPos(out w)) return 1f; } else w = KCCam.StockViewWorld();
            Vector3d fw = cam.transform.forward; double half = 0.5 * cam.fieldOfView * Mathf.Deg2Rad, m = 0; half = Math.Atan(Math.Tan(half) * Math.Sqrt(Math.Max(0.1, cam.aspect)));
            foreach (CelestialBody b in FlightGlobals.Bodies)
            {
                if (b == null || !(b.Radius > 0)) continue; Vector3d r = b.position - w; double d = r.magnitude; if (d > 600 * b.Radius) continue; double a = Math.Asin(Math.Min(1, b.Radius / d)), off = Math.Acos(Math.Max(-1, Math.Min(1, Vector3d.Dot(r, fw) / d)));
                double seen = Math.Max(0, Math.Min(1, (half + a - off) / (2 * Math.Min(half, a)))); if (seen <= 0) continue; double size = Math.Min(1, a / half); size *= size;
                if (KCSuns.StarBodyOf(b) == b) { m += 1.2 * seen + 2 * size * seen; continue; }                                                              // a star
                Vector3d sun = KCSuns.DirToStar(b, b.position); double lit = d <= b.Radius * 1.02 ? Math.Max(0, -Vector3d.Dot(sun, r) / d) : 0.5 - 0.5 * Vector3d.Dot(sun, r) / d; m += 2.6 * size * seen * lit;
            }
            return (float)Math.Pow(10, -0.4 * Math.Min(2.2, m));
        }
        /// <summary>How much of the sky's light comes through (1: space, 0: bright day).</summary>
        public static float Fade { get { return eSmooth; } }
        /// <summary>What air leaves of a nebula on top of that: from the ground the eye sees next to nothing of their faint colours.</summary>
        public static float Nebula { get { return nebula * eSmooth; } }
        static float nebula = 1f, airNow;
        static float eSmooth = 1f; static int eFrame = -1;
        static float SkyFade()
        {
            if (Time.frameCount == eFrame) return eSmooth;
            eFrame = Time.frameCount;
            // lagged: stars came out seconds after full dark)
            float target = 1f; airNow = 0;
            try
            {
                Vector3d w; bool have = false;
                GameScenes sc = HighLogic.LoadedScene;
                if ((sc != GameScenes.FLIGHT && sc != GameScenes.SPACECENTER) || KCMap.Eye) have = false;             // menu, loading, tracking station, the galaxy map
                else if (KCCam.Active) have = KCCam.KspDrawsBound && KCCam.TryGetWorldPos(out w) && (target = AtmoFade(w)) >= 0;
                else if (HighLogic.LoadedSceneIsFlight && MapView.MapIsEnabled) have = false;
                else if (HighLogic.LoadedSceneIsFlight && FlightCamera.fetch != null) have = (target = AtmoFade(FlightCamera.fetch.mainCamera.transform.position)) >= 0;
                else if (Camera.main != null) have = (target = AtmoFade(Camera.main.transform.position)) >= 0;
                if (!have) target = 1f;
                if (EyeAdaptation && sc == GameScenes.FLIGHT && !KCMap.Eye && KCCam.KspDrawsBound) target *= Glare();
            }
            catch { target = eSmooth; }
            nebula = Mathf.Lerp(nebula, 1f - 0.78f * airNow, 1f - Mathf.Exp(-Time.unscaledDeltaTime / 0.5f)); eSmooth = Mathf.Lerp(eSmooth, target, 1f - Mathf.Exp(-Time.unscaledDeltaTime / 0.25f));
            if (Mathf.Abs(eSmooth - target) < 0.002f) eSmooth = target;
            return eSmooth;
        }
        // once Free camera has parked the scaled scene past 100 AU); before, the Sun vanished between the two
        // smoothed over 0.4 s (it switched abruptly at ~3 AU)
        static float solSmooth = 0f; static int solFrame = -1;
        static float SolFade()
        {
            if (Time.frameCount == solFrame) return solSmooth;
            solFrame = Time.frameCount;
            float target;
            Vector3d w;
            if (KCCam.FarSky || KCMap.Deep) target = 1f;
            else if (!KCCam.Active || Planetarium.fetch == null || Planetarium.fetch.Sun == null || !KCCam.TryGetWorldPos(out w)) target = 0f;
            else
            {
                double d = (w - Planetarium.fetch.Sun.position).magnitude;
                double pxAng = Mathf.Max(1f, cam != null ? cam.fieldOfView : 60f) * Mathf.Deg2Rad / Math.Max(1, cam != null ? cam.pixelHeight : Screen.height);
                float rpx = (float)(Planetarium.fetch.Sun.Radius / Math.Max(1.0, d) / pxAng);
                float u = Mathf.Clamp01((4f - rpx) / 3f); target = u * u * (3f - 2f * u);
            }
            solSmooth = Mathf.Lerp(solSmooth, target, 1f - Mathf.Exp(-Time.unscaledDeltaTime / 0.4f));
            if (Mathf.Abs(solSmooth - target) < 0.002f) solSmooth = target;
            return solSmooth;
        }
        // How much of the stars' light the air leaves (1 = as in space), or -1 outside every atmosphere. Two things: the air
        // dims them a little (more in thick air), and the lit sky drowns them. The sky's light depends on the height of the
        // body's OWN star and on how much air is overhead (pressure over gravity, 1 = Earth at sea level), so a night on any
        // planet is a night, a thin Martian sky keeps the brightest stars by day, and under Venus' clouds there are none.
        static float AtmoFade(Vector3d world)
        {
            if (FlightGlobals.Bodies == null || Planetarium.fetch == null || Planetarium.fetch.Sun == null) return -1;
            CelestialBody body = null;
            foreach (CelestialBody b in FlightGlobals.Bodies)
                if (b != null && b.atmosphere && (world - b.position).magnitude < b.Radius + b.atmosphereDepth) { body = b; break; }
            if (body == null) return -1;
            Vector3d up = (world - body.position).normalized;
            double elev = Math.Asin(Math.Max(-1, Math.Min(1, Vector3d.Dot(up, KCSuns.DirToStar(body, world))))) * 180.0 / Math.PI;
            double alt = Math.Max(0, (world - body.position).magnitude - body.Radius);
            double q = Math.Max(0, body.GetPressure(alt)) / 101.325 / Math.Max(0.02, body.GeeASL);
            // seen from high up the Sun sets later: the horizon lies below the horizontal
            elev += Math.Acos(Math.Min(1, body.Radius / (body.Radius + alt))) * 180.0 / Math.PI;
            airNow = (float)(1 - Math.Exp(-1.6 * q));
            // a clear night at sea level takes half a magnitude (it was over two: next to nothing was left of the Milky Way). Scatterer's
            // sky dims what is behind it by itself, most at the horizon: not twice
            double ext = KCAir.Scatterer ? 0 : 0.5 * (1 - Math.Exp(-1.6 * q)) / 0.798 + 0.12 * Math.Max(0, q - 2);
            double e = elev >= 0 ? 11 + 0.1 * elev : elev <= -18 ? 0 : 11 * Math.Pow((elev + 18) / 18, 1.5);
            double sky = elev <= -18 ? 0 : 2.5 * Math.Log10(1 + Math.Pow(10, 0.4 * e) * (1 - Math.Exp(-0.3 * q)) / 0.2592);
            return (float)Math.Pow(10, -0.4 * (ext + sky)) * (1f - Closed(body, world));
        }
        // Under a closed deck, or inside a cloud, there are no stars at all: the brightest shone through the last hundredth that a cloud lets by
        static float closed; static float closedNext;
        static float Closed(CelestialBody b, Vector3d world)
        {
            if (KCVisuals.CloudCover == null) return 0; if (Time.unscaledTime < closedNext) return closed; closedNext = Time.unscaledTime + 0.2f; float c = 0; try { c = KCVisuals.CloudCover(b, world); } catch (Exception) { KCVisuals.CloudCover = null; } c = Mathf.Max(c, KCVisuals.Under(b, (world - b.position).magnitude - b.Radius)); return closed = c * c * (3 - 2 * c);
        }
        static bool InAtmosphere(Vector3d world)
        {
            if (FlightGlobals.Bodies == null) return true;
            foreach (CelestialBody b in FlightGlobals.Bodies)
                if (b != null && b.atmosphere && (world - b.position).magnitude < b.Radius + b.atmosphereDepth) return true;
            return false;
        }

        static void SetExcl(int k, int id) { cb[CB_EXCL + k] = id; }
        static void V4(int o, float x, float y, float z, float w) { cb[o] = x; cb[o + 1] = y; cb[o + 2] = z; cb[o + 3] = w; }
        static void Mat(int o, Matrix4x4 m)
        {
            for (int r = 0; r < 4; r++) for (int k = 0; k < 4; k++) cb[o + r * 4 + k] = m[r, k];
        }
    }
}
