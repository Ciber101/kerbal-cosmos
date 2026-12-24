// KerbalCosmos: after a crash and back home.
//  * KSP shows its flight results (with the buttons to revert) four seconds after the craft was lost. When that does not come, which happens when
//    the last parts take KSP's own watcher along, it is shown from here.
//  * Coming home from another star the Space Center must stand at the origin of the world with the camera over it. If anything (a mod's camera, a
//    fault while loading) leaves the camera without a sensible place, the picture is black with nothing but buttons: it is set up again.
using System;
using UnityEngine;

namespace KerbalCosmos
{
    [KSPAddon(KSPAddon.Startup.Flight, false)]
    public class KCAfterCrash : MonoBehaviour
    {
        Vessel lost; float since; bool shown;
        void Update()
        {
            Vessel v = FlightGlobals.ActiveVessel; if (v == null || v.state != Vessel.State.DEAD) { lost = null; shown = false; return; }
            if (lost != v) { lost = v; since = Time.realtimeSinceStartup; shown = false; }
            if (KSP.UI.Dialogs.FlightResultsDialog.isDisplaying) { shown = true; return; }
            if (shown || Time.realtimeSinceStartup - since < 5.5f || HighLogic.CurrentGame == null || HighLogic.CurrentGame.Mode == Game.Modes.MISSION || HighLogic.LoadedScene != GameScenes.FLIGHT) return;
            if (PauseMenu.exists && PauseMenu.isOpen) return; shown = true;                    // (the pause menu has the same buttons: once that is closed)
            try
            {
                if (MapView.MapIsEnabled) MapView.ExitMapView(); KSP.UI.Dialogs.FlightResultsDialog.showExitControls = true; KSP.UI.Dialogs.FlightResultsDialog.allowClosingDialog = true;
                KSP.UI.Dialogs.FlightResultsDialog.Display(KSP.Localization.Localizer.Format("#autoLOC_135586", KSP.Localization.Localizer.Format("#autoLOC_135143"))); Debug.Log("[KerbalCosmos] flight results shown (KSP had not)");
            }
            catch (Exception e) { Debug.LogWarning("[KerbalCosmos] flight results: " + e); }
        }
    }

    [KSPAddon(KSPAddon.Startup.SpaceCentre, false)]
    public class KCHomeCheck : MonoBehaviour
    {
        float next; int tries; bool told; static bool Bad(float f) { return float.IsNaN(f) || float.IsInfinity(f); } static bool Bad(Vector3 v) { return Bad(v.x) || Bad(v.y) || Bad(v.z); }
        void LateUpdate()
        {
            if (Time.unscaledTime < next) return; next = Time.unscaledTime + (Time.timeSinceLevelLoad < 5 ? 0.1f : 1f); FlightCamera f = FlightCamera.fetch; CelestialBody h = FlightGlobals.GetHomeBody(); if (f == null || f.mainCamera == null || h == null || tries > 4) return;
            // from KSP's camera down to the one that draws: none of these may be moved, turned or scaled at the Space Center
            for (Transform t = f.mainCamera.transform; t != null && t != f.transform.parent; t = t.parent)
                if (Bad(t.localPosition) || Bad(t.localRotation.x + t.localRotation.y + t.localRotation.z + t.localRotation.w) || Bad(t.localScale) || t.localScale.x == 0 || t.localPosition.sqrMagnitude > 1e8f)
                { Debug.LogWarning("[KerbalCosmos] Space Center: camera part " + t.name + " was at " + t.localPosition + ", turned " + t.localRotation + ", scale " + t.localScale + ": set right"); t.localPosition = Vector3.zero; t.localRotation = Quaternion.identity; t.localScale = Vector3.one; tries++; }
            Matrix4x4 m = f.mainCamera.projectionMatrix; if (Bad(m.m00) || Bad(m.m11) || m.m00 == 0 || m.m11 == 0) { Debug.LogWarning("[KerbalCosmos] Space Center: the camera had a broken lens: set right"); foreach (Camera c in f.cameras) if (c != null) c.ResetProjectionMatrix(); f.SetDefaultFoV(); tries++; }
            Vector3d p = f.mainCamera.transform.position; double alt = h.GetAltitude(p); if (Math.Abs(alt) < 2e6 && p.magnitude < 2e6) { if (!told && Time.timeSinceLevelLoad > 3) { told = true; Debug.Log("[KerbalCosmos] Space Center: camera " + alt.ToString("0") + " m up at " + p + ", lens " + m.m11.ToString("0.00") + ", near " + f.mainCamera.nearClipPlane + ", far " + f.mainCamera.farClipPlane + ", draws " + f.mainCamera.enabled + ", mask " + f.mainCamera.cullingMask); } return; }
            tries++; Transform pad = f.transform.parent; Debug.LogWarning("[KerbalCosmos] Space Center: camera at " + p + ", " + h.bodyName + " at " + h.position + ", altitude " + alt.ToString("0") + ", origin " + FloatingOrigin.Offset + ", main body " + (FlightGlobals.currentMainBody != null ? FlightGlobals.currentMainBody.bodyName : "none") + ", camera hangs on " + (pad != null ? pad.name : "nothing") + ": set up again");
            // the world back to the Space Center
            SpaceCenter sc = SpaceCenter.Instance; if (double.IsNaN(alt) || sc == null || sc.SpaceCenterTransform == null) return; FlightGlobals.currentMainBody = h; if (h.pqsController != null) h.pqsController.SetTarget(f.transform); FloatingOrigin.SetOffset(sc.SpaceCenterTransform.position);
        }
    }
}
