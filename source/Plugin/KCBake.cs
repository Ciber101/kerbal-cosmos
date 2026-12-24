// KerbalCosmos: planet maps made on the graphics card (kc_planet_terrain.hlsl, KCRender's bake): the same function as the ground, a few
// thousandths of a second each frame, so that a planet is sharp within a moment. Whatever fails, KCScaledMaps makes them on the processor.
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace KerbalCosmos
{
    public static class KCBake
    {
        static int ground = -1, giant = -1; static volatile bool ready; static int bad; static readonly object one = new object();
        /// <summary>The card can make maps now (its programs are built in the background after the start).</summary>
        public static bool Ready { get { return ready && bad < 3; } }
        public static void Init(string dir)
        {
            try
            {
                string f = Path.Combine(dir, "Shaders/kc_planet_terrain.hlsl"); if (KCR.KCR_BakeStart == null || !File.Exists(f)) { Debug.Log("[KerbalCosmos.Maps] planet maps are made on the processor"); return; } string src = File.ReadAllText(f);
                Task.Run(() =>
                {
                    try { giant = KCR.KCR_CreateProgram("kc_giant_map", "#define GIANT 1\n" + src, "", 0); ground = KCR.KCR_CreateProgram("kc_planet_map", src, "", 0); ready = giant >= 0 && ground >= 0; Debug.Log("[KerbalCosmos.Maps] planet maps on the graphics card: " + (ready ? "ready" : "not possible (" + KCR.LastError() + ")")); }
                    catch (Exception e) { Debug.LogWarning("[KerbalCosmos.Maps] map programs: " + e.Message); }
                });
            }
            catch (Exception e) { Debug.LogWarning("[KerbalCosmos.Maps] map programs: " + e.Message); }
        }
        /// <summary>Rows y0 .. y0 + rows - 1 of a map W x H (they may reach over the poles), on a worker thread; waits for the card. sp: the ground's
        /// numbers, or null and g: a giant's. rgba: a 255 on open water. False: not possible now.</summary>
        public static bool Strip(float[] sp, float[] g, int W, int H, int y0, int rows, int su, double ou, int sv, float oct, float drop, byte[] rgba, float[] hgt, Func<bool> stop)
        {
            if (!Ready) return false;
            lock (one)
            {
                var c = new float[8 + 16 + KCTerrain.NumParams]; c[0] = W; c[1] = H; c[2] = oct; c[3] = drop; c[4] = su; c[5] = (float)ou; c[6] = sv; c[7] = y0; if (g != null) Array.Copy(g, 0, c, 8, 16); if (sp != null) Array.Copy(sp, 0, c, 24, KCTerrain.NumParams);
                if (KCR.KCR_BakeState() != 0 && !Wait(null)) return false; if (KCR.KCR_BakeState() != 0) KCR.KCR_BakeFetch(null, null);
                if (KCR.KCR_BakeStart(sp != null ? ground : giant, c, c.Length * 4, W, rows, KCScaledMaps.Budget) == 0) { bad++; return false; }
                if (!Wait(stop)) { if (stop == null || !stop()) Debug.Log("[KerbalCosmos.Maps] the graphics card does not answer, map made on the processor"); return false; }
                if (KCR.KCR_BakeFetch(rgba, hgt) == 0) { bad++; Debug.LogWarning("[KerbalCosmos.Maps] map on the graphics card failed: " + KCR.LastError()); return false; } return true;
            }
        }
        // until the card has finished; false when nothing moves (no sky is being drawn) or nobody wants it any more
        static bool Wait(Func<bool> stop)
        {
            int row = -1, frames = -1; var t = System.Diagnostics.Stopwatch.StartNew();
            while (KCR.KCR_BakeState() == 1) { if (stop != null && stop()) return false; int r = KCR.KCR_BakeRow(), f = KCR.KCR_FramesRendered(); if (r != row || f != frames) { row = r; frames = f; t.Restart(); } else if (t.ElapsedMilliseconds > (r == 0 ? 30000 : 5000)) return false;          // (the driver may take its time with the program the first time)
                Thread.Sleep(4); }
            return true;
        }
    }
}
