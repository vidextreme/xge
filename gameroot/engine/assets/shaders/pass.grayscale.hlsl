// The built-in grayscale pass of render features: input 0 mixed towards its luminance by XGParams[0].x (0..1).

//@pass fullscreen

#include "pass.common.hlsli"

float4 PSMain(XGFullscreenOutput input) : SV_Target
{
    float4 color = XGLoadInput(0, int2(input.pos.xy));
    float luminance = dot(color.rgb, float3(0.2126f, 0.7152f, 0.0722f));
    return float4(lerp(color.rgb, luminance.xxx, saturate(XGParams[0].x)), color.a);
}
