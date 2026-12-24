// KerbalCosmos: no black patches, no black or white screen.
// Scatterer keeps its light shafts, EVE its clouds and Deferred its reflections from one frame to the next. One broken number in such a memory
// (it is not wiped when it is made, and the first frames after a change of scene or a jump leave some too) is passed on to its neighbours in every
// frame after it: a black patch with square edges grows over the sky, reflections carry it to the buildings, and the glow of TUFX spreads it
// over the whole screen, which stays black (or white) until the next change of scene. So these pictures are swept after every frame, and what a
// camera has drawn is swept before the glow is made from it. Only the broken points are touched.
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;

namespace KerbalCosmos
{
    [KSPAddon(KSPAddon.Startup.Instantly, true)]
    public class KCBroken : MonoBehaviour
    {
        const int MOST = 32, SLOTS = 8; readonly List<RenderTexture> all = new List<RenderTexture>(); readonly IntPtr[] slot = new IntPtr[SLOTS]; IntPtr bound; int next, prog = -1, at; bool tried; float nextList; GameScenes scene = GameScenes.LOADING; float since; CommandBuffer sweep, cams; readonly HashSet<Camera> on = new HashSet<Camera>();
        public static int Watched;
        void Start() { DontDestroyOnLoad(this); StartCoroutine(Sweeping()); }

        bool Ready()
        {
            if (tried) return prog >= 0; if (KCR.KCR_CreateProgram == null) return false; tried = true;
            try
            {
                string f = Path.Combine(KSPUtil.ApplicationRootPath, "GameData/KerbalCosmos/PluginData/Shaders/kc_clean.hlsl"); if (!File.Exists(f)) return false; string src = File.ReadAllText(f); prog = KCR.KCR_CreateProgram("kc_clean", src, "", 0); if (prog < 0 && KCR.LastError().Contains("not initialised")) { tried = false; return false; } int hard = KCR.KCR_CreateProgram("kc_clean_all", "#define ENDLESS 1\n" + src, "", 0); if (hard < 0) prog = -1; if (prog < 0) { Debug.LogWarning("[KerbalCosmos.Broken] " + KCR.LastError()); return false; }
                int size = 8 + MOST * 8; for (int i = 0; i < SLOTS; i++) slot[i] = Marshal.AllocHGlobal(size); bound = Marshal.AllocHGlobal(size); Marshal.WriteInt32(bound, 0, hard); Marshal.WriteInt32(bound, 4, 0);
                sweep = new CommandBuffer { name = "KerbalCosmos sweep" }; cams = new CommandBuffer { name = "KerbalCosmos sweep of the picture" }; cams.IssuePluginEventAndData(KCR.KCR_GetRenderEventAndDataFunc(), 0x5E03, bound);
                // the shafts' own picture, before anything is drawn with it
                Type t = AccessTools.TypeByName("Scatterer.RaymarchedGodraysRenderer"); var m = t != null ? AccessTools.Method(t, "OnPreRender") : null; shafts = t != null ? AccessTools.Field(t, "godraysCommandBuffer") : null; theBound = bound;
                if (m != null && shafts != null) { shaftOf = shafts.FieldType.GetMethod("get_Item"); if (shaftOf != null) new Harmony("KerbalCosmos.Broken").Patch(m, postfix: new HarmonyMethod(typeof(KCBroken), "AfterShafts")); }
            }
            catch (Exception e) { prog = -1; Debug.LogWarning("[KerbalCosmos.Broken] " + e); }
            return prog >= 0;
        }
        static System.Reflection.FieldInfo shafts; static System.Reflection.MethodInfo shaftOf; static IntPtr theBound; static int shaftSize = -1; static readonly object[] no = { false }, yes = { true };
        public static void AfterShafts(object __instance)
        {
            try { object two = shafts.GetValue(__instance); foreach (object[] k in new[] { no, yes }) { var b = shaftOf.Invoke(two, k) as CommandBuffer; if (b == null || b.sizeInBytes == 0 || b.sizeInBytes == shaftSize) continue; b.IssuePluginEventAndData(KCR.KCR_GetRenderEventAndDataFunc(), 0x5E03, theBound); shaftSize = b.sizeInBytes; } } catch (Exception) { }
        }
        static bool Part(int whole, int part) { if (part < 40) return false; for (int k = 1; k <= 8; k++) if (Math.Abs(part - whole / (double)k) <= 1.01) return true; return false; }
        static bool Kept(RenderTextureFormat f) { return f == RenderTextureFormat.ARGBHalf || f == RenderTextureFormat.ARGBFloat || f == RenderTextureFormat.RGB111110Float || f == RenderTextureFormat.RFloat || f == RenderTextureFormat.RHalf || f == RenderTextureFormat.RGHalf || f == RenderTextureFormat.RGFloat || f == RenderTextureFormat.DefaultHDR; }
        static bool Scene(GameScenes s) { return s == GameScenes.FLIGHT || s == GameScenes.SPACECENTER || s == GameScenes.TRACKSTATION || s == GameScenes.MAINMENU; }

        void List()
        {
            nextList = Time.unscaledTime + (Time.unscaledTime - since < 8 ? 0.5f : 3f); all.Clear(); int W = Screen.width, H = Screen.height;
            foreach (RenderTexture r in Resources.FindObjectsOfTypeAll<RenderTexture>())
                if (r != null && r.IsCreated() && r.dimension == TextureDimension.Tex2D && r.antiAliasing <= 1 && Kept(r.format) && Part(W, r.width) && Part(H, r.height) && !r.name.StartsWith("TempBuffer") && !r.name.StartsWith("GrabPass") && !r.name.StartsWith("ImageEffects")) all.Add(r);
            Watched = all.Count; on.RemoveWhere(c => c == null);
            foreach (Camera c in Camera.allCameras) if (c.allowHDR && !on.Contains(c) && (c.name == "GalaxyCamera" || c.name.StartsWith("Camera ") || c.name.StartsWith("Reflection Probes"))) { c.AddCommandBuffer(CameraEvent.AfterForwardAlpha, cams); on.Add(c); }
        }
        IEnumerator Sweeping()
        {
            var end = new WaitForEndOfFrame();
            while (true)
            {
                yield return end; GameScenes s = HighLogic.LoadedScene; if (s != scene) { scene = s; since = Time.unscaledTime; nextList = 0; all.Clear(); } if (!Scene(s) || !Ready()) continue;
                try
                {
                    if (Time.unscaledTime >= nextList) List(); if (all.Count == 0) continue; int n = 0; IntPtr p = slot[next = (next + 1) % SLOTS]; int W = Screen.width;
                    // small ones after every frame, of the full size a few at a time
                    for (int i = 0; i < all.Count && n < MOST - 6; i++) { RenderTexture r = all[i]; if (r != null && r.IsCreated() && r.width < 0.7 * W) Marshal.WriteIntPtr(p, 8 + 8 * n++, r.GetNativeTexturePtr()); }
                    for (int i = 0, big = 0; i < all.Count && big < 5; i++) { if (++at >= all.Count) at = 0; RenderTexture r = all[at]; if (r == null || !r.IsCreated() || r.width < 0.7 * W) continue; big++; Marshal.WriteIntPtr(p, 8 + 8 * n++, r.GetNativeTexturePtr()); }
                    Marshal.WriteInt32(p, 0, prog); Marshal.WriteInt32(p, 4, n); if (n == 0) continue; sweep.Clear(); sweep.IssuePluginEventAndData(KCR.KCR_GetRenderEventAndDataFunc(), 0x5E03, p); Graphics.ExecuteCommandBuffer(sweep);
                }
                catch (Exception e) { Debug.LogWarning("[KerbalCosmos.Broken] " + e); yield break; }
            }
        }
    }
}
