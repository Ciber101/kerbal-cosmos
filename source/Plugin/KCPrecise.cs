// KerbalCosmos: KSP's ground in double precision.
// KSP was made for planets of 600 km. It works out where the corners of a ground tile (a quad of 15 x 15 vertices) lie in single
// precision, counted from the planet's centre: at the size of the Earth that is half a metre off, differently for every tile.
// Neighbouring tiles then miss each other (hairline gaps along their edges, steps a wheel notices), and every time KSP moves its
// origin and the craft slows down it works the tiles out again: the ground under a landed craft jumps by up to half a metre.
// Here the same numbers in double precision, on every planet: directions of the vertices from whole numbers (a tile's place in the
// cube face), vertices counted from the tile's own place, and that place from the planet's exact position.
using System;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace KerbalCosmos
{
    [KSPAddon(KSPAddon.Startup.Instantly, true)]
    public class KCPrecise : MonoBehaviour
    {
        static bool on; static Action<PQ, Vector3d> precise;                    // sets PQ.PrecisePosition (private)
        void Awake()
        {
            try
            {
                FieldInfo pf = AccessTools.Field(typeof(PQ), "PrecisePosition"); var h = new Harmony("KerbalCosmos.Precise"); Type me = typeof(KCPrecise);
                MethodInfo a = AccessTools.Method(typeof(PQ), "SetupQuad"), b = AccessTools.Method(typeof(PQ), "PreciseUpdateSubQuadsPosition"), c = AccessTools.Method(typeof(PQS), "BuildVertexSurfaceRelative"), d = AccessTools.Method(typeof(PQS), "Mod_OnVertexBuildHeight");
                if (pf == null || a == null || b == null || c == null || d == null) { Debug.LogWarning("[KerbalCosmos.Terrain] ground in double precision: this KSP is different, left alone"); return; }
                var dm = new DynamicMethod("kc_precise", typeof(void), new[] { typeof(PQ), typeof(Vector3d) }, typeof(PQ), true); ILGenerator il = dm.GetILGenerator(); il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldarg_1); il.Emit(OpCodes.Stfld, pf); il.Emit(OpCodes.Ret); precise = (Action<PQ, Vector3d>)dm.CreateDelegate(typeof(Action<PQ, Vector3d>));
                h.Patch(d, prefix: new HarmonyMethod(me, "Direction")); h.Patch(c, prefix: new HarmonyMethod(me, "Vertex")); h.Patch(b, prefix: new HarmonyMethod(me, "Again")); h.Patch(a, postfix: new HarmonyMethod(me, "Placed"));
                on = true; Debug.Log("[KerbalCosmos.Terrain] ground in double precision");
            }
            catch (Exception e) { Debug.LogWarning("[KerbalCosmos.Terrain] ground in double precision: " + e.Message); }
        }

        // ---- the direction of a vertex: the cube face spans -1..1, a tile of level n is 2 / 2^n wide, all of it whole fractions of two
        static double[] gx = new double[0], gz = new double[0]; static PQ lastQ; static Vector3d lastAt, C, U, V; static int lastLevel = -1;
        static double R(double v) { return Math.Round(v); }
        static void Tile(PQ q)
        {
            int n = PQS.cacheVertCount, side = PQS.cacheSideVertCount - 1;
            if (gx.Length != n) { gx = new double[n]; gz = new double[n]; for (int i = 0; i < n; i++) { gx[i] = R((PQS.cacheVerts[i].x + 0.5) * side) / side - 0.5; gz[i] = R((PQS.cacheVerts[i].z + 0.5) * side) / side - 0.5; } }
            QuaternionD p = (q.quadRoot != null ? q.quadRoot : q).planeRotation; Vector3d u = p * Vector3d.right, v = p * Vector3d.forward, w = p * Vector3d.up; double s = 2.0 / (1L << q.subdivision); Vector3d c = q.positionPlanePosition;
            U = new Vector3d(R(u.x), R(u.y), R(u.z)) * s; V = new Vector3d(R(v.x), R(v.y), R(v.z)) * s; C = new Vector3d(Snap(c.x, w.x, s, q.subdivision), Snap(c.y, w.y, s, q.subdivision), Snap(c.z, w.z, s, q.subdivision));
            lastQ = q; lastAt = c; lastLevel = q.subdivision;
        }
        static double Snap(double c, double normal, double s, int level) { return Math.Abs(normal) > 0.5 ? R(normal) : level == 0 ? 0 : (R((c + 1) / s - 0.5) + 0.5) * s - 1; }
        /// <summary>The exact direction of vertex i of a tile from the planet's centre.</summary>
        public static Vector3d Dir(PQ q, int i)
        {
            if (!ReferenceEquals(q, lastQ) || q.subdivision != lastLevel || q.positionPlanePosition.x != lastAt.x || q.positionPlanePosition.y != lastAt.y || q.positionPlanePosition.z != lastAt.z || gx.Length != PQS.cacheVertCount) Tile(q);
            double x = gx[i], z = gz[i]; return new Vector3d(C.x + U.x * x + V.x * z, C.y + U.y * x + V.y * z, C.z + U.z * x + V.z * z).normalized;
        }
        /// <summary>The directions of all vertices of a tile, as KSP will ask for them.</summary>
        public static void Dirs(PQ q, Vector3d[] d, int n)
        {
            if (on) { for (int i = 0; i < n; i++) d[i] = Dir(q, i); return; }
            Matrix4x4 m = q.quadMatrix; Vector3[] cv = PQS.cacheVerts; for (int i = 0; i < n; i++) d[i] = ((Vector3d)m.MultiplyPoint3x4(cv[i])).normalized;      // exactly as PQS.BuildQuad
        }

        public static void Direction(PQS.VertexBuildData data) { PQ q = data.buildQuad; if (q != null && (uint)data.vertIndex < (uint)PQS.cacheVertCount) data.directionFromCenter = Dir(q, data.vertIndex); }
        // a tile of the finest level hangs in the world by itself (KSP moves each one with the origin, in double precision): counted
        // from its exact place. The coarser ones, far away, hang on the planet: counted from the place they really got there.
        static bool Own(PQ q) { return q.quadRoot != null && q.subdivision == q.sphereRoot.maxLevel; }
        public static bool Vertex(PQS __instance, PQS.VertexBuildData data)
        {
            PQ q = data.buildQuad; if (q == null || q.sphereRoot == null) return true;
            Vector3d v = data.directionFromCenter * data.vertHeight; PQS.verts[data.vertIndex] = v; q.verts[data.vertIndex] = v - (Own(q) ? q.positionPlanet : (Vector3d)q.quadTransform.localPosition); return false;
        }
        public static void Placed(PQ __instance) { PQ q = __instance; if (q.sphereRoot != null && q.sphereRoot.surfaceRelativeQuads && Own(q)) Place(q); }
        public static bool Again(PQ __instance)
        {
            PQ q = __instance; if (q.sphereRoot == null || !q.sphereRoot.surfaceRelativeQuads || !Own(q)) return true; Place(q); return false;
        }
        static void Place(PQ q)
        {
            Transform t = q.sphereRoot.transform; Vector3d P = q.sphereRoot.PrecisePosition, T = t.position; if ((P - T).sqrMagnitude > 25 + 1e-12 * T.sqrMagnitude) P = T;      // KSP has not told it yet
            Quaternion r = t.rotation; double L = Math.Sqrt((double)r.x * r.x + (double)r.y * r.y + (double)r.z * r.z + (double)r.w * r.w); var rd = new QuaternionD(r.x / L, r.y / L, r.z / L, r.w / L);
            Vector3d w = P + rd * q.positionPlanet; precise(q, w); q.quadTransform.position = w; q.quadTransform.rotation = r;
        }
    }
}
