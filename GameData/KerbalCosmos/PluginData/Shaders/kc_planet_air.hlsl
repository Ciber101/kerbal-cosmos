// Kerbal Cosmos: the air of a planet that our own sky draws (the free camera's far discs): a shell round the disc, light of its star
// scattered along the line of sight by gas and by droplets or dust, dimmed and reddened on its way in and out. The same numbers
// Scatterer gets for the same planet up close (KCSkies.LookOf). Lengths in planet radii.
cbuffer AirUniforms : register(b0)
{
    row_major float4x4 Mvp;    // unit sphere -> clip
    float4 EyePos;             // minus the camera position
    float4 Light;              // xyz direction to the star, w brightness of a white wall facing it
    float4 Gas;                // rgb scattering per radius at altitude 0, w scale height
    float4 Dust;               // the same for droplets or dust
    float4 Absorb;             // rgb absorption per radius in the middle of its layer, w how much the dust throws forward
    float4 Shape;              // x middle of that layer (height), y half its thickness, z top of the air (radius), w fade
    float4 Star;               // rgb colour of the star, w exposure
};
cbuffer SysCB : register(b1)
{
    float4 Sys0;               // flipY, sRGB target, width, height
    float4 Sys1;
};
struct VSIn { float3 pos : TEXCOORD0; };
struct PSIn { float4 pos : SV_Position; float3 vpos : TEXCOORD0; };

PSIn VS(VSIn i)
{
    PSIn o;
    float3 p = i.pos * (Shape.z * 1.01);
    o.pos = mul(Mvp, float4(p, 1.0));
    o.pos.z = 0.5 * o.pos.w;
    if (Sys0.x > 0.5) o.pos.y = -o.pos.y;                       // (textures of Unity's own are upside down)
    o.vpos = p;
    return o;
}

// how much air lies on the way out from radius r in a direction with this cosine to the vertical, in scale heights at altitude 0
// (Christian Schueler's approximation of the Chapman function)
float Way(float r, float H, float mu)
{
    float X = 1.0 / H, h = (r - 1.0) / H, c = sqrt(X + h);
    if (mu >= 0.0) return c / (c * mu + 1.0) * exp(-h);
    float x0 = sqrt(saturate(1.0 - mu * mu)) * (X + h);
    return 2.0 * sqrt(x0) * exp(min(X - x0, 40.0)) - c / (1.0 - c * mu) * exp(-h);
}

float4 PS(PSIn i) : SV_Target
{
    float3 eye = -EyePos.xyz, d = normalize(i.vpos - eye);
    if (dot(d, i.vpos) <= 0.0) discard;                                    // the far side of the shell only: once for every line of sight, from inside too
    float b = dot(eye, d), r2 = dot(eye, eye), q = b * b - r2 + Shape.z * Shape.z;
    if (q <= 0.0) discard;
    float t0 = max(0.0, -b - sqrt(q)), t1 = -b + sqrt(q), g2 = b * b - r2 + 1.0;
    bool ground = g2 > 0.0 && -b - sqrt(g2) > 0.0;
    if (ground) t1 = -b - sqrt(g2);
    if (t1 <= t0) discard;
    float3 s = normalize(Light.xyz);
    float c = dot(d, s), g = Absorb.w;
    float pr = 0.0596831 * (1.0 + c * c), pm = 0.1193662 * ((1.0 - g * g) * (1.0 + c * c)) / ((2.0 + g * g) * pow(max(1e-4, 1.0 + g * g - 2.0 * g * c), 1.5));
    float3 sum = 0.0, tr = 1.0;
    float low = clamp(-b, t0, t1);
    // short steps where the way is lowest, in order from the eye
    [loop] for (int k = 0; k < 24; k++)
    {
        float side = k < 12 ? -1.0 : 1.0, len = k < 12 ? low - t0 : t1 - low;
        if (len <= 0.0) continue;
        float a0 = (k < 12 ? 12 - k : k - 12) / 12.0, a1 = (k < 12 ? 11 - k : k - 11) / 12.0;
        a0 *= a0; a1 *= a1;
        float t = low + side * 0.5 * (a0 + a1) * len, w = abs(a1 - a0) * len;
        float3 p = eye + d * t;
        float r = length(p), h = max(0.0, r - 1.0), mu = dot(p, s) / r;
        float3 sr = Gas.rgb * exp(-h / Gas.w), sm = Dust.rgb * exp(-h / Dust.w);
        float layer = Shape.y > 0.0 ? max(0.0, 1.0 - abs(h - Shape.x) / Shape.y) : 0.0;
        float3 ext = sr + sm / 0.9 + Absorb.rgb * layer;
        float3 od = Gas.rgb * Gas.w * Way(max(r, 1.0), Gas.w, mu) + Dust.rgb / 0.9 * Dust.w * Way(max(r, 1.0), Dust.w, mu);
        if (Shape.y > 0.0) od += Absorb.rgb * Shape.y * saturate((Shape.x + Shape.y - h) / (2.0 * Shape.y)) * min(12.0, 1.0 / max(0.05, mu));
        float3 sun = exp(-od);
        // light that has been scattered more than once comes from all sides and reaches deeper
        float3 more = 0.05 * exp(-0.3 * od) * saturate(mu * 4.0 + 0.7) * (1.0 - exp(-4.0 * (Gas.rgb * Gas.w + Dust.rgb * Dust.w)));
        float3 src = sun * (sr * pr + sm * pm) + more * (sr + sm), st = exp(-ext * w);
        sum += tr * src * (1.0 - st) / max(ext, 1e-6);
        tr *= st;
    }
    // to the colours of a screen, the way the planets' real skies are shown
    float3 x = sum * Star.rgb * Star.w, col = (0.86 * (1.0 - exp(-15.0 * x)) + 0.14 * (1.0 - exp(-2.0 * x))) * Light.w;
    col = (asuint(col) & 0x7fffffffu) > 0x7f800000u ? 0.0 : min(col, 30000.0);
    float a = 1.0 - dot(tr, float3(0.3, 0.45, 0.25));
    return float4(col, saturate(a)) * Shape.w;
}
