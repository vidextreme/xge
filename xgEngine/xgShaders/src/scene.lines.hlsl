// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// Lines of the scene (the grid, gizmos, debug lines) as strips one pixel wide with soft edges, the same at every angle. A line is a
// xg::DebugLine in a buffer, six vertices each; nothing else is bound. Drawn through an sRGB target.
#include "../include/buffer.common.hlsli"

struct LineConstants
{
    row_major float4x4 ViewProjection;
    // Half the view in pixels, and what brings a line nearer in clip space, so the surface it lies on doesn't hide it.
    float2 HalfSize;
    float Nearer;
    float Width;
    uint Buffer;
    uint Offset;
};

[[vk::push_constant]] ConstantBuffer<LineConstants> _constants : register(b0);

struct PSInput
{
    float4 pos : SV_POSITION;
    [[vk::location(0)]] nointerpolation float4 col : COLOR0;
    [[vk::location(1)]] noperspective float across : TEXCOORD0;
};

float3 ToLinear(float3 c)
{
    return select(c <= 0.04045f, c / 12.92f, pow((c + 0.055f) / 1.055f, 2.4f));
}

PSInput VSMain(uint id : SV_VertexID)
{
    uint corner = id % 6;
    uint at = _constants.Offset + id / 6 * 32;
    uint4 from = XGBuffers[_constants.Buffer].Load4(at);
    float3 to = asfloat(XGBuffers[_constants.Buffer].Load3(at + 16));
    float4 a = mul(float4(asfloat(from.xyz), 1.0f), _constants.ViewProjection);
    float4 b = mul(float4(to, 1.0f), _constants.ViewProjection);
    PSInput output = (PSInput)0;
    if (a.z <= 0.0f && b.z <= 0.0f)
        return output;
    float4 start = a.z < 0.0f ? lerp(a, b, a.z / (a.z - b.z)) : a;
    float4 end = b.z < 0.0f ? lerp(b, a, b.z / (b.z - a.z)) : b;
    float2 along = (end.xy / end.w - start.xy / start.w) * _constants.HalfSize;
    float length_ = length(along);
    along = length_ > 1e-5f ? along / length_ : float2(1.0f, 0.0f);
    bool atEnd = corner == 2 || corner == 3 || corner == 5;
    float side = corner == 1 || corner == 2 || corner == 5 ? 1.0f : -1.0f;
    float reach = 0.5f * _constants.Width + 0.5f;
    output.pos = atEnd ? end : start;
    output.pos.xy += float2(-along.y, along.x) * side * reach / _constants.HalfSize * output.pos.w;
    output.pos.z = max(output.pos.z - _constants.Nearer, 0.0f);
    output.across = side * reach;
    float4 color = float4(from.www >> uint3(0, 8, 16) & 255, from.w >> 24) / 255.0f;
    output.col = float4(ToLinear(color.rgb), color.a);
    return output;
}

float4 PSMain(PSInput input) : SV_Target
{
    return float4(input.col.rgb, input.col.a * saturate(0.5f * _constants.Width + 0.5f - abs(input.across)));
}
