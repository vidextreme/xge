// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// The vertex stage of meshes drawn by meshlet (meshlet.common.hlsli): reads the mesh vertex an index stands for from the raw
// buffers, then does what the engine's vertex stage of surface shaders does. It goes with the pixel stages of every surface
// shader that writes EvaluateSurface and with scene.lit, whose inputs are the first ones it writes. PSMain is the Meshlets
// debug view: a colour per meshlet.
#include "../include/surface.common.hlsli"

// In the draw constants' WorldRows, which instanced draws don't use (xg::shaders::MeshletDrawConstants). ListBuffer and
// ListOffset are the bin's slots.
struct MeshletDraw
{
    uint Meshlets;
    uint VertexOffset;
    uint Vertices;
    uint MeshletCount;
};

struct MeshletOutput
{
    PSInput surface;
    [[vk::location(4)]] nointerpolation uint cluster : TEXCOORD2;
};

// Rounds as the vertex input of an RGBA8 colour does.
float4 UnpackColor(uint color)
{
    float4 value = float4(color & 0xFF, (color >> 8) & 0xFF, (color >> 16) & 0xFF, color >> 24);
    precise float4 near = value * (1.0f / 255.0f);
    precise float4 high = near * 256.0f;
    precise float4 rest = (value - high) + near;
    precise float4 result = near + rest * (1.0f / 255.0f);
    return result;
}

MeshletOutput VSMain(uint id : SV_VertexID)
{
    uint4 packed = asuint(XGDraw.WorldRows[0]);
    MeshletDraw draw;
    draw.Meshlets = packed.x;
    draw.VertexOffset = packed.y;
    draw.Vertices = packed.z;
    draw.MeshletCount = packed.w;
    uint cluster = id / 64;
    uint first = XGBuffers[draw.Meshlets].Load((cluster % draw.MeshletCount) * 48);
    uint vertex = XGBuffers[draw.Meshlets].Load(draw.VertexOffset + (first + id % 64) * 4) * 52;
    VSInput input;
    input.pos = asfloat(XGBuffers[draw.Vertices].Load3(vertex));
    input.normal = asfloat(XGBuffers[draw.Vertices].Load3(vertex + 12));
    input.tangent = asfloat(XGBuffers[draw.Vertices].Load4(vertex + 24));
    input.uv = asfloat(XGBuffers[draw.Vertices].Load2(vertex + 40));
    input.col = UnpackColor(XGBuffers[draw.Vertices].Load(vertex + 48));
    input.instance = cluster / draw.MeshletCount;
    MeshletOutput output;
    output.surface = XGSurfaceVS(input);
    output.cluster = cluster;
    return output;
}

float4 PSMain(MeshletOutput input) : SV_Target
{
    uint hash = input.cluster * 2654435761u;
    hash ^= hash >> 15;
    float3 color = 0.15f + 0.85f * float3(hash & 0xFF, (hash >> 8) & 0xFF, (hash >> 16) & 0xFF) / 255.0f;
    float light = 0.4f + 0.6f * saturate(dot(normalize(input.surface.normal), normalize(float3(-0.4f, 0.8f, -0.45f))));
    return float4(color * light, 1.0f);
}
