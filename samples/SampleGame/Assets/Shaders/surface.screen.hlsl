// A lit-up screen: shows its Picture texture unlit, with scan lines and a soft darkening towards the edges.
// Materials/Screen.xcm feeds it RenderTextures/Screen.xrt, which a UI Document (WorldUI scene) draws into.

#include "surface.common.hlsli"

//@group Screen
//@texture Picture color
//@param Tint color 1,1,1,1
//@param Lines float 0.18 range=0,1 notchtags="scan=#8090a0"
//@param Line_count float 256 range=1,2048 notchtags="n=#8090a0"
//@param Brightness float 1.4 range=0,8 notchtags="glow=#c8a040"

XGSurface EvaluateSurface(XGSurfaceInput input)
{
    float4 picture = Texture0.Sample(Sampler0, input.UV) * Params[0];
    float lines = 1.0f - Params[1].x * (0.5f + 0.5f * cos(input.UV.y * Params[2].x * 6.2831853f));
    float2 edge = abs(input.UV - 0.5f) * 2.0f;
    float shade = 1.0f - 0.35f * pow(saturate(max(edge.x, edge.y)), 6.0f);
    XGSurface surface = XGDefaultSurface(input);
    surface.Albedo = picture.rgb * lines * shade * Params[3].x;
    surface.Opacity = 1.0f;
    surface.Unlit = true;
    return surface;
}
