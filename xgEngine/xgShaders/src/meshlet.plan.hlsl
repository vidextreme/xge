// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// Meshlet culling, step 3 (one thread): the early one decides which bins are drawn by meshlet and gives each a part of the
// index list as large as its triangles in view, so the late step always fits. A bin that finds no room, or all of them when
// there are too few triangles in view to be worth it, draws its instances as whole meshes. Both write the draw arguments.
#include "../include/meshlet.common.hlsli"

static uint2 _total;

uint2 Before(uint block)
{
    if (block >= XGCull.SlotCount)
        return _total;
    return XGRWBuffers[XGCull.Work].Load2(XGMeshletPageOffset(block / 64)) + XGRWBuffers[XGCull.Work].Load2(XGMeshletBlockOffset(block));
}

[numthreads(1, 1, 1)]
void CSMain()
{
    _total = uint2(0, 0);
    for (uint page = 0; page < XGMeshletPages(); ++page)
    {
        uint2 count = XGRWBuffers[XGCull.Work].Load2(XGMeshletPageOffset(page));
        XGRWBuffers[XGCull.Work].Store2(XGMeshletPageOffset(page), _total);
        _total += count;
    }
    bool late = XGOcclusion.Late != 0;
    uint filled = 0;
    uint drawn = 0;
    uint2 first = uint2(0, 0);
    for (uint i = 0; i < XGCull.BinCount; ++i)
    {
        uint2 end = i + 1 < XGCull.BinCount ? Before(XGBuffers[XGCull.Bins].Load((i + 1) * XGMeshletBinStride)) : _total;
        uint2 count = end - first;
        XGMeshletPlan plan;
        if (late)
        {
            plan = XGLoadMeshletPlan(i);
            plan.Before = plan.Count;
        }
        else
        {
            plan.Region = filled;
            plan.Use = _total.y >= XGOcclusion.MeshletMinTriangles && count.y <= XGOcclusion.MeshletCapacity - filled ? 1 : 0;
            plan.Before = 0;
        }
        plan.Base = first.x;
        plan.Count = plan.Use != 0 ? count.x : 0;
        filled += plan.Use != 0 ? count.y : 0;
        drawn += plan.Count;
        XGRWBuffers[XGCull.Work].Store4(XGMeshletPlanOffset(i), uint4(plan.Region, plan.Use, plan.Base, plan.Before));
        XGRWBuffers[XGCull.Work].Store(XGMeshletPlanOffset(i) + 16, plan.Count);

        uint target = i * XGMeshletArgumentStride;
        XGRWBuffers[XGCull.Arguments].Store4(target, uint4(plan.Count * 3, 1, (plan.Region + plan.Before) * 3, 0));
        XGRWBuffers[XGCull.Arguments].Store(target + 16, 0);
        uint source = XGBuffers[XGCull.Bins].Load(i * XGMeshletBinStride + 16) * XGCullArgumentStride;
        uint4 whole = XGBuffers[XGOcclusion.InstanceArguments].Load4(source);
        if (plan.Use != 0)
            whole.y = 0;
        XGRWBuffers[XGCull.Arguments].Store4(target + 20, whole);
        XGRWBuffers[XGCull.Arguments].Store(target + 36, 0);
        first = end;
    }
    XGRWBuffers[XGCull.Arguments].Store3(XGCull.BinCount * XGMeshletArgumentStride, uint3(_total.y, filled, drawn));
}
