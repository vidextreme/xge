// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// The luminance histogram's samples (a render view with RenderViewDebugFlags::Histogram): one texel per 4x4 block of
// the view's HDR colour (input 0, its size in XGParams[1].xy), red the scene luminance and green that times the
// exposure (XGParams[0].x, and the red channel of input 1 when XGParams[0].z is set, as in pass.output.hlsl), blue the
// stops that input adds.
#include "../include/pass.common.hlsli"

XGFullscreenOutput VSMain(uint id : SV_VertexID)
{
    return XGFullscreenVS(id);
}

float4 PSMain(XGFullscreenOutput input) : SV_Target
{
    int2 size = int2(XGParams[1].xy);
    int2 pixel = min(int2(input.pos.xy) * 4 + 2, size - 1);
    float3 hdr = max(XGLoadInput(0, pixel).rgb, 0.0f);
    float exposure = XGParams[0].x;
    float adaptation = 0.0f;
    if (XGParams[0].z != 0.0f)
    {
        float entry = max(XGLoadInput(1, int2(0, 0)).r, 0.0f);
        exposure *= entry;
        adaptation = log2(max(entry, 1e-6f));
    }
    float luminance = dot(hdr, float3(0.2126f, 0.7152f, 0.0722f));
    return float4(luminance, luminance * exposure, adaptation, 1.0f);
}
