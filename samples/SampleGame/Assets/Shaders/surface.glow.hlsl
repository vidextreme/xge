// A glowing surface for bulbs and flames: one color without lighting, brighter than white when Brightness is over 1,
// which the bloom picks up. The tags leave out ShadowCaster, so a light can shine from inside its own bulb.

#include "surface.common.hlsli"

//@tags Forward DepthOnly
//@group Surface
//@param Color color 1,1,1,1
//@param Brightness float 2 range=0,8

XGSurface EvaluateSurface(XGSurfaceInput input)
{
    XGSurface surface = XGDefaultSurface(input);
    surface.Albedo = Params[0].rgb * Params[1].x;
    surface.Opacity = 1.0f;
    surface.Unlit = true;
    return surface;
}
