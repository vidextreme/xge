// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// GPU culling, step 2: one group per page of 64 blocks. Writes the visible slots before each block within the page, and
// the page's visible and hidden totals (step 1 left each block's hidden slots in the block's place).
#include "../include/cull.common.hlsli"

groupshared uint _counts[64];
groupshared uint _hidden[64];

[numthreads(64, 1, 1)]
void CSMain(uint3 id : SV_DispatchThreadID, uint3 group : SV_GroupID, uint index : SV_GroupIndex)
{
    bool used = id.x < XGCullBlocks();
    uint count = 0;
    uint hidden = 0;
    if (used)
    {
        hidden = XGRWBuffers[XGCull.Work].Load(XGCullBlockOffset(id.x));
        uint2 mask = XGRWBuffers[XGCull.Work].Load2(XGCullMaskOffset(id.x));
        count = countbits(mask.x) + countbits(mask.y);
    }
    _counts[index] = count;
    _hidden[index] = hidden;
    GroupMemoryBarrierWithGroupSync();
    uint before = 0;
    for (uint i = 0; i < index; ++i)
        before += _counts[i];
    if (used)
        XGRWBuffers[XGCull.Work].Store(XGCullBlockOffset(id.x), before);
    if (index != 63)
        return;
    for (uint j = 0; j < 63; ++j)
        hidden += _hidden[j];
    XGRWBuffers[XGCull.Work].Store(XGCullPageOffset(group.x), before + count | hidden << 16);
}
