// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// GPU culling, step 3: writes the visible instances of every bin next to each other, in list order, and each bin's draw
// arguments (rhi::DrawIndexedArguments), then the list's hidden slots. One thread per slot or bin, whichever are more.
#include "../include/cull.common.hlsli"

uint2 MaskOf(uint slot)
{
    return XGRWBuffers[XGCull.Work].Load2(XGCullMaskOffset(slot / XGCullBlock));
}

// The visible slots before slot (which may be SlotCount).
uint VisibleBefore(uint slot)
{
    uint block = slot / XGCullBlock;
    uint page = block / 64;
    uint count = 0;
    for (uint i = 0; i < page; ++i)
        count += XGRWBuffers[XGCull.Work].Load(XGCullPageOffset(i)) & 0xFFFF;
    if (block >= XGCullBlocks())
    {
        if (block % 64 != 0)
            count += XGRWBuffers[XGCull.Work].Load(XGCullPageOffset(page)) & 0xFFFF;
        return count;
    }
    count += XGRWBuffers[XGCull.Work].Load(XGCullBlockOffset(block));
    uint2 mask = MaskOf(slot);
    uint bit = slot % XGCullBlock;
    uint low = bit >= 32 ? 0xFFFFFFFFu : (1u << bit) - 1;
    uint high = bit > 32 ? (1u << (bit - 32)) - 1 : 0;
    return count + countbits(mask.x & low) + countbits(mask.y & high);
}

[numthreads(64, 1, 1)]
void CSMain(uint3 id : SV_DispatchThreadID)
{
    uint slot = id.x;
    if (slot < XGCull.SlotCount)
    {
        uint2 mask = MaskOf(slot);
        uint bit = slot % XGCullBlock;
        if (((bit < 32 ? mask.x >> bit : mask.y >> (bit - 32)) & 1) != 0)
        {
            uint instance = XGBuffers[XGCull.Slots].Load(slot * 4);
            uint bin = XGBuffers[XGCullInstances()].Load(instance * XGCullInstanceStride + 140);
            uint first = XGBuffers[XGCull.Bins].Load(bin * XGCullBinStride);
            uint place = first + VisibleBefore(slot) - VisibleBefore(first);
            XGRWBuffers[XGCull.Work].Store(place * 4, instance);
        }
    }
    if (id.x < XGCull.BinCount)
    {
        uint3 bin = XGBuffers[XGCull.Bins].Load3(id.x * XGCullBinStride);
        uint visible = VisibleBefore(bin.x + bin.y) - VisibleBefore(bin.x);
        XGRWBuffers[XGCull.Arguments].Store4(id.x * XGCullArgumentStride, uint4(bin.z, visible, 0, 0));
        XGRWBuffers[XGCull.Arguments].Store(id.x * XGCullArgumentStride + 16, 0);
    }
    if (id.x == 0)
    {
        uint hidden = 0;
        for (uint page = 0; page < (XGCullBlocks() + 63) / 64; ++page)
            hidden += XGRWBuffers[XGCull.Work].Load(XGCullPageOffset(page)) >> 16;
        XGRWBuffers[XGCull.Arguments].Store(XGCull.BinCount * XGCullArgumentStride, hidden);
    }
}
