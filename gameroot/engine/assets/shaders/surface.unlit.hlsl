// The built-in unlit surface: albedo texture times colour and vertex colour, without lighting.

#include "surface.common.hlsli"

//@group Surface
//@param Color color 1,1,1,1
//@texture Albedo color

XGSurface EvaluateSurface(XGSurfaceInput input)
{
    float4 albedo = Texture0.Sample(Sampler0, input.UV) * input.Color * Params[0];
    XGSurface surface = XGDefaultSurface(input);
    surface.Albedo = albedo.rgb;
    surface.Opacity = albedo.a;
    surface.Unlit = true;
    return surface;
}
