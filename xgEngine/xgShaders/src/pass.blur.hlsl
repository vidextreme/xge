// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// The Blur passes of render features (XG_RenderSetupApi::Blur): one direction of a separable Gaussian over input 0.
// XGParams[0].xy is one texel along the direction in uv, .z the radius in texels (about three sigma, at most 64).
#include "../include/pass.common.hlsli"

XGFullscreenOutput VSMain(uint id : SV_VertexID)
{
    return XGFullscreenVS(id);
}

float4 PSMain(XGFullscreenOutput input) : SV_Target
{
    float radius = clamp(XGParams[0].z, 0.0f, 64.0f);
    float sigma = max(radius / 3.0f, 0.5f);
    float scale = -0.5f / (sigma * sigma);
    int taps = (int)ceil(radius);
    float4 sum = XGSampleInput(0, input.uv);
    float total = 1.0f;
    for (int i = 1; i <= taps; i += 2)
    {
        float w1 = exp(scale * i * i);
        float w2 = exp(scale * (i + 1) * (i + 1));
        float w = w1 + w2;
        float2 offset = XGParams[0].xy * ((i * w1 + (i + 1) * w2) / w);
        sum += (XGSampleInput(0, input.uv + offset) + XGSampleInput(0, input.uv - offset)) * w;
        total += 2.0f * w;
    }
    return sum / total;
}
