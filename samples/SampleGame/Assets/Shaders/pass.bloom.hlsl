// The prefilter of the Bloom render feature (Scripts/Rendering/Bloom.cs): input 0 (the HDR view colour) at half size, keeping
// what is brighter than the threshold (XGParams[0].x) with a soft knee (.y, 0..1 of the threshold), each texel's
// brightness limited to .z so single bright pixels don't sparkle, tinted by XGParams[1].rgb. With .w set the brightness is the one after
// Eye Adaptation, whose exposure is input 1.

//@pass fullscreen

#include "pass.common.hlsli"

float4 PSMain(XGFullscreenOutput input) : SV_Target
{
    float3 color = XGSampleInput(0, input.uv).rgb;
    float exposure = XGParams[0].w != 0.0f ? max(XGLoadInput(1, int2(0, 0)).r, 1e-4f) : 1.0f;
    color *= exposure;
    float brightness = max(color.r, max(color.g, color.b));
    float limit = XGParams[0].z;
    if (brightness > limit)
    {
        color *= limit / brightness;
        brightness = limit;
    }
    float threshold = XGParams[0].x;
    float knee = threshold * XGParams[0].y + 1e-4f;
    float soft = clamp(brightness - threshold + knee, 0.0f, 2.0f * knee);
    soft = soft * soft / (4.0f * knee);
    float contribution = max(soft, brightness - threshold) / max(brightness, 1e-4f);
    return float4(color * contribution / exposure * XGParams[1].rgb, 1.0f);
}
