// Kerbal Cosmos: planets and rings that our own sky draws (from the free camera, far from the craft's system), so that they look the
// way KSP draws the same planet when you are there: the same maps (KCScaledMaps), the same light, straight onto the screen after the
// stars have been through their tone curve. A globe is worked out per pixel (a ray against a ball), so its edge is smooth at any size.
//   MASK   what lies behind a planet is taken out of the stars' layer first, so that no star glows through or round it
//   RING   the ring round it, with the planet's shadow
cbuffer PlanetUniforms : register(b0)
{
    row_major float4x4 Mvp;    // planet radii -> clip
    float4 EyePos;             // minus the camera position, planet radii; w size of the ball that is drawn (room for the soft edge)
    float4 Light;              // xyz direction to the star, w strength
    float4 C1;                 // plain colour until the map is there; ring: its tint
    float4 Axis;               // spin axis, w how much the planet is flattened along it
    float4 Rim;                // colour of the air at the limb, w strength (0: a shell of air is drawn over it)
    float4 Param;              // x 1 = map there, y 1 = giant, z fade, w how much light gets through behind (night side)
    float4 Star;               // light colour of the star, w the light from all sides that KSP gives its globes
    float4 Map;                // u = x * lon / 2pi + y, v = 0.5 + z * lat / pi (lon = atan2(z, x), lat = asin(y), body frame)
    row_major float4x4 BodyRot; // equatorial unit vector -> the body's own frame
    float4 Ring;               // inner and outer radius (planet radii), opacity, 1 = there is one
    float4 RingN;              // its axis
    float4 Sun;                // the star from the planet's centre, planet radii; w its radius
};
cbuffer SysCB : register(b1)
{
    float4 Sys0;               // flipY, sRGB target, width, height
    float4 Sys1;
};
Texture2D MapCol : register(t0);
Texture2D MapNrm : register(t1);
Texture2D RingTex : register(t2);      // u 0 the inner edge, 1 the outer one; a = how dense
SamplerState Clamp_ : register(s0);
SamplerState Wrap_ : register(s1);

struct VSIn { float3 pos : TEXCOORD0; };
struct PSIn { float4 pos : SV_Position; float3 vpos : TEXCOORD0; };

float3 Flatten(float3 p) { return p - Axis.xyz * (dot(p, Axis.xyz) * Axis.w); }
float3 Round_(float3 p) { return p + Axis.xyz * (dot(p, Axis.xyz) * (Axis.w / (1.0 - Axis.w))); }

PSIn VS(VSIn i)
{
    PSIn o;
#ifdef RING
    // vertex (cos, sin, 0 inner / 1 outer); a circle of flat pieces needs a little room outside
    float3 a = normalize(cross(RingN.xyz, abs(RingN.z) < 0.9 ? float3(0, 0, 1) : float3(1, 0, 0))), b = cross(RingN.xyz, a);
    float3 p = (a * i.pos.x + b * i.pos.y) * lerp(Ring.x * 0.99, Ring.y * 1.01, i.pos.z);
#else
    float3 p = Flatten(i.pos * EyePos.w);
#endif
    o.pos = mul(Mvp, float4(p, 1.0));
    o.pos.z = 0.5 * o.pos.w;
#ifndef MASK
    if (Sys0.x > 0.5) o.pos.y = -o.pos.y;                       // (textures of Unity's own are upside down)
#endif
    o.vpos = p;
    return o;
}
float3 ToLinear(float3 c)
{
    float3 lo = c / 12.92, hi = pow(max((c + 0.055) / 1.055, 0.0), 2.4);
    return float3(c.r <= 0.04045 ? lo.r : hi.r, c.g <= 0.04045 ? lo.g : hi.g, c.b <= 0.04045 ? lo.b : hi.b);
}
float4 Out(float3 c, float a)
{
    c = (asuint(c) & 0x7fffffffu) > 0x7f800000u ? 0.0 : saturate(c);
    if (Sys0.y > 0.5) c = ToLinear(c);
    return float4(c * a, a);
}
// the star's own disc stands before this place (len: how far off it is)
bool Behind(float3 eye, float3 d, float len) { float3 c = Sun.xyz - eye; float a = dot(c, d); return a > 0.0 && a < len && length(cross(c, d)) < Sun.w; }
// how much of the star's light the ring lets through on its way to a point
float Through(float3 p, float3 L)
{
    float du = 0.0, r = 0.0, u = 0.0, s = dot(L, RingN.xyz), h = -dot(p, RingN.xyz);
    s = (s < 0.0 ? -1.0 : 1.0) * max(abs(s), 1e-3); r = length(p + L * (h / s)); u = (r - Ring.x) / max(1e-4, Ring.y - Ring.x); du = clamp(length(float2(ddx(u), ddy(u))), 0.0, 1.0);
    if (Ring.w < 0.5 || h / s <= 0.0 || u <= -du || u >= 1.0 + du) return 1.0;
    float a = saturate(RingTex.SampleLevel(Clamp_, float2(u, 0.5), max(1.5, log2(du * 2048.0 + 1.0))).a * Ring.z), way = 1.0 / max(0.12, abs(s));
    return lerp(1.0, pow(saturate(1.0 - 0.9 * a), way), saturate(u / max(du, 1e-4) + 0.5) * saturate((1.0 - u) / max(du, 1e-4) + 0.5));
}

#ifdef RING
float4 PS(PSIn i) : SV_Target
{
    float3 p = i.vpos, eye = -EyePos.xyz, L = normalize(Light.xyz);
    float r = length(p), u = (r - Ring.x) / (Ring.y - Ring.x), fu = fwidth(u);
    float4 t = RingTex.SampleGrad(Clamp_, float2(u, 0.5), float2(max(fu, ddx(u)), 0), float2(max(fu, ddy(u)) * 0.5, 0));
    float a = saturate(t.a * Ring.z) * saturate(u / max(fu, 1e-5) + 0.5) * saturate((1.0 - u) / max(fu, 1e-5) + 0.5);
    // edge on more of it lies in the way
    float3 v = normalize(p - eye); float nv = abs(dot(v, RingN.xyz)), nl = dot(L, RingN.xyz), side = dot(-v, RingN.xyz) * nl;
    a = 1.0 - pow(saturate(1.0 - a), 1.0 / max(0.15, nv));
    // the planet is in front (soft edge)
    float3 e = Round_(eye), d = Round_(p) - e; float len = length(d); d /= len;
    float b = dot(e, d), q = length(cross(e, d)), fq = max(fwidth(q), 1e-6);
    if (-b > 0.0 && -b - sqrt(max(0.0, 1.0 - q * q)) < len) a *= saturate((q - 1.0) / fq + 0.5);
    if (Behind(eye, v, length(p - eye))) discard;
    // its shadow on the ring, with a narrow half shadow
    float3 rp = Round_(p), rl = normalize(Round_(L)); float along = dot(rp, rl), off = length(rp - rl * along);
    float sun = along < 0.0 ? smoothstep(0.985, 1.015, off) : 1.0;
    // bits of ice: bright from the lit side whatever the slant; from the other side the thin parts shine and the dense ones are dark
    float low = smoothstep(0.0, 0.06, abs(nl)), c = dot(v, L), fwd = 0.35 * pow(saturate(c), 6.0);
    float lit = side >= 0.0 ? 0.88 + 0.5 * fwd : (0.10 + 0.85 * (1.0 - t.a) * (1.0 - t.a)) + fwd;
    float3 col = t.rgb * C1.rgb * (lit * lerp(0.35, 1.0, low) * Light.w * sun + 0.012);
    return Out(col, a * Param.z);
}
#else
float4 PS(PSIn i) : SV_Target
{
    float3 eye = -EyePos.xyz, e = Round_(eye), d = normalize(Round_(i.vpos) - e);
    float b = dot(e, d);
    if (dot(d, Round_(i.vpos)) <= 0.0) discard;                 // the far half of the drawn ball only: once for every line of sight
    float q = length(cross(e, d)), soft = max(fwidth(q), 1e-6), cover = saturate((1.0 - q) / soft + 0.5) * Param.z;
    if (cover <= 0.0 || b > 0.0 || Behind(eye, normalize(i.vpos - eye), length(eye))) discard;
#ifdef MASK
    return float4(0.0, 0.0, 0.0, cover);
#else
    float deep = sqrt(max(0.0, 1.0 - min(q * q, 1.0)));
    float3 n0 = normalize(e + d * (-b - deep));                 // on the round ball
    float3 n = normalize(Round_(n0)), pw = Flatten(n0), view = normalize(eye - pw), L = normalize(Light.xyz);
    float3 pt = normalize(mul((float3x3)BodyRot, n0)), nm = n, c = C1.rgb; float gloss = 0.0;
    if (Param.x > 0.5)
    {
        float lat = asin(clamp(pt.y, -1.0, 1.0)), lon = atan2(pt.z, pt.x);
        float2 uv = float2(Map.x * lon / 6.2831853 + Map.y, 0.5 + Map.z * lat / 3.1415927);
        float2 du = ddx(uv), dv = ddy(uv); du.x -= round(du.x); dv.x -= round(dv.x);   // no jump at the seam
        float m = max(max(abs(du.x), abs(du.y)), max(abs(dv.x), abs(dv.y))); if (m > 0.25) { du *= 0.25 / m; dv *= 0.25 / m; }
        float4 mc = MapCol.SampleGrad(Wrap_, uv, du, dv), mn = MapNrm.SampleGrad(Wrap_, uv, du, dv);
        float2 txy = float2(mn.a, mn.g) * 2.0 - 1.0; float tz = sqrt(saturate(1.0 - dot(txy, txy)));
        float3 east = float3(-sin(lon), 0.0, cos(lon)), north = float3(-sin(lat) * cos(lon), cos(lat), -sin(lat) * sin(lon));
        float3 bump = normalize(txy.x * Map.x * east + txy.y * Map.z * north + tz * pt) - pt;
        nm = normalize(n + mul(bump, (float3x3)BodyRot)); c = mc.rgb; gloss = mc.a;
    }
    float nl = dot(n, L), dl = saturate(dot(nm, L)) * smoothstep(-0.03, 0.06, nl) * Through(pw, L);
    float3 col = c * (Star.rgb * (Light.w * dl) + Star.w);
    if (gloss > 0.4) col += Star.rgb * (0.55 * pow(saturate(dot(nm, normalize(L + view))), 70.0) * dl * gloss);
    // the glowing limb, as the planet's own material has it
    float nv = saturate(dot(n, view)), dusk = saturate(0.4 - 0.45 * nl);
    if (Rim.w > 0.0) col += Rim.rgb * (Rim.w * pow(1.0 - nv, 5.0) * saturate(1.0 - dusk / 0.6));
    return Out(col, cover);
#endif
}
#endif
