// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// The first pass of SMAA (View.AntiAliasing): marks the pixels of input 0 with an edge at their left (red) or top (green).
#include "../include/smaa.common.hlsli"

XGSmaaOutput VSMain(uint id : SV_VertexID)
{
    XGSmaaOutput output = XGSmaaVS(id);
    SMAAEdgeDetectionVS(output.uv, output.offsets);
    return output;
}

float4 PSMain(XGSmaaOutput input) : SV_Target
{
    return float4(SMAALumaEdgeDetectionPS(input.uv, input.offsets, XGTextures[XGInputs.x]), 0.0f, 1.0f);
}
