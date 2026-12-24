// Each particle is 4 vertices: half4 (x, y, z in model radii, half size), unorm4 (r, g, b, brightness),
// unorm4 (atlas tile / 256, corner (two bits / 4), rotation / 2 pi, 1 = glowing or 0 = dust). Sorted far to near and
// blended premultiplied: glowing particles add light, dust particles take away the light of what lies behind them
// (their colour is how strongly each channel is absorbed).
// #define NEBULA: nebula settings; #define OCCLUDE: a pass that only darkens what lies behind the glow (galaxies block the
// view behind them more strongly than pure emission would, a user preference).
cbuffer GalaxyModelUniforms : register(b0)
{
    row_major float4x4 ModelView;   // model (radius 1) -> view
    row_major float4x4 Proj;
    float4 Bright;                  // x emission scale, y dust opacity scale, z sprite size scale (LOD x radius), w 1 / closest drawn distance
    float4 Tint;                    // rgb redshift tint
    float4 Unused;
};
static const float OCCLUDE_K = 2.0;    // keep equal to kc_galaxy_bulge.hlsl
static const float GLOW_GAIN = 1.75;   // glowing clouds of galaxies a little brighter (user preference)
static const float DUST_POWER = 1.5;   // dust lanes a little darker (user preference)
Texture2D Tex : register(t0);
SamplerState Samp : register(s0);
struct VSIn { float4 pos : TEXCOORD0; float4 col : TEXCOORD1; float4 data : TEXCOORD2; };
struct PSIn { float4 pos : SV_Position; float2 uv : TEXCOORD0; float4 col : TEXCOORD1; };

// 0 up to a, 1 from b on, straight in between
float Ramp(float x, float a, float b) { return saturate((x - a) / max(b - a, 1e-30)); }

PSIn VS(VSIn i)
{
    // the file's numbers: which corner (0..3), which of the 4 x 4 pictures, how far it is turned
    uint corner = (uint)(4.0 * i.data.y + 0.001), pic = (uint)(256.0 * i.data.x + 0.5);
    float2 uv = float2(corner & 1u, corner >> 1);
    float s, c; sincos(6.2831853 * i.data.z, s, c);
    // the particle's two edges: across the line of sight, held by the galaxy's own axis so that rolling the camera does not turn them.
    // Where a particle lies along that axis the galaxy's x axis takes over, smoothly
    float3 at = mul(ModelView, float4(i.pos.xyz, 1.0)).xyz, see = normalize(at);
    float3 pole = normalize(mul((float3x3)ModelView, float3(0.0, 0.0, 1.0))), side = normalize(mul((float3x3)ModelView, float3(1.0, 0.0, 0.0)));
    float3 hold = normalize(lerp(pole, side, smoothstep(0.85, 0.98, abs(dot(see, pole)))));
    float3 e1 = normalize(cross(see, hold)), e2 = cross(e1, see);
    float half_ = Bright.z * i.pos.w;
    at += half_ * ((2.0 * uv.x - 1.0) * (c * e1 - s * e2) + (2.0 * uv.y - 1.0) * (s * e1 + c * e2));
    // gone before the camera is inside it
    float d = length(at), near = 1.0 / Bright.w;
    float seen = i.col.a * Ramp(d, 0.5 * half_, 1.5 * half_) * Ramp(d, near, 2.0 * near);

    PSIn o;
    o.pos = mul(Proj, float4(at, 1.0));
    o.uv = 0.25 * (uv + float2(pic & 3u, pic >> 2));
    float3 light = seen * Bright.x * i.col.rgb;
    if (i.data.w >= 0.5)
    {
#ifndef NEBULA
        light *= GLOW_GAIN * Tint.rgb;
#endif
        o.col = float4(light, 0.0);                        // glows
    }
    else o.col = float4(-light, seen * Bright.y);          // dust: takes light away
    return o;
}

float4 PS(PSIn i) : SV_Target
{
    float4 c = i.col * Tex.Sample(Samp, i.uv).r;
#ifdef OCCLUDE
    float l = max(0.0, dot(c.rgb, float3(0.2126, 0.7152, 0.0722)));
    return float4(0.0, 0.0, 0.0, 1.0 - exp(-OCCLUDE_K * l));
#else
#ifndef NEBULA
    if (c.a > 0.0) c.a = 1.0 - pow(saturate(1.0 - c.a), DUST_POWER);
#endif
    return c;
#endif
}
