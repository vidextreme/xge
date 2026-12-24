// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// GPU culling of single meshlets (meshlet.test, .count, .plan and .emit; the CPU side is xgRenderGraph/scene/GpuCulling.h). It
// works on the bins of a draw list whose mesh has meshlets. Every slot of such a bin has a run of clusters, one per meshlet:
//   cluster in its bin = slot in the bin * MeshletCount + meshlet
// Bins start at a new block of 64 clusters, and every step has one thread or group per block. XGCull holds the list's
// constants with SlotCount = blocks, BinCount = meshlet bins, and Bins, Work and Arguments those of the meshlets.
// The work buffer holds:
//   the triangles of each cluster to draw in this step (0: culled)
//   per block, the triangles to draw and those in view: first its own, after meshlet.count those before it in its page
//   per page of 64 blocks, the same two: first its own, after meshlet.plan those before it in the list
//   per bin, what meshlet.plan decided (XGMeshletPlan)
// The arguments buffer holds two rhi::DrawIndexedArguments per bin (its meshlets, and its instances as whole meshes: one of
// the two draws nothing), then the triangles in view, those of the bins drawn by meshlet, and what they draw in this step.
// The steps run twice a frame, as cull.occlusion does; the late ones keep the early ones' plan and add to the same indices.
#ifndef XG_MESHLET_COMMON_HLSLI
#define XG_MESHLET_COMMON_HLSLI

#include "cull.common.hlsli"
#include "occlusion.common.hlsli"

// xg::rg::GpuMeshletBin. Bin is its place among the list's bins. Meshlets and Vertices are buffers; the meshlets' vertices
// start at VertexOffset bytes in Meshlets, their triangles (three bytes in a uint) at TriangleOffset.
struct XGMeshletBin
{
    uint FirstBlock;
    uint FirstSlot;
    uint SlotCount;
    uint MeshletCount;
    uint Bin;
    uint Meshlets;
    uint VertexOffset;
    uint TriangleOffset;
};

// Region: the bin's first triangle in the index list. Use: drawn by meshlet. Base: the triangles to draw of the bins before
// it. Before: those of this bin that the early step wrote. Count: those of this step.
struct XGMeshletPlan
{
    uint Region;
    uint Use;
    uint Base;
    uint Before;
    uint Count;
};

static const uint XGMeshletStride = 48;
static const uint XGMeshletBinStride = 32;
static const uint XGMeshletPlanStride = 32;
static const uint XGMeshletArgumentStride = 40;

uint XGMeshletPages() { return (XGCull.SlotCount + 63) / 64; }
uint XGMeshletClusterOffset(uint cluster) { return cluster * 4; }
uint XGMeshletBlockOffset(uint block) { return XGCull.SlotCount * 256 + block * 8; }
uint XGMeshletPageOffset(uint page) { return XGMeshletBlockOffset(XGCull.SlotCount) + page * 8; }
uint XGMeshletPlanOffset(uint bin) { return XGMeshletPageOffset(XGMeshletPages()) + bin * XGMeshletPlanStride; }

XGMeshletBin XGLoadMeshletBin(uint index)
{
    uint4 a = XGBuffers[XGCull.Bins].Load4(index * XGMeshletBinStride);
    uint4 b = XGBuffers[XGCull.Bins].Load4(index * XGMeshletBinStride + 16);
    XGMeshletBin bin;
    bin.FirstBlock = a.x;
    bin.FirstSlot = a.y;
    bin.SlotCount = a.z;
    bin.MeshletCount = a.w;
    bin.Bin = b.x;
    bin.Meshlets = b.y;
    bin.VertexOffset = b.z;
    bin.TriangleOffset = b.w;
    return bin;
}

// The meshlet bin a block belongs to.
uint XGMeshletBinOf(uint block)
{
    uint low = 0;
    uint high = XGCull.BinCount;
    while (high - low > 1)
    {
        uint middle = (low + high) / 2;
        if (XGBuffers[XGCull.Bins].Load(middle * XGMeshletBinStride) <= block)
            low = middle;
        else
            high = middle;
    }
    return low;
}

XGMeshletPlan XGLoadMeshletPlan(uint index)
{
    uint4 a = XGRWBuffers[XGCull.Work].Load4(XGMeshletPlanOffset(index));
    XGMeshletPlan plan;
    plan.Region = a.x;
    plan.Use = a.y;
    plan.Base = a.z;
    plan.Before = a.w;
    plan.Count = XGRWBuffers[XGCull.Work].Load(XGMeshletPlanOffset(index) + 16);
    return plan;
}

#endif
