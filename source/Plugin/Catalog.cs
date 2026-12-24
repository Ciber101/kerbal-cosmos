// KerbalCosmos catalog (v0.4, 2026-10-20)
//                        barycenter magnitudes from their planets/*.sc components. 127k objects.
//   dso.bin   (KCD v2): NGC-IC galaxies, Local Group, quasars, open/globular clusters, nebulae. 12.5k objects,
// Frame: positions in parsecs, FK4/B1950 equatorial (X = equinox, Z = north), i.e. RSS's inertial frame.
// KSP world <-> inertial: world = Sun.position + Planetarium.Rotation * (X, Z, Y) * PC  (galaxy cube local = (X,Z,Y)).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

namespace KerbalCosmos
{
    public static class KCCatalog
    {
        public const double PC = 3.0856775814913673e16, LY = 9.4607304725808e15, AU = 1.495978707e11, RSUN = 6.957e8;

        // stars
        public static int StarCount;
        public static double[] X, Y, Z; public static float[] AbsMag, Teff, MassSol, RadSol;
        public static int[] NameIdx, ClassIdx; public static byte[] Kind, Flags; public static ushort[] Planets;
        public static string[] Strings;
        public static int SolIndex = -1;
        // deep sky
        public static int DsoCount;
        public static double[] DX, DY, DZ; public static float[] DRadius, DAbsMag; public static Vector3[] DU, DV;
        public static int[] DNameIdx, DTypeIdx; public static byte[] DKind; public static string[] DStrings;
        public static int MilkyWay = -1;
        public const int PROC_SLOTS = 256;
        public static int ProcSlotBase = -1, ProcNameBase, ProcTypeBase; public static int[] SlotGen;
        public static readonly string[] ProcTypes = { "E0", "E1", "E2", "E3", "E4", "E5", "E6", "E7", "S0", "Sa", "Sb", "Sc", "SBa", "SBb", "SBc", "Irr" };
        public static bool IsProcSlot(int i) { return ProcSlotBase >= 0 && i >= ProcSlotBase && i < ProcSlotBase + PROC_SLOTS; }
        /// <summary>Fill a procedural galaxy slot (main thread). gen changes whenever the slot holds another galaxy.</summary>
        public static void SetSlot(int k, Vector3d pc, float radius, float absMag, Vector3 u, Vector3 v, int type, string name)
        {
            int i = ProcSlotBase + k;
            DX[i] = pc.x; DY[i] = pc.y; DZ[i] = pc.z; DRadius[i] = radius; DAbsMag[i] = absMag; DU[i] = u; DV[i] = v;
            DTypeIdx[i] = ProcTypeBase + type; DStrings[ProcNameBase + k] = name; DKind[i] = 0; SlotGen[k]++; KCFlow.Slot(i);
        }
        public static void ClearSlot(int k)
        {
            int i = ProcSlotBase + k; DKind[i] = 255; DAbsMag[i] = 99; DRadius[i] = 0; DTypeIdx[i] = -1; DStrings[ProcNameBase + k] = ""; SlotGen[k]++;
        }
        // wiki
        public static Dictionary<string, string> Wiki = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public static readonly string[] StarKindName = { "Star", "Star system", "White dwarf", "Brown dwarf", "Neutron star", "Black hole" };
        public static readonly string[] DsoKindName = { "Galaxy", "Quasar", "Open cluster", "Globular cluster", "Star cluster", "Nebula" };

        static string Dir { get { return Path.Combine(KSPUtil.ApplicationRootPath, "GameData/KerbalCosmos/PluginData"); } }

        public static void Load()
        {
            LoadStars(); LoadDso(); LoadWiki(); KCMulti.Load(Dir);
        }

        static string[] ReadStrings(BinaryReader r)
        {
            int n = (int)r.ReadUInt32(); var s = new string[n];
            for (int i = 0; i < n; i++) { int len = r.ReadUInt16(); s[i] = Encoding.UTF8.GetString(r.ReadBytes(len)); }
            return s;
        }

        static void LoadStars()
        {
            string path = Path.Combine(Dir, "stars.bin");
            try
            {
                using (var r = new BinaryReader(File.OpenRead(path)))
                {
                    if (Encoding.ASCII.GetString(r.ReadBytes(4)) != "KCST") throw new Exception("bad magic");
                    uint ver = r.ReadUInt32(); if (ver != 2) throw new Exception("stars.bin version " + ver + ", need 2 (rebuild with build_se_catalog.py)");
                    int n = (int)r.ReadUInt32();
                    X = new double[n]; Y = new double[n]; Z = new double[n]; AbsMag = new float[n]; Teff = new float[n]; MassSol = new float[n]; RadSol = new float[n];
                    NameIdx = new int[n]; ClassIdx = new int[n]; Kind = new byte[n]; Flags = new byte[n]; Planets = new ushort[n];
                    for (int i = 0; i < n; i++)
                    {
                        X[i] = r.ReadDouble(); Y[i] = r.ReadDouble(); Z[i] = r.ReadDouble();
                        AbsMag[i] = r.ReadSingle(); Teff[i] = r.ReadSingle(); MassSol[i] = r.ReadSingle(); RadSol[i] = r.ReadSingle();
                        NameIdx[i] = r.ReadInt32(); ClassIdx[i] = r.ReadInt32(); Kind[i] = r.ReadByte(); Flags[i] = r.ReadByte(); Planets[i] = r.ReadUInt16();
                    }
                    Strings = ReadStrings(r);
                    StarCount = n;
                }
                for (int i = 0; i < StarCount; i++)
                    if (Math.Abs(X[i]) < 1e-9 && Math.Abs(Y[i]) < 1e-9 && Math.Abs(Z[i]) < 1e-9) { SolIndex = i; break; }
                Debug.Log("[KerbalCosmos] star catalog loaded: " + StarCount + " objects (Sol index " + SolIndex + ")");
            }
            catch (Exception e) { StarCount = 0; Debug.LogError("[KerbalCosmos] star catalog load FAILED (" + path + "): " + e.Message); }
        }

        static void LoadDso()
        {
            string path = Path.Combine(Dir, "dso.bin");
            try
            {
                using (var r = new BinaryReader(File.OpenRead(path)))
                {
                    if (Encoding.ASCII.GetString(r.ReadBytes(4)) != "KCDS") throw new Exception("bad magic");
                    uint ver = r.ReadUInt32(); if (ver != 2) throw new Exception("dso.bin version " + ver + ", need 2"); int n = (int)r.ReadUInt32();
                    int cap = n + PROC_SLOTS;
                    DX = new double[cap]; DY = new double[cap]; DZ = new double[cap]; DRadius = new float[cap]; DAbsMag = new float[cap]; DU = new Vector3[cap]; DV = new Vector3[cap];
                    DNameIdx = new int[cap]; DTypeIdx = new int[cap]; DKind = new byte[cap]; SlotGen = new int[PROC_SLOTS];
                    for (int i = 0; i < n; i++)
                    {
                        DX[i] = r.ReadDouble(); DY[i] = r.ReadDouble(); DZ[i] = r.ReadDouble(); DRadius[i] = r.ReadSingle(); DAbsMag[i] = r.ReadSingle();
                        DU[i] = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle()); DV[i] = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                        DNameIdx[i] = r.ReadInt32(); DTypeIdx[i] = r.ReadInt32(); DKind[i] = r.ReadByte(); r.ReadBytes(3);
                    }
                    DStrings = ReadStrings(r);
                    int ns = DStrings.Length; Array.Resize(ref DStrings, ns + PROC_SLOTS + ProcTypes.Length);
                    for (int k = 0; k < ProcTypes.Length; k++) DStrings[ns + PROC_SLOTS + k] = ProcTypes[k];
                    ProcTypeBase = ns + PROC_SLOTS;
                    for (int k = 0; k < PROC_SLOTS; k++)
                    {
                        int i = n + k; DStrings[ns + k] = "";
                        DNameIdx[i] = ns + k; DTypeIdx[i] = -1; DKind[i] = 255; DAbsMag[i] = 99; DRadius[i] = 0;
                    }
                    ProcSlotBase = n; ProcNameBase = ns;
                    DsoCount = cap;
                }
                for (int i = 0; i < DsoCount; i++) if (Display(DsoName(i)) == "Milky Way") { MilkyWay = i; break; }
                KCFlow.Init();
                Debug.Log("[KerbalCosmos] deep-sky catalog loaded: " + DsoCount + " objects (Milky Way index " + MilkyWay + ")");
            }
            catch (Exception e) { DsoCount = 0; Debug.LogError("[KerbalCosmos] deep-sky catalog load FAILED (" + path + "): " + e.Message); }
        }

        static void LoadWiki()
        {
            string path = Path.Combine(Dir, "wiki.txt");
            try
            {
                if (!File.Exists(path)) return;
                string key1 = null, key2 = null; var sb = new StringBuilder();
                foreach (string line in File.ReadAllLines(path, Encoding.UTF8))
                {
                    if (line.StartsWith("#") && !line.StartsWith("###")) continue;
                    if (line.StartsWith("### "))
                    {
                        Flush(key1, key2, sb);
                        string[] k = line.Substring(4).Split('|'); key1 = k[0]; key2 = k.Length > 1 ? k[1] : null; sb.Length = 0;
                    }
                    else sb.AppendLine(line);
                }
                Flush(key1, key2, sb);
                Debug.Log("[KerbalCosmos] descriptions loaded: " + Wiki.Count);
            }
            catch (Exception e) { Debug.Log("[KerbalCosmos] wiki load failed: " + e.Message); }
        }
        static void Flush(string a, string b, StringBuilder sb)
        {
            if (a == null) return; string t = sb.ToString().Trim();
            if (!string.IsNullOrEmpty(a)) Wiki[a] = t; if (!string.IsNullOrEmpty(b)) Wiki[b] = t;
        }

        // ---------- names ----------
        public static string FullName(int nameIdx, string[] table) { return nameIdx >= 0 && nameIdx < table.Length ? table[nameIdx] : "?"; }
        /// <summary>First alias ("Alpha Centauri" from "Alpha Centauri/ALF Cen/Bungula/Gliese 559|ALF Cen A;ALF Cen B").</summary>
        public static string Display(string full) { string a = full.Split('|')[0]; int k = a.IndexOf('/'); return k < 0 ? a : a.Substring(0, k); }
        public static string[] Aliases(string full) { return full.Split('|')[0].Split('/'); }
        public static string[] Components(string full) { int k = full.IndexOf('|'); return k < 0 ? new string[0] : full.Substring(k + 1).Split(';'); }
        public static string StarName(int i) { return FullName(NameIdx[i], Strings); }
        public static string DsoName(int i) { return FullName(DNameIdx[i], DStrings); }

        // ---------- frames ----------
        static CelestialBody Sun { get { return Planetarium.fetch != null && Planetarium.fetch.Sun != null ? Planetarium.fetch.Sun : FlightGlobals.Bodies[0]; } }

        /// <summary>KSP world position (m) -> inertial equatorial B1950 parsecs, relative to the Sun.</summary>
        public static Vector3d WorldToPc(Vector3d world)
        {
            Vector3d off = world - Sun.position;
            Vector3d u = QuaternionD.Inverse(Planetarium.Rotation) * off;
            return new Vector3d(u.x / PC, u.z / PC, u.y / PC);
        }
        /// <summary>Inertial equatorial parsecs (relative to the Sun) -> KSP world position (m).</summary>
        public static Vector3d PcToWorld(Vector3d pc)
        {
            Vector3d u = new Vector3d(pc.x * PC, pc.z * PC, pc.y * PC);
            return Sun.position + Planetarium.Rotation * u;
        }
        /// <summary>World direction -> inertial equatorial unit vector.</summary>
        public static Vector3d WorldDirToEq(Vector3d dir)
        {
            Vector3d u = QuaternionD.Inverse(Planetarium.Rotation) * dir;
            return new Vector3d(u.x, u.z, u.y);
        }
        public static Vector3d StarPc(int i) { return new Vector3d(X[i], Y[i], Z[i]); }
        /// <summary>Where the table has it: year 0, pc from the Sun.</summary>
        public static Vector3d DsoBase(int i) { return KCFlow.X0 != null ? new Vector3d(KCFlow.X0[i], KCFlow.Y0[i], KCFlow.Z0[i]) : new Vector3d(DX[i], DY[i], DZ[i]); }
        /// <summary>A galaxy now, in the frame that rests with the Milky Way's centre (nebulae and clusters: year 0).</summary>
        public static Vector3d DsoStill(int i) { return new Vector3d(DX[i], DY[i], DZ[i]); }
        /// <summary>Where it is now, pc from the Sun (KCTime).</summary>
        public static Vector3d DsoPc(int i) { return KCTime.DsoNow(i); }
        public static bool InsideMilkyWay(Vector3d camPc)
        {
            if (MilkyWay < 0) return camPc.magnitude < 3e4;
            return (camPc - DsoPc(MilkyWay)).magnitude < DRadius[MilkyWay];
        }
        /// <summary>Equatorial (pc frame) vector -> galaxy-cube local (Unity x,y,z = equatorial X,Z,Y).</summary>
        public static Vector3 EqToLocal(Vector3 v) { return new Vector3(v.x, v.z, v.y); }

        /// <summary>Star radius in metres: catalog RadSol, else from luminosity and temperature.</summary>
        public static double StarRadius(int i)
        {
            if (RadSol[i] > 0) return RadSol[i] * RSUN;
            switch (Kind[i])
            {
                case 2: return 0.0125 * RSUN;
                case 3: return 0.1 * RSUN;
                case 4: return 1.2e4;
                case 5: return 3e4;
            }
            if (AbsMag[i] > 90) return RSUN;
            double T = Teff[i] > 0 ? Teff[i] : 5772, L = Math.Pow(10, -0.4 * (AbsMag[i] - 4.83)) * KCPlanets.AllLight(T);
            double R = Math.Sqrt(L) * (5772.0 / T) * (5772.0 / T);
            return Math.Max(0.05, Math.Min(1500, R)) * RSUN;
        }

        /// <summary>Blackbody colour for a temperature (Helland fit), softened toward white like the eye sees stars.</summary>
        public static Color32 TeffColor(float teff, float soften = 0.45f)
        {
            double t = Math.Max(1000, Math.Min(40000, teff > 0 ? teff : 5800)) / 100.0, r, g, b;
            if (t <= 66) { r = 255; g = 99.4708025861 * Math.Log(t) - 161.1195681661; b = t <= 19 ? 0 : 138.5177312231 * Math.Log(t - 10) - 305.0447927307; }
            else { r = 329.698727446 * Math.Pow(t - 60, -0.1332047592); g = 288.1221695283 * Math.Pow(t - 60, -0.0755148492); b = 255; }
            r = r * (1 - soften) + 255 * soften; g = g * (1 - soften) + 255 * soften; b = b * (1 - soften) + 255 * soften;
            return new Color32((byte)Math.Max(0, Math.Min(255, r)), (byte)Math.Max(0, Math.Min(255, g)), (byte)Math.Max(0, Math.Min(255, b)), 255);
        }

        // ---------- formatting ----------
        static readonly CultureInfo CI = CultureInfo.InvariantCulture;
        static string Few(double x) { return x.ToString(x < 10 ? "0.###" : x < 100 ? "0.#" : "#,0", CI); }
        public static string Dist(double m)
        {
            if (m < 1e4) return m.ToString("0", CI) + " m";
            if (m < 0.01 * AU) return (m / 1e3).ToString("#,0", CI) + " km";
            if (m < 0.05 * LY) return Few(m / AU) + " AU";
            if (m < 1e6 * LY) return Few(m / LY) + " ly";
            if (m < 1e9 * LY) return Few(m / (1e6 * LY)) + " Mly";
            return Few(m / (1e9 * LY)) + " Gly";
        }
    }
}
