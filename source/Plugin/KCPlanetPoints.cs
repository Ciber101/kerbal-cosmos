// KerbalCosmos: planets and moons as points of reflected sunlight inside the solar system (scaled scene, < 100 AU).
// layer is drawn behind KSP's scaled scene, so points there vanished behind Saturn and its rings when a moon passed in
// front, and a body's own sub-pixel mesh darkened the middle of its point. Here each body gets a camera-facing quad in the
// scaled scene itself, just in front of the body: depth-tested against the other bodies, sorted with the rings, and faded
// out while the body's disc grows from 0.5 to 2 px (crossfade with the mesh). Beyond 100 AU the scaled scene is hidden and
// KCStars draws the points instead.
// Brightness: flux relative to the Sun at 1 AU = p Phi(a) (R / D)^2 (1 AU / d_sun)^2 -> apparent magnitude, p geometric
// albedo, Phi the Lambert phase function.
using System;
using System.Collections.Generic;
using UnityEngine;

namespace KerbalCosmos
{
    [KSPAddon(KSPAddon.Startup.Flight, false)]
    public class KCPlanetPoints : MonoBehaviour
    {
        class Pt { public CelestialBody b; public GameObject go; public Material mat; }
        readonly List<Pt> pts = new List<Pt>();
        static Mesh quad; static Texture2D dot;
        const double AU = 1.495978707e11;

        void Start()
        {
            if (FlightGlobals.Bodies == null) return;
            if (quad == null)
            {
                quad = new Mesh();
                quad.vertices = new[] { new Vector3(-0.5f, -0.5f, 0), new Vector3(0.5f, -0.5f, 0), new Vector3(-0.5f, 0.5f, 0), new Vector3(0.5f, 0.5f, 0) };
                quad.uv = new[] { new Vector2(0, 0), new Vector2(1, 0), new Vector2(0, 1), new Vector2(1, 1) };
                quad.triangles = new[] { 0, 2, 1, 1, 2, 3 };
                quad.bounds = new Bounds(Vector3.zero, Vector3.one * 1e6f);
            }
            if (dot == null)
            {
                const int N = 64; dot = new Texture2D(N, N, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp };
                var px = new Color32[N * N];
                for (int y = 0; y < N; y++) for (int x = 0; x < N; x++)
                    {
                        float dx = (x + 0.5f) / N * 2 - 1, dy = (y + 0.5f) / N * 2 - 1, r = Mathf.Sqrt(dx * dx + dy * dy);
                        float a = r >= 1 ? 0 : Mathf.Clamp01(1f / ((1f + 6f * r) * (1f + 6f * r)) - 0.02f) * (1 - r);
                        px[y * N + x] = new Color32(255, 255, 255, (byte)(255 * Mathf.Clamp01(a)));
                    }
                dot.SetPixels32(px); dot.Apply();
            }
            Shader sh = Shader.Find("Sprites/Default") ?? Shader.Find("Legacy Shaders/Particles/Alpha Blended") ?? Shader.Find("KSP/Particles/Alpha Blended");   // KSP/Alpha/Unlit Transparent drew black squares
            if (sh == null) { Debug.LogWarning("[KerbalCosmos.PlanetPoints] no shader: planet points off"); return; }
            CelestialBody sun = FlightGlobals.Bodies[0];
            foreach (CelestialBody b in FlightGlobals.Bodies)
            {
                if (b == sun || b.scaledBody == null || b.bodyName.StartsWith("KC_")) continue;   // proxies: drawn by KCPlanets
                var go = new GameObject("KC point " + b.bodyName) { layer = 10 };
                go.AddComponent<MeshFilter>().sharedMesh = quad;
                var mr = go.AddComponent<MeshRenderer>();
                var mat = new Material(sh) { mainTexture = dot, renderQueue = 3100 };
                mr.sharedMaterial = mat; mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off; mr.receiveShadows = false;
                go.SetActive(false);
                pts.Add(new Pt { b = b, go = go, mat = mat });
            }
            Camera.onPreCull += PreCull;
            Debug.Log("[KerbalCosmos.PlanetPoints] " + pts.Count + " planet/moon points ready (shader " + sh.name + ")");
        }

        void OnDestroy()
        {
            Camera.onPreCull -= PreCull;
            foreach (Pt p in pts) { if (p.go != null) Destroy(p.go); if (p.mat != null) Destroy(p.mat); }
            pts.Clear();
        }

        void PreCull(Camera c)
        {
            if (ScaledCamera.Instance == null || c != ScaledCamera.Instance.cam) return;
            bool on = KCCam.Active && !KCCam.IsFar && !MapView.MapIsEnabled;
            CelestialBody sun = FlightGlobals.Bodies[0];
            Vector3 camS = c.transform.position; float H = Mathf.Max(1, c.pixelHeight), tanF = Mathf.Tan(c.fieldOfView * 0.5f * Mathf.Deg2Rad);
            double inv = ScaledSpace.InverseScaleFactor;
            foreach (Pt p in pts)
            {
                if (!on || p.b.scaledBody == null) { if (p.go.activeSelf) p.go.SetActive(false); continue; }
                Vector3 bodyS = p.b.scaledBody.transform.position;
                Vector3 toB = bodyS - camS; float Ds = toB.magnitude; double Rs = p.b.Radius * inv;
                if (Ds <= Rs * 1.05) { if (p.go.activeSelf) p.go.SetActive(false); continue; }
                double pix = Rs / Ds * H * 0.5 / tanF;
                float fade = Mathf.Clamp01((float)((2.0 - pix) / 1.5));
                // brightness (world metres)
                double D = Ds / inv, ds = (p.b.position - sun.position).magnitude;
                Vector3d toSun = (sun.position - p.b.position).normalized, toCam = (-(Vector3d)toB).normalized;
                double a = Math.Acos(Math.Max(-1, Math.Min(1, Vector3d.Dot(toSun, toCam))));
                double phase = (Math.Sin(a) + (Math.PI - a) * Math.Cos(a)) / Math.PI;
                float alb = KCStars.Albedo(p.b.bodyName);
                double flux = alb * phase * (p.b.Radius / D) * (p.b.Radius / D) * (AU / ds) * (AU / ds);
                double m = flux > 0 ? -26.74 - 2.5 * Math.Log10(flux) : 99;
                // point look: full intensity at magnitude 1 and brighter (bigger as it gets brighter), fading to nothing by ~7
                float inten = Mathf.Clamp01((float)Math.Pow(10, -0.4 * (m - 1.0))) * fade;
                if (inten < 0.004f) { if (p.go.activeSelf) p.go.SetActive(false); continue; }
                float rpx = 3f + 1.2f * Mathf.Clamp((float)(1.0 - m), 0f, 8f);
                Vector3 dir = toB / Ds;
                Vector3 pos = bodyS - dir * (float)(Rs * 1.02);                              // just in front of the body
                float dPos = Ds - (float)(Rs * 1.02);
                float size = 2f * rpx * dPos * 2f * tanF / H;
                p.go.transform.position = pos; p.go.transform.rotation = c.transform.rotation; p.go.transform.localScale = new Vector3(size, size, size);
                p.mat.color = new Color(1f, 0.97f, 0.92f, inten);
                if (!p.go.activeSelf) p.go.SetActive(true);
            }
        }
    }
}
