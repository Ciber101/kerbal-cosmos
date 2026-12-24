// KerbalCosmos: Distant Object Enhancement planet flares with Free camera (Harmony, DOE itself untouched).
// DOE (FlareDraw.Update) takes the view point from FlightCamera.mainCamera's position. Beyond 20,000 km Free camera parks that
// camera near the origin (float precision) and shows the scene from its double-precision position instead, so DOE kept
// drawing the planet flares as seen from near Earth: flying out, the planets "followed" the camera.
// Fix: FlareDraw's camPos is replaced by Free camera's true position (directions, distances and brightness then match the
// view), and while the camera is parked each body flare mesh is re-placed around the camera that actually renders it
// (BodyFlare.Update put it at camPos + unit * D, which is only valid when camPos is that camera's position).
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace KerbalCosmos
{
    [KSPAddon(KSPAddon.Startup.Instantly, true)]
    public class KCDoeFix : MonoBehaviour
    {
        static FieldInfo fBodyCb;
        static Type tDraw, tBody, tFlare; static FieldInfo fCamPos, fMesh, fUnit, fDist, fMin, fRange, fScalar;

        void Awake()
        {
            try
            {
                tDraw = AccessTools.TypeByName("DistantObject.FlareDraw"); tBody = AccessTools.TypeByName("DistantObject.BodyFlare"); tFlare = AccessTools.TypeByName("DistantObject.Flare");
                if (tDraw == null || tBody == null) { Debug.Log("[KerbalCosmos.DoeFix] Distant Object Enhancement not installed: nothing to fix"); return; }
                fCamPos = AccessTools.Field(tDraw, "camPos"); fMesh = AccessTools.Field(tBody, "mesh"); fUnit = AccessTools.Field(tBody, "cameraToBodyUnitVector");
                fDist = AccessTools.Field(tBody, "distanceFromCamera"); fMin = AccessTools.Field(tBody, "MinFlareDistance"); fRange = AccessTools.Field(tBody, "FlareDistanceRange");
                fScalar = AccessTools.Field(tBody, "bodyFlareDistanceScalar"); fBodyCb = AccessTools.Field(tBody, "body");
                MethodInfo upd = AccessTools.Method(tDraw, "Update"), bupd = AccessTools.Method(tBody, "Update");
                if (fCamPos == null || fMesh == null || fUnit == null || fDist == null || fMin == null || fRange == null || fScalar == null || upd == null || bupd == null)
                { Debug.LogWarning("[KerbalCosmos.DoeFix] DOE changed (members not found): not patched"); return; }
                var h = new Harmony("KerbalCosmos.DoeFix");
                h.Patch(upd, transpiler: new HarmonyMethod(typeof(KCDoeFix), "DrawTranspiler"));
                h.Patch(bupd, postfix: new HarmonyMethod(typeof(KCDoeFix), "BodyPostfix"));
                Type tShip = AccessTools.TypeByName("DistantObject.VesselFlare"); MethodInfo ck = tShip != null ? AccessTools.Method(tDraw, "CheckDraw", new[] { tShip }) : null; fShip = tShip != null ? AccessTools.Field(tShip, "referenceShip") : null; fShipMesh = tShip != null ? AccessTools.Field(tShip, "mesh") : null;
                if (ck != null && fShip != null && fShipMesh != null) h.Patch(ck, postfix: new HarmonyMethod(typeof(KCDoeFix), "ShipPostfix"));
                MethodInfo cp = AccessTools.Method(tDraw, "CheckDraw", new[] { tBody }); if (cp != null) h.Patch(cp, postfix: new HarmonyMethod(typeof(KCDoeFix), "PlanetPostfix"));
                Debug.Log("[KerbalCosmos.DoeFix] Distant Object Enhancement patched: planet flares follow Free camera's real position");
            }
            catch (Exception e) { Debug.LogWarning("[KerbalCosmos.DoeFix] patch failed: " + e.Message); }
        }

        static IEnumerable<CodeInstruction> DrawTranspiler(IEnumerable<CodeInstruction> ins)
        {
            int n = 0;
            foreach (CodeInstruction c in ins)
            {
                if (c.opcode == OpCodes.Stfld && c.operand is FieldInfo && ((FieldInfo)c.operand) == fCamPos) { yield return new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(KCDoeFix), "TrueCam")); n++; }
                yield return c;
            }
            Debug.Log("[KerbalCosmos.DoeFix] FlareDraw.Update: " + n + " camera position store(s) redirected");
        }

        public static Vector3d TrueCam(Vector3d camPos)
        {
            Vector3d w; return KCCam.LocalParked && KCCam.TryGetWorldPos(out w) ? w : camPos;
        }

        // It takes a planet to hide what lies farther off than the planet's middle: a ship over the far side of a moon, or beyond the horizon
        // of a large world, was a star that shone through the ground.
        static void Sky(GameObject m)
        {
            float f = Mathf.Clamp01(KCStars.Fade / 0.13f); if (f < 0.02f) { m.SetActive(false); return; } if (f >= 1) return;               // (0.13: as far as a bright planet in view closes the eye for the stars)
            Renderer r = m.GetComponentInChildren<Renderer>(true); if (r != null) { Color c = r.material.color; c.a *= f; r.material.color = c; }
        }
        static void PlanetPostfix(object __0) { try { var m = fMesh.GetValue(__0) as GameObject; if (m != null && m.activeSelf) Sky(m); } catch (Exception) { } }
        static FieldInfo fShip, fShipMesh;
        static void ShipPostfix(object __0)
        {
            try
            {
                var m = fShipMesh.GetValue(__0) as GameObject; var v = fShip.GetValue(__0) as Vessel; if (m == null || v == null || !m.activeSelf || v.mainBody == null || FlightCamera.fetch == null || FlightCamera.fetch.mainCamera == null) return;
                Vector3d eye = TrueCam(FlightCamera.fetch.mainCamera.transform.position), way = v.GetWorldPos3D() - eye, oc = v.mainBody.position - eye; double d = way.magnitude; if (d < 1) return; way /= d; double t = Vector3d.Dot(oc, way);
                if (t > 0 && t < d && (oc - way * t).magnitude < v.mainBody.Radius) { m.SetActive(false); return; }
                // these lights knew nothing of the sky: dropped stages shone like stars through a closed deck of clouds and by bright day
                Sky(m);
            }
            catch (Exception) { }
        }

        // (the light itself hangs one step below the object that carries the body's name: looked for on that object it was never found, and the lights of
        // our planets stayed on, in front of the planet you were at, under its clouds, and wandering about when the free camera flew off)
        static void BodyPostfix(object __instance)
        {
            if (fBodyCb != null)
            {
                var cb = fBodyCb.GetValue(__instance) as CelestialBody;
                if (cb != null && (KCCam.IsProxy(cb) || KCCam.ProxyView))
                {
                    var m = fMesh.GetValue(__instance) as GameObject; Renderer r = m != null ? m.GetComponentInChildren<Renderer>(true) : null;
                    if (r != null) r.enabled = false;
                    return;
                }
                var mb = fMesh.GetValue(__instance) as GameObject; Renderer rb = mb != null ? mb.GetComponentInChildren<Renderer>(true) : null; if (rb != null && !rb.enabled) rb.enabled = true;      // (back home: the planets' lights are on again)
            }
            if (!KCCam.LocalParked || FlightCamera.fetch == null || FlightCamera.fetch.mainCamera == null) return;
            var mesh = fMesh.GetValue(__instance) as GameObject; if (mesh == null) return;
            Vector3d u = (Vector3d)fUnit.GetValue(__instance); double dist = (double)fDist.GetValue(__instance);
            double D = (double)fMin.GetValue(null) + Math.Min((double)fRange.GetValue(null), dist * (double)fScalar.GetValue(null));
            Vector3 rp = FlightCamera.fetch.mainCamera.transform.position;
            mesh.transform.position = rp + (Vector3)(u * D);
            mesh.transform.LookAt(rp);
        }
    }
}
