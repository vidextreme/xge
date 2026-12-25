// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// The light shadow benchmark of xgRenderDeviceVerify (ShadowBench.cpp): depth-only draws into atlas tiles, culling of the
// casters per tile, and lights that read the atlas in a forward and a deferred pass, with nine loads or four gathers.
// The curved variants use two half spheres (a dual paraboloid) per point light instead of six flat views.
#include "buffer.common.hlsli"

[[vk::binding(0, 0)]] Texture2D XGTextures[] : register(t0, space1);
[[vk::binding(1, 0)]] SamplerState XGSamplers[2] : register(s0, space1);

struct Constants
{
    row_major float4x4 ViewProjection;
    uint Instances;
    uint List;
    uint ListOffset;
    uint Tiles;
    uint Atlas;
    uint Depth;
    uint Normal;
    uint Casting;
    uint Output;
    uint InstanceCount;
    uint Tile;
    uint TileCount;
};

[[vk::push_constant]] ConstantBuffer<Constants> _constants : register(b0);

struct Light
{
    float4 PositionRange;
    float4 Color;
};

[[vk::binding(1, 1)]] cbuffer Frame : register(b2)
{
    float4 _eye;
    float4 _right;
    float4 _up;
    float4 _forward;
    float4 _screen;
    Light _lights[8];
};

static const uint InstanceStride = 32;
static const uint TileStride = 176;

struct Instance
{
    float3 Center;
    float Scale;
    float3 Stretch;
};

Instance LoadInstance(uint index)
{
    float4 first = asfloat(XGBuffers[_constants.Instances].Load4(index * InstanceStride));
    float4 second = asfloat(XGBuffers[_constants.Instances].Load4(index * InstanceStride + 16));
    Instance instance;
    instance.Center = first.xyz;
    instance.Scale = first.w;
    instance.Stretch = second.xyz;
    return instance;
}

struct Vertex
{
    [[vk::location(0)]] float3 position : POSITION;
    [[vk::location(1)]] float3 normal : NORMAL;
    uint instance : SV_InstanceID;
};

float3 World(Vertex input, out Instance instance)
{
    instance = LoadInstance(XGBuffers[_constants.List].Load((_constants.ListOffset + input.instance) * 4));
    return instance.Center + input.position * instance.Scale * instance.Stretch;
}

float4 VSCaster(Vertex input) : SV_Position
{
    Instance instance;
    return mul(float4(World(input, instance), 1.0f), _constants.ViewProjection);
}

struct Curved
{
    float4 position : SV_Position;
    float cut : SV_ClipDistance0;
};

// The place of a direction from the light on its half sphere, in -1..1 of the tile.
float2 Bend(float3 local, float distance)
{
    return local.xy / max(distance + local.z, distance * 1e-3f);
}

float3 ToTile(ByteAddressBuffer tiles, uint base, float3 away)
{
    return float3(dot(away, asfloat(tiles.Load3(base))), dot(away, asfloat(tiles.Load3(base + 16))), dot(away, asfloat(tiles.Load3(base + 32))));
}

Curved VSCurved(Vertex input)
{
    Instance instance;
    ByteAddressBuffer tiles = XGBuffers[_constants.Tiles];
    uint base = _constants.Tile * TileStride;
    float4 light = asfloat(tiles.Load4(base + 48));
    float size = asfloat(tiles.Load(base + 72));
    float3 local = ToTile(tiles, base, World(input, instance) - light.xyz);
    float distance = length(local);
    Curved output;
    output.position = float4(Bend(local, distance) * (size - 6.0f) / size, distance / light.w, 1.0f);
    output.cut = local.z / distance + 6.0f / size;
    return output;
}

// Flat and curved tiles in one stage. A curved tile's matrix takes a point to its half sphere's axes over the range; its last
// column is 0, 0, 0 and minus the share of the tile inside its border.
Curved VSEither(Vertex input)
{
    Instance instance;
    Curved output;
    output.position = mul(float4(World(input, instance), 1.0f), _constants.ViewProjection);
    output.cut = 1.0f;
    float4 last = float4(_constants.ViewProjection._m03_m13_m23, _constants.ViewProjection._m33);
    if (last.w < 0.0f && all(last.xyz == 0.0f))
    {
        float distance = max(length(output.position.xyz), 1e-6f);
        output.cut = output.position.z / distance + 1.0f + last.w;
        output.position = float4(Bend(output.position.xyz, distance) * -last.w, distance, 1.0f);
    }
    return output;
}

struct Pixel
{
    float4 position : SV_Position;
    [[vk::location(0)]] float3 world : TEXCOORD0;
    [[vk::location(1)]] float3 normal : TEXCOORD1;
};

Pixel VSScene(Vertex input)
{
    Instance instance;
    Pixel output;
    output.world = World(input, instance);
    output.normal = input.normal / instance.Stretch;
    output.position = mul(float4(output.world, 1.0f), _constants.ViewProjection);
    return output;
}

float4 VSScreen(uint id : SV_VertexID) : SV_Position
{
    return float4(id == 1 ? 3.0f : -1.0f, id == 2 ? 3.0f : -1.0f, 1.0f, 1.0f);
}

float PointShadow(uint light, float3 world, float3 n, bool gather)
{
    float3 away = world - _lights[light].PositionRange.xyz;
    float3 size = abs(away);
    uint face = size.x >= size.y && size.x >= size.z ? (away.x > 0.0f ? 0 : 1) : size.y >= size.z ? (away.y > 0.0f ? 2 : 3) : (away.z > 0.0f ? 4 : 5);
    uint base = (light * 6 + face) * TileStride;
    ByteAddressBuffer tiles = XGBuffers[_constants.Tiles];
    float4 place = asfloat(tiles.Load4(base + 64));
    float reach = max(size.x, max(size.y, size.z));
    float4 p = float4(world + n * (reach * place.w), 1.0f);
    float4 clip = p.x * asfloat(tiles.Load4(base)) + p.y * asfloat(tiles.Load4(base + 16)) + p.z * asfloat(tiles.Load4(base + 32)) + asfloat(tiles.Load4(base + 48));
    float3 ndc = clip.xyz / clip.w;
    int2 center = int2(place.xy + float2(ndc.x * 0.5f + 0.5f, 0.5f - ndc.y * 0.5f) * place.z);
    float depth = ndc.z;
    float lit = 0.0f;
    if (gather)
    {
        float texel = _screen.z;
        float2 at = float2(center) * texel;
        float4 a = XGTextures[_constants.Atlas].GatherRed(XGSamplers[0], at);
        float4 b = XGTextures[_constants.Atlas].GatherRed(XGSamplers[0], at + float2(texel, 0.0f));
        float4 c = XGTextures[_constants.Atlas].GatherRed(XGSamplers[0], at + float2(0.0f, texel));
        float d = XGTextures[_constants.Atlas].GatherRed(XGSamplers[0], at + texel).y;
        lit = dot(step(depth, a), 1.0f) + dot(step(depth, b.yz), 1.0f) + dot(step(depth, c.xy), 1.0f) + step(depth, d);
    }
    else
    {
        [unroll] for (int y = -1; y <= 1; ++y)
            [unroll] for (int x = -1; x <= 1; ++x)
                lit += step(depth, XGTextures[_constants.Atlas].Load(int3(center + int2(x, y), 0)).r);
    }
    return lit / 9.0f;
}

float CurvedShadow(uint light, float3 world, float3 n)
{
    ByteAddressBuffer tiles = XGBuffers[_constants.Tiles];
    float3 away = world - _lights[light].PositionRange.xyz;
    uint base = light * 2 * TileStride;
    if (dot(away, asfloat(tiles.Load3(base + 32))) < 0.0f)
        base += TileStride;
    float4 place = asfloat(tiles.Load4(base + 64));
    float3 local = ToTile(tiles, base, away + n * (length(away) * place.w));
    float distance = length(local);
    float2 at = Bend(local, distance) * (place.z - 6.0f) / place.z;
    int2 center = int2(place.xy + float2(at.x * 0.5f + 0.5f, 0.5f - at.y * 0.5f) * place.z);
    float depth = distance / _lights[light].PositionRange.w;
    float lit = 0.0f;
    [unroll] for (int y = -1; y <= 1; ++y)
        [unroll] for (int x = -1; x <= 1; ++x)
            lit += step(depth, XGTextures[_constants.Atlas].Load(int3(center + int2(x, y), 0)).r);
    return lit / 9.0f;
}

static const uint Loads = 0;
static const uint Gathers = 1;
static const uint TwoViews = 2;

float3 Lighting(float3 world, float3 n, uint way)
{
    float3 result = 0.06f;
    [loop] for (uint i = 0; i < 8; ++i)
    {
        float3 toLight = _lights[i].PositionRange.xyz - world;
        float distance = length(toLight);
        float ratio = distance / _lights[i].PositionRange.w;
        float window = saturate(1.0f - ratio * ratio * ratio * ratio);
        float factor = saturate(dot(n, toLight / max(distance, 1e-4f))) * window * window / (distance * distance + 1.0f);
        [branch] if (i < _constants.Casting && factor > 0.0f)
            factor *= way == TwoViews ? CurvedShadow(i, world, n) : PointShadow(i, world, n, way == Gathers);
        result += _lights[i].Color.rgb * factor;
    }
    return result;
}

float4 PSLitLoad(Pixel input) : SV_Target
{
    return float4(Lighting(input.world, normalize(input.normal), Loads), 1.0f);
}

float4 PSLitGather(Pixel input) : SV_Target
{
    return float4(Lighting(input.world, normalize(input.normal), Gathers), 1.0f);
}

float4 PSLitCurved(Pixel input) : SV_Target
{
    return float4(Lighting(input.world, normalize(input.normal), TwoViews), 1.0f);
}

float4 PSNormal(Pixel input) : SV_Target
{
    return float4(normalize(input.normal), 1.0f);
}

float3 Deferred(float4 position, uint way)
{
    int3 pixel = int3(position.xy, 0);
    float4 normal = XGTextures[_constants.Normal].Load(pixel);
    if (normal.a == 0.0f)
        return 0.0f;
    float depth = XGTextures[_constants.Depth].Load(pixel).r;
    float2 ndc = float2(position.x * _screen.x * 2.0f - 1.0f, 1.0f - position.y * _screen.y * 2.0f);
    float nearPlane = _eye.w;
    float farPlane = _right.w;
    float z = nearPlane * farPlane / (farPlane - depth * (farPlane - nearPlane));
    float3 world = _eye.xyz + z * (_forward.xyz + ndc.x * _right.xyz + ndc.y * _up.xyz);
    return Lighting(world, normalize(normal.xyz), way);
}

float4 PSDeferredLoad(float4 position : SV_Position) : SV_Target
{
    return float4(Deferred(position, Loads), 1.0f);
}

float4 PSDeferredGather(float4 position : SV_Position) : SV_Target
{
    return float4(Deferred(position, Gathers), 1.0f);
}

float4 PSDeferredCurved(float4 position : SV_Position) : SV_Target
{
    return float4(Deferred(position, TwoViews), 1.0f);
}

void Cull(uint tile, uint index)
{
    Instance instance = LoadInstance(index);
    float3 extent = instance.Scale * instance.Stretch;
    uint base = tile * TileStride + 80;
    for (uint i = 0; i < 6; ++i)
    {
        float4 plane = asfloat(XGBuffers[_constants.Tiles].Load4(base + i * 16));
        if (dot(instance.Center, plane.xyz) + dot(extent, abs(plane.xyz)) + plane.w < 0.0f)
            return;
    }
    uint place;
    XGRWBuffers[_constants.Output].InterlockedAdd(tile * 4, 1, place);
    XGRWBuffers[_constants.Output].Store(256 + (tile * _constants.InstanceCount + place) * 4, index);
}

[numthreads(64, 1, 1)]
void CSReset(uint3 id : SV_DispatchThreadID)
{
    XGRWBuffers[_constants.Output].Store(id.x * 4, 0);
}

[numthreads(64, 1, 1)]
void CSCullTile(uint3 id : SV_DispatchThreadID)
{
    if (id.x < _constants.InstanceCount)
        Cull(_constants.Tile, id.x);
}

[numthreads(64, 1, 1)]
void CSCullAll(uint3 id : SV_DispatchThreadID)
{
    if (id.x < _constants.InstanceCount)
        for (uint tile = 0; tile < _constants.TileCount; ++tile)
            Cull(tile, id.x);
}
