// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// UI geometry (xg::UIVertex): projection in push/root constants, one texture per draw. On Vulkan the texture is a
// bindless index pushed after the projection, sampled with the clamp sampler.

struct UIConstants
{
    float4x4 ProjectionMatrix;
#ifdef __spirv__
    uint Texture;
    uint3 Padding;
#endif
};

[[vk::push_constant]] ConstantBuffer<UIConstants> _constants : register(b0);

struct VSInput
{
    [[vk::location(0)]] float2 pos : POSITION;
    [[vk::location(1)]] float2 uv  : TEXCOORD0;
    [[vk::location(2)]] float4 col : COLOR0;
};

struct PSInput
{
    float4 pos : SV_POSITION;
    [[vk::location(0)]] float4 col : COLOR0;
    [[vk::location(1)]] float2 uv  : TEXCOORD0;
};

PSInput VSMain(VSInput input)
{
    PSInput output;
    output.pos = mul(_constants.ProjectionMatrix, float4(input.pos.xy, 0.0f, 1.0f));
    output.col = input.col;
    output.uv = input.uv;
    return output;
}

#ifdef __spirv__
[[vk::binding(0, 0)]] Texture2D XGTextures[];
[[vk::binding(1, 0)]] SamplerState XGSamplers[2];
#define Texture0 XGTextures[_constants.Texture]
#define Sampler0 XGSamplers[0]
#else
Texture2D Texture0 : register(t0);
SamplerState Sampler0 : register(s0);
#endif

float4 PSMain(PSInput input) : SV_Target
{
    return input.col * Texture0.Sample(Sampler0, input.uv);
}
