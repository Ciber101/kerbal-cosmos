// KerbalCosmos.Clouds v2.1 (2026-12-23) : the link to the cloud mod (EVE), for its free and its volumetric version
// v2.1: - the layers of one of our planets are put on one a frame (each builds noise, curves and rain in the frame it
//         appears) and then fade in together over two seconds: nothing pops up any more,
//       - what the cloud mod forgets to free when a planet is left (noise volumes, materials) is freed,
//       - its light inside the clouds settles in half a second after arriving, a camera cut or a jump of the clock (it took
//         ten: clouds stayed black or lit from the old side),
//       - works with the free version too (no volumetric types, no per planet loading there: that part is done here).
// v2.0: - one body's clouds can be replaced without a full reload of every planet's (BodyClouds.Set; the full reload froze
//         the game for more than a second every time a system appeared),
//       - every cloud layer, its shadows and its light volume are lit by the star its planet belongs to (BodyClouds.Lights;
//         EVE takes the home Sun once, at load),
//       - coverage questions on the CPU (rain on the window, snow, sound) use the generated weather maps directly.
// v1.2: CPU coverage sampling of non-readable textures. EVE samples cloud coverage on the CPU
//       (CloudsRaymarchedVolume.SampleCoverage: ambient sound at the camera, rain droplets / snow particles at the
//       vessel, lightning, wet surfaces). Utils.CubemapWrapper.Sample / TextureWrapper.Sample call GetPixelBilinear,
//       which throws on GameDatabase textures (not readable). Earth's coverage map is the RSSVE EarthClouds cubemap
//       (GameDatabase, 6 x 8192 DXT1): every frame the camera or craft was inside Earth's cloud shell threw
//       (1274 'EarthCloudsXn is not readable' exceptions in one session) and Earth weather never saw any coverage.
//       Fix: prefixes sample a readable proxy (GPU blit + ReadPixels, <= 2048 px, built once per texture on first
//       use). GPU rendering keeps the full-resolution textures; readable textures take the original path.
// v1.1: also guards EVE CityLights.LocalCityComponent.OnPreCull (null sun light / material NRE flood,
//       hundreds per session): re-resolves the sun light (Kopernicus replaces the stock Sun) or skips.
// Harmony prefix on EVE Atmosphere.CelestialBodyCloudsHandler.LoadBody.
// EVE 3.1.2 rule: if a body has ANY layerRaymarchedVolumeV5 object, every non-V5 object for that
// body is skipped (so legacy fallback layers do not double up). Two problems with it for us:
//  (a) objects that are NOT fallbacks (auroras, gas-giant band layers) are also dropped;
//  (b) the flag is only set in AddConfigNode, never from the node passed to the constructor,
//      so the gate depends on config load order.
// This prefix recomputes "has V5" from all nodes and additionally loads any object carrying
// `kcKeepWithV5 = true`. Bodies with no keep-flagged objects behave exactly like stock EVE.
// It also logs one line per body listing what loaded and what was skipped.
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using Atmosphere;
using HarmonyLib;
using UnityEngine;

// only loaded where EVE is installed (its dlls have no version of their own: 0.0)
[assembly: KSPAssemblyDependency("Atmosphere", 0, 0)]
[assembly: KSPAssemblyDependency("Utils", 0, 0)]
[assembly: KSPAssemblyDependency("EVEManager", 0, 0)]

namespace KerbalCosmos
{
    [KSPAddon(KSPAddon.Startup.Instantly, true)]
    public class CloudsBootstrap : MonoBehaviour
    {
        static Harmony harmony; static int patched;
        // every patch by itself: one that finds nothing to patch leaves the cloud mod as it is there
        static void Patch(string what, Type t, string method, Type with, string prefix, string postfix, params Type[] args)
        {
            try
            {
                MethodInfo m = t == null ? null : args.Length > 0 ? AccessTools.Method(t, method, args) : AccessTools.Method(t, method); if (m == null) { Debug.Log("[KerbalCosmos.Clouds] this version has no " + what); return; }
                harmony.Patch(m, prefix != null ? new HarmonyMethod(with, prefix) : null, postfix != null ? new HarmonyMethod(with, postfix) : null); patched++;
            }
            catch (Exception e) { Debug.LogWarning("[KerbalCosmos.Clouds] " + what + ": " + e.Message); }
        }
        private void Start()
        {
            try
            {
                harmony = new Harmony("KerbalCosmos.Clouds"); Assembly eve = typeof(CloudsObject).Assembly;
                Patch("loading per planet", eve.GetType("Atmosphere.CelestialBodyCloudsHandler"), "LoadBody", typeof(LoadBodyPatch), "Prefix", null);
                Patch("work after loading", typeof(CloudsManager), "PostApplyConfigNodes", typeof(LoadBodyPatch), "PostPrefix", null);
                Patch("volumetric layers", eve.GetType("Atmosphere.CloudsRaymarchedVolume"), "Remove", typeof(FreePatch), "Prefix", "Postfix");
                Type cam = eve.GetType("Atmosphere.DeferredRaymarchedVolumetricCloudsRenderer"), lv = eve.GetType("Atmosphere.LightVolume");
                Patch("clean up of its cameras", cam, "Cleanup", typeof(FreePatch), "CleanupPrefix", null);
                Patch("light volume", lv, "Update", typeof(LightPatch), "UpdatePrefix", null); Patch("light volume blending", lv, "BlendNewAmbientRaysWithCompute", typeof(LightPatch), "BlendPrefix", null); if (lv != null) Patch("light volume blending", lv, "BlendNewAmbientRaysWithMaterial", typeof(LightPatch), "BlendPrefix", null);
                Patch("reuse of the last picture", eve.GetType("Atmosphere.CloudsRaymarchedVolume"), "UpdatePos", typeof(SpinPatch), "Prefix", null);
                Patch("city lights", AccessTools.TypeByName("CityLights.LocalCityComponent"), "OnPreCull", typeof(CityPreCullPatch), "Prefix", null);
                Patch("cube map questions", typeof(Utils.CubemapWrapper), "Sample", typeof(ReadableSamplePatch), "CubePrefix", null, typeof(Vector3));
                Patch("map questions", typeof(Utils.TextureWrapper), "Sample", typeof(ReadableSamplePatch), "TexPrefix", null, typeof(Vector3));
                if (BodyClouds.Ready) { KCVisuals.SetBodyClouds = BodyClouds.Set; KCVisuals.AddCloudConfig = BodyClouds.AddConfig; KCVisuals.SwapCloudMaps = BodyClouds.Swap; KCVisuals.CloudCover = BodyClouds.Cover; KCSuns.CloudLights = BodyClouds.Lights; }
                else Debug.LogWarning("[KerbalCosmos.Clouds] this version of the cloud mod is built differently: no clouds on procedural planets");
                Debug.Log("[KerbalCosmos.Clouds] v2.1 patched methods: " + patched + " of 11" + (BodyClouds.Volumetric ? " (volumetric version)" : " (flat clouds)"));
            }
            catch (Exception e) { Debug.LogError("[KerbalCosmos.Clouds] patch FAILED: " + e); }
        }
    }

    // One body's clouds at a time, and the right sun for each. Types the free version does not have are looked up by name.
    public static class BodyClouds
    {
        const BindingFlags ALL = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.FlattenHierarchy;
        static readonly Assembly eve = typeof(CloudsObject).Assembly;
        static readonly Type tVol = eve.GetType("Atmosphere.CloudsRaymarchedVolume"), tHan = eve.GetType("Atmosphere.CelestialBodyCloudsHandler"), tFade = eve.GetType("Atmosphere.TimeFadeMode");
        static readonly FieldInfo fInst = typeof(EVEManager.GenericEVEManager<CloudsObject>).GetField("instance", ALL);
        static readonly FieldInfo fHandlers = typeof(CloudsManager).GetField("celestialBodyCloudsHandlers", ALL);
        static readonly MethodInfo mPost = typeof(CloudsManager).GetMethod("PostApplyConfigNodes", ALL);
        static readonly MethodInfo mUnload = tHan != null ? tHan.GetMethod("UnloadBody", ALL) : null;
        static readonly FieldInfo fLoaded = F(tHan, "isLoaded"), fNear = F(tHan, "loadDistance"), fFar = F(tHan, "unloadDistance"), fHanBody = F(tHan, "celestialBody");
        static readonly FieldInfo fBody = F(typeof(CloudsObject), "celestialBody"), fName = F(typeof(CloudsObject), "body"), fL2 = F(typeof(CloudsObject), "layer2D"), fLV = F(typeof(CloudsObject), "layerRaymarchedVolumeV5") ?? F(typeof(CloudsObject), "layerRaymarchedVolume"), fTime = F(typeof(CloudsObject), "timeSettings");
        static readonly FieldInfo fVolSun = F(tVol, "sunlight"), fFlatSun = F(typeof(Clouds2D), "Sunlight"), fScaled = F(typeof(Clouds2D), "isScaled") ?? F(typeof(Clouds2D), "scaled");
        static readonly MethodInfo mFade2 = typeof(Clouds2D).GetMethod("SetTimeFade", ALL), mFadeV = tVol != null ? tVol.GetMethod("SetTimeFade", ALL) : null;
        static readonly Type tLV = eve.GetType("Atmosphere.LightVolume"), tSh = eve.GetType("Atmosphere.ScreenSpaceShadowsManager"), tShR = eve.GetType("Atmosphere.ScreenSpaceShadowsRenderer");
        static readonly FieldInfo fLVi = F(tLV, "instance"), fLVs = F(tLV, "sunlight");
        static readonly FieldInfo fShi = F(tSh, "instance"), fShs = F(tSh, "sunLight"), fShIva = F(tSh, "ivaLight"), fShc = F(tSh, "cameraToShadowsRenderer"), fShl = F(tShR, "light");
        static FieldInfo F(Type t, string n) { return t != null ? t.GetField(n, ALL) : null; }
        static bool Handled { get { return fHandlers != null && mUnload != null && fLoaded != null && fNear != null && fFar != null && fHanBody != null; } }
        public static bool Ready { get { return fInst != null && fName != null; } }
        public static bool Volumetric { get { return tVol != null; } }
        // (the free version has the list but no question for it: a call of GetObjectList failed there, and with it all clouds of other planets)
        static readonly FieldInfo fObjects = typeof(EVEManager.GenericEVEManager<CloudsObject>).GetField("ObjectList", ALL); static readonly List<CloudsObject> none = new List<CloudsObject>();
        public static IList<CloudsObject> Objects { get { return (fObjects != null ? fObjects.GetValue(null) as List<CloudsObject> : null) ?? none; } }

        /// <summary>Replaces a body's cloud layers (none: removes them). near: planet radii at which they appear.</summary>
        public static bool Set(CelestialBody cb, List<ConfigNode> nodes, double near)
        {
            var mgr = fInst.GetValue(null) as CloudsManager; if (mgr == null || cb == null) return false;
            if (!Handled) return Direct.Set(cb, nodes, near);
            var hs = fHandlers.GetValue(mgr) as System.Collections.IList; if (hs == null) return false;
            bool had = false;
            for (int i = hs.Count - 1; i >= 0; i--)
            {
                object h = hs[i]; if (h == null || (CelestialBody)fHanBody.GetValue(h) != cb) continue;
                if ((bool)fLoaded.GetValue(h) || LoadBodyPatch.Forget(h)) { mUnload.Invoke(h, new object[] { Objects }); had = true; }
                hs.RemoveAt(i);
            }
            if (nodes != null && nodes.Count > 0)
            {
                object h = Activator.CreateInstance(tHan, new object[] { cb, new List<ConfigNode>(nodes) });
                fNear.SetValue(h, near * cb.Radius); fFar.SetValue(h, 1.6 * near * cb.Radius); hs.Add(h);
            }
            if (had) Post(mgr);
            return true;
        }
        static readonly MethodInfo mCover = tVol != null ? tVol.GetMethod("SampleCoverage", ALL) : null; static readonly PropertyInfo pIn = tVol != null ? tVol.GetProperty("InnerSphereRadius", ALL) : null, pOut = tVol != null ? tVol.GetProperty("OuterSphereRadius", ALL) : null;
        /// <summary>How closed the sky over a place is by the solid clouds above it or around it: 0 clear, 1 overcast. From the maps on the processor.</summary>
        public static float Cover(CelestialBody cb, Vector3d world)
        {
            if (mCover == null || pIn == null || pOut == null || cb == null) return 0; Vector3d up = world - cb.position; double r = up.magnitude; if (r < 1) return 0; up /= r; Vector3d e = Vector3d.Cross(up, Math.Abs(up.y) < 0.9 ? new Vector3d(0, 1, 0) : new Vector3d(1, 0, 0)).normalized, n = Vector3d.Cross(up, e); float open = 1;
            foreach (CloudsObject o in Objects)
            {
                object v = o != null && (fBody.GetValue(o) as CelestialBody) == cb && fLV != null ? fLV.GetValue(o) : null; if (v == null) continue; string nm = (o.ToString() ?? "") + (fLayer != null ? fLayer.GetValue(o) : ""); if (nm.EndsWith("-rain") || nm.EndsWith("-snow")) continue;
                double lo = Convert.ToDouble(pIn.GetValue(v, null)), hi = Convert.ToDouble(pOut.GetValue(v, null)); if (r >= hi || hi <= lo) continue; double from = Math.Max(lo, r); float sum = 0;
                for (int k = 0; k < 5; k++)
                {
                    Vector3d side = k == 0 ? Vector3d.zero : (k < 3 ? e : n) * ((k & 1) == 0 ? 1.0 : -1.0) * (hi - r); float best = 0;
                    for (int q = 0; q < 4; q++) { ask[0] = (Vector3)(cb.position + (up * r + side).normalized * (from + (hi - from) * (0.12 + 0.25 * q))); ask[2] = true; best = Math.Max(best, (float)mCover.Invoke(v, ask)); }
                    sum += Mathf.Clamp01((best - 0.3f) / 0.25f);
                }
                open *= 1 - 0.2f * sum * Mathf.Clamp01(1.6f * (float)((hi - from) / (hi - lo)));
            }
            return 1 - open;
        }
        static readonly object[] ask = new object[3]; static readonly FieldInfo fLayer = F(typeof(CloudsObject), "name");
        public static void Post(CloudsManager mgr) { if (mPost != null) mPost.Invoke(mgr, null); }

        /// <summary>One more set of rain, snow or lightning settings (kind = the cloud mod's node name); replaces one of the same name.</summary>
        public static bool AddConfig(string kind, ConfigNode node)
        {
            Type t = eve.GetType(kind == "EVE_LIGHTNING_CONFIG" ? "Atmosphere.LightningConfig" : kind == "EVE_PARTICLE_FIELD_CONFIG" ? "Atmosphere.ParticleFieldConfig" : "?"); if (t == null) return false;
            var list = typeof(EVEManager.GenericEVEManager<>).MakeGenericType(t).GetField("ObjectList", ALL).GetValue(null) as System.Collections.IList; PropertyInfo nm = t.GetProperty("Name", ALL); MethodInfo load = t.GetMethod("LoadConfigNode", ALL), apply = t.GetMethod("Apply", ALL); if (list == null || nm == null || load == null) return false;
            string name = node.GetValue("name"); for (int i = list.Count - 1; i >= 0; i--) if ((string)nm.GetValue(list[i], null) == name) list.RemoveAt(i);
            object o = Activator.CreateInstance(t, true); load.Invoke(o, new object[] { node }); if (apply != null) apply.Invoke(o, null); list.Add(o); return true;
        }

        static readonly FieldInfo fWrapTex = F(typeof(Utils.TextureWrapper), "textureValue");
        /// <summary>New maps for old in everything that draws a body's clouds: the materials and the cloud mod's own notes of its textures.</summary>
        public static void Swap(CelestialBody cb, List<Texture2D> old, List<Texture2D> now)
        {
            foreach (CloudsObject o in Objects)
            {
                if (o == null || (string)fName.GetValue(o) != cb.name) continue; object vo = fLV != null ? fLV.GetValue(o) : null; Texture2D cov = New(vo, "coverageMap", old, now), typ = New(vo, "cloudTypeMap", old, now);
                foreach (object part in new[] { F(typeof(CloudsObject), "settings") != null ? F(typeof(CloudsObject), "settings").GetValue(o) : null, fL2 != null ? fL2.GetValue(o) : null, vo })
                    for (Type t = part != null ? part.GetType() : null; t != null && t != typeof(object); t = t.BaseType)
                        foreach (FieldInfo fi in t.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                        {
                            if (fi.FieldType == typeof(Material)) Swap(fi.GetValue(part) as Material, old, now, cov, typ);
                            else if (fi.FieldType == typeof(Projector)) { var p = fi.GetValue(part) as Projector; if (p != null) Swap(p.material, old, now, null, null); }
                            else if (fi.FieldType == typeof(Utils.TextureWrapper) && fWrapTex != null) { object w = fi.GetValue(part); int k = w != null ? old.IndexOf(fWrapTex.GetValue(w) as Texture2D) : -1; if (k >= 0) fWrapTex.SetValue(w, now[k]); }
                        }
            }
        }
        static Texture2D New(object vo, string field, List<Texture2D> old, List<Texture2D> now) { FieldInfo f = vo != null ? F(tVol, field) : null; object w = f != null ? f.GetValue(vo) : null; int k = w != null && fWrapTex != null ? old.IndexOf(fWrapTex.GetValue(w) as Texture2D) : -1; return k >= 0 ? now[k] : null; }
        static readonly List<string> props = new List<string>();
        // (the volumetric shader does not declare its textures, so a material does not tell what it has: those two go in by name)
        static void Swap(Material m, List<Texture2D> old, List<Texture2D> now, Texture2D cov, Texture2D typ)
        {
            if (m == null) return; if (cov != null) m.SetTexture("CloudCoverage", cov); if (typ != null) m.SetTexture("CloudType", typ);
            props.Clear(); m.GetTexturePropertyNames(props); foreach (string s in props) { var t = m.GetTexture(s) as Texture2D; int k = t != null ? old.IndexOf(t) : -1; if (k >= 0) m.SetTexture(s, now[k]); }
        }

        // ---- fading in
        static readonly Dictionary<CelestialBody, float> fades = new Dictionary<CelestialBody, float>();
        static Fader fader; static readonly List<CelestialBody> keys = new List<CelestialBody>();
        class Fader : MonoBehaviour { void LateUpdate() { FadeTick(); } }
        /// <summary>Layers of this body are invisible from now on until FadeIn.</summary>
        public static void Hide(CelestialBody cb) { if (mFade2 == null && mFadeV == null) return; fades[cb] = -1f; if (fader == null) { var go = new GameObject("KerbalCosmos cloud fader"); UnityEngine.Object.DontDestroyOnLoad(go); fader = go.AddComponent<Fader>(); } FadeTick(); }
        public static void FadeIn(CelestialBody cb) { if (fades.ContainsKey(cb)) fades[cb] = 0f; }
        static void FadeTick()
        {
            if (fades.Count == 0) return; keys.Clear(); keys.AddRange(fades.Keys); object mode = tFade != null ? Enum.Parse(tFade, "Density") : null; if (mode == null) { fades.Clear(); return; }
            foreach (CelestialBody cb in keys)
            {
                float f = fades[cb]; if (f >= 0f) { f += Mathf.Min(0.1f, Time.unscaledDeltaTime) / 2f; fades[cb] = f; } if (cb == null || f >= 1f) fades.Remove(cb); if (cb == null) continue;
                float v = Mathf.Clamp01(f); v = v * v * (3f - 2f * v); object[] a = { v, mode };
                foreach (CloudsObject o in Objects)
                {
                    if (o == null || (string)fName.GetValue(o) != cb.name || (fTime != null && fTime.GetValue(o) != null)) continue;
                    try { object l2 = fL2 != null ? fL2.GetValue(o) : null, vo = fLV != null ? fLV.GetValue(o) : null; if (l2 != null && mFade2 != null) mFade2.Invoke(l2, a); if (vo != null && mFadeV != null) mFadeV.Invoke(vo, a); }
                    catch (Exception) { }                                                         // a layer that is just being taken off
                }
            }
        }

        static readonly Dictionary<CelestialBody, Light> local = new Dictionary<CelestialBody, Light>(), scaled = new Dictionary<CelestialBody, Light>();
        static Light Of(CelestialBody star, bool sc)
        {
            if (star == null) return null; Dictionary<CelestialBody, Light> d = sc ? scaled : local; Light l;
            if (d.TryGetValue(star, out l) && l != null) return l;
            l = sc ? KCSuns.ScaledLight(star) : KCSuns.LocalLight(star); d[star] = l; return l;
        }
        /// <summary>Called twice a second and when the craft's star changes.</summary>
        public static void Lights()
        {
            if (!Handled) Direct.Tick();
            IList<CloudsObject> list = Objects;
            if (list != null)
                foreach (CloudsObject o in list)
                {
                    if (o == null) continue; CelestialBody star = KCSuns.StarBodyOf(fBody != null ? fBody.GetValue(o) as CelestialBody : null); if (star == null) continue;
                    object v = fLV != null ? fLV.GetValue(o) : null; Light l = Of(star, false);
                    if (v != null && fVolSun != null && l != null && (Light)fVolSun.GetValue(v) != l) fVolSun.SetValue(v, l);
                    object f = fL2 != null ? fL2.GetValue(o) : null;
                    if (f != null && fFlatSun != null) { Light w = Of(star, fScaled != null && (bool)fScaled.GetValue(f)) ?? l; if (w != null && (Light)fFlatSun.GetValue(f) != w) fFlatSun.SetValue(f, w); }
                }
            // the light volume and the shadows on the ground belong to the planet the craft is at
            CelestialBody at = FlightGlobals.ActiveVessel != null ? FlightGlobals.ActiveVessel.mainBody : FlightGlobals.currentMainBody;
            Light sun = Of(KCSuns.StarBodyOf(at), false); if (sun == null) return;
            object lv = fLVi != null ? fLVi.GetValue(null) : null; if (lv != null && fLVs != null && (Light)fLVs.GetValue(lv) != sun) fLVs.SetValue(lv, sun);
            var sh = fShi != null ? fShi.GetValue(null) as UnityEngine.Object : null; if (sh == null || fShs == null) return;
            if ((Light)fShs.GetValue(sh) != sun) fShs.SetValue(sh, sun);
            Light iva = fShIva != null ? fShIva.GetValue(sh) as Light : null; var rs = fShc != null ? fShc.GetValue(sh) as System.Collections.IDictionary : null;
            if (rs != null && fShl != null) foreach (object r in rs.Values) { var ro = r as UnityEngine.Object; if (ro == null) continue; var was = fShl.GetValue(r) as Light; if (was != sun && (iva == null || was != iva)) fShl.SetValue(r, sun); }
        }

        // The free version puts every planet's clouds on at once and has no loading by distance: the same by hand.
        static class Direct
        {
            class Body { public List<ConfigNode> nodes; public double near; public bool on; }
            static readonly Dictionary<CelestialBody, Body> all = new Dictionary<CelestialBody, Body>(); static readonly MethodInfo mLoad = typeof(CloudsObject).GetMethod("LoadConfigNode", ALL), mApply = typeof(CloudsObject).GetMethod("Apply", ALL, null, Type.EmptyTypes, null), mRemove = typeof(CloudsObject).GetMethod("Remove", ALL, null, Type.EmptyTypes, null);
            public static bool Set(CelestialBody cb, List<ConfigNode> nodes, double near)
            {
                if (mLoad == null || mApply == null || mRemove == null || Objects == null) return true; Body b; if (all.TryGetValue(cb, out b) && b.on) Off(cb, b); all.Remove(cb);
                if (nodes != null && nodes.Count > 0) all[cb] = new Body { nodes = nodes, near = near }; Tick(); return true;
            }
            public static void Tick()
            {
                Vector3d eye; if (all.Count == 0 || !KCCloudMaps.Eye(out eye)) return;
                foreach (var kv in all) { if (kv.Key == null) continue; double d = (kv.Key.position - eye).magnitude / kv.Key.Radius; if (!kv.Value.on && d < kv.Value.near) { On(kv.Key, kv.Value); return; } if (kv.Value.on && d > 1.6 * kv.Value.near) { Off(kv.Key, kv.Value); return; } }
            }
            static void On(CelestialBody cb, Body b)
            {
                b.on = true; Hide(cb);
                foreach (ConfigNode n in b.nodes) try { var go = new GameObject("CloudsManager"); var o = go.AddComponent<CloudsObject>(); go.transform.parent = cb.bodyTransform; mLoad.Invoke(o, new object[] { n }); Objects.Add(o); mApply.Invoke(o, null); }
                    catch (Exception e) { Debug.LogWarning("[KerbalCosmos.Clouds] layer " + n.GetValue("name") + ": " + (e.InnerException ?? e).Message); }
                FadeIn(cb); Post(fInst.GetValue(null) as CloudsManager);
            }
            static void Off(CelestialBody cb, Body b)
            {
                b.on = false; IList<CloudsObject> l = Objects;
                for (int i = l.Count - 1; i >= 0; i--) { CloudsObject o = l[i]; if (o == null || (string)fName.GetValue(o) != cb.name) continue; try { mRemove.Invoke(o, null); } catch (Exception) { } GameObject go = o.gameObject; go.transform.parent = null; UnityEngine.Object.DestroyImmediate(o); UnityEngine.Object.DestroyImmediate(go); l.RemoveAt(i); }
                Post(fInst.GetValue(null) as CloudsManager);
            }
        }
    }

    public static class LoadBodyPatch
    {
        private static readonly Type tHan = typeof(CloudsObject).Assembly.GetType("Atmosphere.CelestialBodyCloudsHandler");
        private static readonly FieldInfo fNodes = tHan != null ? AccessTools.Field(tHan, "configNodes") : null, fBody = tHan != null ? AccessTools.Field(tHan, "celestialBody") : null, fLoaded = tHan != null ? AccessTools.Field(tHan, "isLoaded") : null, fHasV5 = tHan != null ? AccessTools.Field(tHan, "hasRaymarchedVolumetrics") : null;
        private static readonly MethodInfo mApply = tHan != null ? AccessTools.Method(tHan, "ApplyConfigNode") : null;
        private static readonly HashSet<string> reported = new HashSet<string>();
        // our planets' layers go on one a frame: how many this one has already
        private static readonly Dictionary<object, int> step = new Dictionary<object, int>(); private static bool partial;
        public static bool Forget(object handler) { return step.Remove(handler); }

        private static bool Keep(ConfigNode n)
        {
            string v = n.GetValue("kcKeepWithV5");
            return v != null && v.Trim().Equals("true", StringComparison.OrdinalIgnoreCase);
        }
        /// <summary>The cloud mod tells everybody about new clouds after each piece (Scatterer then looks at every layer of every planet): only after the last.</summary>
        public static bool PostPrefix() { if (!partial) return true; partial = false; return false; }

        public static bool Prefix(object __instance, List<CloudsObject> objectList)
        {
            if (fNodes == null || fBody == null || fLoaded == null || mApply == null) return true;
            try
            {
                var nodes = (List<ConfigNode>)fNodes.GetValue(__instance);
                var body = (CelestialBody)fBody.GetValue(__instance); bool ours = nodes.Count > 0 && (nodes[0].GetValue("name") ?? "").StartsWith("KC-"); int from = 0, to = nodes.Count;
                if (ours) { step.TryGetValue(__instance, out from); to = Math.Min(nodes.Count, from + 1); if (from == 0) BodyClouds.Hide(body); }
                bool anyV5 = false;
                foreach (ConfigNode n in nodes) { if (n.HasNode("layerRaymarchedVolumeV5")) { anyV5 = true; break; } }
                if (fHasV5 != null) fHasV5.SetValue(__instance, anyV5);
                StringBuilder loaded = new StringBuilder(), skipped = new StringBuilder();
                for (int i = from; i < to; i++)
                {
                    ConfigNode n = nodes[i]; string nm = n.GetValue("name") ?? "?";
                    if (!anyV5 || n.HasNode("layerRaymarchedVolumeV5") || Keep(n))
                    {
                        try { mApply.Invoke(__instance, new object[] { n, objectList }); loaded.Append(nm).Append(", "); }
                        catch (Exception ex)
                        {
                            Exception inner = ex.InnerException ?? ex;
                            Debug.LogError("Unable to parse config node:\n" + n + "\nException:\n" + inner);
                            loaded.Append(nm).Append("(FAILED), ");
                        }
                    }
                    else skipped.Append(nm).Append(", ");
                }
                if (to < nodes.Count) { step[__instance] = to; partial = true; return false; }
                step.Remove(__instance); fLoaded.SetValue(__instance, true); if (ours) { BodyClouds.FadeIn(body); BodyClouds.Lights(); }
                if (ours || reported.Add(body.name)) Debug.Log("[KerbalCosmos.Clouds] " + body.bodyName + (ours ? ": clouds on, " + nodes.Count + " layers" : " V5=" + anyV5 + " loaded: " + loaded + " skipped: " + skipped));
                return false;
            }
            catch (Exception e)
            {
                Debug.LogError("[KerbalCosmos.Clouds] prefix error, falling back to EVE: " + e);
                return true;
            }
        }
    }

    // What the cloud mod leaves behind when the clouds of a planet are taken off: per layer two noise volumes (7 MB) and its
    // materials, again at every planet visited. And its cameras' clean up stumbled over one that had never drawn.
    public static class FreePatch
    {
        static readonly Type tVol = typeof(CloudsObject).Assembly.GetType("Atmosphere.CloudsRaymarchedVolume"), tCam = typeof(CloudsObject).Assembly.GetType("Atmosphere.DeferredRaymarchedVolumetricCloudsRenderer");
        static readonly FieldInfo fBase = Get(tVol, "baseNoiseRT"), fCurl = Get(tVol, "curlNoiseRT"), fMat = Get(tVol, "raymarchedCloudMaterial"), fRef = Get(tVol, "reflectionProbeRaymarchedCloudMaterial"), fBuf = Get(tCam, "commandBuffer"), fOn = Get(tCam, "renderingEnabled"), fInit = Get(tCam, "isInitialized");
        static readonly MethodInfo mRelease = tCam != null ? AccessTools.Method(tCam, "ReleaseRenderTextures") : null;
        static FieldInfo Get(Type t, string n) { return t != null ? AccessTools.Field(t, n) : null; }
        public static void Prefix(object __instance, out UnityEngine.Object[] __state)
        {
            __state = null; try { __state = new[] { fBase, fCurl, fMat, fRef }.Select(__instance); } catch (Exception) { }
        }
        static UnityEngine.Object[] Select(this FieldInfo[] fs, object o) { var r = new UnityEngine.Object[fs.Length]; for (int i = 0; i < fs.Length; i++) r[i] = fs[i] != null ? fs[i].GetValue(o) as UnityEngine.Object : null; return r; }
        public static void Postfix(UnityEngine.Object[] __state)
        {
            if (__state == null) return; foreach (UnityEngine.Object o in __state) { if (o == null) continue; var rt = o as RenderTexture; if (rt != null) rt.Release(); UnityEngine.Object.Destroy(o); }
        }
        public static bool CleanupPrefix(object __instance)
        {
            try
            {
                if (fBuf == null || fBuf.GetValue(__instance) != null) return true;
                if (mRelease != null) mRelease.Invoke(__instance, null); if (fOn != null) fOn.SetValue(__instance, false); if (fInit != null) fInit.SetValue(__instance, false); return false;
            }
            catch (Exception) { return false; }
        }
    }

    // Volumetric clouds are drawn a ninth at a time; the rest comes from the last picture, moved to where it belongs now. The
    // cloud mod counts in the camera and the wind there, but not that the planet itself turns, which it does in the world
    // whenever the craft is above the rotating frame: in time warp up there the clouds left trails.
    public static class SpinPatch
    {
        static readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, Last> last = new System.Runtime.CompilerServices.ConditionalWeakTable<object, Last>();
        class Last { public Quaternion q; public int frame; }
        public static void Prefix(object __instance, Matrix4x4 World2Planet, ref Matrix4x4 inWorldOppositeFrameDeltaRotationMatrix)
        {
            try
            {
                Last l = last.GetOrCreateValue(__instance); Quaternion q = Quaternion.LookRotation(World2Planet.GetRow(2), World2Planet.GetRow(1)); int f = l.frame; l.frame = Time.frameCount; Quaternion p = l.q; l.q = q;       // the planet's axes in the world
                if (f < Time.frameCount - 2 || (p.x == q.x && p.y == q.y && p.z == q.z && p.w == q.w)) return;
                Vector3 c = World2Planet.inverse.MultiplyPoint3x4(Vector3.zero);
                inWorldOppositeFrameDeltaRotationMatrix = Matrix4x4.Translate(c) * Matrix4x4.Rotate(p * Quaternion.Inverse(q)) * Matrix4x4.Translate(-c) * inWorldOppositeFrameDeltaRotationMatrix;
            }
            catch (Exception) { }
        }
    }

    // The light inside volumetric clouds lives in a volume round the camera that is worked out a slice a frame and mixed with
    // what was there, 7 % at a time: about ten seconds until it is right. That is good while flying along, and bad after a jump
    // (another planet, a craft put elsewhere, a clock turned forward): the clouds stay black or lit from where the sun was.
    // After a jump the first rounds count fully (a running mean), so it is right after half a second.
    public static class LightPatch
    {
        static Transform planet; static Vector3 dir, sun; static int fresh, frame; static float slices = 32, perFrame = 1;
        static readonly Type tLV = typeof(CloudsObject).Assembly.GetType("Atmosphere.LightVolume"); static readonly FieldInfo fSun = tLV != null ? AccessTools.Field(tLV, "sunlight") : null, fN = tLV != null ? AccessTools.Field(tLV, "volumeSlices") : null, fK = tLV != null ? AccessTools.Field(tLV, "ambientLightSlicesToUpdateEveryFrame") : null;
        public static void UpdatePrefix(object __instance, Vector3 cameraPosition, Transform planetTransform, ref float innerCloudsRadius, float outerCloudsRadius)
        {
            try
            {
                if (planetTransform == null) return; Deeper(planetTransform, ref innerCloudsRadius, outerCloudsRadius); if (frame == Time.frameCount) return; bool gap = Time.frameCount - frame > 60; frame = Time.frameCount; Light l = fSun != null ? fSun.GetValue(__instance) as Light : null;
                Vector3 d = planetTransform.InverseTransformDirection((cameraPosition - planetTransform.position).normalized), s = l != null ? planetTransform.InverseTransformDirection(-l.transform.forward) : sun;
                bool jump = planetTransform != planet || Vector3.Dot(d, dir) < 0.9994f; if (jump || gap) fresh = 0; else if (Vector3.Dot(s, sun) < 0.985f) fresh = Math.Min(fresh, (int)(slices / perFrame)); else { fresh++; dir = d; return; }       // 2 degrees of place in one frame, 10 degrees of sun
                planet = planetTransform; dir = d; sun = s; if (fN != null) slices = Math.Max(1, (int)fN.GetValue(__instance)); if (fK != null) perFrame = Math.Max(1, (int)fK.GetValue(__instance));
            }
            catch (Exception) { }
        }
        // The shadow of the clouds on the ground: from a place below the lowest cloud the cloud mod goes along the star's light up to the foot of that volume and
        // looks there how much light is left. A planet three times as large as Earth is too large for its numbers (they step by two metres): some places came out
        // just below the foot, outside the volume, and counted as lit. Under a closed deck the ground was strewn with bright dots in moving lines. So on our
        // planets the volume reaches down below the lowest ground, and no place has to go anywhere.
        static Transform deepOf; static float deep; static float deepAt;
        static void Deeper(Transform t, ref float inner, float outer)
        {
            if (t != deepOf || Time.unscaledTime > deepAt)
            {
                deepOf = t; deepAt = Time.unscaledTime + 5; deep = 0; CelestialBody b = null; foreach (CelestialBody q in FlightGlobals.Bodies) if (q != null && q.transform == t) { b = q; break; }
                if (b != null && b.pqsController != null && (KCCam.IsProxy(b) || b.Radius > 8.3e6)) deep = (float)((b.ocean ? b.Radius : b.pqsController.radiusMin) - 30);
            }
            if (deep > 0 && deep < inner && inner - deep < 2 * (outer - inner)) inner = deep;
        }
        public static void BlendPrefix(ref float ambientBlendFactor) { float round = fresh * perFrame / slices; if (round < 14f) ambientBlendFactor = Mathf.Max(ambientBlendFactor, 1f / (1f + Mathf.Floor(round))); }
    }

    // CPU sampling through readable proxies (see v1.2 header)
    public static class ReadableSamplePatch
    {
        private delegate Vector2 UVFace(Utils.CubemapWrapper w, Vector3 v, out CubemapFace face);
        private static readonly FieldInfo fCube = AccessTools.Field(typeof(Utils.CubemapWrapper), "cubemap");
        private static readonly FieldInfo fList = AccessTools.Field(typeof(Utils.CubemapWrapper), "texList");
        private static readonly FieldInfo fCfg = AccessTools.Field(typeof(Utils.CubemapWrapper), "cubemapWrapperConfig"); private static FieldInfo fCfgType;
        private static readonly FieldInfo fTex = AccessTools.Field(typeof(Utils.TextureWrapper), "textureValue");
        private static readonly UVFace uvFace = MakeUVFace();
        private static readonly Dictionary<Texture2D, Texture2D> proxies = new Dictionary<Texture2D, Texture2D>();
        private const int PROXY_MAX = 2048;

        private static UVFace MakeUVFace()
        {
            MethodInfo mi = AccessTools.Method(typeof(Utils.CubemapWrapper), "GetCubeMapUVAndFaceTosample");
            try { return mi != null ? (UVFace)Delegate.CreateDelegate(typeof(UVFace), mi) : null; }
            catch (Exception e) { Debug.LogError("[KerbalCosmos.Clouds] cubemap UV delegate failed: " + e.Message); return null; }
        }

        private static Texture2D Proxy(Texture2D src)
        {
            Texture2D p;
            if (proxies.TryGetValue(src, out p) && p != null) return p;
            float s = Mathf.Min(1f, (float)PROXY_MAX / Mathf.Max(src.width, src.height));
            int w = Mathf.Max(1, Mathf.RoundToInt(src.width * s)), h = Mathf.Max(1, Mathf.RoundToInt(src.height * s));
            RenderTexture rt = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Default);
            RenderTexture prev = RenderTexture.active;
            Graphics.Blit(src, rt);
            RenderTexture.active = rt;
            p = new Texture2D(w, h, TextureFormat.RGBA32, false);
            p.ReadPixels(new Rect(0, 0, w, h), 0, 0, false);
            p.Apply(false, false);
            RenderTexture.active = prev;
            RenderTexture.ReleaseTemporary(rt);
            p.wrapMode = src.wrapMode; p.filterMode = FilterMode.Bilinear; p.name = src.name + "(KC readable proxy)";
            proxies[src] = p;
            Debug.Log("[KerbalCosmos.Clouds] readable proxy " + w + "x" + h + " built for CPU coverage sampling of '" + src.name + "' (" + src.width + "x" + src.height + " " + src.format + ")");
            return p;
        }

        public static bool CubePrefix(Utils.CubemapWrapper __instance, Vector3 normalizedSphereVector, ref Color __result)
        {
            try
            {
                if (uvFace == null || fCube == null || fList == null || fCfg == null) return true;
                if ((Cubemap)fCube.GetValue(__instance) != null) return true;
                object cfg = fCfg.GetValue(__instance); if (cfg == null) return true;             // (a type the free version does not have)
                if (fCfgType == null) fCfgType = AccessTools.Field(cfg.GetType(), "type"); if (fCfgType == null || (Utils.TextureTypeEnum)fCfgType.GetValue(cfg) == Utils.TextureTypeEnum.RGB2_CubeMap) return true;
                var list = (Texture2D[])fList.GetValue(__instance); if (list == null) return true;
                CubemapFace face;
                Vector2 uv = uvFace(__instance, normalizedSphereVector, out face);
                Texture2D t = list[(int)face];
                if (t == null || t.isReadable) return true;
                __result = Proxy(t).GetPixelBilinear(uv.x, uv.y);
                return false;
            }
            catch (Exception) { return true; }
        }

        public static bool TexPrefix(Utils.TextureWrapper __instance, Vector3 normalizedSphereVector, ref Color __result)
        {
            try
            {
                if (fTex == null) return true;
                Texture2D t = (Texture2D)fTex.GetValue(__instance);
                if (t == null) return true;                                      // cubemaps
                float own = KCCloudMaps.Sample(t, 0.5f + 1f / (2f * Mathf.PI) * Mathf.Atan2(normalizedSphereVector.x, normalizedSphereVector.z), Mathf.Acos(Mathf.Clamp(normalizedSphereVector.y, -1f, 1f)) / Mathf.PI);
                if (own >= 0f) { __result = new Color(own, own, own, own); return false; }
                if (t.isReadable) return true;                                   // readable textures: original path
                Vector2 uv;                                                       // EVE GetEquirectangularUV
                uv.y = Mathf.Acos(normalizedSphereVector.y) / Mathf.PI;
                uv.x = 0.5f + 1f / (2f * Mathf.PI) * Mathf.Atan2(normalizedSphereVector.x, normalizedSphereVector.z);
                Color c = Proxy(t).GetPixelBilinear(uv.x, uv.y);
                if ((__instance.Type & Utils.TextureTypeEnum.AlphaMapMask) > (Utils.TextureTypeEnum)0)
                {
                    float a = c.r;
                    switch (__instance.AlphaMask)
                    {
                        case Utils.AlphaMaskEnum.ALPHAMAP_G: a = c.g; break;
                        case Utils.AlphaMaskEnum.ALPHAMAP_B: a = c.b; break;
                        case Utils.AlphaMaskEnum.ALPHAMAP_A: a = c.a; break;
                    }
                    c = new Color(a, a, a, a);
                }
                __result = c;
                return false;
            }
            catch (Exception) { return true; }
        }
    }

    public static class CityPreCullPatch
    {
        private static FieldInfo fMat, fLight;
        private static bool warned;

        public static bool Prefix(object __instance)
        {
            try
            {
                if (fMat == null) { fMat = AccessTools.Field(__instance.GetType(), "cityMat"); fLight = AccessTools.Field(__instance.GetType(), "sunLight"); }
                if (fMat == null || fLight == null) return true;
                if ((Material)fMat.GetValue(__instance) == null) return false;
                Light l = (Light)fLight.GetValue(__instance);
                if (l != null) return true;
                l = ResolveSunLight();
                if (l == null) return false;
                fLight.SetValue(__instance, l);
                if (!warned) { warned = true; Debug.Log("[KerbalCosmos.Clouds] CityLights sun light re-resolved to '" + l.name + "'"); }
                return true;
            }
            catch (Exception) { return false; }
        }

        private static Light ResolveSunLight()
        {
            if (Sun.Instance != null)
            {
                Light l = Sun.Instance.GetComponent<Light>();
                if (l == null) l = Sun.Instance.GetComponentInChildren<Light>();
                if (l != null) return l;
            }
            Light best = null;
            foreach (Light l in UnityEngine.Object.FindObjectsOfType<Light>())
            {
                if (l.type != LightType.Directional || !l.isActiveAndEnabled) continue;
                if (best == null || l.intensity > best.intensity) best = l;
            }
            return best;
        }
    }
}
