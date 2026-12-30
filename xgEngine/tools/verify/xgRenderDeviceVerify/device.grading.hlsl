// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// Replaces the view's HDR colour with one known colour per pixel, for the checks of the grade: see GradingInput in GradingTest.inl.
#include "pass.common.hlsli"

XGFullscreenOutput VSGrading(uint id : SV_VertexID)
{
    return XGFullscreenVS(id);
}

float Level(uint step)
{
    return step == 0 ? 0.0f : exp2(-7.0f + 0.7f * step);
}

float4 PSGrading(XGFullscreenOutput input) : SV_Target
{
    uint index = (uint)input.pos.y * 64 + (uint)input.pos.x;
    return float4(Level(index & 15), Level((index >> 4) & 15), Level(index >> 8), 1.0f);
}
