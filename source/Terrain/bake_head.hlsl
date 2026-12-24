// Kerbal Cosmos: the maps of our planets made on the graphics card (KCBake.cs), from the same function as the ground.
cbuffer BakeUniforms : register(b0)
{
    float4 Size;               // width, height, octaves the colour may use, octaves the height leaves out
    float4 Lay;                // the map on the globe: su, ou, sv (KCScaledMaps.FitUV); w the first row
    float4 GP[4];              // giants (KCTerrain.SetGiant)
    float4 TP[@NGROUPS@];             // terrain parameters (KCTerrain.SetParams order)
};
