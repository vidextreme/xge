// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// The depth pyramid test of occlusion culling, for instances (cull.occlusion) and meshlets (meshlet.test).
#ifndef XG_OCCLUSION_COMMON_HLSLI
#define XG_OCCLUSION_COMMON_HLSLI

#include "buffer.common.hlsli"

// xg::shaders::OcclusionConstants. History: one uint per instance (or meshlet), 1 when it was visible. Pyramid: floats, level by level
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
    // Only the meshlet steps use these (meshlet.common.hlsli).
    uint MeshletIndices;
    uint InstanceArguments;
    uint MeshletCapacity;
    uint MeshletMinTriangles;
};

[[vk::binding(0, 1)]] ConstantBuffer<XGOcclusionConstants> XGOcclusion : register(b1);

// Nothing of the world box can pass the depth test against the pyramid's depths. Boxes that reach the near plane never are.
bool XGHidden(float3 low, float3 high)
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

#endif
