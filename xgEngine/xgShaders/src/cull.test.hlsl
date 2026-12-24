// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// GPU culling, step 1: tests every slot's instance against the view and writes one visible bit per slot. An instance is
// out when its world bounds lie behind one frustum plane or it has one of the view's skipped flags.
#include "../include/cull.common.hlsli"

groupshared uint _mask[2];

[numthreads(64, 1, 1)]
void CSMain(uint3 id : SV_DispatchThreadID, uint3 group : SV_GroupID, uint index : SV_GroupIndex)
{
    if (index < 2)
        _mask[index] = 0;
    GroupMemoryBarrierWithGroupSync();
    if (id.x < XGCull.SlotCount && XGCullInView(XGBuffers[XGCull.Slots].Load(id.x * 4) * XGCullInstanceStride))
        InterlockedOr(_mask[index >> 5], 1u << (index & 31));
    GroupMemoryBarrierWithGroupSync();
    if (index != 0)
        return;
    XGRWBuffers[XGCull.Work].Store2(XGCullMaskOffset(group.x), uint2(_mask[0], _mask[1]));
    XGRWBuffers[XGCull.Work].Store(XGCullBlockOffset(group.x), 0);
}
