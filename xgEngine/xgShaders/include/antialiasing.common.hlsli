// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// What the anti-aliasing passes share (View.AntiAliasing). They read the view's finished picture, stored with sRGB values: raw to
// find edges, since that is how strong the eye sees them, and as linear colour to blend. XGParams[0]: 1 / size, size.
#ifndef XG_ANTIALIASING_COMMON_HLSLI
#define XG_ANTIALIASING_COMMON_HLSLI

#include "pass.common.hlsli"

float4 XGEncodedPixel(uint slot, int2 pixel)
{
    return XGTextures[XGInputIndex(slot)].Load(int3(clamp(pixel, int2(0, 0), int2(XGParams[0].zw) - 1), 0));
}

// A pixel as linear colour, weighted by its alpha for XGBlended: what is see-through lends its neighbours next to no colour.
float4 XGWeighted(uint slot, int2 pixel)
{
    float4 color = XGEncodedPixel(slot, pixel);
    float weight = max(color.a, 1.0f / 1024.0f);
    return float4(XGToLinear(color.rgb) * weight, weight);
}

float4 XGBlended(float4 sum)
{
    return float4(sum.rgb / sum.a, sum.a <= 1.0f / 1024.0f ? 0.0f : sum.a);
}

#endif
