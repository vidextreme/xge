// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// The ambient occlusion benchmark of xgRenderDeviceVerify (AoBench.cpp). SDAO spreads points through the sphere that touches the
// surface at the pixel, projects its center once and asks per point whether something is in front of it. SSAO spreads points
// through the half sphere around the pixel and projects each. An occlusion pass writes the light that is left, the weights of the
// four sides for the blur (2 bits each) and the depth packed into two channels. PSAoTruth traces the scene's boxes and balls.
// Positions are in view space, x right, y up, z forward; depths are distances along z.
#include "buffer.common.hlsli"

[[vk::binding(0, 0)]] Texture2D XGTextures[] : register(t0, space1);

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
    float4 _eye;
    float4 _right;
    float4 _up;
    float4 _forward;
    // The size of the full picture.
    int2 _size;
    // How many pixels of it one pixel of the occlusion covers per axis.
    int _step;
    uint _depth;
    uint _normal;
    uint _source;
    uint _boxes;
    float _radius;
    // The tangents of half the field of view.
    float2 _tangent;
    float _near;
    float _far;
    // Shares of the radius: how far in front an occluder has to be, where it starts to fade and over how much.
    float _bias;
    float _fadeStart;
    float _fadeWidth;
    float _sharpness;
    float _power;
    float _intensity;
    float2 _pad;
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
    [[vk::location(0)]] float3 normal : TEXCOORD0;
};

Pixel VSAoScene(Vertex input)
{
    uint index = XGBuffers[_constants.List].Load((_constants.ListOffset + input.instance) * 4);
    float3 center = asfloat(XGBuffers[_constants.Instances].Load3(index * 32));
    float3 extent = asfloat(XGBuffers[_constants.Instances].Load3(index * 32 + 16));
    Pixel output;
    output.position = mul(float4(center + input.position * extent, 1.0f), _constants.ViewProjection);
    output.normal = input.normal;
    return output;
}

float4 PSAoNormal(Pixel input) : SV_Target
{
    return float4(normalize(input.normal), 1.0f);
}

float4 VSAoScreen(uint id : SV_VertexID) : SV_Position
{
    return float4(id == 1 ? 3.0f : -1.0f, id == 2 ? 3.0f : -1.0f, 1.0f, 1.0f);
}

float DepthAt(int2 pixel)
{
    float depth = XGTextures[_depth].Load(int3(clamp(pixel, 0, _size - 1), 0)).r;
    return _near * _far / (_far - depth * (_far - _near));
}

float3 PositionAt(int2 pixel, float depth)
{
    float2 ndc = (float2(pixel) + 0.5f) / float2(_size) * float2(2.0f, -2.0f) + float2(-1.0f, 1.0f);
    return float3(ndc * _tangent, 1.0f) * depth;
}

float2 ToPixel(float3 position)
{
    return (position.xy / (_tangent * position.z) * float2(0.5f, -0.5f) + 0.5f) * float2(_size);
}

float3 StoredNormal(int2 pixel)
{
    float3 n = XGTextures[_normal].Load(int3(pixel, 0)).xyz;
    return float3(dot(n, _right.xyz), dot(n, _up.xyz), dot(n, _forward.xyz));
}

// The normal of the plane through the pixel and its nearer neighbour on each axis.
float3 NormalFromDepth(int2 pixel, float3 position)
{
    float4 z = float4(DepthAt(pixel - int2(1, 0)), DepthAt(pixel + int2(1, 0)), DepthAt(pixel - int2(0, 1)), DepthAt(pixel + int2(0, 1)));
    float4 away = abs(z - position.z);
    float3 x = away.x < away.y ? position - PositionAt(pixel - int2(1, 0), z.x) : PositionAt(pixel + int2(1, 0), z.y) - position;
    float3 y = away.z < away.w ? position - PositionAt(pixel - int2(0, 1), z.z) : PositionAt(pixel + int2(0, 1), z.w) - position;
    float3 n = normalize(cross(x, y));
    return dot(n, position) > 0.0f ? -n : n;
}

float Noise(float2 pixel)
{
    return frac(52.9829189f * frac(dot(pixel, float2(0.06711056f, 0.00583715f))));
}

float3 RandomDirection(int2 at)
{
    float2 pixel = float2(at);
    float angle = Noise(pixel) * 6.2831853f;
    float z = Noise(pixel + 47.0f) * 2.0f - 1.0f;
    float across = sqrt(1.0f - z * z);
    return float3(across * cos(angle), across * sin(angle), z);
}

// Left, right, up, down: 1 where the surface goes on, 0 where it ends.
float4 SidesAt(int2 pixel, float z)
{
    float4 away = float4(DepthAt(pixel - int2(_step, 0)), DepthAt(pixel + int2(_step, 0)), DepthAt(pixel - int2(0, _step)), DepthAt(pixel + int2(0, _step))) - z;
    float4 bent = abs(away + away.yxwz);
    float4 off = min(abs(away), bent);
    return saturate(1.3f - off / (0.011f * z * float(_step)));
}

float PackSides(float4 sides)
{
    uint4 bits = uint4(round(saturate(sides) * 3.0f));
    return float(bits.x << 6 | bits.y << 4 | bits.z << 2 | bits.w) / 255.0f;
}

float4 UnpackSides(float packed)
{
    uint bits = uint(round(packed * 255.0f));
    return float4(bits >> 6 & 3, bits >> 4 & 3, bits >> 2 & 3, bits & 3) / 3.0f;
}

float2 PackDepth(float z)
{
    uint bits = uint(round(saturate(sqrt(z / _far)) * 65535.0f));
    return float2(bits >> 8, bits & 255) / 255.0f;
}

float UnpackDepth(float2 packed)
{
    float share = dot(round(packed * 255.0f), float2(256.0f, 1.0f)) / 65535.0f;
    return share * share * _far;
}

float4 Finish(int2 pixel, float z, float occlusion)
{
    float light = saturate(1.0f - _intensity * (1.0f - pow(saturate(1.0f - occlusion), _power)));
    return float4(light, PackSides(SidesAt(pixel, z)), PackDepth(z));
}

// How much an occluder that lies in front by this share of the radius counts.
float Blocked(float inFront)
{
    float bent = (inFront - _bias) * _sharpness;
    float fade = 1.0f - saturate((inFront - _fadeStart) / _fadeWidth);
    return inFront > _bias ? fade * (1.0f - 1.0f / (1.0f + bent * bent)) : 0.0f;
}

static const float3 Ball8[8] = 
{
    float3(0.328731f, 0.026238f, -0.086788f),
    float3(-0.340459f, 0.275723f, -0.524030f),
    float3(-0.015821f, -0.569679f, 0.233606f),
    float3(0.373675f, 0.602478f, -0.308304f),
    float3(-0.335686f, -0.021091f, 0.692691f),
    float3(0.664358f, -0.439706f, 0.072378f),
    float3(-0.264832f, 0.758002f, -0.631354f),
    float3(-0.409966f, -0.631966f, 0.551801f)
};
static const float3 Ball16[16] = 
{
    float3(0.229084f, 0.025099f, -0.023256f),
    float3(-0.302053f, 0.223116f, -0.370295f),
    float3(-0.044387f, -0.447881f, 0.231041f),
    float3(0.264755f, 0.482462f, -0.199073f),
    float3(-0.298265f, -0.012466f, 0.595417f),
    float3(0.495471f, -0.344721f, 0.103074f),
    float3(-0.242027f, 0.605901f, -0.455478f),
    float3(-0.357221f, -0.497317f, 0.483593f),
    float3(0.670123f, 0.301194f, -0.113524f),
    float3(-0.461469f, 0.180131f, -0.759014f),
    float3(0.257635f, -0.709012f, 0.290177f),
    float3(0.159429f, 0.807228f, -0.384474f),
    float3(-0.527003f, -0.230530f, 0.743774f),
    float3(0.834811f, -0.177319f, 0.041835f),
    float3(-0.486043f, 0.594271f, -0.695867f),
    float3(-0.192840f, -0.800157f, 0.512069f)
};
static const float3 Half16[16] = 
{
    float3(0.538125f, 0.185660f, -0.431920f),
    float3(0.137907f, 0.248642f, 0.443018f),
    float3(0.337150f, 0.567941f, -0.005790f),
    float3(-0.699981f, -0.045114f, -0.001997f),
    float3(0.068963f, -0.159831f, -0.854778f),
    float3(0.056099f, 0.006955f, -0.184335f),
    float3(-0.014654f, 0.140278f, 0.076204f),
    float3(0.010020f, -0.192422f, -0.034443f),
    float3(-0.357756f, -0.530197f, -0.435812f),
    float3(-0.316922f, 0.106361f, 0.015861f),
    float3(0.010350f, -0.586983f, 0.004629f),
    float3(-0.089729f, -0.494082f, 0.328790f),
    float3(0.711999f, -0.015469f, -0.091837f),
    float3(-0.053382f, 0.059676f, -0.541190f),
    float3(0.035268f, -0.063189f, 0.546027f),
    float3(-0.477611f, 0.284791f, -0.027172f)
};

bool Start(float4 at, out int2 pixel, out float3 p)
{
    pixel = int2(at.xy) * _step;
    float z = DepthAt(pixel);
    p = PositionAt(pixel, z);
    return z < _far * 0.99f;
}

float4 Sdao(float4 at, uint count, bool rebuilt)
{
    int2 pixel;
    float3 p;
    if (!Start(at, pixel, p))
        return float4(1.0f, 1.0f, PackDepth(_far));
    float3 n = rebuilt ? NormalFromDepth(pixel, p) : StoredNormal(pixel);
    float r = _radius * 0.5f;
    float3 center = p + n * r;
    float2 middle = ToPixel(center);
    float2 across = r / (_tangent * center.z) * float2(0.5f, -0.5f) * float2(_size);
    float3 turn = RandomDirection(int2(at.xy));
    float sum = 0.0f;
    [unroll] for (uint i = 0; i < count; ++i)
    {
        float3 s = count == 8 ? Ball8[i & 7] : Ball16[i];
        s -= 2.0f * dot(s, turn) * turn;
        float depth = DepthAt(int2(middle + s.xy * across));
        sum += Blocked((center.z + r * s.z - depth) / _radius);
    }
    return Finish(pixel, p.z, sum / float(count));
}

float4 Ssao(float4 at, uint count)
{
    int2 pixel;
    float3 p;
    if (!Start(at, pixel, p))
        return float4(1.0f, 1.0f, PackDepth(_far));
    float3 n = StoredNormal(pixel);
    float3 turn = RandomDirection(int2(at.xy));
    float open = 0.0f;
    [unroll] for (uint i = 0; i < count; ++i)
    {
        float3 s = Half16[count == 8 ? i * 2 : i];
        s -= 2.0f * dot(s, turn) * turn;
        s = dot(s, n) < 0.0f ? -s : s;
        float3 q = p + s * _radius;
        float inFront = max(q.z - DepthAt(int2(ToPixel(q))), 0.0f) / _radius;
        open += inFront < 1.6667f ? 1.0f / (1.0f + inFront * inFront * 56.25f) : 1.0f;
    }
    return Finish(pixel, p.z, 1.0f - open / float(count));
}

float4 PSAoSdao8(float4 at : SV_Position) : SV_Target { return Sdao(at, 8, false); }
float4 PSAoSdao16(float4 at : SV_Position) : SV_Target { return Sdao(at, 16, false); }
float4 PSAoRebuilt16(float4 at : SV_Position) : SV_Target { return Sdao(at, 16, true); }
float4 PSAoSsao8(float4 at : SV_Position) : SV_Target { return Ssao(at, 8); }
float4 PSAoSsao16(float4 at : SV_Position) : SV_Target { return Ssao(at, 16); }

// Averages 3x3 pixels, not across a side where the surface ends on either pixel's account.
float4 PSAoBlur(float4 at : SV_Position) : SV_Target
{
    int2 pixel = int2(at.xy);
    int2 last = (_size + _step - 1) / _step - 1;
    static const int2 Sides[4] = { int2(-1, 0), int2(1, 0), int2(0, -1), int2(0, 1) };
    float4 middle = XGTextures[_source].Load(int3(pixel, 0));
    float4 own = UnpackSides(middle.g);
    float4 near[4];
    float weights[4];
    float sum = middle.r * 0.5f;
    float weight = 0.5f;
    [unroll] for (int i = 0; i < 4; ++i)
    {
        near[i] = XGTextures[_source].Load(int3(clamp(pixel + Sides[i], 0, last), 0));
        weights[i] = own[i] * UnpackSides(near[i].g)[i ^ 1];
        sum += near[i].r * weights[i] * 0.4f;
        weight += weights[i] * 0.4f;
    }
    [unroll] for (int y = 2; y < 4; ++y)
    {
        [unroll] for (int x = 0; x < 2; ++x)
        {
            float4 corner = XGTextures[_source].Load(int3(clamp(pixel + Sides[x] + Sides[y], 0, last), 0));
            float w = max(weights[x] * UnpackSides(near[x].g)[y], weights[y] * UnpackSides(near[y].g)[x]) * 0.3f;
            sum += corner.r * w;
            weight += w;
        }
    }
    return float4(sum / weight, middle.gba);
}

// The full picture from half of it: the four nearest pixels, by how close their depth is.
float4 PSAoGrow(float4 at : SV_Position) : SV_Target
{
    int2 pixel = int2(at.xy);
    float z = DepthAt(pixel);
    int2 last = (_size + _step - 1) / _step - 1;
    int2 base = pixel / _step;
    float2 share = float2(pixel % _step) / float(_step);
    float sum = 0.0f;
    float weight = 0.0f;
    [unroll] for (int i = 0; i < 4; ++i)
    {
        int2 corner = int2(i & 1, i >> 1);
        float4 there = XGTextures[_source].Load(int3(min(base + corner, last), 0));
        float2 side = lerp(1.0f - share, share, float2(corner));
        float w = (side.x * side.y + 0.02f) / (0.0005f + abs(UnpackDepth(there.ba) - z) / z);
        sum += there.r * w;
        weight += w;
    }
    return float4(sum / weight, 0.0f, 0.0f, 1.0f);
}

uint Mixed(inout uint state)
{
    state = state * 747796405u + 2891336453u;
    uint word = ((state >> ((state >> 28u) + 4u)) ^ state) * 277803737u;
    return (word >> 22u) ^ word;
}

float Random(inout uint state)
{
    return float(Mixed(state) >> 8) / 16777216.0f;
}

// How far a ray gets before a box or ball, or limit.
float Trace(float3 from, float3 direction, float limit)
{
    float nearest = limit;
    float3 inverse = 1.0f / select(abs(direction) < 1e-7f, 1e-7f.xxx, direction);
    for (uint i = 0; i < _boxes; ++i)
    {
        float4 center = asfloat(XGBuffers[_constants.Instances].Load4(i * 32));
        float3 extent = asfloat(XGBuffers[_constants.Instances].Load3(i * 32 + 16));
        float3 away = from - center.xyz;
        if (center.w > 0.5f)
        {
            float b = dot(away, direction);
            float inside = b * b - dot(away, away) + extent.x * extent.x;
            float t = -b - sqrt(max(inside, 0.0f));
            if (inside > 0.0f && t > 1e-4f)
                nearest = min(nearest, t);
            continue;
        }
        float3 a = (-extent - away) * inverse;
        float3 b = (extent - away) * inverse;
        float enter = max(max(min(a.x, b.x), min(a.y, b.y)), min(a.z, b.z));
        float leave = min(min(max(a.x, b.x), max(a.y, b.y)), max(a.z, b.z));
        if (enter < leave && enter > 1e-4f)
            nearest = min(nearest, enter);
    }
    return nearest;
}

float4 PSAoTruth(float4 at : SV_Position) : SV_Target
{
    int2 pixel;
    float3 p;
    if (!Start(at, pixel, p))
        return 1.0f;
    float3 n = XGTextures[_normal].Load(int3(pixel, 0)).xyz;
    float3 world = _eye.xyz + _right.xyz * p.x + _up.xyz * p.y + _forward.xyz * p.z + n * (0.0015f * p.z);
    uint state = uint(pixel.y * _size.x + pixel.x) * 7919u + 13u;
    float sum = 0.0f;
    const uint rays = 256;
    for (uint i = 0; i < rays; ++i)
    {
        float angle = Random(state) * 6.2831853f;
        float z = Random(state) * 2.0f - 1.0f;
        float across = sqrt(1.0f - z * z);
        float3 direction = normalize(n * 1.0001f + float3(across * cos(angle), across * sin(angle), z));
        float t = Trace(world, direction, _radius) / _radius;
        sum += 1.0f - t * t;
    }
    return float4((1.0f - sum / float(rays)).xxx, 1.0f);
}
