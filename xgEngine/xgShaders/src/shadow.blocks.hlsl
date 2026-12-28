// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// Makes the map of nearest and farthest depths per block of shadow map texels that softshadow.common.hlsli reads (O-PCF): blocks of
// 4, 8, 16, 32 and 64 texels over the whole texture, one level after the other. Only blocks of the parts that were drawn again.
#include "../include/buffer.common.hlsli"

// xg::shaders::ShadowBlocksConstants.
struct XGShadowBlocksConstants
{
    uint Map;
    uint Blocks;
    // Byte offsets of the level before (not for the first) and of this one, whose rows are Row blocks wide.
    uint Source;
    uint Target;
    uint2 Origin;
    uint2 Size;
    uint Row;
    uint FromDepth;
};

[[vk::push_constant]] ConstantBuffer<XGShadowBlocksConstants> _blocks : register(b0);
[[vk::binding(0, 0)]] Texture2D XGTextures[] : register(t0, space1);

[numthreads(8, 8, 1)]
void CSMain(uint3 id : SV_DispatchThreadID)
{
    if (any(id.xy >= _blocks.Size))
        return;
    uint2 block = _blocks.Origin + id.xy;
    float2 depths = float2(1e9f, -1e9f);
    if (_blocks.FromDepth != 0)
    {
        [unroll] for (uint i = 0; i < 16; ++i)
        {
            float depth = XGTextures[_blocks.Map].Load(int3(block * 4 + uint2(i & 3, i >> 2), 0)).r;
            depths = float2(min(depths.x, depth), max(depths.y, depth));
        }
    }
    else
    {
        [unroll] for (uint i = 0; i < 4; ++i)
        {
            uint2 at = block * 2 + uint2(i & 1, i >> 1);
            float2 below = asfloat(XGRWBuffers[_blocks.Blocks].Load2(_blocks.Source + (at.y * _blocks.Row * 2 + at.x) * 8));
            depths = float2(min(depths.x, below.x), max(depths.y, below.y));
        }
    }
    XGRWBuffers[_blocks.Blocks].Store2(_blocks.Target + (block.y * _blocks.Row + block.x) * 8, asuint(depths));
}
