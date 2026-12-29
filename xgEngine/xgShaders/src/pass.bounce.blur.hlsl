// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// The blur of the bounce light: averages 3x3 pixels that lie Stride apart, by how much they are on the same flat surface. Run with
// strides of 1, 2 and 4.
// Inputs: 0 the bounce light, 1 the G-buffer normal, 2 depth.
#include "../include/bounce.common.hlsli"

XGFullscreenOutput VSMain(uint id : SV_VertexID)
{
    return XGFullscreenVS(id);
}

float4 PSMain(XGFullscreenOutput input) : SV_Target
{
    int2 at = int2(input.pos.xy);
    int2 last = XGBounceLast();
    int2 pixel = min(at * XGAoStep, int2(XGAoSize) - 1);
    Texture2D source = XGTextures[NonUniformResourceIndex(XGInputIndex(0))];
    Texture2D normals = XGTextures[NonUniformResourceIndex(XGInputIndex(1))];
    float4 middle = source.Load(int3(at, 0));
    if (middle.a <= 0.0f)
        return 0.0f;
    float3 stored = normals.Load(int3(pixel, 0)).xyz;
    float3 normal = XGAoViewNormal(stored);
    float z = XGAoDistance(2, pixel);
    float3 position = XGAoPosition(pixel, z);
    float3 sum = middle.rgb * 4.0f;
    float weight = 4.0f;
    [unroll] for (int y = -1; y <= 1; ++y)
        [unroll] for (int x = -1; x <= 1; ++x)
        {
            int2 beside = at + int2(x, y) * XGBounceStride;
            if ((x == 0 && y == 0) || any(beside < 0) || any(beside > last))
                continue;
            float4 there = source.Load(int3(beside, 0));
            int2 place = min(beside * XGAoStep, int2(XGAoSize) - 1);
            float off = abs(dot(normal, XGAoPosition(place, XGAoDistance(2, place)) - position));
            float w = (x == 0 || y == 0 ? 2.0f : 1.0f) * there.a * XGBounceAlike(stored, normals.Load(int3(place, 0)).xyz)
                * saturate(1.0f - off / (0.01f * XGAoScale(z)));
            sum += there.rgb * w;
            weight += w;
        }
    return float4(sum / weight, 1.0f);
}
