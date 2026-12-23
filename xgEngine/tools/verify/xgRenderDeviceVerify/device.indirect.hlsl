// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// CSFill writes Count - 1 ... 0 into a list and empty draw arguments; CSStep swaps the list's ends, turning every value v
// into 2v + 1 (its first groups read what CSFill's last groups wrote, so a missing barrier shows), and adds one instance
// for each of the first Columns values. VSMain then draws column 2i + 1 of 2 * Columns for instance i.
#include "buffer.common.hlsli"

struct Constants
{
    uint List;
    uint Arguments;
    uint Count;
    uint Columns;
};

[[vk::push_constant]] ConstantBuffer<Constants> _constants : register(b0);

[numthreads(64, 1, 1)]
void CSFill(uint3 id : SV_DispatchThreadID)
{
    if (id.x < _constants.Count)
        XGRWBuffers[_constants.List].Store(id.x * 4, _constants.Count - 1 - id.x);
    if (id.x == 0)
    {
        XGRWBuffers[_constants.Arguments].Store4(0, uint4(6, 0, 0, 0));
        XGRWBuffers[_constants.Arguments].Store(16, 0);
    }
}

[numthreads(64, 1, 1)]
void CSStep(uint3 id : SV_DispatchThreadID)
{
    if (id.x < _constants.Count / 2)
    {
        uint other = _constants.Count - 1 - id.x;
        uint first = XGRWBuffers[_constants.List].Load(id.x * 4);
        uint last = XGRWBuffers[_constants.List].Load(other * 4);
        XGRWBuffers[_constants.List].Store(id.x * 4, last * 2 + 1);
        XGRWBuffers[_constants.List].Store(other * 4, first * 2 + 1);
    }
    uint previous;
    if (id.x < _constants.Columns)
        XGRWBuffers[_constants.Arguments].InterlockedAdd(4, 1, previous);
}

float4 VSMain(uint vertex : SV_VertexID, uint instance : SV_InstanceID) : SV_Position
{
    uint column = XGBuffers[_constants.List].Load(instance * 4);
    float2 corner = float2(vertex & 1, vertex >> 1);
    return float4((column + corner.x) / _constants.Columns - 1.0f, corner.y * 2.0f - 1.0f, 0.0f, 1.0f);
}

float4 PSMain() : SV_Target
{
    return float4(1.0f, 1.0f, 1.0f, 1.0f);
}
