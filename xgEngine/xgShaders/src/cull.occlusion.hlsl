// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// GPU culling, step 1 of a list with occlusion culling, run twice a frame. Early: takes the instances in view that were
// visible last frame (all of them without a history). Late, once those are drawn and the depth pyramid is built: takes the
// instances in view that aren't behind it and weren't drawn early, and remembers for every instance whether it is visible.
// The memory only decides when an instance is drawn: the late step finds whatever the early one missed.
#include "../include/cull.common.hlsli"
#include "../include/occlusion.common.hlsli"

groupshared uint _mask[2];
groupshared uint _hidden;

[numthreads(64, 1, 1)]
void CSMain(uint3 id : SV_DispatchThreadID, uint3 group : SV_GroupID, uint index : SV_GroupIndex)
{
    if (index < 2)
        _mask[index] = 0;
    if (index == 0)
        _hidden = 0;
    GroupMemoryBarrierWithGroupSync();
    if (id.x < XGCull.SlotCount)
    {
        uint instance = XGBuffers[XGCull.Slots].Load(id.x * 4);
        uint base = instance * XGCullInstanceStride;
        bool take = XGCullInView(base);
        if (XGOcclusion.Late == 0)
        {
            if (take && XGOcclusion.TakeAll == 0)
                take = XGBuffers[XGOcclusion.History].Load(instance * 4) == 1;
        }
        else
        {
            bool drawn = take && (XGOcclusion.TakeAll != 0 || XGRWBuffers[XGOcclusion.History].Load(instance * 4) == 1);
            bool hidden = false;
            if (take && (XGBuffers[XGCullInstances()].Load(base + 136) & XGCullNoBounds) == 0)
                hidden = XGHidden(asfloat(XGBuffers[XGCullInstances()].Load3(base + 96)), asfloat(XGBuffers[XGCullInstances()].Load3(base + 112)));
            XGRWBuffers[XGOcclusion.History].Store(instance * 4, take && !hidden ? 1 : 0);
            if (hidden && !drawn)
                InterlockedAdd(_hidden, 1);
            take = take && !hidden && !drawn;
        }
        if (take)
            InterlockedOr(_mask[index >> 5], 1u << (index & 31));
    }
    GroupMemoryBarrierWithGroupSync();
    if (index != 0)
        return;
    XGRWBuffers[XGCull.Work].Store2(XGCullMaskOffset(group.x), uint2(_mask[0], _mask[1]));
    XGRWBuffers[XGCull.Work].Store(XGCullBlockOffset(group.x), _hidden);
}
