// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// The Copy pass of render features (XG_RenderSetupApi::Copy): input 0 into the target, pixel for pixel.
#include "../include/pass.common.hlsli"

XGFullscreenOutput VSMain(uint id : SV_VertexID)
{
    return XGFullscreenVS(id);
}

float4 PSMain(XGFullscreenOutput input) : SV_Target
{
    return XGLoadInput(0, int2(input.pos.xy));
}
