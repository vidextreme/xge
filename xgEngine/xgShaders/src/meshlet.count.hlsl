// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// Meshlet culling, step 2 (one group per page of 64 blocks): replaces each block's triangle counts with those before it in
// its page, and writes the page's totals.
#include "../include/meshlet.common.hlsli"

groupshared uint2 _counts[64];

[numthreads(64, 1, 1)]
void CSMain(uint3 id : SV_DispatchThreadID, uint3 group : SV_GroupID, uint index : SV_GroupIndex)
{
    bool used = id.x < XGCull.SlotCount;
    uint2 count = used ? XGRWBuffers[XGCull.Work].Load2(XGMeshletBlockOffset(id.x)) : uint2(0, 0);
    _counts[index] = count;
    GroupMemoryBarrierWithGroupSync();
    uint2 before = uint2(0, 0);
    for (uint i = 0; i < index; ++i)
        before += _counts[i];
    if (used)
        XGRWBuffers[XGCull.Work].Store2(XGMeshletBlockOffset(id.x), before);
    if (index == 63)
        XGRWBuffers[XGCull.Work].Store2(XGMeshletPageOffset(group.x), before + count);
}
