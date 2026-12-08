// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// Imported meshes in render views (xg::shaders::SceneLitVertex, the .xdv vertex layout): texture times vertex color,
// lit by a fixed directional light plus ambient. Colors are linear (render views write through an sRGB target).
// The draw constants' Texture is the bindless texture index.

#include "../include/draw.common.hlsli"

struct VSInput
{
    [[vk::location(0)]] float3 pos     : POSITION;
    [[vk::location(1)]] float3 normal  : NORMAL;
    [[vk::location(2)]] float4 tangent : TANGENT;
    [[vk::location(3)]] float2 uv      : TEXCOORD0;
    [[vk::location(4)]] float4 col     : COLOR0;
    uint instance : SV_InstanceID;
};

struct PSInput
{
    float4 pos : SV_POSITION;
    [[vk::location(0)]] float3 normal : NORMAL;
    [[vk::location(1)]] float2 uv     : TEXCOORD0;
    [[vk::location(2)]] float4 col    : COLOR0;
};

float3 ToLinear(float3 c)
{
    return select(c <= 0.04045f, c / 12.92f, pow((c + 0.055f) / 1.055f, 2.4f));
}

PSInput VSMain(VSInput input)
{
    PSInput output;
    XGDrawTransform transform = XGLoadTransform(input.instance);
    output.pos = XGClipPosition(XGTransformPoint(transform, input.pos));
    output.normal = XGTransformVector(transform, input.normal);
    output.uv = input.uv;
    output.col = float4(ToLinear(input.col.rgb), input.col.a);
    return output;
}

[[vk::binding(0, 0)]] Texture2D XGTextures[] : register(t0, space1);
[[vk::binding(1, 0)]] SamplerState XGSamplers[2] : register(s0, space1);
#define Texture0 XGTextures[XGDraw.Texture]
#define Sampler0 XGSamplers[1]

float4 PSMain(PSInput input) : SV_Target
{
    float3 n = normalize(input.normal);
    float3 l = normalize(float3(-0.4f, 0.8f, -0.45f));
    float light = 0.3f + 0.7f * saturate(dot(n, l));
    float4 albedo = Texture0.Sample(Sampler0, input.uv) * input.col;
    return float4(albedo.rgb * light, albedo.a);
}
