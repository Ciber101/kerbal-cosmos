// ---------------------------------------------------------------- a planet's map, drawn piece by piece into two pictures: the
// colour (a: 1 on open water) and the height. The same places as KCScaledMaps works out on the processor (Lat, Lon).
struct VO { float4 pos : SV_Position; };
struct PO { float4 col : SV_Target0; float hgt : SV_Target1; };
VO VS(uint id : SV_VertexID) { VO o; float2 uv = float2((id << 1) & 2, id & 2); o.pos = float4(uv * float2(2.0, -2.0) + float2(-1.0, 1.0), 0.0, 1.0); return o; }
PO PS(VO i)
{
    float lat = ((floor(i.pos.y) + Lay.w + 0.5) / Size.y - 0.5) * 3.14159265359 * Lay.z, lon = ((floor(i.pos.x) + 0.5) / Size.x - Lay.y) * 6.28318530718 * Lay.x;
    float cl = cos(lat), x = cl * cos(lon), y = sin(lat), z = cl * sin(lon); PO o;
#ifdef GIANT
    GiantKC(x, y, z, 6.28318530718 / Size.x);
    o.col = float4(sR, sG, sB, 0.0); o.hgt = 0.0;
#else
    lodDrop = Size.w;
    float h = HeightKC(x, y, z);
    SurfaceKC(x, y, z, h, Size.z);
    o.col = float4(sR, sG, sB, sW > 0.5 ? 1.0 : 0.0); o.hgt = h;
#endif
    o.col = (asuint(o.col) & 0x7fffffffu) > 0x7f800000u ? 0.0 : o.col; o.hgt = (asuint(o.hgt) & 0x7fffffffu) > 0x7f800000u ? 0.5 : o.hgt;
    return o;
}
