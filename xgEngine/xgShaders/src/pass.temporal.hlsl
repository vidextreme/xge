// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// View.TemporalAA: mixes the frame, which is drawn shifted by a part of a pixel, with what the frames before it add up to. Inputs: 0 the
// frame, 1 the result of the last one, 2 the motion (View.Velocity), 3 the depth. XGParams[0]: 1 / size, size. XGParams[1]: the
// frame's share, how many standard deviations the past may be away from the pixels around, 1 to take the past as it is, 1 when
// there is a past. What is brighter than white counts less, so a glint doesn't flicker.
#include "../include/pass.common.hlsli"

struct Output
{
    float4 past : SV_Target0;
    float4 color : SV_Target1;
};

XGFullscreenOutput VSMain(uint id : SV_VertexID)
{
    return XGFullscreenVS(id);
}

float4 Load(uint slot, int2 pixel)
{
    return XGTextures[XGInputIndex(slot)].Load(int3(clamp(pixel, int2(0, 0), int2(XGParams[0].zw) - 1), 0));
}

// Brightness and two color differences, weighted by alpha: what is see-through lends the pixels beside it no color.
float4 Pack(float4 c)
{
    float weight = max(c.a, 1.0f / 1024.0f);
    c.rgb *= weight;
    return float4(0.25f * c.r + 0.5f * c.g + 0.25f * c.b, 0.5f * c.r - 0.5f * c.b, -0.25f * c.r + 0.5f * c.g - 0.25f * c.b, weight);
}

float4 Unpack(float4 c)
{
    float3 color = float3(c.x + c.y - c.z, c.x + c.z, c.x - c.y - c.z) / c.w;
    return float4(max(color, 0.0f), c.w <= 1.0f / 1024.0f ? 0.0f : c.w);
}

// Catmull-Rom with five bilinear reads (the four corners left out).
float4 Sharp(uint slot, float2 uv)
{
    Texture2D source = XGTextures[XGInputIndex(slot)];
    float2 at = uv * XGParams[0].zw;
    float2 middle = floor(at - 0.5f) + 0.5f;
    float2 f = at - middle;
    float2 w0 = f * (-0.5f + f * (1.0f - 0.5f * f));
    float2 w1 = 1.0f + f * f * (-2.5f + 1.5f * f);
    float2 w2 = f * (0.5f + f * (2.0f - 1.5f * f));
    float2 w3 = f * f * (-0.5f + 0.5f * f);
    float2 w12 = w1 + w2;
    float2 p0 = (middle - 1.0f) * XGParams[0].xy;
    float2 p3 = (middle + 2.0f) * XGParams[0].xy;
    float2 p12 = (middle + w2 / w12) * XGParams[0].xy;
    float weights[5] = { w12.x * w0.y, w0.x * w12.y, w12.x * w12.y, w3.x * w12.y, w12.x * w3.y };
    float2 places[5] = { float2(p12.x, p0.y), float2(p0.x, p12.y), p12, float2(p3.x, p12.y), float2(p12.x, p3.y) };
    float4 sum = 0.0f;
    float total = 0.0f;
    [unroll] for (uint i = 0; i < 5; ++i)
    {
        sum += source.SampleLevel(XGSamplers[0], places[i], 0.0f) * weights[i];
        total += weights[i];
    }
    sum /= total;
    return float4(max(sum.rgb, 0.0f), saturate(sum.a));
}

Output Both(float4 color)
{
    Output output;
    output.past = color;
    output.color = color;
    return output;
}

Output PSMain(XGFullscreenOutput input)
{
    int2 pixel = int2(input.pos.xy);
    float4 color = Load(0, pixel);
    if (XGParams[1].w < 0.5f)
        return Both(color);
    float4 lowest = 1e9f;
    float4 highest = -1e9f;
    float4 sum = 0.0f;
    float4 squares = 0.0f;
    float nearest = 2.0f;
    int2 from = pixel;
    [unroll] for (int y = -1; y <= 1; ++y)
        [unroll] for (int x = -1; x <= 1; ++x)
        {
            int2 at = pixel + int2(x, y);
            float4 c = Pack(Load(0, at));
            lowest = min(lowest, c);
            highest = max(highest, c);
            sum += c;
            squares += c * c;
            float depth = Load(3, at).r;
            if (depth < nearest)
            {
                nearest = depth;
                from = at;
            }
        }
    float2 motion = Load(2, from).xy;
    float2 uv = input.pos.xy * XGParams[0].xy - motion;
    if (any(uv < 0.0f) || any(uv > 1.0f))
        return Both(color);
    bool still = all(abs(motion * XGParams[0].zw) < 1.0f / 256.0f);
    float4 before = still ? Load(1, pixel) : Sharp(1, uv);
    float share = XGParams[1].x;
    if (share <= 0.0f)
        return Both(before);
    float4 past = Pack(before);
    if (XGParams[1].z < 0.5f)
    {
        float4 mean = sum / 9.0f;
        float4 spread = sqrt(max(squares / 9.0f - mean * mean, 0.0f)) * XGParams[1].y;
        float4 low = max(lowest, mean - spread);
        float4 high = min(highest, mean + spread);
        float4 center = 0.5f * (low + high);
        float4 reach = 0.5f * (high - low) + float4(highest.xxx, highest.w) * 0.005f + 1e-5f;
        float4 away = past - center;
        float4 units = abs(away / reach);
        float most = max(max(units.x, units.y), max(units.z, units.w));
        if (most > 1.0f)
            past = center + away / most;
    }
    float4 now = Pack(color);
    float a = share / max(now.x, 1.0f);
    float b = (1.0f - share) / max(past.x, 1.0f);
    return Both(Unpack((now * a + past * b) / (a + b)));
}
