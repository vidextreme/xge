// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// What the ambient occlusion passes share (pass.sdao*.hlsl, pass.bounce*.hlsl): their parameters, positions from the depth buffer and
// the sides of a pixel. Positions are in view space: x right, y up, z along the view.
#ifndef XGE_SDAO_COMMON_HLSLI
#define XGE_SDAO_COMMON_HLSLI

#include "pass.common.hlsli"

// The view's right and up axes; the tangents of half its angles, or half its width and height (orthographic).
#define XGAoRight XGParams[0].xyz
#define XGAoUp XGParams[1].xyz
#define XGAoTangent float2(XGParams[0].w, XGParams[1].w)
#define XGAoPerspective (XGParams[2].z != 0.0f)
// How many pixels of the view one pixel of the occlusion covers per axis.
#define XGAoStep int(XGParams[2].w)
// The view's size in pixels.
#define XGAoSize XGParams[3].xy
// The distance that depth steps are compared with in an orthographic view.
#define XGAoFlatDistance XGParams[5].z
// Input 1 holds the normals; without them they come from the depth.
#define XGAoHasNormals (XGParams[5].w != 0.0f)

float XGAoDistance(uint slot, int2 pixel)
{
    float depth = XGTextures[NonUniformResourceIndex(XGInputIndex(slot))].Load(int3(clamp(pixel, 0, int2(XGAoSize) - 1), 0)).r;
    return XGAoPerspective ? XGParams[2].y / (depth - XGParams[2].x) : (depth - XGParams[2].y) / XGParams[2].x;
}

// What one unit on the view's plane grows by at a distance.
float XGAoSpread(float z)
{
    return XGAoPerspective ? z : 1.0f;
}

float XGAoScale(float z)
{
    return XGAoPerspective ? z : XGAoFlatDistance;
}

float3 XGAoPosition(int2 pixel, float z)
{
    float2 ndc = (float2(pixel) + 0.5f) / XGAoSize * float2(2.0f, -2.0f) + float2(-1.0f, 1.0f);
    return float3(ndc * XGAoTangent * XGAoSpread(z), z);
}

// A world normal in view space.
float3 XGAoViewNormal(float3 normal)
{
    return float3(dot(normal, XGAoRight), dot(normal, XGAoUp), dot(normal, cross(XGAoRight, XGAoUp)));
}

// A normal turned to the side the view sees; one that only just points away stays.
float3 XGAoFacing(float3 normal, float3 position)
{
    return dot(normal, normalize(XGAoPerspective ? position : float3(0.0f, 0.0f, 1.0f))) > 0.2f ? -normal : normal;
}

float XGAoNoise(float2 pixel)
{
    return frac(52.9829189f * frac(dot(pixel, float2(0.06711056f, 0.00583715f))));
}

// The four sides of a pixel (left, right, up, down; 1 where the surface goes on, 0 where it ends) in one 8-bit channel.
float XGAoPackSides(float4 sides)
{
    uint4 bits = uint4(round(saturate(sides) * 3.0f));
    return float(bits.x << 6 | bits.y << 4 | bits.z << 2 | bits.w) / 255.0f;
}

float4 XGAoUnpackSides(float packed)
{
    uint bits = uint(round(packed * 255.0f));
    return float4(bits >> 6 & 3, bits >> 4 & 3, bits >> 2 & 3, bits & 3) / 3.0f;
}

#endif
