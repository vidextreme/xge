// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// SDAO (shifted disc ambient occlusion), the first pass of xg.AmbientOcclusion. Points are spread through the sphere that touches the
// surface at the pixel from outside; its center is projected once, so on screen the points are a disc shifted along the normal. Each
// asks whether something is in front of it; those outside the picture don't count. A surface seen from
// its back counts as facing the view. The shifted disc is the author's of 2009 (my-pseudocode-life.blogspot.com, "No projection
// but proper SSAO"); the touching sphere is also that of "Volumetric Ambient Occlusion" (Szirmay-Kalos et al., 2010).
// Writes the light that is left (red) and the pixel's sides for the blur (green).
// Inputs: 0 depth, 1 the G-buffer normal (alpha 0: nothing drawn), or none: then the normal is that of the depth around the pixel.
#include "../include/sdao.common.hlsli"

#define Radius XGParams[3].z
#define SampleCount uint(XGParams[3].w)
#define Intensity XGParams[4].x
#define Contrast XGParams[4].y
#define Bias XGParams[4].z
#define Hardness XGParams[4].w
#define FalloffStart XGParams[5].x
#define FalloffDistance XGParams[5].y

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

XGFullscreenOutput VSMain(uint id : SV_VertexID)
{
    return XGFullscreenVS(id);
}

float Noise(float2 pixel)
{
    return frac(52.9829189f * frac(dot(pixel, float2(0.06711056f, 0.00583715f))));
}

float3 RandomDirection(float2 pixel)
{
    float angle = Noise(pixel) * 6.2831853f;
    float z = Noise(pixel + 47.0f) * 2.0f - 1.0f;
    float across = sqrt(1.0f - z * z);
    return float3(across * cos(angle), across * sin(angle), z);
}

float4 SidesAt(int2 pixel, float z)
{
    int step = XGAoStep;
    float4 away = float4(XGAoDistance(0, pixel - int2(step, 0)), XGAoDistance(0, pixel + int2(step, 0)),
        XGAoDistance(0, pixel - int2(0, step)), XGAoDistance(0, pixel + int2(0, step))) - z;
    float4 off = min(abs(away), abs(away + away.yxwz));
    return saturate(1.3f - off / (0.011f * XGAoScale(z) * float(step)));
}

// How much something that lies in front of a point by this share of the radius counts.
float Blocked(float inFront)
{
    float bent = (inFront - Bias) * Hardness;
    float fade = 1.0f - saturate((inFront - FalloffStart) / FalloffDistance);
    return inFront > Bias ? fade * (1.0f - 1.0f / (1.0f + bent * bent)) : 0.0f;
}

float3 PositionAt(int2 pixel, float z)
{
    float2 ndc = (float2(pixel) + 0.5f) / XGAoSize * float2(2.0f, -2.0f) + float2(-1.0f, 1.0f);
    return float3(ndc * XGAoTangent * XGAoSpread(z), z);
}

// What grows evenly across the picture on a plane.
float Even(float z)
{
    return XGAoPerspective ? 1.0f / z : z;
}

// Of the plane through the pixel and one neighbour on each axis: the one on the side where the surface goes on, which the pixel after it
// lies in line with. Those outside the picture don't count.
float3 NormalFromDepth(int2 pixel, float3 position)
{
    static const int2 Sides[4] = { int2(-1, 0), int2(1, 0), int2(0, -1), int2(0, 1) };
    float3 along[2];
    [unroll] for (int axis = 0; axis < 2; ++axis)
    {
        int2 before = pixel + Sides[axis * 2];
        int2 after = pixel + Sides[axis * 2 + 1];
        float2 z = float2(XGAoDistance(0, before), XGAoDistance(0, after));
        float2 bend = abs(float2(2.0f * Even(z.x) - Even(XGAoDistance(0, before + Sides[axis * 2])),
            2.0f * Even(z.y) - Even(XGAoDistance(0, after + Sides[axis * 2 + 1]))) - Even(position.z));
        bool first = all(after < int2(XGAoSize)) ? all(before >= 0) && bend.x < bend.y : true;
        along[axis] = first ? position - PositionAt(before, z.x) : PositionAt(after, z.y) - position;
    }
    float3 normal = normalize(cross(along[0], along[1]));
    return dot(normal, XGAoPerspective ? position : float3(0.0f, 0.0f, 1.0f)) > 0.0f ? -normal : normal;
}

float4 PSMain(XGFullscreenOutput input) : SV_Target
{
    int2 at = int2(input.pos.xy);
    int2 pixel = at * XGAoStep;
    float4 stored = 0.0f;
    if (XGAoHasNormals)
        stored = XGTextures[NonUniformResourceIndex(XGInputIndex(1))].Load(int3(pixel, 0));
    else
        stored.a = XGTextures[NonUniformResourceIndex(XGInputIndex(0))].Load(int3(pixel, 0)).r < 1.0f ? 1.0f : 0.0f;
    if (stored.a <= 0.0f)
        return float4(1.0f, 0.0f, 0.0f, 1.0f);
    float z = XGAoDistance(0, pixel);
    float3 position = PositionAt(pixel, z);
    float3 normal = XGAoHasNormals ? float3(dot(stored.xyz, XGAoRight), dot(stored.xyz, XGAoUp), dot(stored.xyz, cross(XGAoRight, XGAoUp)))
        : NormalFromDepth(pixel, position);
    if (dot(normal, normalize(XGAoPerspective ? position : float3(0.0f, 0.0f, 1.0f))) > 0.2f)
        normal = -normal;

    float2 toPixels = float2(0.5f, -0.5f) * XGAoSize / XGAoTangent;
    float reach = Radius * 0.5f;
    float pixels = reach * toPixels.x / XGAoSpread(z);
    float share = min(1.0f, 0.5f * XGAoSize.y / pixels);
    float seen = saturate((pixels - 1.5f) / 2.5f);
    reach *= share;
    float3 center = position + normal * reach;
    float2 middle = center.xy / XGAoSpread(center.z) * toPixels + 0.5f * XGAoSize;
    float2 across = reach / XGAoSpread(center.z) * toPixels;
    float3 turn = RandomDirection(float2(at));
    float sum = 0.0f;
    float asked = 0.0f;
    uint count = SampleCount;
    [loop] for (uint i = 0; i < count; ++i)
    {
        float3 s = count == 8 ? Ball8[i & 7] : Ball16[i & 15];
        s -= 2.0f * dot(s, turn) * turn;
        float2 place = floor(middle + s.xy * across);
        float inside = all(place >= 0.0f) && all(place < XGAoSize) ? 1.0f : 0.0f;
        sum += inside * Blocked((center.z + reach * s.z - XGAoDistance(0, int2(place))) / (2.0f * reach));
        asked += inside;
    }
    float open = saturate(1.0f - sum / max(asked, 1.0f));
    float light = saturate(1.0f - Intensity * seen * (1.0f - pow(open, Contrast)));
    return float4(light, XGAoPackSides(SidesAt(pixel, z)), 0.0f, 1.0f);
}
