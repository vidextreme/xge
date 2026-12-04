// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// The Upsample pass of render features (XG_RenderSetupApi::Upsample): input 1 (the base, at the target's size) plus
// XGParams[0].z times input 0 through a 3x3 tent filter. XGParams[0].xy is one texel of input 0 in uv.
#include "../include/pass.common.hlsli"

XGFullscreenOutput VSMain(uint id : SV_VertexID)
{
    return XGFullscreenVS(id);
}

float4 PSMain(XGFullscreenOutput input) : SV_Target
{
    float2 t = XGParams[0].xy;
    float2 uv = input.uv;
    float4 sum = XGSampleInput(0, uv) * 4.0f;
    sum += (XGSampleInput(0, uv + float2(-t.x, 0.0f)) + XGSampleInput(0, uv + float2(t.x, 0.0f))
        + XGSampleInput(0, uv + float2(0.0f, -t.y)) + XGSampleInput(0, uv + float2(0.0f, t.y))) * 2.0f;
    sum += XGSampleInput(0, uv - t) + XGSampleInput(0, uv + t)
        + XGSampleInput(0, uv + float2(-t.x, t.y)) + XGSampleInput(0, uv + float2(t.x, -t.y));
    float4 base = XGLoadInput(1, int2(input.pos.xy));
    return float4(base.rgb + sum.rgb * (XGParams[0].z / 16.0f), base.a);
}
