// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// GPU culling (cull.test or cull.occlusion, then cull.count and cull.compact; the CPU side is xgRenderGraph/scene/GpuCulling.h). The slots of a
// draw list are its instances grouped by bin (one mesh and material), in list order inside a bin. The work buffer holds:
//   the visible instance list, one uint per slot (what draws read: a bin's part starts at its first slot)
//   a 64-bit visible mask per block of 64 slots
//   the visible slots before each block within its page of 64 blocks
//   the visible slots of each page (low 16 bits) and its hidden ones (high 16 bits)
// The arguments buffer holds rhi::DrawIndexedArguments per bin, then the hidden slots of the whole list.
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
    uint SkipLayers;
};

[[vk::push_constant]] ConstantBuffer<XGCullConstants> XGCull : register(b0);

static const uint XGCullBlock = 64;
static const uint XGCullInstanceStride = 144;
static const uint XGCullBinStride = 16;
static const uint XGCullArgumentStride = 20;
// GpuInstance::Flags: the mesh has no bounds, so it is never culled.
static const uint XGCullNoBounds = 0x80000000u;

// xg::shaders::CullSkipHidden in XGCull.Instances: the view skips instances with the editor-hidden flag.
static const uint XGCullSkipHidden = 0x80000000u;
static const uint XGCullHidden = 1u;

uint XGCullInstances() { return XGCull.Instances & ~XGCullSkipHidden; }

// Whether the view leaves out an instance with these flags: hidden in the editor, or on a layer it skips (bits 24 to 28).
bool XGCullSkips(uint flags)
{
    return ((XGCull.Instances & XGCullSkipHidden) != 0 && (flags & XGCullHidden) != 0) || ((XGCull.SkipLayers >> ((flags >> 24) & 31u)) & 1u) != 0;
}

uint XGCullBlocks() { return (XGCull.SlotCount + XGCullBlock - 1) / XGCullBlock; }
uint XGCullMaskOffset(uint block) { return XGCull.SlotCount * 4 + block * 8; }
uint XGCullBlockOffset(uint block) { return XGCullMaskOffset(XGCullBlocks()) + block * 4; }
uint XGCullPageOffset(uint page) { return XGCullBlockOffset(XGCullBlocks()) + page * 4; }

// The instance at base bytes isn't left out of the view and its world bounds aren't behind a frustum plane.
bool XGCullInView(uint base)
{
    uint flags = XGBuffers[XGCullInstances()].Load(base + 136);
    if (XGCullSkips(flags))
        return false;
    if ((flags & XGCullNoBounds) != 0)
        return true;
    float3 low = asfloat(XGBuffers[XGCullInstances()].Load3(base + 96));
    float3 high = asfloat(XGBuffers[XGCullInstances()].Load3(base + 112));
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

#endif
