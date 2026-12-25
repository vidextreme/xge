// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// The shadow caster of draws whose shader has no shadow stage of its own: the lit vertex layout and draw constants
// (scene.lit.hlsl), depth only. The pipeline has no pixel stage; PSMain is only there for the shader build.

#include "../include/draw.common.hlsli"

struct VSInput
{
    [[vk::location(0)]] float3 pos : POSITION;
    uint instance : SV_InstanceID;
};

XGShadowPosition VSMain(VSInput input)
{
    return XGShadowClipPosition(XGTransformPoint(XGLoadTransform(input.instance), input.pos));
}

void PSMain(XGShadowPosition input)
{
}
