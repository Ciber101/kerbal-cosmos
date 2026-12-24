// KerbalCosmos: where a picture has a broken number (not a number, or endless) 0 is written, all else stays as it is.
Texture2D<float4> T : register(t0);
float4 VS(uint i : SV_VertexID) : SV_Position { return float4(i == 1 ? 3 : -1, i == 2 ? 3 : -1, 0, 1); }
float4 PS(float4 p : SV_Position) : SV_Target
{
#ifdef ENDLESS
    uint4 b = asuint(T.Load(int3(p.xy, 0))) & 0x7f800000u; if (all(b != 0x7f800000u)) discard; return 0;
#else
    uint4 b = asuint(T.Load(int3(p.xy, 0))) & 0x7fffffffu; if (all(b <= 0x7f800000u)) discard; return 0;       // (a distance may well be endless)
#endif
}
