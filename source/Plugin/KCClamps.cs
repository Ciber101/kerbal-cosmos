// KerbalCosmos: launch clamps that stand on the pad. ReStock puts a launch clamp of its own in the place of KSP's; a craft made without ReStock (all
// of KSP's own) still says how high its clamps are under the old name, which nobody reads: they come out with no tower at all and hang in the
// air. The height goes to the clamp that is there now.
using System;
using HarmonyLib;
using UnityEngine;

namespace KerbalCosmos
{
    [KSPAddon(KSPAddon.Startup.Instantly, true)]
    public class KCClamps : MonoBehaviour
    {
        void Start()
        {
            try { foreach (var m in typeof(ShipConstruct).GetMethods(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)) if (m.Name == "LoadShip" && m.GetParameters().Length == 4) new Harmony("KerbalCosmos.Clamps").Patch(m, prefix: new HarmonyMethod(typeof(KCClamps), "Before")); }
            catch (Exception e) { Debug.LogWarning("[KerbalCosmos] launch clamps: " + e.Message); }
        }
        public static void Before(ConfigNode __0)
        {
            try
            {
                if (__0 == null) return; foreach (ConfigNode p in __0.GetNodes("PART"))
                {
                    string id = p.GetValue("part"); if (string.IsNullOrEmpty(id)) continue; int k = id.LastIndexOf('_'); if (k > 0) id = id.Substring(0, k); ConfigNode old = null; foreach (ConfigNode m in p.GetNodes("MODULE")) if (m.GetValue("name") == "LaunchClamp") old = m; if (old == null) continue;
                    AvailablePart a = PartLoader.getPartInfoByName(id); if (a == null || a.partPrefab == null) continue; LaunchClamp now = a.partPrefab.FindModuleImplementing<LaunchClamp>(); if (now != null && now.moduleName != "LaunchClamp" && !string.IsNullOrEmpty(now.moduleName)) old.SetValue("name", now.moduleName);
                }
            }
            catch (Exception e) { Debug.LogWarning("[KerbalCosmos] launch clamps: " + e.Message); }
        }
    }
}
