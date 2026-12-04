// The built-in temporal blend pass of render features (a history check): last frame's result (input 1) moved towards this
// frame's colour (input 0) by XGParams[0].x (0..1).

//@pass fullscreen

#include "pass.common.hlsli"

float4 PSMain(XGFullscreenOutput input) : SV_Target
{
    int2 pixel = int2(input.pos.xy);
    float4 current = XGLoadInput(0, pixel);
    float4 previous = XGLoadInput(1, pixel);
    return lerp(previous, current, saturate(XGParams[0].x));
}
