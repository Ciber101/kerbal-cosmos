// KerbalCosmos: the mod's own keys. The player changes them in the help window (KCHelp); single letters of the free camera are not here,
// they only work while it is on and KSP's own keys are asleep then.
using UnityEngine;

namespace KerbalCosmos
{
    public static class KCKeys
    {
        /// <summary>The free camera (alone); the others with Alt held.</summary>
        public static KeyCode Camera = KeyCode.F7, Orbit = KeyCode.O, Jump = KeyCode.J, Places = KeyCode.P, Fleet = KeyCode.K;
        public static bool AltHeld { get { return Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt); } }
        public static bool Alt(KeyCode k) { return k != KeyCode.None && Input.GetKeyDown(k) && AltHeld; }
        public static string Name(KeyCode k) { string s = k.ToString(); return s.StartsWith("Alpha") ? s.Substring(5) : s.StartsWith("Keypad") ? "Num " + s.Substring(6) : s; }
        public static string AltName(KeyCode k) { return k == KeyCode.None ? "(no key)" : "Alt+" + Name(k); }
    }
}
