// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// The bounce light of xg.AmbientOcclusion: the light that surfaces around a pixel send on to it, once, as far as they are in the picture.
// Reads points in a disc of Bounce Radius around the pixel. Each stands for the piece of surface behind its share of the disc, which
// sends its own color by how much the two surfaces face each other and how large the piece is from here, so the brightness doesn't depend
// on the number of points. What lies between two surfaces isn't looked for.
// Inputs: 0 the lit picture, 1 the G-buffer normal (alpha: 0 nothing drawn, 0.5 unlit, 1 lit), 2 depth.
#include "../include/bounce.common.hlsli"

XGFullscreenOutput VSMain(uint id : SV_VertexID)
{
    return XGFullscreenVS(id);
}

float4 StoredNormal(int2 pixel)
{
    return XGTextures[NonUniformResourceIndex(XGInputIndex(1))].Load(int3(pixel, 0));
}

float3 LightFrom(int2 pixel, float3 position)
{
    float3 color = XGTextures[NonUniformResourceIndex(XGInputIndex(0))].Load(int3(pixel, 0)).rgb;
    float clear = XGBounceClear(position);
    return clear > 0.02f ? max((color - XGBounceFog * (1.0f - clear)) / clear, 0.0f) : 0.0f;
}

float4 PSMain(XGFullscreenOutput input) : SV_Target
{
    static const float Pi = 3.14159265f;
    int2 at = int2(input.pos.xy);
    int2 pixel = min(at * XGAoStep, int2(XGAoSize) - 1);
    float4 stored = StoredNormal(pixel);
    if (stored.a <= 0.75f)
        return 0.0f;
    float z = XGAoDistance(2, pixel);
    float3 position = XGAoPosition(pixel, z);
    float3 normal = XGAoFacing(XGAoViewNormal(stored.xyz), position);
    float toPixels = 0.5f * XGAoSize.x / XGAoTangent.x;
    float reach = min(XGBounceRadius * toPixels / XGAoSpread(z), 0.5f * XGAoSize.y);
    float turn = XGAoNoise(float2(at)) * 2.0f * Pi;
    float shift = XGAoNoise(float2(at) + 47.0f);
    float3 sum = 0.0f;
    float whole = 0.0f;
    uint count = XGBounceSamples;
    [loop] for (uint i = 0; i < count; ++i)
    {
        float u = (float(i) + shift) / float(count);
        float along = reach * u * u;
        float angle = turn + float(i) * 2.3999632f;
        int2 there = int2(floor(float2(pixel) + 0.5f + along * float2(cos(angle), sin(angle))));
        if (any(there < 0) || any(there >= int2(XGAoSize)) || all(there == pixel))
            continue;
        float4 other = StoredNormal(there);
        if (other.a <= 0.0f)
            continue;
        float3 place = XGAoPosition(there, XGAoDistance(2, there));
        float3 away = place - position;
        float squared = max(dot(away, away), 1e-8f);
        float3 direction = away / sqrt(squared);
        float3 from = XGAoFacing(XGAoViewNormal(other.xyz), place);
        float facing = saturate(dot(normal, direction)) * saturate(-dot(from, direction));
        float near = saturate(1.0f - squared * squared / (XGBounceRadius * XGBounceRadius * XGBounceRadius * XGBounceRadius));
        if (facing * near <= 0.0f)
            continue;
        float3 ray = XGAoPerspective ? place / place.z : float3(0.0f, 0.0f, 1.0f);
        float spread = XGAoSpread(place.z) / toPixels;
        float piece = 4.0f * Pi * along * reach * u / float(count) * spread * spread / max(abs(dot(from, ray)), 0.1f);
        float share = min(facing * piece / (Pi * squared), 1.0f) * near * near;
        sum += share * LightFrom(there, place);
        whole += share;
    }
    return float4(sum / max(whole, 1.0f), 1.0f);
}
