// KerbalCosmos: Kerbal Konstructs launch sites and buildings on procedural planets, one set per star system.
// KK keys its statics by body name, and the proxy bodies (KC_P00..) are reused by every procedural system. So each KK
// group placed on a proxy belongs to the system that was bound when it first showed up (remembered in the save,
// KCProxyScenario KK), and is only drawn and offered as a launch site while that system is bound:
//  * GroupCenter.SetInstancesEnabled (KK's range check) is held off for groups of other systems;
//  * LaunchSiteManager.CheckLaunchSiteIsValid (the editor's site list) says no for their launch sites;
//  * the ground flattened for a base (KK's map decals) is only flat in its own system.
// In the VAB/SPH a small window lists the sites of other systems with parked craft: "Use" binds that system there (its
// craft come back, the bound one's are parked) and its sites join the normal launch site list.
// Build launch sites with KK's own editor as on any planet. No compile-time reference to KK (Harmony by name).
using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace KerbalCosmos
{
    [KSPAddon(KSPAddon.Startup.Instantly, true)]
    public class KCLaunchSites : MonoBehaviour
    {
        static readonly Dictionary<string, long> owner = new Dictionary<string, long>();   // "KC_P03/MyBase" -> system key
        static FieldInfo fGroup, fBody, fSiteInst, fInstGroup, fDecals, fdBody, fdName, fdMod, fdLat, fdLon, fcLat, fcLon; static PropertyInfo fCenters; static MethodInfo mSiteByName;
        static bool ok;

        void Start()
        {
            DontDestroyOnLoad(this);
            try
            {
                Type gc = AccessTools.TypeByName("KerbalKonstructs.Core.GroupCenter");
                Type lsm = AccessTools.TypeByName("KerbalKonstructs.Core.LaunchSiteManager");
                Type ls = AccessTools.TypeByName("KerbalKonstructs.Core.KKLaunchSite");
                Type si = AccessTools.TypeByName("KerbalKonstructs.Core.StaticInstance");
                if (gc == null || lsm == null || ls == null || si == null) { Debug.Log("[KerbalCosmos.KK] Kerbal Konstructs not installed"); return; }
                fGroup = AccessTools.Field(gc, "Group"); fBody = AccessTools.Field(gc, "CelestialBody");
                fSiteInst = AccessTools.Field(ls, "staticInstance"); fInstGroup = AccessTools.Field(si, "groupCenter");
                var h = new Harmony("KerbalCosmos.KK");
                h.Patch(AccessTools.Method(gc, "SetInstancesEnabled"), prefix: new HarmonyMethod(typeof(KCLaunchSites), "EnablePrefix"));
                h.Patch(AccessTools.Method(lsm, "CheckLaunchSiteIsValid"), postfix: new HarmonyMethod(typeof(KCLaunchSites), "ValidPostfix"));
                mSiteByName = AccessTools.Method(lsm, "GetLaunchSiteByName", new[] { typeof(string) });
                h.Patch(AccessTools.Method(typeof(FlightDriver), "StartWithNewLaunch"), prefix: new HarmonyMethod(typeof(KCLaunchSites), "LaunchPrefix"));
                Type dd = AccessTools.TypeByName("KerbalKonstructs.Core.DecalsDatabase"), di = AccessTools.TypeByName("KerbalKonstructs.Core.MapDecalInstance");
                if (dd != null && di != null) { fDecals = AccessTools.Field(dd, "allMapDecalInstances"); fdBody = AccessTools.Field(di, "CelestialBody"); fdName = AccessTools.Field(di, "Name"); fdMod = AccessTools.Field(di, "mapDecal"); fdLat = AccessTools.Field(di, "Latitude"); fdLon = AccessTools.Field(di, "Longitude"); }
                Type sd = AccessTools.TypeByName("KerbalKonstructs.Core.StaticDatabase"); if (sd != null) fCenters = AccessTools.Property(sd, "allGroupCenters"); fcLat = AccessTools.Field(gc, "RefLatitude"); fcLon = AccessTools.Field(gc, "RefLongitude");
                ok = fGroup != null && fBody != null;
                Debug.Log("[KerbalCosmos.KK] per-system Kerbal Konstructs groups on procedural planets: " + (ok ? "on" : "fields missing"));
            }
            catch (Exception e) { Debug.LogError("[KerbalCosmos.KK] " + e); }
        }

        /// <summary>The system a group on a proxy belongs to (claimed by the bound system the first time it is seen); -1 = not on a proxy.</summary>
        static long Owner(object group)
        {
            if (!ok || group == null) return -1;
            CelestialBody b = fBody.GetValue(group) as CelestialBody;
            if (b == null || b.bodyName == null || !b.bodyName.StartsWith(KCProxies.PREFIX)) return -1;
            string key = b.bodyName + "/" + (fGroup.GetValue(group) as string ?? "");
            long k;
            if (!owner.TryGetValue(key, out k))
            {
                if (KCProxies.Bound == null) return long.MinValue;                            // no system: not shown, not claimed
                k = KCProxies.Bound.key; owner[key] = k;
                Debug.Log("[KerbalCosmos.KK] group " + key + " belongs to " + KCProxies.Bound.starName);
            }
            return k;
        }
        /// <summary>A base of Kerbal Konstructs stands in this system.</summary>
        public static bool Has(long key) { foreach (KeyValuePair<string, long> kv in owner) if (kv.Value == key && kv.Key.IndexOf("/decal:", StringComparison.Ordinal) < 0) return true; return false; }
        static bool Mine(object group) { long k = Owner(group); return k == -1 || (KCProxies.Bound != null && k == KCProxies.Bound.key); }

        static readonly HashSet<PQSMod> off = new HashSet<PQSMod>();                           // decals switched off here (not by KK)
        static string DecalKey(CelestialBody b, object d)
        {
            var c = System.Globalization.CultureInfo.InvariantCulture; return b.bodyName + "/decal:" + (fdName.GetValue(d) as string ?? "") + "@" + ((double)fdLat.GetValue(d)).ToString("0.000", c) + "," + ((double)fdLon.GetValue(d)).ToString("0.000", c);
        }
        // a decal nobody owns yet goes with the buildings on its planet, if they are all of one system; else with the system there now
        static long DecalOwner(CelestialBody b, object d, long now)
        {
            string key = DecalKey(b, d); long k; if (owner.TryGetValue(key, out k)) return k; long one = -1; bool mixed = false;
            foreach (KeyValuePair<string, long> kv in owner) if (kv.Key.StartsWith(b.bodyName + "/") && kv.Key.IndexOf("/decal:", StringComparison.Ordinal) < 0) { if (one != -1 && one != kv.Value) mixed = true; one = kv.Value; }
            k = one != -1 && !mixed ? one : now; if (k != -1) owner[key] = k; return k;
        }
        static bool HasDecals { get { return ok && fDecals != null && fdBody != null && fdName != null && fdMod != null && fdLat != null && fdLon != null; } }
        /// <summary>A pool body becomes a planet of a system (-1: none): the flattened ground there is that system's own. True: something changed.</summary>
        public static bool Decals(CelestialBody cb, long system)
        {
            if (!HasDecals || cb == null) return false; bool changed = false;
            try
            {
                var all = fDecals.GetValue(null) as Array; if (all == null) return false;
                foreach (object d in all)
                {
                    if (d == null || fdBody.GetValue(d) as CelestialBody != cb) continue; var m = fdMod.GetValue(d) as PQSMod_MapDecal; if (m == null) continue;
                    bool on = system != -1 && DecalOwner(cb, d, system) == system;
                    if (!on && m.modEnabled) { m.modEnabled = false; off.Add(m); changed = true; } else if (on && !m.modEnabled && off.Remove(m)) { m.modEnabled = true; changed = true; }
                    if (on) { m.position = (Vector3)(cb.GetRelSurfaceNVector((double)fdLat.GetValue(d), (double)fdLon.GetValue(d)).normalized * cb.Radius); if (m.sphere != null) m.OnSetup(); }      // (the planet has another size than when KK put it there)
                }
            }
            catch (Exception e) { Debug.LogWarning("[KerbalCosmos.KK] decals: " + e.Message); }
            return changed;
        }
        static FieldInfo fInstBody, fInstLat, fInstLon, fdRad, fdBare, fInsts; static bool looked;
        /// <summary>Where nothing may grow or lie: round every building of this system on a body, and on ground flattened with that wish. Direction from
        /// the body's centre and radius in metres (w).</summary>
        public static void Cleared(CelestialBody b, List<KeyValuePair<Vector3d, double>> to)
        {
            if (!ok || b == null) return;
            try
            {
                if (!looked) { looked = true; Type si = AccessTools.TypeByName("KerbalKonstructs.Core.StaticInstance"), sd = AccessTools.TypeByName("KerbalKonstructs.Core.StaticDatabase"), di = AccessTools.TypeByName("KerbalKonstructs.Core.MapDecalInstance"); fInsts = AccessTools.Field(sd, "allStaticInstances"); fInstBody = AccessTools.Field(si, "CelestialBody"); fInstLat = AccessTools.Field(si, "RefLatitude"); fInstLon = AccessTools.Field(si, "RefLongitude"); if (di != null) { fdRad = AccessTools.Field(di, "Radius"); fdBare = AccessTools.Field(di, "RemoveScatter"); } }
                var all = fInsts != null ? fInsts.GetValue(null) as Array : null;
                if (all != null && fInstBody != null && fInstLat != null && fInstLon != null) foreach (object i in all) if (i != null && fInstBody.GetValue(i) as CelestialBody == b && (fInstGroup == null || fInstGroup.GetValue(i) == null || Mine(fInstGroup.GetValue(i)))) to.Add(new KeyValuePair<Vector3d, double>(b.GetRelSurfaceNVector(Convert.ToDouble(fInstLat.GetValue(i)), Convert.ToDouble(fInstLon.GetValue(i))).normalized, 70));
                all = HasDecals && fdRad != null && fdBare != null ? fDecals.GetValue(null) as Array : null;
                if (all != null) foreach (object d in all) { if (d == null || fdBody.GetValue(d) as CelestialBody != b || !(bool)fdBare.GetValue(d)) continue; var m = fdMod.GetValue(d) as PQSMod; if (m == null || !m.modEnabled) continue; to.Add(new KeyValuePair<Vector3d, double>(b.GetRelSurfaceNVector((double)fdLat.GetValue(d), (double)fdLon.GetValue(d)).normalized, 0.8 * Convert.ToDouble(fdRad.GetValue(d)))); }
            }
            catch (Exception e) { Debug.LogWarning("[KerbalCosmos.KK] cleared ground: " + e.Message); }
        }
        /// <summary>Something built by the player (Kerbal Konstructs) stands on this pool body in that system.</summary>
        public static bool BuiltOn(CelestialBody b, long system) { foreach (KeyValuePair<string, long> kv in owner) if (kv.Value == system && kv.Key.StartsWith(b.bodyName + "/")) return true; return false; }
        /// <summary>A Kerbal Konstructs base (of the system that is there now) within 3 km of a place.</summary>
        public static bool BaseNear(CelestialBody b, double lat, double lon)
        {
            if (!ok || fCenters == null || fcLat == null || fcLon == null || b == null) return false;
            try
            {
                var all = fCenters.GetValue(null, null) as Array; if (all == null) return false; Vector3d n = b.GetRelSurfaceNVector(lat, lon);
                foreach (object g in all) if (g != null && fBody.GetValue(g) as CelestialBody == b && Mine(g) && (b.GetRelSurfaceNVector((double)fcLat.GetValue(g), (double)fcLon.GetValue(g)) - n).magnitude * b.Radius < 3000) return true;
            }
            catch (Exception) { }
            return false;
        }
        static void ClaimDecals()
        {
            if (!HasDecals || KCProxies.Bound == null) return; var all = fDecals.GetValue(null) as Array; if (all == null) return;
            foreach (object d in all) { var b = d != null ? fdBody.GetValue(d) as CelestialBody : null; if (b != null && KCProxies.InUse(b)) DecalOwner(b, d, KCProxies.Bound.key); }
        }

        public static void EnablePrefix(object __instance, ref bool isInRange)
        {
            try { if (isInRange && !Mine(__instance)) isInRange = false; } catch (Exception) { }
        }
        static object GroupOf(object site) { object inst = site != null && fSiteInst != null ? fSiteInst.GetValue(site) : null; return inst != null && fInstGroup != null ? fInstGroup.GetValue(inst) : null; }
        public static void ValidPostfix(object site, ref bool __result)
        {
            if (!__result) return;
            try { object g = GroupOf(site); if (g != null && !Mine(g)) __result = false; } catch (Exception) { }
        }
        /// <summary>KK groups of other star systems that have parked craft: (group, system key).</summary>
        public static List<KeyValuePair<string, long>> OtherSystems()
        {
            var r = new List<KeyValuePair<string, long>>();
            foreach (KeyValuePair<string, long> kv in owner)
                if (kv.Key.IndexOf("/decal:", StringComparison.Ordinal) < 0 && (KCProxies.Bound == null || kv.Value != KCProxies.Bound.key) && KCProxies.IsParked(kv.Value)) r.Add(kv);
            return r;
        }
        /// <summary>KK's refresh of the editor's launch site list (open sites of the facility's type only).</summary>
        public static void RefreshEditorSites()
        {
            try
            {
                Type lsm = AccessTools.TypeByName("KerbalKonstructs.Core.LaunchSiteManager");
                MethodInfo m = lsm != null ? AccessTools.Method(lsm, "AlterMHSelector") : null;
                if (m != null) m.Invoke(null, null);
            }
            catch (Exception e) { Debug.LogWarning("[KerbalCosmos.KK] site list refresh: " + e.Message); }
        }
        public static void LaunchPrefix(string launchSiteName)
        {
            try
            {
                if (!ok || mSiteByName == null || string.IsNullOrEmpty(launchSiteName)) return;
                object g = GroupOf(mSiteByName.Invoke(null, new object[] { launchSiteName }));
                if (g == null || Mine(g)) return;
                long k = Owner(g);
                if (k == long.MinValue || k == -1) return;
                bool done = KCProxies.RebindForLaunch(k);
                Debug.Log("[KerbalCosmos.KK] launch from " + launchSiteName + " in system " + k + ": " + (done ? "system bound" : "rebind FAILED"));
            }
            catch (Exception e) { Debug.LogError("[KerbalCosmos.KK] launch: " + e); }
        }

        public static void Save(ConfigNode n)
        {
            try { ClaimDecals(); } catch (Exception) { }
            if (owner.Count == 0) return;
            ConfigNode kk = n.AddNode("KK");
            foreach (KeyValuePair<string, long> kv in owner) { ConfigNode g = kk.AddNode("GROUP"); g.AddValue("group", kv.Key); g.AddValue("system", kv.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)); }
        }
        /// <summary>The stars a saved game has bases at (n: our node in it).</summary>
        public static List<long> KeysIn(ConfigNode n) { var r = new List<long>(); ConfigNode kk = n != null ? n.GetNode("KK") : null; if (kk != null) foreach (ConfigNode g in kk.GetNodes("GROUP")) { long k; if (long.TryParse(g.GetValue("system"), out k)) r.Add(k); } return r; }
        public static void Load(ConfigNode n)
        {
            owner.Clear();
            ConfigNode kk = n != null ? n.GetNode("KK") : null; if (kk == null) return;
            foreach (ConfigNode g in kk.GetNodes("GROUP")) { long k; string a = g.GetValue("group"); if (a != null && long.TryParse(g.GetValue("system"), out k)) owner[a] = k; }
        }
    }

    [KSPAddon(KSPAddon.Startup.EditorAny, false)]
    public class KCKKEditor : MonoBehaviour
    {
        Rect win = new Rect(-1, 120, 330, 10); bool show = true; List<KeyValuePair<string, long>> list = new List<KeyValuePair<string, long>>(); float next;
        void Update() { if (Time.unscaledTime > next) { next = Time.unscaledTime + 1f; try { list = KCLaunchSites.OtherSystems(); } catch (Exception) { list.Clear(); } } }
        void OnGUI()
        {
            if (list.Count == 0) return;
            KCGui.Begin(); if (win.x < 0) win.x = KCGui.W - win.width - 260;
            win = GUILayout.Window(0x5E0F7, win, Win, "Launch sites in other systems");
        }
        void Win(int id)
        {
            show = GUILayout.Toggle(show, show ? " hide" : " show");
            if (show)
            {
                foreach (KeyValuePair<string, long> kv in list)
                {
                    string g = kv.Key; int k = g.IndexOf('/'); string grp = k >= 0 ? g.Substring(k + 1) : g;
                    GUILayout.BeginHorizontal();
                    GUILayout.Label(grp + "  (" + KCProxies.ParkedName(kv.Value) + ")", GUILayout.ExpandWidth(true));
                    if (GUILayout.Button("Use", GUILayout.Width(50)))
                    {
                        bool ok = KCProxies.RebindForLaunch(kv.Value);
                        if (ok) KCLaunchSites.RefreshEditorSites();
                        ScreenMessages.PostScreenMessage(ok ? "Now in " + KCProxies.ParkedNameOrBound(kv.Value) + ": its launch sites are in the launch site list" : "Could not switch systems (see KSP.log)", 6f);
                        next = 0;
                    }
                    GUILayout.EndHorizontal();
                }
                GUILayout.Label("Switching parks the craft of the system you are in; they stay in the fleet list (" + KCKeys.AltName(KCKeys.Fleet) + "). A KK site only shows in the launch list when it is a launch site, open (KK base manager at the Space Center) and of this building's type (runway: SPH, pad: VAB).");
            }
            GUI.DragWindow();
        }
    }
}
