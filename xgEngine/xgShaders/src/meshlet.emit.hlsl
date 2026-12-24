// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// Meshlet culling, step 4 (one group per block): writes the triangles of the clusters to draw into the index list. An index is
// cluster in its bin * 64 + vertex in its meshlet, which surface.meshlet turns back into an instance and a mesh vertex. The
// threads take the block's triangles in turn, so neighbours write next to each other.
#include "../include/meshlet.common.hlsli"

groupshared uint _counts[64];
groupshared uint _ends[64];

[numthreads(64, 1, 1)]
void CSMain(uint3 id : SV_DispatchThreadID, uint3 group : SV_GroupID, uint index : SV_GroupIndex)
{
    uint binIndex = XGMeshletBinOf(group.x);
    XGMeshletPlan plan = XGLoadMeshletPlan(binIndex);
    _counts[index] = plan.Count != 0 ? XGRWBuffers[XGCull.Work].Load(XGMeshletClusterOffset(id.x)) : 0;
    GroupMemoryBarrierWithGroupSync();
    uint end = 0;
    for (uint k = 0; k <= index; ++k)
        end += _counts[k];
    _ends[index] = end;
    GroupMemoryBarrierWithGroupSync();
    uint count = _ends[63];
    if (count == 0)
        return;
    XGMeshletBin bin = XGLoadMeshletBin(binIndex);
    uint first = plan.Region + plan.Before - plan.Base + XGRWBuffers[XGCull.Work].Load(XGMeshletPageOffset(group.x / 64))
        + XGRWBuffers[XGCull.Work].Load(XGMeshletBlockOffset(group.x));
    for (uint t = index; t < count; t += 64)
    {
        uint place = 0;
        for (uint step = 32; step != 0; step >>= 1)
            if (_ends[place + step - 1] <= t)
                place += step;
        uint cluster = (group.x - bin.FirstBlock) * 64 + place;
        uint source = XGBuffers[bin.Meshlets].Load((cluster % bin.MeshletCount) * XGMeshletStride + 8);
        uint corners = XGBuffers[bin.Meshlets].Load(bin.TriangleOffset + (source + t - (place == 0 ? 0 : _ends[place - 1])) * 4);
        XGRWBuffers[XGOcclusion.MeshletIndices].Store3((first + t) * 12, cluster * 64 + uint3(corners & 0xFF, (corners >> 8) & 0xFF, corners >> 16));
    }
}
