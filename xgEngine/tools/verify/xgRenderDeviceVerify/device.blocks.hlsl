// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// Makes the map of nearest and farthest depths per block of texels that device.soft.hlsl reads (SoftBench.cpp).
#include "buffer.common.hlsli"

[[vk::binding(0, 0)]] Texture2D XGTextures[] : register(t0, space1);

struct BlockConstants
{
    uint Atlas;
    uint Blocks;
    uint Source;
    uint Target;
    int2 Origin;
    uint Size;
    uint FromDepth;
};

[[vk::push_constant]] ConstantBuffer<BlockConstants> _blocks : register(b0);

// One level of a cascade's blocks: x the nearest and y the farthest depth of 4x4 texels, or of 2x2 blocks of the level before.
[numthreads(8, 8, 1)]
void CSSoftBlocks(uint3 id : SV_DispatchThreadID)
{
    if (any(id.xy >= _blocks.Size))
        return;
    float2 depths = float2(1e9f, -1e9f);
    if (_blocks.FromDepth != 0)
    {
        [unroll] for (int i = 0; i < 16; ++i)
        {
            float depth = XGTextures[_blocks.Atlas].Load(int3(_blocks.Origin + int2(id.xy) * 4 + int2(i & 3, i >> 2), 0)).r;
            depths = float2(min(depths.x, depth), max(depths.y, depth));
        }
    }
    else
    {
        [unroll] for (uint i = 0; i < 4; ++i)
        {
            uint2 at = id.xy * 2 + uint2(i & 1, i >> 1);
            float2 below = asfloat(XGRWBuffers[_blocks.Blocks].Load2(_blocks.Source + (at.y * _blocks.Size * 2 + at.x) * 8));
            depths = float2(min(depths.x, below.x), max(depths.y, below.y));
        }
    }
    XGRWBuffers[_blocks.Blocks].Store2(_blocks.Target + (id.y * _blocks.Size + id.x) * 8, asuint(depths));
}
