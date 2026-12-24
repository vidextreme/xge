// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// GPU culling, step 1: tests every slot's instance against the view and writes one visible bit per slot. An instance is
// out when its world bounds lie behind one frustum plane or it has one of the view's skipped flags.
#include "../include/cull.common.hlsli"

groupshared uint _mask[2];

bool Visible(uint slot)
{
    uint base = XGBuffers[XGCull.Slots].Load(slot * 4) * XGCullInstanceStride;
    uint flags = XGBuffers[XGCull.Instances].Load(base + 136);
    if ((flags & XGCull.SkipFlags) != 0)
        return false;
    if ((flags & XGCullNoBounds) != 0)
        return true;
    float3 low = asfloat(XGBuffers[XGCull.Instances].Load3(base + 96));
    float3 high = asfloat(XGBuffers[XGCull.Instances].Load3(base + 112));
    float3 center = (low + high) * 0.5f;
    float3 extent = (high - low) * 0.5f;
    for (uint i = 0; i < 6; ++i)
    {
        float4 plane = XGCull.Planes[i];
        float reach = dot(extent, abs(plane.xyz));
        float rounding = (dot(abs(center), abs(plane.xyz)) + reach + abs(plane.w)) * 1e-5f;
        if (dot(center, plane.xyz) + plane.w + reach < -rounding)
            return false;
    }
    return true;
}

[numthreads(64, 1, 1)]
void CSMain(uint3 id : SV_DispatchThreadID, uint3 group : SV_GroupID, uint index : SV_GroupIndex)
{
    if (index < 2)
        _mask[index] = 0;
    GroupMemoryBarrierWithGroupSync();
    if (id.x < XGCull.SlotCount && Visible(id.x))
        InterlockedOr(_mask[index >> 5], 1u << (index & 31));
    GroupMemoryBarrierWithGroupSync();
    if (index == 0)
        XGRWBuffers[XGCull.Work].Store2(XGCullMaskOffset(group.x), uint2(_mask[0], _mask[1]));
}
