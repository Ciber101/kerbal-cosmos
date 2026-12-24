// KerbalCosmos: rectangles of our own IMGUI windows (fleet, cruise and clock panels): Free camera's picker ignores clicks there.
using System.Collections.Generic;
using UnityEngine;

namespace KerbalCosmos
{
    public static class KCGui
    {
        static List<Rect> cur = new List<Rect>(), last = new List<Rect>(); static int frame = -1;
        /// <summary>Register a window rectangle (GUI coordinates) for this frame.</summary>
        public static void Add(Rect r)
        {
            if (Time.frameCount != frame) { var t = last; last = cur; cur = t; cur.Clear(); frame = Time.frameCount; }
            cur.Add(r);
        }
        /// <summary>Size of texts drawn in real pixels: KSP's own interface scale.</summary>
        public static float Scale { get { return K; } }
        /// <summary>Our panels are as large as the player has made KSP's own (settings, UI scale). After Begin a unit is a pixel of a screen
        /// that is W x H large.</summary>
        public static float K { get { return Mathf.Clamp(GameSettings.UI_SCALE, 0.5f, 3f); } }
        public static float W { get { return Screen.width / K; } } public static float H { get { return Screen.height / K; } }
        public static void Begin() { float k = K; GUI.matrix = Matrix4x4.Scale(new Vector3(k, k, 1)); }
        /// <summary>KSP's loading picture is up (it stays for 75 frames after a flight has begun): nothing of ours is drawn over it.</summary>
        public static bool Loading { get { if (loadAt != Time.frameCount) { loadAt = Time.frameCount; if (mask == null) mask = Object.FindObjectOfType<LoadingBufferMask>(); loading = mask != null && mask.camera != null && mask.camera.enabled; } return loading; } }
        static LoadingBufferMask mask; static int loadAt = -1; static bool loading;
        /// <summary>Register a rectangle in those units.</summary>
        public static void AddK(Rect r) { float k = K; Add(new Rect(r.x * k, r.y * k, r.width * k, r.height * k)); }
        /// <summary>A rectangle (those units) that lies on a window.</summary>
        public static bool Hits(Rect r) { float k = K; r = new Rect(r.x * k, r.y * k, r.width * k, r.height * k); if (Time.frameCount - frame > 2) return false; foreach (Rect q in cur) if (q.Overlaps(r)) return true; foreach (Rect q in last) if (q.Overlaps(r)) return true; return false; }

        /// <summary>A panel that can be pulled elsewhere with the mouse (it stays there, the right button puts it back).</summary>
        public class Panel
        {
            readonly string key; Vector2 off, was; bool have, drag; public Panel(string k) { key = "KerbalCosmos." + k; }
            /// <summary>Where it is now, from where it belongs. Call Drag with it when all its buttons are done.</summary>
            public Rect At(Rect r) { if (!have) { have = true; off = new Vector2(PlayerPrefs.GetFloat(key + ".x", 0), PlayerPrefs.GetFloat(key + ".y", 0)); } r.x = Mathf.Clamp(r.x + off.x, 0, Mathf.Max(0, W - r.width)); r.y = Mathf.Clamp(r.y + off.y, 0, Mathf.Max(0, H - r.height)); return r; }
            public void Drag(Rect r)
            {
                Event e = Event.current; if (e.type == EventType.MouseDown && r.Contains(e.mousePosition)) { if (e.button == 1) { off = Vector2.zero; Keep(); } drag = e.button == 0; was = e.mousePosition; e.Use(); }
                else if (drag && e.type == EventType.MouseDrag) { off += e.mousePosition - was; was = e.mousePosition; e.Use(); } else if (drag && e.rawType == EventType.MouseUp) { drag = false; Keep(); }
            }
            void Keep() { PlayerPrefs.SetFloat(key + ".x", off.x); PlayerPrefs.SetFloat(key + ".y", off.y); }
        }
        /// <summary>The mouse is over one of them (this or the last frame).</summary>
        public static bool Over()
        {
            if (Time.frameCount - frame > 2) return false;   // nothing registered lately: every window is closed
            Vector2 m = new Vector2(Input.mousePosition.x, Screen.height - Input.mousePosition.y);
            foreach (Rect r in cur) if (r.Contains(m)) return true;
            foreach (Rect r in last) if (r.Contains(m)) return true;
            return false;
        }
    }
}
