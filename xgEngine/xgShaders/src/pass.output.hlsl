// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// The output transform (View.OutputTransform): the view's HDR colour (input 0), times the exposure (XGParams[0].x, and
// the red channel of input 1 when XGParams[0].z is set: the xg.View.Exposure entry), graded when XGParams[5].w is set
// (XGParams[1..5]: GradingConstants of features/ColorGrading.h), through the tonemap curve
// (XGParams[0].y, a TonemapCurve), into the view's sRGB target, which encodes it. XGParams[0].w picks a debug view
// output instead: 1 the colour as is (albedo), 2 the colour shown as stored (normals, roughness), 3 the overdraw count
// in red as a heat ramp, 4 the exposed luminance as false colour bands.
#include "../include/pass.common.hlsli"
#include "../include/grading.common.hlsli"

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

float3 OverdrawColor(float count)
{
    if (count < 0.5f)
        return float3(0.0f, 0.0f, 0.0f);
    const float3 ramp[6] = {
        float3(0.02f, 0.06f, 0.6f), float3(0.0f, 0.45f, 0.45f), float3(0.05f, 0.6f, 0.05f),
        float3(0.8f, 0.75f, 0.0f), float3(0.9f, 0.3f, 0.0f), float3(0.9f, 0.0f, 0.0f) };
    return ramp[min((uint)(count + 0.5f), 6u) - 1];
}

float3 FalseColor(float3 color)
{
    float luminance = dot(color, float3(0.2126f, 0.7152f, 0.0722f));
    float ev = log2(max(luminance, 1e-6f) / 0.18f);
    if (ev < -5.0f)
        return float3(0.12f, 0.0f, 0.25f);
    if (ev < -3.0f)
        return float3(0.0f, 0.05f, 0.6f);
    if (ev < -1.0f)
        return float3(0.0f, 0.35f, 0.4f);
    if (ev < 1.0f)
        return float3(0.18f, 0.18f, 0.18f) * exp2(ev) + float3(0.0f, 0.25f, 0.0f);
    if (ev < 3.0f)
        return float3(0.75f, 0.7f, 0.0f);
    if (ev < 5.0f)
        return float3(0.9f, 0.35f, 0.0f);
    return float3(0.9f, 0.0f, 0.0f);
}

float4 PSMain(XGFullscreenOutput input) : SV_Target
{
    int2 pixel = int2(input.pos.xy);
    float4 hdr = XGLoadInput(0, pixel);
    uint mode = (uint)XGParams[0].w;
    if (mode == 1)
        return float4(saturate(hdr.rgb), 1.0f);
    if (mode == 2)
        return float4(XGToLinear(saturate(hdr.rgb)), 1.0f);
    if (mode == 3)
        return float4(OverdrawColor(hdr.r), 1.0f);
    float exposure = XGParams[0].x;
    if (XGParams[0].z != 0.0f)
        exposure *= max(XGLoadInput(1, int2(0, 0)).r, 0.0f);
    float3 color = max(hdr.rgb * exposure, 0.0f);
    if (mode == 4)
        return float4(FalseColor(color), saturate(hdr.a));
    if (XGParams[5].w != 0.0f)
    {
        float4 rows[3] = { XGParams[1], XGParams[2], XGParams[3] };
        color = XGGrade(color, rows, XGParams[4].xyz, XGParams[5].xyz, XGParams[4].w);
    }
    uint curve = (uint)XGParams[0].y;
    if (curve == 0)
        color = TonemapNeutral(color);
    else if (curve == 1)
        color = TonemapACES(color);
    else if (curve == 2)
        color = color / (1.0f + color);
    return float4(saturate(color), saturate(hdr.a));
}
