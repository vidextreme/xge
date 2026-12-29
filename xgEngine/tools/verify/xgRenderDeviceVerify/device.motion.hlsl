// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// Shows xg.View.Velocity (input 0) so a test can read it from the picture: 16 bits per axis, -64 to 64 pixels, in red and green and in
// blue and alpha. XGParams[0].xy: the view's size.
#include "pass.common.hlsli"

XGFullscreenOutput VSMotion(uint id : SV_VertexID)
{
    return XGFullscreenVS(id);
}

float4 PSMotion(XGFullscreenOutput input) : SV_Target
{
    float2 pixels = XGTextures[XGInputIndex(0)].Load(int3(input.pos.xy, 0)).xy * XGParams[0].xy;
    uint2 bits = uint2(round((clamp(pixels, -64.0f, 63.9f) + 64.0f) * 512.0f));
    float4 bytes = float4(bits.x >> 8, bits.x & 255, bits.y >> 8, bits.y & 255) / 255.0f;
    return float4(XGToLinear(bytes.rgb), bytes.a);
}
