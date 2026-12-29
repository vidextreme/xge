// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// The blur of xg.AmbientOcclusion: averages 3x3 pixels, except across a side where the surface ends for either pixel.
// Inputs: 0 what pass.sdao.hlsl wrote.
#include "../include/sdao.common.hlsli"

XGFullscreenOutput VSMain(uint id : SV_VertexID)
{
    return XGFullscreenVS(id);
}

float4 PSMain(XGFullscreenOutput input) : SV_Target
{
    static const int2 Sides[4] = { int2(-1, 0), int2(1, 0), int2(0, -1), int2(0, 1) };
    Texture2D source = XGTextures[NonUniformResourceIndex(XGInputIndex(0))];
    int2 pixel = int2(input.pos.xy);
    int2 last = (int2(XGAoSize) + XGAoStep - 1) / XGAoStep - 1;
    float4 middle = source.Load(int3(pixel, 0));
    float4 own = XGAoUnpackSides(middle.g);
    float4 beside[4];
    float weights[4];
    float sum = middle.r * 0.5f;
    float weight = 0.5f;
    [unroll] for (int i = 0; i < 4; ++i)
    {
        float4 there = source.Load(int3(clamp(pixel + Sides[i], 0, last), 0));
        beside[i] = XGAoUnpackSides(there.g);
        weights[i] = own[i] * beside[i][i ^ 1];
        sum += there.r * weights[i] * 0.4f;
        weight += weights[i] * 0.4f;
    }
    [unroll] for (int y = 2; y < 4; ++y)
    {
        [unroll] for (int x = 0; x < 2; ++x)
        {
            float corner = source.Load(int3(clamp(pixel + Sides[x] + Sides[y], 0, last), 0)).r;
            float w = max(weights[x] * beside[x][y], weights[y] * beside[y][x]) * 0.3f;
            sum += corner * w;
            weight += w;
        }
    }
    return float4(sum / weight, middle.g, 0.0f, 1.0f);
}
