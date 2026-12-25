// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// The sun shadow benchmark of xgRenderDeviceVerify (SunBench.cpp): casters into maps whose texels lie on a grid fixed to the
// sun's axes, and a forward pass that reads one map or four. A map wraps around, so it can be scrolled: texel t of the grid
// is stored at t modulo the map's size.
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
    float DepthScale;
    int2 Origin;
    int Size;
    int Reach;
};

[[vk::binding(1, 1)]] cbuffer Frame : register(b2)
{
    float4 _eye;
    float4 _right;
    float4 _up;
    float4 _direction;
    Split _splits[4];
};

struct Vertex
{
    [[vk::location(0)]] float3 position : POSITION;
    [[vk::location(1)]] float3 normal : NORMAL;
    uint instance : SV_InstanceID;
};

float3 World(Vertex input)
{
    uint index = XGBuffers[_constants.List].Load((_constants.ListOffset + input.instance) * 4);
    float3 center = asfloat(XGBuffers[_constants.Instances].Load3(index * 32));
    float3 extent = asfloat(XGBuffers[_constants.Instances].Load3(index * 32 + 16));
    return center + input.position * extent;
}

// Casters nearer to the sun than the map are flattened onto its near side.
float4 VSSunCaster(Vertex input) : SV_Position
{
    float4 position = mul(float4(World(input), 1.0f), _constants.ViewProjection);
    position.z = max(position.z, 0.0f);
    return position;
}

struct Pixel
{
    float4 position : SV_Position;
    [[vk::location(0)]] float3 world : TEXCOORD0;
    [[vk::location(1)]] float3 normal : TEXCOORD1;
};

Pixel VSSunScene(Vertex input)
{
    Pixel output;
    output.world = World(input);
    output.normal = input.normal;
    output.position = mul(float4(output.world, 1.0f), _constants.ViewProjection);
    return output;
}

float Read(uint index, float3 world, float3 n, int reach)
{
    Split split = _splits[index];
    float3 p = world + n * (split.Texel * (reach + 0.5f));
    int2 texel = int2(floor(float2(dot(p, _right.xyz), -dot(p, _up.xyz)) / split.Texel));
    float depth = (dot(p, _direction.xyz) - split.DepthStart) * split.DepthScale;
    float lit = 0.0f;
    [loop] for (int y = -reach; y <= reach; ++y)
        [loop] for (int x = -reach; x <= reach; ++x)
            lit += step(depth, XGTextures[_constants.Atlas].Load(int3(split.Origin + ((texel + int2(x, y)) & (split.Size - 1)), 0)).r);
    return lit / float((2 * reach + 1) * (2 * reach + 1));
}

float Read3(uint index, float3 world, float3 n)
{
    Split split = _splits[index];
    float3 p = world + n * (split.Texel * 1.5f);
    int2 texel = int2(floor(float2(dot(p, _right.xyz), -dot(p, _up.xyz)) / split.Texel));
    float depth = (dot(p, _direction.xyz) - split.DepthStart) * split.DepthScale;
    float lit = 0.0f;
    [unroll] for (int y = -1; y <= 1; ++y)
        [unroll] for (int x = -1; x <= 1; ++x)
            lit += step(depth, XGTextures[_constants.Atlas].Load(int3(split.Origin + ((texel + int2(x, y)) & (split.Size - 1)), 0)).r);
    return lit / 9.0f;
}

static const uint One = 0;
static const uint Splits = 1;
static const uint Faded = 2;
static const uint Even = 3;

float4 Shade(Pixel input, uint way)
{
    float3 n = normalize(input.normal);
    float facing = -dot(n, _direction.xyz);
    float distance = length(input.world - _eye.xyz);
    float shadow = facing > 0.0f ? 1.0f : 0.0f;
    [branch] if (facing > 0.0f && distance < _splits[way == One ? 0 : 3].Far)
    {
        if (way == One)
            shadow = Read3(0, input.world, n);
        else
        {
            uint index = distance < _splits[0].Far ? 0 : distance < _splits[1].Far ? 1 : distance < _splits[2].Far ? 2 : 3;
            shadow = way == Even ? Read(index, input.world, n, _splits[index].Reach) : Read3(index, input.world, n);
            float next = saturate((distance / _splits[index].Far - 0.9f) * 10.0f);
            [branch] if (way != Splits && next > 0.0f)
            {
                float other = 1.0f;
                [branch] if (index < 3)
                    other = way == Even ? Read(index + 1, input.world, n, _splits[index + 1].Reach) : Read3(index + 1, input.world, n);
                shadow = lerp(shadow, other, next);
            }
        }
    }
    float3 color = float3(0.55f, 0.6f, 0.65f) * (0.25f + 0.1f * n.y) + float3(0.6f, 0.55f, 0.45f) * (saturate(facing) * shadow);
    return float4(sqrt(color), shadow);
}

float4 PSSunNone(Pixel input) : SV_Target
{
    float3 n = normalize(input.normal);
    float facing = saturate(-dot(n, _direction.xyz));
    return float4(sqrt(float3(0.55f, 0.6f, 0.65f) * (0.25f + 0.1f * n.y) + float3(0.6f, 0.55f, 0.45f) * facing), 1.0f);
}

float4 PSSunOne(Pixel input) : SV_Target { return Shade(input, One); }
float4 PSSunSplits(Pixel input) : SV_Target { return Shade(input, Splits); }
float4 PSSunFaded(Pixel input) : SV_Target { return Shade(input, Faded); }
float4 PSSunEven(Pixel input) : SV_Target { return Shade(input, Even); }
