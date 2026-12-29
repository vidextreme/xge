// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// Adds the bounce light to the lit picture (blended additively): the four nearest pixels, by how close their depth and normal are, times
// the surface's color, behind the view's fog.
// Inputs: 0 the bounce light, 1 the G-buffer normal, 2 depth, 3 the G-buffer albedo (alpha: how much diffuse light it takes).
#include "../include/bounce.common.hlsli"

XGFullscreenOutput VSMain(uint id : SV_VertexID)
{
    return XGFullscreenVS(id);
}

float4 PSMain(XGFullscreenOutput input) : SV_Target
{
    int2 pixel = int2(input.pos.xy);
    Texture2D normals = XGTextures[NonUniformResourceIndex(XGInputIndex(1))];
    float4 normal = normals.Load(int3(pixel, 0));
    if (normal.a <= 0.75f)
        return 0.0f;
    float z = XGAoDistance(2, pixel);
    int2 last = XGBounceLast();
    int2 base = pixel / XGAoStep;
    float2 share = float2(pixel % XGAoStep) / float(XGAoStep);
    float3 sum = 0.0f;
    float weight = 1e-6f;
    [unroll] for (int i = 0; i < 4; ++i)
    {
        int2 corner = int2(i & 1, i >> 1);
        int2 at = min(base + corner, last);
        int2 place = min(at * XGAoStep, int2(XGAoSize) - 1);
        float4 light = XGTextures[NonUniformResourceIndex(XGInputIndex(0))].Load(int3(at, 0));
        float2 side = lerp(1.0f - share, share, float2(corner));
        float w = (side.x * side.y + 0.02f) * light.a * (XGBounceAlike(normal.xyz, normals.Load(int3(place, 0)).xyz) + 0.001f)
            / (0.0005f + abs(XGAoDistance(2, place) - z) / XGAoScale(z));
        sum += light.rgb * w;
        weight += w;
    }
    float4 albedo = XGLoadInput(3, pixel);
    return float4(albedo.rgb * albedo.a * (sum / weight) * XGBounceIntensity * XGBounceClear(XGAoPosition(pixel, z)), 0.0f);
}
