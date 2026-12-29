// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// Measures texture density for Renderer::GetRenderViewDensity: every scene draw with the lit vertex layout and draw
// constants (scene.lit.hlsl) into a float target. x: the draw's slot in the scene's list + 1 (0: not known), y: texels of
// the material's first texture (texture 0 of the material constants) per metre of surface, z: depth, w: clip space w.

#include "../include/draw.common.hlsli"

[[vk::binding(0, 1)]] cbuffer XGMaterial : register(b1)
{
    float4 Params[4];
    uint4 XGTextureIndices;
};

[[vk::binding(0, 0)]] Texture2D XGTextures[] : register(t0, space1);

struct VSInput
{
    [[vk::location(0)]] float3 pos : POSITION;
    [[vk::location(3)]] float2 uv  : TEXCOORD0;
    uint instance : SV_InstanceID;
};

struct PSInput
{
    float4 pos : SV_POSITION;
    [[vk::location(0)]] float3 world : TEXCOORD0;
    [[vk::location(1)]] float2 uv    : TEXCOORD1;
    [[vk::location(2)]] float depth  : TEXCOORD2;
    [[vk::location(3)]] nointerpolation uint slot : TEXCOORD3;
};

PSInput VSMain(VSInput input)
{
    PSInput output;
    XGDrawTransform transform = XGLoadTransform(input.instance);
    output.world = XGTransformPoint(transform, input.pos);
    output.pos = XGClipPosition(output.world);
    output.uv = input.uv;
    output.depth = output.pos.w;
    output.slot = XGDraw.InstanceBuffer == XGDirectDraw ? 0 : XGBuffers[XGDraw.ListBuffer].Load(XGDraw.ListOffset + input.instance * 4) + 1;
    return output;
}

float4 PSMain(PSInput input) : SV_Target
{
    float2 size;
    XGTextures[XGTextureIndices.x].GetDimensions(size.x, size.y);
    float2 texel = input.uv * size;
    float2 tx = ddx(texel);
    float2 ty = ddy(texel);
    float surface = length(cross(ddx(input.world), ddy(input.world)));
    float density = surface > 0.0f ? sqrt(abs(tx.x * ty.y - tx.y * ty.x) / surface) : 0.0f;
    return float4((float)input.slot, density, input.pos.z, input.depth);
}
