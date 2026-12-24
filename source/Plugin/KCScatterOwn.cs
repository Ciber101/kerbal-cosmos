// KerbalCosmos: rocks of our own, for players without Parallax's scatter pack: lumps with broken faces, grown from a number.
using System;
using System.Collections.Generic;
using UnityEngine;

namespace KerbalCosmos
{
    public static class KCScatterOwn
    {
        static void Ball(int rounds, out List<Vector3> v, out List<int> t)
        {
            const float X = 0.5257311f, Z = 0.8506508f; v = new List<Vector3> { new Vector3(-X, 0, Z), new Vector3(X, 0, Z), new Vector3(-X, 0, -Z), new Vector3(X, 0, -Z), new Vector3(0, Z, X), new Vector3(0, Z, -X), new Vector3(0, -Z, X), new Vector3(0, -Z, -X), new Vector3(Z, X, 0), new Vector3(-Z, X, 0), new Vector3(Z, -X, 0), new Vector3(-Z, -X, 0) };
            t = new List<int> { 0, 1, 4, 0, 4, 9, 9, 4, 5, 4, 8, 5, 4, 1, 8, 8, 1, 10, 8, 10, 3, 5, 8, 3, 5, 3, 2, 2, 3, 7, 7, 3, 10, 7, 10, 6, 7, 6, 11, 11, 6, 0, 0, 6, 1, 6, 10, 1, 9, 11, 0, 9, 2, 11, 9, 5, 2, 7, 11, 2 };
            for (int r = 0; r < rounds; r++)
            {
                var mid = new Dictionary<long, int>(); var n = new List<int>(); List<Vector3> vv = v; Func<int, int, int> half = (a, b) => { long k = a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a; int i; if (mid.TryGetValue(k, out i)) return i; i = vv.Count; vv.Add(((vv[a] + vv[b]) * 0.5f).normalized); mid[k] = i; return i; };
                for (int i = 0; i < t.Count; i += 3) { int a = t[i], b = t[i + 1], c = t[i + 2], ab = half(a, b), bc = half(b, c), ca = half(c, a); n.AddRange(new[] { a, ab, ca, b, bc, ab, c, ca, bc, ab, bc, ca }); }
                t = n;
            }
        }
        // KSP's own trees and cacti (its scatter models are there with every planet pack): near ones as they are, far ones as plain shapes of the same size
        static Dictionary<string, PQSLandControl.LandClassScatter> ksp;
        static PQSLandControl.LandClassScatter Ksp(string name)
        {
            if (ksp == null) { ksp = new Dictionary<string, PQSLandControl.LandClassScatter>(); foreach (PQSLandControl c in Resources.FindObjectsOfTypeAll<PQSLandControl>()) if (c.scatters != null) foreach (var q in c.scatters) if (q != null && q.scatterName != null && q.baseMesh != null && q.baseMesh.isReadable && q.material != null && !ksp.ContainsKey(q.scatterName)) ksp[q.scatterName] = q; }
            PQSLandControl.LandClassScatter s; return ksp.TryGetValue(name, out s) ? s : null;
        }
        public static bool KspMesh(string name, out Vector3[] v, out Vector3[] n, out Vector2[] uv, out int[] t)
        {
            v = n = null; uv = null; t = null; var q = Ksp(name); if (q == null) return false; Mesh m = q.baseMesh; v = m.vertices; n = m.normals; uv = m.uv; t = m.triangles; if (n == null || n.Length != v.Length || uv == null || uv.Length != v.Length) return false;
            float lo = m.bounds.min.y, sink = 0.01f * m.bounds.size.y; for (int i = 0; i < v.Length; i++) { v[i].y -= lo + sink; n[i] = (n[i] * 0.6f + Vector3.up * 0.7f).normalized; } return true;
        }
        public static Texture2D KspTex(string name) { var q = Ksp(name); return q != null ? q.material.mainTexture as Texture2D : null; }
        static void Shape(string name, out Vector3[] v, out Vector3[] n, out Vector2[] uv, out int[] t)
        {
            bool cone = name.StartsWith("cone"); var V = new List<Vector3>(); var T = new List<int>(); const int K = 5; float[] r = cone ? new[] { 0.55f, 2.7f, 0f } : new[] { 1.6f, 11f, 9.5f, 0f }, h = cone ? new[] { 0f, 0.9f, 6.6f } : new[] { 0f, 13f, 21f, 27f };
            for (int j = 0; j < r.Length; j++) for (int i = 0; i < (r[j] > 0 ? K : 1); i++) { float a = 6.2832f * (i + 0.5f * (j & 1)) / K; V.Add(new Vector3(Mathf.Cos(a) * r[j], h[j], Mathf.Sin(a) * r[j])); }
            for (int j = 0; j + 1 < r.Length; j++) for (int i = 0; i < K; i++) { int a = j * K + i, b = j * K + (i + 1) % K; if (r[j + 1] <= 0) T.AddRange(new[] { a, (j + 1) * K, b }); else { int c = (j + 1) * K + i, d = (j + 1) * K + (i + 1) % K; T.AddRange(new[] { a, c, b, b, c, d }); } }
            v = V.ToArray(); t = T.ToArray(); n = new Vector3[v.Length]; uv = new Vector2[v.Length]; float mid = h[h.Length - 1] * 0.45f; for (int i = 0; i < v.Length; i++) { n[i] = (new Vector3(v[i].x, (v[i].y - mid) * 0.6f, v[i].z).normalized + Vector3.up * 0.5f).normalized; uv[i] = new Vector2(v[i].x * 0.05f, v[i].y * 0.05f); }
        }
        /// <summary>name: rockN, slabN (one, about a metre), pebblesN (a handful within six metres). Outward faces are wound as Unity draws them.</summary>
        public static bool Make(string name, out Vector3[] v, out Vector3[] n, out Vector2[] uv, out int[] t)
        {
            if (name.StartsWith("cone") || name.StartsWith("crown")) { Shape(name, out v, out n, out uv, out t); return true; }
            int no = name[name.Length - 1] - '0'; bool slab = name.StartsWith("slab"), many = name.StartsWith("pebbles"); var rnd = new System.Random(name.GetHashCode() * 0 + (slab ? 700 : many ? 300 : 100) + no * 17); Func<float, float, float> R = (a, b) => a + (b - a) * (float)rnd.NextDouble();
            var V = new List<Vector3>(); var N = new List<Vector3>(); var U = new List<Vector2>(); var T = new List<int>();
            for (int k = 0; k < (many ? 9 : 1); k++)
            {
                List<Vector3> bv; List<int> bt; Ball(many ? 1 : 2, out bv, out bt); float size = many ? 0.07f + 0.3f * Mathf.Pow(R(0f, 1f), 2.5f) : 0.55f; Vector3 at = many ? new Vector3(R(-3.2f, 3.2f), 0, R(-3.2f, 3.2f)) : Vector3.zero, stretch = slab ? new Vector3(R(0.9f, 1.3f), R(0.22f, 0.34f), R(0.7f, 1f)) : new Vector3(R(0.8f, 1.2f), R(0.6f, 0.95f), R(0.75f, 1.1f)); float ox = R(0, 50), oy = R(0, 50);
                var cut = new Vector4[slab ? 5 : 8]; for (int i = 0; i < cut.Length; i++) { Vector3 d = new Vector3(R(-1, 1), R(-0.5f, 1), R(-1, 1)).normalized; cut[i] = new Vector4(d.x, d.y, d.z, R(0.62f, 0.92f)); }      // faces where it broke
                var p = new Vector3[bv.Count];
                for (int i = 0; i < p.Length; i++)
                {
                    Vector3 q = bv[i]; q *= 1f + 0.5f * (Mathf.PerlinNoise(q.x * 1.1f + ox + 9, q.y * 1.1f + q.z * 0.7f + oy + 9) - 0.5f) + 0.22f * (Mathf.PerlinNoise(q.z * 2.9f + oy + 9, q.x * 2.9f - q.y * 1.3f + ox + 9) - 0.5f);
                    foreach (Vector4 c in cut) { float o = q.x * c.x + q.y * c.y + q.z * c.z - c.w; if (o > 0) q -= new Vector3(c.x, c.y, c.z) * (o * 0.93f); }
                    p[i] = Vector3.Scale(q, stretch) * size + at + new Vector3(0, stretch.y * size * (slab ? 0.35f : 0.45f), 0);                       // a good part of it in the ground
                }
                var pn = new Vector3[p.Length]; for (int i = 0; i < bt.Count; i += 3) { Vector3 f = Vector3.Cross(p[bt[i + 1]] - p[bt[i]], p[bt[i + 2]] - p[bt[i]]), mid = (p[bt[i]] + p[bt[i + 1]] + p[bt[i + 2]]) / 3f - at; if (Vector3.Dot(f, mid - new Vector3(0, stretch.y * size * 0.45f, 0)) < 0) { int q = bt[i + 1]; bt[i + 1] = bt[i + 2]; bt[i + 2] = q; f = -f; } pn[bt[i]] += f; pn[bt[i + 1]] += f; pn[bt[i + 2]] += f; }
                int b0 = V.Count; for (int i = 0; i < p.Length; i++) { V.Add(p[i]); N.Add(pn[i].sqrMagnitude > 0 ? pn[i].normalized : Vector3.up); U.Add(new Vector2(p[i].x + p[i].z * 0.6f + ox, p[i].y * 1.3f + p[i].z * 0.7f) * 0.55f); } foreach (int i in bt) T.Add(b0 + i);
            }
            v = V.ToArray(); n = N.ToArray(); uv = U.ToArray(); t = T.ToArray(); return true;
        }
        static Texture2D tex;
        /// <summary>A stone's grain: the rock picture of Real Solar System, evened out (its mean one half); a plain speckle without it.</summary>
        public static Texture2D Grain()
        {
            if (tex != null) return tex; const int W = 512; var px = new Color32[W * W]; KCGroundGen.Img m = null;
            try { m = KCGroundGen.Load(System.IO.Path.Combine(KSPUtil.ApplicationRootPath, "GameData/RealSolarSystem/Terrain/PluginData/Rock00.dds"), W); KCGroundGen.Grade(m, 0.7f, 0.12f, 0.15f, 0.05f); } catch (Exception) { m = null; }
            for (int i = 0; i < px.Length; i++) { int x = i % W, y = i / W; if (m != null) { int q = ((y * m.h / W) * m.w + x * m.w / W) * 4; px[i] = new Color32(m.px[q], m.px[q + 1], m.px[q + 2], 255); } else { byte g = (byte)(105 + 45 * Mathf.PerlinNoise(x * 0.09f, y * 0.09f)); px[i] = new Color32(g, g, g, 255); } }
            tex = new Texture2D(W, W, TextureFormat.RGBA32, true) { name = "kcScatter grain", anisoLevel = 4 }; tex.SetPixels32(px); tex.Apply(true, false); tex.Compress(true); tex.Apply(false, true); UnityEngine.Object.DontDestroyOnLoad(tex); return tex;
        }
    }
}
