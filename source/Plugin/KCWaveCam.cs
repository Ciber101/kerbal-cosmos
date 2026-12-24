// KerbalCosmos: the flight camera near the ground and on the water.
// On a slope KSP only minds the ground right under the craft, and the camera went into the hillside: it is lifted out of it.
// The camera never stays behind when a craft is put into another system.
// Scatterer's waves move floating craft (kept on), but the stock camera followed every bob and shook.
// While the craft is splashed the flight camera follows a smoothed height instead (0.8 s), so the craft rides the
// waves on screen and the view stays steady. The offset is put on after KSP's camera update and taken off before the
// next one, so KSP's own camera maths never sees it.
using System;
using UnityEngine;

namespace KerbalCosmos
{
    [KSPAddon(KSPAddon.Startup.Flight, false)]
    [DefaultExecutionOrder(30000)]
    public class KCWaveCam : MonoBehaviour
    {
        const float TAU = 0.8f;
        double sm = double.NaN; Vector3d applied; bool on; Transform t;

        const double CLEAR = 0.6; static readonly RaycastHit[] hits = new RaycastHit[24];
        // how far the ground at this place reaches above it, m (negative: below it). Buildings do not count: one may be inside
        static double Under(Vector3d p, Vector3d up, CelestialBody b, double far)
        {
            int n = Physics.RaycastNonAlloc((Vector3)(p + up * far), -(Vector3)up, hits, (float)(2 * far), 1 << 15, QueryTriggerInteraction.Ignore); double best = double.NegativeInfinity;
            for (int i = 0; i < n; i++) if (hits[i].collider != null && hits[i].collider.GetComponent<PQ>() != null) best = Math.Max(best, far - hits[i].distance);
            if (!double.IsNegativeInfinity(best)) return best;
            double la, lo, al; b.GetLatLonAlt(p, out la, out lo, out al); return b.TerrainAltitude(la, lo, true) - al;
        }

        // When a craft is put somewhere else (another system, on its way between the stars, a new sphere of influence) KSP's camera
        // was left behind where it had been and only crept after it, for half a minute: it goes there at once.
        static void Catch(Vessel v, FlightCamera fc)
        {
            if (v == null || fc == null || KCCam.Active) return; Transform p = fc.GetPivot(); if (p == null || p.parent != v.transform) return; Vector3 far = p.localPosition - v.localCoM;
            if (!(far.sqrMagnitude > 2.5e4f * 2.5e4f)) return; p.localPosition = v.localCoM; Debug.Log("[KerbalCosmos.Camera] the camera was " + far.magnitude.ToString("0") + " m from " + v.vesselName + ": brought back");
        }

        void Update() { Undo(); }
        void OnDestroy() { Undo(); }
        void Undo() { if (on && t != null) t.position -= (Vector3)applied; on = false; }

        void LateUpdate()
        {
            Undo();
            Vessel v = FlightGlobals.ActiveVessel; FlightCamera fc = FlightCamera.fetch; Catch(v, fc);
            // only KSP's own outside view: from the cockpit the world outside would shift against the windows, and other camera mods steer the camera themselves
            if (fc == null || !fc.updateActive || CameraManager.Instance == null || CameraManager.Instance.currentCameraMode != CameraManager.CameraMode.Flight) { sm = double.NaN; return; }
            if (v != null && !v.Splashed && !KCCam.Active && !MapView.MapIsEnabled && v.mainBody != null && v.mainBody.pqsController != null && v.radarAltitude < fc.Distance + 300)
            {
                t = fc.transform; Vector3d up = ((Vector3d)t.position - v.mainBody.position).normalized; double lift = Under(t.position, up, v.mainBody, Math.Max(100, fc.Distance)) + CLEAR;
                if (lift > 0 && lift < 5000) { applied = up * lift; t.position += (Vector3)applied; on = true; } sm = double.NaN; return;
            }
            if (v == null || !v.Splashed || KCCam.Active || MapView.MapIsEnabled || v.mainBody == null || Time.deltaTime <= 0) { sm = double.NaN; return; }
            Vector3d rel = v.CoMD - v.mainBody.position; double alt = rel.magnitude;
            if (double.IsNaN(sm) || Math.Abs(alt - sm) > 30) sm = alt;                      // first frame, or a jump (not a wave)
            sm += (alt - sm) * (1 - Math.Exp(-Time.deltaTime / TAU));
            t = fc.transform;
            applied = rel / alt * (sm - alt);
            t.position += (Vector3)applied; on = true;
        }
    }
}
