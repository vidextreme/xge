// A lit surface: albedo texture times vertex color, tinted through an optional mask.

#include "surface.common.hlsli"

//@group Surface
//@texture Albedo color
//@param Roughness float 0.5 range=0,1
//@group Tint
//@param Tint_color color 1,1,1,1
//@texture Tint_mask luminance
//@param Mask_strength float 1 range=0,4 notchtags="amount=#c8a040"

XGSurface EvaluateSurface(XGSurfaceInput input)
{
    float4 albedo = Texture0.Sample(Sampler0, input.UV) * input.Color;
    float mask = Texture1.Sample(Sampler0, input.UV).r * Params[2].x;
    float3 tint = lerp(float3(1.0f, 1.0f, 1.0f), Params[1].rgb, saturate(mask));
    XGSurface surface = XGDefaultSurface(input);
    surface.Albedo = albedo.rgb * tint;
    surface.Opacity = albedo.a;
    surface.Diffuse = lerp(1.0f, 0.85f, Params[0].x);
    surface.Roughness = Params[0].x;
    return surface;
}
