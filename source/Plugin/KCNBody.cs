// KerbalCosmos: n-body gravity for craft (first step towards Universe Sandbox style physics). KSP pulls a craft only
// towards the body whose sphere of influence it is in (patched conics). With this on, every other body pulls too while
// the craft is under physics (not on rails / time warp): the tidal (third-body) acceleration of each body relative to the
// craft's main body, a = sum GMj [ (rj - r)/|rj - r|^3 - (rj - rm)/|rj - rm|^3 ]. Moons tug orbits, Lagrange points
// exist, the Sun perturbs high orbits. Planets themselves still move on their KSP orbits (no body-body n-body, no
// collisions between planets yet). Off by default; the switch is in the fleet window (Alt+L) and is saved with the game.
using System;
using UnityEngine;

namespace KerbalCosmos
{
    [KSPAddon(KSPAddon.Startup.Flight, false)]
    public class KCNBody : MonoBehaviour
    {
        public static bool Enabled;

        void FixedUpdate()
        {
            if (!Enabled || FlightGlobals.Bodies == null || TimeWarp.CurrentRate > 1.01f && TimeWarp.WarpMode == TimeWarp.Modes.HIGH) return;
            foreach (Vessel v in FlightGlobals.VesselsLoaded)
            {
                if (v == null || v.packed || v.mainBody == null || v.LandedOrSplashed) continue;
                Vector3d r = v.CoMD, rm = v.mainBody.position, a = Vector3d.zero;
                foreach (CelestialBody b in FlightGlobals.Bodies)
                {
                    if (b == null || b == v.mainBody || b.gravParameter <= 0) continue;
                    if (b.bodyName != null && b.bodyName.StartsWith("KC_") && !KCCam.IsProxy(b)) continue;
                    if (b.orbit != null && b.sphereOfInfluence < 1e8 && b.bodyDisplayName != null && b.bodyDisplayName.StartsWith("(unused)")) continue;   // parked spares
                    Vector3d d1 = b.position - r, d2 = b.position - rm;
                    double m1 = d1.magnitude, m2 = d2.magnitude; if (m1 < 1 || m2 < 1) continue;
                    a += b.gravParameter * (d1 / (m1 * m1 * m1) - d2 / (m2 * m2 * m2));
                }
                if (a.sqrMagnitude < 1e-24) continue;
                Vector3 af = (Vector3)a;
                foreach (Part p in v.parts) if (p.rb != null) p.rb.AddForce(af, ForceMode.Acceleration);
            }
        }
    }
}
