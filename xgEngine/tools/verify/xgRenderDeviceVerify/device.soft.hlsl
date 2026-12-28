// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// The soft shadow benchmark of xgRenderDeviceVerify (SoftBench.cpp): ways to read the sun's four cascades, from today's 3x3
// comparisons to filters as wide as the penumbra (PCSS), some of them behind a gate of four taps in a map of the nearest and
// farthest depth per block of texels (O-PCF 2). PSSoftTruth traces the scene's boxes and balls instead. Depths are shares of the
// cascade's range, uv and radii are in texels of its grid. The vertex stages are those of device.sun.hlsl.
#include "buffer.common.hlsli"

[[vk::binding(0, 0)]] Texture2D XGTextures[] : register(t0, space1);

struct Constants
{
    row_major float4x4 ViewProjection;
    uint Instances;
    uint List;
    uint ListOffset;
    uint Atlas;
};

[[vk::push_constant]] ConstantBuffer<Constants> _constants : register(b0);

struct Split
{
    float Texel;
    float Far;
    float DepthStart;
    float DepthRange;
    int2 Origin;
    int Size;
    uint Blocks;
};

[[vk::binding(1, 1)]] cbuffer Frame : register(b2)
{
    float4 _eye;
    float4 _right;
    float4 _up;
    float4 _direction;
    Split _splits[4];
    // Byte offsets of the levels in a cascade's blocks: 4, 8, 16, 32 and 64 texels wide.
    uint4 _levels;
    uint _lastLevel;
    uint _blockBuffer;
    float _tangent;
    uint _boxes;
};

struct Pixel
{
    float4 position : SV_Position;
    [[vk::location(0)]] float3 world : TEXCOORD0;
    [[vk::location(1)]] float3 normal : TEXCOORD1;
};

static const float MostTexels = 16.0f;
static const float FewTexels = 6.0f;
static const float TallestCaster = 60.0f;

static const float2 Spiral8[8] =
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
static const float2 Spiral16[16] =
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

struct Place
{
    Split Map;
    float2 UV;
    float Depth;
    float2 Slope;
};

Place Locate(uint index, float3 world, float3 n)
{
    Place place;
    place.Map = _splits[index];
    float3 p = world + n * (place.Map.Texel * 1.5f);
    place.UV = float2(dot(p, _right.xyz), -dot(p, _up.xyz)) / place.Map.Texel;
    place.Depth = (dot(p, _direction.xyz) - place.Map.DepthStart) / place.Map.DepthRange;
    float facing = min(dot(n, _direction.xyz), -0.08f);
    place.Slope = float2(-dot(n, _right.xyz), dot(n, _up.xyz)) * (place.Map.Texel / (facing * place.Map.DepthRange));
    return place;
}

float Stored(Place place, int2 texel)
{
    return XGTextures[_constants.Atlas].Load(int3(place.Map.Origin + (texel & (place.Map.Size - 1)), 0)).r;
}

float PlaneAt(Place place, int2 texel)
{
    return place.Depth + dot(place.Slope, float2(texel) + 0.5f - place.UV);
}

float Today(Place place)
{
    int2 texel = int2(floor(place.UV));
    float lit = 0.0f;
    [unroll] for (int y = -1; y <= 1; ++y)
        [unroll] for (int x = -1; x <= 1; ++x)
            lit += step(place.Depth, Stored(place, texel + int2(x, y)));
    return lit / 9.0f;
}

// The nine texels of Today, weighted by where uv lies in the middle one: four bilinear taps half a texel away.
float Weighted(Place place)
{
    int2 texel = int2(floor(place.UV));
    float2 f = place.UV - floor(place.UV);
    float2 weights[3] = { (1.0f - f) * 0.5f, float2(0.5f, 0.5f), f * 0.5f };
    float lit = 0.0f;
    [unroll] for (int y = -1; y <= 1; ++y)
        [unroll] for (int x = -1; x <= 1; ++x)
            lit += weights[x + 1].x * weights[y + 1].y * step(PlaneAt(place, texel + int2(x, y)), Stored(place, texel + int2(x, y)));
    return lit;
}

float Bilinear(Place place, float2 offset)
{
    float2 at = place.UV + offset - 0.5f;
    int2 texel = int2(floor(at));
    float2 f = at - floor(at);
    float a = step(PlaneAt(place, texel), Stored(place, texel));
    float b = step(PlaneAt(place, texel + int2(1, 0)), Stored(place, texel + int2(1, 0)));
    float c = step(PlaneAt(place, texel + int2(0, 1)), Stored(place, texel + int2(0, 1)));
    float d = step(PlaneAt(place, texel + int2(1, 1)), Stored(place, texel + int2(1, 1)));
    return lerp(lerp(a, b, f.x), lerp(c, d, f.x), f.y);
}

float2x2 Turn(float2 pixel, bool turned)
{
    if (!turned)
        return float2x2(1.0f, 0.0f, 0.0f, 1.0f);
    float angle = 6.2831853f * frac(52.9829189f * frac(dot(floor(pixel), float2(0.06711056f, 0.00583715f))));
    float s, c;
    sincos(angle, s, c);
    return float2x2(c, -s, s, c);
}

float2 Offset(uint i, bool many)
{
    return many ? Spiral16[i] : Spiral8[i];
}

// The number of taps that hit a caster within radius, and its mean height above the surface as a share of the range.
uint Search(Place place, float radius, bool many, float2x2 turn, out float height)
{
    uint count = 0;
    height = 0.0f;
    [loop] for (uint i = 0; i < (many ? 16u : 8u); ++i)
    {
        int2 texel = int2(floor(place.UV + mul(Offset(i, many), turn) * radius));
        float above = PlaneAt(place, texel) - Stored(place, texel);
        if (above > 0.0f)
        {
            height += above;
            ++count;
        }
    }
    height /= max((float)count, 1.0f);
    return count;
}

float Filter(Place place, float radius, bool many, float2x2 turn)
{
    float lit = 0.0f;
    [loop] for (uint i = 0; i < (many ? 16u : 8u); ++i)
        lit += Bilinear(place, mul(Offset(i, many), turn) * radius);
    return lit / (many ? 16.0f : 8.0f);
}

float TexelsOf(Place place, float height)
{
    return height * place.Map.DepthRange * _tangent / place.Map.Texel;
}

float Percentage(uint index, float3 world, float3 n, bool many, float2x2 turn)
{
    Place place = Locate(index, world, n);
    float height;
    uint count = Search(place, clamp(_tangent * TallestCaster / place.Map.Texel, 2.0f, MostTexels), many, turn, height);
    if (count == 0)
        return 1.0f;
    if (count == (many ? 16u : 8u))
        return 0.0f;
    float radius = min(TexelsOf(place, height), MostTexels);
    [branch] if (radius <= 1.0f)
        return Weighted(place);
    return Filter(place, radius, many, turn);
}

// Four taps that see every texel within radius. found: something nearer to the sun than the surface's own plane; dark: only
// that. height: no caster there is higher above the surface (what the plane could hide counts).
void Gate(Place place, float radius, out bool found, out bool dark, out float height)
{
    uint level = clamp((uint)ceil(log2(2.0f * radius + 2.0f)), 2u, 6u);
    float width = (float)(1u << level);
    uint across = (uint)place.Map.Size >> level;
    uint base = place.Map.Blocks + (level == 6 ? _lastLevel : _levels[level - 2]);
    float reach = dot(abs(place.Slope), float2(width, width) * 0.5f - 0.5f);
    found = false;
    dark = true;
    height = 2.0f * reach;
    [unroll] for (int i = 0; i < 4; ++i)
    {
        float2 corner = place.UV + float2(i & 1 ? 1.0f : -1.0f, i & 2 ? 1.0f : -1.0f) * (radius + 0.5f);
        float2 cell = floor(corner / width);
        uint2 at = uint2(int2(cell) & (int)(across - 1));
        float2 depths = asfloat(XGBuffers[_blockBuffer].Load2(base + (at.y * across + at.x) * 8));
        float plane = place.Depth + dot(place.Slope, (cell + 0.5f) * width - place.UV);
        if (depths.x < plane - reach)
        {
            found = true;
            height = max(height, plane + reach - depths.x);
        }
        dark = dark && depths.y < plane - reach;
    }
}

float Occasional(uint index, float3 world, float3 n, bool many, bool coarser, float2x2 turn)
{
    float reach = _tangent * TallestCaster;
    uint first = index;
    if (coarser)
        [loop] while (first < 3 && reach > _splits[first].Texel * MostTexels)
            ++first;
    Place place = Locate(first, world, n);
    bool found, dark;
    float height;
    Gate(place, clamp(reach / place.Map.Texel, 1.0f, MostTexels), found, dark, height);
    if (dark)
        return 0.0f;
    uint chosen = first;
    if (coarser)
    {
        float wide = TexelsOf(place, height) * place.Map.Texel;
        chosen = index;
        [loop] while (chosen < first && wide > _splits[chosen].Texel * FewTexels)
            ++chosen;
        wide = height * place.Map.DepthRange;
        [branch] if (chosen != first)
        {
            place = Locate(chosen, world, n);
            height = wide / place.Map.DepthRange;
        }
    }
    float radius = clamp(TexelsOf(place, height), 1.0f, MostTexels);
    Gate(place, radius, found, dark, height);
    if (dark)
        return 0.0f;
    radius = min(radius, TexelsOf(place, height));
    [branch] if (found && radius > 1.0f)
    {
        float mean;
        if (Search(place, radius, many, turn, mean) == 0)
            mean = height;
        radius = min(TexelsOf(place, mean), MostTexels);
        [branch] if (radius > 1.0f)
            return Filter(place, radius, many, turn);
    }
    [branch] if (chosen != index)
        place = Locate(index, world, n);
    return Weighted(place);
}

static const uint WayNone = 0;
static const uint WayToday = 1;
static const uint WayWeighted = 2;
static const uint WayPercentage = 3;
static const uint WayOccasional = 4;
static const uint WayCoarser = 5;

float ReadCascade(uint way, uint index, float3 world, float3 n, bool many, float2x2 turn)
{
    if (way == WayToday)
        return Today(Locate(index, world, n));
    if (way == WayWeighted)
        return Weighted(Locate(index, world, n));
    if (way == WayPercentage)
        return Percentage(index, world, n, many, turn);
    return Occasional(index, world, n, many, way == WayCoarser, turn);
}

float4 Color(float3 n, float shadow)
{
    float facing = -dot(n, _direction.xyz);
    return float4(sqrt(float3(0.55f, 0.6f, 0.65f) * (0.25f + 0.1f * n.y) + float3(0.6f, 0.55f, 0.45f) * (saturate(facing) * shadow)), shadow);
}

float4 Shade(Pixel input, uint way, bool many, bool turned)
{
    float3 n = normalize(input.normal);
    float distance = length(input.world - _eye.xyz);
    float shadow = dot(n, _direction.xyz) < 0.0f ? 1.0f : 0.0f;
    [branch] if (way != WayNone && shadow > 0.0f && distance < _splits[3].Far)
    {
        float2x2 turn = Turn(input.position.xy, turned);
        uint index = distance < _splits[0].Far ? 0 : distance < _splits[1].Far ? 1 : distance < _splits[2].Far ? 2 : 3;
        shadow = ReadCascade(way, index, input.world, n, many, turn);
        float next = saturate((distance / _splits[index].Far - 0.9f) * 10.0f);
        [branch] if (next > 0.0f)
        {
            float other = 1.0f;
            [branch] if (index < 3)
                other = ReadCascade(way, index + 1, input.world, n, many, turn);
            shadow = lerp(shadow, other, next);
        }
    }
    return Color(n, shadow);
}

float4 PSSoftNone(Pixel input) : SV_Target { return Shade(input, WayNone, false, false); }
float4 PSSoftToday(Pixel input) : SV_Target { return Shade(input, WayToday, false, false); }
float4 PSSoftWeighted(Pixel input) : SV_Target { return Shade(input, WayWeighted, false, false); }
float4 PSSoftPcss8(Pixel input) : SV_Target { return Shade(input, WayPercentage, false, false); }
float4 PSSoftPcss16(Pixel input) : SV_Target { return Shade(input, WayPercentage, true, false); }
float4 PSSoftPcss16Turned(Pixel input) : SV_Target { return Shade(input, WayPercentage, true, true); }
float4 PSSoftGate8(Pixel input) : SV_Target { return Shade(input, WayOccasional, false, false); }
float4 PSSoftGate16(Pixel input) : SV_Target { return Shade(input, WayOccasional, true, false); }
float4 PSSoftCoarse8(Pixel input) : SV_Target { return Shade(input, WayCoarser, false, false); }
float4 PSSoftCoarse16(Pixel input) : SV_Target { return Shade(input, WayCoarser, true, false); }
float4 PSSoftCoarse16Turned(Pixel input) : SV_Target { return Shade(input, WayCoarser, true, true); }

// 256 rays to the sun's disc against every box and ball, 32 to a word.
float4 PSSoftTruth(Pixel input) : SV_Target
{
    float3 n = normalize(input.normal);
    float distance = length(input.world - _eye.xyz);
    if (dot(n, _direction.xyz) >= 0.0f)
        return Color(n, 0.0f);
    if (distance >= _splits[3].Far)
        return Color(n, 1.0f);
    float3 origin = input.world + n * 0.002f;
    uint blocked[8] = { 0, 0, 0, 0, 0, 0, 0, 0 };
    [loop] for (uint b = 0; b < _boxes; ++b)
    {
        float3 center = asfloat(XGBuffers[_constants.Instances].Load3(b * 32)) - origin;
        float3 extent = asfloat(XGBuffers[_constants.Instances].Load3(b * 32 + 16));
        bool round = asfloat(XGBuffers[_constants.Instances].Load(b * 32 + 12)) > 0.5f;
        float size = round ? extent.x : length(extent);
        float along = -dot(center, _direction.xyz);
        if (along < -size || length(center + _direction.xyz * along) > (size + _tangent * (along + size)) * 1.01f)
            continue;
        [loop] for (uint r = 0; r < 256; ++r)
        {
            float s, c;
            sincos(r * 2.399963f, s, c);
            float2 disc = float2(c, s) * (sqrt((r + 0.5f) / 256.0f) * _tangent);
            float3 ray = _right.xyz * disc.x + _up.xyz * disc.y - _direction.xyz;
            if (round)
            {
                float middle = dot(center, ray) / dot(ray, ray);
                float3 nearest = center - ray * middle;
                if (middle > 0.0f && dot(nearest, nearest) < size * size)
                    blocked[r >> 5] |= 1u << (r & 31);
                continue;
            }
            float3 inverse = 1.0f / ray;
            float3 a = (center - extent) * inverse;
            float3 z = (center + extent) * inverse;
            float3 low = min(a, z);
            float3 high = max(a, z);
            if (max(max(low.x, low.y), max(low.z, 0.0f)) <= min(high.x, min(high.y, high.z)))
                blocked[r >> 5] |= 1u << (r & 31);
        }
    }
    uint count = 0;
    [unroll] for (uint i = 0; i < 8; ++i)
        count += countbits(blocked[i]);
    float shadow = 1.0f - count / 256.0f;
    return Color(n, lerp(shadow, 1.0f, saturate((distance / _splits[3].Far - 0.9f) * 10.0f)));
}
