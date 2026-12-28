// Rays around the middle of a flat surface, for the sky behind the main menu. Color is between the rays, Ray_color in them;
// they fade out towards Radius (in UV, 0.5 reaches the edge). Unlit and without a shadow. The actor turns, not the shader.

#include "surface.common.hlsli"

//@tags Forward DepthOnly
//@group Surface
//@param Color color 0.15,0.45,0.87,1
//@param Ray_color color 0.32,0.58,0.92,1
//@param Rays float 20 range=2,60
//@param Radius float 0.5 range=0.05,1

XGSurface EvaluateSurface(XGSurfaceInput input)
{
    XGSurface surface = XGDefaultSurface(input);
    float2 away = input.UV - 0.5f;
    float turn = atan2(away.y, away.x) / 6.2831853f * Params[2].x;
    float wave = abs(frac(turn) - 0.5f) - 0.25f;
    float ray = saturate(wave / max(fwidth(wave), 0.0001f) + 0.5f);
    float fade = 1.0f - smoothstep(0.2f, 1.0f, length(away) / max(Params[3].x, 0.001f));
    surface.Albedo = lerp(Params[0].rgb, Params[1].rgb, ray * fade);
    surface.Opacity = 1.0f;
    surface.Unlit = true;
    return surface;
}
