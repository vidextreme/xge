// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// The anti-aliasing benchmark (AntiAliasingBench.cpp): a scene of thin and slanted things on a patterned ground, its mean over
// many samples, the camera's motion and a temporal resolve.
#include "buffer.common.hlsli"

[[vk::binding(0, 0)]] Texture2D XGTextures[] : register(t0, space1);
[[vk::binding(1, 0)]] SamplerState XGSamplers[2] : register(s0, space1);

struct Constants
{
    row_major float4x4 ViewProjection;
    uint Instances;
    uint List;
    uint ListOffset;
    uint Pad;
};

[[vk::push_constant]] ConstantBuffer<Constants> _constants : register(b0);

[[vk::binding(1, 1)]] cbuffer Frame : register(b2)
{
    uint4 _inputs;
    float4 _metrics;
    // What a pass needs: 1 / the samples, the jitter in clip space, or no history (1), the new frame's share and the clip's width.
    float4 _params;
    // Clip space of this frame to that of the last one, both without jitter.
    row_major float4x4 _toLast;
};

struct Vertex
{
    [[vk::location(0)]] float3 position : POSITION;
    [[vk::location(1)]] float3 normal : NORMAL;
    uint instance : SV_InstanceID;
};

struct Pixel
{
    float4 position : SV_Position;
    [[vk::location(0)]] float3 world : TEXCOORD0;
    [[vk::location(1)]] float3 normal : TEXCOORD1;
    [[vk::location(2)]] float3 color : TEXCOORD2;
    [[vk::location(3)]] float ground : TEXCOORD3;
};

// An instance: the center, its turn around Y, the half size, and its brightness (negative: the ground).
Pixel VSAaScene(Vertex input)
{
    uint index = XGBuffers[_constants.List].Load((_constants.ListOffset + input.instance) * 4);
    float4 center = asfloat(XGBuffers[_constants.Instances].Load4(index * 32));
    float4 extent = asfloat(XGBuffers[_constants.Instances].Load4(index * 32 + 16));
    float s = sin(center.w);
    float c = cos(center.w);
    float3 local = input.position * extent.xyz;
    Pixel output;
    output.world = center.xyz + float3(c * local.x + s * local.z, local.y, c * local.z - s * local.x);
    output.normal = float3(c * input.normal.x + s * input.normal.z, input.normal.y, c * input.normal.z - s * input.normal.x);
    output.position = mul(float4(output.world, 1.0f), _constants.ViewProjection);
    output.ground = extent.w < 0.0f ? 1.0f : 0.0f;
    output.color = abs(extent.w) * lerp(float3(1.0f, 1.0f, 1.0f), 0.5f + 0.5f * cos(float3(0.0f, 2.1f, 4.2f) + index * 1.7f), extent.w < 0.0f ? 0.0f : 0.5f);
    return output;
}

// A square wave averaged over width: what a texture with mips gives.
float Stripes(float x, float width)
{
    float w = max(width, 1e-4f);
    float a = x - 0.5f * w;
    float b = x + 0.5f * w;
    return ((floor(b) * 0.5f + min(frac(b), 0.5f)) - (floor(a) * 0.5f + min(frac(a), 0.5f))) / w;
}

float4 PSAaScene(Pixel input) : SV_Target
{
    float3 n = normalize(input.normal);
    float3 light = 0.18f + 0.1f * n.y + 0.75f * saturate(dot(n, normalize(float3(-0.45f, 0.72f, -0.53f))));
    float3 color = input.color;
    [branch] if (input.ground > 0.5f)
    {
        float2 at = input.world.xz * 3.0f;
        float2 width = fwidth(at);
        float a = Stripes(at.x, width.x);
        float b = Stripes(at.y, width.y);
        color *= 0.35f + 0.65f * (a * b + (1.0f - a) * (1.0f - b));
    }
    return float4(saturate(color * light), input.ground);
}

float4 VSAaScreen(uint id : SV_VertexID) : SV_Position
{
    float2 uv = float2((id << 1) & 2, id & 2);
    return float4(uv * float2(2.0f, -2.0f) + float2(-1.0f, 1.0f), 0.0f, 1.0f);
}

float4 Load(uint input, int2 pixel)
{
    return XGTextures[_inputs[input]].Load(int3(clamp(pixel, int2(0, 0), int2(_metrics.zw) - 1), 0));
}

float3 Decode(float3 color)
{
    return select(color <= 0.04045f, color / 12.92f, pow((color + 0.055f) / 1.055f, 2.4f));
}

float4 PSAaAdd(float4 position : SV_Position) : SV_Target
{
    return Load(0, int2(position.xy));
}

float4 PSAaMean(float4 position : SV_Position) : SV_Target
{
    return Load(0, int2(position.xy)) * _params.x;
}

float4 PSAaShow(float4 position : SV_Position) : SV_Target
{
    return float4((Load(0, int2(position.xy))).rgb, 1.0f);
}

float Luma(float3 color)
{
    return dot(color, float3(0.299f, 0.587f, 0.114f));
}

// Where this frame's pixels were in the last one, as an offset in uv.
// The depth was drawn with the jitter (_params.xy, in clip space), so the point shown lies beside the pixel's middle.
float4 PSAaVelocity(float4 position : SV_Position) : SV_Target
{
    float2 uv = position.xy * _metrics.xy;
    float depth = Load(0, int2(position.xy)).r;
    float4 last = mul(float4(uv * float2(2.0f, -2.0f) + float2(-1.0f, 1.0f) - _params.xy, depth, 1.0f), _toLast);
    float2 lastUv = last.xy / last.w * float2(0.5f, -0.5f) + 0.5f;
    return float4(lastUv - (uv - _params.xy * float2(0.5f, -0.5f)), 0.0f, 1.0f);
}

float3 ToYCoCg(float3 c)
{
    return float3(0.25f * c.r + 0.5f * c.g + 0.25f * c.b, 0.5f * c.r - 0.5f * c.b, -0.25f * c.r + 0.5f * c.g - 0.25f * c.b);
}

float3 FromYCoCg(float3 c)
{
    return float3(c.x + c.y - c.z, c.x + c.z, c.x - c.y - c.z);
}

// Catmull-Rom with five bilinear reads (the four corners left out).
float3 Sharp(uint input, float2 uv)
{
    Texture2D source = XGTextures[_inputs[input]];
    float2 at = uv * _metrics.zw;
    float2 middle = floor(at - 0.5f) + 0.5f;
    float2 f = at - middle;
    float2 w0 = f * (-0.5f + f * (1.0f - 0.5f * f));
    float2 w1 = 1.0f + f * f * (-2.5f + 1.5f * f);
    float2 w2 = f * (0.5f + f * (2.0f - 1.5f * f));
    float2 w3 = f * f * (-0.5f + 0.5f * f);
    float2 w12 = w1 + w2;
    float2 p0 = (middle - 1.0f) * _metrics.xy;
    float2 p3 = (middle + 2.0f) * _metrics.xy;
    float2 p12 = (middle + w2 / w12) * _metrics.xy;
    float4 sum = float4(source.SampleLevel(XGSamplers[0], float2(p12.x, p0.y), 0).rgb, 1.0f) * (w12.x * w0.y);
    sum += float4(source.SampleLevel(XGSamplers[0], float2(p0.x, p12.y), 0).rgb, 1.0f) * (w0.x * w12.y);
    sum += float4(source.SampleLevel(XGSamplers[0], p12, 0).rgb, 1.0f) * (w12.x * w12.y);
    sum += float4(source.SampleLevel(XGSamplers[0], float2(p3.x, p12.y), 0).rgb, 1.0f) * (w3.x * w12.y);
    sum += float4(source.SampleLevel(XGSamplers[0], float2(p12.x, p3.y), 0).rgb, 1.0f) * (w12.x * w3.y);
    return max(sum.rgb / sum.a, 0.0f);
}

// Inputs: the frame, its depth, the motion, the last result.
float4 PSAaTemporal(float4 position : SV_Position) : SV_Target
{
    int2 pixel = int2(position.xy);
    float3 color = Load(0, pixel).rgb;
    if (_params.x > 0.5f)
        return float4(color, 1.0f);
    float3 lowest = 1e9f;
    float3 highest = -1e9f;
    float3 sum = 0.0f;
    float3 squares = 0.0f;
    float nearest = 2.0f;
    int2 from = pixel;
    [unroll] for (int y = -1; y <= 1; ++y)
        [unroll] for (int x = -1; x <= 1; ++x)
        {
            float3 c = ToYCoCg(Load(0, pixel + int2(x, y)).rgb);
            lowest = min(lowest, c);
            highest = max(highest, c);
            sum += c;
            squares += c * c;
            float depth = Load(1, pixel + int2(x, y)).r;
            if (depth < nearest)
            {
                nearest = depth;
                from = pixel + int2(x, y);
            }
        }
    float2 uv = position.xy * _metrics.xy + Load(2, from).xy;
    if (any(uv < 0.0f) || any(uv > 1.0f))
        return float4(color, 1.0f);
    float3 history = ToYCoCg(Sharp(3, uv));
    float3 mean = sum / 9.0f;
    float3 spread = sqrt(max(squares / 9.0f - mean * mean, 0.0f)) * _params.z;
    float3 low = max(lowest, mean - spread);
    float3 high = min(highest, mean + spread);
    float3 center = 0.5f * (low + high);
    float3 half_ = 0.5f * (high - low) + 1e-5f;
    float3 away = history - center;
    float3 units = abs(away / half_);
    float most = max(units.x, max(units.y, units.z));
    if (most > 1.0f)
        history = center + away / most;
    float3 now = ToYCoCg(color);
    float a = _params.y / (1.0f + now.x);
    float b = (1.0f - _params.y) / (1.0f + max(history.x, 0.0f));
    return float4(max(FromYCoCg((now * a + history * b) / (a + b)), 0.0f), 1.0f);
}
