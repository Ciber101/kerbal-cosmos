// Kerbal Cosmos tone mapping: resolves the HDR layer (stars, galaxies, planets) plus bloom into the camera target.
// AgX display transform (Troy Sobotka), using Benjamin Wrensch's public fitted approximation ("Minimal AgX", MIT),
// then a gentle contrast / saturation / gamma grade.
cbuffer ToneUniforms : register(b0)
{
    float4 Param;          // x brightness scale, y exposure, z bloom amount (0 = no bloom texture)
    float4 Grade;          // x brightness offset, y contrast, z saturation boost, w 1 / gamma
};
cbuffer SysCB : register(b1)
{
    float4 Sys0;           // flipY, sRGB target, width, height
    float4 Sys1;           // viewport x, y, frame, 0
};
Texture2D Base : register(t0);
Texture2D Bloom : register(t1);
SamplerState Lin : register(s0);

float3 AgxContrast(float3 x)
{
    float3 x2 = x * x, x4 = x2 * x2;
    return 15.5 * x4 * x2 - 40.14 * x4 * x + 31.96 * x4 - 6.868 * x2 * x + 0.4298 * x2 + 0.1191 * x - 0.00232;
}
float3 Agx(float3 v)
{
    const float3x3 inset = float3x3(0.842479062253094, 0.0423282422610123, 0.0423756549057051,
                                    0.0784335999999992, 0.878468636469772, 0.0784336,
                                    0.0792237451477643, 0.0791661274605434, 0.879142973793104);
    const float3x3 outset = float3x3(1.19687900512017, -0.0528968517574562, -0.0529716355144438,
                                     -0.0980208811401368, 1.15190312990417, -0.0980434501171241,
                                     -0.0990297440797205, -0.0989611768448433, 1.15107367264116);
    const float lo = -12.47393, hi = 4.026069;
    v = mul(max(v, 0.0), inset);
    v = (clamp(log2(max(v, 1e-10)), lo, hi) - lo) / (hi - lo);
    v = AgxContrast(v);
    v = max(mul(v, outset), 0.0);
    return pow(v, 2.2);
}
// the player's own grade: contrast about middle grey, then more colour where there is little of it, then gamma
float3 Grading(float3 c)
{
    c = Grade.y * c + (0.5 - 0.5 * Grade.y + Grade.x);
    float grey = dot(c, float3(0.2126, 0.7152, 0.0722)), dull = 1.0 - (max(max(c.r, c.g), c.b) - min(min(c.r, c.g), c.b));
    c += (c - grey) * dull * Grade.z;
    return pow(max(c, 1e-6), Grade.w);
}
float3 ToLinear(float3 c)
{
    float3 lo = c / 12.92, hi = pow(max((c + 0.055) / 1.055, 0.0), 2.4);
    return float3(c.r <= 0.04045 ? lo.r : hi.r, c.g <= 0.04045 ? lo.g : hi.g, c.b <= 0.04045 ? lo.b : hi.b);
}
struct VO { float4 pos : SV_Position; };
VO VS(uint id : SV_VertexID)
{
    VO o;
    float2 uv = float2((id << 1) & 2, id & 2);
    o.pos = float4(uv * float2(2.0, -2.0) + float2(-1.0, 1.0), 0.0, 1.0);
    return o;
}
float4 PS(VO i) : SV_Target
{
    int2 p = int2(i.pos.xy - Sys1.xy);
    if (Sys0.x > 0.5) p.y = (int)Sys0.w - 1 - p.y;
    float3 light = Base.Load(int3(p, 0)).rgb;
    light = (asuint(light) & 0x7fffffffu) > 0x7f800000u ? 0.0 : light;
    if (Param.z > 0.0) light += Param.z * Bloom.SampleLevel(Lin, (float2(p) + 0.5) / Sys0.zw, 0).rgb;
    float3 shown = max(Grading(Agx(Param.y * min(max(light, 0.0) * Param.x, 65000.0))), 0.0);
    return float4(Sys0.y > 0.5 ? ToLinear(shown) : shown, 0.0);
}
