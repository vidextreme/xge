// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// The last pass of SMAA (View.AntiAliasing): mixes each pixel of input 0 with its neighbours by the weights in input 1, as linear
// colour, which the reference's own blend can't do for a picture stored with sRGB values.
#include "../include/antialiasing.common.hlsli"

XGFullscreenOutput VSMain(uint id : SV_VertexID)
{
    return XGFullscreenVS(id);
}

float4 PSMain(XGFullscreenOutput input) : SV_Target
{
    int2 pixel = int2(input.pos.xy);
    Texture2D weights = XGTextures[XGInputs.y];
    int2 last = int2(XGParams[0].zw) - 1;
    float4 a;
    a.x = weights.Load(int3(min(pixel + int2(1, 0), last), 0)).a;
    a.y = weights.Load(int3(min(pixel + int2(0, 1), last), 0)).g;
    a.wz = weights.Load(int3(pixel, 0)).xz;
    if (dot(a, float4(1.0f, 1.0f, 1.0f, 1.0f)) < 1e-5f)
    {
        float4 color = XGEncodedPixel(0, pixel);
        return float4(XGToLinear(color.rgb), color.a);
    }
    bool sideways = max(a.x, a.z) > max(a.y, a.w);
    float2 offset = sideways ? a.xz : a.yw;
    int2 step = sideways ? int2(1, 0) : int2(0, 1);
    float2 share = offset / (offset.x + offset.y);
    float4 middle = XGWeighted(0, pixel);
    return XGBlended(share.x * lerp(middle, XGWeighted(0, pixel + step), offset.x) + share.y * lerp(middle, XGWeighted(0, pixel - step), offset.y));
}
