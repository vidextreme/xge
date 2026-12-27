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
};

[[vk::push_constant]] ConstantBuffer<UIConstants> UI : register(b0);

[[vk::binding(0, 0)]] Texture2D XGTextures[] : register(t0, space1);
[[vk::binding(1, 0)]] SamplerState XGSamplers[2] : register(s0, space1);

static const uint NoIndex = 0xFFFFFFFFu;
static const uint LinearTexture = 0x80000000u;
static const uint KindGlyph = 1;
static const uint KindDistanceGlyph = 2;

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

float4 Unpack(uint c)
{
    float4 color = float4(c & 0xFF, (c >> 8) & 0xFF, (c >> 16) & 0xFF, c >> 24) / 255.0f;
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

Varyings VSMain(uint id : SV_VertexID)
{
    ByteAddressBuffer data = XGBuffers[UI.Buffer];
    uint index = id / 6;
    uint corner = id % 6;
    float2 at = float2(corner == 1 || corner == 2 || corner == 4 ? 1.0f : 0.0f, corner == 2 || corner == 4 || corner == 5 ? 1.0f : 0.0f);
    uint offset = UI.Primitives + index * 80;
    float4 rect = asfloat(data.Load4(offset));
    uint3 tail = data.Load3(offset + 64);
    uint transform = UI.Transforms + tail.x * 32;
    float4 axes = asfloat(data.Load4(transform));
    float2 origin = asfloat(data.Load2(transform + 16));

    float2 local = rect.xy + at * rect.zw;
    if (tail.z != KindGlyph)
    {
        float2 pixel = 1.0f / max(float2(length(axes.xy), length(axes.zw)), 1e-4f);
        local += (at * 2.0f - 1.0f) * pixel;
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
    uint offset = UI.Primitives + input.index * 80;
    float4 rect = asfloat(data.Load4(offset));
    float4 uv = asfloat(data.Load4(offset + 16));
    float4 corners = asfloat(data.Load4(offset + 32));
    uint4 look = data.Load4(offset + 48);
    uint4 tail = data.Load4(offset + 64);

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
    if (tail.z == KindGlyph)
        color.a *= texel.a;
    else if (tail.z == KindDistanceGlyph)
        color.a *= Coverage((0.5f - texel.a) * asfloat(tail.w));
    else
    {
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
        uint record = UI.Clips + clip * 48;
        float4 box = asfloat(data.Load4(record + 32));
        float4 axes = asfloat(data.Load4(record));
        float2 inside = Apply(axes, asfloat(data.Load2(record + 16)), input.view) - box.xy;
        uint2 more = data.Load2(record + 24);
        float edge = BoxDistance(inside, box.zw, min(asfloat(more.y), min(box.z, box.w) * 0.5f));
        color.a *= saturate(0.5f - edge / max(length(axes.xy) * viewPixel, 1e-5f));
        clip = more.x;
    }
    if (color.a <= 0.0f)
        discard;
    return color;
}
