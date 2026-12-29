// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// The second pass of SMAA (View.AntiAliasing): from the edges (input 0) and the lookup textures of areas and searches (inputs 1
// and 2), how much of each pixel its neighbours cover.
#include "../include/smaa.common.hlsli"

XGSmaaOutput VSMain(uint id : SV_VertexID)
{
    XGSmaaOutput output = XGSmaaVS(id);
    SMAABlendingWeightCalculationVS(output.uv, output.pixel, output.offsets);
    return output;
}

float4 PSMain(XGSmaaOutput input) : SV_Target
{
    return SMAABlendingWeightCalculationPS(input.uv, input.pixel, input.offsets, XGTextures[XGInputs.x], XGTextures[XGInputs.y], XGTextures[XGInputs.z],
        float4(0.0f, 0.0f, 0.0f, 0.0f));
}
