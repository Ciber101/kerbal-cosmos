// Kerbal Cosmos: elliptical galaxies and the bulges of spirals. The ellipsoid is scaled to a unit sphere and drawn from its
// far side; each pixel integrates the star density along its line of sight (only the part in front of the camera when the
// camera is inside). Density: two Plummer spheres (a bright core and a wider envelope), which together follow the steep
// centre and long wings of real ellipticals; the line-of-sight integral of a Plummer sphere has a closed form.
cbuffer BulgeUniforms : register(b0)
{
    row_major float4x4 Mvp;    // unit sphere -> clip
    float4 EyePos;             // minus the camera position in unit-sphere coordinates
    float4 Color;              // rgb: total light / (pixels per unit radius)^2, colour and redshift included
};
static const float OCCLUDE_K = 2.0;   // keep equal to kc_galaxy_model.hlsl: the glow hides what lies behind it
struct VSIn { float3 pos : TEXCOORD0; };
struct PSIn { float4 pos : SV_Position; float3 vpos : TEXCOORD0; };
PSIn VS(VSIn i)
{
    PSIn o;
    o.pos = mul(Mvp, float4(i.pos, 1.0));
    o.vpos = i.pos;
    return o;
}
// integral of (c^2 + s^2)^(-5/2) ds
float PI5(float s, float c2) { float q = c2 + s * s; return s * (2.0 * s * s + 3.0 * c2) / (3.0 * c2 * c2 * q * sqrt(q)); }
// column of a unit-mass Plummer sphere (scale a) between s0 and s1 along a ray passing the centre at b^2
float Column(float a, float b2, float s0, float s1)
{
    float c2 = a * a + b2;
    return 0.23873241 * a * a * (PI5(s1, c2) - PI5(s0, c2));      // 3 a^2 / (4 pi) [F(s1) - F(s0)]
}
float4 PS(PSIn i) : SV_Target
{
    float3 V = normalize(i.vpos);
    float3 cam = -EyePos.xyz;
    float3 D = V - cam; float L = length(D); D /= max(L, 1e-9);
    float tc = -dot(cam, D);                                     // closest approach along the ray
    float b2 = max(dot(cam, cam) - tc * tc, 0.0);
    if (b2 >= 1.0) discard;
    float h = sqrt(1.0 - b2);
    float s0 = max(-h, -tc), s1 = h;                             // from the camera (if inside) to the far side
    if (s1 <= s0) discard;
    // a bright core and a fading halo (both concentrated well inside the ellipsoid), softened to nothing at its edge
    float col = 0.5 * Column(0.06, b2, s0, s1) + 0.5 * Column(0.18, b2, s0, s1);
    col *= 1.0 - smoothstep(0.55, 1.0, sqrt(b2));
    float3 c = Color.rgb * col;
    return float4(c, 1.0 - exp(-OCCLUDE_K * max(0.0, dot(c, float3(0.2126, 0.7152, 0.0722)))));
}
