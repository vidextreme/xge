// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// The Downsample pass of render features (XG_RenderSetupApi::Downsample): input 0 at half size through the 13-tap
// filter, so thin bright details don't flicker as they move. XGParams[0].xy is one texel of input 0 in uv.
#include "../include/pass.common.hlsli"

XGFullscreenOutput VSMain(uint id : SV_VertexID)
{
    return XGFullscreenVS(id);
}

float4 PSMain(XGFullscreenOutput input) : SV_Target
{
    float2 t = XGParams[0].xy;
    float2 uv = input.uv;
    float4 a = XGSampleInput(0, uv + t * float2(-2.0f, -2.0f));
    float4 b = XGSampleInput(0, uv + t * float2(0.0f, -2.0f));
    float4 c = XGSampleInput(0, uv + t * float2(2.0f, -2.0f));
    float4 d = XGSampleInput(0, uv + t * float2(-2.0f, 0.0f));
    float4 e = XGSampleInput(0, uv);
    float4 f = XGSampleInput(0, uv + t * float2(2.0f, 0.0f));
    float4 g = XGSampleInput(0, uv + t * float2(-2.0f, 2.0f));
    float4 h = XGSampleInput(0, uv + t * float2(0.0f, 2.0f));
    float4 i = XGSampleInput(0, uv + t * float2(2.0f, 2.0f));
    float4 j = XGSampleInput(0, uv + t * float2(-1.0f, -1.0f));
    float4 k = XGSampleInput(0, uv + t * float2(1.0f, -1.0f));
    float4 l = XGSampleInput(0, uv + t * float2(-1.0f, 1.0f));
    float4 m = XGSampleInput(0, uv + t * float2(1.0f, 1.0f));
    return e * 0.125f + (a + c + g + i) * 0.03125f + (b + d + f + h) * 0.0625f + (j + k + l + m) * 0.125f;
}
