// KerbalCosmos.MenuFix v3.2 (2026-10-20)
// v3.2: also patches Scatterer.Utils.GetMainMenuObject(CelestialBody), which matches celestialBody.name
//       (= display name "Earth") and silently drops the menu atmosphere when that fails.
// v3.1: internal name = CelestialBody.transform.name (CelestialBody.name returns bodyName = display name).
// Why v3: v1/v2 used method-level [HarmonyPatch] only; Harmony 2.2.1 PatchAll skips classes
// without a class-level attribute, so the postfix NEVER ran (proof: EVE logged
// "Cannot Find to apply to main Menu!" with no DIAG line). v3 patches explicitly and logs
// the real result.
// What it does:
//  1. Postfix on EVE Utils.Tools.GetMainMenuObject(name): when EVE asks for a display name
//     ("Earth") that the Kopernicus menu clone does not carry (it is named after the
//     CelestialBody transform, "Kerbin" under RSS), retry with the internal name and fall back
//     to scanning MainMenu.envLogic.areas (active objects preferred).
//  2. MainMenu addon: waits for Kopernicus MainMenuFixer's clone, then re-runs EVE's
//     ApplyToMainMenu on every clouds / city-lights / shadow object, because EVE runs some of
//     these lookups before the clone exists.
//  3. One DIAG dump of the menu scene per menu visit.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using HarmonyLib;
using UnityEngine;

// only loaded where EVE is installed (its dlls have no version of their own: 0.0)
[assembly: KSPAssemblyDependency("Atmosphere", 0, 0)]
[assembly: KSPAssemblyDependency("Utils", 0, 0)]
[assembly: KSPAssemblyDependency("EVEManager", 0, 0)]

namespace KerbalCosmos
{
    [KSPAddon(KSPAddon.Startup.Instantly, true)]
    public class MenuCloudFixBootstrap : MonoBehaviour
    {
        private void Start()
        {
            try
            {
                var harmony = new Harmony("KerbalCosmos.MenuFix");
                MethodInfo target = AccessTools.Method(typeof(Utils.Tools), "GetMainMenuObject", new[] { typeof(string) });
                if (target == null)
                {
                    Debug.LogError("[KerbalCosmos.MenuFix] v3 target Utils.Tools.GetMainMenuObject(string) NOT FOUND");
                    return;
                }
                harmony.Patch(target, postfix: new HarmonyMethod(typeof(ToolsMenuObjectPatch), "Postfix"));
                Type scUtils = AccessTools.TypeByName("Scatterer.Utils");
                MethodInfo scTarget = (scUtils != null) ? AccessTools.Method(scUtils, "GetMainMenuObject", new[] { typeof(CelestialBody) }) : null;
                if (scTarget != null) harmony.Patch(scTarget, prefix: new HarmonyMethod(typeof(ScattererMenuObjectPatch), "Prefix"));
                else Debug.Log("[KerbalCosmos.MenuFix] Scatterer.Utils.GetMainMenuObject not found (scatterer not installed?)");
                int n = 0;
                foreach (MethodBase m in harmony.GetPatchedMethods()) { n++; }
                Debug.Log("[KerbalCosmos.MenuFix] v3.2 patched methods: " + n + " (expect 2)");
            }
            catch (Exception e)
            {
                Debug.LogError("[KerbalCosmos.MenuFix] v3 patch FAILED: " + e);
            }
        }
    }

    public static class MenuUtil
    {
        public static string MapToInternalName(string name)
        {
            if (FlightGlobals.Bodies == null) return null;
            for (int i = 0; i < FlightGlobals.Bodies.Count; i++)
            {
                CelestialBody b = FlightGlobals.Bodies[i];
                if (b == null) continue;
                // NOTE: CelestialBody.name is "new string name => bodyName" (the DISPLAY name after
                // Kopernicus cbNameLater). The menu clone is named after the TRANSFORM, so return that.
                if (b.bodyName == name || b.displayName == name || b.displayName == name + "^N" || b.transform.name == name)
                {
                    return b.transform.name;
                }
            }
            return null;
        }

        public static GameObject FindInMenuAreas(string objName)
        {
            MainMenu menu = UnityEngine.Object.FindObjectOfType<MainMenu>();
            if (menu == null || menu.envLogic == null || menu.envLogic.areas == null) return null;
            GameObject inactiveHit = null;
            foreach (GameObject area in menu.envLogic.areas)
            {
                if (area == null) continue;
                foreach (Transform t in area.GetComponentsInChildren<Transform>(true))
                {
                    if (t.name != objName && t.name != objName + "(Clone)") continue;
                    if (t.gameObject.activeInHierarchy) return t.gameObject;
                    if (inactiveHit == null) inactiveHit = t.gameObject;
                }
            }
            return inactiveHit;
        }

        public static Type FindType(string simpleName)
        {
            foreach (AssemblyLoader.LoadedAssembly la in AssemblyLoader.loadedAssemblies)
            {
                try
                {
                    foreach (Type t in la.assembly.GetTypes())
                    {
                        if (t.Name == simpleName) return t;
                    }
                }
                catch (Exception) { }
            }
            return null;
        }
    }

    public static class ToolsMenuObjectPatch
    {
        private static bool busy;

        public static void Postfix(ref GameObject __result, string name)
        {
            if (busy) return;
            if (__result != null && __result.activeInHierarchy) return;
            GameObject original = __result;
            string goName = MenuUtil.MapToInternalName(name);
            if (goName != null && goName != name)
            {
                busy = true;
                try { __result = Utils.Tools.GetMainMenuObject(goName); }
                catch (Exception) { __result = null; }
                finally { busy = false; }
            }
            if (__result == null)
            {
                __result = MenuUtil.FindInMenuAreas(goName ?? name);
            }
            if (__result == null)
            {
                __result = original;
            }
            if (__result != null && __result != original)
            {
                string parentName = (__result.transform.parent != null) ? __result.transform.parent.name : "none";
                Debug.Log("[KerbalCosmos.MenuFix] mapped '" + name + "' -> '" + __result.name + "' (parent '" + parentName + "', active " + __result.activeInHierarchy + ")");
            }
        }
    }

    [KSPAddon(KSPAddon.Startup.MainMenu, false)]
    public class MenuReapply : MonoBehaviour
    {
        private IEnumerator Start()
        {
            CelestialBody home = FlightGlobals.GetHomeBody();
            string internalName = (home != null) ? home.transform.name : "Kerbin";
            string display = (home != null) ? home.bodyName : "Earth";
            GameObject clone = null;
            for (int i = 0; i < 600 && clone == null; i++)
            {
                GameObject go = MenuUtil.FindInMenuAreas(internalName);
                if (go != null && go.activeInHierarchy && go.GetComponent<MeshRenderer>() != null) clone = go;
                else yield return null;
            }
            // let Kopernicus/EVE finish their own Start work first
            for (int i = 0; i < 30; i++) yield return null;
            Debug.Log("[KerbalCosmos.MenuFix] menu planet " + (clone != null ? "found: '" + clone.name + "'" : "NOT found") + " for home body " + display + " (internal '" + internalName + "')");
            Reapply("CloudsPQS", true);
            Reapply("CityLightsObject", false);
            Reapply("ShadowObject", false);
            Diag(display);
        }

        private static void Reapply(string typeName, bool isComponent)
        {
            try
            {
                Type t = MenuUtil.FindType(typeName);
                if (t == null) { Debug.Log("[KerbalCosmos.MenuFix] reapply: type " + typeName + " not loaded"); return; }
                MethodInfo apply = t.GetMethod("ApplyToMainMenu", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                if (apply == null) { Debug.Log("[KerbalCosmos.MenuFix] reapply: " + typeName + ".ApplyToMainMenu missing"); return; }
                IEnumerable items = null;
                if (isComponent)
                {
                    items = UnityEngine.Object.FindObjectsOfType(t);
                }
                else
                {
                    Type mgrOpen = MenuUtil.FindType("GenericEVEManager`1");
                    if (mgrOpen != null)
                    {
                        Type mgr = mgrOpen.MakeGenericType(t);
                        FieldInfo list = mgr.GetField("ObjectList", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.FlattenHierarchy);      // (in the free and the paid version)
                        if (list != null) items = list.GetValue(null) as IEnumerable;
                    }
                }
                int n = 0;
                if (items != null)
                {
                    foreach (object o in items)
                    {
                        try { apply.Invoke(o, null); n++; }
                        catch (Exception e) { Debug.Log("[KerbalCosmos.MenuFix] reapply " + typeName + " error: " + (e.InnerException ?? e).Message); }
                    }
                }
                Debug.Log("[KerbalCosmos.MenuFix] reapplied " + typeName + " x" + n);
            }
            catch (Exception e)
            {
                Debug.Log("[KerbalCosmos.MenuFix] reapply " + typeName + " failed: " + e.Message);
            }
        }

        private static void Diag(string hint)
        {
            try
            {
                StringBuilder sb = new StringBuilder("[KerbalCosmos.MenuFix] DIAG home='");
                sb.Append(hint).Append("'");
                MainMenu menu = UnityEngine.Object.FindObjectOfType<MainMenu>();
                if (menu == null || menu.envLogic == null || menu.envLogic.areas == null)
                {
                    Debug.Log(sb.Append(" | no MainMenu/envLogic/areas").ToString());
                    return;
                }
                GameObject[] areas = menu.envLogic.areas;
                for (int i = 0; i < areas.Length; i++)
                {
                    if (areas[i] == null) { sb.Append(" | area ").Append(i).Append("=null"); continue; }
                    sb.Append(" | area ").Append(i).Append("='").Append(areas[i].name).Append("' active=").Append(areas[i].activeInHierarchy);
                    if (!areas[i].activeInHierarchy) continue;
                    foreach (Transform child in areas[i].transform)
                    {
                        sb.Append(" ; '").Append(child.name).Append("'");
                        if (!child.gameObject.activeSelf) { sb.Append("(off)"); continue; }
                        MeshRenderer mr = child.GetComponent<MeshRenderer>();
                        if (mr != null)
                        {
                            sb.Append("[mats=");
                            foreach (Material m in mr.sharedMaterials)
                            {
                                if (m == null) { sb.Append("null,"); continue; }
                                string tex = (m.HasProperty("_MainTex") && m.mainTexture != null) ? m.mainTexture.name : "-";
                                sb.Append(m.name).Append(":").Append(m.shader != null ? m.shader.name : "?").Append(":").Append(tex).Append(",");
                            }
                            sb.Append("]");
                        }
                        sb.Append(" kids=").Append(child.childCount);
                        foreach (Transform k in child) { sb.Append(" <").Append(k.name).Append(k.gameObject.activeSelf ? "" : "(off)").Append(">"); }
                    }
                }
                Debug.Log(sb.ToString());
            }
            catch (Exception e)
            {
                Debug.Log("[KerbalCosmos.MenuFix] DIAG failed: " + e.Message);
            }
        }
    }

    public static class ScattererMenuObjectPatch
    {
        private static readonly HashSet<string> logged = new HashSet<string>();

        // Replaces scatterer's lookup: match the TRANSFORM name (what Kopernicus names the menu clone),
        // prefer active objects. Returns false (skip original) only when we found something.
        public static bool Prefix(CelestialBody celestialBody, ref GameObject __result)
        {
            try
            {
                if (celestialBody == null) return true;
                string tn = celestialBody.transform.name;
                GameObject go = MenuUtil.FindInMenuAreas(tn);
                if (go == null) return true;
                __result = go;
                if (logged.Add(celestialBody.bodyName))
                {
                    Debug.Log("[KerbalCosmos.MenuFix] scatterer menu object for " + celestialBody.bodyName + " -> '" + go.name + "' (active " + go.activeInHierarchy + ")");
                }
                return false;
            }
            catch (Exception) { return true; }
        }
    }
}
