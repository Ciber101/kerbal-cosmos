// KerbalCosmos: procedural lens flare for the brightest near sun on screen (kc_lens_flare.hlsl): glare with
// diffraction spikes, an anamorphic streak and a string of aperture ghosts and rings along the sun - centre axis.
// It fades in as the sun's apparent magnitude rises from FadeEndMagn to FadeBeginMagn, is hidden when a KSP body
// covers the sun (ray test) and takes the colour that the air of a planet leaves of the star's light.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEngine;

namespace KerbalCosmos
{
    public static class KCLensFlare
    {
        static int prog = -1; static bool ok;
        public static float LensFlareScale = 1f, LensFlareBright = 1f, FadeBeginMagn = -30f, FadeEndMagn = -14f, BloomDynamicRange = 50f;
        // elements: position on the axis (1 = at the sun), size (screen heights), shape (0 glare, 1 ghost, 2 ring, 3 streak), intensity, colour
        static readonly float[,] E = {
            { 1.00f, 0.16f, 0, 1.5f,   1.00f, 0.97f, 0.92f },
            { 0.62f, 0.035f, 1, 0.30f, 1.00f, 0.75f, 0.45f },
            { 0.35f, 0.06f, 1, 0.18f,  0.55f, 1.00f, 0.70f },
            { 0.10f, 0.02f, 1, 0.45f,  0.85f, 0.70f, 1.00f },
            { -0.15f, 0.09f, 1, 0.10f, 0.45f, 0.70f, 1.00f },
            { -0.35f, 0.04f, 1, 0.25f, 1.00f, 0.55f, 0.35f },
            { -0.55f, 0.16f, 2, 0.09f, 1.00f, 1.00f, 1.00f },
            { -0.75f, 0.05f, 1, 0.22f, 0.60f, 0.90f, 0.75f },
            { -1.05f, 0.12f, 1, 0.08f, 0.75f, 0.60f, 1.00f },
            { -1.30f, 0.30f, 2, 0.05f, 1.00f, 1.00f, 1.00f } };
        static readonly float[] cb = new float[8 + 24 * 8];

        public static void Init(string dir)
        {
            try
            {
                string sf = Path.Combine(dir, "Shaders/kc_lens_flare.hlsl");
                if (!File.Exists(sf)) { Debug.Log("[KerbalCosmos.KCLensFlare] shader missing: no lens flares"); return; }
                prog = KCR.KCR_CreateProgram("kc_lens_flare", File.ReadAllText(sf), "", 0);
                if (prog < 0) { Debug.LogWarning("[KerbalCosmos.KCLensFlare] " + KCR.LastError()); return; }
                ok = true;
                Debug.Log("[KerbalCosmos.KCLensFlare] lens flare ready: " + E.GetLength(0) + " elements");
            }
            catch (Exception e) { Debug.LogWarning("[KerbalCosmos.KCLensFlare] init failed: " + e.Message); }
        }

        /// <summary>Draws the flares of the brightest near star (apparent magnitude below FadeEndMagn).</summary>
        public static void Record(Camera c, Matrix4x4 MR, Matrix4x4 P, Vector3d camPc, int[] ids, int n, float solFade)
        {
            if (!ok) return;
            int best = -1; double bestM = FadeEndMagn; Vector3d bestRel = Vector3d.zero; Color32 bestCol = default(Color32);
            for (int k = 0; k < n; k++)
            {
                int id = ids[k];
                if (id == KCCatalog.SolIndex && solFade <= 0f) continue;                 // KSP's Sun (Scatterer has its own flare)
                double x, y, z; KCStars.StarPos(id, out x, out y, out z);
                float L; Color32 col; KCStars.StarLookPublic(id, out L, out col);
                if (L <= 0) continue;
                Vector3d rel = new Vector3d(x - camPc.x, y - camPc.y, z - camPc.z); double d = rel.magnitude;
                double m = 4.83 - 2.5 * Math.Log10(L) + 5 * Math.Log10(Math.Max(d, 1e-12) / 10.0);
                if (id == KCCatalog.SolIndex) m -= 2.5 * Math.Log10(Math.Max(1e-6, solFade));   // cross-fades in with Sol's point
                if (m < bestM) { bestM = m; best = id; bestRel = rel; bestCol = col; }
            }
            if (best < 0) return;
            float fade = Mathf.Clamp01((float)((FadeEndMagn - bestM) / (FadeEndMagn - FadeBeginMagn)));
            // a flare is a point of light too bright for the lens: once the star is a disc, its surface is what one looks at
            float disc = Mathf.Clamp01(((float)(Math.Atan(KCStars.RadiusOf(best) / Math.Max(1.0, bestRel.magnitude * KCCatalog.PC)) * P.m11 * 0.5 * Mathf.Max(1, c.pixelHeight)) - 5f) / 45f);
            fade *= 1f - disc * disc * (3f - 2f * disc); if (fade <= 0f) return;
            // visibility: KSP bodies between the eye and the star. The eye is the view's own (map, Free camera, craft): this camera's
            // place in KSP's world is near the craft whatever you look at, and planets crossing THAT line made the flare blink
            // in the map under time warp. A limb covers it over a quarter of a degree, not in one frame.
            Vector3d dirW = KCCatalog.PcToWorld(bestRel.normalized) - KCCatalog.PcToWorld(Vector3d.zero);   // camPc: local to the frame origin
            dirW = dirW.normalized; Vector3d o; if (!KCCloudMaps.Eye(out o)) o = c.transform.position;
            if (FlightGlobals.Bodies != null)
                foreach (CelestialBody b in FlightGlobals.Bodies)
                {
                    if (b == null || b.isStar || b == KCProxies.Star || b == KCProxies.Galaxy || b == Planetarium.fetch.Sun || b.scaledBody == null) continue;
                    Vector3d oc = b.position - o; double t = Vector3d.Dot(oc, dirW); if (t <= 0) continue;
                    double miss = (oc - dirW * t).magnitude - b.Radius, w = Math.Max(1.0, t * 0.0045);
                    if (miss < w) { float u = Mathf.Clamp01((float)((miss + w) / (2 * w))); fade *= u * u * (3f - 2f * u); if (fade <= 0f) break; }
                }
            if (fade <= 0) return; Color air = KCSkies.Filter(o, dirW); if (air.maxColorComponent < 0.004f) return;             // low over a horizon the flare is red and weak, as the star is
            Vector3 v = MR.MultiplyVector(new Vector3((float)bestRel.x, (float)bestRel.y, (float)bestRel.z)).normalized;   // view space
            Vector4 clip = P * new Vector4(v.x, v.y, v.z, 1);
            if (clip.w <= 0) return;
            float aspect = (float)c.pixelWidth / Mathf.Max(1, c.pixelHeight);
            cb[0] = clip.x / clip.w; cb[1] = clip.y / clip.w; cb[2] = aspect; cb[3] = LensFlareBright * LensFlareBright * fade;
            if (Mathf.Abs(cb[0]) > 1.6f || Mathf.Abs(cb[1]) > 1.6f) return;                  // well off screen
            cb[4] = bestCol.r / 255f * air.r; cb[5] = bestCol.g / 255f * air.g; cb[6] = bestCol.b / 255f * air.b; cb[7] = 1;
            int ne = E.GetLength(0);
            for (int k = 0; k < ne; k++)
            {
                int at = 8 + k * 8;
                cb[at] = E[k, 0]; cb[at + 1] = E[k, 1] * LensFlareScale; cb[at + 2] = E[k, 2]; cb[at + 3] = E[k, 3];
                cb[at + 4] = E[k, 4]; cb[at + 5] = E[k, 5]; cb[at + 6] = E[k, 6]; cb[at + 7] = 0.26f;      // spikes' rotation
            }
            KCR.KCR_Draw(prog, -1, 0, ne * 6, KCR.TOPO_TRIS, KCR.BLEND_ADD, cb, (8 + ne * 8) * 4, -1, -1, -1, -1, KCR.TARGET_HDR);
        }
    }
}
