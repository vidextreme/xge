// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// GPU culling, step 1 of a list with occlusion culling, run twice a frame. Early: takes the instances in view that were
// visible last frame (all of them without a history). Late, once those are drawn and the depth pyramid is built: takes the
// instances in view that aren't behind it and weren't drawn early, and remembers for every instance whether it is visible.
// The memory only decides when an instance is drawn: the late step finds whatever the early one missed.
#include "../include/cull.common.hlsli"

// xg::shaders::OcclusionConstants. History: one uint per instance, 1 when it was visible. Pyramid: floats, level by level
// from Levels bytes; a texel of level L holds the farthest depth of 2^(L+1) pixels squared.
struct XGOcclusionConstants
{
    float4 ViewProjection[4];
    uint History;
    uint Pyramid;
    uint Late;
    uint TakeAll;
    uint Width;
    uint Height;
    uint LevelCount;
    uint Reserved;
    uint4 Levels[4];
};

[[vk::binding(0, 1)]] ConstantBuffer<XGOcclusionConstants> XGOcclusion : register(b1);

groupshared uint _mask[2];
groupshared uint _hidden;

// Nothing of the world box can pass the depth test against the pyramid's depths. Boxes that reach the near plane never are.
bool Hidden(float3 low, float3 high)
{
    float2 from = 1e30f;
    float2 to = -1e30f;
    float nearest = 1e30f;
    for (uint corner = 0; corner < 8; ++corner)
    {
        float4 p = float4((corner & 1) != 0 ? high.x : low.x, (corner & 2) != 0 ? high.y : low.y, (corner & 4) != 0 ? high.z : low.z, 1.0f);
        float4 clip = p.x * XGOcclusion.ViewProjection[0] + p.y * XGOcclusion.ViewProjection[1] + p.z * XGOcclusion.ViewProjection[2] + XGOcclusion.ViewProjection[3];
        if (clip.w <= 0.0f || clip.z <= 0.0f)
            return false;
        float size = abs(p.x * XGOcclusion.ViewProjection[0].z) + abs(p.y * XGOcclusion.ViewProjection[1].z) + abs(p.z * XGOcclusion.ViewProjection[2].z)
            + abs(XGOcclusion.ViewProjection[3].z);
        float2 place = float2(clip.x, -clip.y) / clip.w;
        from = min(from, place);
        to = max(to, place);
        nearest = min(nearest, (clip.z - size * 1e-6f) / clip.w);
    }
    float2 view = float2(XGOcclusion.Width, XGOcclusion.Height);
    uint2 first = uint2(clamp(floor((from * 0.5f + 0.5f) * view) - 1.0f, 0.0f, view - 1.0f));
    uint2 last = uint2(clamp(floor((to * 0.5f + 0.5f) * view) + 1.0f, 0.0f, view - 1.0f));
    uint span = max(last.x - first.x, last.y - first.y);
    uint shift = span <= 4 ? 1 : firstbithigh(span - 1);
    shift = min(shift, XGOcclusion.LevelCount);
    uint offset = XGOcclusion.Levels[(shift - 1) / 4][(shift - 1) % 4];
    uint rowTexels = (XGOcclusion.Width + (1u << shift) - 1) >> shift;
    first >>= shift;
    last >>= shift;
    float farthest = 0.0f;
    for (uint y = first.y; y <= last.y; ++y)
        for (uint x = first.x; x <= last.x; ++x)
            farthest = max(farthest, asfloat(XGBuffers[XGOcclusion.Pyramid].Load(offset + (y * rowTexels + x) * 4)));
    return nearest > farthest;
}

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
            if (take && (XGBuffers[XGCull.Instances].Load(base + 136) & XGCullNoBounds) == 0)
                hidden = Hidden(asfloat(XGBuffers[XGCull.Instances].Load3(base + 96)), asfloat(XGBuffers[XGCull.Instances].Load3(base + 112)));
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
