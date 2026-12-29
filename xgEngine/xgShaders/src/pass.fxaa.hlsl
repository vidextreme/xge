// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// Fast approximate anti-aliasing (View.AntiAliasing), after Timothy Lottes' published method: finds the edge a pixel lies at by brightness,
// follows it both ways to its ends, and blends the pixel with the one across the edge by how far away the nearer end is.
#include "../include/antialiasing.common.hlsli"

XGFullscreenOutput VSMain(uint id : SV_VertexID)
{
    return XGFullscreenVS(id);
}

float Luma(float3 color)
{
    return dot(color, float3(0.299f, 0.587f, 0.114f));
}

float3 Sample(float2 uv)
{
    return XGTextures[XGInputIndex(0)].SampleLevel(XGSamplers[0], uv, 0.0f).rgb;
}

float4 PSMain(XGFullscreenOutput input) : SV_Target
{
    int2 pixel = int2(input.pos.xy);
    float2 uv = input.pos.xy * XGParams[0].xy;
    float4 middle = XGEncodedPixel(0, pixel);
    float m = Luma(middle.rgb);
    float n = Luma(XGEncodedPixel(0, pixel + int2(0, -1)).rgb);
    float s = Luma(XGEncodedPixel(0, pixel + int2(0, 1)).rgb);
    float w = Luma(XGEncodedPixel(0, pixel + int2(-1, 0)).rgb);
    float e = Luma(XGEncodedPixel(0, pixel + int2(1, 0)).rgb);
    float highest = max(m, max(max(n, s), max(w, e)));
    float lowest = min(m, min(min(n, s), min(w, e)));
    float range = highest - lowest;
    if (range < max(0.0312f, highest * 0.125f))
        return float4(XGToLinear(middle.rgb), middle.a);
    float nw = Luma(XGEncodedPixel(0, pixel + int2(-1, -1)).rgb);
    float ne = Luma(XGEncodedPixel(0, pixel + int2(1, -1)).rgb);
    float sw = Luma(XGEncodedPixel(0, pixel + int2(-1, 1)).rgb);
    float se = Luma(XGEncodedPixel(0, pixel + int2(1, 1)).rgb);
    float level = abs(nw + sw - 2.0f * w) + 2.0f * abs(n + s - 2.0f * m) + abs(ne + se - 2.0f * e);
    float upright = abs(nw + ne - 2.0f * n) + 2.0f * abs(w + e - 2.0f * m) + abs(sw + se - 2.0f * s);
    bool horizontal = level >= upright;
    float before = horizontal ? n : w;
    float after = horizontal ? s : e;
    float slopeBefore = abs(before - m);
    float slopeAfter = abs(after - m);
    float across = horizontal ? XGParams[0].y : XGParams[0].x;
    float edge;
    if (slopeBefore >= slopeAfter)
    {
        across = -across;
        edge = 0.5f * (before + m);
    }
    else
        edge = 0.5f * (after + m);
    float limit = 0.25f * max(slopeBefore, slopeAfter);
    float2 along = horizontal ? float2(XGParams[0].x, 0.0f) : float2(0.0f, XGParams[0].y);
    float2 start = uv + (horizontal ? float2(0.0f, 0.5f * across) : float2(0.5f * across, 0.0f));
    const float steps[10] = { 1.0f, 1.0f, 1.0f, 1.0f, 1.5f, 2.0f, 2.0f, 2.0f, 4.0f, 8.0f };
    float reached[2];
    float found[2];
    [unroll] for (int side = 0; side < 2; ++side)
    {
        float way = side == 0 ? -1.0f : 1.0f;
        float distance = 0.0f;
        float difference = 0.0f;
        [loop] for (int i = 0; i < 10; ++i)
        {
            distance += steps[i];
            difference = Luma(Sample(start + along * (way * distance))) - edge;
            if (abs(difference) >= limit)
                break;
        }
        reached[side] = distance;
        found[side] = difference;
    }
    bool nearFirst = reached[0] < reached[1];
    float nearest = min(reached[0], reached[1]);
    bool right = ((nearFirst ? found[0] : found[1]) < 0.0f) != (m - edge < 0.0f);
    float shift = right ? 0.5f - nearest / (reached[0] + reached[1]) : 0.0f;
    float around = (2.0f * (n + s + w + e) + nw + ne + sw + se) / 12.0f;
    float single = smoothstep(0.0f, 1.0f, saturate(abs(around - m) / range));
    shift = max(shift, single * single * 0.75f);
    int2 beside = horizontal ? int2(0, across < 0.0f ? -1 : 1) : int2(across < 0.0f ? -1 : 1, 0);
    return XGBlended(lerp(XGWeighted(0, pixel), XGWeighted(0, pixel + beside), shift));
}
