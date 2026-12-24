// Kerbal Cosmos: distant galaxies as soft points of light (catalog and procedural). A galaxy is an extended source: its
// light is spread over its own apparent size (at least the eye's ~1 px blur), so the peak is flux / (2 pi sigma^2).
// Far away its light is redshifted (z ~ d / Hubble distance): dimmed by (1 + z)^-2 here and shifted toward red. As its
// apparent radius grows past a few pixels the point hands over to the galaxy's model (KCGalaxies).
// Vertex: float3 position (pc, from Sol) rounded to float, float3 its remainder, float2 (luminosity Lsun, radius pc), RGBA8.
cbuffer GalaxyPointUniforms : register(b0)
{
    row_major float4x4 Proj;    // projection
    row_major float4x4 MV;      // rotation only (view axes)
    float4 Param;               // x flux scale, y flux at the visibility limit, z core sigma^2 (px^2), w fade-in range (ratio)
    float4 Param2;              // x model hand-over radius (px), y radians per pixel, z exposure, w peak compression knee
    float4 Param3;              // light curve: x (level / dark adaptation)^2, z 1 / (glow radius)^2 (px), w level; y Hubble distance (pc)
    float4 MVz;                 // xyz view z axis, w sky fade
    float4 CamHi;               // camera position (pc from Sol) rounded to float
    float4 CamLo;               // its remainder; w universe clock (billion years) for galaxies whose own way is worked out here, 0: the table has it
};
// how far a galaxy has gone on its own way since year 0 (KCFlow.Alone has the same)
uint Mix(uint h) { h ^= h >> 16; h *= 0x7feb352du; h ^= h >> 15; h *= 0x846ca68bu; h ^= h >> 16; return h; }
float U(uint h) { return (h >> 8) * (1.0 / 16777216.0); }
float3 Sway(float3 p, float t)
{
    uint h = Mix(Mix(Mix(asuint(p.x) ^ 0x9E3779B9u) + asuint(p.y)) + asuint(p.z));
    float P = 12.0 + 18.0 * U(Mix(h + 1u)), A = (2e-4 + 2e-4 * U(Mix(h + 2u))) * P * 1e9 / 6.2831853, c = 2.0 * U(Mix(h + 3u)) - 1.0, s = sqrt(max(0.0, 1.0 - c * c)), a = 6.2831853 * U(Mix(h + 4u)), f = 6.2831853 * U(Mix(h + 6u));
    float3 e = float3(s * cos(a), s * sin(a), c), g = normalize(cross(e, abs(c) < 0.9 ? float3(0, 0, 1) : float3(1, 0, 0)));
    float x = 6.2831853 * frac(t / P), si = sin(x), q = sin(0.5 * x), co = -2.0 * q * q;
    return e * (A * (cos(f) * co - sin(f) * si)) + g * (A * (0.15 + 0.5 * U(Mix(h + 5u))) * (sin(f) * co + cos(f) * si));
}
struct VSIn { float3 pos : TEXCOORD0; float3 posLo : TEXCOORD1; float2 lumRad : TEXCOORD2; float4 color : TEXCOORD3; };
struct GSIn { float4 viewPos : TEXCOORD0; float3 right : TEXCOORD1; float3 up : TEXCOORD2; float3 size : TEXCOORD3; float3 color : TEXCOORD4; };
struct PSIn { float4 pos : SV_Position; float3 color : TEXCOORD0; float3 uvs : TEXCOORD1; };

// two directions across the line of sight v, for a square that faces the camera (any pair will do: the points are round)
void Across(float3 v, out float3 a, out float3 b)
{
    float3 u = normalize(v), w = abs(u.x) < 0.6 ? float3(1, 0, 0) : float3(0, 1, 0);
    a = normalize(w - u * dot(w, u)); b = cross(a, u);
}

GSIn VS(VSIn i)
{
    GSIn o;
    precise float3 rel = (i.pos - CamHi.xyz) + (i.posLo - CamLo.xyz);
    if (CamLo.w != 0.0) rel += Sway(i.pos, CamLo.w);
    float4 vp = float4(mul((float3x3)MV, rel), 1.0);
    o.viewPos = vp;
    Across(vp.xyz, o.right, o.up);
    float d2 = dot(vp.xyz, vp.xyz), d = sqrt(d2);
    float pxPerUnit = 1.0 / (d * Param2.y);
    float radPx = i.lumRad.y * pxPerUnit;
    float z = d / Param3.y;
    // tiny galaxies are lifted by the dark adapted view; one about to be resolved is not (KCGalaxyPoints.Match)
    float q = radPx * radPx * Param3.z;
    float lift = Param3.w * sqrt(1.0 + 1.0 / (q * q + Param3.x));
    float flux = Param.x * lift * i.lumRad.x / d2 / ((1.0 + z) * (1.0 + z));
    float sig2 = max(Param.z, 0.16 * radPx * radPx);                    // light spread over the galaxy's own size
    float pk = flux * Param.z / sig2;                                    // same total light as a point
    pk = pk > Param2.w ? Param2.w * sqrt(pk / Param2.w) : pk;
    float vis = saturate(log2(max(pk, 1e-30) / Param.y) / log2(Param.w));
    vis *= 1.0 - smoothstep(Param2.x * 0.72, Param2.x, radPx);            // the model takes over
    float3 red = saturate(float3(1.0, 1.0 - 0.8 * z, 1.0 - 1.6 * z));
    o.color = i.color.rgb * red * pk * vis * MVz.w * Param2.z;
    float rpx = sqrt(2.0 * sig2 * log(max(pk / (Param.y * 0.004), 1.0)));
    o.size = float3(rpx, rpx * d * Param2.y, sig2);
    return o;
}

[maxvertexcount(4)]
void GS(point GSIn g[1], inout TriangleStream<PSIn> s)
{
    if (g[0].size.x <= 0.0 || max(g[0].color.r, max(g[0].color.g, g[0].color.b)) <= 0.0) return;
    float3 R = g[0].right, U = g[0].up, c = g[0].viewPos.xyz;
    float w = g[0].size.y, px = g[0].size.x;
    PSIn v; v.color = g[0].color;
    for (int k = 0; k < 4; k++)
    {
        float2 q = float2(k & 1, k >> 1) * 2.0 - 1.0;
        v.uvs = float3(q * px, g[0].size.z); v.pos = mul(Proj, float4(c + w * (q.x * R + q.y * U), 1.0)); s.Append(v);
    }
    s.RestartStrip();
}

float4 PS(PSIn i) : SV_Target
{
    float r2 = dot(i.uvs.xy, i.uvs.xy);
    float3 c = exp(-0.5 * r2 / i.uvs.z) * i.color;
    if (max(c.r, max(c.g, c.b)) <= 0.0) discard;
    c = min(c, 30000.0);
    return float4(c, dot(saturate(c), float3(0.2126, 0.7152, 0.0722)));
}
