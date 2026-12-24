// Kerbal Cosmos: star surfaces up close (a unit sphere scaled to the star, drawn into the HDR layer).
// Photosphere physics, per pixel:
//   granulation  convection cells (bright hot centres, dark cool lanes) about ten pressure scale heights across, so small on
//                dwarfs and enormous on giants; a faint supergranulation network thirty times larger; cells evolve slowly
//   starspots    cool umbrae inside warmer penumbrae, in latitude belts, only on stars with convective envelopes (< 7000 K)
//   limb darkening  quadratic law I(mu) = 1 - u1 (1 - mu) - u2 (1 - mu)^2, applied as temperature (I ~ T^4)
//   colour       black-body ratio at three wavelengths about the star's own colour
// Parameters per star: KCStarSurface.cs.
cbuffer SurfUniforms : register(b0)
{
    row_major float4x4 Mvp;    // unit sphere -> clip
    float4 EyePos;             // minus the camera position in unit-sphere coordinates, w = time (s)
    float4 Param;              // x = Teff (K), y = unused, z = brightness, w = fade
    float4 Color;              // the star's colour (linear)
    float4 Offset;             // xyz noise offset (this star's own pattern), w seed
    float4 G0;                 // granulation cells per unit radius, granule temperature contrast, network contrast, evolution rate
    float4 G1;                 // spot coverage, spot cells per unit radius, spot belt min |sin lat|, max |sin lat|
    float4 G2;                 // limb darkening u1, u2, umbra temperature ratio, penumbra temperature ratio
    float4 G3;                 // unused
};

struct VSIn { float3 pos : TEXCOORD0; };
struct PSIn { float4 pos : SV_Position; float3 vpos : TEXCOORD0; };

PSIn VS(VSIn i)
{
    PSIn o;
    o.pos = mul(Mvp, float4(i.pos, 1.0));
    o.pos.z = 0.5 * o.pos.w;           // no depth range: the camera's near/far planes never clip a star
    o.vpos = i.pos;
    return o;
}

uint Mix32(uint x) { x ^= x >> 16; x *= 0x85ebca6bu; x ^= x >> 13; x *= 0xc2b2ae35u; x ^= x >> 16; return x; }
uint Hash3(int3 c, uint s) { return Mix32(((uint)c.x * 0x8da6b343u) ^ ((uint)c.y * 0xd8163841u) ^ ((uint)c.z * 0xcb1ab31fu) ^ (s * 0x9e3779b9u)); }
float U01(uint h) { return (float)(h >> 8) * (1.0 / 16777216.0); }
float3 Rand3(int3 c, uint s) { uint h = Hash3(c, s); return float3(U01(h), U01(Mix32(h + 1u)), U01(Mix32(h + 2u))); }

float Grad(uint h, float3 d)
{
    uint b = h & 15u;
    float u = b < 8u ? d.x : d.y;
    float v = b < 4u ? d.y : ((b == 12u || b == 14u) ? d.x : d.z);
    return ((b & 1u) == 0u ? u : -u) + ((b & 2u) == 0u ? v : -v);
}
float Noise(float3 p, uint s)
{
    float3 f = floor(p); int3 i = (int3)f; float3 d = p - f;
    float3 w = d * d * d * (d * (d * 6.0 - 15.0) + 10.0);
    float n000 = Grad(Hash3(i, s), d), n100 = Grad(Hash3(i + int3(1, 0, 0), s), d - float3(1, 0, 0));
    float n010 = Grad(Hash3(i + int3(0, 1, 0), s), d - float3(0, 1, 0)), n110 = Grad(Hash3(i + int3(1, 1, 0), s), d - float3(1, 1, 0));
    float n001 = Grad(Hash3(i + int3(0, 0, 1), s), d - float3(0, 0, 1)), n101 = Grad(Hash3(i + int3(1, 0, 1), s), d - float3(1, 0, 1));
    float n011 = Grad(Hash3(i + int3(0, 1, 1), s), d - float3(0, 1, 1)), n111 = Grad(Hash3(i + int3(1, 1, 1), s), d - float3(1, 1, 1));
    return lerp(lerp(lerp(n000, n100, w.x), lerp(n010, n110, w.x), w.y), lerp(lerp(n001, n101, w.x), lerp(n011, n111, w.x), w.y), w.z);
}
float Fbm(float3 p, int oct, uint s)
{
    float sum = 0.0, a = 0.5;
    [loop] for (int k = 0; k < oct; k++) { sum += a * Noise(p, s + (uint)k * 31u); p *= 2.03; a *= 0.5; }
    return sum;
}
// cellular pattern: distance to the nearest and second nearest feature point (Worley), points jittered over time
float3 Cells(float3 p, uint s, float t)                            // z: a number of the cell's own, 0..1
{
    float3 f = floor(p); int3 c = (int3)f;
    float d1 = 9.0, d2 = 9.0, own = 0.0;
    [unroll] for (int i = -1; i <= 1; i++)
    [unroll] for (int j = -1; j <= 1; j++)
    [unroll] for (int k = -1; k <= 1; k++)
    {
        int3 q = c + int3(i, j, k);
        float3 r = Rand3(q, s);
        float3 fp = (float3)q + 0.15 + 0.7 * (0.5 + 0.5 * sin(6.2831853 * r + t));   // feature points drift: cells evolve
        float3 v = fp - p; float d = dot(v, v);
        if (d < d1) { d2 = d1; d1 = d; own = r.x; } else if (d < d2) d2 = d;
    }
    return float3(sqrt(float2(d1, d2)), own);
}

// relative black-body radiance at three wavelengths (650, 550, 450 nm), T in K
float3 Planck3(float T)
{
    const float3 lam = float3(0.65, 0.55, 0.45);
    return 1.0 / (lam * lam * lam * lam * lam * (exp(14387.77 / (lam * max(T, 500.0))) - 1.0));
}

float4 PS(PSIn i) : SV_Target
{
    float3 n = normalize(i.vpos);
    float3 ray = EyePos.xyz + n;
    float rl = length(ray);
    float mu = -dot(n, ray / rl);                                  // cosine of the view angle on the surface
    if (mu <= 0.0) discard;
    uint s = (uint)Offset.w;
    float time = EyePos.w;
    float3 p = n + Offset.xyz;

    // granulation, faded to its mean where cells shrink below a pixel
    float cpp = G0.x * length(fwidth(n));
    float gfade = saturate(2.0 - 2.0 * cpp);
    float gran = 0.0;
    if (gfade > 0.0)
    {
        float3 q = p * G0.x;
        q += 0.6 * float3(Noise(q * 0.15, s + 3u), Noise(q * 0.15, s + 5u), Noise(q * 0.15, s + 7u));
        // the plasma's turbulence: borders wind and fray, no straight cracks
        float3 w1 = float3(Noise(q * 0.9, s + 23u), Noise(q * 0.9, s + 25u), Noise(q * 0.9, s + 27u));
        float3 w2 = float3(Noise(q * 2.7, s + 29u), Noise(q * 2.7, s + 33u), Noise(q * 2.7, s + 35u));
        float3 c = Cells(q + 0.45 * w1 + 0.16 * w2, s + 11u, time * G0.w);
        float lane = smoothstep(0.0, 0.22 + 0.3 * c.z, c.y - c.x);  // 0 in the dark lanes, 1 in the cell centres
        float inner = 0.35 * (c.z - 0.5) + 0.5 * w2.x + 0.3 * w1.y; // cells differ, and boil inside
        gran = (lane * (1.0 + inner) - 0.62) * gfade;
    }
    // supergranulation network: bright faculae along the borders of large cells
    float3 sq = p * G0.x / 30.0; sq += 0.35 * float3(Noise(sq * 1.7, s + 37u), Noise(sq * 1.7, s + 39u), Noise(sq * 1.7, s + 41u));
    float3 sc = Cells(sq, s + 13u, time * G0.w * 0.05);
    float net = 1.0 - smoothstep(0.0, 0.16, sc.y - sc.x);
    float T = 1.0 + G0.y * gran + G0.z * net;

    // starspots in latitude belts
    if (G1.x > 0.0)
    {
        float lat = abs(n.y);
        float belt = smoothstep(G1.z - 0.05, G1.z + 0.05, lat) * (1.0 - smoothstep(G1.w - 0.05, G1.w + 0.05, lat));
        float sn = Fbm(p * G1.y, 4, s + 17u) * 0.5 + 0.5;
        float th = 1.0 - G1.x;
        float pen = smoothstep(th, th + 0.04, sn) * belt;
        float umb = smoothstep(th + 0.05, th + 0.08, sn) * belt;
        T *= lerp(1.0, G2.w, pen);
        T *= lerp(1.0, G2.z / G2.w, umb);
        T *= 1.0 + 0.04 * (1.0 - pen) * smoothstep(th - 0.08, th, sn) * belt;   // bright plage around spot groups
    }

    // limb darkening as a temperature factor (I ~ T^4)
    float m1 = 1.0 - mu;
    float I = max(0.05, 1.0 - G2.x * m1 - G2.y * m1 * m1);
    float Teff = Param.x;
    float Tl = Teff * T * sqrt(sqrt(I));
    float3 col = Color.rgb * (Planck3(Tl) / Planck3(Teff)) * Param.z * Param.w;
    col = (asuint(col) & 0x7fffffffu) > 0x7f800000u ? 0.0 : min(col, 30000.0);
    return float4(col, Param.w);                                   // premultiplied: the disc hides what lies behind it
}
