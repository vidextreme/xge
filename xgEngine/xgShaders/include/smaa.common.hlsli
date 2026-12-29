// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// The reference SMAA shader (3rdparty/smaa) at its highest preset, on the inputs of a fullscreen pass.
#ifndef XG_SMAA_COMMON_HLSLI
#define XG_SMAA_COMMON_HLSLI

#include "antialiasing.common.hlsli"

#define SMAA_CUSTOM_SL
#define SMAA_PRESET_ULTRA
#define SMAA_RT_METRICS XGParams[0]
#define SMAATexture2D(tex) Texture2D tex
#define SMAATexturePass2D(tex) tex
#define SMAASampleLevelZero(tex, coord) tex.SampleLevel(XGSamplers[0], coord, 0)
#define SMAASampleLevelZeroPoint(tex, coord) tex.SampleLevel(XGSamplers[0], coord, 0)
#define SMAASampleLevelZeroOffset(tex, coord, offset) tex.SampleLevel(XGSamplers[0], coord, 0, offset)
#define SMAASample(tex, coord) tex.SampleLevel(XGSamplers[0], coord, 0)
#define SMAASamplePoint(tex, coord) tex.SampleLevel(XGSamplers[0], coord, 0)
#define SMAASampleOffset(tex, coord, offset) tex.SampleLevel(XGSamplers[0], coord, 0, offset)
#define SMAA_FLATTEN [flatten]
#define SMAA_BRANCH [branch]
#include "../../3rdparty/smaa/SMAA.hlsl"

struct XGSmaaOutput
{
    float4 pos : SV_POSITION;
    [[vk::location(0)]] float2 uv : TEXCOORD0;
    [[vk::location(1)]] float2 pixel : TEXCOORD1;
    [[vk::location(2)]] float4 offsets[3] : TEXCOORD2;
};

XGSmaaOutput XGSmaaVS(uint id)
{
    XGFullscreenOutput screen = XGFullscreenVS(id);
    XGSmaaOutput output = (XGSmaaOutput)0;
    output.pos = screen.pos;
    output.uv = screen.uv;
    return output;
}

#endif
