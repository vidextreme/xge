// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// Meshlet culling, step 1 (one group per block of clusters): writes the triangles of every cluster to draw now. Early: those
// in view that were visible last frame. Late: those in view that aren't behind the depth pyramid and weren't drawn early; it
// remembers for every cluster whether it is visible, which only decides when it is drawn next frame.
#include "../include/meshlet.common.hlsli"

groupshared uint _draw;
groupshared uint _inView;

// A cluster's bounding sphere in the world, its radius rounded up. Works with any scale and shear.
float4 WorldSphere(uint base, float4 sphere)
{
    float4 x = asfloat(XGBuffers[XGCull.Instances].Load4(base));
    float4 y = asfloat(XGBuffers[XGCull.Instances].Load4(base + 16));
    float4 z = asfloat(XGBuffers[XGCull.Instances].Load4(base + 32));
    float3 center = sphere.x * x.xyz + sphere.y * y.xyz + sphere.z * z.xyz + float3(x.w, y.w, z.w);
    float3 across = abs(float3(dot(x.xyz, y.xyz), dot(y.xyz, z.xyz), dot(z.xyz, x.xyz)));
    float3 scale = float3(dot(x.xyz, x.xyz) + across.x + across.z, dot(y.xyz, y.xyz) + across.x + across.y, dot(z.xyz, z.xyz) + across.y + across.z);
    return float4(center, sphere.w * sqrt(max(scale.x, max(scale.y, scale.z))) * 1.0001f);
}

bool InView(float4 sphere)
{
    for (uint i = 0; i < 6; ++i)
    {
        float4 plane = XGCull.Planes[i];
        float reach = sphere.w * length(plane.xyz);
        float rounding = (dot(abs(sphere.xyz), abs(plane.xyz)) + reach + abs(plane.w)) * 1e-5f;
        if (dot(sphere.xyz, plane.xyz) + plane.w + reach < -rounding)
            return false;
    }
    return true;
}

[numthreads(64, 1, 1)]
void CSMain(uint3 id : SV_DispatchThreadID, uint3 group : SV_GroupID, uint index : SV_GroupIndex)
{
    if (index == 0)
    {
        _draw = 0;
        _inView = 0;
    }
    GroupMemoryBarrierWithGroupSync();
    uint binIndex = XGMeshletBinOf(group.x);
    XGMeshletBin bin = XGLoadMeshletBin(binIndex);
    bool late = XGOcclusion.Late != 0;
    bool used = !late || XGLoadMeshletPlan(binIndex).Use != 0;
    uint cluster = id.x - bin.FirstBlock * 64;
    if (used)
    {
        uint triangles = 0;
        bool take = false;
        if (cluster < bin.SlotCount * bin.MeshletCount)
        {
            uint slot = bin.FirstSlot + cluster / bin.MeshletCount;
            uint base = XGBuffers[XGCull.Slots].Load(slot * 4) * XGCullInstanceStride;
            uint record = (cluster % bin.MeshletCount) * XGMeshletStride;
            float4 sphere = WorldSphere(base, asfloat(XGBuffers[bin.Meshlets].Load4(record + 16)));
            take = (XGBuffers[XGCull.Instances].Load(base + 136) & XGCull.SkipFlags) == 0 && InView(sphere);
            if (take)
            {
                triangles = XGBuffers[bin.Meshlets].Load(record + 12);
                InterlockedAdd(_inView, triangles);
            }
            if (!late)
            {
                if (take && XGOcclusion.TakeAll == 0)
                    take = XGBuffers[XGOcclusion.History].Load(id.x * 4) == 1;
            }
            else
            {
                bool drawn = take && (XGOcclusion.TakeAll != 0 || XGRWBuffers[XGOcclusion.History].Load(id.x * 4) == 1);
                bool visible = take && !XGHidden(sphere.xyz - sphere.w, sphere.xyz + sphere.w);
                XGRWBuffers[XGOcclusion.History].Store(id.x * 4, visible ? 1 : 0);
                take = visible && !drawn;
            }
        }
        if (take)
            InterlockedAdd(_draw, triangles);
        XGRWBuffers[XGCull.Work].Store(XGMeshletClusterOffset(id.x), take ? triangles : 0);
    }
    GroupMemoryBarrierWithGroupSync();
    if (index == 0)
        XGRWBuffers[XGCull.Work].Store2(XGMeshletBlockOffset(group.x), uint2(_draw, _inView));
}
