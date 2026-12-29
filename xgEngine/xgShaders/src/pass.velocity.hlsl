// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// View.Velocity: how far what each pixel shows moved in the view since the last frame because the camera did, in uv (now - then).
// Input 0 is the depth. XGParams[0..3]: the rows of the matrix from this frame's clip space (as the depth was drawn) to the last
// frame's, [4]: 1 / size, then what the view is shifted by for anti-aliasing, in uv.
#include "../include/pass.common.hlsli"

XGFullscreenOutput VSMain(uint id : SV_VertexID)
{
    return XGFullscreenVS(id);
}

float2 PSMain(XGFullscreenOutput input) : SV_Target
{
    float depth = XGTextures[XGInputIndex(0)].Load(int3(input.pos.xy, 0)).r;
    float2 uv = input.pos.xy * XGParams[4].xy;
    float4 now = float4(uv * float2(2.0f, -2.0f) + float2(-1.0f, 1.0f), depth, 1.0f);
    float4 then = now.x * XGParams[0] + now.y * XGParams[1] + now.z * XGParams[2] + XGParams[3];
    if (then.w <= 1e-6f)
        return float2(2.0f, 2.0f);
    return uv - XGParams[4].zw - (then.xy / then.w * float2(0.5f, -0.5f) + 0.5f);
}
