// Kerbal Cosmos: draws the galaxy sky cube (rendered from the galaxy model while the camera is inside it)
// into the HDR layer. The cube faces were rendered along the equatorial axes with D3D cube addressing. Premultiplied: its
// dust (the cube's alpha) and its glow hide what lies behind the galaxy, as when the model is drawn straight to the screen.
cbuffer SkyUniforms : register(b0)
{
    row_major float4x4 InvRot;   // view -> equatorial rotation (transpose of the eq -> view rotation)
    float4 Proj;                 // 1/P00, 1/P11, brightness, 0
};
cbuffer SysCB : register(b1) { float4 Sys0; float4 Sys1; };
TextureCube Cube : register(t0);
SamplerState Samp : register(s0);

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
    float2 ndc = float2(i.pos.x / Sys0.z * 2.0 - 1.0, 1.0 - i.pos.y / Sys0.w * 2.0);   // HDR layer: upright, full size
    float3 v = float3(ndc.x * Proj.x, ndc.y * Proj.y, -1.0);
    float3 d = mul(InvRot, float4(v, 0.0)).xyz;
    float4 c = Cube.SampleLevel(Samp, d, 0);
    float through = (1.0 - saturate(c.a)) * exp(-2.0 * max(0.0, dot(c.rgb, float3(0.2126, 0.7152, 0.0722))));       // 2.0: OCCLUDE_K
    return float4(c.rgb * Proj.z, (1.0 - through) * Proj.z);
}
