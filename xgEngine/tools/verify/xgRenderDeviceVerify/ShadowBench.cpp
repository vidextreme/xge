// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// Measures shadows of point and spot lights in one atlas (device.shadow.hlsl): drawing 1, 8 and 48 tiles, culling their
// casters on the CPU and the GPU, and what reading the atlas costs a forward and a deferred pass. Every frame does all of
// it with its own timestamps, so everything sees the same GPU clock. Point lights are also drawn as two half spheres (a dual
// paraboloid) with as many texels as the six views, and all tiles with a vertex stage of their kind or one for both.
#include "rhi/xgRHI.h"
#include "scene/GpuCulling.h"
#include "xgMat4x4.h"
#include <algorithm>
#include <chrono>
#include <cmath>
#include <cstdio>
#include <cstring>
#include <random>
#include <string>
#include <vector>

#include "dxil.VSCaster.h"
#include "dxil.VSScene.h"
#include "dxil.VSScreen.h"
#include "dxil.PSLitLoad.h"
#include "dxil.PSLitGather.h"
#include "dxil.VSCurved.h"
#include "dxil.VSEither.h"
#include "dxil.PSLitCurved.h"
#include "dxil.PSDeferredCurved.h"
#include "dxil.PSNormal.h"
#include "dxil.PSDeferredLoad.h"
#include "dxil.PSDeferredGather.h"
#include "dxil.CSReset.h"
#include "dxil.CSCullTile.h"
#include "dxil.CSCullAll.h"
#include "spv.VSCaster.h"
#include "spv.VSScene.h"
#include "spv.VSScreen.h"
#include "spv.PSLitLoad.h"
#include "spv.PSLitGather.h"
#include "spv.VSCurved.h"
#include "spv.VSEither.h"
#include "spv.PSLitCurved.h"
#include "spv.PSDeferredCurved.h"
#include "spv.PSNormal.h"
#include "spv.PSDeferredLoad.h"
#include "spv.PSDeferredGather.h"
#include "spv.CSReset.h"
#include "spv.CSCullTile.h"
#include "spv.CSCullAll.h"
using namespace xg;

namespace {

    constexpr uint32_t Width = 1920;
    constexpr uint32_t Height = 1080;
    constexpr uint32_t AtlasSize = 4096;
    constexpr uint32_t SunSize = 2048;
    constexpr uint32_t LightCount = 8;
    constexpr uint32_t PointTiles = LightCount * 6;
    constexpr uint32_t CurvedTiles = LightCount * 2;
    constexpr uint32_t CurvedSize = 886;
    constexpr uint32_t Frames = 200;
    constexpr uint32_t WarmUp = 80;
    constexpr float NearPlane = 0.1f;
    constexpr float FarPlane = 200.0f;
    constexpr float FieldSize = 56.0f;

    struct Constants
    {
        float ViewProjection[16];
        uint32_t Instances;
        uint32_t List;
        uint32_t ListOffset;
        uint32_t Tiles;
        uint32_t Atlas;
        uint32_t Depth;
        uint32_t Normal;
        uint32_t Casting;
        uint32_t Output;
        uint32_t InstanceCount;
        uint32_t Tile;
        uint32_t TileCount;
    };
    static_assert(sizeof(Constants) <= 128, "push constants");

    struct FrameConstants
    {
        float Eye[4];
        float Right[4];
        float Up[4];
        float Forward[4];
        float Screen[4];
        struct { float PositionRange[4]; float Color[4]; } Lights[LightCount];
    };

    struct Vertex
    {
        float Position[3];
        float Normal[3];
    };

    struct Instance
    {
        float Center[3];
        float Scale;
        float Stretch[4];
    };

    struct Tile
    {
        float Matrix[16];
        float X;
        float Y;
        float Size;
        float Offset;
        float Planes[6][4];
    };
    static_assert(sizeof(Tile) == 176, "Tile is read by shaders");

    struct Casters
    {
        uint32_t First = 0;
        uint32_t Count = 0;
    };

    struct TileSet
    {
        std::vector<Tile> Tiles;
        std::vector<Casters> Lists;
    };

    struct Scene
    {
        const char* Name;
        uint32_t Objects;
        uint32_t Around;
        uint32_t Down;
        float Range;
        bool Crowded;
        bool Walls = false;
    };

    double Now()
    {
        return std::chrono::duration<double, std::milli>(std::chrono::steady_clock::now().time_since_epoch()).count();
    }

    double Median(std::vector<double> values)
    {
        std::sort(values.begin(), values.end());
        return values.empty() ? 0.0 : values[values.size() / 2];
    }

    Tile MakeTile(const Vec3& eye, const Vec3& direction, const Vec3& up, float halfTangent, float range, uint32_t x, uint32_t y, uint32_t size)
    {
        Tile tile = {};
        const float tangent = halfTangent * static_cast<float>(size) / static_cast<float>(size - 6);
        const Mat4x4 matrix = Mat4x4::LookAtLH(eye, eye + direction, up) * Mat4x4::PerspectiveFovLH(2.0f * std::atan(tangent), 1.0f, 0.05f, range);
        std::memcpy(tile.Matrix, &matrix, sizeof(tile.Matrix));
        rg::BuildCullPlanes(tile.Matrix, tile.Planes);
        tile.X = static_cast<float>(x);
        tile.Y = static_cast<float>(y);
        tile.Size = static_cast<float>(size);
        tile.Offset = 2.0f * tangent / static_cast<float>(size) * 1.5f;
        return tile;
    }

    // A half sphere around axis: Matrix has right, up, axis and the light's place with its range as rows. The planes are the
    // half space and the box of the range.
    Tile MakeCurvedTile(const Vec3& eye, const Vec3& axis, const Vec3& up, float range, uint32_t x, uint32_t y)
    {
        Tile tile = {};
        const Vec3 right = Cross(up, axis);
        const Vec3 rows[4] = { right, up, axis, eye };
        for (int r = 0; r < 4; ++r)
        {
            tile.Matrix[r * 4] = rows[r].x;
            tile.Matrix[r * 4 + 1] = rows[r].y;
            tile.Matrix[r * 4 + 2] = rows[r].z;
        }
        tile.Matrix[15] = range;
        const Vec3 normals[6] = { axis, axis * -1.0f, right, right * -1.0f, up, up * -1.0f };
        for (int p = 0; p < 6; ++p)
        {
            const float reach = p == 0 ? range * 6.0f / CurvedSize : range;
            const float plane[4] = { normals[p].x, normals[p].y, normals[p].z, reach - Dot(normals[p], eye) };
            std::memcpy(tile.Planes[p], plane, sizeof(plane));
        }
        tile.X = static_cast<float>(x);
        tile.Y = static_cast<float>(y);
        tile.Size = static_cast<float>(CurvedSize);
        tile.Offset = 4.0f / CurvedSize * 1.5f;
        return tile;
    }

    // A curved tile's matrix as VSEither takes it.
    void EitherMatrix(const Tile& tile, float matrix[16])
    {
        const float range = tile.Matrix[15];
        const float* eye = tile.Matrix + 12;
        for (int axis = 0; axis < 3; ++axis)
        {
            const float* row = tile.Matrix + axis * 4;
            for (int k = 0; k < 3; ++k)
                matrix[k * 4 + axis] = row[k] / range;
            matrix[12 + axis] = -(row[0] * eye[0] + row[1] * eye[1] + row[2] * eye[2]) / range;
        }
        matrix[3] = matrix[7] = matrix[11] = 0.0f;
        matrix[15] = -(tile.Size - 6.0f) / tile.Size;
    }

    class Bench
    {
    public:
        explicit Bench(rhi::Device& device) : _device(device) {}

        bool Initialize()
        {
            const bool dxil = _device.GetCapabilities().Shaders == ShaderFormat::DXIL;
            auto code = [dxil](const auto& dx, const auto& spirv) {
                return dxil ? rhi::ShaderBytecode{ dx, sizeof(dx) } : rhi::ShaderBytecode{ spirv, sizeof(spirv) };
            };
            _reset = _device.CreateComputePipeline({ code(_dxilCSReset, _spvCSReset), "Cull Reset" });
            _cullTile = _device.CreateComputePipeline({ code(_dxilCSCullTile, _spvCSCullTile), "Cull Tile" });
            _cullAll = _device.CreateComputePipeline({ code(_dxilCSCullAll, _spvCSCullAll), "Cull All Tiles" });
            const rhi::VertexAttribute attributes[2] = { { 0, rhi::Format::R32G32B32Float, 0, "POSITION0" }, { 1, rhi::Format::R32G32B32Float, 12, "NORMAL0" } };
            rhi::GraphicsPipelineDesc desc;
            desc.DepthFormat = rhi::Format::D32Float;
            desc.DepthTest = true;
            desc.DepthWrite = true;
            desc.DebugName = "Tile Clear";
            desc.VS = code(_dxilVSScreen, _spvVSScreen);
            _clear = _device.CreateGraphicsPipeline(desc);
            desc.VertexStride = sizeof(Vertex);
            desc.Attributes = attributes;
            desc.AttributeCount = 2;
            desc.VS = code(_dxilVSCaster, _spvVSCaster);
            desc.DebugName = "Casters";
            desc.DepthBias = 1;
            desc.DepthBiasSlope = 1.5f;
            _caster = _device.CreateGraphicsPipeline(desc);
            desc.VS = code(_dxilVSCurved, _spvVSCurved);
            _curvedCaster = _device.CreateGraphicsPipeline(desc);
            desc.VS = code(_dxilVSEither, _spvVSEither);
            _eitherCaster = _device.CreateGraphicsPipeline(desc);
            desc.DepthBias = 0;
            desc.DepthBiasSlope = 0.0f;
            desc.VS = code(_dxilVSScene, _spvVSScene);
            desc.ColorFormat = rhi::Format::RGBA8Unorm;
            desc.DebugName = "Forward";
            desc.PS = code(_dxilPSLitLoad, _spvPSLitLoad);
            _forward[0] = _device.CreateGraphicsPipeline(desc);
            desc.PS = code(_dxilPSLitGather, _spvPSLitGather);
            _forward[1] = _device.CreateGraphicsPipeline(desc);
            desc.PS = code(_dxilPSLitCurved, _spvPSLitCurved);
            _forward[2] = _device.CreateGraphicsPipeline(desc);
            desc.PS = code(_dxilPSNormal, _spvPSNormal);
            desc.ColorFormat = rhi::Format::RGBA16Float;
            _geometry = _device.CreateGraphicsPipeline(desc);
            rhi::GraphicsPipelineDesc screen;
            screen.VS = code(_dxilVSScreen, _spvVSScreen);
            screen.ColorFormat = rhi::Format::RGBA8Unorm;
            screen.DebugName = "Deferred";
            screen.PS = code(_dxilPSDeferredLoad, _spvPSDeferredLoad);
            _deferred[0] = _device.CreateGraphicsPipeline(screen);
            screen.PS = code(_dxilPSDeferredGather, _spvPSDeferredGather);
            _deferred[1] = _device.CreateGraphicsPipeline(screen);
            screen.PS = code(_dxilPSDeferredCurved, _spvPSDeferredCurved);
            _deferred[2] = _device.CreateGraphicsPipeline(screen);

            const rhi::TextureUsage depth = rhi::TextureUsage::DepthTarget | rhi::TextureUsage::Sampled;
            const rhi::TextureUsage color = rhi::TextureUsage::ColorTarget | rhi::TextureUsage::Sampled | rhi::TextureUsage::CopySrc;
            _atlas = Target(AtlasSize, AtlasSize, rhi::Format::D32Float, depth, "Atlas");
            _curvedAtlas = Target(AtlasSize, AtlasSize, rhi::Format::D32Float, depth, "Curved Atlas");
            _spare = Target(AtlasSize, AtlasSize, rhi::Format::D32Float, depth, "Spare Atlas");
            _sun = Target(SunSize, SunSize, rhi::Format::D32Float, depth, "Sun");
            _depth = Target(Width, Height, rhi::Format::D32Float, depth, "Bench Depth");
            _color = Target(Width, Height, rhi::Format::RGBA8Unorm, color, "Bench Color");
            _normal = Target(Width, Height, rhi::Format::RGBA16Float, color, "Bench Normal");
            return _reset && _cullTile && _cullAll && _clear && _caster && _curvedCaster && _eitherCaster && _forward[0] && _forward[1] && _forward[2] && _geometry
                && _deferred[0] && _deferred[1] && _deferred[2] && _curvedAtlas.Handle
                && _atlas.Handle && _spare.Handle && _sun.Handle && _depth.Handle && _color.Handle && _normal.Handle && _device.GetCapabilities().Timestamps;
        }

        bool Run(const Scene& scene, const char* backend, bool save)
        {
            BuildMeshes(scene);
            BuildInstances(scene);
            FrameConstants frame = {};
            BuildLights(scene, frame);

            const Vec3 eye(0.0f, 9.0f, -FieldSize * 0.5f - 4.0f);
            const Vec3 target(0.0f, 0.0f, -4.0f);
            const float tangent = std::tan(0.5f);
            const Mat4x4 view = Mat4x4::LookAtLH(eye, target, Vec3(0.0f, 1.0f, 0.0f));
            const Mat4x4 camera = view * Mat4x4::PerspectiveFovLH(1.0f, static_cast<float>(Width) / Height, NearPlane, FarPlane);
            const float aspect = static_cast<float>(Width) / Height;
            for (int k = 0; k < 3; ++k)
            {
                frame.Right[k] = view[k][0] * tangent * aspect;
                frame.Up[k] = view[k][1] * tangent;
                frame.Forward[k] = view[k][2];
            }
            frame.Eye[0] = eye.x;
            frame.Eye[1] = eye.y;
            frame.Eye[2] = eye.z;
            frame.Eye[3] = NearPlane;
            frame.Right[3] = FarPlane;
            frame.Screen[0] = 1.0f / Width;
            frame.Screen[1] = 1.0f / Height;
            frame.Screen[2] = 1.0f / AtlasSize;

            std::vector<uint32_t> list;
            const double before = Now();
            constexpr int Repeats = 20;
            for (int i = 0; i < Repeats; ++i)
            {
                list.clear();
                CullTiles(_points, list);
            }
            const double cpuCull = (Now() - before) / Repeats;
            CullTiles(_spots, list);
            CullTiles(_curved, list);
            CullTiles(_curvedSideways, list);
            float planes[6][4];
            rg::BuildCullPlanes(&camera[0][0], planes);
            const Casters inView = Cull(planes, list);
            const Mat4x4 sun = Mat4x4::LookAtLH(Vec3(30.0f, 50.0f, -30.0f), Vec3(0.0f, 0.0f, 0.0f), Vec3(0.0f, 1.0f, 0.0f))
                * Mat4x4::OrthographicLH(FieldSize * 1.5f, FieldSize * 1.5f, 0.1f, 130.0f);
            rg::BuildCullPlanes(&sun[0][0], planes);
            const Casters inSun = Cull(planes, list);
            const uint32_t ground = static_cast<uint32_t>(list.size());
            list.push_back(static_cast<uint32_t>(_instances.size() - 1));

            const rhi::BufferUsage read = rhi::BufferUsage::Storage | rhi::BufferUsage::CopyDst;
            const rhi::BufferHandle vertices = Upload(_vertices.data(), _vertices.size() * sizeof(Vertex), rhi::BufferUsage::Vertex | rhi::BufferUsage::CopyDst, rhi::BufferState::Vertex);
            const rhi::BufferHandle indices = Upload(_indices.data(), _indices.size() * 4, rhi::BufferUsage::Index | rhi::BufferUsage::CopyDst, rhi::BufferState::Index);
            const rhi::BufferHandle instances = Upload(_instances.data(), _instances.size() * sizeof(Instance), read, rhi::BufferState::ShaderRead);
            const rhi::BufferHandle lists = Upload(list.data(), list.size() * 4, read, rhi::BufferState::ShaderRead);
            const rhi::BufferHandle tiles = Upload(_points.Tiles.data(), _points.Tiles.size() * sizeof(Tile), read, rhi::BufferState::ShaderRead);
            const rhi::BufferHandle curvedTiles = Upload(_curved.Tiles.data(), _curved.Tiles.size() * sizeof(Tile), read, rhi::BufferState::ShaderRead);
            const rhi::BufferHandle sidewaysTiles = Upload(_curvedSideways.Tiles.data(), _curvedSideways.Tiles.size() * sizeof(Tile), read, rhi::BufferState::ShaderRead);
            const uint64_t outputBytes = 256 + static_cast<uint64_t>(PointTiles) * _instances.size() * 4;
            const rhi::BufferHandle output = Create({ outputBytes, rhi::BufferUsage::StorageWrite | rhi::BufferUsage::CopySrc, rhi::MemoryKind::Device, "Culled" });
            const rhi::BufferHandle counts = Create({ 512, rhi::BufferUsage::CopyDst, rhi::MemoryKind::Readback, "Counts" });
            const uint32_t pitch = rhi::ReadbackPitch(rhi::Format::RGBA8Unorm, Width);
            const uint64_t picture = (static_cast<uint64_t>(pitch) * Height + rhi::ReadbackPlacementAlignment - 1) / rhi::ReadbackPlacementAlignment * rhi::ReadbackPlacementAlignment;
            constexpr uint32_t Pictures = 10;
            const rhi::BufferHandle pixels = Create({ picture * Pictures, rhi::BufferUsage::CopyDst, rhi::MemoryKind::Readback, "Pixels" });
            if (!vertices || !indices || !instances || !lists || !tiles || !curvedTiles || !sidewaysTiles || !output || !counts || !pixels || !_device.Flush())
                return false;

            Constants constants = {};
            constants.Instances = _device.BufferIndex(instances);
            constants.List = _device.BufferIndex(lists);
            constants.Tiles = _device.BufferIndex(tiles);
            constants.Atlas = _device.BindlessIndex(_atlas.Handle);
            constants.Depth = _device.BindlessIndex(_depth.Handle);
            constants.Normal = _device.BindlessIndex(_normal.Handle);
            constants.Output = _device.BufferIndex(output);
            constants.InstanceCount = static_cast<uint32_t>(_instances.size() - 1);
            constants.TileCount = PointTiles;

            std::vector<std::string> names;
            std::vector<std::vector<double>> times;
            std::vector<double> recordInstanced;
            std::vector<double> recordSingle;
            uint64_t firstFrame = 0;
            for (uint32_t number = 0; number < Frames; ++number)
            {
                if (number == WarmUp)
                    firstFrame = _device.FrameIndex();
                const bool last = number + 1 == Frames;
                rhi::CommandList* commands = _device.BeginCommands();
                if (!commands)
                    return false;
                uint32_t part = 0;
                auto timed = [&](const char* name, auto&& work) {
                    commands->WriteTimestamp();
                    work();
                    commands->WriteTimestamp();
                    if (number == 0)
                    {
                        names.push_back(name);
                        times.emplace_back();
                    }
                    ++part;
                };
                auto bind = [&](rhi::PipelineHandle pipeline) {
                    commands->BindPipeline(pipeline);
                    commands->SetPassConstants(&frame, sizeof(frame));
                    commands->BindVertexBuffer(vertices, 0);
                    commands->BindIndexBuffer(indices, 0, IndexFormat::UInt32);
                };
                auto draw = [&](const Casters& casters, bool single) {
                    constants.ListOffset = ground;
                    commands->PushConstants(&constants, sizeof(constants));
                    commands->DrawIndexed(6, 0, 0, 1);
                    const uint32_t count = static_cast<uint32_t>(_indices.size()) - 6;
                    if (!single && casters.Count > 0)
                    {
                        constants.ListOffset = casters.First;
                        commands->PushConstants(&constants, sizeof(constants));
                        commands->DrawIndexed(count, 6, 0, casters.Count);
                    }
                    for (uint32_t i = 0; single && i < casters.Count; ++i)
                    {
                        constants.ListOffset = casters.First + i;
                        commands->PushConstants(&constants, sizeof(constants));
                        commands->DrawIndexed(count, 6, 0, 1);
                    }
                };
                auto drawTiles = [&](Texture& texture, const TileSet& set, uint32_t count, bool single, bool curved = false, bool either = false) {
                    Move(commands, texture, rhi::TextureState::DepthTarget, true);
                    BeginDepth(commands, texture, AtlasSize);
                    bind(either ? _eitherCaster : curved ? _curvedCaster : _caster);
                    for (uint32_t t = 0; t < count; ++t)
                    {
                        const Tile& tile = set.Tiles[t];
                        commands->SetViewport(tile.X, tile.Y, tile.Size, tile.Size);
                        commands->SetScissor(static_cast<int32_t>(tile.X), static_cast<int32_t>(tile.Y), static_cast<uint32_t>(tile.Size), static_cast<uint32_t>(tile.Size));
                        std::memcpy(constants.ViewProjection, tile.Matrix, sizeof(tile.Matrix));
                        if (either && curved)
                            EitherMatrix(tile, constants.ViewProjection);
                        constants.Tile = t;
                        draw(set.Lists[t], single);
                    }
                    commands->EndRenderPass();
                };
                timed("clear atlas only", [&] {
                    Move(commands, _spare, rhi::TextureState::DepthTarget, true);
                    BeginDepth(commands, _spare, AtlasSize);
                    commands->EndRenderPass();
                });
                timed("clear 48 tiles by drawing", [&] {
                    Move(commands, _spare, rhi::TextureState::DepthTarget, true);
                    BeginDepth(commands, _spare, AtlasSize);
                    commands->BindPipeline(_clear);
                    for (const Tile& tile : _points.Tiles)
                    {
                        commands->SetViewport(tile.X, tile.Y, tile.Size, tile.Size);
                        commands->SetScissor(static_cast<int32_t>(tile.X), static_cast<int32_t>(tile.Y), static_cast<uint32_t>(tile.Size), static_cast<uint32_t>(tile.Size));
                        commands->Draw(3);
                    }
                    commands->EndRenderPass();
                });
                timed("sun map 2048", [&] {
                    Move(commands, _sun, rhi::TextureState::DepthTarget, true);
                    BeginDepth(commands, _sun, SunSize);
                    bind(_caster);
                    std::memcpy(constants.ViewProjection, &sun, sizeof(constants.ViewProjection));
                    draw(inSun, false);
                    commands->EndRenderPass();
                });
                timed("sun map 2048, either stage", [&] {
                    Move(commands, _sun, rhi::TextureState::DepthTarget, true);
                    BeginDepth(commands, _sun, SunSize);
                    bind(_eitherCaster);
                    std::memcpy(constants.ViewProjection, &sun, sizeof(constants.ViewProjection));
                    draw(inSun, false);
                    commands->EndRenderPass();
                });
                timed("48 tiles 512, either stage", [&] { drawTiles(_spare, _points, PointTiles, false, false, true); });
                timed("48 tiles 512, own stage", [&] { drawTiles(_spare, _points, PointTiles, false); });
                timed("1 tile 1024 (spot)", [&] { drawTiles(_spare, _spots, 1, false); });
                timed("8 tiles 1024 (spots)", [&] { drawTiles(_spare, _spots, LightCount, false); });
                timed("6 tiles 512 (1 point)", [&] { drawTiles(_spare, _points, 6, false); });
                timed("48 tiles 512, a draw per object", [&] {
                    const double start = Now();
                    drawTiles(_spare, _points, PointTiles, true);
                    recordSingle.push_back(Now() - start);
                });
                timed("48 tiles 512 (8 points)", [&] {
                    const double start = Now();
                    drawTiles(_atlas, _points, PointTiles, false);
                    recordInstanced.push_back(Now() - start);
                });
                constants.Tiles = _device.BufferIndex(sidewaysTiles);
                timed("2 views: 8 points, split sideways", [&] { drawTiles(_spare, _curvedSideways, CurvedTiles, false, true); });
                constants.Tiles = _device.BufferIndex(curvedTiles);
                timed("2 views: 1 point, 2 tiles 886", [&] { drawTiles(_spare, _curved, 2, false, true); });
                timed("2 views: 8 points, draw per object", [&] { drawTiles(_spare, _curved, CurvedTiles, true, true); });
                timed("2 views: 8 points, either stage", [&] { drawTiles(_spare, _curved, CurvedTiles, false, true, true); });
                timed("2 views: 8 points, 16 tiles 886", [&] { drawTiles(_curvedAtlas, _curved, CurvedTiles, false, true); });
                Move(commands, _curvedAtlas, rhi::TextureState::ShaderRead, false);
                constants.Tiles = _device.BufferIndex(tiles);
                commands->BufferBarrier(output, number == 0 ? rhi::BufferState::Undefined : rhi::BufferState::Storage, rhi::BufferState::Storage);
                for (int all = 0; all < 2; ++all)
                {
                    timed(all ? "GPU cull, 1 dispatch" : "GPU cull, 48 dispatches", [&] {
                        commands->BindPipeline(_reset);
                        commands->PushConstants(&constants, sizeof(constants));
                        commands->Dispatch(1, 1, 1);
                        commands->BufferBarrier(output, rhi::BufferState::Storage, rhi::BufferState::Storage);
                        commands->BindPipeline(all ? _cullAll : _cullTile);
                        for (uint32_t t = 0; t < (all ? 1u : PointTiles); ++t)
                        {
                            constants.Tile = t;
                            commands->PushConstants(&constants, sizeof(constants));
                            commands->Dispatch((constants.InstanceCount + 63) / 64, 1, 1);
                        }
                        commands->BufferBarrier(output, rhi::BufferState::Storage, rhi::BufferState::Storage);
                    });
                    if (last)
                    {
                        commands->BufferBarrier(output, rhi::BufferState::Storage, rhi::BufferState::CopySrc);
                        commands->CopyBuffer(output, 0, counts, 256u * all, PointTiles * 4);
                        commands->BufferBarrier(output, rhi::BufferState::CopySrc, rhi::BufferState::Storage);
                    }
                }
                Move(commands, _atlas, rhi::TextureState::ShaderRead, false);
                std::memcpy(constants.ViewProjection, &camera, sizeof(constants.ViewProjection));
                struct Reading { const char* Name; uint32_t Casting; int Gather; };
                const Reading forwards[4] = { { "forward, no shadows", 0, 0 }, { "forward, 1 casts", 1, 0 }, { "forward, 8 cast", 8, 0 }, { "forward, 8 cast, gather", 8, 1 } };
                const Reading deferreds[4] = { { "deferred, no shadows", 0, 0 }, { "deferred, 1 casts", 1, 0 }, { "deferred, 8 cast", 8, 0 }, { "deferred, 8 cast, gather", 8, 1 } };
                auto keep = [&](uint32_t place) {
                    if (!last)
                        return;
                    Move(commands, _color, rhi::TextureState::CopySrc, false);
                    commands->CopyTextureRegionToBuffer(_color.Handle, 0, 0, Width, Height, pixels, picture * place, pitch);
                };
                auto drawScene = [&](Texture& color, rhi::PipelineHandle pipeline, rhi::StoreOp store) {
                    Move(commands, color, rhi::TextureState::ColorTarget, true);
                    Move(commands, _depth, rhi::TextureState::DepthTarget, true);
                    rhi::RenderPassDesc pass;
                    pass.Color.Texture = color.Handle;
                    pass.Depth.Texture = _depth.Handle;
                    pass.Depth.Store = store;
                    Begin(commands, pass, Width, Height);
                    bind(pipeline);
                    draw(inView, false);
                    commands->EndRenderPass();
                };
                auto readCurved = [&](bool on) {
                    constants.Tiles = _device.BufferIndex(on ? curvedTiles : tiles);
                    constants.Atlas = _device.BindlessIndex(on ? _curvedAtlas.Handle : _atlas.Handle);
                };
                readCurved(true);
                constants.Casting = LightCount;
                timed("2 views: forward, 8 cast", [&] { drawScene(_color, _forward[2], rhi::StoreOp::DontCare); });
                keep(8);
                readCurved(false);
                for (uint32_t i = 0; i < 4; ++i)
                {
                    constants.Casting = forwards[i].Casting;
                    timed(forwards[i].Name, [&] { drawScene(_color, _forward[forwards[i].Gather], rhi::StoreOp::DontCare); });
                    keep(i);
                }
                timed("G-buffer", [&] { drawScene(_normal, _geometry, rhi::StoreOp::Store); });
                Move(commands, _normal, rhi::TextureState::ShaderRead, false);
                Move(commands, _depth, rhi::TextureState::ShaderRead, false);
                auto light = [&](uint32_t casting, rhi::PipelineHandle pipeline) {
                        constants.Casting = casting;
                        Move(commands, _color, rhi::TextureState::ColorTarget, true);
                        rhi::RenderPassDesc pass;
                        pass.Color.Texture = _color.Handle;
                        Begin(commands, pass, Width, Height);
                        commands->BindPipeline(pipeline);
                        commands->SetPassConstants(&frame, sizeof(frame));
                        commands->PushConstants(&constants, sizeof(constants));
                        commands->Draw(3);
                        commands->EndRenderPass();
                };
                for (uint32_t i = 0; i < 4; ++i)
                {
                    timed(deferreds[i].Name, [&] { light(deferreds[i].Casting, _deferred[deferreds[i].Gather]); });
                    keep(4 + i);
                }
                readCurved(true);
                timed("2 views: deferred, 8 cast", [&] { light(LightCount, _deferred[2]); });
                keep(9);
                readCurved(false);
                if (last)
                {
                    commands->BufferBarrier(pixels, rhi::BufferState::CopyDst, rhi::BufferState::HostRead);
                    commands->BufferBarrier(counts, rhi::BufferState::CopyDst, rhi::BufferState::HostRead);
                }
                if (!_device.Submit(commands) || (last && !_device.Flush()))
                    return false;
                _device.EndFrame();
                uint64_t measured = 0;
                const uint64_t* ticks = nullptr;
                double perMs = 1.0;
                if (_device.ReadTimestamps(measured, ticks, perMs) >= part * 2 && number >= WarmUp + 2 && measured >= firstFrame)
                    for (uint32_t p = 0; p < part; ++p)
                        times[p].push_back(static_cast<double>(ticks[p * 2 + 1] - ticks[p * 2]) / perMs);
            }

            const uint64_t triangles = (_indices.size() - 6) / 3;
            uint64_t casters = 0;
            for (const Casters& c : _points.Lists)
                casters += c.Count;
            std::printf("%s: %u objects of %llu triangles, %u in view, 48 tiles draw %llu objects (%.2f M triangles)\n", scene.Name, scene.Objects,
                static_cast<unsigned long long>(triangles), inView.Count, static_cast<unsigned long long>(casters), static_cast<double>(casters * triangles) / 1e6);
            for (size_t p = 0; p < names.size(); ++p)
                std::printf("    %-34s %7.3f ms\n", names[p].c_str(), Median(times[p]));
            std::printf("    CPU: cull 48 tiles %.3f ms, record %.3f ms, record a draw per object %.3f ms\n", cpuCull, Median(recordInstanced), Median(recordSingle));

            bool good = true;
            const auto* culled = static_cast<const uint32_t*>(_device.MappedPointer(counts));
            uint32_t wrong = 0;
            for (uint32_t t = 0; t < PointTiles; ++t)
                wrong += (culled[t] != _points.Lists[t].Count ? 1 : 0) + (culled[64 + t] != _points.Lists[t].Count ? 1 : 0);
            const auto* mapped = static_cast<const uint8_t*>(_device.MappedPointer(pixels));
            auto different = [&](uint32_t a, uint32_t b, int slack) {
                uint32_t count = 0;
                for (uint32_t y = 0; y < Height; ++y)
                    for (uint32_t x = 0; x < Width; ++x)
                    {
                        const uint8_t* p = mapped + picture * a + static_cast<uint64_t>(y) * pitch + x * 4ull;
                        const uint8_t* q = mapped + picture * b + static_cast<uint64_t>(y) * pitch + x * 4ull;
                        count += std::abs(p[0] - q[0]) > slack || std::abs(p[1] - q[1]) > slack || std::abs(p[2] - q[2]) > slack ? 1 : 0;
                    }
                return count;
            };
            const uint32_t gather = different(2, 3, 0) + different(6, 7, 0);
            const uint32_t shadowed = different(0, 2, 2);
            std::printf("    check: %u GPU lists differ, loads and gathers differ in %u pixels, forward and deferred in %u, shadows change %u pixels\n", wrong, gather,
                different(2, 6, 2), shadowed);
            auto count = [](const TileSet& set) {
                uint64_t sum = 0;
                for (const Casters& c : set.Lists)
                    sum += c.Count;
                return static_cast<unsigned long long>(sum);
            };
            std::printf("    2 views: draw %llu objects (split sideways %llu); the picture differs from 6 views in %u pixels, clearly in %u\n", count(_curved),
                count(_curvedSideways), different(2, 8, 2), different(2, 8, 25));
            good = wrong == 0 && shadowed > Width * Height / 50;
            if (save)
            {
                Save(std::string("shadow.") + backend + (scene.Walls ? ".walls" : "") + ".two.bmp", mapped + picture * 8, pitch);
                Save(std::string("shadow.") + backend + (scene.Walls ? ".walls" : "") + ".off.bmp", mapped, pitch);
                Save(std::string("shadow.") + backend + (scene.Walls ? ".walls" : "") + ".on.bmp", mapped + picture * 2, pitch);
            }
            for (rhi::BufferHandle buffer : _buffers)
                _device.DestroyBuffer(buffer);
            _buffers.clear();
            _device.Flush();
            for (uint32_t i = 0; i <= rhi::FramesInFlight; ++i)
                _device.EndFrame();
            return good;
        }

    private:
        struct Texture
        {
            rhi::TextureHandle Handle;
            rhi::TextureState State = rhi::TextureState::Undefined;
        };

        Texture Target(uint32_t width, uint32_t height, rhi::Format format, rhi::TextureUsage usage, const char* name)
        {
            rhi::TextureDesc desc;
            desc.Width = width;
            desc.Height = height;
            desc.Format = format;
            desc.Usage = usage;
            desc.DebugName = name;
            return { _device.CreateTexture(desc) };
        }

        void Move(rhi::CommandList* commands, Texture& texture, rhi::TextureState state, bool discard)
        {
            commands->TextureBarrier(texture.Handle, texture.State, state, discard);
            texture.State = state;
        }

        void Begin(rhi::CommandList* commands, rhi::RenderPassDesc& pass, uint32_t width, uint32_t height)
        {
            pass.Width = width;
            pass.Height = height;
            commands->BeginRenderPass(pass);
            commands->SetViewport(0.0f, 0.0f, static_cast<float>(width), static_cast<float>(height));
            commands->SetScissor(0, 0, width, height);
        }

        void BeginDepth(rhi::CommandList* commands, Texture& texture, uint32_t size)
        {
            rhi::RenderPassDesc pass;
            pass.Depth.Texture = texture.Handle;
            pass.Depth.Store = rhi::StoreOp::Store;
            Begin(commands, pass, size, size);
        }

        // The ground (indices 0 to 5), then a ball of radius 1.
        void BuildMeshes(const Scene& scene)
        {
            _vertices.clear();
            _indices = { 0, 1, 2, 2, 1, 3 };
            for (int i = 0; i < 4; ++i)
                _vertices.push_back({ { i % 2 ? 1.0f : -1.0f, 0.0f, i / 2 ? 1.0f : -1.0f }, { 0.0f, 1.0f, 0.0f } });
            for (uint32_t r = 0; r <= scene.Down; ++r)
                for (uint32_t c = 0; c <= scene.Around; ++c)
                {
                    const float u = static_cast<float>(c) / static_cast<float>(scene.Around) * 6.2831853f;
                    const float v = static_cast<float>(r) / static_cast<float>(scene.Down) * 3.1415927f;
                    const float n[3] = { std::sin(v) * std::cos(u), std::cos(v), std::sin(v) * std::sin(u) };
                    _vertices.push_back({ { n[0], n[1], n[2] }, { n[0], n[1], n[2] } });
                }
            for (uint32_t r = 0; r < scene.Down; ++r)
                for (uint32_t c = 0; c < scene.Around; ++c)
                {
                    const uint32_t a = 4 + r * (scene.Around + 1) + c;
                    const uint32_t b = a + scene.Around + 1;
                    for (const uint32_t index : { a, a + 1, b, a + 1, b + 1, b })
                        _indices.push_back(index);
                }
        }

        // Objects spread over the field in random sizes; the ground comes last.
        void BuildInstances(const Scene& scene)
        {
            _instances.clear();
            std::mt19937 random(7);
            std::uniform_real_distribution<float> unit(0.0f, 1.0f);
            const float spacing = FieldSize / std::sqrt(static_cast<float>(scene.Objects));
            for (uint32_t i = 0; i < scene.Objects; ++i)
            {
                const float scale = spacing * (0.15f + 0.2f * unit(random));
                const float height = 1.0f + 2.0f * unit(random);
                const bool wall = scene.Walls && i % 12 == 0;
                if (wall)
                {
                    _instances.push_back({ { (unit(random) - 0.5f) * FieldSize, 1.0f, (unit(random) - 0.5f) * FieldSize }, 1.0f, { 5.0f, 1.6f, 0.15f, 0.0f } });
                    continue;
                }
                _instances.push_back({ { (unit(random) - 0.5f) * FieldSize, scale * height, (unit(random) - 0.5f) * FieldSize }, scale, { 1.0f, height, 1.0f, 0.0f } });
            }
            _instances.push_back({ { 0.0f, 0.0f, 0.0f }, FieldSize * 0.5f, { 1.0f, 1.0f, 1.0f, 0.0f } });
        }

        void BuildLights(const Scene& scene, FrameConstants& frame)
        {
            _points = {};
            _spots = {};
            _curved = {};
            _curvedSideways = {};
            const Vec3 faces[6] = { Vec3(1, 0, 0), Vec3(-1, 0, 0), Vec3(0, 1, 0), Vec3(0, -1, 0), Vec3(0, 0, 1), Vec3(0, 0, -1) };
            const float side = FieldSize * (scene.Crowded ? 0.05f : 0.25f);
            for (uint32_t i = 0; i < LightCount; ++i)
            {
                const Vec3 place((static_cast<float>(i % 4) - 1.5f) * side, 4.5f, (static_cast<float>(i / 4) * 2.0f - 1.6f) * side);
                auto& light = frame.Lights[i];
                const float strength = scene.Crowded ? 8.0f : 14.0f;
                const float position[4] = { place.x, place.y, place.z, scene.Range };
                const float color[4] = { strength * (i % 3 == 0 ? 1.0f : 0.6f), strength * 0.8f, strength * (i % 3 == 1 ? 1.0f : 0.6f), 1.0f };
                std::memcpy(light.PositionRange, position, sizeof(position));
                std::memcpy(light.Color, color, sizeof(color));
                _spots.Tiles.push_back(MakeTile(place, Vec3(0.0f, -0.8f, 0.6f), Vec3(0.0f, 1.0f, 0.0f), 0.7f, scene.Range, i % 4 * 1024, i / 4 * 1024, 1024));
                for (uint32_t h = 0; h < 2; ++h)
                {
                    const uint32_t t = i * 2 + h;
                    const float sign = h == 0 ? -1.0f : 1.0f;
                    _curved.Tiles.push_back(MakeCurvedTile(place, Vec3(0.0f, sign, 0.0f), Vec3(0.0f, 0.0f, 1.0f), scene.Range, t % 4 * CurvedSize, t / 4 * CurvedSize));
                    _curvedSideways.Tiles.push_back(MakeCurvedTile(place, Vec3(0.0f, 0.0f, sign), Vec3(0.0f, 1.0f, 0.0f), scene.Range, t % 4 * CurvedSize, t / 4 * CurvedSize));
                }
                for (uint32_t f = 0; f < 6; ++f)
                {
                    const uint32_t t = i * 6 + f;
                    const Vec3 up = f == 2 || f == 3 ? Vec3(0.0f, 0.0f, 1.0f) : Vec3(0.0f, 1.0f, 0.0f);
                    _points.Tiles.push_back(MakeTile(place, faces[f], up, 1.0f, scene.Range, t % 8 * 512, t / 8 * 512, 512));
                }
            }
        }

        Casters Cull(const float planes[6][4], std::vector<uint32_t>& list) const
        {
            Casters casters;
            casters.First = static_cast<uint32_t>(list.size());
            for (uint32_t i = 0; i + 1 < _instances.size(); ++i)
            {
                const Instance& instance = _instances[i];
                float low[3];
                float high[3];
                for (int k = 0; k < 3; ++k)
                {
                    const float extent = instance.Scale * instance.Stretch[k];
                    low[k] = instance.Center[k] - extent;
                    high[k] = instance.Center[k] + extent;
                }
                if (!rg::OutsidePlanes(planes, low, high))
                    list.push_back(i);
            }
            casters.Count = static_cast<uint32_t>(list.size()) - casters.First;
            return casters;
        }

        void CullTiles(TileSet& set, std::vector<uint32_t>& list) const
        {
            set.Lists.clear();
            for (const Tile& tile : set.Tiles)
                set.Lists.push_back(Cull(tile.Planes, list));
        }

        static void Save(const std::string& name, const uint8_t* pixels, uint32_t pitch)
        {
            FILE* file = nullptr;
            if (fopen_s(&file, name.c_str(), "wb") != 0 || !file)
                return;
            uint8_t header[54] = { 'B', 'M' };
            const uint32_t fields[] = { 54 + Width * Height * 4, 0, 54, 40, Width, static_cast<uint32_t>(-static_cast<int32_t>(Height)), 1 | 32 << 16 };
            std::memcpy(header + 2, fields, sizeof(fields));
            std::fwrite(header, 1, sizeof(header), file);
            std::vector<uint8_t> row(Width * 4);
            for (uint32_t y = 0; y < Height; ++y)
            {
                for (uint32_t x = 0; x < Width; ++x)
                {
                    const uint8_t* p = pixels + static_cast<uint64_t>(y) * pitch + x * 4ull;
                    row[x * 4] = p[2];
                    row[x * 4 + 1] = p[1];
                    row[x * 4 + 2] = p[0];
                }
                std::fwrite(row.data(), 1, row.size(), file);
            }
            std::fclose(file);
        }

        rhi::BufferHandle Create(const rhi::BufferDesc& desc)
        {
            const rhi::BufferHandle buffer = _device.CreateBuffer(desc);
            if (buffer)
                _buffers.push_back(buffer);
            return buffer;
        }

        rhi::BufferHandle Upload(const void* data, uint64_t bytes, rhi::BufferUsage usage, rhi::BufferState state)
        {
            const rhi::BufferHandle staging = Create({ bytes, rhi::BufferUsage::CopySrc, rhi::MemoryKind::Upload, "Staging" });
            const rhi::BufferHandle buffer = Create({ bytes, usage, rhi::MemoryKind::Device, "Bench Data" });
            rhi::CommandList* commands = staging && buffer ? _device.UploadCommands() : nullptr;
            if (!commands)
                return {};
            std::memcpy(_device.MappedPointer(staging), data, static_cast<size_t>(bytes));
            commands->BufferBarrier(buffer, rhi::BufferState::Undefined, rhi::BufferState::CopyDst);
            commands->CopyBuffer(staging, 0, buffer, 0, bytes);
            commands->BufferBarrier(buffer, rhi::BufferState::CopyDst, state);
            return buffer;
        }

        rhi::Device& _device;
        rhi::PipelineHandle _reset;
        rhi::PipelineHandle _cullTile;
        rhi::PipelineHandle _cullAll;
        rhi::PipelineHandle _clear;
        rhi::PipelineHandle _caster;
        rhi::PipelineHandle _curvedCaster;
        rhi::PipelineHandle _eitherCaster;
        rhi::PipelineHandle _forward[3];
        rhi::PipelineHandle _geometry;
        rhi::PipelineHandle _deferred[3];
        Texture _atlas;
        Texture _curvedAtlas;
        Texture _spare;
        Texture _sun;
        Texture _depth;
        Texture _color;
        Texture _normal;
        std::vector<Vertex> _vertices;
        std::vector<uint32_t> _indices;
        std::vector<Instance> _instances;
        TileSet _points;
        TileSet _spots;
        TileSet _curved;
        TileSet _curvedSideways;
        std::vector<rhi::BufferHandle> _buffers;
    };

}

bool RunShadowBench(rhi::Device& device, const char* name)
{
    std::printf("== %s\n", name);
    Bench bench(device);
    if (!bench.Initialize())
        return false;
    const Scene scenes[] = {
        { "Small scene", 1000, 32, 24, 12.0f, false },
        { "Many objects", 8000, 32, 24, 12.0f, false },
        { "Detailed meshes", 1000, 96, 64, 12.0f, false },
        { "All lights reach everything", 1000, 32, 24, 60.0f, true },
        { "Simple blocks and walls", 1000, 4, 2, 12.0f, false, true },
    };
    bool good = true;
    for (const Scene& scene : scenes)
        good = bench.Run(scene, name, &scene == scenes || scene.Walls) && good;
    std::printf(good ? "Checks passed\n" : "CHECKS FAILED\n");
    return good;
}
