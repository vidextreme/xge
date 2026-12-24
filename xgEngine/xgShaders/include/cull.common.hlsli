// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// GPU culling (cull.test, cull.count and cull.compact; the CPU side is xgRenderGraph/scene/GpuCulling.h). The slots of a
// draw list are its instances grouped by bin (one mesh and material), in list order inside a bin. The work buffer holds:
//   the visible instance list, one uint per slot (what draws read: a bin's part starts at its first slot)
//   a 64-bit visible mask per block of 64 slots
//   the visible slots before each block within its page of 64 blocks
//   the visible slots of each page
// Counting the bits before a slot keeps the list order, whatever order the threads run in.
#ifndef XG_CULL_COMMON_HLSLI
#define XG_CULL_COMMON_HLSLI

#include "buffer.common.hlsli"

// xg::shaders::CullConstants.
struct XGCullConstants
{
    float4 Planes[6];
    uint Instances;
    uint Slots;
    uint Bins;
    uint Work;
    uint Arguments;
    uint SlotCount;
    uint BinCount;
    uint SkipFlags;
};

[[vk::push_constant]] ConstantBuffer<XGCullConstants> XGCull : register(b0);

static const uint XGCullBlock = 64;
static const uint XGCullInstanceStride = 144;
static const uint XGCullBinStride = 16;
static const uint XGCullArgumentStride = 20;
// GpuInstance::Flags: the mesh has no bounds, so it is never culled.
static const uint XGCullNoBounds = 0x80000000u;

uint XGCullBlocks() { return (XGCull.SlotCount + XGCullBlock - 1) / XGCullBlock; }
uint XGCullMaskOffset(uint block) { return XGCull.SlotCount * 4 + block * 8; }
uint XGCullBlockOffset(uint block) { return XGCullMaskOffset(XGCullBlocks()) + block * 4; }
uint XGCullPageOffset(uint page) { return XGCullBlockOffset(XGCullBlocks()) + page * 4; }

#endif
