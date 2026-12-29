// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// The texture density debug view mode (RenderViewDebugMode::TextureDensity): every scene and material draw with the lit
// vertex layout and draw constants (scene.lit.hlsl), showing the density grid (texture 0 of the material constants) by the
// mesh's texture coordinates. One grid is as large as 1024 texels of the material's own texture (texture 1), so a cell
// is 128 of them; without a texture of its own it covers the coordinates' 0..1 square. Lightly shaded to show the shapes,
// and sampled with the anisotropic sampler to stay readable at grazing angles.

#include "../include/draw.common.hlsli"

[[vk::binding(0, 1)]] cbuffer XGMaterial : register(b1)
{
    float4 Params[4];
    uint4 XGTextureIndices;
};

[[vk::binding(0, 0)]] Texture2D XGTextures[] : register(t0, space1);
[[vk::binding(1, 0)]] SamplerState XGSamplers[3] : register(s0, space1);

static const float GridTexels = 1024.0f;
// Smaller textures are plain colours, like the renderer's white.
static const float SmallestTexture = 8.0f;

struct VSInput
{
    [[vk::location(0)]] float3 pos    : POSITION;
    [[vk::location(1)]] float3 normal : NORMAL;
    [[vk::location(3)]] float2 uv     : TEXCOORD0;
    uint instance : SV_InstanceID;
};

struct PSInput
{
    float4 pos : SV_POSITION;
    [[vk::location(0)]] float3 normal : NORMAL;
    [[vk::location(1)]] float2 uv     : TEXCOORD0;
};

PSInput VSMain(VSInput input)
{
    PSInput output;
    XGDrawTransform transform = XGLoadTransform(input.instance);
    output.pos = XGClipPosition(XGTransformPoint(transform, input.pos));
    output.normal = XGTransformVector(transform, input.normal);
    output.uv = input.uv;
    return output;
}

float4 PSMain(PSInput input) : SV_Target
{
    float2 size;
    XGTextures[XGTextureIndices.y].GetDimensions(size.x, size.y);
    float2 scale = max(size.x, size.y) < SmallestTexture ? 1.0f : size / GridTexels;
    float3 grid = XGTextures[XGTextureIndices.x].Sample(XGSamplers[2], input.uv * scale).rgb;
    float light = 0.7f + 0.3f * saturate(dot(normalize(input.normal), normalize(float3(-0.4f, 0.8f, -0.45f))));
    return float4(grid * light, 1.0f);
}
