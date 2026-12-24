// Kerbal Cosmos: stars as points of light (HDR). Each star is a point-spread function: a Gaussian core about a pixel wide
// (the eye's / a camera's diffraction and blur) plus a Moffat halo (scattered light) that grows with brightness, as in
// astronomical imaging. Brightness is the star's flux, L / d^2, times the exposure; colour is its black-body colour.
// Faint stars lose saturation (night vision sees faint stars white).
// Vertex: float3 position (pc) rounded to float, float3 its remainder, float2 (luminosity in Lsun, stream number), RGBA8
// colour. Positions are taken relative to the camera (split the same way) before rotating, so far from Sol nothing loses
// precision. The tables hold year 0; the turning of a galaxy is in the camera and MR, and the stars' own motion here:
//   CATALOG: each star has four numbers of its own, the amplitude and phase of its little ellipse (KCTime.Motion.Own);
//   STREAMS: procedural stars move in 64 rigid streams, each seen from its own camera position;
//   NEAR: up to 96 stars from the constant buffer, camera-relative (worked out in double precision on the CPU).
cbuffer StarPointUniforms : register(b0)
{
    row_major float4x4 Proj;    // projection (depth clip off)
    row_major float4x4 MV;      // row 0: camera position (pc from Sol) rounded to float, row 1: its remainder, row 2: how far the camera moved
                                // while the picture was taken (view axes, pc; w 1: a ship in warp, stars leave tracks)
    row_major float4x4 MR;      // rotation only (view axes)
    float4 Param;               // x flux scale (peak HDR value of L = 1 Lsun at 1 pc), y flux at the visibility limit, z core sigma^2 (px^2), w fade-in range (ratio)
    float4 Param2;              // x hide when nearer than sqrt(rad2 * x), y radians per pixel, z flux of full colour, w 1 / closest distance drawn (pc)
    float4 Param3;              // x halo strength, y halo width^2 (px^2), z halo exponent, w peak compression knee
    float4 MVz;                 // xyz: view z axis (billboard up reference), w: sky fade (atmosphere, daylight)
    float4 Info;                // x: id of this draw's first vertex, y: number of excluded ids
    float4 Excl[16];            // up to 64 excluded star ids (drawn elsewhere this frame)
#if defined(NEAR)
    float4 NearPos[96];         // xyz camera-relative pc, w luminosity
    float4 NearCol[96];         // rgb colour, w radius^2
#elif defined(STREAMS)
    float4 EyeHi[64];           // the camera as each stream sees it (pc, from the set's origin) rounded to float
    float4 EyeLo[64];           // its remainder, w: fade (streams that rush past faster than they can be made)
#else
    float4 OwnAmp;              // ellipse size x (cos - 1), x sin; bobbing size x (cos - 1), x sin
    float4 OwnX, OwnY, OwnZ;    // the galaxy's axes at year 0
#endif
};
static const float3 Luma = float3(0.2126, 0.7152, 0.0722);

struct VSIn
{
    float3 pos : TEXCOORD0; float3 posLo : TEXCOORD1; float2 lumRad : TEXCOORD2; float4 color : TEXCOORD3;
#if !defined(NEAR) && !defined(STREAMS)
    float4 own : TEXCOORD4;     // amplitude x cos, x sin of the ellipse's phase; the same for the bobbing
#endif
};
struct GSIn { float4 viewPos : TEXCOORD0; float3 right : TEXCOORD1; float3 up : TEXCOORD2; float3 size : TEXCOORD3; float3 color : TEXCOORD4; };
struct PSIn { float4 pos : SV_Position; float3 color : TEXCOORD0; float4 uvk : TEXCOORD1; float len : TEXCOORD2; };   // uvk: px offset, halo ratio, sprite radius; len: length of the track, px

bool IsExcluded(uint id)
{
    uint n = (uint)Info.y;
    [loop] for (uint k = 0; k < n; k++)
    {
        float4 e = Excl[k >> 2];
        uint q = k & 3;
        float v = q == 0 ? e.x : (q == 1 ? e.y : (q == 2 ? e.z : e.w));
        if ((uint)v == id) return true;
    }
    return false;
}

// two directions across the line of sight v, for a square that faces the camera (any pair will do: the points are round)
void Across(float3 v, out float3 a, out float3 b)
{
    float3 u = normalize(v), w = abs(u.x) < 0.6 ? float3(1, 0, 0) : float3(0, 1, 0);
    a = normalize(w - u * dot(w, u)); b = cross(a, u);
}

GSIn Star(float4 vp, float lum, float rad2, float3 col, float fade)
{
    GSIn o;
    o.viewPos = vp;
    Across(vp.xyz, o.right, o.up);
    float d2 = dot(vp.xyz, vp.xyz), d = sqrt(d2);
    float flux = Param.x * lum / d2;                                         // peak value of the core, HDR
    float vis = saturate(log2(max(flux, 1e-30) / Param.y) / log2(Param.w));  // fades in over a magnitude or so above the limit
    if (d2 < rad2 * Param2.x) vis = 0.0;                                     // a disc by now: the surface pass draws it
    float sat = sqrt(saturate(flux / Param2.z));
    float3 c = lerp(dot(col, Luma).xxx, col, sat);
    // very bright points: the core compresses (the halo carries the rest), so a star never becomes a flat white blob
    float over = min(flux / Param3.w, 1e24), pk = flux / sqrt(1.0 + over * sqrt(over));
    o.color = c * pk * vis * fade;
    // sprite radius (px): where core or halo drop below ~1/256 of the faintest visible star's peak
    float thr = Param.y * 0.004;
    float rc2 = 2.0 * Param.z * log(max(pk / thr, 1.0));
    float hA = pk * Param3.x;                                                // the halo follows the compressed peak
    float rh2 = Param3.y * (pow(max(hA / thr, 1.0), 1.0 / Param3.z) - 1.0);
    float r2 = min(max(rc2, rh2), 6400.0);                                   // at most 80 px
    float rpx = sqrt(max(r2, 0.0));
    o.size = float3(rpx, rpx * d * Param2.y, hA / max(pk, 1e-30));          // px, view units, halo / core ratio
    return o;
}

#ifndef NEAR
GSIn VS(VSIn i, uint vid : SV_VertexID)
{
    float fade = MVz.w;
    if (Info.y > 0.0 && IsExcluded(vid + (uint)Info.x)) fade = 0.0;
#ifdef STREAMS
    uint q = min((uint)(i.lumRad.y + 0.5), 63u);
    precise float3 rel = (i.pos - EyeHi[q].xyz) + (i.posLo - EyeLo[q].xyz);
    fade *= EyeLo[q].w;
#else
    precise float3 rel = (i.pos - MV[0].xyz) + (i.posLo - MV[1].xyz);
    float4 e = i.own;
    rel += OwnX.xyz * (e.x * OwnAmp.x - e.y * OwnAmp.y) - OwnY.xyz * (e.y * OwnAmp.x + e.x * OwnAmp.y) + OwnZ.xyz * (e.z * OwnAmp.z - e.w * OwnAmp.w);
#endif
    return Star(float4(mul((float3x3)MR, rel), 1.0), i.lumRad.x, 0.0, i.color.rgb, fade);
}
#else
GSIn VS(uint vid : SV_VertexID)
{
    float4 p = NearPos[vid], c = NearCol[vid];
    return Star(mul(MR, float4(p.xyz, 1.0)), p.w, c.w, c.rgb, MVz.w);
}
#endif

[maxvertexcount(4)]
void GS(point GSIn g[1], inout TriangleStream<PSIn> s)
{
    if (g[0].size.x <= 0.0 || max(g[0].color.r, max(g[0].color.g, g[0].color.b)) <= 0.0) return;
    float3 R = g[0].right, U = g[0].up, c = g[0].viewPos.xyz;
    float w = g[0].size.y, px = g[0].size.x;
    PSIn v; v.color = g[0].color; v.len = 0;
    float4 T = MV[2];
    if (T.w > 0.0)
    {
        // the track: from where the star was (c + T) to where it is, the part in front of the camera
        float3 a = c, b = c + T.xyz; float n = -0.02 * length(T.xyz);
        if (a.z > n && b.z > n) return;
        if (a.z > n) a = lerp(b, a, (n - b.z) / (a.z - b.z)); else if (b.z > n) b = lerp(a, b, (n - a.z) / (b.z - a.z));
        float4 pa = mul(Proj, float4(a, 1.0)), pb = mul(Proj, float4(b, 1.0));
        float2 hp = 1.0 / (Param2.y * float2(Proj[0][0], Proj[1][1]));                             // half the picture, px
        float2 A = pa.xy / pa.w * hp, D = pb.xy / pb.w * hp - A; float L = length(D);
        if (L > 1.0)
        {
            D /= L; L = min(L, 6000.0); float2 E = float2(-D.y, D.x); v.len = L; v.color *= pow(1.0 + L / (2.5 * sqrt(Param.z)), -0.6);
            v.uvk = float4(-px, -px, g[0].size.z, px);    v.pos = float4((A - D * px - E * px) / hp * pa.w, pa.zw); s.Append(v);
            v.uvk = float4(L + px, -px, g[0].size.z, px); v.pos = float4((A + D * (L + px) - E * px) / hp * pa.w, pa.zw); s.Append(v);
            v.uvk = float4(-px, px, g[0].size.z, px);     v.pos = float4((A - D * px + E * px) / hp * pa.w, pa.zw); s.Append(v);
            v.uvk = float4(L + px, px, g[0].size.z, px);  v.pos = float4((A + D * (L + px) + E * px) / hp * pa.w, pa.zw); s.Append(v);
            s.RestartStrip(); return;
        }
    }
    for (int k = 0; k < 4; k++)
    {
        float2 q = float2(k & 1, k >> 1) * 2.0 - 1.0;
        v.uvk = float4(q * px, g[0].size.z, px); v.pos = mul(Proj, float4(c + w * (q.x * R + q.y * U), 1.0)); s.Append(v);
    }
    s.RestartStrip();
}

float4 PS(PSIn i) : SV_Target
{
    float2 q = i.uvk.xy; q.x -= clamp(q.x, 0.0, i.len);
    float r2 = dot(q, q);
    float core = exp(-0.5 * r2 / Param.z);
    float halo = i.uvk.z * pow(max(1.0 + r2 / Param3.y, 1.0), -Param3.z);
    float edge = saturate(1.5 - 1.5 * r2 / max(i.uvk.w * i.uvk.w, 1e-6));    // no hard sprite edge
    float3 c = (core + halo * edge) * i.color;
    if (max(c.r, max(c.g, c.b)) <= 0.0) discard;
    c = min(c, 30000.0);                                                     // half-float target
    return float4(c, dot(saturate(c), Luma));
}
