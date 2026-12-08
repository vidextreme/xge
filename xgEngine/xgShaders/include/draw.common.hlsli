// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// The push constants of scene mesh draws (xg::shaders::DrawConstants, 128 bytes) and the instance transform they
// select. A draw is either direct (InstanceBuffer = 0xFFFFFFFF: the world rows are in the constants) or instanced: the
// instance list holds one uint instance index per SV_InstanceID at ListOffset (bytes) in XGBuffers[ListBuffer], and
// each index selects a 144-byte GpuInstance in XGBuffers[InstanceBuffer] whose first 48 bytes are the world rows.
// World rows: rows 0..2 of the world matrix in .xyz (row vectors), the translation in .w.

#ifndef XGE_DRAW_COMMON_HLSLI
#define XGE_DRAW_COMMON_HLSLI

struct XGDrawConstants
{
    row_major float4x4 ViewProjection;
    float4 WorldRows[3];
    uint InstanceBuffer;
    uint ListBuffer;
    uint ListOffset;
    uint Texture;
};

[[vk::push_constant]] ConstantBuffer<XGDrawConstants> XGDraw : register(b0);

[[vk::binding(3, 0)]] ByteAddressBuffer XGBuffers[] : register(t0, space3);

static const uint XGInstanceStride = 144;
static const uint XGDirectDraw = 0xFFFFFFFFu;

struct XGDrawTransform
{
    float4 Rows[3];
};

XGDrawTransform XGLoadTransform(uint instanceId)
{
    XGDrawTransform transform;
    if (XGDraw.InstanceBuffer == XGDirectDraw)
    {
        transform.Rows[0] = XGDraw.WorldRows[0];
        transform.Rows[1] = XGDraw.WorldRows[1];
        transform.Rows[2] = XGDraw.WorldRows[2];
        return transform;
    }
    uint instance = XGBuffers[XGDraw.ListBuffer].Load(XGDraw.ListOffset + instanceId * 4);
    uint base = instance * XGInstanceStride;
    transform.Rows[0] = asfloat(XGBuffers[XGDraw.InstanceBuffer].Load4(base));
    transform.Rows[1] = asfloat(XGBuffers[XGDraw.InstanceBuffer].Load4(base + 16));
    transform.Rows[2] = asfloat(XGBuffers[XGDraw.InstanceBuffer].Load4(base + 32));
    return transform;
}

float3 XGTransformPoint(XGDrawTransform transform, float3 position)
{
    return position.x * transform.Rows[0].xyz + position.y * transform.Rows[1].xyz + position.z * transform.Rows[2].xyz
        + float3(transform.Rows[0].w, transform.Rows[1].w, transform.Rows[2].w);
}

float3 XGTransformVector(XGDrawTransform transform, float3 direction)
{
    return direction.x * transform.Rows[0].xyz + direction.y * transform.Rows[1].xyz + direction.z * transform.Rows[2].xyz;
}

float4 XGClipPosition(float3 worldPosition)
{
    precise float4 position = mul(float4(worldPosition, 1.0f), XGDraw.ViewProjection);
    return position;
}

#endif
