// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// The meshlet benchmark of xgRenderDeviceVerify (MeshletBench.cpp). A cluster is one meshlet of one listed instance:
// cluster = place in the instance list * MeshletCount + meshlet. CSMeshletTest writes the triangles each visible cluster
// has, CSMeshletCount sums them, CSMeshletEmit writes the index list and the draw arguments. An index is
// cluster * 64 + local vertex, from which VSMeshlet reads the instance and the vertex. VSWhole draws the same mesh with
// the fixed vertex path. With occlusion the test runs twice a frame, as in cull.occlusion.hlsl.
#include "buffer.common.hlsli"

struct Constants
{
    row_major float4x4 ViewProjection;
    uint Instances;
    uint List;
    uint Meshlets;
    uint MeshletVertices;
    uint MeshletTriangles;
    uint Vertices;
    uint MeshletCount;
    uint ClusterCount;
    uint View;
    uint Work;
    uint Indices;
    uint Arguments;
    uint Tests;
};

[[vk::push_constant]] ConstantBuffer<Constants> _constants : register(b0);

static const uint InstanceStride = 48;
static const uint MeshletStride = 48;
static const uint VertexStride = 24;
static const uint TestFrustum = 1;
static const uint TestCone = 2;
static const uint TestEarly = 4;
static const uint TestLate = 8;

// As in cull.occlusion.hlsl, but History has one uint per cluster.
struct XGOcclusionConstants
{
    float4 ViewProjection[4];
    uint History;
    uint Pyramid;
    uint Late;
    uint TakeAll;
    uint Width;
    uint Height;
    uint LevelCount;
    uint Reserved;
    uint4 Levels[4];
};

[[vk::binding(0, 1)]] ConstantBuffer<XGOcclusionConstants> XGOcclusion : register(b1);

// Nothing of the world box can pass the depth test against the pyramid's depths. Boxes that reach the near plane never are.
bool Hidden(float3 low, float3 high)
{
    float2 from = 1e30f;
    float2 to = -1e30f;
    float nearest = 1e30f;
    for (uint corner = 0; corner < 8; ++corner)
    {
        float4 p = float4((corner & 1) != 0 ? high.x : low.x, (corner & 2) != 0 ? high.y : low.y, (corner & 4) != 0 ? high.z : low.z, 1.0f);
        float4 clip = p.x * XGOcclusion.ViewProjection[0] + p.y * XGOcclusion.ViewProjection[1] + p.z * XGOcclusion.ViewProjection[2] + XGOcclusion.ViewProjection[3];
        if (clip.w <= 0.0f || clip.z <= 0.0f)
            return false;
        float size = abs(p.x * XGOcclusion.ViewProjection[0].z) + abs(p.y * XGOcclusion.ViewProjection[1].z) + abs(p.z * XGOcclusion.ViewProjection[2].z)
            + abs(XGOcclusion.ViewProjection[3].z);
        float2 place = float2(clip.x, -clip.y) / clip.w;
        from = min(from, place);
        to = max(to, place);
        nearest = min(nearest, (clip.z - size * 1e-6f) / clip.w);
    }
    float2 view = float2(XGOcclusion.Width, XGOcclusion.Height);
    uint2 first = uint2(clamp(floor((from * 0.5f + 0.5f) * view) - 1.0f, 0.0f, view - 1.0f));
    uint2 last = uint2(clamp(floor((to * 0.5f + 0.5f) * view) + 1.0f, 0.0f, view - 1.0f));
    uint span = max(last.x - first.x, last.y - first.y);
    uint shift = span <= 4 ? 1 : firstbithigh(span - 1);
    shift = min(shift, XGOcclusion.LevelCount);
    uint offset = XGOcclusion.Levels[(shift - 1) / 4][(shift - 1) % 4];
    uint rowTexels = (XGOcclusion.Width + (1u << shift) - 1) >> shift;
    first >>= shift;
    last >>= shift;
    float farthest = 0.0f;
    for (uint y = first.y; y <= last.y; ++y)
        for (uint x = first.x; x <= last.x; ++x)
            farthest = max(farthest, asfloat(XGBuffers[XGOcclusion.Pyramid].Load(offset + (y * rowTexels + x) * 4)));
    return nearest > farthest;
}

uint Blocks() { return (_constants.ClusterCount + 63) / 64; }
uint BlockOffset(uint block) { return (_constants.ClusterCount + block) * 4; }
uint PageOffset(uint page) { return (_constants.ClusterCount + Blocks() + page) * 4; }

struct Transform
{
    float4 Rows[3];
};

Transform LoadTransform(uint place)
{
    uint base = XGBuffers[_constants.List].Load(place * 4) * InstanceStride;
    Transform transform;
    transform.Rows[0] = asfloat(XGBuffers[_constants.Instances].Load4(base));
    transform.Rows[1] = asfloat(XGBuffers[_constants.Instances].Load4(base + 16));
    transform.Rows[2] = asfloat(XGBuffers[_constants.Instances].Load4(base + 32));
    return transform;
}

float3 Direction(Transform transform, float3 v)
{
    return v.x * transform.Rows[0].xyz + v.y * transform.Rows[1].xyz + v.z * transform.Rows[2].xyz;
}

float3 Point(Transform transform, float3 v)
{
    return Direction(transform, v) + float3(transform.Rows[0].w, transform.Rows[1].w, transform.Rows[2].w);
}

bool Visible(uint cluster)
{
    if (_constants.Tests == 0)
        return true;
    Transform transform = LoadTransform(cluster / _constants.MeshletCount);
    uint record = (cluster % _constants.MeshletCount) * MeshletStride;
    float4 sphere = asfloat(XGBuffers[_constants.Meshlets].Load4(record + 16));
    float4 cone = asfloat(XGBuffers[_constants.Meshlets].Load4(record + 32));
    float3 center = Point(transform, sphere.xyz);
    float scale = length(transform.Rows[0].xyz);
    float radius = sphere.w * scale * 1.0001f;
    if ((_constants.Tests & TestFrustum) != 0)
        for (uint i = 0; i < 6; ++i)
        {
            float4 plane = asfloat(XGBuffers[_constants.View].Load4(i * 16));
            if (dot(center, plane.xyz) + plane.w < -radius * length(plane.xyz))
                return false;
        }
    if ((_constants.Tests & TestCone) != 0 && cone.w > 0.0f)
    {
        float3 away = center - asfloat(XGBuffers[_constants.View].Load3(96));
        float3 axis = Direction(transform, cone.xyz) / scale;
        if (dot(away, axis) >= sqrt(saturate(1.0f - cone.w * cone.w)) * length(away) + radius)
            return false;
    }
    return true;
}

[numthreads(64, 1, 1)]
void CSMeshletTest(uint3 id : SV_DispatchThreadID)
{
    if (id.x >= _constants.ClusterCount)
        return;
    uint triangles = 0;
    bool take = Visible(id.x);
    if ((_constants.Tests & (TestEarly | TestLate)) != 0)
    {
        bool remembered = XGOcclusion.TakeAll != 0 || XGRWBuffers[XGOcclusion.History].Load(id.x * 4) == 1;
        if ((_constants.Tests & TestEarly) != 0)
            take = take && remembered;
        else
        {
            bool drawn = take && remembered;
            if (take)
            {
                Transform transform = LoadTransform(id.x / _constants.MeshletCount);
                float4 sphere = asfloat(XGBuffers[_constants.Meshlets].Load4((id.x % _constants.MeshletCount) * MeshletStride + 16));
                float3 center = Point(transform, sphere.xyz);
                float radius = sphere.w * length(transform.Rows[0].xyz) * 1.0001f;
                take = !Hidden(center - radius, center + radius);
            }
            XGRWBuffers[XGOcclusion.History].Store(id.x * 4, take ? 1 : 0);
            take = take && !drawn;
        }
    }
    if (take)
        triangles = XGBuffers[_constants.Meshlets].Load((id.x % _constants.MeshletCount) * MeshletStride + 12);
    XGRWBuffers[_constants.Work].Store(id.x * 4, triangles);
}

groupshared uint _sums[64];

[numthreads(64, 1, 1)]
void CSMeshletCount(uint3 id : SV_DispatchThreadID, uint3 page : SV_GroupID, uint index : SV_GroupIndex)
{
    uint sum = 0;
    if (id.x < Blocks())
        for (uint i = id.x * 64; i < min(id.x * 64 + 64, _constants.ClusterCount); ++i)
            sum += XGRWBuffers[_constants.Work].Load(i * 4);
    _sums[index] = sum;
    GroupMemoryBarrierWithGroupSync();
    uint before = 0;
    for (uint k = 0; k < index; ++k)
        before += _sums[k];
    if (id.x < Blocks())
        XGRWBuffers[_constants.Work].Store(BlockOffset(id.x), before);
    if (index == 63)
        XGRWBuffers[_constants.Work].Store(PageOffset(page.x), before + sum);
}

groupshared uint _ends[64];

// One group per 64 clusters. Its threads take the group's triangles in turn, so neighbours write next to each other.
[numthreads(64, 1, 1)]
void CSMeshletEmit(uint3 id : SV_DispatchThreadID, uint3 group : SV_GroupID, uint index : SV_GroupIndex)
{
    _sums[index] = id.x < _constants.ClusterCount ? XGRWBuffers[_constants.Work].Load(id.x * 4) : 0;
    GroupMemoryBarrierWithGroupSync();
    uint end = 0;
    for (uint k = 0; k <= index; ++k)
        end += _sums[k];
    _ends[index] = end;
    GroupMemoryBarrierWithGroupSync();
    if (id.x == 0)
    {
        uint total = 0;
        for (uint page = 0; page < (Blocks() + 63) / 64; ++page)
            total += XGRWBuffers[_constants.Work].Load(PageOffset(page));
        XGRWBuffers[_constants.Arguments].Store4(0, uint4(total * 3, 1, 0, 0));
        XGRWBuffers[_constants.Arguments].Store(16, 0);
    }
    uint count = _ends[63];
    if (count == 0)
        return;
    uint first = XGRWBuffers[_constants.Work].Load(BlockOffset(group.x));
    for (uint before = 0; before < group.x / 64; ++before)
        first += XGRWBuffers[_constants.Work].Load(PageOffset(before));
    for (uint t = index; t < count; t += 64)
    {
        uint place = 0;
        for (uint step = 32; step != 0; step >>= 1)
            if (_ends[place + step - 1] <= t)
                place += step;
        uint cluster = group.x * 64 + place;
        uint source = XGBuffers[_constants.Meshlets].Load((cluster % _constants.MeshletCount) * MeshletStride + 8);
        uint corners = XGBuffers[_constants.MeshletTriangles].Load((source + t - (place == 0 ? 0 : _ends[place - 1])) * 4);
        XGRWBuffers[_constants.Indices].Store3((first + t) * 12, cluster * 64 + uint3(corners & 0xFF, (corners >> 8) & 0xFF, corners >> 16));
    }
}

struct Pixel
{
    float4 position : SV_Position;
    [[vk::location(0)]] float3 normal : NORMAL;
};

Pixel Project(Transform transform, float3 position, float3 normal)
{
    Pixel output;
    precise float4 clip = mul(float4(Point(transform, position), 1.0f), _constants.ViewProjection);
    output.position = clip;
    output.normal = Direction(transform, normal);
    return output;
}

struct Vertex
{
    [[vk::location(0)]] float3 position : POSITION;
    [[vk::location(1)]] float3 normal : NORMAL;
    uint instance : SV_InstanceID;
};

Pixel VSWhole(Vertex input)
{
    return Project(LoadTransform(input.instance), input.position, input.normal);
}

Pixel VSMeshlet(uint id : SV_VertexID)
{
    uint cluster = id / 64;
    uint first = XGBuffers[_constants.Meshlets].Load((cluster % _constants.MeshletCount) * MeshletStride);
    uint vertex = XGBuffers[_constants.MeshletVertices].Load((first + id % 64) * 4) * VertexStride;
    return Project(LoadTransform(cluster / _constants.MeshletCount), asfloat(XGBuffers[_constants.Vertices].Load3(vertex)),
        asfloat(XGBuffers[_constants.Vertices].Load3(vertex + 12)));
}

float4 PSMeshlet(Pixel input) : SV_Target
{
    float3 normal = normalize(input.normal);
    return float4(normal * 0.4f + 0.5f, 1.0f) * (0.3f + 0.7f * saturate(dot(normal, float3(0.48f, 0.6f, -0.64f))));
}
