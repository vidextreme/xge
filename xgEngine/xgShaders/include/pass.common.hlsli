// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// The contract of fullscreen pass shaders (//@pass fullscreen; xgRenderPass.h): one triangle from XGFullscreenVS,
// a PSMain that returns linear colour (the target is sRGB), and 128 bytes of push constants. XGInputs holds the
// bindless indices of the textures the pass reads (XG_RenderCommandApi::TextureIndex), XGParams whatever the feature
// pushes after them. Colour textures hold sRGB-encoded values: XGSampleInput and XGLoadInput decode them.
#ifndef XG_PASS_COMMON_HLSLI
#define XG_PASS_COMMON_HLSLI

struct XGPassConstants
{
    uint4 XGInputs;
    float4 XGParams[7];
};

[[vk::push_constant]] ConstantBuffer<XGPassConstants> XGPassData : register(b0);

[[vk::binding(0, 0)]] Texture2D XGTextures[] : register(t0, space1);
[[vk::binding(1, 0)]] SamplerState XGSamplers[2] : register(s0, space1);

#define XGInputs XGPassData.XGInputs
#define XGParams XGPassData.XGParams

struct XGFullscreenOutput
{
    float4 pos : SV_POSITION;
    [[vk::location(0)]] float2 uv : TEXCOORD0;
};

XGFullscreenOutput XGFullscreenVS(uint id : SV_VertexID)
{
    XGFullscreenOutput output;
    output.uv = float2((id << 1) & 2, id & 2);
    output.pos = float4(output.uv * float2(2.0f, -2.0f) + float2(-1.0f, 1.0f), 0.0f, 1.0f);
    return output;
}

float3 XGToLinear(float3 c)
{
    return select(c <= 0.04045f, c / 12.92f, pow((c + 0.055f) / 1.055f, 2.4f));
}

float3 XGToSrgb(float3 c)
{
    return select(c <= 0.0031308f, c * 12.92f, 1.055f * pow(c, 1.0f / 2.4f) - 0.055f);
}

uint XGInputIndex(uint slot)
{
    return slot == 0 ? XGInputs.x : slot == 1 ? XGInputs.y : slot == 2 ? XGInputs.z : XGInputs.w;
}

// Input slot (0..3) at uv, bilinear and clamped, as linear colour.
float4 XGSampleInput(uint slot, float2 uv)
{
    float4 texel = XGTextures[NonUniformResourceIndex(XGInputIndex(slot))].SampleLevel(XGSamplers[0], uv, 0.0f);
    return float4(XGToLinear(texel.rgb), texel.a);
}

// Input slot (0..3) at a pixel, as linear colour.
float4 XGLoadInput(uint slot, int2 pixel)
{
    float4 texel = XGTextures[NonUniformResourceIndex(XGInputIndex(slot))].Load(int3(pixel, 0));
    return float4(XGToLinear(texel.rgb), texel.a);
}

#endif
