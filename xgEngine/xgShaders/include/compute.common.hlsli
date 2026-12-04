// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// The contract of compute pass shaders (//@pass compute; xgRenderPass.h): a CSMain with [numthreads], the same 128 bytes
// of push constants as fullscreen pass shaders (pass.common.hlsli), and the storage images the pass writes. A feature
// puts the indices it needs in XGInputs: XG_RenderCommandApi::TextureIndex for textures it reads (XGLoadInput,
// XGSampleInput) and StorageIndex for textures it writes (XGStoreOutput, XGOutputSize). Like inputs, an output index with
// XGLinearInput set is a float texture written as it is; the others hold sRGB-encoded colour, which XGStoreOutput
// encodes. Storage writes have no blending: a pass that keeps the old contents reads them with XGLoadOutput.
#ifndef XG_COMPUTE_COMMON_HLSLI
#define XG_COMPUTE_COMMON_HLSLI

#include "pass.common.hlsli"

[[vk::binding(2, 0)]] RWTexture2D<float4> XGStorage[] : register(u0, space2);

// The size in pixels of the texture written through slot (0..3).
uint2 XGOutputSize(uint slot)
{
    uint width;
    uint height;
    XGStorage[NonUniformResourceIndex(XGInputIndex(slot))].GetDimensions(width, height);
    return uint2(width, height);
}

// The linear colour at a pixel of the texture written through slot (0..3).
float4 XGLoadOutput(uint slot, int2 pixel)
{
    float4 texel = XGStorage[NonUniformResourceIndex(XGInputIndex(slot))][pixel];
    return XGInputIsLinear(slot) ? texel : float4(XGToLinear(saturate(texel.rgb)), texel.a);
}

// Writes linear colour to a pixel of the texture written through slot (0..3).
void XGStoreOutput(uint slot, int2 pixel, float4 color)
{
    XGStorage[NonUniformResourceIndex(XGInputIndex(slot))][pixel] = XGInputIsLinear(slot) ? color : float4(XGToSrgb(saturate(color.rgb)), saturate(color.a));
}

#endif
