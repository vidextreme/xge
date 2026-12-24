// The pass of the Vignette render feature (Scripts/Rendering/Vignette.cs): input 0 darkened towards XGParams[1].rgb away from the
// centre (XGParams[0].zw, in uv), by intensity (XGParams[0].x, 0..1) with a falloff exponent from smoothness (.y).

//@pass fullscreen

#include "pass.common.hlsli"

float4 PSMain(XGFullscreenOutput input) : SV_Target
{
    float4 color = XGLoadInput(0, int2(input.pos.xy));
    float2 offset = abs(input.uv - XGParams[0].zw) * XGParams[0].x * 3.0f;
    float factor = pow(saturate(1.0f - dot(offset, offset)), XGParams[0].y * 5.0f);
    return float4(lerp(XGParams[1].rgb, color.rgb, factor), color.a);
}
