// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// Curved light shadow tiles (dual paraboloid): one half sphere around a point light on a square tile. The tile's matrix
// takes a world position to the half sphere's axes (z its middle) over the light's range. Its last column holds what no
// flat view has there: the distance over the range where the tile starts, 0, 0 and minus the share of the tile inside its border.

#ifndef XGE_SHADOW_COMMON_HLSLI
#define XGE_SHADOW_COMMON_HLSLI

// Whether a view-projection with that last column is a curved tile's (that of a perspective view starts with a unit vector).
bool XGIsCurvedShadow(float4 lastColumn)
{
    return lastColumn.w < 0.0f && dot(lastColumn.xyz, lastColumn.xyz) < 0.5f;
}

// Where a position (over the range, on the half sphere's axes) lies on the tile: xy in -1..1, z the depth.
float3 XGCurvedShadowPlace(float3 position, float4 lastColumn)
{
    float distance = max(length(position), 1e-6f);
    float2 bent = position.xy / max(distance + position.z, distance * 1e-3f);
    return float3(bent * -lastColumn.w, (distance - lastColumn.x) / (1.0f - lastColumn.x));
}

#endif
