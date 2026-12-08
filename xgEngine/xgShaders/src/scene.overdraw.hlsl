// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// The overdraw debug view mode (RenderViewDebugMode::Overdraw): every scene and material draw with the lit vertex
// layout and draw constants (scene.lit.hlsl), no depth test, adding 1 to the red channel of the HDR colour per surface.

#include "../include/draw.common.hlsli"

struct VSInput
{
    [[vk::location(0)]] float3 pos : POSITION;
    uint instance : SV_InstanceID;
};

struct PSInput
{
    float4 pos : SV_POSITION;
};

PSInput VSMain(VSInput input)
{
    PSInput output;
    output.pos = XGClipPosition(XGTransformPoint(XGLoadTransform(input.instance), input.pos));
    return output;
}

float4 PSMain(PSInput input) : SV_Target
{
    return float4(1.0f, 0.0f, 0.0f, 0.0f);
}
