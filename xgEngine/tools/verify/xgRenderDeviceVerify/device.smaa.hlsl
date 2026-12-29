// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// The first two passes of SMAA 1x with its second highest preset, for the anti-aliasing benchmark (AntiAliasingBench.cpp); the
// engine's own use the highest.

[[vk::binding(0, 0)]] Texture2D XGTextures[] : register(t0, space1);
[[vk::binding(1, 0)]] SamplerState XGSamplers[2] : register(s0, space1);

struct Constants
{
    uint4 Inputs;
    float4 Metrics;
};

[[vk::push_constant]] ConstantBuffer<Constants> _constants : register(b0);

#define SMAA_CUSTOM_SL
#define SMAA_RT_METRICS _constants.Metrics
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
#define SMAA_PRESET_HIGH
#include "../../../3rdparty/smaa/SMAA.hlsl"

struct Screen
{
    float4 position : SV_Position;
    float2 uv : TEXCOORD0;
    float2 pixel : TEXCOORD1;
    float4 offsets[3] : TEXCOORD2;
};

Screen Triangle(uint id)
{
    Screen output = (Screen)0;
    output.uv = float2((id << 1) & 2, id & 2);
    output.position = float4(output.uv * float2(2.0f, -2.0f) + float2(-1.0f, 1.0f), 0.0f, 1.0f);
    return output;
}

Screen VSSmaaEdgesHigh(uint id : SV_VertexID)
{
    Screen output = Triangle(id);
    SMAAEdgeDetectionVS(output.uv, output.offsets);
    return output;
}

float4 PSSmaaEdgesHigh(Screen input) : SV_Target
{
    return float4(SMAALumaEdgeDetectionPS(input.uv, input.offsets, XGTextures[_constants.Inputs.x]), 0.0f, 1.0f);
}

Screen VSSmaaWeightsHigh(uint id : SV_VertexID)
{
    Screen output = Triangle(id);
    SMAABlendingWeightCalculationVS(output.uv, output.pixel, output.offsets);
    return output;
}

float4 PSSmaaWeightsHigh(Screen input) : SV_Target
{
    return SMAABlendingWeightCalculationPS(input.uv, input.pixel, input.offsets, XGTextures[_constants.Inputs.x], XGTextures[_constants.Inputs.y],
        XGTextures[_constants.Inputs.z], float4(0.0f, 0.0f, 0.0f, 0.0f));
}
