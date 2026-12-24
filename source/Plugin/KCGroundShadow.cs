// KerbalCosmos: the ground's own shadows, from the craft's feet to the mountains on the horizon.
// KSP's sun keeps its shadows in pictures with 65536 steps of distance. When a mountain 40 km towards the sun has to be in the same
// picture as the ground under the craft, one step is more than half a metre, and level ground shades itself in stripes. So the ground
// throws none of KSP's shadows here (craft, kerbals, rocks and trees do, near and sharp). It is drawn from the star into four maps of
// its own (32 bit), each finer than the one round it, one map a frame, and these shadows are laid over KSP's shadow picture of the
// screen just before the sunlight is drawn: with every surface, in KSP's own way of drawing and in Deferred's. Their edges are as soft as the
// star is wide and the mountain is far.
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;

namespace KerbalCosmos
{
    public static class KCGroundShadow
    {
        const int N = 2048, MAPS = 4, SLOTS = 12, FLOATS = 24 + MAPS * 16;
        class Map { public double r, dn, df, grain; public Vector3d c; public Vector3d x, y, z; public bool drawn; public int at; }                  // c, axes: fixed to the planet
        static readonly Map[] maps = { new Map(), new Map(), new Map(), new Map() };
        static RenderTexture depth, one, big, seen; static Material mat; static CommandBuffer draw, copy, over; static readonly IntPtr[] slot = new IntPtr[SLOTS]; static int next, prog = -1; static bool tried, broken;
        static Light on; static CelestialBody body; static readonly float[] cb = new float[FLOATS]; static GameObject keep; static bool filled;
        public static bool Broken { get { return broken; } }
        public static string Say { get { string s = broken ? "off (fault)" : on == null ? "no light" : "on " + on.name; foreach (Map m in maps) if (m.drawn) s += ", " + (2 * m.r / N).ToString("0.0") + " m/point over " + (m.r / 1000).ToString("0.0") + " km (" + m.at + ")"; return s; } }

        static bool Ready()
        {
            if (broken) return false;
            if (!tried)
            {
                tried = true; broken = true;
                try
                {
                    string f = Path.Combine(KSPUtil.ApplicationRootPath, "GameData/KerbalCosmos/PluginData/Shaders/kc_ground_shadow.hlsl"); if (!File.Exists(f)) return false; Shader s = Shader.Find("Hidden/Internal-Colored"); if (s == null) { Debug.LogWarning("[KerbalCosmos.Shadows] no shader to draw the ground with"); return false; }
                    prog = KCR.KCR_CreateProgram("kc_ground_shadow", File.ReadAllText(f), "", 0); if (prog < 0) { Debug.LogWarning("[KerbalCosmos.Shadows] " + KCR.LastError()); return false; }
                    mat = new Material(s) { hideFlags = HideFlags.HideAndDontSave }; mat.SetInt("_ZWrite", 1); mat.SetInt("_ZTest", (int)CompareFunction.LessEqual); mat.SetInt("_Cull", (int)CullMode.Off); mat.SetInt("_SrcBlend", (int)BlendMode.One); mat.SetInt("_DstBlend", (int)BlendMode.Zero);
                    for (int i = 0; i < SLOTS; i++) slot[i] = Marshal.AllocHGlobal(40 + FLOATS * 4);
                    draw = new CommandBuffer { name = "KerbalCosmos ground from the star" }; copy = new CommandBuffer { name = "KerbalCosmos distances" }; over = new CommandBuffer { name = "KerbalCosmos ground shadows" }; broken = false;
                }
                catch (Exception e) { Debug.LogWarning("[KerbalCosmos.Shadows] " + e); return false; }
            }
            if (big == null || !big.IsCreated())
            {
                Free(big); Free(depth); Free(one); depth = new RenderTexture(N, N, 32, RenderTextureFormat.Depth) { filterMode = FilterMode.Point }; one = new RenderTexture(N, N, 0, RenderTextureFormat.RFloat, RenderTextureReadWrite.Linear) { filterMode = FilterMode.Point }; big = new RenderTexture(2 * N, 2 * N, 0, RenderTextureFormat.RFloat, RenderTextureReadWrite.Linear) { filterMode = FilterMode.Point };
                if (!depth.Create() || !one.Create() || !big.Create()) { broken = true; return false; } foreach (Map m in maps) m.drawn = false;
            }
            return true;
        }
        static void Free(RenderTexture t) { if (t != null) { t.Release(); UnityEngine.Object.Destroy(t); } }

        /// <summary>Nothing to throw a shadow here: KSP's own way, no work.</summary>
        public static void Off()
        {
            Unhook(); foreach (Map m in maps) m.drawn = false; body = null; if (keep != null) keep.SetActive(false);
            if (big != null) { Free(big); Free(depth); Free(one); Free(seen); big = depth = one = seen = null; }
        }
        static void Unhook() { if (copy != null) copy.Clear(); if (over != null) over.Clear(); filled = false; if (on != null) { on.RemoveCommandBuffer(LightEvent.BeforeScreenspaceMask, copy); on.RemoveCommandBuffer(LightEvent.AfterScreenspaceMask, over); } on = null; }

        /// <summary>Once a frame: one of the maps anew. sun: towards the star; h: height over the ground; far: to the horizon and the mountains behind it;
        /// top: height of the highest mountains.</summary>
        public static void Tick(CelestialBody cb_, Vector3d sun, Camera eye, double h, double far, double top, List<PQ> ground)
        {
            if (!Ready()) return; if (body != cb_) { body = cb_; foreach (Map m in maps) m.drawn = false; }
            // the light of this star
            if (on == null || !on.isActiveAndEnabled || Vector3.Dot(on.transform.forward, (Vector3)sun) > -0.999f || Time.frameCount % 60 == 0)
            {
                Light best = null; float b = -0.9995f; foreach (Light l in Light.GetLights(LightType.Directional, 0)) if (l != null && l.isActiveAndEnabled && l.shadows != LightShadows.None && l.intensity > 0) { float d = Vector3.Dot(l.transform.forward, (Vector3)sun); if (d < b) { b = d; best = l; } }
                if (best != on) { Unhook(); on = best; if (on != null) { on.AddCommandBuffer(LightEvent.BeforeScreenspaceMask, copy); on.AddCommandBuffer(LightEvent.AfterScreenspaceMask, over); } }
            }
            if (on == null) return; Keep(eye);
            Quaternion rot = cb_.bodyTransform.rotation; QuaternionD inv = QuaternionD.Inverse(rot); Vector3d cam = inv * ((Vector3d)eye.transform.position - cb_.position), up = cam.normalized, foot = cam - up * h, L = inv * sun; double el = Vector3d.Dot(up, L);
            double r0 = Math.Max(260, 1.3 * h), r3 = Math.Max(4000, far), k = Math.Pow(Math.Max(1.5, r3 / r0), 1.0 / 3); int pick = -1; double worst = 1;
            for (int i = 0; i < MAPS; i++)
            {
                Map m = maps[i]; double r = i == 0 ? r0 : i == 3 ? r3 : r0 * Math.Pow(k, i); if (!m.drawn) { pick = i; worst = 1e9; break; }
                // how wrong is the picture by now? the star has moved on, the camera too, the ground has been built finer
                double turn = Math.Acos(Math.Min(1, Vector3d.Dot(m.z, L))) * 57.3, e = turn / (0.02 + 0.004 * i) + (foot - m.c).magnitude / (0.22 * m.r) + Math.Abs(Math.Log(r / m.r)) / 0.3 + (Time.frameCount - m.at) / (12.0 * (1 + 2 * i)); if (e > worst) { worst = e; pick = i; }
            }
            if (pick >= 0) Draw(maps[pick], pick, pick == 0 ? r0 : pick == 3 ? r3 : r0 * Math.Pow(k, pick), foot, L, el, top, rot, cb_, eye, ground);
        }
        static void Draw(Map m, int i, double r, Vector3d foot, Vector3d L, double el, double top, Quaternion rot, CelestialBody b, Camera eye, List<PQ> ground)
        {
            r = Math.Pow(1.12, Math.Ceiling(Math.Log(r) / Math.Log(1.12)));                             // in steps: another scale is another grain of the edges
            Vector3d x = Vector3d.Cross(Math.Abs(L.y) < 0.9 ? Vector3d.up : Vector3d.right, L).normalized, y = Vector3d.Cross(L, x); double t = 2 * r / N, cx = Math.Round(Vector3d.Dot(foot, x) / t) * t, cy = Math.Round(Vector3d.Dot(foot, y) / t) * t; Vector3d c = x * cx + y * cy + L * Vector3d.Dot(foot, L);
            double reach = Math.Min(450e3, 1.4 * r + 1.5 * top / Math.Max(0.03, el)), deep = 1.5 * r + 2 * top; m.r = r; m.c = c; m.x = x; m.y = y; m.z = L; m.dn = reach; m.df = deep; m.at = Time.frameCount; m.drawn = true;
            QuaternionD q = rot; Vector3d w = b.position + q * c; Vector3 X = (Vector3)(q * x), Y = (Vector3)(q * y), Z = (Vector3)(q * L), W = (Vector3)w; var view = Matrix4x4.identity; view.SetRow(0, new Vector4(X.x, X.y, X.z, -Vector3.Dot(X, W))); view.SetRow(1, new Vector4(Y.x, Y.y, Y.z, -Vector3.Dot(Y, W))); view.SetRow(2, new Vector4(Z.x, Z.y, Z.z, -Vector3.Dot(Z, W)));
            draw.Clear(); draw.SetRenderTarget(depth); draw.ClearRenderTarget(true, false, Color.clear, 1f); draw.SetViewProjectionMatrices(view, Matrix4x4.Ortho(-(float)r, (float)r, -(float)r, (float)r, -(float)reach, (float)deep));
            double sum = 0, area = 0; int side = Math.Max(2, PQS.cacheSideVertCount - 1);
            foreach (PQ g in ground)
            {
                if (g == null || g.mesh == null || g.meshRenderer == null || !g.meshRenderer.enabled || !g.gameObject.activeInHierarchy) continue; Matrix4x4 l2w = g.transform.localToWorldMatrix; Bounds bb = g.mesh.bounds; Vector3 p = l2w.MultiplyPoint3x4(bb.center) - W; float e = bb.extents.magnitude * 1.05f;
                float dz = Vector3.Dot(p, Z); if (Math.Abs(Vector3.Dot(p, X)) > r + e || Math.Abs(Vector3.Dot(p, Y)) > r + e || dz > reach + e || dz < -deep - e) continue; if (p.magnitude < r + e) { double w2 = Math.Min(e, r); w2 *= w2; sum += w2 * e; area += w2; } draw.DrawMesh(g.mesh, l2w, mat, 0, 0);
            }
            m.grain = area > 0 ? 1.35 * sum / area / side : 8;                                              // how large the ground's triangles are here (m)
            draw.Blit(depth, one); draw.CopyTexture(one, 0, 0, 0, 0, N, N, big, 0, 0, (i & 1) * N, (i >> 1) * N); draw.SetRenderTarget(BuiltinRenderTextureType.None); Graphics.ExecuteCommandBuffer(draw); draw.Clear();
        }
        // KSP's shadow picture of the screen is only made when something in view throws a shadow: here always something does, a speck by the camera
        static void Keep(Camera eye)
        {
            if (keep == null)
            {
                keep = new GameObject("KC shadow keeper") { layer = 15 }; var f = keep.AddComponent<MeshFilter>(); var m = new Mesh { vertices = new[] { Vector3.zero, new Vector3(1e-3f, 0, 0), new Vector3(0, 1e-3f, 0) }, triangles = new[] { 0, 1, 2 }, bounds = new Bounds(Vector3.zero, Vector3.one * 2) }; f.sharedMesh = m;
                var r = keep.AddComponent<MeshRenderer>(); r.shadowCastingMode = ShadowCastingMode.ShadowsOnly; r.receiveShadows = false; Shader s = Shader.Find("KSP/Diffuse") ?? Shader.Find("Diffuse"); r.sharedMaterial = new Material(s) { hideFlags = HideFlags.HideAndDontSave }; UnityEngine.Object.DontDestroyOnLoad(keep);
            }
            if (!keep.activeSelf) keep.SetActive(true); keep.transform.position = eye.transform.position + eye.transform.forward * 3f - eye.transform.up * 1.2f;
        }

        /// <summary>Just before a camera draws: where its pixels lie in the maps.</summary>
        public static void Before(Camera c, Camera eye, Vector3d sun, double sunTan, float strength)
        {
            if (on == null || broken || body == null) return; if (c != eye) { if (filled) { copy.Clear(); over.Clear(); filled = false; } return; }
            int w = c.pixelWidth, h = c.pixelHeight; if (seen == null || seen.width != w || seen.height != h || !seen.IsCreated()) { Free(seen); seen = new RenderTexture(w, h, 0, RenderTextureFormat.RFloat, RenderTextureReadWrite.Linear) { filterMode = FilterMode.Point }; if (!seen.Create()) { broken = true; return; } }
            float n = c.nearClipPlane, f = c.farClipPlane, ty = Mathf.Tan(c.fieldOfView * 0.5f * Mathf.Deg2Rad), tx = ty * c.aspect; Transform t = c.transform; Vector3 F = t.forward, R = t.right * tx, U = t.up * ty, S = (Vector3)sun; int o = 0;
            Put(ref o, n * f, f - n, n, 1f / N); Put(ref o, F.x, F.y, F.z, (float)sunTan); Put(ref o, R.x, R.y, R.z, 0); Put(ref o, U.x, U.y, U.z, 0); Put(ref o, S.x, S.y, S.z, strength);
            QuaternionD rot = body.bodyTransform.rotation; Vector3d cam = QuaternionD.Inverse(rot) * ((Vector3d)t.position - body.position);
            for (int k = 0; k < 4; k++) for (int i = 0; i < MAPS; i++)
            {
                Map m = maps[i]; if (!m.drawn) { Put(ref o, 0, 0, 0, 0); continue; } Vector3d d = cam - m.c; double s = 0.5 / m.r, all = m.dn + m.df;
                if (k == 0) Row(ref o, rot * m.x, s, Vector3d.Dot(d, m.x) * s + 0.5); else if (k == 1) Row(ref o, rot * m.y, s, Vector3d.Dot(d, m.y) * s + 0.5); else if (k == 2) Row(ref o, rot * m.z, 1 / all, (Vector3d.Dot(d, m.z) + m.df) / all); else Put(ref o, (float)(2 * m.r / N), (float)all, (i & 1) * N, (i >> 1) * N);
            }
            Put(ref o, (float)maps[0].grain, (float)maps[1].grain, (float)maps[2].grain, (float)maps[3].grain);
            IntPtr p = slot[next = (next + 1) % SLOTS]; Marshal.WriteInt32(p, 0, prog); Marshal.WriteInt32(p, 4, FLOATS * 4); Marshal.WriteIntPtr(p, 8, seen.GetNativeTexturePtr()); Marshal.WriteIntPtr(p, 16, big.GetNativeTexturePtr()); Marshal.WriteIntPtr(p, 24, IntPtr.Zero); Marshal.WriteIntPtr(p, 32, IntPtr.Zero); Marshal.Copy(cb, 0, new IntPtr(p.ToInt64() + 40), FLOATS);
            copy.Clear(); copy.Blit(new RenderTargetIdentifier(BuiltinRenderTextureType.Depth), seen); over.Clear(); over.IssuePluginEventAndData(KCR.KCR_GetRenderEventAndDataFunc(), 0x5E02, p); filled = true;
        }
        static void Put(ref int o, float a, float b, float c, float d) { cb[o++] = a; cb[o++] = b; cb[o++] = c; cb[o++] = d; }
        static void Row(ref int o, Vector3d v, double s, double w) { Put(ref o, (float)(v.x * s), (float)(v.y * s), (float)(v.z * s), (float)w); }
    }
}
