// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// Soft shadows for lights with a size: comparisons spread as wide as the penumbra, which grows with the height of the caster above
// the surface (PCSS, percentage-closer soft shadows). With a map of the nearest and farthest depth per block of texels
// (shadow.blocks.hlsl) four taps of it first tell whether an edge can be near at all (O-PCF, occasional percentage-closer
// filtering). The same code reads the sun's cascades and the tiles of point and spot lights.
// Include it after XGTextures is declared.

#ifndef XGE_SOFTSHADOW_COMMON_HLSLI
#define XGE_SOFTSHADOW_COMMON_HLSLI

#include "buffer.common.hlsli"

// xg::SoftShadows: how the shadows of lights with a size are read.
static const uint XGSoftOff = 0;
static const uint XGSoftPCSS8 = 1;
static const uint XGSoftPCSS16 = 2;
static const uint XGSoftOPCF8 = 3;
static const uint XGSoftOPCF16 = 4;
static const uint XGNoBlocks = 0xFFFFFFFFu;

static const float2 XGSpiral8[8] =
{
    float2(0.250000f, 0.000000f),
    float2(-0.319290f, 0.292496f),
    float2(0.048872f, -0.556877f),
    float2(0.402445f, 0.524917f),
    float2(-0.738535f, -0.130636f),
    float2(0.699604f, -0.445032f),
    float2(-0.234003f, 0.870484f),
    float2(-0.446273f, -0.859268f)
};
static const float2 XGSpiral16[16] =
{
    float2(0.176777f, 0.000000f),
    float2(-0.225772f, 0.206826f),
    float2(0.034558f, -0.393771f),
    float2(0.284571f, 0.371173f),
    float2(-0.522223f, -0.092373f),
    float2(0.494695f, -0.314685f),
    float2(-0.165465f, 0.615525f),
    float2(-0.315562f, -0.607594f),
    float2(0.684643f, 0.250029f),
    float2(-0.712255f, 0.294010f),
    float2(0.343353f, -0.733729f),
    float2(0.253732f, 0.808931f),
    float2(-0.764747f, -0.443184f),
    float2(0.897133f, -0.197235f),
    float2(-0.547504f, 0.778774f),
    float2(-0.126490f, -0.976089f)
};

// A surface point on a shadow tile. Places are texels of the tile, or of the endless grid a tile that wraps repeats over.
struct XGSoftPlace
{
    uint Map;
    int2 Corner;
    int Size;
    bool Wraps;
    float2 At;
    float Depth;
    // How the depth of the surface's plane changes per texel.
    float2 Slope;
    // The penumbra's radius in texels per unit of depth between caster and surface, and the widest it is drawn.
    float Scale;
    float Most;
    // Curved tiles: the depth is linear in the distance and starts at this share of the range (0: not curved).
    float CurveStart;
    // The buffer with the blocks of the whole texture (XGNoBlocks: none) and the texture's size in texels.
    uint Blocks;
    uint2 Extent;
};

int2 XGSoftTexel(XGSoftPlace place, int2 texel)
{
    return place.Wraps ? texel & (place.Size - 1) : clamp(texel, 0, place.Size - 1);
}

// 1 where the texel holds nothing nearer to the light than the surface's plane.
float XGSoftCompare(XGSoftPlace place, int2 texel)
{
    texel = place.Wraps ? texel : clamp(texel, 0, place.Size - 1);
    float plane = place.Depth + dot(place.Slope, float2(texel) + 0.5f - place.At);
    return plane <= XGTextures[place.Map].Load(int3(place.Corner + XGSoftTexel(place, texel), 0)).r ? 1.0f : 0.0f;
}

float XGSoftWeighted(XGSoftPlace place)
{
    int2 texel = int2(floor(place.At));
    float2 f = place.At - floor(place.At);
    float2 weights[3] = { (1.0f - f) * 0.5f, float2(0.5f, 0.5f), f * 0.5f };
    float lit = 0.0f;
    [unroll] for (int y = -1; y <= 1; ++y)
        [unroll] for (int x = -1; x <= 1; ++x)
            lit += weights[x + 1].x * weights[y + 1].y * XGSoftCompare(place, texel + int2(x, y));
    return lit;
}

float XGSoftBilinear(XGSoftPlace place, float2 offset)
{
    float2 at = place.At + offset - 0.5f;
    int2 texel = int2(floor(at));
    float2 f = at - floor(at);
    float2 top = float2(XGSoftCompare(place, texel), XGSoftCompare(place, texel + int2(1, 0)));
    float2 bottom = float2(XGSoftCompare(place, texel + int2(0, 1)), XGSoftCompare(place, texel + int2(1, 1)));
    float2 rows = lerp(top, bottom, f.y);
    return lerp(rows.x, rows.y, f.x);
}

// The penumbra's radius in texels under a caster that far above the surface, in depth.
float XGSoftWidth(XGSoftPlace place, float above)
{
    if (place.CurveStart <= 0.0f)
        return above * place.Scale;
    float reach = 1.0f - place.CurveStart;
    float surface = place.CurveStart + saturate(place.Depth) * reach;
    float caster = place.CurveStart + saturate(place.Depth - above) * reach;
    return max(1.0f / caster - 1.0f / surface, 0.0f) * place.Scale;
}

float2 XGSoftOffset(uint i, bool many)
{
    return many ? XGSpiral16[i] : XGSpiral8[i];
}

// The number of taps that hit a caster within radius, and its mean height above the surface in depth.
uint XGSoftSearch(XGSoftPlace place, float radius, bool many, out float height)
{
    uint count = 0;
    height = 0.0f;
    [loop] for (uint i = 0; i < (many ? 16u : 8u); ++i)
    {
        int2 texel = int2(floor(place.At + XGSoftOffset(i, many) * radius));
        texel = place.Wraps ? texel : clamp(texel, 0, place.Size - 1);
        float plane = place.Depth + dot(place.Slope, float2(texel) + 0.5f - place.At);
        float above = plane - XGTextures[place.Map].Load(int3(place.Corner + XGSoftTexel(place, texel), 0)).r;
        if (above > 0.0f)
        {
            height += above;
            ++count;
        }
    }
    height /= max((float)count, 1.0f);
    return count;
}

float XGSoftFilter(XGSoftPlace place, float radius, bool many)
{
    float lit = 0.0f;
    [loop] for (uint i = 0; i < (many ? 16u : 8u); ++i)
        lit += XGSoftBilinear(place, XGSoftOffset(i, many) * radius);
    return lit / (many ? 16.0f : 8.0f);
}

// Four taps that see every texel within radius. found: something nearer to the light than the surface's plane; dark: nothing
// else. height: no caster there is higher above the surface (what the plane could hide counts).
void XGSoftGate(XGSoftPlace place, float radius, out bool found, out bool dark, out float height)
{
    uint level = clamp((uint)ceil(log2(2.0f * radius + 2.0f)), 2u, 6u);
    float width = (float)(1u << level);
    int across = place.Size >> level;
    uint blocks = (place.Extent.x >> 2) * (place.Extent.y >> 2) * 4;
    uint base = (blocks - (blocks >> (2 * (level - 2)))) / 3 * 8;
    float reach = dot(abs(place.Slope), (width * 0.5f - 0.5f).xx);
    found = false;
    dark = true;
    height = 2.0f * reach;
    [unroll] for (int i = 0; i < 4; ++i)
    {
        float2 corner = place.At + float2(i & 1 ? 1.0f : -1.0f, i & 2 ? 1.0f : -1.0f) * (radius + 0.5f);
        int2 cell = int2(floor(corner / width));
        cell = place.Wraps ? cell : clamp(cell, 0, across - 1);
        uint2 at = uint2(place.Corner >> level) + uint2(place.Wraps ? cell & (across - 1) : cell);
        float2 depths = asfloat(XGBuffers[place.Blocks].Load2(base + (at.y * (place.Extent.x >> level) + at.x) * 8));
        float plane = place.Depth + dot(place.Slope, (float2(cell) + 0.5f) * width - place.At);
        if (depths.x < plane - reach)
        {
            found = true;
            height = max(height, plane + reach - depths.x);
        }
        dark = dark && depths.y < plane - reach;
    }
}

// How much of the light reaches the place (1 = all).
float XGSoftShadow(XGSoftPlace place, uint way)
{
    bool many = way == XGSoftPCSS16 || way == XGSoftOPCF16;
    float widest = clamp(XGSoftWidth(place, place.Depth), 1.0f, place.Most);
    float height;
    [branch] if (way < XGSoftOPCF8 || place.Blocks == XGNoBlocks)
    {
        uint count = XGSoftSearch(place, max(widest, 2.0f), many, height);
        if (count == 0)
            return 1.0f;
        if (count == (many ? 16u : 8u))
            return 0.0f;
        float radius = min(XGSoftWidth(place, height), place.Most);
        [branch] if (radius <= 1.0f)
            return XGSoftWeighted(place);
        return XGSoftFilter(place, radius, many);
    }
    bool found, dark;
    XGSoftGate(place, widest, found, dark, height);
    if (dark)
        return 0.0f;
    float radius = clamp(XGSoftWidth(place, height), 1.0f, widest);
    XGSoftGate(place, radius, found, dark, height);
    if (dark)
        return 0.0f;
    radius = min(radius, XGSoftWidth(place, height));
    [branch] if (found && radius > 1.0f)
    {
        float mean;
        if (XGSoftSearch(place, radius, many, mean) == 0)
            mean = height;
        radius = min(XGSoftWidth(place, mean), place.Most);
        [branch] if (radius > 1.0f)
            return XGSoftFilter(place, radius, many);
    }
    return XGSoftWeighted(place);
}

#endif
