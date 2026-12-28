// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// The game's UI (xgUIRender.h): one quad per UIPrimitive, made here from the records in the upload memory. Boxes and clips
// are distance functions of round-cornered rectangles, so edges stay smooth at any scale and angle. Colours are sRGB and
// blended linear, as the view's target is.
#include "../include/buffer.common.hlsli"

struct UIConstants
{
    float4x4 ToClip;
    uint Buffer;
    uint Primitives;
    uint Transforms;
    uint Clips;
    uint Textures;
    uint Backdrop;
    float2 Pixel;
};

[[vk::push_constant]] ConstantBuffer<UIConstants> UI : register(b0);

[[vk::binding(0, 0)]] Texture2D XGTextures[] : register(t0, space1);
[[vk::binding(1, 0)]] SamplerState XGSamplers[2] : register(s0, space1);

static const uint NoIndex = 0xFFFFFFFFu;
static const uint LinearTexture = 0x80000000u;
static const uint KindGlyph = 1;
static const uint KindDistanceGlyph = 2;
static const uint KindShadow = 3;
static const uint KindBackdrop = 4;

struct Varyings
{
    float4 position : SV_POSITION;
    [[vk::location(0)]] float2 local : TEXCOORD0;
    [[vk::location(1)]] float2 view : TEXCOORD1;
    [[vk::location(2)]] nointerpolation uint index : TEXCOORD2;
};

float3 ToLinear(float3 c)
{
    return select(c <= 0.04045f, c / 12.92f, pow((c + 0.055f) / 1.055f, 2.4f));
}

float4 Coded(uint c)
{
    return float4(c & 0xFF, (c >> 8) & 0xFF, (c >> 16) & 0xFF, c >> 24) / 255.0f;
}

float4 Unpack(uint c)
{
    float4 color = Coded(c);
    return float4(ToLinear(color.rgb), color.a);
}

float2 Apply(float4 axes, float2 origin, float2 p)
{
    return axes.xy * p.x + axes.zw * p.y + origin;
}

float BoxDistance(float2 p, float2 size, float corner)
{
    float2 q = abs(p - size * 0.5f) - size * 0.5f + corner;
    return min(max(q.x, q.y), 0.0f) + length(max(q, 0.0f)) - corner;
}

float Coverage(float distance)
{
    float width = max(length(float2(ddx(distance), ddy(distance))), 1e-5f);
    return saturate(0.5f - distance / width);
}

float2 GaussIntegral(float2 x)
{
    float2 s = sign(x), a = abs(x);
    float2 r = 1.0f + (0.278393f + (0.230389f + 0.078108f * (a * a)) * a) * a;
    r *= r;
    return s - s / (r * r);
}

// How much of a pixel a letter covers. field: the pixels its distances span, step: the size of a screen pixel.
float Letter(uint slot, float2 at, float4 uv, float2 right, float2 down, float field, float blur, float grow, float step)
{
    static const float2 Taps[4] = { float2(-0.125f, -0.375f), float2(0.375f, -0.125f), float2(-0.375f, 0.125f), float2(0.125f, 0.375f) };
    float sum = 0.0f;
    [unroll] for (int i = 0; i < 4; ++i)
    {
        float2 tap = clamp(at + right * Taps[i].x + down * Taps[i].y, uv.xy, uv.zw);
        float distance = (0.5f - XGTextures[NonUniformResourceIndex(slot)].SampleLevel(XGSamplers[0], tap, 0.0f).a) * field - grow;
        sum += blur > 0.0f ? 1.0f - smoothstep(-blur, blur, distance) : saturate(0.5f - distance / step);
    }
    return sum * 0.25f;
}

// A round-cornered box under a Gaussian: exact across, sampled down.
float BlurredBox(float2 p, float2 size, float corner, float sigma)
{
    float2 around = p - size * 0.5f, half_ = size * 0.5f;
    float low = around.y - half_.y, high = around.y + half_.y;
    float start = clamp(-3.0f * sigma, low, high), end = clamp(3.0f * sigma, low, high);
    const int steps = 8;
    float width = (end - start) / steps, y = start + width * 0.5f, sum = 0.0f;
    [unroll] for (int i = 0; i < steps; ++i)
    {
        float d = min(half_.y - corner - abs(around.y - y), 0.0f);
        float reach = half_.x - corner + sqrt(max(0.0f, corner * corner - d * d));
        float2 part = 0.5f + 0.5f * GaussIntegral((around.x + float2(-reach, reach)) * (0.70710678f / sigma));
        sum += (part.y - part.x) * exp(-y * y / (2.0f * sigma * sigma)) / (2.50662827f * sigma) * width;
        y += width;
    }
    return saturate(sum);
}

// The alpha of a picture whose texture coordinates change by step per pixel, 0 outside it.
float MaskAt(uint index, float2 uv, float2 step)
{
    if (any(uv < 0.0f) || any(uv > 1.0f))
        return 0.0f;
    uint slot = XGBuffers[UI.Buffer].Load(UI.Textures + index * 4) & ~LinearTexture;
    float2 size;
    XGTextures[NonUniformResourceIndex(slot)].GetDimensions(size.x, size.y);
    float level = log2(max(max(step.x * size.x, step.y * size.y), 1.0f));
    return XGTextures[NonUniformResourceIndex(slot)].SampleLevel(XGSamplers[0], uv, level).a;
}

Varyings VSMain(uint id : SV_VertexID)
{
    ByteAddressBuffer data = XGBuffers[UI.Buffer];
    uint index = id / 6;
    uint corner = id % 6;
    float2 at = float2(corner == 1 || corner == 2 || corner == 4 ? 1.0f : 0.0f, corner == 2 || corner == 4 || corner == 5 ? 1.0f : 0.0f);
    uint offset = UI.Primitives + index * 96;
    float4 rect = asfloat(data.Load4(offset));
    uint3 tail = data.Load3(offset + 64);
    uint transform = UI.Transforms + tail.x * 32;
    float4 axes = asfloat(data.Load4(transform));
    float2 origin = asfloat(data.Load2(transform + 16));

    float2 local = rect.xy + at * rect.zw;
    if (tail.z != KindGlyph && tail.z != KindDistanceGlyph)
    {
        float2 pixel = 1.0f / max(float2(length(axes.xy), length(axes.zw)), 1e-4f);
        local += (at * 2.0f - 1.0f) * (tail.z == KindShadow ? pixel + 3.0f * asfloat(data.Load(offset + 76)) : pixel);
    }
    Varyings output;
    output.local = local;
    output.view = Apply(axes, origin, local);
    output.position = mul(UI.ToClip, float4(output.view, 0.0f, 1.0f));
    output.index = index;
    return output;
}

float4 PSMain(Varyings input) : SV_Target
{
    ByteAddressBuffer data = XGBuffers[UI.Buffer];
    uint offset = UI.Primitives + input.index * 96;
    float4 rect = asfloat(data.Load4(offset));
    float4 uv = asfloat(data.Load4(offset + 16));
    float4 corners = asfloat(data.Load4(offset + 32));
    uint4 look = data.Load4(offset + 48);
    uint4 tail = data.Load4(offset + 64);
    uint4 blend = data.Load4(offset + 80);

    float2 p = input.local - rect.xy;
    float2 at = uv.xy + (uv.zw - uv.xy) * p / max(rect.zw, 1e-6f);
    float4 texel = 1.0f;
    if (look.w != NoIndex)
    {
        uint slot = data.Load(UI.Textures + look.w * 4);
        texel = XGTextures[NonUniformResourceIndex(slot & ~LinearTexture)].Sample(XGSamplers[0], at);
        if ((slot & LinearTexture) == 0)
            texel.rgb = ToLinear(texel.rgb);
    }

    float4 color = Unpack(look.x);
    if (blend.y != 0)
    {
        float2 around = p - rect.zw * 0.5f;
        float way = blend.y == 1 ? 0.5f + dot(around, asfloat(blend.zw)) : length(around / max(rect.zw * 0.5f, 1e-6f));
        float4 from = Coded(look.x), to = Coded(blend.x);
        from.rgb = from.a > 0.0f ? from.rgb : to.rgb;
        to.rgb = to.a > 0.0f ? to.rgb : from.rgb;
        color = lerp(from, to, saturate(way));
        color.rgb = ToLinear(color.rgb);
    }
    if (tail.z == KindGlyph)
        color.a *= texel.a;
    else if (tail.z == KindDistanceGlyph)
    {
        float2 across = ddx(p), along = ddy(p), perPixel = (uv.zw - uv.xy) / max(rect.zw, 1e-6f);
        float step = max(sqrt(abs(across.x * along.y - across.y * along.x)), 1e-5f) * 0.75f;
        uint slot = data.Load(UI.Textures + look.w * 4) & ~LinearTexture;
        color.a *= Letter(slot, at, uv, across * perPixel, along * perPixel, asfloat(tail.w), corners.x, corners.y, step);
    }
    else if (tail.z == KindShadow)
    {
        float round_ = min(corners.x, min(rect.z, rect.w) * 0.5f), sigma = asfloat(tail.w);
        color.a *= sigma > 0.1f ? BlurredBox(p, rect.zw, round_, sigma) : Coverage(BoxDistance(p, rect.zw, round_));
        color.a *= 1.0f - Coverage(BoxDistance(input.local - uv.xy, uv.zw, min(corners.y, min(uv.z, uv.w) * 0.5f)));
    }
    else
    {
        if (tail.z == KindBackdrop)
        {
            if (UI.Backdrop == NoIndex)
                discard;
            color = float4(ToLinear(XGTextures[NonUniformResourceIndex(UI.Backdrop)].SampleLevel(XGSamplers[0], input.position.xy * UI.Pixel, 0.0f).rgb), 1.0f);
        }
        float corner = p.x < rect.z * 0.5f ? (p.y < rect.w * 0.5f ? corners.x : corners.w) : (p.y < rect.w * 0.5f ? corners.y : corners.z);
        corner = min(corner, min(rect.z, rect.w) * 0.5f);
        float distance = BoxDistance(p, rect.zw, corner);
        float outer = Coverage(distance);
        color *= texel;
        float4 outline = Unpack(look.y);
        float width = asfloat(look.z);
        if (outline.a > 0.0f && width > 0.0f)
        {
            float inner = Coverage(distance + width);
            float share = outline.a * (1.0f - inner);
            float alpha = share + color.a * (1.0f - share);
            color = float4(alpha > 0.0f ? (outline.rgb * share + color.rgb * color.a * (1.0f - share)) / alpha : 0.0f, alpha);
        }
        color.a *= outer;
    }

    color.a *= asfloat(data.Load(UI.Transforms + tail.x * 32 + 24));
    uint clip = tail.y;
    float viewPixel = max(length(float2(ddx(input.view.x), ddy(input.view.x))), length(float2(ddx(input.view.y), ddy(input.view.y))));
    [loop] for (int depth = 0; depth < 8 && clip != NoIndex; ++depth)
    {
        uint record = UI.Clips + clip * 80;
        float4 box = asfloat(data.Load4(record + 32));
        float4 axes = asfloat(data.Load4(record));
        float2 inside = Apply(axes, asfloat(data.Load2(record + 16)), input.view) - box.xy;
        uint2 more = data.Load2(record + 24);
        float edge = BoxDistance(inside, box.zw, min(asfloat(more.y), min(box.z, box.w) * 0.5f));
        float width = max(length(axes.xy) * viewPixel, 1e-5f);
        uint2 mask = data.Load2(record + 64);
        color.a *= saturate(0.5f - edge / width);
        if (asfloat(mask.y) > 0.0f)
            color.a *= smoothstep(0.0f, 1.0f, saturate(-edge / asfloat(mask.y)));
        if (mask.x != NoIndex)
        {
            float4 span = asfloat(data.Load4(record + 48));
            float2 perPixel = (span.zw - span.xy) / max(box.zw, 1e-6f);
            color.a *= MaskAt(mask.x, span.xy + inside * perPixel, abs(perPixel) * width);
        }
        clip = more.x;
    }
    if (color.a <= 0.0f)
        discard;
    return color;
}
