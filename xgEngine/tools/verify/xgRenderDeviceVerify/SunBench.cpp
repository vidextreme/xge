// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// Measures shadows of the sun (device.sun.hlsl): one map against four splits, fitted to the visible part or to the eye, drawn
// again every frame, kept with a margin (all of a map or only the parts where something moved are drawn again), or scrolled so
// that only what came into range or moved is drawn. The camera stands
// still, turns, walks, does both, or things move around it. Every frame does all of it with its own timestamps. The pictures
// are compared with shadows traced on the CPU, and scrolled maps with maps drawn at once.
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

#include "dxil.VSSunCaster.h"
#include "dxil.VSSunScene.h"
#include "dxil.PSSunNone.h"
#include "dxil.PSSunOne.h"
#include "dxil.PSSunSplits.h"
#include "dxil.PSSunFaded.h"
#include "dxil.PSSunEven.h"
#include "spv.VSSunCaster.h"
#include "spv.VSSunScene.h"
#include "spv.PSSunNone.h"
#include "spv.PSSunOne.h"
#include "spv.PSSunSplits.h"
#include "spv.PSSunFaded.h"
#include "spv.PSSunEven.h"
using namespace xg;

namespace {

    constexpr uint32_t Width = 1920;
    constexpr uint32_t Height = 1080;
    constexpr float FieldOfView = 1.0471976f;
    constexpr float ShadowDistance = 50.0f;
    constexpr float SplitEnds[4] = { 6.5f, 13.6f, 24.0f, ShadowDistance };
    constexpr float KeepMargin = 0.125f;
    constexpr int Border = 5;
    constexpr uint32_t WarmUp = 30;
    constexpr uint32_t PhaseFrames = 150;
    constexpr float FrameTime = 1.0f / 60.0f;
    constexpr float FieldSize = 140.0f;
    constexpr uint32_t Movers = 10;
    constexpr uint32_t ListCapacity = 1u << 20;

    enum class Fit { Box, Visible, Eye };
    enum class Policy { Redraw, Keep, KeepParts, Scroll };

    struct Way
    {
        const char* Name;
        int Splits;
        int Size;
        Fit Fitted;
        Policy Drawn;
    };

    constexpr Way Ways[] = {
        { "today: 1 map of 2048, redrawn", 1, 2048, Fit::Box, Policy::Redraw },
        { "4 x 1024, visible part, redrawn", 4, 1024, Fit::Visible, Policy::Redraw },
        { "4 x 1024, around the eye, redrawn", 4, 1024, Fit::Eye, Policy::Redraw },
        { "4 x 1024, visible part, kept", 4, 1024, Fit::Visible, Policy::Keep },
        { "4 x 1024, around the eye, kept", 4, 1024, Fit::Eye, Policy::Keep },
        { "4 x 1024, visible, kept, moved parts", 4, 1024, Fit::Visible, Policy::KeepParts },
        { "4 x 1024, eye, kept, moved parts", 4, 1024, Fit::Eye, Policy::KeepParts },
        { "4 x 1024, visible part, scrolled", 4, 1024, Fit::Visible, Policy::Scroll },
        { "4 x 1024, around the eye, scrolled", 4, 1024, Fit::Eye, Policy::Scroll },
        { "4 x 2048, visible part, scrolled", 4, 2048, Fit::Visible, Policy::Scroll },
        { "4 x 2048, around the eye, scrolled", 4, 2048, Fit::Eye, Policy::Scroll },
    };
    constexpr uint32_t WayCount = static_cast<uint32_t>(std::size(Ways));
    constexpr const char* Phases[] = { "still", "turning 90 degrees/s", "walking 5 units/s", "walking and turning", "10 things moving" };
    constexpr uint32_t PhaseCount = static_cast<uint32_t>(std::size(Phases));
    constexpr const char* Readings[] = { "no shadow", "one map", "splits", "splits, fade", "splits, fade, even blur" };
    constexpr uint32_t ReadingCount = static_cast<uint32_t>(std::size(Readings));

    struct Constants
    {
        float ViewProjection[16];
        uint32_t Instances;
        uint32_t List;
        uint32_t ListOffset;
        uint32_t Atlas;
    };

    struct ShaderSplit
    {
        float Texel;
        float Far;
        float DepthStart;
        float DepthScale;
        int32_t Origin[2];
        int32_t Size;
        int32_t Reach;
    };

    struct FrameConstants
    {
        float Eye[4];
        float Right[4];
        float Up[4];
        float Direction[4];
        ShaderSplit Splits[4];
    };

    struct Vertex
    {
        float Position[3];
        float Normal[3];
    };

    struct Instance
    {
        float Center[3];
        float Pad0;
        float Extent[3];
        float Pad1;
    };

    // An instance's box on the sun's axes: x along right, y against up, z along the direction.
    struct SunBox
    {
        float Low[3];
        float High[3];
    };

    struct Rect
    {
        int X0;
        int Y0;
        int X1;
        int Y1;
        bool Empty() const { return X0 >= X1 || Y0 >= Y1; }
    };

    struct Texture
    {
        rhi::TextureHandle Handle;
        rhi::TextureState State = rhi::TextureState::Undefined;
    };

    struct Map
    {
        bool Valid = false;
        float Texel = 0.0f;
        float Held[3] = {};
        int X = 0;
        int Y = 0;
        float DepthStart = 0.0f;
        float DepthRange = 1.0f;
    };

    struct WayState
    {
        Texture Atlas;
        Map Maps[4];
    };

    struct Work
    {
        double Texels = 0.0;
        double Casters = 0.0;
    };

    struct SceneKind
    {
        const char* Name;
        uint32_t Objects;
        uint32_t Cuts;
    };

    double Now()
    {
        return std::chrono::duration<double, std::milli>(std::chrono::steady_clock::now().time_since_epoch()).count();
    }

    struct Hit
    {
        float Distance = 1e9f;
        int Object = -1;
        Vec3 Normal;
    };

    class SunBench
    {
    public:
        explicit SunBench(rhi::Device& device) : _device(device) {}

        bool Initialize()
        {
            const bool dxil = _device.GetCapabilities().Shaders == ShaderFormat::DXIL;
            auto code = [dxil](const auto& dx, const auto& spirv) {
                return dxil ? rhi::ShaderBytecode{ dx, sizeof(dx) } : rhi::ShaderBytecode{ spirv, sizeof(spirv) };
            };
            const rhi::VertexAttribute attributes[2] = { { 0, rhi::Format::R32G32B32Float, 0, "POSITION0" }, { 1, rhi::Format::R32G32B32Float, 12, "NORMAL0" } };
            rhi::GraphicsPipelineDesc desc;
            desc.DepthFormat = rhi::Format::D32Float;
            desc.DepthTest = true;
            desc.DepthWrite = true;
            desc.VertexStride = sizeof(Vertex);
            desc.Attributes = attributes;
            desc.AttributeCount = 2;
            desc.VS = code(_dxilVSSunCaster, _spvVSSunCaster);
            desc.DebugName = "Sun Casters";
            desc.DepthBias = 1;
            desc.DepthBiasSlope = 1.5f;
            _caster = _device.CreateGraphicsPipeline(desc);
            desc.DepthBias = 0;
            desc.DepthBiasSlope = 0.0f;
            desc.VS = code(_dxilVSSunScene, _spvVSSunScene);
            desc.ColorFormat = rhi::Format::RGBA8Unorm;
            desc.DebugName = "Sun Forward";
            const rhi::ShaderBytecode pixels[ReadingCount] = { code(_dxilPSSunNone, _spvPSSunNone), code(_dxilPSSunOne, _spvPSSunOne), code(_dxilPSSunSplits, _spvPSSunSplits),
                code(_dxilPSSunFaded, _spvPSSunFaded), code(_dxilPSSunEven, _spvPSSunEven) };
            bool good = static_cast<bool>(_caster);
            for (uint32_t i = 0; i < ReadingCount; ++i)
            {
                desc.PS = pixels[i];
                _forward[i] = _device.CreateGraphicsPipeline(desc);
                good = good && _forward[i];
            }
            const rhi::TextureUsage depth = rhi::TextureUsage::DepthTarget | rhi::TextureUsage::Sampled;
            for (uint32_t w = 0; w <= WayCount; ++w)
            {
                const uint32_t size = w == WayCount ? 4096 : AtlasSize(Ways[w]);
                (w == WayCount ? _spare : _states[w].Atlas) = Target(size, size, rhi::Format::D32Float, depth, "Sun Map");
                good = good && (w == WayCount ? _spare : _states[w].Atlas).Handle;
            }
            _depth = Target(Width, Height, rhi::Format::D32Float, depth, "Bench Depth");
            _color = Target(Width, Height, rhi::Format::RGBA8Unorm, rhi::TextureUsage::ColorTarget | rhi::TextureUsage::Sampled | rhi::TextureUsage::CopySrc, "Bench Color");

            _direction = Normalize(Vec3(0.45f, -0.72f, 0.53f));
            _right = Normalize(Cross(Vec3(0.0f, 1.0f, 0.0f), _direction));
            _up = Cross(_direction, _right);
            return good && _depth.Handle && _color.Handle && _device.GetCapabilities().Timestamps;
        }

        bool Run(const SceneKind& kind, const char* backend, bool save)
        {
            BuildMesh(kind.Cuts);
            BuildInstances(kind.Objects);
            for (WayState& state : _states)
                for (Map& map : state.Maps)
                    map = {};
            const rhi::BufferUsage read = rhi::BufferUsage::Storage | rhi::BufferUsage::CopyDst;
            const rhi::BufferHandle vertices = Upload(_vertices.data(), _vertices.size() * sizeof(Vertex), rhi::BufferUsage::Vertex | rhi::BufferUsage::CopyDst, rhi::BufferState::Vertex);
            const rhi::BufferHandle indices = Upload(_indices.data(), _indices.size() * 4, rhi::BufferUsage::Index | rhi::BufferUsage::CopyDst, rhi::BufferState::Index);
            const rhi::BufferHandle instances = Upload(_instances.data(), _instances.size() * sizeof(Instance), read, rhi::BufferState::ShaderRead);
            constexpr uint32_t Rings = rhi::FramesInFlight + 1;
            rhi::BufferHandle lists[Rings];
            rhi::BufferHandle moves[Rings];
            for (uint32_t r = 0; r < Rings; ++r)
            {
                lists[r] = Create({ ListCapacity * 4ull, rhi::BufferUsage::Storage | rhi::BufferUsage::CopySrc, rhi::MemoryKind::Upload, "Lists" });
                moves[r] = Create({ Movers * sizeof(Instance), rhi::BufferUsage::CopySrc, rhi::MemoryKind::Upload, "Moves" });
                if (!lists[r] || !moves[r])
                    return false;
            }
            const uint32_t pitch = rhi::ReadbackPitch(rhi::Format::RGBA8Unorm, Width);
            const uint64_t picture = (static_cast<uint64_t>(pitch) * Height + rhi::ReadbackPlacementAlignment - 1) / rhi::ReadbackPlacementAlignment * rhi::ReadbackPlacementAlignment;
            constexpr uint32_t Pictures = WayCount * 2 + 1;
            const rhi::BufferHandle pixels = Create({ picture * Pictures, rhi::BufferUsage::CopyDst, rhi::MemoryKind::Readback, "Pixels" });
            if (!vertices || !indices || !instances || !pixels || !_device.Flush())
                return false;

            const uint32_t triangles = (static_cast<uint32_t>(_indices.size()) - 6) / 3;
            std::printf("%s: %u objects of %u triangles\n", kind.Name, kind.Objects, triangles);
            Vec3 eye(0.0f, 1.7f, 0.0f);
            float yaw = 0.3f;
            Vec3 ahead;
            bool good = true;
            uint32_t number = 0;
            bool pixelsRead = false;
            std::vector<double> readTimes[ReadingCount];
            for (uint32_t phase = 0; phase < PhaseCount; ++phase)
            {
                std::vector<double> times[WayCount];
                Work work[WayCount];
                double cpu[WayCount] = {};
                const uint64_t phaseFirst = _device.FrameIndex();
                for (uint32_t step = 0; step < PhaseFrames; ++step, ++number)
                {
                    const bool last = step + 1 == PhaseFrames;
                    if (phase == 1 || phase == 3)
                        yaw += 1.5707963f * FrameTime * (phase == 3 && step >= PhaseFrames / 2 ? -1.0f : 1.0f);
                    const Vec3 forward(std::sin(yaw), 0.0f, std::cos(yaw));
                    if (phase == 2 || phase == 3)
                        eye = eye + forward * (5.0f * FrameTime);
                    const uint32_t ring = number % Rings;
                    _dirty.clear();
                    if (phase == 4)
                        Move(step, eye, static_cast<Instance*>(_device.MappedPointer(moves[ring])));
                    _list = static_cast<uint32_t*>(_device.MappedPointer(lists[ring]));
                    _listCount = 0;

                    const Mat4x4 view = Mat4x4::LookAtLH(eye, eye + Normalize(forward + Vec3(0.0f, -0.12f, 0.0f)), Vec3(0.0f, 1.0f, 0.0f));
                    const Mat4x4 camera = view * Mat4x4::PerspectiveFovLH(FieldOfView, static_cast<float>(Width) / Height, 0.1f, 200.0f);
                    ahead = Vec3(view[0][2], view[1][2], view[2][2]);
                    float planes[6][4];
                    rg::BuildCullPlanes(&camera[0][0], planes);

                    rhi::CommandList* commands = _device.BeginCommands();
                    if (!commands)
                        return false;
                    _constants = {};
                    _constants.Instances = _device.BufferIndex(instances);
                    _constants.List = _device.BufferIndex(lists[ring]);
                    if (phase == 4)
                    {
                        commands->BufferBarrier(instances, rhi::BufferState::ShaderRead, rhi::BufferState::CopyDst);
                        commands->CopyBuffer(moves[ring], 0, instances, 0, Movers * sizeof(Instance));
                        commands->BufferBarrier(instances, rhi::BufferState::CopyDst, rhi::BufferState::ShaderRead);
                    }
                    if (pixelsRead)
                    {
                        commands->BufferBarrier(pixels, rhi::BufferState::HostRead, rhi::BufferState::CopyDst);
                        pixelsRead = false;
                    }
                    auto bind = [&](rhi::PipelineHandle pipeline) {
                        commands->BindPipeline(pipeline);
                        commands->BindVertexBuffer(vertices, 0);
                        commands->BindIndexBuffer(indices, 0, IndexFormat::UInt32);
                    };
                    for (uint32_t w = 0; w < WayCount; ++w)
                    {
                        const double start = Now();
                        commands->WriteTimestamp();
                        const Work done = Draw(commands, w, eye, ahead, bind);
                        commands->WriteTimestamp();
                        if (step >= WarmUp)
                        {
                            cpu[w] += Now() - start;
                            work[w].Texels += done.Texels;
                            work[w].Casters += done.Casters;
                        }
                        ToRead(commands, _states[w].Atlas);
                    }
                    const uint32_t inView = _listCount;
                    for (uint32_t i = 0; i + 1 < _instances.size(); ++i)
                    {
                        const Instance& instance = _instances[i];
                        const float low[3] = { instance.Center[0] - instance.Extent[0], instance.Center[1] - instance.Extent[1], instance.Center[2] - instance.Extent[2] };
                        const float high[3] = { instance.Center[0] + instance.Extent[0], instance.Center[1] + instance.Extent[1], instance.Center[2] + instance.Extent[2] };
                        if (!rg::OutsidePlanes(planes, low, high))
                            _list[_listCount++] = i;
                    }
                    const uint32_t inViewCount = _listCount - inView;
                    const uint32_t groundAt = _listCount;
                    _list[_listCount++] = static_cast<uint32_t>(_instances.size() - 1);
                    std::memcpy(_constants.ViewProjection, &camera, sizeof(_constants.ViewProjection));
                    auto scene = [&](uint32_t reading, uint32_t way, const Texture& atlas) {
                        MoveTo(commands, _color, rhi::TextureState::ColorTarget, true);
                        MoveTo(commands, _depth, rhi::TextureState::DepthTarget, true);
                        rhi::RenderPassDesc pass;
                        pass.Color.Texture = _color.Handle;
                        pass.Depth.Texture = _depth.Handle;
                        pass.Width = Width;
                        pass.Height = Height;
                        commands->BeginRenderPass(pass);
                        commands->SetViewport(0.0f, 0.0f, static_cast<float>(Width), static_cast<float>(Height));
                        commands->SetScissor(0, 0, Width, Height);
                        bind(_forward[reading]);
                        const FrameConstants frame = FrameOf(way, eye);
                        commands->SetPassConstants(&frame, sizeof(frame));
                        _constants.Atlas = _device.BindlessIndex(atlas.Handle);
                        DrawObjects(commands, inView, inViewCount, groundAt);
                        commands->EndRenderPass();
                    };
                    for (uint32_t r = 0; r < ReadingCount; ++r)
                    {
                        const uint32_t way = r <= 1 ? 0 : 6;
                        commands->WriteTimestamp();
                        scene(r, way, _states[way].Atlas);
                        commands->WriteTimestamp();
                    }
                    if (last)
                    {
                        auto keep = [&](uint32_t place) {
                            MoveTo(commands, _color, rhi::TextureState::CopySrc, false);
                            commands->CopyTextureRegionToBuffer(_color.Handle, 0, 0, Width, Height, pixels, picture * place, pitch);
                        };
                        for (uint32_t w = 0; w < WayCount; ++w)
                        {
                            scene(w == 0 ? 1 : 3, w, _states[w].Atlas);
                            keep(w);
                            if (Ways[w].Drawn != Policy::Redraw)
                            {
                                const Constants held = _constants;
                                RedrawInto(commands, w, bind);
                                _constants = held;
                                scene(3, w, _spare);
                                keep(WayCount + w);
                            }
                        }
                        scene(4, 6, _states[6].Atlas);
                        keep(WayCount * 2);
                        commands->BufferBarrier(pixels, rhi::BufferState::CopyDst, rhi::BufferState::HostRead);
                        pixelsRead = true;
                    }
                    if (_listCount > ListCapacity || !_device.Submit(commands) || (last && !_device.Flush()))
                    {
                        std::printf("    failed: %u list entries\n", _listCount);
                        return false;
                    }
                    _device.EndFrame();
                    uint64_t measured = 0;
                    const uint64_t* ticks = nullptr;
                    double perMs = 1.0;
                    if (_device.ReadTimestamps(measured, ticks, perMs) >= (WayCount + ReadingCount) * 2 && measured >= phaseFirst + WarmUp)
                    {
                        for (uint32_t w = 0; w < WayCount; ++w)
                            times[w].push_back(static_cast<double>(ticks[w * 2 + 1] - ticks[w * 2]) / perMs);
                        for (uint32_t r = 0; r < ReadingCount; ++r)
                            readTimes[r].push_back(static_cast<double>(ticks[(WayCount + r) * 2 + 1] - ticks[(WayCount + r) * 2]) / perMs);
                    }
                }

                const double frames = PhaseFrames - WarmUp;
                std::printf("  %s\n    %-36s %8s %8s %8s %8s %9s %9s %7s   %s\n", Phases[phase], "", "mean ms", "95% ms", "worst", "CPU ms", "texels", "objects", "wrong", "error 0-6.5 / -24 / -45");
                const auto* mapped = static_cast<const uint8_t*>(_device.MappedPointer(pixels));
                const bool traced = phase != 1;
                if (traced)
                    Trace(eye, ahead, kind.Objects > 4000 ? 16 : 8);
                for (uint32_t w = 0; w < WayCount; ++w)
                {
                    std::sort(times[w].begin(), times[w].end());
                    double mean = 0.0;
                    for (double t : times[w])
                        mean += t / static_cast<double>(times[w].size());
                    const double high = times[w].empty() ? 0.0 : times[w][times[w].size() * 95 / 100];
                    std::printf("    %-36s %8.3f %8.3f %8.3f %8.3f %8.2fM %9.0f", Ways[w].Name, mean, high, times[w].empty() ? 0.0 : times[w].back(), cpu[w] / frames, work[w].Texels / frames / 1e6, work[w].Casters / frames);
                    if (traced)
                    {
                        const Truth truth = Compare(mapped + picture * w, pitch, w);
                        good = good && truth.Wrong == 0;
                        std::printf(" %7u   %.2f%% / %.2f%% / %.2f%%", truth.Wrong, truth.Error[0], truth.Error[1], truth.Error[2]);
                    }
                    if (Ways[w].Drawn != Policy::Redraw)
                    {
                        const uint32_t different = Different(mapped + picture * w, mapped + picture * (WayCount + w), pitch);
                        good = good && different <= Width * Height / 10000;
                        std::printf("   differs from drawn at once: %u", different);
                    }
                    std::printf("\n");
                }
                if (save && (phase == 0 || phase == 4))
                {
                    const std::string name = std::string("sun.") + backend + (phase == 0 ? ".still" : ".moving");
                    Save(name + ".today.bmp", mapped, pitch);
                    Save(name + ".visible.bmp", mapped + picture * 5, pitch);
                    Save(name + ".eye.bmp", mapped + picture * 6, pitch);
                    Save(name + ".even.bmp", mapped + picture * WayCount * 2, pitch);
                }
            }
            std::printf("  reading, whole forward pass\n");
            for (uint32_t r = 0; r < ReadingCount; ++r)
            {
                std::sort(readTimes[r].begin(), readTimes[r].end());
                std::printf("    %-36s %8.3f ms\n", Readings[r], readTimes[r].empty() ? 0.0 : readTimes[r][readTimes[r].size() / 2]);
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
        static uint32_t AtlasSize(const Way& way) { return static_cast<uint32_t>(way.Splits == 1 ? way.Size : way.Size * 2); }

        static float FarOf(const Way& way, int split) { return way.Splits == 1 ? ShadowDistance : SplitEnds[split]; }

        // The sphere a split covers: its center and radius.
        static float Sphere(const Way& way, int split, const Vec3& eye, const Vec3& ahead, Vec3& center)
        {
            const float tangent = std::tan(FieldOfView * 0.5f);
            const float corner = tangent * tangent * (1.0f + static_cast<float>(Width) * Width / (static_cast<float>(Height) * Height));
            const float farthest = FarOf(way, split);
            if (way.Fitted == Fit::Eye)
            {
                center = eye;
                return farthest;
            }
            if (way.Fitted == Fit::Visible)
            {
                const float along = farthest / std::sqrt(1.0f + corner);
                center = eye + ahead * along;
                return (std::max)(along, along * std::sqrt(corner));
            }
            center = eye + ahead * (farthest * 0.5f);
            return farthest * std::sqrt(corner + 0.25f);
        }

        Rect Covered(const Way& way, const Map& map) const { return { map.X - way.Size / 2, map.Y - way.Size / 2, map.X + way.Size / 2, map.Y + way.Size / 2 }; }

        template<typename Bind>
        Work Draw(rhi::CommandList* commands, uint32_t w, const Vec3& eye, const Vec3& ahead, Bind&& bind)
        {
            const Way& way = Ways[w];
            const bool keeps = way.Drawn == Policy::Keep || way.Drawn == Policy::KeepParts;
            WayState& state = _states[w];
            Work work;
            bool begun = false;
            for (int s = 0; s < way.Splits; ++s)
            {
                Map& map = state.Maps[s];
                Vec3 center;
                const float radius = Sphere(way, s, eye, ahead, center);
                const float slack = keeps ? radius * KeepMargin : 0.0f;
                map.Texel = (radius + slack) / static_cast<float>(way.Size / 2 - Border);
                const float place[3] = { Dot(center, _right), -Dot(center, _up), Dot(center, _direction) };
                const float depthSlack = way.Drawn == Policy::Scroll ? radius * 0.5f : slack;
                auto away = [&](int axis) { return std::fabs(place[axis] - map.Held[axis]); };
                const bool moved = !map.Valid || away(2) > depthSlack || (keeps && (std::max)(away(0), away(1)) > slack);
                _rects.clear();
                const Rect old = Covered(way, map);
                if (way.Drawn == Policy::Redraw || moved)
                {
                    std::memcpy(map.Held, place, sizeof(place));
                    map.DepthStart = place[2] - radius - depthSlack;
                    map.DepthRange = 2.0f * (radius + depthSlack);
                    map.X = static_cast<int>(std::floor(place[0] / map.Texel));
                    map.Y = static_cast<int>(std::floor(place[1] / map.Texel));
                    map.Valid = true;
                    _rects.push_back(Covered(way, map));
                }
                else
                {
                    if (way.Drawn == Policy::Scroll)
                    {
                        map.X = static_cast<int>(std::floor(place[0] / map.Texel));
                        map.Y = static_cast<int>(std::floor(place[1] / map.Texel));
                        const Rect now = Covered(way, map);
                        if (now.X0 >= old.X1 || now.X1 <= old.X0 || now.Y0 >= old.Y1 || now.Y1 <= old.Y0)
                            _rects.push_back(now);
                        else
                        {
                            const Rect columns = now.X0 < old.X0 ? Rect{ now.X0, now.Y0, old.X0, now.Y1 } : Rect{ old.X1, now.Y0, now.X1, now.Y1 };
                            const int x0 = (std::max)(now.X0, old.X0);
                            const int x1 = (std::min)(now.X1, old.X1);
                            const Rect rows = now.Y0 < old.Y0 ? Rect{ x0, now.Y0, x1, old.Y0 } : Rect{ x0, old.Y1, x1, now.Y1 };
                            _rects.push_back(columns);
                            _rects.push_back(rows);
                        }
                    }
                    const Rect covered = Covered(way, map);
                    for (const SunBox& box : _dirty)
                    {
                        if (box.Low[2] > map.DepthStart + map.DepthRange)
                            continue;
                        const Rect touched = { (std::max)(covered.X0, static_cast<int>(std::floor(box.Low[0] / map.Texel)) - 1), (std::max)(covered.Y0, static_cast<int>(std::floor(box.Low[1] / map.Texel)) - 1),
                            (std::min)(covered.X1, static_cast<int>(std::ceil(box.High[0] / map.Texel)) + 1), (std::min)(covered.Y1, static_cast<int>(std::ceil(box.High[1] / map.Texel)) + 1) };
                        if (touched.Empty())
                            continue;
                        if (way.Drawn == Policy::Keep)
                        {
                            _rects.push_back(covered);
                            break;
                        }
                        _rects.push_back(touched);
                    }
                }
                for (const Rect& rect : _rects)
                {
                    if (rect.Empty())
                        continue;
                    if (!begun)
                        BeginMaps(commands, state.Atlas, AtlasSize(way), bind);
                    begun = true;
                    DrawRect(commands, way, s, map, rect, work);
                }
            }
            if (begun)
                commands->EndRenderPass();
            return work;
        }

        // The way's maps as they are placed now, drawn at once into the spare texture.
        template<typename Bind>
        void RedrawInto(rhi::CommandList* commands, uint32_t w, Bind&& bind)
        {
            const Way& way = Ways[w];
            BeginMaps(commands, _spare, 4096, bind);
            Work work;
            for (int s = 0; s < way.Splits; ++s)
                DrawRect(commands, way, s, _states[w].Maps[s], Covered(way, _states[w].Maps[s]), work);
            commands->EndRenderPass();
            ToRead(commands, _spare);
        }

        template<typename Bind>
        void BeginMaps(rhi::CommandList* commands, Texture& atlas, uint32_t size, Bind&& bind)
        {
            MoveTo(commands, atlas, rhi::TextureState::DepthTarget, atlas.State == rhi::TextureState::Undefined);
            rhi::RenderPassDesc pass;
            pass.Depth.Texture = atlas.Handle;
            pass.Depth.Load = rhi::LoadOp::Load;
            pass.Depth.Store = rhi::StoreOp::Store;
            pass.Width = size;
            pass.Height = size;
            commands->BeginRenderPass(pass);
            bind(_caster);
        }

        // Clears a part of a map (in texels of its grid) and draws what falls on it, up to four times where the map wraps.
        void DrawRect(rhi::CommandList* commands, const Way& way, int split, const Map& map, const Rect& rect, Work& work)
        {
            const float low[2] = { static_cast<float>(rect.X0) * map.Texel, static_cast<float>(rect.Y0) * map.Texel };
            const float high[2] = { static_cast<float>(rect.X1) * map.Texel, static_cast<float>(rect.Y1) * map.Texel };
            const float end = map.DepthStart + map.DepthRange;
            const uint32_t first = _listCount;
            for (uint32_t i = 0; i < _boxes.size(); ++i)
            {
                const SunBox& box = _boxes[i];
                if (box.High[0] >= low[0] && box.Low[0] <= high[0] && box.High[1] >= low[1] && box.Low[1] <= high[1] && box.Low[2] <= end && _listCount < ListCapacity - 16384)
                    _list[_listCount++] = i;
            }
            const uint32_t count = _listCount - first;
            const uint32_t ground = _listCount;
            _list[_listCount++] = static_cast<uint32_t>(_instances.size() - 1);

            const float half = static_cast<float>(way.Size / 2);
            const float scale = 1.0f / (half * map.Texel);
            const float depth = 1.0f / map.DepthRange;
            const float* right = &_right.x;
            const float* up = &_up.x;
            const float* direction = &_direction.x;
            std::memset(_constants.ViewProjection, 0, sizeof(_constants.ViewProjection));
            for (int k = 0; k < 3; ++k)
            {
                _constants.ViewProjection[k * 4] = right[k] * scale;
                _constants.ViewProjection[k * 4 + 1] = up[k] * scale;
                _constants.ViewProjection[k * 4 + 2] = direction[k] * depth;
            }
            _constants.ViewProjection[12] = -static_cast<float>(map.X) / half;
            _constants.ViewProjection[13] = static_cast<float>(map.Y) / half;
            _constants.ViewProjection[14] = -map.DepthStart * depth;
            _constants.ViewProjection[15] = 1.0f;

            const int size = way.Size;
            const int originX = split % 2 * size;
            const int originY = split / 2 * size;
            auto wrap = [size](int value) { return value >= 0 ? value / size : -((-value + size - 1) / size); };
            for (int ky = wrap(rect.Y0); ky <= wrap(rect.Y1 - 1); ++ky)
                for (int kx = wrap(rect.X0); kx <= wrap(rect.X1 - 1); ++kx)
                {
                    const int x0 = (std::max)(rect.X0, kx * size);
                    const int y0 = (std::max)(rect.Y0, ky * size);
                    const uint32_t width = static_cast<uint32_t>((std::min)(rect.X1, (kx + 1) * size) - x0);
                    const uint32_t height = static_cast<uint32_t>((std::min)(rect.Y1, (ky + 1) * size) - y0);
                    const int x = originX + x0 - kx * size;
                    const int y = originY + y0 - ky * size;
                    commands->ClearDepth(x, y, width, height, 1.0f);
                    commands->SetViewport(static_cast<float>(originX + map.X - size / 2 - kx * size), static_cast<float>(originY + map.Y - size / 2 - ky * size),
                        static_cast<float>(size), static_cast<float>(size));
                    commands->SetScissor(x, y, width, height);
                    DrawObjects(commands, first, count, ground);
                    work.Texels += static_cast<double>(width) * height;
                    work.Casters += count;
                }
        }

        void DrawObjects(rhi::CommandList* commands, uint32_t first, uint32_t count, uint32_t ground)
        {
            _constants.ListOffset = ground;
            commands->PushConstants(&_constants, sizeof(_constants));
            commands->DrawIndexed(6, 0, 0, 1);
            if (count == 0)
                return;
            _constants.ListOffset = first;
            commands->PushConstants(&_constants, sizeof(_constants));
            commands->DrawIndexed(static_cast<uint32_t>(_indices.size()) - 6, 6, 0, count);
        }

        FrameConstants FrameOf(uint32_t w, const Vec3& eye) const
        {
            FrameConstants frame = {};
            const Way& way = Ways[w];
            for (int k = 0; k < 3; ++k)
            {
                frame.Eye[k] = (&eye.x)[k];
                frame.Right[k] = (&_right.x)[k];
                frame.Up[k] = (&_up.x)[k];
                frame.Direction[k] = (&_direction.x)[k];
            }
            constexpr int Reaches[4] = { 3, 2, 1, 1 };
            for (int s = 0; s < 4; ++s)
            {
                const int split = (std::min)(s, way.Splits - 1);
                const Map& map = _states[w].Maps[split];
                frame.Splits[s] = { map.Texel, FarOf(way, split), map.DepthStart, 1.0f / map.DepthRange, { split % 2 * way.Size, split / 2 * way.Size }, way.Size, Reaches[s] };
            }
            return frame;
        }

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

        static void MoveTo(rhi::CommandList* commands, Texture& texture, rhi::TextureState state, bool discard)
        {
            commands->TextureBarrier(texture.Handle, texture.State, state, discard);
            texture.State = state;
        }

        static void ToRead(rhi::CommandList* commands, Texture& texture)
        {
            if (texture.State != rhi::TextureState::ShaderRead)
                MoveTo(commands, texture, rhi::TextureState::ShaderRead, false);
        }

        // The ground (indices 0 to 5), then a box of half size 1 whose sides are cut into cuts x cuts squares.
        void BuildMesh(uint32_t cuts)
        {
            _vertices.clear();
            _indices = { 0, 1, 2, 2, 1, 3 };
            for (int i = 0; i < 4; ++i)
                _vertices.push_back({ { i % 2 ? 1.0f : -1.0f, 0.0f, i / 2 ? 1.0f : -1.0f }, { 0.0f, 1.0f, 0.0f } });
            for (int side = 0; side < 6; ++side)
            {
                const uint32_t base = static_cast<uint32_t>(_vertices.size());
                const int axis = side / 2;
                const float sign = side % 2 ? 1.0f : -1.0f;
                for (uint32_t y = 0; y <= cuts; ++y)
                    for (uint32_t x = 0; x <= cuts; ++x)
                    {
                        Vertex vertex = {};
                        vertex.Normal[axis] = sign;
                        vertex.Position[axis] = sign;
                        vertex.Position[(axis + 1) % 3] = static_cast<float>(x) / static_cast<float>(cuts) * 2.0f - 1.0f;
                        vertex.Position[(axis + 2) % 3] = static_cast<float>(y) / static_cast<float>(cuts) * 2.0f - 1.0f;
                        _vertices.push_back(vertex);
                    }
                for (uint32_t y = 0; y < cuts; ++y)
                    for (uint32_t x = 0; x < cuts; ++x)
                    {
                        const uint32_t a = base + y * (cuts + 1) + x;
                        const uint32_t b = a + cuts + 1;
                        for (const uint32_t index : { a, a + 1, b, a + 1, b + 1, b })
                            _indices.push_back(index);
                    }
            }
        }

        // Boxes, posts and a few towers over the field, none where the camera starts; the first ones move. The ground comes last.
        void BuildInstances(uint32_t count)
        {
            _instances.clear();
            _boxes.clear();
            std::mt19937 random(11);
            std::uniform_real_distribution<float> unit(0.0f, 1.0f);
            while (_instances.size() < count)
            {
                const uint32_t i = static_cast<uint32_t>(_instances.size());
                float extent[3] = { 0.15f + 0.6f * unit(random), 0.15f + 0.9f * unit(random), 0.15f + 0.6f * unit(random) };
                if (i >= Movers && i % 4 == 0)
                    extent[0] = extent[2] = 0.04f, extent[1] = 1.0f;
                if (i >= Movers && i % 100 == 1)
                    extent[0] = extent[2] = 1.5f, extent[1] = 8.0f + 8.0f * unit(random);
                const float x = (unit(random) - 0.5f) * FieldSize;
                const float z = (unit(random) - 0.5f) * FieldSize;
                if (std::fabs(x) < 2.0f && std::fabs(z) < 2.0f)
                    continue;
                _instances.push_back({ { x, extent[1], z }, 0.0f, { extent[0], extent[1], extent[2] }, 0.0f });
                _boxes.push_back(BoxOf(_instances.back()));
            }
            _instances.push_back({ { 0.0f, 0.0f, 0.0f }, 0.0f, { FieldSize, 1.0f, FieldSize }, 0.0f });
        }

        SunBox BoxOf(const Instance& instance) const
        {
            SunBox box;
            const Vec3 axes[3] = { _right, _up * -1.0f, _direction };
            for (int a = 0; a < 3; ++a)
            {
                const float* axis = &axes[a].x;
                float center = 0.0f;
                float extent = 0.0f;
                for (int k = 0; k < 3; ++k)
                {
                    center += axis[k] * instance.Center[k];
                    extent += std::fabs(axis[k]) * instance.Extent[k];
                }
                box.Low[a] = center - extent;
                box.High[a] = center + extent;
            }
            return box;
        }

        // The first objects circle around the camera at 3 to 30 units.
        void Move(uint32_t step, const Vec3& eye, Instance* target)
        {
            for (uint32_t i = 0; i < Movers; ++i)
            {
                Instance& instance = _instances[i];
                const float reach = 3.0f + 3.0f * static_cast<float>(i);
                const float angle = static_cast<float>(i) * 2.4f + static_cast<float>(step) * FrameTime * 3.0f / reach;
                SunBox box = _boxes[i];
                instance.Center[0] = eye.x + std::sin(angle) * reach;
                instance.Center[2] = eye.z + std::cos(angle) * reach;
                _boxes[i] = BoxOf(instance);
                for (int k = 0; k < 3; ++k)
                {
                    box.Low[k] = (std::min)(box.Low[k], _boxes[i].Low[k]);
                    box.High[k] = (std::max)(box.High[k], _boxes[i].High[k]);
                }
                _dirty.push_back(box);
                target[i] = instance;
            }
        }

        Hit Nearest(const Vec3& from, const Vec3& ray, bool any) const
        {
            Hit hit;
            if (ray.y < 0.0f && from.y > 0.0f)
                hit = { -from.y / ray.y, static_cast<int>(_instances.size()) - 1, Vec3(0.0f, 1.0f, 0.0f) };
            const float* origin = &from.x;
            const float* way = &ray.x;
            const float inverse[3] = { 1.0f / way[0], 1.0f / way[1], 1.0f / way[2] };
            for (uint32_t i = 0; i + 1 < _instances.size(); ++i)
            {
                const Instance& instance = _instances[i];
                float enter = 0.0f;
                float leave = hit.Distance;
                int axis = -1;
                for (int k = 0; k < 3 && enter <= leave; ++k)
                {
                    const float a = (instance.Center[k] - instance.Extent[k] - origin[k]) * inverse[k];
                    const float b = (instance.Center[k] + instance.Extent[k] - origin[k]) * inverse[k];
                    if ((std::min)(a, b) > enter)
                    {
                        enter = (std::min)(a, b);
                        axis = k;
                    }
                    leave = (std::min)(leave, (std::max)(a, b));
                }
                if (enter > leave || (axis < 0 && !any))
                    continue;
                hit.Distance = enter;
                hit.Object = static_cast<int>(i);
                hit.Normal = Vec3(0.0f, 0.0f, 0.0f);
                if (axis >= 0)
                    (&hit.Normal.x)[axis] = way[axis] > 0.0f ? -1.0f : 1.0f;
                if (any)
                    return hit;
            }
            return hit;
        }

        bool Lit(const Vec3& point) const { return Nearest(point, _direction * -1.0f, true).Object < 0; }

        struct Sample
        {
            uint32_t X;
            uint32_t Y;
            Vec3 World;
            Vec3 Normal;
            float Distance;
            int Object;
            bool Lit;
        };

        struct Truth
        {
            uint32_t Wrong = 0;
            double Error[3] = {};
        };

        Vec3 RayOf(float x, float y) const
        {
            const float tangent = std::tan(FieldOfView * 0.5f);
            const Vec3 side = Normalize(Cross(Vec3(0.0f, 1.0f, 0.0f), _ahead));
            const Vec3 above = Cross(_ahead, side);
            const float aspect = static_cast<float>(Width) / Height;
            return Normalize(_ahead + side * ((x / Width * 2.0f - 1.0f) * tangent * aspect) + above * ((1.0f - y / Height * 2.0f) * tangent));
        }

        // What every step-th pixel of the camera shows, and whether the sun reaches it.
        void Trace(const Vec3& eye, const Vec3& ahead, uint32_t step)
        {
            _samples.clear();
            _eye = eye;
            _ahead = ahead;
            for (uint32_t y = step / 2; y < Height; y += step)
                for (uint32_t x = step / 2; x < Width; x += step)
                {
                    const Vec3 ray = RayOf(static_cast<float>(x) + 0.5f, static_cast<float>(y) + 0.5f);
                    const Hit hit = Nearest(eye, ray, false);
                    if (hit.Object < 0 || hit.Distance >= ShadowDistance * 0.9f || -Dot(hit.Normal, _direction) < 0.15f)
                        continue;
                    const Vec3 world = eye + ray * hit.Distance;
                    _samples.push_back({ x, y, world, hit.Normal, hit.Distance, hit.Object, Lit(world + hit.Normal * 0.002f) });
                }
        }

        // Error: how far the picture's shadow is from the traced one on average, per range, in percent. Wrong: samples off by more
        // than half although nothing changes within the filter's reach, and the camera sees one surface there.
        Truth Compare(const uint8_t* pixels, uint32_t pitch, uint32_t w) const
        {
            Truth truth;
            const Way& way = Ways[w];
            double counts[3] = {};
            for (const Sample& sample : _samples)
            {
                const float shown = static_cast<float>(pixels[static_cast<uint64_t>(sample.Y) * pitch + sample.X * 4ull + 3]) / 255.0f;
                const float off = std::fabs(shown - (sample.Lit ? 1.0f : 0.0f));
                const int range = sample.Distance < SplitEnds[0] ? 0 : sample.Distance < SplitEnds[2] ? 1 : 2;
                truth.Error[range] += off;
                counts[range] += 1.0;
                if (off <= 0.5f)
                    continue;
                int split = 0;
                while (way.Splits > 1 && split < 3 && sample.Distance >= SplitEnds[split] * 0.9f)
                    ++split;
                const float facing = -Dot(sample.Normal, _direction);
                const float around = _states[w].Maps[split].Texel * 3.5f * 1.5f / facing;
                const Vec3 side = std::fabs(sample.Normal.y) > 0.5f ? Vec3(1.0f, 0.0f, 0.0f) : Vec3(0.0f, 1.0f, 0.0f);
                const Vec3 other = Cross(sample.Normal, side);
                bool sure = true;
                for (int ring = 1; ring <= 3 && sure; ++ring)
                    for (int i = 0; i < 12 && sure; ++i)
                    {
                        const float angle = static_cast<float>(i) * 0.5235988f;
                        const float length = around * static_cast<float>(ring) / 3.0f;
                        sure = Lit(sample.World + side * (std::cos(angle) * length) + other * (std::sin(angle) * length) + sample.Normal * 0.002f) == sample.Lit;
                    }
                for (int i = 0; i < 4 && sure; ++i)
                    sure = Nearest(_eye, RayOf(static_cast<float>(sample.X) + 0.5f + (i == 0 ? 1.0f : i == 1 ? -1.0f : 0.0f), static_cast<float>(sample.Y) + 0.5f + (i == 2 ? 1.0f : i == 3 ? -1.0f : 0.0f)), false).Object == sample.Object;
                truth.Wrong += sure ? 1 : 0;
            }
            for (int r = 0; r < 3; ++r)
                truth.Error[r] = counts[r] > 0.0 ? truth.Error[r] / counts[r] * 100.0 : 0.0;
            return truth;
        }

        static uint32_t Different(const uint8_t* a, const uint8_t* b, uint32_t pitch)
        {
            uint32_t count = 0;
            for (uint32_t y = 0; y < Height; ++y)
                for (uint32_t x = 0; x < Width; ++x)
                    count += std::memcmp(a + static_cast<uint64_t>(y) * pitch + x * 4ull, b + static_cast<uint64_t>(y) * pitch + x * 4ull, 4) != 0 ? 1 : 0;
            return count;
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
                    row[x * 4 + 3] = 255;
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
        rhi::PipelineHandle _caster;
        rhi::PipelineHandle _forward[ReadingCount];
        WayState _states[WayCount];
        Texture _spare;
        Texture _depth;
        Texture _color;
        Vec3 _direction;
        Vec3 _right;
        Vec3 _up;
        Vec3 _eye;
        Vec3 _ahead;
        Constants _constants = {};
        uint32_t* _list = nullptr;
        uint32_t _listCount = 0;
        std::vector<Vertex> _vertices;
        std::vector<uint32_t> _indices;
        std::vector<Instance> _instances;
        std::vector<SunBox> _boxes;
        std::vector<SunBox> _dirty;
        std::vector<Rect> _rects;
        std::vector<Sample> _samples;
        std::vector<rhi::BufferHandle> _buffers;
    };

}

bool RunSunBench(rhi::Device& device, const char* name)
{
    std::printf("== %s\n", name);
    SunBench bench(device);
    if (!bench.Initialize())
        return false;
    const SceneKind scenes[] = {
        { "Small scene", 1000, 4 },
        { "Many objects", 8000, 4 },
        { "Detailed meshes", 1000, 32 },
    };
    bool good = true;
    for (const SceneKind& scene : scenes)
        good = bench.Run(scene, name, &scene == scenes) && good;
    std::printf(good ? "Checks passed\n" : "CHECKS FAILED\n");
    return good;
}
