// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// What the bounce light passes share (pass.bounce*.hlsl), on top of the view of sdao.common.hlsli: their parameters and the view's fog.
#ifndef XGE_BOUNCE_COMMON_HLSLI
#define XGE_BOUNCE_COMMON_HLSLI

#include "sdao.common.hlsli"

// In metres.
#define XGBounceRadius XGParams[3].z
#define XGBounceSamples uint(XGParams[3].w)
#define XGBounceIntensity XGParams[4].x
// How many pixels of the bounce light apart the blur reads.
#define XGBounceStride int(XGParams[4].w)

// How much of a surface's light the fog lets through on the way to the camera (position: in view space).
float XGBounceClear(float3 position)
{
    return exp(-XGParams[4].z * max(length(position) - XGParams[4].y, 0.0f));
}

#define XGBounceFog XGParams[6].xyz

// The last pixel of the bounce light.
int2 XGBounceLast()
{
    return (int2(XGAoSize) + XGAoStep - 1) / XGAoStep - 1;
}

// How much two pixels are on the same surface, by their normals.
float XGBounceAlike(float3 a, float3 b)
{
    float same = saturate(dot(a, b));
    same *= same;
    same *= same;
    return same * same;
}

#endif
