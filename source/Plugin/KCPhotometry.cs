// Kerbal Cosmos: colours of hot bodies. A black body's spectrum (Planck's law) seen through the CIE 1931 standard observer
// (the multi-lobe Gaussian fit of Wyman, Sloan and Shirley, JCGT 2013) gives XYZ; the standard sRGB (D65) matrix gives
// linear RGB. A 6500 K body is white, the Sun slightly warm, M dwarfs orange, O stars blue-white.
using System;
using UnityEngine;

namespace KerbalCosmos
{
    public static class KCPhotometry
    {
        static float[] lut;            // rgb per entry, max-normalised, ln T from ln 500 to ln 100000
        const int N = 1024; const double LN0 = 6.2146080984, LN1 = 11.512925465;
        public static float Saturation = 1f;

        static double G(double x, double mu, double s1, double s2) { double t = (x - mu) / (x < mu ? s1 : s2); return Math.Exp(-0.5 * t * t); }
        /// <summary>CIE 1931 2-degree colour matching functions (Wyman, Sloan, Shirley 2013), wavelength in nm.</summary>
        public static void Cmf(double nm, out double x, out double y, out double z)
        {
            x = 1.056 * G(nm, 599.8, 37.9, 31.0) + 0.362 * G(nm, 442.0, 16.0, 26.7) - 0.065 * G(nm, 501.1, 20.4, 26.2);
            y = 0.821 * G(nm, 568.8, 46.9, 40.5) + 0.286 * G(nm, 530.9, 16.3, 31.1);
            z = 1.217 * G(nm, 437.0, 11.8, 36.0) + 0.681 * G(nm, 459.0, 26.0, 13.8);
        }
        /// <summary>Linear sRGB of a black body at T kelvin, brightest channel = 1.</summary>
        public static void BlackBody(double T, out double r, out double g, out double b)
        {
            double X = 0, Y = 0, Z = 0;
            for (double nm = 380; nm <= 780; nm += 5)
            {
                double lam = nm * 1e-9;
                double B = 1.0 / (Math.Pow(lam, 5) * (Math.Exp(0.014387769 / (lam * T)) - 1.0));     // relative spectral radiance
                double x, y, z; Cmf(nm, out x, out y, out z);
                X += B * x; Y += B * y; Z += B * z;
            }
            r = Math.Max(0, 3.2406 * X - 1.5372 * Y - 0.4986 * Z);
            g = Math.Max(0, -0.9689 * X + 1.8758 * Y + 0.0415 * Z);
            b = Math.Max(0, 0.0557 * X - 0.2040 * Y + 1.0570 * Z);
            double m = Math.Max(r, Math.Max(g, b)); if (m > 0) { r /= m; g /= m; b /= m; }
        }
        static void Build()
        {
            lut = new float[N * 3];
            for (int i = 0; i < N; i++)
            {
                double T = Math.Exp(LN0 + (LN1 - LN0) * i / (N - 1)), r, g, b;
                BlackBody(T, out r, out g, out b);
                double l = 0.2126 * r + 0.7152 * g + 0.0722 * b;
                r = l + (r - l) * Saturation; g = l + (g - l) * Saturation; b = l + (b - l) * Saturation;
                double m = Math.Max(r, Math.Max(g, b)); if (m > 0) { r /= m; g /= m; b /= m; }
                lut[3 * i] = (float)Math.Max(0, r); lut[3 * i + 1] = (float)Math.Max(0, g); lut[3 * i + 2] = (float)Math.Max(0, b);
            }
        }
        public static void Rebuild() { lut = null; }
        /// <summary>Star colour from effective temperature (0 or less: the Sun's 5772 K); alpha = luma.</summary>
        public static Color32 StarColor(float teff)
        {
            if (lut == null) Build();
            double T = teff > 0 ? teff : 5772;
            double u = (Math.Log(T) - LN0) / (LN1 - LN0) * (N - 1);
            int i = (int)Math.Max(0, Math.Min(N - 1, Math.Round(u)));
            float r = lut[3 * i], g = lut[3 * i + 1], b = lut[3 * i + 2];
            return new Color32(Q(r), Q(g), Q(b), Q(0.2126f * r + 0.7152f * g + 0.0722f * b));
        }
        static byte Q(float v) { return v >= 1 ? (byte)255 : v <= 0 ? (byte)0 : (byte)(v * 255f + 0.5f); }
    }
}
