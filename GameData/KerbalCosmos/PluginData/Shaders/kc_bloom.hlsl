// Kerbal Cosmos bloom: bright light spilling into its surroundings. One source, compiled per pass:
//   FIRST  half-resolution copy of the HDR layer, firefly-safe (each tap weighted by 1 / (1 + luma), Karis 2014),
//          clamped to a read limit and a bloom luma limit
//   DOWN   2x2 box down-sample (a mip chain)
//   HOR / VER  separable Gaussian, 9 texels in 5 bilinear taps (Rakos 2010); what lies below the threshold does not glow
//   SUM    the blurred levels added, the wide ones weaker
cbuffer BloomPass : register(b0)
{
    float4 P0;   // FIRST/DOWN: (1/srcW, 1/srcH, read limit, bloom luma limit)   HOR/VER: (stepX, stepY, threshold, 0)
    float4 P1;
};
cbuffer SysCB : register(b1) { float4 Sys0; float4 Sys1; };
Texture2D T0 : register(t0);
Texture2D T1 : register(t1);
Texture2D T2 : register(t2);
Texture2D T3 : register(t3);
Texture2D T4 : register(t4);
Texture2D T5 : register(t5);
SamplerState Lin : register(s0);   // linear clamp

struct VO { float4 pos : SV_Position; float2 uv : TEXCOORD0; };
VO VS(uint id : SV_VertexID)
{
    VO o;
    float2 p = float2((id << 1) & 2, id & 2);
    o.uv = p;
    o.pos = float4(p * float2(2.0, -2.0) + float2(-1.0, 1.0), 0.0, 1.0);
    return o;
}
static const float3 Luma = float3(0.2126, 0.7152, 0.0722);

#if defined(FIRST) || defined(DOWN)
float4 PS(VO i) : SV_Target
{
#ifdef FIRST
    float3 acc = 0.0; float wsum = 0.0;
    [unroll] for (int k = 0; k < 4; k++)
    {
        float2 o = float2((k & 1) ? 0.5 : -0.5, (k & 2) ? 0.5 : -0.5) * P0.xy;
        float3 c = T0.SampleLevel(Lin, i.uv + o, 0).rgb;
        c = (asuint(c) & 0x7fffffffu) > 0x7f800000u ? 0.0 : clamp(c, 0.0, P0.z);         // one NaN pixel would blur into a black hole
        float w = 1.0 / (1.0 + dot(c, Luma));
        acc += c * w; wsum += w;
    }
    float3 mean = acc / max(wsum, 1e-6);
    return float4(mean * min(1.0, P0.w / max(dot(mean, Luma), 1e-6)), 1.0);       // no brighter than the limit, colour kept
#else
    return float4(max(T0.SampleLevel(Lin, i.uv, 0).rgb, 0.0), 1.0);
#endif
}
#endif

#if defined(HOR) || defined(VER)
// binomial 9-tap weights, two neighbours in one bilinear tap: (distance in texels, weight). Their sum is 1
static const float2 TAPS[3] = { float2(0.0, 0.2270270270), float2(1.3846153846, 0.3162162162), float2(3.2307692308, 0.0702702703) };
float4 PS(VO i) : SV_Target
{
    float3 sum = 0.0;
    [unroll] for (int k = -2; k <= 2; k++)
    {
        float2 tap = TAPS[abs(k)];
        float3 c = T0.SampleLevel(Lin, i.uv + sign(k) * tap.x * P0.xy, 0).rgb;
        sum += tap.y * max(0.0, c - P0.z);                 // P0.z: the threshold (0 in the second pass)
    }
    return float4(sum, 1.0);
}
#endif

#ifdef SUM
#define LEVEL(t, w) (w) * t.SampleLevel(Lin, i.uv, 0).rgb
float4 PS(VO i) : SV_Target
{
    float3 glow = LEVEL(T0, 0.906) + LEVEL(T1, 0.830) + LEVEL(T2, 0.755) + LEVEL(T3, 0.634) + LEVEL(T4, 0.498) + LEVEL(T5, 0.377);
    return float4(glow, 1.0);
}
#endif
