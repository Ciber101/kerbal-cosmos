// KerbalCosmos: planetary systems, second edition. What is different from the first (KCPlanets.Generate, "gen 1"), which saved games keep:
//  * a star's whole light counts, not only the visible part: red dwarfs warm their planets as much as they do in fact, and weigh what they weigh;
//  * stars with well known planets have those (orbits, masses and sizes as published, the names astronomers gave them);
//  * planets of one star of a pair stay where the other cannot pull them away;
//  * giants stand tilted; their moons go round in the plane of their belts and rings;
//  * seas only where the air at the ground lets water be liquid; worlds of many Earth masses keep their gas and are small Neptunes.
// A system a saved game has written down stays as it was, whatever happens here. For systems of old games that are not written down but that
// something hangs on (a base, a name), see LoadEdition.
using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace KerbalCosmos
{
    public static partial class KCPlanets
    {
        // ---------------------------------------------------------------- which edition
        // A star's planets have to stay the same for a game for good: the second edition must not be changed either, a third one would need a number.
        // The first counts for the stars in these two lists; both are made once, when a game from before the second edition is read, and
        // go with the game from then on. A star is in them when the game has its planets written down (craft there), a base there, science or
        // other records of its planets, or names the player gave them.
        static readonly HashSet<long> oldKeys = new HashSet<long>(); static readonly HashSet<string> oldNames = new HashSet<string>();
        // the planets themselves of old systems, as the game had them written down: early versions made them in yet other ways, so that they could not be
        // made again once the last craft had left
        static readonly Dictionary<long, ConfigNode> oldSys = new Dictionary<long, ConfigNode>();
        static bool Old(long key, string starName)
        {
            if (oldKeys.Contains(key)) return true; if (oldNames.Count > 0 && starName != null) foreach (string n in oldNames) if (n.Length > starName.Length && n[starName.Length] == ' ' && n.StartsWith(starName, StringComparison.Ordinal)) return true; return false;
        }
        // a system of the first edition that has just been read from a game
        static void KeepOld(Sys s)
        {
            oldKeys.Add(s.key); var c = new ConfigNode("WORLDOLD"); c.AddValue("key", s.key.ToString(IC)); c.AddValue("starName", s.starName); c.AddValue("L", s.L.ToString("R", IC)); c.AddValue("teff", s.teff.ToString("R", IC)); c.AddValue("massSol", s.massSol.ToString("R", IC)); Write(c, s); oldSys[s.key] = c;
        }
        static Sys OldAgain(long key, int star)
        {
            ConfigNode c; if (!oldSys.TryGetValue(key, out c)) return null;
            try { Sys s = Read(c, key, c.GetValue("starName"), double.Parse(c.GetValue("L"), IC), double.Parse(c.GetValue("teff"), IC), double.Parse(c.GetValue("massSol"), IC)); if (s != null) s.star = star; return s; } catch (Exception e) { Debug.LogWarning("[KerbalCosmos.Planets] kept planets not readable: " + e.Message); return null; }
        }
        public static void SaveEdition(ConfigNode n)
        {
            foreach (KeyValuePair<long, ConfigNode> kv in oldSys) if (!(KCProxies.Bound != null && KCProxies.Bound.key == kv.Key) && !KCProxies.IsParked(kv.Key)) n.AddNode(kv.Value.CreateCopy());          // (those are in the file anyway)
            n.AddValue("worlds", "2"); foreach (long k in oldKeys) n.AddValue("worldsOld", k.ToString(IC)); foreach (string s in oldNames) n.AddValue("worldsOldName", s);
        }
        /// <summary>A game is read (n: our node in it), before any system in it.</summary>
        public static void LoadEdition(ConfigNode n)
        {
            oldKeys.Clear(); oldNames.Clear(); oldSys.Clear(); if (n == null) return; long k; foreach (ConfigNode c in n.GetNodes("WORLDOLD")) if (long.TryParse(c.GetValue("key") ?? "", NumberStyles.Integer, IC, out k)) oldSys[k] = c.CreateCopy();
            if (n.HasValue("worlds")) { foreach (string t in n.GetValues("worldsOld")) if (long.TryParse(t, NumberStyles.Integer, IC, out k)) oldKeys.Add(k); foreach (string t in n.GetValues("worldsOldName")) oldNames.Add(t); return; }
            if (long.TryParse(n.GetValue("key") ?? "", NumberStyles.Integer, IC, out k)) oldKeys.Add(k);
            foreach (ConfigNode p in n.GetNodes("PARKED")) { ConfigNode s = p.GetNode("SYS"); if (s != null && long.TryParse(s.GetValue("key") ?? "", NumberStyles.Integer, IC, out k)) oldKeys.Add(k); }
            ConfigNode w = n.GetNode("WORLDS"); if (w != null)
            {
                foreach (ConfigNode c in w.GetNodes("WORLD")) if (long.TryParse(c.GetValue("system") ?? "", NumberStyles.Integer, IC, out k)) oldKeys.Add(k);
                foreach (ConfigNode c in w.GetNodes("NAME")) { string of = c.GetValue("of") ?? ""; int i = of.IndexOf('#'); if (i > 0 && long.TryParse(of.Substring(i + 1), NumberStyles.Integer, IC, out k)) oldKeys.Add(k); }
            }
            foreach (long q in KCLaunchSites.KeysIn(n)) oldKeys.Add(q); w = n.GetNode("NAMES"); if (w != null) foreach (ConfigNode c in w.GetNodes("NAME")) { string of = c.GetValue("of"); if (!string.IsNullOrEmpty(of)) oldNames.Add(of); }
            Debug.Log("[KerbalCosmos.Planets] a game from before the second edition of the planets: " + oldKeys.Count + " stars keep the ones they had" + (oldNames.Count > 0 ? ", and those with a planet named by the player" : ""));
        }

        // ---------------------------------------------------------------- the star
        /// <summary>All of a star's light over its visible light, both against the Sun's: the bolometric correction of ordinary stars by temperature.</summary>
        public static double AllLight(double teff)
        {
            double T = teff > 0 ? teff : 5772; int k = 0; while (k < bcT.Length - 2 && T > bcT[k + 1]) k++; double u = Math.Max(0, Math.Min(1, (Math.Log(T) - Math.Log(bcT[k])) / (Math.Log(bcT[k + 1]) - Math.Log(bcT[k])))); return Math.Pow(10, -0.4 * (bcV[k] + (bcV[k + 1] - bcV[k]) * u + 0.08));
        }
        static readonly double[] bcT = { 2000, 2400, 2560, 2800, 3050, 3200, 3400, 3550, 3700, 3850, 4100, 4400, 5000, 5772, 6500, 7500, 8500, 9700, 12000, 15400, 20000, 30000, 40000 }, bcV = { -6.8, -5.9, -5.45, -4.55, -3.75, -2.9, -2.2, -1.8, -1.5, -1.2, -0.9, -0.65, -0.3, -0.08, -0.02, 0.02, -0.04, -0.2, -0.7, -1.35, -2.0, -3.0, -3.8 };
        /// <summary>Mass of a star nobody has weighed, Suns: from all its light. Giants shine far above their weight.</summary>
        public static double MassOf(double L, double teff, int kind)
        {
            if (kind == 2) return 0.6; if (kind == 3) return 0.05; if (kind == 4) return 1.4; if (kind == 5) return 8;
            if (teff < 5400 && L > 4) return Math.Min(20, Math.Max(1.1, 1.1 * Math.Pow(L / 40, 0.22)));
            return Math.Max(0.08, Math.Min(60, L < 0.033 ? Math.Pow(L / 0.23, 1 / 2.3) : L < 16 ? Math.Pow(L, 0.25) : Math.Pow(L / 1.4, 1 / 3.5)));
        }
        /// <summary>The numbers of a star's node in the star tables, by its key: mass (Suns, 0: not known) and radius (m).</summary>
        static double KnownMass(long key) { long kind = key >> 56, low = key & ((1L << 56) - 1); double m = kind == 0 && low < KCCatalog.StarCount ? KCCatalog.MassSol[low] : kind == 2 && low < KCMulti.Count ? KCMulti.MassSol((int)low) : 0; return m > 0.01 ? m : 0; }
        static double KnownRadius(long key) { long kind = key >> 56, low = key & ((1L << 56) - 1); return kind == 0 && key >= 0 && low < KCCatalog.StarCount ? KCCatalog.StarRadius((int)low) : kind == 2 && low < KCMulti.Count ? KCMulti.Radius((int)low) : 0; }

        // ---------------------------------------------------------------- known planets
        // star | planet letter, distance (AU), mass (Earths), eccentricity, radius (Earths, 0: from the mass); published values, rounded
        static readonly string[] known =
        {
            "Proxima|d .0289 .26 .04|b .0486 1.07 .02", "TRAPPIST-1|b .01154 1.37 .006 1.12|c .0158 1.31 .006 1.10|d .02227 .39 .008 .79|e .02925 .69 .005 .92|f .03849 1.04 .01 1.05|g .04683 1.32 .002 1.13|h .06189 .33 .006 .76",
            "Barnard's Star|d .0188 .26 .04|b .0229 .30 .03|c .0274 .34 .08|e .0381 .19 .04", "Tau Ceti|g .133 1.75 .06|h .243 1.83 .23|e .538 3.93 .18|f 1.334 3.93 .16", "EPS Eri|b 3.53 207 .07",
            "51 Peg|b .0527 146 .01", "55 Cnc A|e .0154 7.99 .05 1.88|b .1134 264 0|c .2373 54.5 .03|f .7708 44.8 .08|d 5.96 1233 .13", "61 Vir|b .0502 5.1 .12|c .2175 18.2 .14|d .476 22.9 .35",
            "UPS And A|b .0595 218 .02|c .828 4443 .25|d 2.51 3257 .3", "HD 209458|b .0471 219 .01 15.2", "HD 189733|b .0310 359 .01 12.5", "HD 219134|b .0388 4.74 0 1.60|c .0653 4.36 .06 1.51|f .1463 7.3 .15|d .237 16.2 .14|g .375 10.8 0|h 3.11 108 .06",
            "GJ 581|e .0282 1.66 .12|b .0406 15.8 .02|c .0721 5.5 .03", "Gliese 667 C|b .0505 5.6 .12|c .125 3.8 .02", "GJ 876|d .0208 6.83 .2|c .1296 227 .256|b .2083 723 .03|e .3343 14.6 .06", "GJ 436|b .0291 22.1 .14 4.17",
            "GJ 1214|b .0141 8.17 .01 2.74", "GJ 1132|b .0153 1.66 .02 1.13", "LHS 1140|c .0270 1.91 .03 1.27|b .0946 5.6 .04 1.73", "TOI-700|b .0677 .9 .04 .91|c .0929 7.5 .04 2.6|e .134 .8 .04 .95|d .163 1.3 .04 1.07",
            "Teegarden's Star|b .0259 1.16 .03|c .0455 1.05 .04|d .0791 .82 .07", "Wolf 1061|b .0375 1.91 .15|c .089 3.41 .11|d .47 7.7 .4", "Ross 128|b .0496 1.40 .12", "Lalande 21185|b .0788 2.7 .06|c 2.94 13.6 .13",
            "Kepler-11|b .091 1.9 .04 1.8|c .107 2.9 .03 2.87|d .155 7.3 0 3.12|e .195 8.0 .01 4.19|f .25 2.0 .01 2.49|g .466 8 .1 3.33", "Kepler-22|b .849 9 .1 2.38", "Kepler-62|b .0553 2.1 .07 1.31|c .0929 .13 .1 .54|d .12 5.5 .09 1.95|e .427 4.5 .1 1.61|f .718 2.8 .06 1.41",
            "Kepler-90|b .074 2.3 0 1.31|c .089 1.8 0 1.19|i .107 2.3 0 1.32|d .32 8 0 2.88|e .42 7.5 0 2.67|f .48 8 .01 2.89|g .71 15 .05 8.1|h 1.01 203 .03 11.3", "Kepler-186|b .0378 1.3 .02 1.07|c .0574 2.1 .02 1.25|d .0861 2.9 .02 1.4|e .1216 2.2 .02 1.27|f .4 1.7 .04 1.17",
            "Kepler-442|b .409 2.4 .04 1.34", "Kepler-452|b 1.046 5 .04 1.63", "K2-18|b .159 8.63 .09 2.61", "HR 8799|e 16.4 3180 .15 13|d 26.7 3180 .11 13|c 41.4 2640 .05 13|b 71.6 1910 .02 13", "BET Pic|c 2.68 2600 .3 13|b 10 3270 .1 15",
            "Pollux|b 1.64 731 .02", "WASP-12|b .0234 467 .01 21.3", "KELT-9|b .0346 916 0 21.2", "WASP-121|b .0254 376 0 19.7", "70 Vir|b .484 2370 .4", "47 UMa|b 2.1 804 .03|c 3.6 172 .1|d 11.6 521 .16",
            "HD 40307|b .0468 3.8 .06|c .0799 6.4 .05|d .1321 8.75 .07|f .247 3.6 .02|g .6 7.1 .25", "HD 10180|c .0641 13.2 .07|d .1286 11.9 .13|e .270 25 .05|f .493 23.9 .13|g 1.43 21.4 .1|h 3.4 65.8 .1",
        };
        static Dictionary<string, string> knownBy;
        static string KnownOf(long key)
        {
            if (knownBy == null) { var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); foreach (string k in known) { int i = k.IndexOf('|'); d[k.Substring(0, i)] = k.Substring(i + 1); } knownBy = d; }
            long kind = key >> 56, low = key & ((1L << 56) - 1); string nm = kind == 0 && key >= 0 && low < KCCatalog.StarCount ? KCCatalog.StarName((int)low) : kind == 2 && low < KCMulti.Count ? KCMulti.Name((int)low) : null; if (nm == null) return null;
            foreach (string a in KCCatalog.Aliases(nm)) { string r; if (knownBy.TryGetValue(a.Trim(), out r)) return r; } return null;
        }

        // ---------------------------------------------------------------- the pair
        /// <summary>How far out a planet of this star can stay, AU: a quarter of the way to its companion at their closest.</summary>
        static double Room(long key)
        {
            if (key >> 56 != 2) return double.MaxValue; int n = (int)(key & ((1L << 56) - 1)); return n < KCMulti.Count ? 0.25 * KCMulti.Nearest(n) : double.MaxValue;
        }

        // ---------------------------------------------------------------- a system
        static Sys Second(long key, int star, string starName, double Lv, double teff, double massSol)
        {
            double L = Math.Max(1e-7, Lv * AllLight(teff)); var s = new Sys { star = star, key = key, starName = starName, L = L, Lv = Lv, teff = teff, massSol = Math.Max(0.02, massSol), gen = 2 };
            st = 0x9E3779B97F4A7C15UL ^ ((ulong)key * 0xBF58476D1CE4E5B9UL) ^ ((ulong)key >> 29); if (st == 0) st = 1; for (int k = 0; k < 4; k++) U();
            double z = 2 * U() - 1, ph = 2 * Math.PI * U(), rr = Math.Sqrt(1 - z * z); s.n = new Vector3d(rr * Math.Cos(ph), rr * Math.Sin(ph), z);
            s.u = Math.Abs(s.n.z) < 0.9 ? Vector3d.Cross(s.n, new Vector3d(0, 0, 1)).normalized : Vector3d.Cross(s.n, new Vector3d(1, 0, 0)).normalized; s.v = Vector3d.Cross(s.n, s.u);
            ConfigNode own = OwnOf(key); if (own != null) { Own(s, own); if (s.bodies.Count > 0) { Grounds(s); return s; } }
            string real = KnownOf(key);
            if (real != null)
            {
                foreach (string one in real.Split('|'))
                {
                    string[] q = one.Split(' '); Func<int, double> D = i => i < q.Length ? double.Parse(q[i], NumberStyles.Float, IC) : 0; var b = new Body { name = starName + " " + q[0], massE = D(2) }; double R = D(4), M = b.massE;
                    b.type = R > 7 || M > 60 ? 2 : R > 1.75 || R == 0 && M > 6 ? 4 : 0; Planet(s, b, D(1), D(3), R); if (s.bodies.Count >= MOST) break;
                }
                Grounds(s); return s;
            }
            if (teff > 35000 || U() < (teff > 10000 ? 0.35 : teff > 7000 ? 0.15 : 0.06)) return s;                      // no planets
            int n = Math.Min(Letters.Length, 3 + (int)(-Math.Log(Math.Max(1e-9, U())) * 3.4)); double Rsun = StarRadiusM(s) / 6.957e8, aIn = Math.Max(0.034 * Math.Sqrt(s.L), 3 * Rsun * 0.00465047), snow = 2.7 * Math.Sqrt(s.L), a = aIn * LogU(1.5, 12), room = Room(key), most = Math.Min(room, 0.02 * 2.0e5 * Math.Pow(s.massSol, 1.0 / 3)), prevM = 0;
            // small stars have little to build planets from: hardly a giant among them, more small ones close in
            double small = Math.Min(1, s.massSol / 0.6);
            for (int k = 0; k < n && s.bodies.Count < MOST; k++)
            {
                var b = new Body { name = starName + " " + Letters[k] }; double pGiant = (a > snow ? 0.3 : 0.012) * small, pIce = (a > snow ? 0.3 : 0.12) * (0.5 + 0.5 * small), r = U(), lm;
                if (r < pGiant) { b.type = 2; lm = Clamp(2.5 + 0.35 * Gauss(), 1.9, 3.7); } else if (r < pGiant + pIce) { b.type = 4; lm = Clamp(1.2 + 0.25 * Gauss(), 0.6, 1.8); } else { b.type = 0; lm = Clamp(-0.2 + 0.6 * Gauss(), -2.0, 1.0); }
                b.massE = Math.Pow(10, lm); if (b.type == 0 && b.massE > 5) b.type = 4;                                 // more than that and a planet keeps the gas it was born in
                if (k > 0) { double mu = (b.massE + prevM) * 3.0034e-6 / s.massSol, rh = Math.Pow(mu / 3, 1.0 / 3); Body last = s.bodies.FindLast(q => q.parent == null); if (last != null) a = Math.Max(a, last.a * (1 + 10 * rh) / (1 - 5 * rh)); }
                if (a > most) break; Planet(s, b, a, Math.Min(0.5, Rayleigh(0.04)), 0); prevM = b.massE; a *= Clamp(Math.Exp(Math.Log(1.7) + 0.3 * Gauss()), 1.2, 4.0);
            }
            Grounds(s); return s;
        }
        // one planet with its rings and moons; b has its name, mass and kind
        static void Planet(Sys s, Body b, double a, double e, double RE_)
        {
            b.a = a; b.e = e; b.inc = Rayleigh(1.5) * Math.PI / 180; b.node = 2 * Math.PI * U(); b.argp = 2 * Math.PI * U(); b.M0 = 2 * Math.PI * U(); b.periodDays = 365.25 * Math.Sqrt(a * a * a / s.massSol); b.teq = 278.6 * Math.Pow(s.L, 0.25) / Math.Sqrt(a);
            if (b.type == 0) b.type = b.teq > 900 ? 3 : b.teq < 150 ? 1 : 0; Dress(b); if (RE_ > 0) b.R = RE_ * RE; Water(b); s.bodies.Add(b); b.sys = s; bool giant = b.type == 2 || b.type == 4;
            if (giant)
            {
                // how far it leans: mostly up to thirty degrees, ice giants any way; close to the star the tides have set them upright
                double close = Clamp((b.periodDays - 10) / 60, 0, 1), lean = close * (U() < (b.type == 4 ? 0.45 : 0.12) ? 100 * U() : Math.Min(60, Rayleigh(17))) * Math.PI / 180, oa = 2 * Math.PI * U(); b.axis = (s.n * Math.Cos(lean) + (s.u * Math.Cos(oa) + s.v * Math.Sin(oa)) * Math.Sin(lean)).normalized;
                if (b.teq < 700 && U() < (b.type == 2 ? 0.35 : 0.6)) { b.ring = true; b.rIn = 1.2 + 0.5 * U(); b.rOut = b.rIn + 0.4 + 1.4 * U(); b.rc = Color.Lerp(Jit(Color.Lerp(b.c1, new Color(0.8f, 0.75f, 0.65f), 0.5f), 0.15), new Color(0.82f, 0.76f, 0.66f), 0.5f); b.rOpac = (float)(0.4 + 0.6 * U()); RingPlane(b, b.axis); }
            }
            double hill = b.a * (1 - b.e) * Math.Pow(b.massE * 3.0034e-6 / (3 * s.massSol), 1.0 / 3) * KCCatalog.AU, far = 0.3 * hill;
            if (giant)
            {
                int nm = Math.Min(Roman.Length, (b.type == 2 ? 2 : 1) + (int)(U() * (b.type == 2 ? 6 : 4))); double ma = b.R * (5 + 4 * U()), share = b.massE * 2e-4;
                for (int q = 0; q < nm && ma < Math.Min(far, b.R * 60); q++) { int at = s.bodies.Count; Moon(s, b, q, ma, Clamp(share / nm * Math.Exp(0.8 * Gauss()), 1e-5, 0.3), 0.008, 0.5); if (s.bodies.Count > at) About(s, s.bodies[at], b.axis); ma *= Math.Pow(Clamp(Math.Exp(Math.Log(2.0) + 0.2 * Gauss()), 1.4, 3.5), 2.0 / 3); }
            }
            else if (b.massE > 0.05 && U() < 0.42)
            {
                int nm = U() < 0.3 ? 2 : 1; double ma = b.R * LogU(9, 45); for (int q = 0; q < nm && ma < far; q++) { Moon(s, b, q, ma, b.massE * LogU(2e-5, 0.02), 0.02, 4); ma *= 1.7 + 1.5 * U(); }
            }
        }
        // a moon's orbit, given about the system's plane, laid about another axis: node and inclination in the numbers KSP gets
        static void About(Sys s, Body m, Vector3d axis)
        {
            Vector3d x = Math.Abs(axis.z) < 0.9 ? Vector3d.Cross(axis, new Vector3d(0, 0, 1)).normalized : Vector3d.Cross(axis, new Vector3d(1, 0, 0)).normalized, y = Vector3d.Cross(axis, x), n = (axis * Math.Cos(m.inc) + (x * Math.Sin(m.node) - y * Math.Cos(m.node)) * Math.Sin(m.inc)).normalized;
            double nu = Vector3d.Dot(n, s.u), nv = Vector3d.Dot(n, s.v), nn = Vector3d.Dot(n, s.n); m.inc = Math.Acos(Math.Max(-1, Math.Min(1, nn))); m.node = Math.Atan2(nu, -nv); if (m.node < 0) m.node += 2 * Math.PI;
        }
        public static void RingPlane(Body b, Vector3d axis) { b.rn = axis; b.ru = Math.Abs(axis.z) < 0.9 ? Vector3d.Cross(axis, new Vector3d(0, 0, 1)).normalized : Vector3d.Cross(axis, new Vector3d(1, 0, 0)).normalized; b.rv = Vector3d.Cross(axis, b.ru); }
        // seas between frost and heat at the ground: air is made thinner or thicker as far as is likely, else the world is dry
        static void Water(Body b)
        {
            if (!(b.water > 0)) return; for (int k = 0; k < 24 && KCAtmo.SurfaceT(b) > 316 && b.atmo > 0.36f; k++) b.atmo -= 0.025f; for (int k = 0; k < 24 && KCAtmo.SurfaceT(b) < 272 && b.atmo < 0.95f; k++) b.atmo += 0.025f;
            double T = KCAtmo.SurfaceT(b); if (T > 262 && T < 322) return; b.water = 0; b.albedo = 0.2f; Look(b);
        }
    }
}
