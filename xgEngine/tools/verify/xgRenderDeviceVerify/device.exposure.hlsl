// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// Replaces the view's HDR colour with grey of one brightness (XGParams[0].x) and a square lamp in a corner (.y its brightness, .z its
// edge as a share of the view's), for the checks of eye adaptation.
#include "pass.common.hlsli"

XGFullscreenOutput VSExposure(uint id : SV_VertexID)
{
    return XGFullscreenVS(id);
}

float4 PSExposure(XGFullscreenOutput input) : SV_Target
{
    return float4((all(input.uv < XGParams[0].z) ? XGParams[0].y : XGParams[0].x).xxx, 1.0f);
}
