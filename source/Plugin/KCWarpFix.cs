// KerbalCosmos: PersistentThrust 1.7.5 time warp fix (Harmony, PersistentThrust itself untouched).
// KSP.log (WarpDiag): after every '.' press TimeWarp.setRate(1) succeeded and in the same frame
// PersistentEngine.OnUpdate -> SetThrottle(throttle, returnToRealTime: true) -> TimeWarp.SetRate(0, instant) threw it back,
// then again every frame. PersistentEngine keeps its 'warpToReal' state up and calls SetRate(0) for as long as it is up,
// so warp only worked when that state happened to be down. Its intended uses: a throttle key pressed during warp drops
// to real time (SetThrottleAfterKey), and the frames right after warp ends re-apply the throttle while the vessel is
// still packed. Here SetRate(0) is only allowed for the first, and the stuck state is cleared once the vessel is
// unpacked at 1x (the re-apply has nothing left to do then).
using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace KerbalCosmos
{
    [KSPAddon(KSPAddon.Startup.Instantly, true)]
    public class KCWarpFix : MonoBehaviour
    {
        static FieldInfo fWarpToReal; static float keyTime = -100f; static int logged;

        void Awake()
        {
            try
            {
                Type t = AccessTools.TypeByName("PersistentThrust.PersistentEngine");
                if (t == null) { Debug.Log("[KerbalCosmos.WarpFix] PersistentThrust not installed: nothing to fix"); return; }
                MethodInfo st = AccessTools.Method(t, "SetThrottle"), sk = AccessTools.Method(t, "SetThrottleAfterKey");
                fWarpToReal = AccessTools.Field(t, "warpToReal");
                if (st == null || sk == null || fWarpToReal == null) { Debug.LogWarning("[KerbalCosmos.WarpFix] PersistentThrust changed (methods not found): not patched"); return; }
                var h = new Harmony("KerbalCosmos.WarpFix");
                h.Patch(st, prefix: new HarmonyMethod(typeof(KCWarpFix), "SetThrottlePrefix"));
                h.Patch(sk, prefix: new HarmonyMethod(typeof(KCWarpFix), "AfterKeyPrefix"));
                Debug.Log("[KerbalCosmos.WarpFix] PersistentThrust patched: it no longer cancels time warp unless a throttle key asks for it");
            }
            catch (Exception e) { Debug.LogWarning("[KerbalCosmos.WarpFix] patch failed: " + e.Message); }
        }

        // a throttle key during warp: PersistentThrust's own "return to real time after key pressed"
        static void AfterKeyPrefix(bool returnToRealTime) { if (returnToRealTime) keyTime = Time.unscaledTime; }

        static void SetThrottlePrefix(PartModule __instance, ref bool returnToRealTime)
        {
            if (!returnToRealTime) return;
            if (Time.unscaledTime - keyTime < 1f && __instance.vessel == FlightGlobals.ActiveVessel) return;   // asked for by a key
            returnToRealTime = false;
            Vessel v = __instance.vessel;
            bool clear = v != null && !v.packed && TimeWarp.CurrentRateIndex == 0;
            if (clear) fWarpToReal.SetValue(__instance, false);
            if (logged < 10) { logged++; Debug.Log("[KerbalCosmos.WarpFix] blocked PersistentThrust's warp reset (" + (__instance.part != null ? __instance.part.partInfo.title : "?") + ", packed " + (v != null && v.packed) + ", warp " + TimeWarp.CurrentRateIndex + (clear ? ", stuck state cleared" : "") + ")"); }
        }
    }
}

namespace KerbalCosmos
{
    /// <summary>Hard limits on time warp. A custom BetterTimeWarp rate of ~6e21x pushed game time to 5e17 s (17 billion
    /// years) in seconds and crashed KSP; KSP's date formatter overflows (int years) past ~6.8e16 s, after which the save
    /// no longer showed in the load list. Rates are capped at 1e10x and game time at 3e12 s (~95,000 years): beyond that a double can no longer
    /// hold KSP's 0.02 s physics step accurately (time stops advancing near 1e16 s). Far travel is the warp drive (Alt+J).</summary>
    [KSPAddon(KSPAddon.Startup.EveryScene, false)]
    public class KCWarpCap : MonoBehaviour
    {
        public const double MAX_RATE = 1e10, MAX_UT = 3e12;
        static float lastMsg = -100f;

        void Update()
        {
            TimeWarp tw = TimeWarp.fetch;
            if (tw == null || Planetarium.fetch == null || TimeWarp.CurrentRateIndex == 0) return;
            double ut = Planetarium.GetUniversalTime(), rate = TimeWarp.CurrentRate;
            bool overUT = ut + rate * 2.0 > MAX_UT;
            if (rate <= MAX_RATE && !overUT) return;
            int idx = 0;
            float[] rates = tw.Mode == TimeWarp.Modes.HIGH ? tw.warpRates : tw.physicsWarpRates;
            if (!overUT && rates != null)
                for (int i = 0; i < rates.Length; i++) if (rates[i] <= MAX_RATE) idx = i;
            TimeWarp.SetRate(idx, true);
            if (Time.unscaledTime - lastMsg > 3f)
            {
                lastMsg = Time.unscaledTime;
                string why = overUT ? "game time is at its limit (~95,000 years; KSP's physics clock loses precision past it). For the long years between the stars there is the universe clock; for the hurried, a warp ring" : "faster than 10 billion x breaks KSP's clock and saves";
                ScreenMessages.PostScreenMessage("Time warp limited: " + why, 4f);
                Debug.Log("[KerbalCosmos.WarpCap] warp " + rate.ToString("0.###E+0") + "x at UT " + ut.ToString("0.###E+0") + " -> index " + idx + " (" + why + ")");
            }
        }
    }

    /// <summary>KSP's date and duration texts use int years and overflowed (exceptions, garbage, a save missing from the
    /// load list) for huge times, e.g. the period of a proxy star's orbit around the Sun (~1e19 s). Every string method of
    /// whatever date formatter is active (stock, RSS, Kronometer...) prints such times in years with doubles instead.</summary>
    [KSPAddon(KSPAddon.Startup.EveryScene, false)]
    public class KCDateFix : MonoBehaviour
    {
        const double LIMIT = 1e14;   // ~3 million years: below every formatter's int range
        static readonly System.Collections.Generic.HashSet<Type> done = new System.Collections.Generic.HashSet<Type>();
        static Harmony h;

        void Start()
        {
            try
            {
                object f = KSPUtil.dateTimeFormatter; if (f == null) return;
                Type t = f.GetType(); if (done.Contains(t)) return; done.Add(t);
                if (h == null) h = new Harmony("KerbalCosmos.DateFix");
                int n = 0;
                foreach (MethodInfo m in t.GetMethods(BindingFlags.Public | BindingFlags.Instance))
                {
                    if (m.ReturnType != typeof(string) || m.IsAbstract || m.DeclaringType == typeof(object)) continue;
                    ParameterInfo[] ps = m.GetParameters();
                    if (ps.Length == 0 || ps[0].ParameterType != typeof(double)) continue;
                    try { h.Patch(m, prefix: new HarmonyMethod(typeof(KCDateFix), "Pre")); n++; }
                    catch (Exception e) { Debug.LogWarning("[KerbalCosmos.DateFix] " + t.Name + "." + m.Name + ": " + e.Message); }
                }
                Debug.Log("[KerbalCosmos.DateFix] " + t.FullName + ": " + n + " date/time texts safe for huge times");
            }
            catch (Exception e) { Debug.LogError("[KerbalCosmos.DateFix] " + e); }
        }

        static bool Pre(object[] __args, ref string __result)
        {
            if (__args == null || __args.Length == 0 || !(__args[0] is double)) return true;
            double t = (double)__args[0];
            if (Math.Abs(t) < LIMIT) return true;                                            // NaN fails this too: handled below
            __result = Big(t);
            return false;
        }

        public static string Big(double t)
        {
            if (double.IsNaN(t)) return "NaN";
            if (double.IsInfinity(t)) return t > 0 ? "∞" : "-∞";
            double yearS = 365.25 * 86400;
            try { int y = KSPUtil.dateTimeFormatter.Year; if (y > 0) yearS = y; } catch (Exception) { }
            double y0 = Math.Abs(t) / yearS;
            string s = y0 < 1e9 ? y0.ToString("#,0", System.Globalization.CultureInfo.InvariantCulture) + " y"
                     : y0 < 1e12 ? (y0 / 1e9).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) + " billion y"
                     : y0.ToString("0.###e+0", System.Globalization.CultureInfo.InvariantCulture) + " y";
            return (t < 0 ? "-" : "") + s;
        }
    }
}
