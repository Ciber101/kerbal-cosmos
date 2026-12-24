// KerbalCosmos: the settings. Settings.cfg comes with the mod and is replaced by every update; what the player changes (in the help window, or
// by hand) goes into PluginData/my_settings.cfg, which wins over it and which no update touches. The setup program knows this file too.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEngine;

namespace KerbalCosmos
{
    public static class KCSet
    {
        static readonly CultureInfo CI = CultureInfo.InvariantCulture; static ConfigNode mine; static bool dirty; static float saveAt;
        static string File_ { get { return Path.Combine(KSPUtil.ApplicationRootPath, "GameData/KerbalCosmos/PluginData/my_settings.cfg"); } }
        static ConfigNode Mine
        {
            get
            {
                if (mine != null) return mine; mine = new ConfigNode("KC_SETTINGS");
                try { if (File.Exists(File_)) { ConfigNode f = ConfigNode.Load(File_), n = f != null ? f.GetNode("KC_SETTINGS") : null; if (n != null) mine = n; } } catch (Exception e) { Debug.LogWarning("[KerbalCosmos.Settings] my_settings.cfg cannot be read: " + e.Message); }
                return mine;
            }
        }
        /// <summary>All settings in the order in which they count: later ones win.</summary>
        public static List<ConfigNode> Nodes() { var l = new List<ConfigNode>(); if (GameDatabase.Instance != null) l.AddRange(GameDatabase.Instance.GetConfigNodes("KC_SETTINGS")); l.Add(Mine); return l; }
        public static string Get(string key) { string v = null; foreach (ConfigNode n in Nodes()) if (n.HasValue(key)) v = n.GetValue(key); return v; }
        public static bool Own(string key) { return Mine.HasValue(key); }
        /// <summary>The player's own value (null: back to the one that comes with the mod).</summary>
        public static void Put(string key, string v) { Mine.RemoveValues(key); if (v != null) Mine.AddValue(key, v); dirty = true; saveAt = Time.unscaledTime + 1f; }
        public static void Put(string key, float v) { Put(key, v.ToString("0.###", CI)); }

        /// <summary>Written a second after the last change (a slider changes with every frame), at once with now.</summary>
        public static void Save(bool now)
        {
            if (!dirty || !now && Time.unscaledTime < saveAt) return; dirty = false;
            try { var f = new ConfigNode(); f.AddNode(Mine); string t = File_ + ".new"; Directory.CreateDirectory(Path.GetDirectoryName(File_)); f.Save(t); if (File.Exists(File_)) File.Delete(File_); File.Move(t, File_); }
            catch (Exception e) { Debug.LogWarning("[KerbalCosmos.Settings] cannot be saved: " + e.Message); }
        }

        static void Key(string name, ref KeyCode k) { string s = Get(name); if (s == null) return; try { k = (KeyCode)Enum.Parse(typeof(KeyCode), s.Trim(), true); } catch (Exception) { Debug.LogWarning("[KerbalCosmos.Settings] " + name + ": there is no key " + s); } }
        public static void LoadKeys() { Key("kcKeyCamera", ref KCKeys.Camera); Key("kcKeyOrbit", ref KCKeys.Orbit); Key("kcKeyJump", ref KCKeys.Jump); Key("kcKeyPlaces", ref KCKeys.Places); Key("kcKeyCraft", ref KCKeys.Fleet); }
    }
}
