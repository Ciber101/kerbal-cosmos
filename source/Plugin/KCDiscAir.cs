// KerbalCosmos: air on the planets our own sky draws (the free camera's discs, kc_planet_air.hlsl): limb, haze and dusk with the numbers
// their real sky gets when they become KSP bodies (KCSkies.LookOf), so that a planet looks the same from afar and on arrival.
using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace KerbalCosmos
{
    public static class KCDiscAir
    {
        static int prog = -1; static readonly float[] cb = new float[16 + 7 * 4];
        static readonly Dictionary<KCPlanets.Body, KCSkies.Look> looks = new Dictionary<KCPlanets.Body, KCSkies.Look>();
        public static void Init(string dir)
        {
            try
            {
                string sf = Path.Combine(dir, "Shaders/kc_planet_air.hlsl"); if (!File.Exists(sf)) { Debug.Log("[KerbalCosmos.KCDiscAir] shader missing: far planets keep a plain rim"); return; }
                prog = KCR.KCR_CreateProgram("kc_planet_air", File.ReadAllText(sf), "3", 0); if (prog < 0) Debug.LogWarning("[KerbalCosmos.KCDiscAir] " + KCR.LastError());
            }
            catch (Exception e) { Debug.LogWarning("[KerbalCosmos.KCDiscAir] init failed: " + e.Message); }
        }
        /// <summary>This planet's air is drawn by a shell of its own (the disc then needs no painted rim).</summary>
        public static bool Has(KCPlanets.Body b) { return prog >= 0 && b.atmo > 0 && b.pix > 3 && b.type != 2 && b.type != 4; }
        /// <param name="mvp">unit sphere to clip</param><param name="eye">the camera from the planet's centre, planet radii</param>
        /// <param name="light">to the star (unit)</param><param name="bright">brightness of a white wall facing the star</param>
        public static void Draw(KCPlanets.Body b, Matrix4x4 mvp, Vector3d eye, Vector3d light, float bright, float fade, int vb, int ib, int nIdx)
        {
            if (!Has(b)) return; KCSkies.Look l; if (!looks.TryGetValue(b, out l)) { if (looks.Count > 200) looks.Clear(); looks[b] = l = KCSkies.LookOf(b, KCAtmo.Of(b), b.sp != null && b.water > 0); }
            for (int r = 0; r < 4; r++) for (int q = 0; q < 4; q++) cb[r * 4 + q] = mvp[r, q];
            float u = (float)(b.R / 1000), top = 1f + 11f * (float)l.HR / u, over = Mathf.Clamp01((b.pix > 0 ? (float)b.pix : 3f) / 3f - 1f);                 // per km -> per radius; not suddenly there
            Set(16, -eye, 0); Set(20, light, bright); Set(24, l.bR * u, (float)l.HR / u); Set(28, l.bM * u, (float)l.HM / u); Set(32, l.absorb * u, (float)l.g); cb[36] = (float)l.absH / u; cb[37] = (float)l.absW / u; cb[38] = top; cb[39] = fade * over;
            Color c = b.sys != null ? KCSuns.LightColor(b.sys.teff) : Color.white; cb[40] = c.r; cb[41] = c.g; cb[42] = c.b; cb[43] = 10f * (float)l.exposure;
            KCR.KCR_DrawIndexed(prog, vb, ib, 0, nIdx, KCR.BLEND_PREMUL, cb, cb.Length * 4, -1, -1, -1, -1, KCR.TARGET_CAMERA);
        }
        static void Set(int o, Vector3d v, float w) { cb[o] = (float)v.x; cb[o + 1] = (float)v.y; cb[o + 2] = (float)v.z; cb[o + 3] = w; }
    }
}
