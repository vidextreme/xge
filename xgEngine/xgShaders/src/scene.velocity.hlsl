// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// View.Velocity over the camera's motion: the draws that moved since the last frame, from their world rows then and now
// (xg::rg::GpuInstance). Always instanced, so the draw's own world rows hold what the view needs instead. A pixel counts only where
// the depth is the draw's own: not behind others, nor where its shader cuts it out or moves it.
#include "../include/draw.common.hlsli"

[[vk::binding(0, 0)]] Texture2D XGTextures[] : register(t0, space1);

// WorldRows[0]: the buffer and offset of the last frame's view-projection, the depth's bindless index. WorldRows[1]: 1 / size, then
// what the view is shifted by for anti-aliasing, in uv.
#define XGViewBuffer asuint(XGDraw.WorldRows[0].x)
#define XGViewOffset asuint(XGDraw.WorldRows[0].y)
#define XGDepthIndex asuint(XGDraw.WorldRows[0].z)

struct VSInput
{
    [[vk::location(0)]] float3 pos : POSITION;
    uint instance : SV_InstanceID;
};

struct PSInput
{
    float4 pos : SV_POSITION;
    [[vk::location(0)]] float3 then : TEXCOORD0;
};

PSInput VSMain(VSInput input)
{
    PSInput output;
    output.pos = XGClipPosition(XGTransformPoint(XGLoadTransform(input.instance), input.pos));
    uint base = XGBuffers[XGDraw.ListBuffer].Load(XGDraw.ListOffset + input.instance * 4) * XGInstanceStride + 48;
    XGDrawTransform last;
    [unroll] for (uint row = 0; row < 3; ++row)
        last.Rows[row] = asfloat(XGBuffers[XGDraw.InstanceBuffer].Load4(base + row * 16));
    float3 world = XGTransformPoint(last, input.pos);
    float4 clip = asfloat(XGBuffers[XGViewBuffer].Load4(XGViewOffset + 48));
    [unroll] for (uint axis = 0; axis < 3; ++axis)
        clip += world[axis] * asfloat(XGBuffers[XGViewBuffer].Load4(XGViewOffset + axis * 16));
    output.then = clip.xyw;
    return output;
}

float2 PSMain(PSInput input) : SV_Target
{
    if (abs(XGTextures[XGDepthIndex].Load(int3(input.pos.xy, 0)).r - input.pos.z) > 4e-7f)
        discard;
    if (input.then.z <= 1e-6f)
        return float2(2.0f, 2.0f);
    return input.pos.xy * XGDraw.WorldRows[1].xy - XGDraw.WorldRows[1].zw - (input.then.xy / input.then.z * float2(0.5f, -0.5f) + 0.5f);
}
