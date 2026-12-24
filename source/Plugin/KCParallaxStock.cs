// KerbalCosmos: Parallax without the planets of KSP's own system.
// Parallax's packs dress the planets of KSP's own system by name. Real Solar System's Earth still carries the inner name Kerbin: it got
// Kerbin's face in the menu, the tracking station and the map, and Parallax stopped at the next one (Laythe) that is not there. The
// entries of its stock packs are taken out before it reads them; those of a pack made for the real planets stay.
using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace KerbalCosmos
{
    [KSPAddon(KSPAddon.Startup.Instantly, true)]
    public class KCParallaxStock : MonoBehaviour
    {
        static readonly HashSet<string> stock = new HashSet<string> { "Kerbin", "Mun", "Minmus", "Moho", "Eve", "Gilly", "Duna", "Ike", "Dres", "Jool", "Laythe", "Vall", "Tylo", "Bop", "Pol", "Eeloo" };
        void Awake()
        {
            try
            {
                Type t = AccessTools.TypeByName("Parallax.ConfigLoader"); if (t == null) return; var m = AccessTools.Method(t, "ModuleManagerPostLoad"); if (m == null) { Debug.LogWarning("[KerbalCosmos.Parallax] this Parallax reads its planets in another way: left alone"); return; }
                new Harmony("KerbalCosmos.ParallaxStock").Patch(m, prefix: new HarmonyMethod(typeof(KCParallaxStock), "Clean"));
            }
            catch (Exception e) { Debug.LogWarning("[KerbalCosmos.Parallax] " + e.Message); }
        }
        static bool Stock(UrlDir.UrlConfig c) { string u = c.parent != null ? c.parent.url ?? "" : ""; return u.StartsWith("Parallax_Stock", StringComparison.OrdinalIgnoreCase) || u.StartsWith("ParallaxContinued", StringComparison.OrdinalIgnoreCase); }
        public static void Clean()
        {
            try
            {
                if (GameDatabase.Instance.GetConfigs("ParallaxTerrain").Length == 0 && GameDatabase.Instance.GetConfigs("ParallaxScatters").Length == 0) return; int n = 0, kept = 0;
                foreach (UrlDir.UrlConfig c in GameDatabase.Instance.GetConfigs("ParallaxTerrain")) foreach (ConfigNode b in c.config.GetNodes("Body")) if (Stock(c) && stock.Contains(b.GetValue("name") ?? "")) { c.config.RemoveNode(b); n++; } else kept++;
                foreach (UrlDir.UrlConfig c in GameDatabase.Instance.GetConfigs("ParallaxScatters")) { string name = c.config.GetValue("body"); ConfigNode b = c.config.GetNode("Body"); if (name == null && b != null) name = b.GetValue("name"); if (Stock(c) && (name == null || stock.Contains(name))) { c.parent.configs.Remove(c); n++; } else kept++; }
                Debug.Log("[KerbalCosmos.Parallax] " + n + " entries for KSP's own planets taken out, " + kept + " kept");
            }
            catch (Exception e) { Debug.LogWarning("[KerbalCosmos.Parallax] stock planets: " + e.Message); }
        }
    }
}
