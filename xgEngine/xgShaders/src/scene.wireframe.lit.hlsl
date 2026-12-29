// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// The lit wireframe debug view mode (RenderViewDebugMode::LitWireframe): every scene and material draw with the lit vertex
// layout and draw constants (scene.lit.hlsl), its triangles' edges over the finished view.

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
    return float4(0.0f, 0.0f, 0.0f, 0.3f);
}
