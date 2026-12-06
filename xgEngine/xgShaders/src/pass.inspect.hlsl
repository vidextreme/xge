// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// The Frame panel's resource viewer: input 0 (always read raw, its index has XGLinearInput set) remapped from the
// range XGParams[0].xy to 0..1, with the channels XGParams[1] selects (a single channel shows as grey). The value is
// what the screen shows: the target is sRGB, so it's decoded first and the target's encode puts it back.
#include "../include/pass.common.hlsli"

XGFullscreenOutput VSMain(uint id : SV_VertexID)
{
    return XGFullscreenVS(id);
}

float4 PSMain(XGFullscreenOutput input) : SV_Target
{
    float4 raw = XGLoadInput(0, int2(input.pos.xy));
    float low = XGParams[0].x;
    float high = XGParams[0].y;
    float4 value = saturate((raw - low) / (high > low ? high - low : 1.0f));
    float4 mask = XGParams[1];
    float3 shown = dot(mask, 1.0f) == 1.0f ? dot(value, mask).xxx : value.rgb * mask.rgb;
    return float4(XGToLinear(shown), 1.0f);
}
