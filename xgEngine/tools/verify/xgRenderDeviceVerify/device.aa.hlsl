// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// The anti-aliasing benchmark (AntiAliasingBench.cpp): a scene of thin and slanted things on a patterned ground, its mean over
// many samples.
#include "buffer.common.hlsli"

[[vk::binding(0, 0)]] Texture2D XGTextures[] : register(t0, space1);
[[vk::binding(1, 0)]] SamplerState XGSamplers[2] : register(s0, space1);

struct Constants
{
    row_major float4x4 ViewProjection;
    uint Instances;
    uint List;
    uint ListOffset;
    // 1: alpha is 1 everywhere, not only on the ground.
    uint Opaque;
};

[[vk::push_constant]] ConstantBuffer<Constants> _constants : register(b0);

[[vk::binding(1, 1)]] cbuffer Frame : register(b2)
{
    uint4 _inputs;
    float4 _metrics;
    // 1 / the samples.
    float4 _params;
};

struct Vertex
{
    [[vk::location(0)]] float3 position : POSITION;
    [[vk::location(1)]] float3 normal : NORMAL;
    uint instance : SV_InstanceID;
};

struct Pixel
{
    float4 position : SV_Position;
    [[vk::location(0)]] float3 world : TEXCOORD0;
    [[vk::location(1)]] float3 normal : TEXCOORD1;
    [[vk::location(2)]] float3 color : TEXCOORD2;
    [[vk::location(3)]] float ground : TEXCOORD3;
};

// An instance: the center, its turn around Y, the half size, and its brightness (negative: the ground).
Pixel VSAaScene(Vertex input)
{
    uint index = XGBuffers[_constants.List].Load((_constants.ListOffset + input.instance) * 4);
    float4 center = asfloat(XGBuffers[_constants.Instances].Load4(index * 32));
    float4 extent = asfloat(XGBuffers[_constants.Instances].Load4(index * 32 + 16));
    float s = sin(center.w);
    float c = cos(center.w);
    float3 local = input.position * extent.xyz;
    Pixel output;
    output.world = center.xyz + float3(c * local.x + s * local.z, local.y, c * local.z - s * local.x);
    output.normal = float3(c * input.normal.x + s * input.normal.z, input.normal.y, c * input.normal.z - s * input.normal.x);
    output.position = mul(float4(output.world, 1.0f), _constants.ViewProjection);
    output.ground = extent.w < 0.0f ? 1.0f : 0.0f;
    output.color = abs(extent.w) * lerp(float3(1.0f, 1.0f, 1.0f), 0.5f + 0.5f * cos(float3(0.0f, 2.1f, 4.2f) + index * 1.7f), extent.w < 0.0f ? 0.0f : 0.5f);
    return output;
}

// A square wave averaged over width: what a texture with mips gives.
float Stripes(float x, float width)
{
    float w = max(width, 1e-4f);
    float a = x - 0.5f * w;
    float b = x + 0.5f * w;
    return ((floor(b) * 0.5f + min(frac(b), 0.5f)) - (floor(a) * 0.5f + min(frac(a), 0.5f))) / w;
}

float4 PSAaScene(Pixel input) : SV_Target
{
    float3 n = normalize(input.normal);
    float3 light = 0.18f + 0.1f * n.y + 0.75f * saturate(dot(n, normalize(float3(-0.45f, 0.72f, -0.53f))));
    float3 color = input.color;
    [branch] if (input.ground > 0.5f)
    {
        float2 at = input.world.xz * 3.0f;
        float2 width = fwidth(at);
        float a = Stripes(at.x, width.x);
        float b = Stripes(at.y, width.y);
        color *= 0.35f + 0.65f * (a * b + (1.0f - a) * (1.0f - b));
    }
    return float4(saturate(color * light), _constants.Opaque != 0 ? 1.0f : input.ground);
}

float4 VSAaScreen(uint id : SV_VertexID) : SV_Position
{
    float2 uv = float2((id << 1) & 2, id & 2);
    return float4(uv * float2(2.0f, -2.0f) + float2(-1.0f, 1.0f), 0.0f, 1.0f);
}

float4 Load(uint input, int2 pixel)
{
    return XGTextures[_inputs[input]].Load(int3(clamp(pixel, int2(0, 0), int2(_metrics.zw) - 1), 0));
}

float3 Decode(float3 color)
{
    return select(color <= 0.04045f, color / 12.92f, pow((color + 0.055f) / 1.055f, 2.4f));
}

float4 PSAaAdd(float4 position : SV_Position) : SV_Target
{
    return Load(0, int2(position.xy));
}

float4 PSAaMean(float4 position : SV_Position) : SV_Target
{
    return Load(0, int2(position.xy)) * _params.x;
}

float4 PSAaShow(float4 position : SV_Position) : SV_Target
{
    return float4((Load(0, int2(position.xy))).rgb, 1.0f);
}
