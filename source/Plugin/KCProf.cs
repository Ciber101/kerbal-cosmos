// KerbalCosmos - tiny per-frame profiler for KCTest (main-thread cost of each KerbalCosmos subsystem, ms).
using System.Diagnostics;

namespace KerbalCosmos
{
    public static class KCProf
    {
        public const int REC = 0, GAL = 1, GPT = 2, RESCAN = 3, UPLOAD = 4, PICK = 5, DEEP = 6, SECAM = 7, N = 8;
        public static readonly string[] Names = { "rec", "gal", "gpt", "rescan", "upload", "pick", "deep", "secam" };
        public static readonly double[] Ms = new double[N];
        static readonly double tick = 1000.0 / Stopwatch.Frequency;
        public static long T() { return Stopwatch.GetTimestamp(); }
        public static void Add(int k, long t0) { Ms[k] += (Stopwatch.GetTimestamp() - t0) * tick; }
        public static void Reset() { for (int i = 0; i < N; i++) Ms[i] = 0; }
    }
}
