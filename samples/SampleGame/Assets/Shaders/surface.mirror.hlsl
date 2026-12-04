// An unlit mirror surface: shows its Reflection texture flipped left to right, the way a mirror does, with a glass
// tint and a soft darkening towards the edges. Materials/Mirror.xcm feeds it RenderTextures/Mirror.xrt, which the
// Mirror Camera (Showcase scene, Render Textures group) draws into.

#include "surface.common.hlsli"

//@group Mirror
//@texture Reflection color
//@param Tint color 0.92,0.96,1,1
//@param Edge_shade float 0.35 range=0,1 notchtags="shade=#8090a0"

XGSurface EvaluateSurface(XGSurfaceInput input)
{
    float2 uv = float2(1.0f - input.UV.x, input.UV.y);
    float4 reflection = Texture0.Sample(Sampler0, uv) * Params[0];
    float2 edge = abs(input.UV - 0.5f) * 2.0f;
    float shade = 1.0f - Params[1].x * pow(saturate(max(edge.x, edge.y)), 4.0f);
    XGSurface surface = XGDefaultSurface(input);
    surface.Albedo = reflection.rgb * shade;
    surface.Opacity = 1.0f;
    surface.Unlit = true;
    return surface;
}
