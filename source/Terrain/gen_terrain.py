#!/usr/bin/env python3
"""Kerbal Cosmos: build the terrain generator for C# and HLSL from terrain_core.kcs.

usage: gen_terrain.py <out_dir>
writes KCTerrain.Gen.cs (namespace KerbalCosmos, class KCTerrain) and kc_planet_terrain.hlsl (planet maps made on the graphics card)."""
import os, re, sys, zlib

HERE = os.path.dirname(os.path.abspath(__file__))

# parameter layout: float4 groups, shared by KCTerrain.SetParams (float[] p) and the shader's cbuffer (TP[i])
PARAMS = [
    ('offX', 'offY', 'offZ', 'seed'),
    ('seaLevel', 'baseFreq', 'detailOct', 'warp'),
    ('contMagn', 'contSharp', 'shelf', 'terrace'),
    ('mountMagn', 'mountFreq', 'mountFrac', 'mountSharp'),
    ('hillMagn', 'hillFreq', 'hillFrac', 'erosion'),
    ('canyonMagn', 'canyonFreq', 'canyonFrac', 'canyonWidth'),
    ('crackMagn', 'datum', 'crackWidth', 'crackOct'),   # datum: the height that KSP calls altitude 0 (the sea, or the lowest ground of a dry world)
    ('craterMagn', 'craterFreq', 'craterDensity', 'craterOct'),
    ('craterAge', 'craterTrans', 'basinFreq', 'basinDensity'),
    ('basinMagn', 'mareLevel', 'volcMagn', 'volcFreq'),
    ('volcDensity', 'volcRadius', 'duneMagn', 'duneFreq'),
    ('duneFrac', 'duneDir', 'ridgeMagn', 'ridgeWidth'),
    ('iceLat', 'iceHeight', 'snowLevel', 'kind'),
    # colours (SurfaceKC): lowland, upland, dark province, accent, plants; what kind of world; its climate
    ('loR', 'loG', 'loB', 'provAmt'),
    ('hiR', 'hiG', 'hiB', 'provFreq'),
    ('dkR', 'dkG', 'dkB', 'rayAmt'),
    ('acR', 'acG', 'acB', 'accAmt'),
    ('vgR', 'vgG', 'vgB', 'vegAmt'),
    ('look', 'climT', 'climSpan', 'moist'),
    # gen: 1 worlds of saves from before these numbers (their ground stays as it was, bases stand on it), 2 the newer shapes. craterVar: how much older
    # one side of the world is than the other; craterFine: small craters against large ones; the rest is for the ground itself (KCRelief), 0..1
    ('gen', 'craterVar', 'craterFine', 'valley'),
    ('hilly', 'mesa', 'grooved', 'dunes'),
]
# gas and ice giants (giant_core.kcs): seed, how many belts, kind, how stormy; zones, belts, mid tone, storms
GIANT = ['gSeed', 'gBands', 'gKind', 'gStorm', 'gR1', 'gG1', 'gB1', 'gR4', 'gR2', 'gG2', 'gB2', 'gG4', 'gR3', 'gG3', 'gB3', 'gB4']
NAMES = [n for g in PARAMS for n in g]
NP = len(NAMES)


def load():
    return open(os.path.join(HERE, 'terrain_core.kcs'), encoding='utf-8').read()


# the noise as C# likes it best: the same numbers as the .kcs version, without its branches (the ground spends most of its time here)
CS_NOISE = '''static readonly double[] GRAD = { 1, 1, 0,  -1, 1, 0,  1, -1, 0,  -1, -1, 0,  1, 0, 1,  -1, 0, 1,  1, 0, -1,  -1, 0, -1,  0, 1, 1,  0, -1, 1,  0, 1, -1,  0, -1, -1,  1, 1, 0,  0, -1, 1,  -1, 1, 0,  0, -1, -1 };
static unsafe float Noise(float x, float y, float z, uint s)
{
    int ix = (int)x, iy = (int)y, iz = (int)z; if (x < ix) ix--; if (y < iy) iy--; if (z < iz) iz--;
    double dx = (double)x - ix, dy = (double)y - iy, dz = (double)z - iz, ex = dx - 1.0, ey = dy - 1.0, ez = dz - 1.0;
    uint x0 = (uint)ix * 0x8da6b343u, x1 = x0 + 0x8da6b343u, y0 = (uint)iy * 0xd8163841u, y1 = y0 + 0xd8163841u, z0 = ((uint)iz * 0xcb1ab31fu) ^ (s * 0x9e3779b9u), z1 = ((uint)(iz + 1) * 0xcb1ab31fu) ^ (s * 0x9e3779b9u), h;
    double u = dx * dx * dx * (dx * (dx * 6.0 - 15.0) + 10.0), v = dy * dy * dy * (dy * (dy * 6.0 - 15.0) + 10.0), w = dz * dz * dz * (dz * (dz * 6.0 - 15.0) + 10.0), a, b, c, d;
    fixed (double* g = GRAD)
    {
        double* q;
        h = x0 ^ y0 ^ z0; h ^= h >> 16; h *= 0x85ebca6bu; h ^= h >> 13; h *= 0xc2b2ae35u; h ^= h >> 16; q = g + (h & 15u) * 3; a = q[0] * dx + q[1] * dy + q[2] * dz;
        h = x1 ^ y0 ^ z0; h ^= h >> 16; h *= 0x85ebca6bu; h ^= h >> 13; h *= 0xc2b2ae35u; h ^= h >> 16; q = g + (h & 15u) * 3; a += (q[0] * ex + q[1] * dy + q[2] * dz - a) * u;
        h = x0 ^ y1 ^ z0; h ^= h >> 16; h *= 0x85ebca6bu; h ^= h >> 13; h *= 0xc2b2ae35u; h ^= h >> 16; q = g + (h & 15u) * 3; b = q[0] * dx + q[1] * ey + q[2] * dz;
        h = x1 ^ y1 ^ z0; h ^= h >> 16; h *= 0x85ebca6bu; h ^= h >> 13; h *= 0xc2b2ae35u; h ^= h >> 16; q = g + (h & 15u) * 3; b += (q[0] * ex + q[1] * ey + q[2] * dz - b) * u;
        h = x0 ^ y0 ^ z1; h ^= h >> 16; h *= 0x85ebca6bu; h ^= h >> 13; h *= 0xc2b2ae35u; h ^= h >> 16; q = g + (h & 15u) * 3; c = q[0] * dx + q[1] * dy + q[2] * ez;
        h = x1 ^ y0 ^ z1; h ^= h >> 16; h *= 0x85ebca6bu; h ^= h >> 13; h *= 0xc2b2ae35u; h ^= h >> 16; q = g + (h & 15u) * 3; c += (q[0] * ex + q[1] * dy + q[2] * ez - c) * u;
        h = x0 ^ y1 ^ z1; h ^= h >> 16; h *= 0x85ebca6bu; h ^= h >> 13; h *= 0xc2b2ae35u; h ^= h >> 16; q = g + (h & 15u) * 3; d = q[0] * dx + q[1] * ey + q[2] * ez;
        h = x1 ^ y1 ^ z1; h ^= h >> 16; h *= 0x85ebca6bu; h ^= h >> 13; h *= 0xc2b2ae35u; h ^= h >> 16; q = g + (h & 15u) * 3; d += (q[0] * ex + q[1] * ey + q[2] * ez - d) * u;
    }
    a += (b - a) * v; c += (d - c) * v; return (float)(a + (c - a) * w);
}'''


STATE = '''        sealed partial class State
        {
            internal float lodDrop;
%s
            internal void Set(float[] p)
            {
%s
            }

        // HLSL intrinsics
        [Fast(256)] static float floor(float x) { return (float)Math.Floor(x); }
        [Fast(256)] static float frac(float x) { return x - floor(x); }
        [Fast(256)] static float abs(float x) { return x < 0f ? -x : x; }
        [Fast(256)] static float sign(float x) { return x > 0f ? 1f : (x < 0f ? -1f : 0f); }
        [Fast(256)] static float min(float a, float b) { return a < b ? a : b; }
        [Fast(256)] static float max(float a, float b) { return a > b ? a : b; }
        [Fast(256)] static float clamp(float x, float a, float b) { return x < a ? a : (x > b ? b : x); }
        [Fast(256)] static float saturate(float x) { return x < 0f ? 0f : (x > 1f ? 1f : x); }
        [Fast(256)] static float lerp(float a, float b, float t) { return a + (b - a) * t; }
        [Fast(256)] static float smoothstep(float a, float b, float x) { float t = saturate((x - a) / (b - a)); return t * t * (3f - 2f * t); }
        [Fast(256)] static float sqrt(float x) { return (float)Math.Sqrt(x); }
        static float sin(float x) { return (float)Math.Sin(x); }
        static float cos(float x) { return (float)Math.Cos(x); }
        static float asin(float x) { return (float)Math.Asin(x); }
        static float exp(float x) { return (float)Math.Exp(x); }
        static float pow(float x, float y) { return (float)Math.Pow(x, y); }
        [Fast(256)] static float log2(float x) { return (float)(Math.Log(x) * 1.4426950408889634); }

%s
        }
'''


# the C# side works in double precision: quicker than single (no conversions back and forth) and smooth ground on the largest worlds
def double(s):
    return re.sub(r'(?<![\w.])(\d[\d.]*(?:[eE][-+]?\d+)?)f\b', r'\1', re.sub(r'\bfloat\b(?!\[)', 'double', s))


def to_cs(src, giant):
    src += '\n' + giant
    s = re.sub(r'^FP float Noise\(.*?^}', lambda m: CS_NOISE, src, flags=re.M | re.S)
    s = re.sub(r'^ST float (\w+);', r'internal float \1;', s, flags=re.M)
    s = re.sub(r'^FP ', '[Fast(256)] static ', s, flags=re.M)              # (256: put into the caller, no call)
    s = re.sub(r'^FN ', 'internal ', s, flags=re.M)
    s = '\n'.join('            ' + l if l.strip() else '' for l in s.split('\n'))
    fields = '\n'.join('            internal float %s;' % n for n in NAMES + GIANT)
    props = '\n'.join('        public static float %s { get { return (float)S.%s; } set { S.%s = value; } }' % (n, n, n) for n in NAMES + ['lodDrop'])
    sets = '\n'.join('                %s = p[%d];' % (n, i) for i, n in enumerate(NAMES))
    idx = '\n'.join('        public const int I_%s = %d;' % (n, i) for i, n in enumerate(NAMES))
    gset = ' '.join('s.%s = g[%d];' % (n, i) for i, n in enumerate(GIANT))
    state = double(STATE % (fields, sets, s))
    return ('''// GENERATED by gen_terrain.py from terrain_core.kcs. Do not edit: edit the .kcs and run the generator.
using System;
using Fast = System.Runtime.CompilerServices.MethodImplAttribute;
namespace KerbalCosmos
{
    public static partial class KCTerrain
    {
        public const int NumParams = %d;
        // everything the functions read and leave behind, one for each thread (the ground and the map builder work on different bodies at once)
        [ThreadStatic] static State own;
        static State S { get { return own ?? (own = new State()); } }
        /// <summary>What the numbers mean (saved games keep a planet's numbers: only good for the same list).</summary>
        public const string Sig = "%s";
%s
        // the numbers of this thread's body (lodDrop: octaves left out, the level of detail)
%s
        /// <summary>This thread works on the body with these numbers from now on.</summary>
        public static void SetParams(float[] p) { S.Set(p); }
        /// <summary>Height in relief units at a unit-sphere point (y = rotation axis).</summary>
        public static float Height(float x, float y, float z) { return (float)S.HeightKC(x, y, z); }
        /// <summary>This thread works on this gas or ice giant from now on (giant_core.kcs: 16 numbers), and the colour of its clouds at a point; fine: distance between points.</summary>
        public static void SetGiant(float[] g) { State s = S; GIANTSET }
        public static void Giant(double x, double y, double z, double fine, out float r, out float g, out float b) { State s = S; s.GiantKC(x, y, z, fine); r = (float)s.sR; g = (float)s.sG; b = (float)s.sB; }
        /// <summary>How broken the ground is where Height has just been asked for (0.1 plains .. 1 high mountains).</summary>
        public static float Rough { get { return (float)S.gRough; } }
        /// <summary>How much of it is a flooded, dark plain (0..1), at the same point.</summary>
        public static float Mare { get { return (float)S.gMare; } }
        /// <summary>Colour (rgb) and material (a: 0 dust .. 1 rock) of a point whose Height was just computed on this thread; water: 1 on open sea.
        /// oct: octaves the colour may use (OctFor).</summary>
        public static void Surface(float x, float y, float z, float h, float oct, out float r, out float g, out float b, out float a, out float water) { State s = S; s.SurfaceKC(x, y, z, h, oct); r = (float)s.sR; g = (float)s.sG; b = (float)s.sB; a = (float)s.sA; water = (float)s.sW; }
        /// <summary>Octaves for colours sampled every 'spacing' of the unit sphere (nothing finer than two and a half samples).</summary>
        public static float OctFor(double spacing) { return (float)Math.Max(1.0, Math.Log(1.0 / (2.5 * Math.Max(1e-9, spacing)) / Math.Max(1e-3, S.baseFreq), 2)); }
        /// <summary>Octaves to leave out at a PQS subdivision level (each level halves the vertex spacing).</summary>
        public static float DropFor(int level, int maxLevel) { return Math.Max(0f, (float)(maxLevel - level)); }

%s    }
}
''' % (NP, '%08x' % (zlib.crc32(' '.join(NAMES).encode()) & 0xffffffff), idx, props, state)).replace('GIANTSET', gset)


def core(src):
    s = re.sub(r'^ST float (\w+);', r'static float \1;', src, flags=re.M)
    s = re.sub(r'^F[NP] ', '', s, flags=re.M)
    s = re.sub(r'(\n\s*)for \(int i = 0; i < (24|26);', r'\1[loop] for (int i = 0; i < \2;', s)
    s = re.sub(r'(\n\s*)for \(int k = 0; k < 7;', r'\1[loop] for (int k = 0; k < 7;', s)
    return re.sub(r'(\n\s*)for \(int c = 0; c < 15;', r'\1[loop] for (int c = 0; c < 15;', s)


def to_hlsl(src, giant):
    rd = lambda f: open(os.path.join(HERE, f), encoding='utf-8').read()
    defs = '\n'.join('#define %s TP[%d].%s' % (n, i // 4, 'xyzw'[i % 4]) for i, n in enumerate(NAMES))
    gdefs = '\n'.join('#define %s GP[%d].%s' % (n, i // 4, 'xyzw'[i % 4]) for i, n in enumerate(GIANT))
    k = src.index('// octaves this feature may use')                                     # state, hashing and noise: all that giants need
    return '// GENERATED by gen_terrain.py from terrain_core.kcs, giant_core.kcs, bake_head.hlsl and bake_tail.hlsl.\n' + rd('bake_head.hlsl').replace('@NGROUPS@', str(len(PARAMS))) + \
        '\nstatic float lodDrop = 0.0f;\n' + core(src[:k]) + '\n#ifdef GIANT\n' + gdefs + '\n' + core(giant) + '\n#else\n' + defs + '\n' + core(src[k:]) + '\n#endif\n' + rd('bake_tail.hlsl')


if __name__ == '__main__':
    out = sys.argv[1] if len(sys.argv) > 1 else '.'
    os.makedirs(out, exist_ok=True)
    src = load()
    giant = open(os.path.join(HERE, 'giant_core.kcs'), encoding='utf-8').read()
    open(os.path.join(out, 'KCTerrain.Gen.cs'), 'w', encoding='utf-8').write(to_cs(src, giant))
    open(os.path.join(out, 'kc_planet_terrain.hlsl'), 'w', encoding='utf-8').write(to_hlsl(src, giant))
    print('terrain: %d parameters' % NP)
