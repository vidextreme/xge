// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// One level of the depth pyramid cull.occlusion reads: every texel is the farthest depth of the 2 x 2 texels below it (level
// 0: of the view's depth, the others: of the level before). Sizes round up and reads clamp, so a texel covers all of its
// pixels at any view size.
#include "../include/buffer.common.hlsli"

// xg::shaders::PyramidConstants.
struct XGPyramidConstants
{
    uint Pyramid;
    uint Depth;
    uint FromDepth;
    uint SourceOffset;
    uint TargetOffset;
    uint SourceWidth;
    uint SourceHeight;
    uint Reserved;
};

[[vk::push_constant]] ConstantBuffer<XGPyramidConstants> XGPyramid : register(b0);
[[vk::binding(0, 0)]] Texture2D XGTextures[] : register(t0, space1);

float DepthAt(uint2 texel)
{
    texel = min(texel, uint2(XGPyramid.SourceWidth, XGPyramid.SourceHeight) - 1);
    if (XGPyramid.FromDepth != 0)
        return XGTextures[XGPyramid.Depth].Load(int3(texel, 0)).x;
    return asfloat(XGRWBuffers[XGPyramid.Pyramid].Load(XGPyramid.SourceOffset + (texel.y * XGPyramid.SourceWidth + texel.x) * 4));
}

[numthreads(8, 8, 1)]
void CSMain(uint3 id : SV_DispatchThreadID)
{
    uint2 size = (uint2(XGPyramid.SourceWidth, XGPyramid.SourceHeight) + 1) / 2;
    if (any(id.xy >= size))
        return;
    uint2 source = id.xy * 2;
    float farthest = max(max(DepthAt(source), DepthAt(source + uint2(1, 0))), max(DepthAt(source + uint2(0, 1)), DepthAt(source + uint2(1, 1))));
    XGRWBuffers[XGPyramid.Pyramid].Store(XGPyramid.TargetOffset + (id.y * size.x + id.x) * 4, asuint(farthest));
}
