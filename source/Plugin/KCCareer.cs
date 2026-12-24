// KerbalCosmos: KSP's game (science, contracts, crews, lists to choose a planet from) with planets of other stars in it.
//  * Everything that is written down about such a planet carries the star's number (KCWorlds.Id) and the name it had for the player.
//  * Contracts stay in the home system: another star's planets are only there while somebody is.
//  * Spare bodies are in none of KSP's lists: alarm clock, maneuver tool, delta v in the editor, cheats, mission builder.
//  * The research center's archive has an entry "Other stars".
using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using KSP.Localization;
using KSP.UI.Screens;
using UnityEngine;

namespace KerbalCosmos
{
    [KSPAddon(KSPAddon.Startup.Instantly, true)]
    public class KCCareer : MonoBehaviour
    {
        const BindingFlags ALL = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static; static Harmony h; static bool done;
        static HarmonyMethod M(string n) { return new HarmonyMethod(typeof(KCCareer).GetMethod(n, ALL)); }
        static void Do(string what, Action a) { try { a(); } catch (Exception e) { Debug.LogWarning("[KerbalCosmos.Career] " + what + ": " + e.Message); } }
        static MethodInfo Need(Type t, string n, Type[] p = null) { MethodInfo m = AccessTools.Method(t, n, p); if (m == null) throw new Exception("no " + n); return m; }

        void Awake()
        {
            DontDestroyOnLoad(this); if (done) return; done = true; h = new Harmony("KerbalCosmos.Career");
            Do("flight log", () =>
            {
                foreach (MethodInfo m in typeof(FlightLog).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)) if (Array.Exists(m.GetParameters(), p => p.Name == "target" && p.ParameterType == typeof(string))) h.Patch(m, prefix: M("TargetPre"));
                h.Patch(Need(typeof(FlightLog), "Load"), postfix: M("LogPost")); h.Patch(Need(typeof(KerbalRoster), "ExperienceBodyValue"), prefix: M("ValuePre")); h.Patch(Need(typeof(KerbalRoster), "gettargetdisplayName"), prefix: M("NamePre"));
            });
            Do("recovery", () => h.Patch(Need(typeof(ResearchAndDevelopment), "reverseEngineerPartsFrom"), prefix: M("RecoverPre"), postfix: M("RecoverPost")));
            Do("science titles", () => { h.Patch(Need(typeof(ScienceUtil), "GenerateLocalizedTitle", new[] { typeof(string), typeof(bool) }), prefix: M("TitlePre")); h.Patch(Need(typeof(ScienceSubject), "IsFromBody"), postfix: M("FromBodyPost")); });
            Do("contracts", () =>
            {
                foreach (Type t in new[] { typeof(FinePrint.Utilities.ProgressUtilities), typeof(FinePrint.Utilities.CelestialUtilities), typeof(Contracts.Contract) })
                    foreach (MethodInfo m in t.GetMethods(ALL | BindingFlags.DeclaredOnly)) if (m.IsStatic && !m.ContainsGenericParameters && m.ReturnType == typeof(List<CelestialBody>)) h.Patch(m, postfix: M("HomeOnly"));
                h.Patch(Need(typeof(Contracts.Contract), "Generate", new[] { typeof(Type), typeof(Contracts.Contract.ContractPrestige), typeof(int), typeof(Contracts.Contract.State) }), postfix: M("ContractPost"));
            });
            Do("ore", () => h.Patch(Need(typeof(ResourceMap), "GenerateAbundanceSeed"), postfix: M("SeedPost")));
            Do("alarm clock", () => { foreach (string n in new[] { "UpdateSourceList", "UpdateDestList" }) h.Patch(Need(typeof(AlarmTypeTransferWindow), n), prefix: M("ListPre"), finalizer: M("ListEnd")); h.Patch(Need(typeof(AlarmTypeTransferWindow), "OnUIInitialization"), prefix: M("ListPre"), finalizer: M("ListEnd")); });
            Do("delta v", () => { foreach (string n in new[] { "RefreshBodyList", "BodyChanged" }) h.Patch(Need(typeof(DeltaVAppSituation), n), prefix: M("ListPre"), finalizer: M("ListEnd")); });
            Do("maneuver tool", () => { foreach (MethodInfo m in typeof(TransferTypeSimple).GetMethods(ALL | BindingFlags.DeclaredOnly)) if (m.ReturnType == typeof(List<CelestialBody>)) h.Patch(m, postfix: M("RealOnly")); });
            Do("cheats", () => { foreach (string s in new[] { "SetOrbit", "SetPosition" }) { Type t = AccessTools.TypeByName("KSP.UI.Screens.DebugToolbar.Screens.Cheats." + s); foreach (string n in new[] { "OnBodyForwardClick", "OnBodyBackClick" }) h.Patch(AccessTools.Method(t, n) ?? Need(t, "OnBodyBackwardClick"), postfix: M(n == "OnBodyForwardClick" ? "NextPost" : "BackPost")); } });
            Do("mission builder", () =>
            {
                foreach (string s in new[] { "Editor.MissionBiome", "MissionCelestialBody", "MissionOrbit", "SurfaceArea", "SurfaceVolume", "VesselGroundLocation" })
                {
                    Type t = AccessTools.TypeByName("Expansions.Missions." + s); if (t == null) continue; foreach (MethodInfo m in t.GetMethods(ALL | BindingFlags.DeclaredOnly)) if (m.ReturnType.IsGenericType && m.ReturnType.GetGenericArguments()[0].Name == "MEGUIDropDownItem") h.Patch(m, prefix: M("ListPre"), finalizer: M("ListEnd"));
                }
            });
            Do("archive", () => h.Patch(Need(typeof(RDArchivesController), "AddPlanets"), prefix: M("ArchivePre"), postfix: M("ArchivePost"), finalizer: M("ArchiveEnd")));
        }

        // ================================================================ names that last
        static void TargetPre(ref string target) { try { target = KCWorlds.Id(target); } catch (Exception) { } }
        // (logs written by older versions of this mod: the planet of the system that is there now)
        static void LogPost(FlightLog __instance) { try { foreach (FlightLog.Entry e in __instance.Entries) if (e != null && Far(e.target)) e.target = KCWorlds.Id(e.target); } catch (Exception) { } }
        static bool Far(string n) { return n != null && n.StartsWith(KCWorlds.OURS, StringComparison.Ordinal); }
        // experience by planet: KSP looks up the body for what it is worth
        static void ValuePre(ref string bodyName) { int i; if (Far(bodyName) && (i = bodyName.IndexOf('#')) > 0) bodyName = bodyName.Substring(0, i); }
        static bool NamePre(string bodyName, ref string __result) { if (!Far(bodyName)) return true; __result = KCWorlds.NameOf(bodyName); return false; }
        // science for a craft that comes home from there
        static void RecoverPre(ref List<string> fromCBs, out List<string> __state) { __state = null; if (fromCBs == null || !fromCBs.Exists(Far)) return; __state = fromCBs.FindAll(Far); fromCBs = fromCBs.FindAll(n => !Far(n)); }
        static void RecoverPost(List<string> __state, List<string> ignoreCBs, float subValue, string idVerb, string returnedFrom, ref List<ScienceSubject> __result)
        {
            if (__state == null || __result == null) return; const float worth = 12;
            foreach (string n in __state) { if (ignoreCBs.Contains(n)) continue; ignoreCBs.Add(n); int i = n.IndexOf('#'); string id = "recovery@" + (i > 0 ? n.Substring(0, i) : n) + idVerb + (i > 0 ? n.Substring(i) : ""); __result.Add(new ScienceSubject(id, Localizer.Format(returnedFrom, KCWorlds.NameOf(n)), 1f, worth * subValue, worth * subValue * 1.2f)); }
        }
        // KSP makes the titles of saved science anew from the name the body has now: that is another planet, or none. The title in the saved game is right
        static bool TitlePre(string id, ref string __result) { if (id == null || id.IndexOf("@" + KCWorlds.OURS, StringComparison.Ordinal) < 0) return true; __result = ""; return false; }
        static void FromBodyPost(ScienceSubject __instance, CelestialBody cb, ref bool __result) { if (__result && KCWorlds.Ours(cb) && KCProxies.Bound != null) __result = __instance.id.EndsWith("#" + KCProxies.Bound.key.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal); }

        // ================================================================ contracts stay in the home system
        static void HomeOnly(ref List<CelestialBody> __result) { if (__result != null && __result.Exists(KCWorlds.Ours)) __result = __result.FindAll(b => !KCWorlds.Ours(b)); }
        static readonly Dictionary<Type, List<FieldInfo>> bodyFields = new Dictionary<Type, List<FieldInfo>>();
        static void ContractPost(ref Contracts.Contract __result)
        {
            if (__result == null) return; try
            {
                Type t = __result.GetType(); List<FieldInfo> l; if (!bodyFields.TryGetValue(t, out l)) { bodyFields[t] = l = new List<FieldInfo>(); for (Type q = t; q != null && q != typeof(object); q = q.BaseType) foreach (FieldInfo f in q.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly)) if (f.FieldType == typeof(CelestialBody) || f.FieldType == typeof(List<CelestialBody>)) l.Add(f); }
                foreach (FieldInfo f in l) { object o = f.GetValue(__result); var b = o as CelestialBody; var bs = o as List<CelestialBody>; if ((b != null && KCWorlds.Ours(b)) || (bs != null && bs.Exists(KCWorlds.Ours))) { __result = null; return; } }      // (KSP asks for another one)
            }
            catch (Exception) { }
        }

        // ================================================================ ore
        // where the ore is comes from the body's number: every real planet has its own
        static void SeedPost(AbundanceRequest request, ref int __result) { if (KCProxies.Bound == null || __result == 0) return; foreach (CelestialBody b in KCProxies.Pool) if (b.flightGlobalsIndex == request.BodyId) { if (KCProxies.InUse(b)) { long k = KCProxies.Bound.key; __result = unchecked(__result ^ (int)(k * 2654435761L >> 7)); } return; } }

        // ================================================================ lists to choose from
        /// <summary>For the time KSP goes through its bodies to offer them: only those that are there. (The spare ones stand at the end of the list.)</summary>
        static void ListPre(out List<CelestialBody> __state) { __state = null; if (FlightGlobals.fetch == null) return; __state = FlightGlobals.fetch.bodies; if (__state != null) FlightGlobals.fetch.bodies = __state.FindAll(KCWorlds.Real); }
        static void ListEnd(List<CelestialBody> __state) { if (__state != null && FlightGlobals.fetch != null) FlightGlobals.fetch.bodies = __state; }
        static void RealOnly(ref List<CelestialBody> __result) { if (__result != null && __result.Exists(b => !KCWorlds.Real(b))) __result = __result.FindAll(KCWorlds.Real); }
        static bool again; static void NextPost(object __instance, MethodBase __originalMethod) { Skip(__instance, __originalMethod); } static void BackPost(object __instance, MethodBase __originalMethod) { Skip(__instance, __originalMethod); }
        static void Skip(object o, MethodBase m)
        {
            if (again) return; again = true; try { FieldInfo f = AccessTools.Field(o.GetType(), "selectedBody"); for (int k = 0; k < 40; k++) { int i = (int)f.GetValue(o); if (i < 0 || i >= FlightGlobals.Bodies.Count) break; CelestialBody b = FlightGlobals.Bodies[i]; if (KCWorlds.Real(b) || (b == KCProxies.Star && KCProxies.Bound != null)) break; m.Invoke(o, null); } } catch (Exception) { } finally { again = false; }
        }

        // ================================================================ the archive
        // (Kopernicus fills the list too, and whoever comes second finds the planets in it and stops with an error)
        static void ArchivePre(RDArchivesController __instance, out List<PSystemBody> __state)
        {
            __state = null; try { var f = AccessTools.Field(typeof(RDArchivesController), "searchFilter_planets").GetValue(__instance) as System.Collections.IDictionary; if (f != null) f.Clear(); } catch (Exception) { }
            try { PSystemBody root = PSystemManager.Instance.systemPrefab.rootBody; if (!root.children.Exists(Spare)) return; __state = root.children; root.children = __state.FindAll(b => !Spare(b)); } catch (Exception) { }      // (Kopernicus takes the spare bodies out only the first time)
        }
        static bool Spare(PSystemBody b) { return b != null && b.celestialBody != null && (KCWorlds.Ours(b.celestialBody) || b.celestialBody.bodyName == "KCR_Galaxy"); }
        static void ArchiveEnd(List<PSystemBody> __state) { if (__state != null) PSystemManager.Instance.systemPrefab.rootBody.children = __state; }
        static void ArchivePost(RDArchivesController __instance)
        {
            try
            {
                List<ScienceSubject> l = ResearchAndDevelopment.GetSubjects(); if (l == null || !l.Exists(s => s.id.IndexOf("@" + KCWorlds.OURS, StringComparison.Ordinal) >= 0) || PSystemManager.Instance == null) return; PSystemBody like = null; foreach (PSystemBody b in PSystemManager.Instance.systemPrefab.GetComponentsInChildren<PSystemBody>(true)) if (b.celestialBody != null && b.celestialBody.bodyName == KCProxies.PREFIX + "00") like = b; if (like == null || like.scaledVersion == null) return;
                Type t = typeof(RDArchivesController); var filters = AccessTools.Field(t, "searchFilter_planets").GetValue(__instance) as System.Collections.IDictionary; Type lt = filters.GetType().GetGenericArguments()[1]; var fl = (System.Collections.IList)Activator.CreateInstance(lt); var seen = new HashSet<string>();
                foreach (ScienceSubject s in l) { string body, sit, biome; if (s.id.IndexOf("@" + KCWorlds.OURS, StringComparison.Ordinal) < 0) continue; int i = s.id.IndexOf('#'); ScienceUtil.GetExperimentFieldsFromScienceID(i > 0 ? s.id.Substring(0, i) : s.id, out body, out sit, out biome); if (!string.IsNullOrEmpty(biome) && seen.Add(biome)) fl.Add(Activator.CreateInstance(lt.GetGenericArguments()[0], biome, KCBiomeMap.Shown(biome))); }
                filters[KCWorlds.OURS] = fl; GameObject g = Instantiate(like.scaledVersion); g.SetActive(true); foreach (Type q in new[] { typeof(ScaledSpaceFader), typeof(MaterialSetDirection), typeof(SphereCollider) }) { Component c = g.GetComponent(q); if (c != null) DestroyImmediate(c); }
                RDPlanetListItemContainer it = Instantiate(__instance.planetListItemPrefab); it.Setup(KCWorlds.OURS, "Other stars", g, false, 0f, 0.8f, 80f, 0, __instance.planetList);
                MethodInfo cb = AccessTools.Method(t, "Cascade"); it.SetSelectionCallback((RDPlanetListItemContainer.SelectionCallback)Delegate.CreateDelegate(typeof(RDPlanetListItemContainer.SelectionCallback), __instance, cb)); __instance.planetList.AddItem(it.GetComponent<KSP.UI.UIListItem>());
            }
            catch (Exception e) { Debug.LogWarning("[KerbalCosmos.Career] archive: " + e.Message); }
        }
    }

    /// <summary>The mod's page in KSP's difficulty settings.</summary>
    public class KCOptions : GameParameters.CustomParameterNode
    {
        [GameParameters.CustomParameterUI("Probes at other stars look after themselves", toolTip = "Home is light years away and no antenna reaches it. With this on, probe cores there can be flown as if they had a signal. A probe with a signal needs no help.")]
        public bool ownProbes = true;
        [GameParameters.CustomParameterUI("Warp rings carry messages home", toolTip = "A craft with a warp ring and an antenna has a link home from any star, and hands on the signals of craft near it. Off: science from other stars has to be brought home.")]
        public bool ringLink = true;
        [GameParameters.CustomIntParameterUI("Science at other stars, percent", minValue = 25, maxValue = 300, stepSize = 25, toolTip = "Reports from other stars are worth about as much as those from the far planets at home (100 percent).")]
        public int science = 100;
        public override string Title { get { return "At other stars"; } }
        public override string Section { get { return "Kerbal Cosmos"; } }
        public override string DisplaySection { get { return "Kerbal Cosmos"; } }
        public override int SectionOrder { get { return 1; } }
        public override GameParameters.GameMode GameMode { get { return GameParameters.GameMode.ANY; } }
        public override bool HasPresets { get { return true; } }
        public override void SetDifficultyPreset(GameParameters.Preset p) { ownProbes = true; ringLink = p != GameParameters.Preset.Hard; science = 100; }
        public static KCOptions Now { get { try { return HighLogic.CurrentGame != null ? HighLogic.CurrentGame.Parameters.CustomParams<KCOptions>() : null; } catch (Exception) { return null; } } }
    }
}
