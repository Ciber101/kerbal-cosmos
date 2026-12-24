// Kerbal Cosmos: procedural lens flare for a bright sun on screen. Light scattered inside a camera lens: a glare with
// diffraction spikes around the sun, a faint anamorphic streak, and ghosts (reflections between lens elements) strung along
// the line from the sun through the screen centre, shaped by the hexagonal aperture, some as rings with colour fringes.
// One quad per element from SV_VertexID; elements come from the constant buffer (KCLensFlare.cs).
cbuffer FlareUniforms : register(b0)
{
    float4 Sun;               // xy sun position (NDC), z aspect (width / height), w overall brightness
    float4 Tint;              // rgb the star's colour
    float4 Elem[24 * 2];      // per element: (position along the axis: 1 = sun, -1 = mirrored; size (screen heights); shape; intensity), (rgb, rotation)
};
struct PSIn { float4 pos : SV_Position; float2 uv : TEXCOORD0; float4 col : TEXCOORD1; float shape : TEXCOORD2; };

PSIn VS(uint vid : SV_VertexID)
{
    PSIn o;
    uint e = vid / 6, k = vid % 6;
    uint c = k == 0 ? 0 : k == 1 ? 1 : k == 2 ? 2 : k == 3 ? 2 : k == 4 ? 1 : 3;
    float2 q = float2((c & 1) ? 1.0 : -1.0, (c & 2) ? 1.0 : -1.0);
    float4 a = Elem[e * 2], b = Elem[e * 2 + 1];
    float2 centre = Sun.xy * a.x;                                // along the sun - centre axis
    float2 half = float2(a.y * 2.0 / Sun.z, a.y * 2.0);         // size in NDC (height = 2)
    if (a.z > 2.5) half.y *= 0.04;                               // the streak is thin
    o.pos = float4(centre + q * half, 0.5, 1.0);
    o.uv = q;
    float edge = saturate(1.6 - 0.6 * length(Sun.xy));          // ghosts weaken as the sun nears the frame edge
    o.col = float4(b.rgb * Tint.rgb * a.w * Sun.w * (a.z < 0.5 ? 1.0 : edge), b.w);
    o.shape = a.z;
    return o;
}

float Hex(float2 p) { p = abs(p); return max(p.x * 0.8660254 + p.y * 0.5, p.y); }

float4 PS(PSIn i) : SV_Target
{
    float2 p = i.uv;
    float r = length(p);
    float v = 0.0;
    float3 fringe = 1.0;
    if (i.shape < 0.5)
    {   // glare: core, halo and six diffraction spikes
        float th = atan2(p.y, p.x) + i.col.a;
        float spikes = pow(abs(cos(th * 3.0)), 60.0) * exp(-r * 2.5);
        v = exp(-r * r * 60.0) * 4.0 + exp(-r * 6.0) * 0.35 + spikes * 0.8;
        v *= saturate(1.0 - r);
    }
    else if (i.shape < 1.5)
    {   // aperture-shaped ghost, a little brighter at the rim
        float h = Hex(p);
        v = (1.0 - smoothstep(0.85, 1.0, h)) * (0.6 + 0.4 * smoothstep(0.3, 0.95, h));
    }
    else if (i.shape < 2.5)
    {   // ring with a colour fringe (red outside, blue inside)
        fringe = float3(exp(-pow((r - 0.9) * 14.0, 2.0)), exp(-pow((r - 0.86) * 14.0, 2.0)), exp(-pow((r - 0.82) * 14.0, 2.0)));
        v = 1.0;
    }
    else
    {   // anamorphic streak
        v = exp(-abs(p.x) * 3.0) * exp(-p.y * p.y * 4.0) * saturate(1.0 - abs(p.x));
    }
    float3 c = i.col.rgb * v * fringe;
    if (max(c.r, max(c.g, c.b)) <= 0.0) discard;
    return float4(min(c, 30000.0), 0.0);
}
