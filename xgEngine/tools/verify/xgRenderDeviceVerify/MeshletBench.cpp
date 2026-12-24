// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// Measures drawing a mesh by its visible meshlets (compute writes an index list, device.meshlet.hlsl) against drawing it
// whole. Each frame draws a scene every way with its own timestamps, so all of them see the same GPU clock. The pictures
// must be equal, except that leaving out meshlets that face away may change pixels on the outline.
#include "rhi/xgRHI.h"
#include "scene/GpuCulling.h"
#include "xgMat4x4.h"
#include "xgShaderTypes.h"
#include <algorithm>
#include <cmath>
#include <cstdio>
#include <cstring>
#include <vector>

#include "dxil.CSMeshletTest.h"
#include "dxil.CSMeshletCount.h"
#include "dxil.CSMeshletEmit.h"
#include "dxil.VSWhole.h"
#include "dxil.VSMeshlet.h"
#include "dxil.PSMeshlet.h"
#include "dxil.cull.pyramid.h"
#include "spv.cull.pyramid.h"
#include "spv.CSMeshletTest.h"
#include "spv.CSMeshletCount.h"
#include "spv.CSMeshletEmit.h"
#include "spv.VSWhole.h"
#include "spv.VSMeshlet.h"
#include "spv.PSMeshlet.h"

using namespace xg;

namespace {

    constexpr uint32_t Width = 1920;
    constexpr uint32_t Height = 1080;
    constexpr uint32_t Tile = 7;
    constexpr uint32_t TrianglesPerMeshlet = Tile * Tile * 2;
    constexpr uint32_t Frames = 120;
    constexpr uint32_t WarmUp = 40;

    struct Constants
    {
        float ViewProjection[16];
        uint32_t Instances;
        uint32_t List;
        uint32_t Meshlets;
        uint32_t MeshletVertices;
        uint32_t MeshletTriangles;
        uint32_t Vertices;
        uint32_t MeshletCount;
        uint32_t ClusterCount;
        uint32_t View;
        uint32_t Work;
        uint32_t Indices;
        uint32_t Arguments;
        uint32_t Tests;
    };
    static_assert(sizeof(Constants) <= 128, "push constants");

    struct Meshlet
    {
        uint32_t VertexOffset;
        uint32_t VertexCount;
        uint32_t TriangleOffset;
        uint32_t TriangleCount;
        float Sphere[4];
        float Cone[4];
    };
    static_assert(sizeof(Meshlet) == 48, "Meshlet is read by shaders");

    struct Vertex
    {
        float Position[3];
        float Normal[3];
    };

    struct Mesh
    {
        std::vector<Vertex> Vertices;
        std::vector<uint32_t> Indices;
        std::vector<Meshlet> Meshlets;
        std::vector<uint32_t> MeshletVertices;
        std::vector<uint32_t> MeshletTriangles;
    };

    Vec3 Position(const Vertex& v) { return Vec3(v.Position[0], v.Position[1], v.Position[2]); }

    // A closed bumpy ball of radius about 1, cut into across x down meshlets of 7 x 7 quads; the whole-mesh indices have the
    // same triangle order.
    Mesh BuildBall(uint32_t across, uint32_t down)
    {
        Mesh mesh;
        const uint32_t columns = across * Tile;
        const uint32_t rows = down * Tile;
        for (uint32_t r = 0; r <= rows; ++r)
            for (uint32_t c = 0; c <= columns; ++c)
            {
                const float u = static_cast<float>(c % columns) / static_cast<float>(columns) * 6.2831853f;
                const float v = static_cast<float>(r) / static_cast<float>(rows) * 3.1415927f;
                const float s = r == 0 || r == rows ? 0.0f : std::sin(v);
                const float bump = 1.0f + s * (0.06f * std::sin(u * 5.0f) * std::sin(v * 6.0f) + 0.02f * std::sin(u * 23.0f + v * 17.0f));
                const float n[3] = { s * std::cos(u), std::cos(v), s * std::sin(u) };
                mesh.Vertices.push_back({ { n[0] * bump, n[1] * bump, n[2] * bump }, { n[0], n[1], n[2] } });
            }
        for (uint32_t td = 0; td < down; ++td)
            for (uint32_t ta = 0; ta < across; ++ta)
            {
                Meshlet meshlet = {};
                meshlet.VertexOffset = static_cast<uint32_t>(mesh.MeshletVertices.size());
                meshlet.VertexCount = (Tile + 1) * (Tile + 1);
                meshlet.TriangleOffset = static_cast<uint32_t>(mesh.MeshletTriangles.size());
                meshlet.TriangleCount = TrianglesPerMeshlet;
                const uint32_t corner = td * Tile * (columns + 1) + ta * Tile;
                Vec3 low(1e9f, 1e9f, 1e9f);
                Vec3 high(-1e9f, -1e9f, -1e9f);
                for (uint32_t i = 0; i < meshlet.VertexCount; ++i)
                {
                    const uint32_t vertex = corner + i / (Tile + 1) * (columns + 1) + i % (Tile + 1);
                    mesh.MeshletVertices.push_back(vertex);
                    const Vec3 p = Position(mesh.Vertices[vertex]);
                    low = Vec3((std::min)(low.x, p.x), (std::min)(low.y, p.y), (std::min)(low.z, p.z));
                    high = Vec3((std::max)(high.x, p.x), (std::max)(high.y, p.y), (std::max)(high.z, p.z));
                }
                const Vec3 center = (low + high) * 0.5f;
                std::vector<Vec3> normals;
                Vec3 axis(0.0f, 0.0f, 0.0f);
                for (uint32_t q = 0; q < Tile * Tile; ++q)
                {
                    const uint32_t a = q / Tile * (Tile + 1) + q % Tile;
                    const uint32_t quad[2][3] = { { a, a + 1, a + Tile + 1 }, { a + 1, a + Tile + 2, a + Tile + 1 } };
                    for (const uint32_t (&t)[3] : quad)
                    {
                        mesh.MeshletTriangles.push_back(t[0] | t[1] << 8 | t[2] << 16);
                        Vec3 p[3];
                        for (int k = 0; k < 3; ++k)
                        {
                            const uint32_t vertex = mesh.MeshletVertices[meshlet.VertexOffset + t[k]];
                            mesh.Indices.push_back(vertex);
                            p[k] = Position(mesh.Vertices[vertex]);
                        }
                        Vec3 n = Cross(p[1] - p[0], p[2] - p[0]);
                        const float length = std::sqrt(Dot(n, n));
                        if (length < 1e-12f)
                            continue;
                        n = n * ((Dot(n, p[0]) < 0.0f ? -1.0f : 1.0f) / length);
                        normals.push_back(n);
                        axis = axis + n;
                    }
                }
                float radius = 0.0f;
                for (uint32_t i = 0; i < meshlet.VertexCount; ++i)
                {
                    const Vec3 offset = Position(mesh.Vertices[mesh.MeshletVertices[meshlet.VertexOffset + i]]) - center;
                    radius = (std::max)(radius, std::sqrt(Dot(offset, offset)));
                }
                const float length = std::sqrt(Dot(axis, axis));
                float cutoff = length > 1e-6f ? 1.0f : -1.0f;
                if (length > 1e-6f)
                    axis = axis * (1.0f / length);
                for (const Vec3& n : normals)
                    cutoff = (std::min)(cutoff, Dot(n, axis));
                const float sphere[4] = { center.x, center.y, center.z, radius };
                const float cone[4] = { axis.x, axis.y, axis.z, cutoff - 1e-4f };
                std::memcpy(meshlet.Sphere, sphere, sizeof(sphere));
                std::memcpy(meshlet.Cone, cone, sizeof(cone));
                mesh.Meshlets.push_back(meshlet);
            }
        return mesh;
    }

    struct Ball
    {
        float Center[3];
        float Scale;
    };

    struct View
    {
        const char* Name;
        Vec3 Eye;
        Vec3 Target;
    };

    struct Way
    {
        const char* Name;
        bool Whole;
        uint32_t Tests;
        bool Occlusion = false;
    };

    constexpr Way Ways[] = { { "whole", true, 0 }, { "all meshlets", false, 0 }, { "in view", false, 1 }, { "in view, facing", false, 3 }, { "not hidden", false, 1, true } };
    constexpr uint32_t WayCount = static_cast<uint32_t>(std::size(Ways));
    constexpr uint32_t TestEarly = 4;
    constexpr uint32_t TestLate = 8;
    // The timed parts of a way: culling, drawing, then with occlusion the depth pyramid, the late culling and drawing.
    constexpr uint32_t Parts = 5;
    constexpr uint32_t Stamps = Parts + 1;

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
            _compute[0] = _device.CreateComputePipeline({ code(_dxilCSMeshletTest, _spvCSMeshletTest), "Meshlet Test" });
            _compute[1] = _device.CreateComputePipeline({ code(_dxilCSMeshletCount, _spvCSMeshletCount), "Meshlet Count" });
            _compute[2] = _device.CreateComputePipeline({ code(_dxilCSMeshletEmit, _spvCSMeshletEmit), "Meshlet Emit" });
            _pyramid = _device.CreateComputePipeline({ code(shaders::dxil::_cullPyramidCS, shaders::spirv::_cullPyramidCS), "Depth Pyramid" });
            const rhi::VertexAttribute attributes[2] = { { 0, rhi::Format::R32G32B32Float, 0, "POSITION0" }, { 1, rhi::Format::R32G32B32Float, 12, "NORMAL0" } };
            rhi::GraphicsPipelineDesc desc;
            desc.PS = code(_dxilPSMeshlet, _spvPSMeshlet);
            desc.ColorFormat = rhi::Format::RGBA8Unorm;
            desc.DepthFormat = rhi::Format::D32Float;
            desc.DepthTest = true;
            desc.DepthWrite = true;
            desc.VS = code(_dxilVSMeshlet, _spvVSMeshlet);
            desc.DebugName = "Meshlets";
            _meshlet = _device.CreateGraphicsPipeline(desc);
            desc.VS = code(_dxilVSWhole, _spvVSWhole);
            desc.VertexStride = sizeof(Vertex);
            desc.Attributes = attributes;
            desc.AttributeCount = 2;
            desc.DebugName = "Whole Mesh";
            _whole = _device.CreateGraphicsPipeline(desc);
            rhi::TextureDesc target;
            target.Width = Width;
            target.Height = Height;
            target.Usage = rhi::TextureUsage::Sampled | rhi::TextureUsage::ColorTarget | rhi::TextureUsage::CopySrc;
            target.DebugName = "Bench Color";
            _color = _device.CreateTexture(target);
            target.Format = rhi::Format::D32Float;
            target.Usage = rhi::TextureUsage::DepthTarget | rhi::TextureUsage::Sampled;
            target.DebugName = "Bench Depth";
            _depth = _device.CreateTexture(target);
            return _pyramid && _compute[0] && _compute[1] && _compute[2] && _meshlet && _whole && _color && _depth && _device.GetCapabilities().Timestamps;
        }

        // Prints the median GPU time of every way to draw balls from view; false when one of the pictures differs.
        bool Run(const char* name, const Mesh& mesh, const std::vector<Ball>& balls, const View& view)
        {
            const Mat4x4 matrix = Mat4x4::LookAtLH(view.Eye, view.Target, Vec3(0.0f, 1.0f, 0.0f))
                * Mat4x4::PerspectiveFovLH(1.0f, static_cast<float>(Width) / Height, 0.02f, 400.0f);
            Constants constants = {};
            std::memcpy(constants.ViewProjection, &matrix, sizeof(constants.ViewProjection));
            float viewData[7][4] = {};
            float planes[6][4];
            rg::BuildCullPlanes(constants.ViewProjection, planes);
            std::memcpy(viewData, planes, sizeof(planes));
            viewData[6][0] = view.Eye.x;
            viewData[6][1] = view.Eye.y;
            viewData[6][2] = view.Eye.z;

            std::vector<float> instances;
            std::vector<uint32_t> list;
            for (const Ball& ball : balls)
            {
                const float rows[12] = { ball.Scale, 0, 0, ball.Center[0], 0, ball.Scale, 0, ball.Center[1], 0, 0, ball.Scale, ball.Center[2] };
                const float reach = ball.Scale * 1.1f;
                const float low[3] = { ball.Center[0] - reach, ball.Center[1] - reach, ball.Center[2] - reach };
                const float high[3] = { ball.Center[0] + reach, ball.Center[1] + reach, ball.Center[2] + reach };
                if (!rg::OutsidePlanes(planes, low, high))
                    list.push_back(static_cast<uint32_t>(instances.size() / 12));
                instances.insert(instances.end(), rows, rows + 12);
            }
            constants.MeshletCount = static_cast<uint32_t>(mesh.Meshlets.size());
            constants.ClusterCount = constants.MeshletCount * static_cast<uint32_t>(list.size());
            const uint64_t triangles = static_cast<uint64_t>(constants.ClusterCount) * TrianglesPerMeshlet;
            if (list.empty() || constants.ClusterCount / 64 >= rg::MaxDispatchGroups)
                return false;

            const rhi::BufferUsage read = rhi::BufferUsage::Storage | rhi::BufferUsage::CopyDst;
            const rhi::BufferHandle vertices = Upload(mesh.Vertices.data(), mesh.Vertices.size() * sizeof(Vertex), read | rhi::BufferUsage::Vertex);
            const rhi::BufferHandle wholeIndices = Upload(mesh.Indices.data(), mesh.Indices.size() * 4, rhi::BufferUsage::Index | rhi::BufferUsage::CopyDst, rhi::BufferState::Index);
            constants.Vertices = _device.BufferIndex(vertices);
            constants.Instances = _device.BufferIndex(Upload(instances.data(), instances.size() * 4, read));
            constants.List = _device.BufferIndex(Upload(list.data(), list.size() * 4, read));
            constants.Meshlets = _device.BufferIndex(Upload(mesh.Meshlets.data(), mesh.Meshlets.size() * sizeof(Meshlet), read));
            constants.MeshletVertices = _device.BufferIndex(Upload(mesh.MeshletVertices.data(), mesh.MeshletVertices.size() * 4, read));
            constants.MeshletTriangles = _device.BufferIndex(Upload(mesh.MeshletTriangles.data(), mesh.MeshletTriangles.size() * 4, read));
            constants.View = _device.BufferIndex(Upload(viewData, sizeof(viewData), read));
            const rhi::BufferHandle work = Create({ constants.ClusterCount * 5ull + 1024, rhi::BufferUsage::StorageWrite, rhi::MemoryKind::Device, "Work" });
            const rhi::BufferHandle indices = Create({ triangles * 12, rhi::BufferUsage::StorageWrite | rhi::BufferUsage::Index, rhi::MemoryKind::Device, "Indices" });
            const rhi::BufferHandle arguments = Create({ sizeof(rhi::DrawIndexedArguments),
                rhi::BufferUsage::StorageWrite | rhi::BufferUsage::Indirect | rhi::BufferUsage::CopySrc, rhi::MemoryKind::Device, "Arguments" });
            const uint32_t pitch = rhi::ReadbackPitch(rhi::Format::RGBA8Unorm, Width);
            const uint64_t picture = static_cast<uint64_t>(pitch) * Height;
            const uint64_t stride = (picture + rhi::ReadbackPlacementAlignment - 1) / rhi::ReadbackPlacementAlignment * rhi::ReadbackPlacementAlignment;
            const rhi::BufferHandle pixels = Create({ stride * WayCount, rhi::BufferUsage::CopyDst, rhi::MemoryKind::Readback, "Pixels" });
            const rhi::BufferHandle counts = Create({ sizeof(rhi::DrawIndexedArguments) * WayCount * 2, rhi::BufferUsage::CopyDst, rhi::MemoryKind::Readback, "Counts" });
            const std::vector<rg::PyramidLevel> levels = rg::PyramidLevels(Width, Height);
            const rhi::BufferHandle pyramid = Create({ rg::PyramidBytes(levels), rhi::BufferUsage::StorageWrite, rhi::MemoryKind::Device, "Pyramid" });
            const uint64_t historyBytes = constants.ClusterCount * 4ull;
            const rhi::BufferHandle history = Create({ historyBytes, rhi::BufferUsage::StorageWrite | rhi::BufferUsage::CopySrc, rhi::MemoryKind::Device, "History" });
            const rhi::BufferHandle remembered = Create({ historyBytes, rhi::BufferUsage::CopyDst, rhi::MemoryKind::Readback, "Remembered" });
            if (!vertices || !wholeIndices || !work || !indices || !arguments || !pixels || !counts || !pyramid || !history || !remembered || !_device.Flush())
            {
                std::printf("  %s: not enough memory\n", name);
                return false;
            }
            constants.Work = _device.BufferIndex(work);
            constants.Indices = _device.BufferIndex(indices);
            constants.Arguments = _device.BufferIndex(arguments);
            shaders::OcclusionConstants occlusion = {};
            rg::SetPyramid(occlusion, constants.ViewProjection, Width, Height, levels);
            occlusion.Pyramid = _device.BufferIndex(pyramid);
            occlusion.History = _device.BufferIndex(history);

            std::vector<double> times[WayCount][Parts];
            uint64_t firstFrame = 0;
            for (uint32_t frame = 0; frame < Frames; ++frame)
            {
                if (frame == WarmUp)
                    firstFrame = _device.FrameIndex();
                rhi::CommandList* commands = _device.BeginCommands();
                if (!commands)
                    return false;
                const bool last = frame + 1 == Frames;
                auto cull = [&](uint32_t tests, bool first) {
                    constants.Tests = tests;
                    commands->BufferBarrier(work, first ? rhi::BufferState::Undefined : rhi::BufferState::Storage, rhi::BufferState::Storage);
                    commands->BufferBarrier(indices, first ? rhi::BufferState::Undefined : rhi::BufferState::Index, rhi::BufferState::Storage);
                    commands->BufferBarrier(arguments, first ? rhi::BufferState::Undefined : rhi::BufferState::Indirect, rhi::BufferState::Storage);
                    const uint32_t blocks = (constants.ClusterCount + 63) / 64;
                    const uint32_t groups[3] = { blocks, (blocks + 63) / 64, blocks };
                    for (int step = 0; step < 3; ++step)
                    {
                        if (step > 0)
                            commands->BufferBarrier(work, rhi::BufferState::Storage, rhi::BufferState::Storage);
                        commands->BindPipeline(_compute[step]);
                        commands->PushConstants(&constants, sizeof(constants));
                        commands->SetConstants(&occlusion, sizeof(occlusion));
                        commands->Dispatch(groups[step], 1, 1);
                    }
                    commands->BufferBarrier(indices, rhi::BufferState::Storage, rhi::BufferState::Index);
                    commands->BufferBarrier(arguments, rhi::BufferState::Storage, rhi::BufferState::Indirect);
                };
                auto draw = [&](const Way& way, bool late) {
                    if (!late)
                        commands->TextureBarrier(_color, _colorState, rhi::TextureState::ColorTarget, true);
                    commands->TextureBarrier(_depth, _depthState, rhi::TextureState::DepthTarget, !late);
                    _colorState = rhi::TextureState::ColorTarget;
                    _depthState = rhi::TextureState::DepthTarget;
                    rhi::RenderPassDesc pass;
                    pass.Color.Texture = _color;
                    pass.Depth.Texture = _depth;
                    pass.Color.Load = pass.Depth.Load = late ? rhi::LoadOp::Load : rhi::LoadOp::Clear;
                    pass.Depth.Store = way.Occlusion && !late ? rhi::StoreOp::Store : rhi::StoreOp::DontCare;
                    pass.Width = Width;
                    pass.Height = Height;
                    commands->BeginRenderPass(pass);
                    commands->SetViewport(0.0f, 0.0f, static_cast<float>(Width), static_cast<float>(Height));
                    commands->SetScissor(0, 0, Width, Height);
                    commands->BindPipeline(way.Whole ? _whole : _meshlet);
                    commands->PushConstants(&constants, sizeof(constants));
                    if (way.Whole)
                    {
                        commands->BindVertexBuffer(vertices, 0);
                        commands->BindIndexBuffer(wholeIndices, 0, IndexFormat::UInt32);
                        commands->DrawIndexed(static_cast<uint32_t>(mesh.Indices.size()), 0, 0, static_cast<uint32_t>(list.size()));
                    }
                    else
                    {
                        commands->BindIndexBuffer(indices, 0, IndexFormat::UInt32);
                        commands->DrawIndexedIndirect(arguments, 0);
                    }
                    commands->EndRenderPass();
                };
                auto count = [&](uint32_t place) {
                    commands->BufferBarrier(arguments, rhi::BufferState::Indirect, rhi::BufferState::CopySrc);
                    commands->CopyBuffer(arguments, 0, counts, sizeof(rhi::DrawIndexedArguments) * place, sizeof(rhi::DrawIndexedArguments));
                    commands->BufferBarrier(arguments, rhi::BufferState::CopySrc, rhi::BufferState::Indirect);
                };
                for (uint32_t w = 0; w < WayCount; ++w)
                {
                    const Way& way = Ways[w];
                    commands->WriteTimestamp();
                    if (way.Occlusion && frame == 0)
                    {
                        commands->BufferBarrier(history, rhi::BufferState::Undefined, rhi::BufferState::Storage);
                        commands->BufferBarrier(pyramid, rhi::BufferState::Undefined, rhi::BufferState::ShaderRead);
                    }
                    occlusion.TakeAll = frame == 0 ? 1 : 0;
                    if (!way.Whole)
                        cull(way.Tests | (way.Occlusion ? TestEarly : 0), frame == 0 && w == 1);
                    commands->WriteTimestamp();
                    draw(way, false);
                    commands->WriteTimestamp();
                    if (last && !way.Whole)
                        count(w * 2);
                    if (way.Occlusion)
                    {
                        commands->TextureBarrier(_depth, rhi::TextureState::DepthTarget, rhi::TextureState::ShaderRead);
                        _depthState = rhi::TextureState::ShaderRead;
                        commands->BufferBarrier(pyramid, rhi::BufferState::ShaderRead, rhi::BufferState::Storage);
                        commands->BindPipeline(_pyramid);
                        shaders::PyramidConstants level = { occlusion.Pyramid, _device.BindlessIndex(_depth), 1, 0, 0, Width, Height, 0 };
                        for (const rg::PyramidLevel& target : levels)
                        {
                            level.TargetOffset = target.Offset;
                            commands->PushConstants(&level, sizeof(level));
                            commands->Dispatch((target.Width + 7) / 8, (target.Height + 7) / 8, 1);
                            commands->BufferBarrier(pyramid, rhi::BufferState::Storage, rhi::BufferState::Storage);
                            level.FromDepth = 0;
                            level.SourceOffset = target.Offset;
                            level.SourceWidth = target.Width;
                            level.SourceHeight = target.Height;
                        }
                        commands->BufferBarrier(pyramid, rhi::BufferState::Storage, rhi::BufferState::ShaderRead);
                    }
                    commands->WriteTimestamp();
                    if (way.Occlusion)
                    {
                        commands->BufferBarrier(history, rhi::BufferState::Storage, rhi::BufferState::Storage);
                        cull(way.Tests | TestLate, false);
                        commands->BufferBarrier(history, rhi::BufferState::Storage, rhi::BufferState::Storage);
                    }
                    commands->WriteTimestamp();
                    if (way.Occlusion)
                        draw(way, true);
                    commands->WriteTimestamp();
                    if (last)
                    {
                        if (way.Occlusion)
                        {
                            count(w * 2 + 1);
                            commands->BufferBarrier(history, rhi::BufferState::Storage, rhi::BufferState::CopySrc);
                            commands->CopyBuffer(history, 0, remembered, 0, historyBytes);
                            commands->BufferBarrier(remembered, rhi::BufferState::CopyDst, rhi::BufferState::HostRead);
                        }
                        commands->TextureBarrier(_color, rhi::TextureState::ColorTarget, rhi::TextureState::CopySrc);
                        _colorState = rhi::TextureState::CopySrc;
                        commands->CopyTextureRegionToBuffer(_color, 0, 0, Width, Height, pixels, stride * w, pitch);
                    }
                }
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
                if (_device.ReadTimestamps(measured, ticks, perMs) >= WayCount * Stamps && frame >= WarmUp + 2 && measured >= firstFrame)
                    for (uint32_t w = 0; w < WayCount; ++w)
                        for (uint32_t part = 0; part < Parts; ++part)
                            times[w][part].push_back(static_cast<double>(ticks[w * Stamps + part + 1] - ticks[w * Stamps + part]) / perMs);
            }

            const uint8_t* mapped = static_cast<const uint8_t*>(_device.MappedPointer(pixels));
            const auto* drawn = static_cast<const rhi::DrawIndexedArguments*>(_device.MappedPointer(counts));
            const auto* visible = static_cast<const uint32_t*>(_device.MappedPointer(remembered));
            bool same = mapped && drawn && visible;
            std::printf("%s, %s: %zu of %zu meshes of %u meshlets, %.2f M triangles, index list %.0f MB\n", name, view.Name, list.size(), balls.size(),
                constants.MeshletCount, static_cast<double>(triangles) / 1e6, static_cast<double>(triangles) * 12.0 / 1048576.0);
            uint32_t seen = 0;
            for (uint32_t c = 0; same && c < constants.ClusterCount; c += constants.MeshletCount)
                seen += std::any_of(visible + c, visible + c + constants.MeshletCount, [](uint32_t value) { return value == 1; }) ? 1 : 0;
            std::printf("    %u meshes have a meshlet that isn't hidden\n", seen);
            uint32_t covered = 0;
            for (uint32_t w = 0; same && w < WayCount; ++w)
            {
                uint32_t different = 0;
                for (uint32_t y = 0; y < Height; ++y)
                    for (uint32_t x = 0; x < Width; ++x)
                    {
                        const uint64_t at = static_cast<uint64_t>(y) * pitch + x * 4ull;
                        different += std::memcmp(mapped + at, mapped + stride * w + at, 4) == 0 ? 0 : 1;
                        covered += w == 0 && mapped[at] != 0 ? 1 : 0;
                    }
                auto median = [](std::vector<double>& values) {
                    std::sort(values.begin(), values.end());
                    return values.empty() ? 0.0 : values[values.size() / 2];
                };
                double parts[Parts];
                double all = 0.0;
                for (uint32_t part = 0; part < Parts; ++part)
                    all += parts[part] = Ways[w].Occlusion || part < 2 ? median(times[w][part]) : 0.0;
                const double left = Ways[w].Whole ? 100.0 : 100.0 * drawn[w * 2].IndexCount / 3.0 / static_cast<double>(triangles);
                std::printf("    %-16s %7.3f ms = cull %6.3f + draw %7.3f, %5.1f%% of the triangles, %u pixels differ\n", Ways[w].Name, all, parts[0], parts[1],
                    left, different);
                if (Ways[w].Occlusion)
                    std::printf("                     + pyramid %.3f + late cull %.3f + late draw %.3f (%u triangles)\n", parts[2], parts[3], parts[4], drawn[w * 2 + 1].IndexCount / 3);
                same = same && (different == 0 || (Ways[w].Tests & 2) != 0);
            }
            if (covered < Width * Height / 50)
            {
                std::printf("    only %u pixels are covered\n", covered);
                same = false;
            }
            for (rhi::BufferHandle buffer : _buffers)
                _device.DestroyBuffer(buffer);
            _buffers.clear();
            _device.Flush();
            for (uint32_t i = 0; i <= rhi::FramesInFlight; ++i)
                _device.EndFrame();
            return same;
        }

    private:
        rhi::BufferHandle Create(const rhi::BufferDesc& desc)
        {
            const rhi::BufferHandle buffer = _device.CreateBuffer(desc);
            if (buffer)
                _buffers.push_back(buffer);
            return buffer;
        }

        rhi::BufferHandle Upload(const void* data, uint64_t bytes, rhi::BufferUsage usage, rhi::BufferState state = rhi::BufferState::ShaderRead)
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
        rhi::PipelineHandle _compute[3];
        rhi::PipelineHandle _pyramid;
        rhi::PipelineHandle _meshlet;
        rhi::PipelineHandle _whole;
        rhi::TextureHandle _color;
        rhi::TextureHandle _depth;
        rhi::TextureState _colorState = rhi::TextureState::Undefined;
        rhi::TextureState _depthState = rhi::TextureState::Undefined;
        std::vector<rhi::BufferHandle> _buffers;
    };

    // Balls in a grid of count x count on the ground, spacing apart, the first row at z = 0.
    std::vector<Ball> Field(uint32_t count, float spacing, float scale)
    {
        std::vector<Ball> balls;
        for (uint32_t i = 0; i < count * count; ++i)
            balls.push_back({ { (static_cast<float>(i % count) - static_cast<float>(count - 1) * 0.5f) * spacing, 0.0f, static_cast<float>(i / count) * spacing }, scale });
        return balls;
    }

}

bool RunMeshletBench(rhi::Device& device, const char* name)
{
    std::printf("== %s\n", name);
    Bench bench(device);
    if (!bench.Initialize())
        return false;
    bool same = true;
    const Mesh large = BuildBall(144, 72);
    const std::vector<Ball> one = { { { 0.0f, 0.0f, 0.0f }, 1.0f } };
    same = bench.Run("One large mesh", large, one, { "all in view", Vec3(0.0f, 0.4f, -2.6f), Vec3(0.0f, 0.0f, 0.0f) }) && same;
    same = bench.Run("One large mesh", large, one, { "close up", Vec3(0.9f, 0.3f, -0.95f), Vec3(-0.2f, 0.2f, 0.6f) }) && same;
    std::vector<Ball> crowd;
    for (int row = 0; row < 3; ++row)
        for (int column = 0; column < 4; ++column)
            crowd.push_back({ { (static_cast<float>(column) - 1.5f + 0.5f * static_cast<float>(row % 2)) * 1.7f, 0.0f, static_cast<float>(row) * 2.4f }, 1.0f });
    same = bench.Run("Twelve large meshes", large, crowd, { "partly hidden", Vec3(0.0f, 0.4f, -5.0f), Vec3(0.0f, 0.0f, 2.0f) }) && same;
    struct Size { uint32_t Across; uint32_t Down; uint32_t Count; };
    for (const Size size : { Size{ 20, 10, 22 }, Size{ 8, 4, 56 }, Size{ 4, 2, 112 }, Size{ 2, 2, 158 }, Size{ 2, 1, 224 } })
    {
        const Mesh mesh = BuildBall(size.Across, size.Down);
        const float spacing = 55.0f / static_cast<float>(size.Count);
        const std::vector<Ball> field = Field(size.Count, spacing, spacing * 0.4f);
        same = bench.Run("Field", mesh, field, { "from above", Vec3(0.0f, 45.0f, -22.0f), Vec3(0.0f, 0.0f, 27.0f) }) && same;
        same = bench.Run("Field", mesh, field, { "from inside", Vec3(0.0f, spacing * 0.6f, 20.0f), Vec3(5.0f, 0.0f, 32.0f) }) && same;
    }
    std::printf(same ? "All pictures match\n" : "PICTURES DIFFER\n");
    return same;
}
