// The pass of the ColorAdjust render feature (Scripts/Rendering/ColorAdjust.cs): input 0 with exposure (XGParams[0].x, in EV),
// contrast around mid grey in sRGB space (.y, -1..1), saturation (.z, -1..1) and a linear colour filter (XGParams[1].rgb).

//@pass fullscreen

#include "pass.common.hlsli"

float4 PSMain(XGFullscreenOutput input) : SV_Target
{
    float4 color = XGLoadInput(0, int2(input.pos.xy));
    float3 rgb = max(color.rgb * exp2(XGParams[0].x) * XGParams[1].rgb, 0.0f);
    float3 encoded = XGToSrgb(saturate(rgb));
    encoded = (encoded - 0.5f) * (1.0f + XGParams[0].y) + 0.5f;
    rgb = XGToLinear(saturate(encoded));
    float luminance = dot(rgb, float3(0.2126f, 0.7152f, 0.0722f));
    rgb = lerp(luminance.xxx, rgb, 1.0f + XGParams[0].z);
    return float4(saturate(rgb), color.a);
}
