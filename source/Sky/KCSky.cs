// KerbalCosmos.Sky: keeps other mods and KSP itself from working on the sky behind the star renderer's back.
//  * Distant Object Enhancement's "dynamic sky dimming" off: the star renderer does the sky's brightness itself.
//  * Parallax copies the galaxy cube's children into an array of six faces: our host object is taken off the cube meanwhile
//    (a seventh child threw an exception and broke Parallax's reflections in the menu).
//  * KSP's own fade of the sky near the Sun's glare off (the cube only shows where the star renderer cannot run).
using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace KerbalCosmos
{
    [KSPAddon(KSPAddon.Startup.Instantly, true)]
    public class KCSky : MonoBehaviour
    {
        public static readonly string[] Faces = { "XP", "XN", "YP", "YN", "ZP", "ZN" };
        void Awake()
        {
            DontDestroyOnLoad(this);
            try
            {
                var harmony = new Harmony("KerbalCosmos.Sky");
                Type sc = AccessTools.TypeByName("Parallax.Scaled_System.SkyboxControl"); MethodInfo ex = sc != null ? AccessTools.Method(sc, "ExtractSkyboxFrom") : null;
                if (ex != null) harmony.Patch(ex, prefix: new HarmonyMethod(typeof(KCSky), "ParallaxPrefix"), finalizer: new HarmonyMethod(typeof(KCSky), "ParallaxFinalizer"));
                Type doe = AccessTools.TypeByName("DistantObject.Settings");
                if (doe != null)
                {
                    MethodInfo commit = AccessTools.Method(doe, "Commit"), load = AccessTools.Method(doe, "Load", Type.EmptyTypes);
                    if (commit != null) harmony.Patch(commit, prefix: new HarmonyMethod(typeof(KCSky), "DoeNoDimming"));
                    if (load != null) harmony.Patch(load, postfix: new HarmonyMethod(typeof(KCSky), "DoeNoDimming"));
                }
                Debug.Log("[KerbalCosmos.Sky] ready" + (ex != null ? ", Parallax" : "") + (doe != null ? ", Distant Object Enhancement" : ""));
            }
            catch (Exception e) { Debug.LogError("[KerbalCosmos.Sky] patch FAILED: " + e); }
        }

        static Transform parked, parkedParent;
        public static void ParallaxPrefix(GameObject skybox)
        {
            parked = null; parkedParent = null; Transform t = skybox != null ? skybox.transform.Find("KerbalCosmos.StarField") : null;
            if (t != null) { parked = t; parkedParent = skybox.transform; t.SetParent(null, false); }
        }
        public static Exception ParallaxFinalizer(Exception __exception)
        {
            if (parked != null && parkedParent != null)
            {
                parked.SetParent(parkedParent, false); parked.localPosition = Vector3.zero; parked.localRotation = Quaternion.identity; parked.localScale = Vector3.one;
            }
            parked = null; parkedParent = null; return __exception;
        }
        public static void DoeNoDimming(object __instance)
        {
            try
            {
                object sb = AccessTools.Field(__instance.GetType(), "SkyboxBrightness").GetValue(__instance); FieldInfo f = AccessTools.Field(sb.GetType(), "changeSkybox");
                if ((bool)f.GetValue(sb)) f.SetValue(sb, false);
            }
            catch (Exception e) { Debug.Log("[KerbalCosmos.Sky] Distant Object Enhancement: " + e.Message); }
        }
    }
}
