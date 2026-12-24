// KerbalCosmos: the shadows that mountains and crater walls throw over the ground, laid over Unity's own shadow picture of the screen.
// t0: distance of what is seen in every pixel (as the camera has it, 1 near, 0 far); t1: four maps of the ground seen from the star.
Texture2D<float> Seen : register(t0); Texture2D<float> Maps : register(t1);
cbuffer C : register(b0)
{
    float4 Lens;                 // near * far, far - near, near, 1 / size of a map
    float4 Fwd, Right, Up;       // the camera's axes in the world (Right and Up times the tangent of half its angle); Fwd.w: how wide the star is (tangent of its radius)
    float4 Sun;                  // towards the star (world); w: strength
    float4 U[4], V[4], D[4];     // from the place seen (world, from the camera) to a map: across, up, distance (1 nearest to the star)
    float4 K[4];                 // metres of one point of the map, metres of its whole depth, corner of the map in the big picture
    float4 Grain;                // size of the ground's triangles in each map, metres
};
cbuffer S : register(b1) { float flipY, srgb, width, height, vpX, vpY, frame, pad; };
float4 VS(uint i : SV_VertexID) : SV_Position { return float4(i == 1 ? 3 : -1, i == 2 ? 3 : -1, 0, 1); }

float3 Place(int2 p)
{
    float z = Seen.Load(int3(clamp(p, 0, int2(width, height) - 1), 0)), far = Lens.x / (Lens.z + z * Lens.y); float2 n = (float2(p) + 0.5) / float2(width, height) * 2 - 1;
    return (Fwd.xyz + Right.xyz * n.x + Up.xyz * n.y) * far;
}
// The ground is made of flat triangles, its light is worked out as if it were smooth. Where the star just grazes it every second triangle stands in its
// neighbour's shadow: stripes and hatching over whole slopes. What stands no farther before a place than a triangle or two throws no shadow on it.
float Hides(int m, float h, float d) { float g = Grain[m]; return smoothstep(2.5 * g, 9.0 * g, (h - d) * K[m].y); }
float4 Hides(int m, float4 h, float d) { float g = Grain[m]; return smoothstep(2.5 * g, 9.0 * g, (h - d) * K[m].y); }
float Lit(int m, float2 at, float d)            // four points round a place, mixed; d: distance of the ground there
{
    float2 q = at - 0.5, f = frac(q); int2 i = int2(floor(q)); int n = int(1 / Lens.w + 0.5); int2 c = int2(K[m].zw);
    float4 h = float4(Maps.Load(int3(c + clamp(i, 0, n - 1), 0)), Maps.Load(int3(c + clamp(i + int2(1, 0), 0, n - 1), 0)), Maps.Load(int3(c + clamp(i + int2(0, 1), 0, n - 1), 0)), Maps.Load(int3(c + clamp(i + int2(1, 1), 0, n - 1), 0)));
    float4 l = 1 - Hides(m, h, d); return lerp(lerp(l.x, l.y, f.x), lerp(l.z, l.w, f.x), f.y);
}
float Shade(int m, float3 p, float3 nrm)
{
    float slope = saturate(dot(nrm, Sun.xyz)), n = 1 / Lens.w; p += nrm * K[m].x * (0.6 + 1.9 * sqrt(1 - slope * slope)) + Sun.xyz * (0.05 + 0.15 * K[m].x);
    float2 at = float2(dot(float4(p, 1), U[m]), dot(float4(p, 1), V[m])) * n; float d = dot(float4(p, 1), D[m]); if (d >= 1) return 1; d = max(d, 1e-7);
    // how far away is what stands before the star?
    int2 c = int2(K[m].zw); float sum = 0, cnt = 0; int x, y;
    [unroll] for (y = -2; y <= 2; y++) [unroll] for (x = -2; x <= 2; x++) { float h = Maps.Load(int3(c + clamp(int2(at) + int2(x, y) * 2, 0, int(n) - 1), 0)); float w = Hides(m, h, d); sum += w * (h - d); cnt += w; }
    if (cnt < 0.004) return 1;
    float w = clamp(sum / cnt * K[m].y * Fwd.w / K[m].x, 0.75, 7.0), s = 0; [unroll] for (y = 0; y < 5; y++) [unroll] for (x = 0; x < 5; x++) s += Lit(m, at + (float2(x, y) - 2) * 0.5 * w, d); return s / 25;
}
float4 PS(float4 pos : SV_Position) : SV_Target
{
    int2 p = int2(pos.xy - float2(vpX, vpY)); float z = Seen.Load(int3(p, 0)); if (z <= 0) discard;
    float3 o = Place(p), l = Place(p - int2(1, 0)), r = Place(p + int2(1, 0)), a = Place(p - int2(0, 1)), b = Place(p + int2(0, 1));
    float3 dx = dot(o - l, o - l) < dot(r - o, r - o) ? o - l : r - o, dy = dot(o - a, o - a) < dot(b - o, b - o) ? o - a : b - o, n = cross(dx, dy); float q = length(n); n = q > 0 ? n / q : Sun.xyz; if (dot(n, o) > 0) n = -n;
    float s = 1, left = 1;                      // from the finest map that has the place, over into the next one at its rim
    [loop] for (int m = 0; m < 4; m++)
    {
        if (K[m].x <= 0) continue; float2 e = abs(float2(dot(float4(o, 1), U[m]), dot(float4(o, 1), V[m])) * 2 - 1); float rim = max(e.x, e.y); if (rim >= 0.98) continue;
        float w = left * saturate((0.98 - rim) / 0.12); if (w > 0) { s -= w * (1 - Shade(m, o, n)); left -= w; } if (left < 0.004) break;
    }
    s = lerp(1, s, Sun.w); return float4(s, s, s, s);
}
