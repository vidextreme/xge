// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// Eye adaptation (features/EyeAdaptation.h): the picture's brightness, counted into bins, moves an exposure in stops from frame to frame.
// Three steps (XGInputs.w): 0 clears the bins, 1 counts every 4th pixel each way of the HDR colour (XGInputs.x), 2 works out the
// new exposure and writes it to a 1 x 1 texture (XGInputs.z). XGInputs.y is the view's buffer: 64 bins, then the state.
#include "../include/compute.common.hlsli"
#include "../include/buffer.common.hlsli"

static const uint Bins = 64;
static const float MinStops = -8.0f;
static const float MaxStops = 8.0f;
static const float StopsPerBin = (MaxStops - MinStops) / Bins;
// A bin is how many pixels it has and the sum of where in it they are, in steps of 1 / 255 of the bin.
static const uint BinBytes = 8;
static const uint AdaptedAt = Bins * BinBytes;
static const uint TargetAt = Bins * BinBytes + 4;
// Below this many stops from its target the exposure is there.
static const float Arrived = 0.001f;

groupshared uint _counts[Bins];
groupshared uint _sums[Bins];

void Count(uint2 id)
{
    int2 pixel = int2(id) * 4 + 2;
    if (any(pixel >= int2(XGParams[0].xy)))
        return;
    float luminance = dot(max(XGLoadInput(0, pixel).rgb, 0.0f), float3(0.2126f, 0.7152f, 0.0722f));
    if (!(luminance > 1e-5f))
        return;
    float at = clamp((log2(min(luminance, 65504.0f) / 0.18f) - MinStops) / StopsPerBin, 0.0f, (float)Bins);
    uint bin = min((uint)at, Bins - 1);
    uint previous;
    InterlockedAdd(_counts[bin], 1, previous);
    InterlockedAdd(_sums[bin], (uint)round((at - bin) * 255.0f), previous);
}

// The average of the bins in stops, without the darkest and brightest shares. False when nothing was counted.
bool Average(RWByteAddressBuffer buffer, out float average)
{
    average = 0.0f;
    float total = 0.0f;
    uint i;
    for (i = 0; i < Bins; ++i)
        total += buffer.Load(i * BinBytes);
    if (total <= 0.0f)
        return false;
    float low = total * XGParams[2].x;
    float high = total * (1.0f - XGParams[2].y);
    if (high - low < 1.0f)
    {
        float middle = clamp((low + high) * 0.5f, 0.5f, total - 0.5f);
        low = middle - 0.5f;
        high = middle + 0.5f;
    }
    float before = 0.0f;
    float sum = 0.0f;
    float counted = 0.0f;
    for (i = 0; i < Bins; ++i)
    {
        uint2 bin = buffer.Load2(i * BinBytes);
        float after = before + bin.x;
        float share = max(min(after, high) - max(before, low), 0.0f);
        sum += share * (MinStops + (i + bin.y / (255.0f * max(bin.x, 1u))) * StopsPerBin);
        counted += share;
        before = after;
    }
    average = sum / max(counted, 1e-6f);
    return counted > 0.0f;
}

void Adapt()
{
    RWByteAddressBuffer buffer = XGRWBuffers[XGInputs.y];
    bool goesOn = XGParams[2].z == 0.0f;
    bool atOnce = XGParams[2].z == 1.0f;
    float adapted = goesOn ? asfloat(buffer.Load(AdaptedAt)) : 0.0f;
    float target = goesOn ? asfloat(buffer.Load(TargetAt)) : 0.0f;
    float average;
    if (Average(buffer, average))
        target = clamp(XGParams[0].z * (XGParams[0].w - average), -XGParams[1].y, XGParams[1].x);
    float way = target - adapted;
    adapted = atOnce || abs(way) < Arrived ? target : adapted + way * (way > 0.0f ? XGParams[1].z : XGParams[1].w);
    buffer.Store2(AdaptedAt, uint2(asuint(adapted), asuint(target)));
    XGStoreOutput(2, int2(0, 0), float4(exp2(adapted), adapted, target, 1.0f));
}

[numthreads(8, 8, 1)]
void CSMain(uint3 id : SV_DispatchThreadID, uint index : SV_GroupIndex)
{
    RWByteAddressBuffer buffer = XGRWBuffers[XGInputs.y];
    _counts[index] = 0;
    _sums[index] = 0;
    GroupMemoryBarrierWithGroupSync();
    if (XGInputs.w == 1)
        Count(id.xy);
    GroupMemoryBarrierWithGroupSync();
    if (XGInputs.w == 0)
    {
        buffer.Store2(index * BinBytes, uint2(0, 0));
    }
    else if (XGInputs.w == 1)
    {
        if (_counts[index] > 0)
        {
            buffer.InterlockedAdd(index * BinBytes, _counts[index]);
            buffer.InterlockedAdd(index * BinBytes + 4, _sums[index]);
        }
    }
    else if (index == 0)
    {
        Adapt();
    }
}
