// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// The overdraw debug view mode (RenderViewDebugMode::Overdraw): every scene and material draw with the lit vertex
// layout and push constants (scene.lit.hlsl), no depth test, adding 1 to the red channel of the HDR colour per surface.

struct OverdrawConstants
{
    row_major float4x4 WorldViewProjection;
    float4 WorldRows[3];
    uint Mode;
    uint3 Padding;
};

[[vk::push_constant]] ConstantBuffer<OverdrawConstants> _constants : register(b0);

struct VSInput
{
    [[vk::location(0)]] float3 pos : POSITION;
};

struct PSInput
{
    float4 pos : SV_POSITION;
};

PSInput VSMain(VSInput input)
{
    PSInput output;
    output.pos = mul(float4(input.pos, 1.0f), _constants.WorldViewProjection);
    return output;
}

float4 PSMain(PSInput input) : SV_Target
{
    return float4(1.0f, 0.0f, 0.0f, 0.0f);
}
