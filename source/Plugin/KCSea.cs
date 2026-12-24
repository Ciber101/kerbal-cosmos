// KerbalCosmos: the seas of our planets without Scatterer.
// KSP lets craft float on them, but nothing drew the water: one looked down on a dry sea floor. Here is a surface of our own: a net of
// rings around the point under the camera, bent like the planet, as far as the horizon. Its colours are worked out point by point: dark
// water looked into from above, the sky's reflection towards the horizon, the star's glint. (Under water KSP's own fog does the rest.)
using System;
using System.Collections.Generic;
using UnityEngine;

namespace KerbalCosmos
{
    [KSPAddon(KSPAddon.Startup.Flight, false)]
    [DefaultExecutionOrder(31000)]   // after the camera has its place for this frame
    public class KCSea : MonoBehaviour
    {
        const int N = 60, M = 72; const double TILE = 90;
        GameObject go; Mesh mesh; Material mat; MeshRenderer mr; Vector3[] vs; Color[] cs; Vector2[] uv; CelestialBody of; double alt0 = double.NaN; Vector3d sun0; float next; double u0, v0; bool shifts; static Texture2D ripple;
        void OnDestroy() { if (go != null) Destroy(go); if (mesh != null) Destroy(mesh); if (mat != null) Destroy(mat); }
        void Off() { if (go != null && go.activeSelf) go.SetActive(false); }
        void LateUpdate()
        {
            try
            {
                Vessel v = FlightGlobals.ActiveVessel; CelestialBody b = v != null ? v.mainBody : null; Camera c = FlightCamera.fetch != null ? FlightCamera.fetch.mainCamera : null;
                if (KCSkies.DrawsSeas || b == null || c == null || !b.ocean || !KCCam.IsProxy(b) || MapView.MapIsEnabled || b.pqsController == null || !b.pqsController.isActive) { Off(); return; }
                Vector3d p = c.transform.position, r = p - b.position; double R = b.Radius, a = r.magnitude - R; if (a > 0.08 * R || a < -4000) { Off(); return; }
                if (go == null) Make(b.pqsController.gameObject.layer); if (go == null) return; if (!go.activeSelf) go.SetActive(true);
                Vector3d up = r / (R + a), n = Vector3d.Exclude(up, b.transform.up).normalized, e = Vector3d.Cross(up, n), s = KCSuns.DirToStar(b, p); if (n.sqrMagnitude < 0.5) { n = Vector3d.Exclude(up, b.transform.right).normalized; e = Vector3d.Cross(up, n); }
                go.transform.position = b.position + up * R; go.transform.rotation = Quaternion.LookRotation(n, up);
                Vector3d sl = new Vector3d(Vector3d.Dot(s, e), Vector3d.Dot(s, up), Vector3d.Dot(s, n)); double h = Math.Max(1.0, Math.Abs(a));
                if (of != b || double.IsNaN(alt0) || Math.Abs(a - alt0) > 0.015 * h || (sl - sun0).sqrMagnitude > 2e-5 || Time.unscaledTime > next) { of = b; alt0 = a; sun0 = sl; next = Time.unscaledTime + 1f; Shape(b, R, a, sl); }
                // the ripples stay where they are on the sea while the net goes along with the camera
                double la, lo, al; b.GetLatLonAlt(p, out la, out lo, out al); double x = lo * Math.PI / 180 * R * Math.Cos(la * Math.PI / 180) + 0.7 * Planetarium.GetUniversalTime() % (TILE * 1000), y = la * Math.PI / 180 * R; u0 = x / TILE; v0 = y / TILE; if (shifts) mat.mainTextureOffset = new Vector2((float)(u0 - Math.Floor(u0)), (float)(v0 - Math.Floor(v0)));
            }
            catch (Exception ex) { if (!said) { said = true; Debug.LogWarning("[KerbalCosmos.Sea] " + ex); } Off(); }
        }
        static bool said;

        void Make(int layer)
        {
            Shader sh = Shader.Find("KSP/Particles/Alpha Blended") ?? Shader.Find("Legacy Shaders/Particles/Alpha Blended") ?? Shader.Find("Particles/Alpha Blended"); shifts = sh != null; if (sh == null) sh = Shader.Find("Sprites/Default"); if (sh == null) return;
            go = new GameObject("KC sea"); go.layer = 15; mesh = new Mesh { name = "KC sea" }; mesh.MarkDynamic(); vs = new Vector3[N * M + 1]; cs = new Color[vs.Length]; uv = new Vector2[vs.Length]; var ix = new List<int>(N * M * 6);
            for (int j = 0; j < M; j++) { int k = (j + 1) % M; ix.Add(0); ix.Add(1 + j); ix.Add(1 + k); }
            for (int i = 0; i + 1 < N; i++) for (int j = 0; j < M; j++) { int k = (j + 1) % M, q = 1 + i * M; ix.Add(q + j); ix.Add(q + M + j); ix.Add(q + M + k); ix.Add(q + j); ix.Add(q + M + k); ix.Add(q + k); }
            mesh.vertices = vs; mesh.triangles = ix.ToArray(); go.AddComponent<MeshFilter>().sharedMesh = mesh; mat = new Material(sh) { name = "KC sea", mainTexture = Ripple() }; mat.renderQueue = 2990; mr = go.AddComponent<MeshRenderer>(); mr.sharedMaterial = mat; mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off; mr.receiveShadows = false;
        }
        // gentle light and dark spots that join up with themselves
        static Texture2D Ripple()
        {
            if (ripple != null) return ripple; const int W = 128; var t = new Texture2D(W, W, TextureFormat.RGBA32, true) { wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Trilinear, anisoLevel = 6, name = "KC ripples" }; var px = new Color[W * W]; var rnd = new System.Random(11); var w = new double[14, 4];
            for (int i = 0; i < 14; i++) { int k = 2 + i; double an = 0.5 + rnd.NextDouble() * 1.6; w[i, 0] = Math.Round(k * Math.Cos(an)); w[i, 1] = Math.Round(k * Math.Sin(an)); w[i, 2] = rnd.NextDouble() * 6.283; w[i, 3] = 1.0 / Math.Sqrt(k); }
            for (int y = 0; y < W; y++) for (int x = 0; x < W; x++) { double q = 0; for (int i = 0; i < 14; i++) q += w[i, 3] * Math.Sin(6.28318530718 * (w[i, 0] * x + w[i, 1] * y) / W + w[i, 2]); float g = Mathf.Clamp01(0.86f + 0.07f * (float)q); px[y * W + x] = new Color(g, g, g, 1f); }
            t.SetPixels(px); t.Apply(true, true); return ripple = t;
        }

        void Shape(CelestialBody b, double R, double a, Vector3d s)
        {
            double h = Math.Max(1.5, Math.Abs(a)), far = 1.02 * Math.Sqrt(2 * R * h + h * h) + 2500, st = Math.Max(3, 0.25 * h), g = 1 + far / st; KCPlanets.Body kb = KCProxies.BodyOf(b); Color star = KCProxies.Bound != null ? KCSuns.LightColor(KCProxies.Bound.teff) : Color.white, hue = kb != null ? kb.ca : new Color(0.4f, 0.6f, 1f);
            Color air = KCSkies.Filter(b.position + (Vector3d)(go.transform.up) * (R + Math.Max(0, a)), KCSuns.DirToStar(b, go.transform.position)); double el = s.y, day = Math.Max(0, Math.Min(1, (el + 0.16) / 0.5)); day = day * day * (3 - 2 * day); float fade = b.pqsController.surfaceMaterial != null && b.pqsController.surfaceMaterial.HasProperty("_PlanetOpacity") ? 1f - b.pqsController.surfaceMaterial.GetFloat("_PlanetOpacity") : 1f;
            float mx = Mathf.Max(0.05f, Mathf.Max(hue.r, Mathf.Max(hue.g, hue.b))); Color sky = Color.Lerp(new Color(hue.r / mx, hue.g / mx, hue.b / mx), Color.white, 0.35f) * star * (float)(0.02 + 0.7 * day), deep = new Color(0.025f, 0.085f, 0.15f) * (float)(0.06 + 0.94 * day); bool below = a < 0;
            for (int i = 0; i < N; i++)
            {
                double d = st * (Math.Pow(g, (i + 1.0) / N) - 1), th = d / R, sn = Math.Sin(th), cn = Math.Cos(th), hs = Math.Sin(0.5 * th), y = -2 * R * hs * hs;
                for (int j = 0; j < M; j++)
                {
                    double an = 2 * Math.PI * j / M, ca = Math.Cos(an), sa = Math.Sin(an); int k = 1 + i * M + j; double vx = R * sn * ca, vz = R * sn * sa; vs[k] = new Vector3((float)vx, (float)y, (float)vz); uv[k] = new Vector2((float)(d * ca / TILE), (float)(d * sa / TILE));
                    double wx = vx, wy = y - a, wz = vz, l = Math.Sqrt(wx * wx + wy * wy + wz * wz); wx /= l; wy /= l; wz /= l; double nx = sn * ca, ny = cn, nz = sn * sa, co = Math.Abs(wx * nx + wy * ny + wz * nz), f = Math.Pow(1 - Math.Max(0.05, co), 4), sp = 0;
                    if (el > -0.05 && !below) { double hx = s.x - wx, hy = s.y - wy, hz = s.z - wz, hl = Math.Sqrt(hx * hx + hy * hy + hz * hz); if (hl > 1e-6) sp = Math.Pow(Math.Max(0, (hx * nx + hy * ny + hz * nz) / hl), 260) * (0.25 + 0.75 * f) * 1.3; }
                    float ff = (float)f, q = (float)sp; Color c = Color.Lerp(deep, sky, ff * 0.85f); c.r += air.r * star.r * q; c.g += air.g * star.g * q; c.b += air.b * star.b * q; c.a = (below ? 0.35f : Mathf.Lerp(0.88f, 1f, Mathf.Min(1f, ff * 2 + (float)(d / 4000)))) * fade; cs[k] = c;
                }
            }
            vs[0] = Vector3.zero; uv[0] = Vector2.zero; Color c0 = deep; c0.a = (below ? 0.35f : 0.88f) * fade; cs[0] = c0; mesh.vertices = vs; mesh.colors = cs; mesh.uv = uv; mesh.bounds = new Bounds(Vector3.zero, Vector3.one * (float)(4 * far));
        }
    }
}
