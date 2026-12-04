// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// The output transform (View.OutputTransform): the view's HDR colour (input 0), times the exposure (XGParams[0].x, and
// the red channel of input 1 when XGParams[0].z is set: the xg.View.Exposure entry), through the tonemap curve
// (XGParams[0].y, a TonemapCurve), into the view's sRGB target, which encodes it.
#include "../include/pass.common.hlsli"

XGFullscreenOutput VSMain(uint id : SV_VertexID)
{
    return XGFullscreenVS(id);
}

float3 TonemapNeutral(float3 color)
{
    const float startCompression = 0.8f - 0.04f;
    const float desaturation = 0.15f;
    float x = min(color.r, min(color.g, color.b));
    float offset = x < 0.08f ? x - 6.25f * x * x : 0.04f;
    color -= offset;
    float peak = max(color.r, max(color.g, color.b));
    if (peak < startCompression)
        return color;
    const float d = 1.0f - startCompression;
    float newPeak = 1.0f - d * d / (peak + d - startCompression);
    color *= newPeak / peak;
    float g = 1.0f - 1.0f / (desaturation * (peak - newPeak) + 1.0f);
    return lerp(color, newPeak.xxx, g);
}

float3 TonemapACES(float3 color)
{
    color *= 0.6f;
    return saturate((color * (2.51f * color + 0.03f)) / (color * (2.43f * color + 0.59f) + 0.14f));
}

float4 PSMain(XGFullscreenOutput input) : SV_Target
{
    int2 pixel = int2(input.pos.xy);
    float4 hdr = XGLoadInput(0, pixel);
    float exposure = XGParams[0].x;
    if (XGParams[0].z != 0.0f)
        exposure *= max(XGLoadInput(1, int2(0, 0)).r, 0.0f);
    float3 color = max(hdr.rgb * exposure, 0.0f);
    uint curve = (uint)XGParams[0].y;
    if (curve == 0)
        color = TonemapNeutral(color);
    else if (curve == 1)
        color = TonemapACES(color);
    else if (curve == 2)
        color = color / (1.0f + color);
    return float4(saturate(color), saturate(hdr.a));
}
