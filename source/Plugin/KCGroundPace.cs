// KerbalCosmos: how much of a frame the building of ground may take.
// KSP builds ground for up to 80 thousandths of a second in every frame, for as long as something is left to do: twelve frames a second on
// the way down to a planet. On our planets that much only while the ground is behind (after a load, a jump, very fast and low), else a
// sixtieth of a second at most.
using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace KerbalCosmos
{
    [KSPAddon(KSPAddon.Startup.Instantly, true)]
    public class KCGroundPace : MonoBehaviour
    {
        class Of { public float next; public double rough; public bool behind = true; }
        static readonly Dictionary<PQS, Of> all = new Dictionary<PQS, Of>(); static bool told;
        void Awake()
        {
            try { new Harmony("KerbalCosmos.GroundPace").Patch(AccessTools.Method(typeof(PQSMod_CelestialBodyTransform), "OnUpdateFinished"), postfix: new HarmonyMethod(typeof(KCGroundPace), "Post")); }
            catch (Exception e) { Debug.LogWarning("[KerbalCosmos.Terrain] ground pace: " + e.Message); }
        }
        public static string Say(PQS q) { Of o; return all.TryGetValue(q, out o) ? "coarse share " + o.rough.ToString("0.000") + ", " + (q.maxFrameTime * 1000).ToString("0") + " ms a frame" : "never asked"; }
        public static void Post(PQSMod_CelestialBodyTransform __instance)
        {
            try
            {
                PQS q = __instance.sphere; if (q == null || !KCGround.Ours(q) || !q.isActive) return; Of o; if (!all.TryGetValue(q, out o)) all[q] = o = new Of(); if (Time.unscaledTime < o.next) return;
                o.next = Time.unscaledTime + 0.15f; o.rough = Coarse(q, q.visibleAltitude < 60e3 ? Math.Abs(q.targetHeight) : q.visibleAltitude); o.behind = o.rough > 0.06 || o.behind && o.rough > 0.02; if (q.maxFrameTime <= 0.081f) q.maxFrameTime = o.behind ? 0.08f : 0.016f;
            }
            catch (Exception ex) { if (!told) { told = true; Debug.LogWarning("[KerbalCosmos.Terrain] ground pace: " + ex); } }
        }
        // how much of the view (by the size it is seen at) is made of pieces with corners more than two degrees apart
        static readonly Stack<PQ> walk = new Stack<PQ>();
        static double Coarse(PQS q, double height)
        {
            if (q.quads == null) return 1; double bad = 0, sum = 0, side = 0.5 * Math.PI * q.radius / Math.Max(4, PQS.cacheSideVertCount - 1), h = Math.Max(20, height), reach = 1.5 * Math.Sqrt(2 * q.radius * h + h * h); Vector3d t = q.relativeTargetPositionNormalized;
            foreach (PQ r in q.quads) if (r != null) walk.Push(r);
            while (walk.Count > 0)
            {
                PQ p = walk.Pop(); if (p.isSubdivided && p.subNodes != null) { for (int i = 0; i < p.subNodes.Length; i++) if (p.subNodes[i] != null) walk.Push(p.subNodes[i]); continue; }
                double g = Math.Acos(Math.Max(-1, Math.Min(1, Vector3d.Dot(p.positionPlanetRelative, t)))) * q.radius, w = side / (1L << p.subdivision), d = Math.Max(0, g - 7 * w); if (d > reach) continue;
                double r2 = d * d + h * h + 4.9 * w * w, area = 196 * w * w * h / (r2 * Math.Sqrt(r2)); area = Math.Min(area, 3); sum += area; if (w * w > 0.0012 * r2 && p.subdivision < q.maxLevel) bad += area;
            }
            return sum > 0 ? bad / sum : 1;
        }
    }
}
