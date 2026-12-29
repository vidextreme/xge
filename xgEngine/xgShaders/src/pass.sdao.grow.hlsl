// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// xg.AmbientOcclusion at half resolution, back to the view's size: the four nearest pixels, by how close their depth is.
// Inputs: 0 the blurred occlusion, 1 depth.
#include "../include/sdao.common.hlsli"

XGFullscreenOutput VSMain(uint id : SV_VertexID)
{
    return XGFullscreenVS(id);
}

float4 PSMain(XGFullscreenOutput input) : SV_Target
{
    int2 pixel = int2(input.pos.xy);
    float z = XGAoDistance(1, pixel);
    int2 last = (int2(XGAoSize) + XGAoStep - 1) / XGAoStep - 1;
    int2 base = pixel / XGAoStep;
    float2 share = float2(pixel % XGAoStep) / float(XGAoStep);
    float sum = 0.0f;
    float weight = 0.0f;
    [unroll] for (int i = 0; i < 4; ++i)
    {
        int2 corner = int2(i & 1, i >> 1);
        int2 at = min(base + corner, last);
        float2 side = lerp(1.0f - share, share, float2(corner));
        float w = (side.x * side.y + 0.02f) / (0.0005f + abs(XGAoDistance(1, at * XGAoStep) - z) / XGAoScale(z));
        sum += XGTextures[NonUniformResourceIndex(XGInputIndex(0))].Load(int3(at, 0)).r * w;
        weight += w;
    }
    return float4(sum / weight, 0.0f, 0.0f, 1.0f);
}
