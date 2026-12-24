// Kerbal Cosmos: star clusters and nebulae that have no model of their own, as glowing gas in an ellipsoid (drawn from its far side, each
// pixel adds up the light along its line of sight). GLOBULAR: the light of the stars too faint to be seen one by one. SHELL: planetary
// nebulae, the shed skin of a dying star, blue green inside where the gas is hottest and red outside. REMNANT: the torn threads of an
// exploded star. CLOUD: hydrogen glowing red round young stars.
cbuffer GlowUniforms : register(b0)
{
    row_major float4x4 Mvp;    // unit sphere -> clip
    float4 EyePos;             // minus the camera position in unit-sphere coordinates, w: the object's own number
    float4 Color;              // rgb: light, w: size on the screen (px): no detail finer than a pixel
};
struct VSIn { float3 pos : TEXCOORD0; };
struct PSIn { float4 pos : SV_Position; float3 vpos : TEXCOORD0; };
PSIn VS(VSIn i) { PSIn o; o.pos = mul(Mvp, float4(i.pos, 1.0)); o.vpos = i.pos; return o; }

float Hash(float3 p) { p = frac(p * float3(0.1031, 0.1030, 0.0973)); p += dot(p, p.yxz + 33.33); return frac((p.x + p.y) * p.z); }
float Noise(float3 p)
{
    float3 i = floor(p), f = frac(p); f = f * f * (3.0 - 2.0 * f);
    return lerp(lerp(lerp(Hash(i), Hash(i + float3(1, 0, 0)), f.x), lerp(Hash(i + float3(0, 1, 0)), Hash(i + float3(1, 1, 0)), f.x), f.y),
                lerp(lerp(Hash(i + float3(0, 0, 1)), Hash(i + float3(1, 0, 1)), f.x), lerp(Hash(i + float3(0, 1, 1)), Hash(i + float3(1, 1, 1)), f.x), f.y), f.z);
}
float Fbm(float3 p) { float n = 0.52 * Noise(p) + 0.30 * Noise(p * 2.03 + 7.1); return Color.w < 30.0 ? n + 0.09 : n + 0.18 * Noise(p * 4.3 + 3.7); }
float3 Gas(float3 p)
{
    float r = length(p); float3 q = p + EyePos.w * float3(17.3, 9.1, 23.7);
#if defined(SHELL)
    float n = Fbm(q * 3.0), wall = r + 0.22 * (n - 0.5);
    float inner = smoothstep(0.30, 0.62, wall) * (1.0 - smoothstep(0.62, 0.80, wall)), outer = smoothstep(0.55, 0.78, wall) * (1.0 - smoothstep(0.80, 0.97, wall));
    float3 c = float3(0.10, 0.80, 0.75) * (inner + 0.10 * (1.0 - smoothstep(0.3, 0.7, r))) + float3(1.0, 0.25, 0.14) * outer * 1.1;
    return c * (0.45 + 1.1 * n);
#elif defined(REMNANT)
    float a = 1.0 - abs(2.0 * Fbm(q * 3.5) - 1.0), b = 1.0 - abs(2.0 * Fbm(q * 3.1 + 5.0) - 1.0), thread = pow(saturate(a * b), 14.0) * 9.0;
    float body = 1.0 - smoothstep(0.55, 1.0, r + 0.35 * (Fbm(q * 2.0) - 0.5));
    return body * (float3(1.0, 0.42, 0.20) * thread + float3(0.35, 0.50, 0.75) * 0.35 * (1.0 - r));
#else
    float n = Fbm(q * 2.2), body = 1.0 - smoothstep(0.25, 1.0, r + 0.9 * (0.5 - n)); float d = body * smoothstep(0.32, 0.75, n) * 1.6;
    return d * lerp(float3(1.0, 0.18, 0.20), float3(0.55, 0.45, 0.75), saturate(1.0 - 1.8 * r) * 0.7);
#endif
}
// column of a Plummer sphere (scale a) between s0 and s1 on a ray that passes the centre at b^2
float PI5(float s, float c2) { float q = c2 + s * s; return s * (2.0 * s * s + 3.0 * c2) / (3.0 * c2 * c2 * q * sqrt(q)); }
float Column(float a, float b2, float s0, float s1) { float c2 = a * a + b2; return 0.23873241 * a * a * (PI5(s1, c2) - PI5(s0, c2)); }

float4 PS(PSIn i) : SV_Target
{
    float3 V = normalize(i.vpos), cam = -EyePos.xyz, D = V - cam; D /= max(length(D), 1e-9);
    float tc = -dot(cam, D), b2 = max(dot(cam, cam) - tc * tc, 0.0); if (b2 >= 1.0) discard;
    float h = sqrt(1.0 - b2), s0 = max(-h, -tc), s1 = h; if (s1 <= s0) discard;
#if defined(GLOBULAR)
    return float4(Color.rgb * (0.6 * Column(0.10, b2, s0, s1) + 0.4 * Column(0.24, b2, s0, s1)) * (1.0 - smoothstep(0.5, 1.0, sqrt(b2))), 0.0);
#else
    const int N = Color.w < 30.0 ? 9 : 18; float3 c = 0.0, p0 = cam + D * tc; float st = (s1 - s0) / N, j = frac(52.9829189 * frac(dot(i.pos.xy, float2(0.06711056, 0.00583715))));
    [loop] for (int k = 0; k < N; k++) c += Gas(p0 + D * (s0 + (k + j) * st));
    return float4(Color.rgb * c * st * saturate(4.0 * (1.0 - sqrt(b2))), 0.0);
#endif
}
