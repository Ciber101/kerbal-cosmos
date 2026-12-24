// KerbalCosmos: things that run every frame and go wrong. One fault must not take everything after it along, and must not write the
// log full sixty times a second (that alone makes KSP stutter): the first three of a kind are written whole, then one line a minute.
using System;
using System.Collections.Generic;
using UnityEngine;

namespace KerbalCosmos
{
    public static class KCOops
    {
        class Kind { public int n; public float next; }
        static readonly Dictionary<string, Kind> kinds = new Dictionary<string, Kind>();
        public static void Log(string at, Exception e)
        {
            string k = at + e.GetType().Name; Kind q; lock (kinds) { if (!kinds.TryGetValue(k, out q)) kinds[k] = q = new Kind(); q.n++; }
            if (q.n <= 3) { Debug.LogError("[KerbalCosmos." + at + "] " + e); return; } float now = Time.unscaledTime; if (now < q.next) return; q.next = now + 60; Debug.LogError("[KerbalCosmos." + at + "] " + e.Message + " (" + q.n + " times by now)");
        }
        /// <summary>Several steps of one frame, each on its own. The delegates are kept by the caller: nothing new is made here.</summary>
        public static void Run(string[] names, Action[] steps) { for (int i = 0; i < steps.Length; i++) try { steps[i](); } catch (Exception e) { Log(names[i], e); } }
    }
}
