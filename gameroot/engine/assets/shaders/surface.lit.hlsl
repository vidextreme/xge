// The built-in lit surface: albedo texture times colour and vertex colour, lit by the scene lights (the editor light
// without any). Smoothness softens the diffuse falloff until the renderer has real specular lighting.

#include "surface.common.hlsli"

//@group Surface
//@param Color color 1,1,1,1
//@texture Albedo color
//@param Smoothness float 0.5 range=0,1

XGSurface EvaluateSurface(XGSurfaceInput input)
{
    float4 albedo = Texture0.Sample(Sampler0, input.UV) * input.Color * Params[0];
    XGSurface surface = XGDefaultSurface(input);
    surface.Albedo = albedo.rgb;
    surface.Opacity = albedo.a;
    surface.Diffuse = lerp(1.0f, 0.9f, Params[1].x);
    surface.Roughness = 1.0f - Params[1].x;
    return surface;
}
