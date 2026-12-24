// KerbalCosmos: the air of the procedural planets as KSP feels it: drag, lift, parachutes, engines, heat, the gauge, the heights where
// KSP switches (turning frame, time warp, navball, science). Set the way RSS sets up Earth, Venus, Mars and Titan.
using System;
using System.Collections.Generic;
using UnityEngine;

namespace KerbalCosmos
{
    /// <summary>KSP atmospheres for procedural bodies that have one in KCPlanets (b.atmo).</summary>
    public static class KCAtmo
    {
        public struct Info { public double P0, T0, H, M, depth; public bool oxygen; }
        public static readonly Dictionary<CelestialBody, Info> Last = new Dictionary<CelestialBody, Info>();
        const double GAS = 8.31446;
        /// <summary>Pressure at altitude 0, kPa.</summary>
        public static double Pressure0(KCPlanets.Body b)
        {
            if (b == null || b.atmo <= 0) return 0;
            if (b.type == 2 || b.type == 4) return 1000.0;
            double p = 101.325 * Math.Pow(b.atmo / 0.6, 3) * Math.Sqrt(Math.Min(5, Math.Max(0.2, b.massE)));
            return b.type == 3 ? p * 8 : p;                                                    // lava worlds: thick, hot (Venus-like)
        }
        /// <summary>Mean temperature at altitude 0, K: what the star gives after reflection, and a greenhouse that grows with the
        /// air (checked against Earth 288 K, Mars 211 K, Venus about 700 K).</summary>
        public static double SurfaceT(KCPlanets.Body b)
        {
            double p = Pressure0(b) / 101.325; if (b.type == 2 || b.type == 4) return Math.Max(30, b.teq * (1 + 0.2 * Math.Log(1 + p)));
            return Math.Max(20, b.teq * Math.Pow(1 - Math.Min(0.9, Math.Max(0, b.albedo)), 0.25) * (1 + 0.19 * Math.Log(1 + p) + 0.013 * p));
        }
        /// <summary>Air a jet engine and a kerbal could use: only where something lives that makes it.</summary>
        public static bool Oxygen(KCPlanets.Body b) { return b.type == 0 && b.water > 0 && b.teq > 240 && b.teq < 340; }
        // what the air is made of, by its weight, kg/mol: hydrogen and helium, nitrogen and oxygen, nitrogen with methane (Titan),
        // carbon dioxide (Venus, Mars); and how stiff it is against squeezing (its adiabatic index: CO2 softens with heat)
        static double Gas(KCPlanets.Body b, double T0, out double gamma)
        {
            if (b.type == 2 || b.type == 4) { gamma = 1.43; return 0.0023; }
            if (Oxygen(b)) { gamma = 1.4; return 0.02896; }
            if (b.type == 1 || b.type == 0 && b.teq < 130) { gamma = 1.4; return 0.0276; }
            gamma = 1.3 - 0.1 * Math.Min(1, Math.Max(0, (T0 - 220) / 500)); return 0.0434;
        }

        /// <summary>The air of a planet that is not a KSP body (now).</summary>
        public static Info Of(KCPlanets.Body b)
        {
            if (b == null || b.atmo <= 0) return new Info(); double P0 = Pressure0(b), T0 = SurfaceT(b), gamma, M = Gas(b, T0, out gamma), g = b.massE * 3.986004418e14 / (b.R * b.R), H = GAS * T0 / (M * g); return new Info { P0 = P0, T0 = T0, H = H, M = M, depth = Math.Min(0.3 * b.R, 15 * H), oxygen = Oxygen(b) };
        }

        public static void Apply(CelestialBody cb, KCPlanets.Body b, double R, double mu)
        {
            cb.atmosphere = false; cb.atmosphereContainsOxygen = false; cb.atmosphereDepth = 0; cb.convectionMultiplier = cb.shockTemperatureMultiplier = 1; Last.Remove(cb); if (b == null) return;
            try { if (b.atmo > 0) Air(cb, b, R, mu); }
            catch (Exception e) { cb.atmosphere = false; Last.Remove(cb); Debug.LogError("[KerbalCosmos.Atmo] " + b.name + ": " + e); }
            try { if (cb.pqsController != null) KCProxies.ScaleFades(cb, cb.pqsController, R); } catch (Exception e) { Debug.LogWarning("[KerbalCosmos.Atmo] " + b.name + ": " + e.Message); }      // (the height goes by the air: KCHandover.Height)
            try { NoGround(cb, b.type == 2 || b.type == 4); } catch (Exception e) { Debug.LogWarning("[KerbalCosmos.Atmo] " + b.name + ": " + e.Message); }
            try { Limits(cb, R, cb.atmosphere ? cb.atmosphereDepth : 0); } catch (Exception e) { Debug.LogWarning("[KerbalCosmos.Atmo] " + b.name + ": " + e.Message); }
        }
        static void Air(CelestialBody cb, KCPlanets.Body b, double R, double mu)
        {
            double g = mu / (R * R), P0 = Pressure0(b), T0 = SurfaceT(b), gamma, M = Gas(b, T0, out gamma), H = GAS * T0 / (M * g); bool oxygen = Oxygen(b);
            // It gets colder on the way up by two thirds of what rising dry air loses where there is water in it (the Earth's 6.5 K a km), by
            // most of it where there is none, as far as about 0.2 bar, then no more. The pressure falls with the weight of what is above: colder air is denser and thins out sooner.
            double wet = b.water > 0 ? 0.665 : 0.85, cp = gamma / (gamma - 1) * GAS / M, lapse = wet * g / cp, cold = T0 * Math.Min(0.8, Math.Pow(22 / Math.Max(P0, 22), wet * (gamma - 1) / gamma));
            double at = (T0 - cold) / lapse, most = 0.3 * R, dz = H / 200, z = 0, p = P0; const double TOP = 1e-6;                               // kPa where KSP's air ends (RSS ends Earth, Venus and Mars there: with 1e-4 a craft met the air at once, not little by little)
            // Far up (from about 1e-4 kPa, 91 km over the Earth) the star's hard light warms what is left: 560 K at 140 km there, so the air fades out
            // slowly. Carbon dioxide cools itself and stays cold (Venus, Mars), less so close to a star.
            double warm = M > 0.04 ? Math.Min(0.25, 0.04 * Math.Pow(Math.Max(0.2, b.teq / 330), 2)) : 0.25, Hc = GAS * cold / (M * g), zt = -1; Func<double, double> Temp = h => { if (h < at) return T0 - lapse * h; if (zt < 0 || h <= zt) return cold; double y = (h - zt) / Hc; return cold * (1 + warm * y * y / (y + 2)); };
            var zs = new List<double> { 0 }; var ps = new List<double> { P0 };
            while (z < most && p > TOP && zs.Count < 200)
            {
                for (int i = 0; i < 100; i++) { double zm = z + dz * 0.5, gm = g * R * R / ((R + zm) * (R + zm)); if (zt < 0 && p < 1.6e-4 && z >= at) zt = z; p *= Math.Exp(-dz * gm * M / (GAS * Temp(zm))); z += dz; }
                zs.Add(z); ps.Add(p);
            }
            int n = zs.Count - 1; double lp = Math.Log(ps[n - 1]), lq = Math.Log(Math.Max(1e-300, ps[n])), end = Math.Min(most, zs[n - 1] + (zs[n] - zs[n - 1]) * Math.Min(1, (lp - Math.Log(TOP)) / Math.Max(1e-9, lp - lq)));
            ps[n] = Math.Exp(lp + (lq - lp) * (end - zs[n - 1]) / (zs[n] - zs[n - 1])); zs[n] = end; double depth = Math.Max(5e3, end);
            cb.atmosphere = true; cb.atmosphereContainsOxygen = oxygen; cb.atmosphereDepth = depth; cb.atmospherePressureSeaLevel = P0; cb.atmPressureASL = P0 / 101.325;
            cb.atmosphereTemperatureSeaLevel = T0; cb.atmosphereMolarMass = M; cb.atmosphereAdiabaticIndex = gamma;

            // pressure, kPa against altitude (m); the last bit is bent down to nothing at the top
            var pc = new FloatCurve(); double pe = ps[n];
            for (int i = 0; i <= n; i++) { double zi = zs[i], T = Temp(zi), gi = g * R * R / ((R + zi) * (R + zi)), k = P0 / Math.Max(1e-12, P0 - pe), q = (ps[i] - pe) * k, dp = -ps[i] * gi * M / (GAS * T) * k; pc.Add((float)zi, (float)Math.Max(0, q), (float)dp, (float)(i == n ? 0 : dp)); }
            cb.atmosphereUsePressureCurve = true; cb.atmospherePressureCurveIsNormalized = false; cb.atmospherePressureCurve = pc;

            var tc = new FloatCurve(); tc.Add(0, (float)T0, (float)-lapse, (float)-lapse); if (at < depth * 0.98) { tc.Add((float)at, (float)cold, (float)-lapse, 0); if (zt > at && zt < depth * 0.98) { if (zt > at * 1.01) tc.Add((float)zt, (float)cold, 0, 0); for (int i = 1; i <= 6; i++) { double h = zt + (depth - zt) * i / 6; float m = (float)((Temp(h + 50) - Temp(h - 50)) / 100); tc.Add((float)h, (float)Temp(h), m, m); } } else tc.Add((float)depth, (float)cold, 0, 0); } else tc.Add((float)depth, (float)(T0 - lapse * depth), (float)-lapse, (float)-lapse);
            cb.atmosphereUseTemperatureCurve = true; cb.atmosphereTemperatureCurveIsNormalized = false; cb.atmosphereTemperatureCurve = tc;

            // Coming down from an orbit of the Earth (or Venus) is what KSP's heat shields and RSS's heat are made for: 7.8 km/s. Round a world of six
            // Earth masses the same orbit is 16 km/s, with fifteen times the heat for the same way down, and a craft burst high up where it did not feel
            // any air yet. Heat goes with the third power of the speed, its temperature with the 0.75th (RSS's numbers): so the same entry, measured by
            // the speed of an orbit there, heats a craft as much as at home. Small worlds as RSS's Mars: nothing changed.
            double vs = Math.Max(1, Math.Sqrt(mu / R) / 7850); cb.convectionMultiplier = Math.Pow(vs, -3); cb.shockTemperatureMultiplier = Math.Pow(vs, -0.75);

            // thin air warms and cools a lot between day and night, equator and poles; thick air hardly
            float v = (float)Math.Max(0.15, Math.Min(2.5, Math.Pow(101 / Math.Max(0.1, P0), 0.35))), up = (float)Math.Min(depth, 2.5 * H), e = b.e > 0 ? (float)Math.Min(0.2, 0.25 * b.e) * (float)T0 : 0f;
            cb.atmosphereTemperatureSunMultCurve = Curve(0, 1, up, 0.1f, (float)depth, 0);
            cb.latitudeTemperatureBiasCurve = Curve(0, 10 * v, 45, -2 * v, 90, -36 * v);
            cb.latitudeTemperatureSunMultCurve = Curve(0, 9 * v, 45, 8 * v, 90, 4 * v);
            cb.axialTemperatureSunMultCurve = Curve(0, 0, 45, 0, 90, 0); cb.axialTemperatureSunBiasCurve = Curve(0, 0, 180, 0, 360, 0);
            cb.eccentricityTemperatureBiasCurve = Curve(0, e, 0.5f, 0, 1, -e);
            try { cb.SetupConstants(); } catch (Exception) { }                                 // densities, lapse rates, the thickness the star's light goes through
            var info = new Info { P0 = P0, T0 = T0, H = H, M = M, depth = depth, oxygen = oxygen }; Last[cb] = info; KCAir.Forget(); cb.atmosphericAmbientColor = KCAir.Ambient(b, info, b.sp != null && b.water > 0);
            Debug.Log("[KerbalCosmos.Atmo] " + b.name + ": " + P0.ToString("0.#") + " kPa, " + T0.ToString("0") + " K, " + (M * 1000).ToString("0.#") + " g/mol, scale height " + (H / 1e3).ToString("0.#") + " km, top " + (depth / 1e3).ToString("0") + " km" + (oxygen ? ", oxygen" : ""));
        }
        static FloatCurve Curve(float t0, float v0, float t1, float v1, float t2, float v2)
        {
            var c = new FloatCurve(); float a = (v1 - v0) / (t1 - t0), b = (v2 - v1) / (t2 - t1), m = a * b > 0 ? 0.5f * (a + b) : 0; c.Add(t0, v0, a, a); c.Add(t1, v1, m, m); c.Add(t2, v2, b, b); return c;
        }

        // Giants have no ground. The pool's bodies all have one for KSP: from a few thousand km up the planet's bands faded into a flat grey
        // ball. As with the real Jupiter KSP is told that there is none; the next planet in this place gets it back.
        static readonly Dictionary<CelestialBody, PQS> taken = new Dictionary<CelestialBody, PQS>();
        static void NoGround(CelestialBody cb, bool giant)
        {
            if (!giant || cb.pqsController == null) return; PQS p = cb.pqsController; if (p.isActive) p.DeactivateSphere(); PQSMod_CelestialBodyTransform t = p.GetComponentInChildren<PQSMod_CelestialBodyTransform>(true); if (t != null) t.deactivateAltitude = -1e12;
            taken[cb] = p; cb.pqsController = null; cb.hasSolidSurface = false;      // (KSP's time warp asks a body with a surface for its ground: round a giant it failed every time and the warp was dead)
            if (cb.scaledBody != null) { Renderer r = cb.scaledBody.GetComponent<Renderer>(); if (r != null) r.enabled = true; }
        }
        /// <summary>Another planet comes into this place: its ground is KSP's again.</summary>
        public static void GiveGround(CelestialBody cb) { PQS p; if (cb != null && taken.TryGetValue(cb, out p)) { taken.Remove(cb); if (cb.pqsController == null) cb.pqsController = p; cb.hasSolidSurface = true; } }

        // The heights where KSP changes over. The pool's bodies all had the Mun's: the world stopped turning with the planet at 15 km,
        // in the middle of the air (a jolt on the way up; a craft on a higher mountain would have slid away), and "high above" began at 60 km.
        static void Limits(CelestialBody cb, double R, double depth)
        {
            KCGroundMod m = KCGround.ModOf(cb); double top = m != null && m.HasTerrain ? Math.Max(0, m.GetVertexMaxHeight()) : 0;
            cb.inverseRotThresholdAltitude = (float)Math.Max(Math.Max(15e3, 0.01 * R), Math.Max(1.035 * depth, 1.2 * top + 3e3));
            if (cb.timeWarpAltitudeLimits != null && depth > 0) for (int i = 1; i < cb.timeWarpAltitudeLimits.Length; i++) cb.timeWarpAltitudeLimits[i] = Math.Max(cb.timeWarpAltitudeLimits[i], (float)depth);
            double sw = depth > 0 ? 0.8 * depth / R : 0.01; cb.navballSwitchRadiusMult = (float)sw; cb.navballSwitchRadiusMultLow = (float)(0.95 * sw);
            CelestialBodyScienceParams s = cb.scienceValues; if (s == null) return; s.flyingAltitudeThreshold = Round(depth > 0 ? 0.3 * depth : 18e3); s.spaceAltitudeThreshold = Round(Math.Max(0.4 * R, 2.5 * depth));
        }
        static float Round(double x) { double k = Math.Pow(10, Math.Floor(Math.Log10(Math.Max(1, x))) - 1); return (float)(Math.Round(x / k) * k); }
    }
}
