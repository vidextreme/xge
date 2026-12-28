// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// Measures ways to read soft shadows of the sun (device.soft.hlsl) from the same four cascades of 1024: today's 3x3, weighted
// 3x3, PCSS, and PCSS behind a gate that reads the nearest and farthest depth per block of texels (O-PCF 2). The surfaces are in
// the depth buffer already, so a way's time is that of one shaded pixel each. Every picture is saved and compared with 256 rays
// per pixel to the sun's disc.
#include "rhi/xgRHI.h"
#include "xgMat4x4.h"
#include <algorithm>
#include <cmath>
#include <cstdio>
#include <cstring>
#include <random>
#include <string>
#include <vector>

#include "dxil.VSSunCaster.h"
#include "dxil.VSSunScene.h"
#include "dxil.CSSoftBlocks.h"
#include "spv.VSSunCaster.h"
#include "spv.VSSunScene.h"
#include "spv.CSSoftBlocks.h"
#include "dxil.PSSoftNone.h"
#include "dxil.PSSoftToday.h"
#include "dxil.PSSoftWeighted.h"
#include "dxil.PSSoftPcss8.h"
#include "dxil.PSSoftPcss16.h"
#include "dxil.PSSoftPcss16Turned.h"
#include "dxil.PSSoftGate8.h"
#include "dxil.PSSoftGate16.h"
#include "dxil.PSSoftCoarse8.h"
#include "dxil.PSSoftCoarse16.h"
#include "dxil.PSSoftCoarse16Turned.h"
#include "dxil.PSSoftTruth.h"
#include "spv.PSSoftNone.h"
#include "spv.PSSoftToday.h"
#include "spv.PSSoftWeighted.h"
#include "spv.PSSoftPcss8.h"
#include "spv.PSSoftPcss16.h"
#include "spv.PSSoftPcss16Turned.h"
#include "spv.PSSoftGate8.h"
#include "spv.PSSoftGate16.h"
#include "spv.PSSoftCoarse8.h"
#include "spv.PSSoftCoarse16.h"
#include "spv.PSSoftCoarse16Turned.h"
#include "spv.PSSoftTruth.h"
using namespace xg;

namespace {

    constexpr uint32_t Width = 1920;
    constexpr uint32_t Height = 1080;
    constexpr float FieldOfView = 1.0471976f;
    constexpr float SplitEnds[4] = { 6.5f, 13.6f, 24.0f, 50.0f };
    constexpr int MapSize = 1024;
    // The widest filter and its search reach 16 texels, plus the offset along the normal.
    constexpr int Border = 20;
    // How far above and below the eye, along the sun's direction, the cascades keep depths.
    constexpr float DepthBefore = 80.0f;
    constexpr float DepthAfter = 80.0f;
    constexpr uint32_t Levels = 5;
    constexpr uint32_t WarmUp = 20;
    constexpr uint32_t Frames = 120;
    constexpr uint32_t Strips = 90;
    const char* const WayNames[] = { "no shadow", "today, 3x3", "weighted 3x3", "PCSS 8+8", "PCSS 16+16", "PCSS 16+16, turned", "O-PCF 2, 8+8", "O-PCF 2, 16+16",
        "O-PCF 2 coarser maps, 8+8", "O-PCF 2 coarser maps, 16+16", "O-PCF 2 coarser, 16+16, turned" };
    const char* const FileNames[] = { "none", "today", "weighted", "pcss8", "pcss16", "pcss16turned", "gate8", "gate16", "coarse8", "coarse16", "coarse16turned", "truth" };
    constexpr uint32_t WayCount = static_cast<uint32_t>(std::size(WayNames));
    constexpr uint32_t Truth = WayCount;

    enum class Scene
    {
        Yard,
        Ladder,
    };

    struct Sun
    {
        const char* Name;
        const char* File;
        Vec3 Direction;
        float Degrees;
    };

    struct Constants
    {
        float ViewProjection[16];
        uint32_t Instances;
        uint32_t List;
        uint32_t ListOffset;
        uint32_t Atlas;
    };

    struct BlockConstants
    {
        uint32_t Atlas;
        uint32_t Blocks;
        uint32_t Source;
        uint32_t Target;
        int32_t Origin[2];
        uint32_t Size;
        uint32_t FromDepth;
    };

    struct ShaderSplit
    {
        float Texel;
        float Far;
        float DepthStart;
        float DepthRange;
        int32_t Origin[2];
        int32_t Size;
        uint32_t Blocks;
    };

    struct FrameConstants
    {
        float Eye[4];
        float Right[4];
        float Up[4];
        float Direction[4];
        ShaderSplit Splits[4];
        uint32_t Levels[4];
        uint32_t LastLevel;
        uint32_t BlockBuffer;
        float Tangent;
        uint32_t Boxes;
    };

    struct Vertex
    {
        float Position[3];
        float Normal[3];
    };

    struct Instance
    {
        float Center[3];
        // 1: a ball as wide as Extent, 0: a box.
        float Round;
        float Extent[3];
        float Pad1;
    };

    struct Texture
    {
        rhi::TextureHandle Handle;
        rhi::TextureState State = rhi::TextureState::Undefined;
    };

    class SoftBench
    {
    public:
        SoftBench(rhi::Device& device, Scene scene) : _device(device), _scene(scene) {}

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
            desc.DebugName = "Soft Casters";
            desc.DepthBias = 1;
            desc.DepthBiasSlope = 1.5f;
            _caster = _device.CreateGraphicsPipeline(desc);
            desc.DepthBias = 0;
            desc.DepthBiasSlope = 0.0f;
            desc.VS = code(_dxilVSSunScene, _spvVSSunScene);
            desc.ColorFormat = rhi::Format::RGBA8Unorm;
            desc.DebugName = "Soft Forward";
            const rhi::ShaderBytecode pixels[WayCount + 1] = {
                code(_dxilPSSoftNone, _spvPSSoftNone),
                code(_dxilPSSoftToday, _spvPSSoftToday),
                code(_dxilPSSoftWeighted, _spvPSSoftWeighted),
                code(_dxilPSSoftPcss8, _spvPSSoftPcss8),
                code(_dxilPSSoftPcss16, _spvPSSoftPcss16),
                code(_dxilPSSoftPcss16Turned, _spvPSSoftPcss16Turned),
                code(_dxilPSSoftGate8, _spvPSSoftGate8),
                code(_dxilPSSoftGate16, _spvPSSoftGate16),
                code(_dxilPSSoftCoarse8, _spvPSSoftCoarse8),
                code(_dxilPSSoftCoarse16, _spvPSSoftCoarse16),
                code(_dxilPSSoftCoarse16Turned, _spvPSSoftCoarse16Turned),
                code(_dxilPSSoftTruth, _spvPSSoftTruth)
            };
            bool good = static_cast<bool>(_caster);
            for (uint32_t i = 0; i <= WayCount; ++i)
            {
                desc.PS = pixels[i];
                _forward[i] = _device.CreateGraphicsPipeline(desc);
                good = good && _forward[i];
            }
            rhi::ComputePipelineDesc compute;
            compute.CS = code(_dxilCSSoftBlocks, _spvCSSoftBlocks);
            compute.DebugName = "Soft Blocks";
            _blocksPipeline = _device.CreateComputePipeline(compute);
            const rhi::TextureUsage depth = rhi::TextureUsage::DepthTarget | rhi::TextureUsage::Sampled;
            _atlas = Target(MapSize * 2, MapSize * 2, rhi::Format::D32Float, depth, "Soft Map");
            _depth = Target(Width, Height, rhi::Format::D32Float, depth, "Bench Depth");
            _color = Target(Width, Height, rhi::Format::RGBA8Unorm, rhi::TextureUsage::ColorTarget | rhi::TextureUsage::Sampled | rhi::TextureUsage::CopySrc, "Bench Color");
            uint32_t offset = 0;
            for (uint32_t level = 0; level < Levels; ++level)
            {
                _levelOffsets[level] = offset;
                offset += (MapSize >> (level + 2)) * (MapSize >> (level + 2)) * 8;
            }
            _blockBytes = offset;
            BuildScene();
            const rhi::BufferUsage read = rhi::BufferUsage::Storage | rhi::BufferUsage::CopyDst;
            std::vector<uint32_t> list(_instances.size());
            for (uint32_t i = 0; i < list.size(); ++i)
                list[i] = i;
            _vertexBuffer = Upload(_vertices.data(), _vertices.size() * sizeof(Vertex), rhi::BufferUsage::Vertex | rhi::BufferUsage::CopyDst, rhi::BufferState::Vertex);
            _indexBuffer = Upload(_indices.data(), _indices.size() * 4, rhi::BufferUsage::Index | rhi::BufferUsage::CopyDst, rhi::BufferState::Index);
            _instanceBuffer = Upload(_instances.data(), _instances.size() * sizeof(Instance), read, rhi::BufferState::ShaderRead);
            _listBuffer = Upload(list.data(), list.size() * 4, read, rhi::BufferState::ShaderRead);
            _blocks = Create({ _blockBytes * 4ull, rhi::BufferUsage::StorageWrite, rhi::MemoryKind::Device, "Soft Blocks" });
            _pitch = rhi::ReadbackPitch(rhi::Format::RGBA8Unorm, Width);
            _picture = (static_cast<uint64_t>(_pitch) * Height + rhi::ReadbackPlacementAlignment - 1) / rhi::ReadbackPlacementAlignment * rhi::ReadbackPlacementAlignment;
            _pixels = Create({ _picture * (WayCount + 1), rhi::BufferUsage::CopyDst, rhi::MemoryKind::Readback, "Pixels" });
            return good && _blocksPipeline && _atlas.Handle && _depth.Handle && _color.Handle && _vertexBuffer && _indexBuffer && _instanceBuffer && _listBuffer && _blocks && _pixels
                && _device.GetCapabilities().Timestamps && _device.Flush();
        }

        bool Run(const Sun& sun, const char* backend)
        {
            _direction = Normalize(sun.Direction);
            _right = Normalize(Cross(Vec3(0.0f, 1.0f, 0.0f), _direction));
            _up = Cross(_direction, _right);
            _tangent = std::tan(sun.Degrees * 0.5f * 0.01745329252f);
            const Vec3 eye = _scene == Scene::Yard ? Vec3(-0.6f, 1.75f, -4.6f) : Vec3(0.75f, 3.5f, -4.0f);
            const Vec3 target = _scene == Scene::Yard ? eye + Normalize(Vec3(0.05f, -0.2f, 1.0f)) : Vec3(0.75f, 0.45f, -0.75f);
            const Mat4x4 view = Mat4x4::LookAtLH(eye, target, Vec3(0.0f, 1.0f, 0.0f));
            _camera = view * Mat4x4::PerspectiveFovLH(FieldOfView, static_cast<float>(Width) / Height, 0.1f, 200.0f);
            FrameConstants frame = FrameOf(eye);

            std::vector<double> times[WayCount];
            std::vector<double> blockTimes;
            std::vector<double> mapTimes;
            const uint64_t first = _device.FrameIndex();
            for (uint32_t step = 0; step < Frames; ++step)
            {
                rhi::CommandList* commands = _device.BeginCommands();
                if (!commands)
                    return false;
                commands->WriteTimestamp();
                DrawMaps(commands, frame);
                commands->WriteTimestamp();
                MakeBlocks(commands, frame);
                commands->WriteTimestamp();
                Shade(commands, 0, frame, 0, Height, true);
                for (uint32_t w = 0; w < WayCount; ++w)
                {
                    commands->WriteTimestamp();
                    Shade(commands, w, frame, 0, Height, false);
                    commands->WriteTimestamp();
                    if (step + 1 == Frames)
                        Keep(commands, w);
                }
                if (!_device.Submit(commands) || (step + 1 == Frames && !_device.Flush()))
                    return false;
                _device.EndFrame();
                uint64_t measured = 0;
                const uint64_t* ticks = nullptr;
                double perMs = 1.0;
                if (_device.ReadTimestamps(measured, ticks, perMs) >= 3 + WayCount * 2 && measured >= first + WarmUp)
                {
                    mapTimes.push_back(static_cast<double>(ticks[1] - ticks[0]) / perMs);
                    blockTimes.push_back(static_cast<double>(ticks[2] - ticks[1]) / perMs);
                    for (uint32_t w = 0; w < WayCount; ++w)
                        times[w].push_back(static_cast<double>(ticks[4 + w * 2] - ticks[3 + w * 2]) / perMs);
                }
            }
            for (uint32_t strip = 0; strip < Strips; ++strip)
            {
                rhi::CommandList* commands = _device.BeginCommands();
                if (!commands)
                    return false;
                Shade(commands, Truth, frame, strip * Height / Strips, (strip + 1) * Height / Strips, false);
                if (strip + 1 == Strips)
                {
                    Keep(commands, Truth);
                    commands->BufferBarrier(_pixels, rhi::BufferState::CopyDst, rhi::BufferState::HostRead);
                }
                if (!_device.Submit(commands) || !_device.Flush())
                    return false;
                _device.EndFrame();
            }
            _kept = true;

            const double none = Median(times[0]);
            std::printf("%s\n  maps drawn whole %.3f ms, blocks of all four %.3f ms, %.1f MB\n", sun.Name, Median(mapTimes), Median(blockTimes), _blockBytes * 4.0 / 1048576.0);
            std::printf("  %-32s %8s %8s %8s %9s %9s %9s %9s\n", "", "ms", "added", "95%", "error", "no blur", "false", "missing");
            const auto* mapped = static_cast<const uint8_t*>(_device.MappedPointer(_pixels));
            std::vector<uint8_t> edges(static_cast<size_t>(Width) * Height);
            for (uint32_t w = 1; w <= WayCount; ++w)
                for (uint32_t i = 0; i < Width * Height; ++i)
                {
                    const int right = At(mapped, Truth, i);
                    edges[i] |= (right > 1 && right < 254) || std::abs(At(mapped, w, i) - right) > 5 ? 1 : 0;
                }
            for (uint32_t w = 0; w <= WayCount; ++w)
            {
                Save("soft." + std::string(backend) + "." + sun.File + "." + FileNames[w] + ".bmp", mapped + _picture * w);
                if (w == 0 || w == WayCount)
                    continue;
                double sum = 0.0;
                uint32_t count = 0;
                uint32_t penumbra = 0;
                uint32_t hard = 0;
                uint32_t wrongDark = 0;
                uint32_t wrongLit = 0;
                for (uint32_t i = 0; i < Width * Height; ++i)
                {
                    const int right = At(mapped, Truth, i);
                    const int shown = At(mapped, w, i);
                    if (edges[i])
                    {
                        sum += (shown - right) * (shown - right) / 65025.0;
                        ++count;
                    }
                    if (right > 25 && right < 230)
                    {
                        ++penumbra;
                        hard += shown == 0 || shown == 255 ? 1 : 0;
                    }
                    wrongDark += right == 255 && shown < 128 ? 1 : 0;
                    wrongLit += right == 0 && shown > 127 ? 1 : 0;
                }
                std::sort(times[w].begin(), times[w].end());
                std::printf("  %-32s %8.3f %8.3f %8.3f %9.3f %8.1f%% %9u %9u\n", WayNames[w], Median(times[w]), Median(times[w]) - none, times[w][times[w].size() * 95 / 100],
                    std::sqrt(sum / (std::max)(count, 1u)), 100.0 * hard / (std::max)(penumbra, 1u), wrongDark, wrongLit);
            }
            return true;
        }

        void Close()
        {
            _device.Flush();
            for (const rhi::BufferHandle buffer : _buffers)
                _device.DestroyBuffer(buffer);
            for (const Texture* texture : { &_atlas, &_depth, &_color })
                _device.DestroyTexture(texture->Handle);
            for (const rhi::PipelineHandle pipeline : _forward)
                _device.DestroyPipeline(pipeline);
            _device.DestroyPipeline(_caster);
            _device.DestroyPipeline(_blocksPipeline);
            for (uint32_t i = 0; i <= rhi::FramesInFlight; ++i)
                _device.EndFrame();
        }

    private:
        static double Median(std::vector<double> values)
        {
            if (values.empty())
                return 0.0;
            std::nth_element(values.begin(), values.begin() + values.size() / 2, values.end());
            return values[values.size() / 2];
        }

        int At(const uint8_t* pixels, uint32_t picture, uint32_t i) const
        {
            return pixels[_picture * picture + static_cast<uint64_t>(i / Width) * _pitch + i % Width * 4ull + 3];
        }

        FrameConstants FrameOf(const Vec3& eye) const
        {
            FrameConstants frame = {};
            for (int k = 0; k < 3; ++k)
            {
                frame.Eye[k] = (&eye.x)[k];
                frame.Right[k] = (&_right.x)[k];
                frame.Up[k] = (&_up.x)[k];
                frame.Direction[k] = (&_direction.x)[k];
            }
            for (int s = 0; s < 4; ++s)
                frame.Splits[s] = { SplitEnds[s] / static_cast<float>(MapSize / 2 - Border), SplitEnds[s], Dot(eye, _direction) - DepthBefore, DepthBefore + DepthAfter,
                    { s % 2 * MapSize, s / 2 * MapSize }, MapSize, _blockBytes * s };
            std::copy_n(_levelOffsets, 4, frame.Levels);
            frame.LastLevel = _levelOffsets[4];
            frame.BlockBuffer = _device.BufferIndex(_blocks);
            frame.Tangent = _tangent;
            frame.Boxes = static_cast<uint32_t>(_instances.size()) - 1;
            return frame;
        }

        void Bind(rhi::CommandList* commands, rhi::PipelineHandle pipeline)
        {
            commands->BindPipeline(pipeline);
            commands->BindVertexBuffer(_vertexBuffer, 0);
            commands->BindIndexBuffer(_indexBuffer, 0, IndexFormat::UInt32);
        }

        void DrawObjects(rhi::CommandList* commands, const float* viewProjection)
        {
            Constants constants = {};
            std::memcpy(constants.ViewProjection, viewProjection, sizeof(constants.ViewProjection));
            constants.Instances = _device.BufferIndex(_instanceBuffer);
            constants.List = _device.BufferIndex(_listBuffer);
            constants.Atlas = _device.BindlessIndex(_atlas.Handle);
            const uint32_t boxes = static_cast<uint32_t>(_instances.size()) - 1 - _balls;
            constants.ListOffset = boxes + _balls;
            commands->PushConstants(&constants, sizeof(constants));
            commands->DrawIndexed(6, 0, 0, 1);
            constants.ListOffset = 0;
            commands->PushConstants(&constants, sizeof(constants));
            commands->DrawIndexed(_ballIndices - 6, 6, 0, boxes);
            if (_balls == 0)
                return;
            constants.ListOffset = boxes;
            commands->PushConstants(&constants, sizeof(constants));
            commands->DrawIndexed(static_cast<uint32_t>(_indices.size()) - _ballIndices, _ballIndices, 0, _balls);
        }

        // Every cascade around the eye, drawn once per tile of its grid that it touches, since the map wraps around.
        void DrawMaps(rhi::CommandList* commands, const FrameConstants& frame)
        {
            MoveTo(commands, _atlas, rhi::TextureState::DepthTarget, true);
            rhi::RenderPassDesc pass;
            pass.Depth.Texture = _atlas.Handle;
            pass.Width = MapSize * 2;
            pass.Height = MapSize * 2;
            commands->BeginRenderPass(pass);
            Bind(commands, _caster);
            for (const ShaderSplit& split : frame.Splits)
            {
                const Vec3 eye(frame.Eye[0], frame.Eye[1], frame.Eye[2]);
                const int middle[2] = { static_cast<int>(std::floor(Dot(eye, _right) / split.Texel)), static_cast<int>(std::floor(-Dot(eye, _up) / split.Texel)) };
                const float half = static_cast<float>(MapSize / 2);
                const float scale = 1.0f / (half * split.Texel);
                float matrix[16] = {};
                for (int k = 0; k < 3; ++k)
                {
                    matrix[k * 4] = (&_right.x)[k] * scale;
                    matrix[k * 4 + 1] = (&_up.x)[k] * scale;
                    matrix[k * 4 + 2] = (&_direction.x)[k] / split.DepthRange;
                }
                matrix[12] = -static_cast<float>(middle[0]) / half;
                matrix[13] = static_cast<float>(middle[1]) / half;
                matrix[14] = -split.DepthStart / split.DepthRange;
                matrix[15] = 1.0f;
                int low[2];
                for (int a = 0; a < 2; ++a)
                    low[a] = static_cast<int>(std::floor(static_cast<float>(middle[a] - MapSize / 2) / MapSize));
                for (int y = low[1]; y <= low[1] + 1; ++y)
                    for (int x = low[0]; x <= low[0] + 1; ++x)
                    {
                        const int x0 = (std::max)(middle[0] - MapSize / 2, x * MapSize);
                        const int y0 = (std::max)(middle[1] - MapSize / 2, y * MapSize);
                        const int width = (std::min)(middle[0] + MapSize / 2, (x + 1) * MapSize) - x0;
                        const int height = (std::min)(middle[1] + MapSize / 2, (y + 1) * MapSize) - y0;
                        if (width <= 0 || height <= 0)
                            continue;
                        commands->SetViewport(static_cast<float>(split.Origin[0] + middle[0] - MapSize / 2 - x * MapSize), static_cast<float>(split.Origin[1] + middle[1] - MapSize / 2 - y * MapSize),
                            static_cast<float>(MapSize), static_cast<float>(MapSize));
                        commands->SetScissor(split.Origin[0] + x0 - x * MapSize, split.Origin[1] + y0 - y * MapSize, static_cast<uint32_t>(width), static_cast<uint32_t>(height));
                        DrawObjects(commands, matrix);
                    }
            }
            commands->EndRenderPass();
            MoveTo(commands, _atlas, rhi::TextureState::ShaderRead, false);
        }

        void MakeBlocks(rhi::CommandList* commands, const FrameConstants& frame)
        {
            commands->BufferBarrier(_blocks, _blocksMade ? rhi::BufferState::ShaderRead : rhi::BufferState::Undefined, rhi::BufferState::Storage);
            _blocksMade = true;
            commands->BindPipeline(_blocksPipeline);
            for (uint32_t level = 0; level < Levels; ++level)
            {
                if (level > 0)
                    commands->BufferBarrier(_blocks, rhi::BufferState::Storage, rhi::BufferState::Storage);
                for (const ShaderSplit& split : frame.Splits)
                {
                    const uint32_t size = static_cast<uint32_t>(MapSize) >> (level + 2);
                    const BlockConstants constants = { _device.BindlessIndex(_atlas.Handle), _device.BufferIndex(_blocks), level > 0 ? split.Blocks + _levelOffsets[level - 1] : 0,
                        split.Blocks + _levelOffsets[level], { split.Origin[0], split.Origin[1] }, size, level == 0 ? 1u : 0u };
                    commands->PushConstants(&constants, sizeof(constants));
                    commands->Dispatch((size + 7) / 8, (size + 7) / 8, 1);
                }
            }
            commands->BufferBarrier(_blocks, rhi::BufferState::Storage, rhi::BufferState::ShaderRead);
        }

        // Shades the rows from top to bottom; clear starts the depth buffer and fills it.
        void Shade(rhi::CommandList* commands, uint32_t way, const FrameConstants& frame, uint32_t top, uint32_t bottom, bool clear)
        {
            MoveTo(commands, _color, rhi::TextureState::ColorTarget, top == 0);
            if (_depth.State != rhi::TextureState::DepthTarget)
                MoveTo(commands, _depth, rhi::TextureState::DepthTarget, true);
            rhi::RenderPassDesc pass;
            pass.Color.Texture = _color.Handle;
            pass.Color.Load = top == 0 ? rhi::LoadOp::Clear : rhi::LoadOp::Load;
            pass.Depth.Texture = _depth.Handle;
            pass.Depth.Load = clear ? rhi::LoadOp::Clear : rhi::LoadOp::Load;
            pass.Depth.Store = rhi::StoreOp::Store;
            pass.Width = Width;
            pass.Height = Height;
            commands->BeginRenderPass(pass);
            commands->SetViewport(0.0f, 0.0f, static_cast<float>(Width), static_cast<float>(Height));
            commands->SetScissor(0, static_cast<int32_t>(top), Width, bottom - top);
            Bind(commands, _forward[way]);
            commands->SetPassConstants(&frame, sizeof(frame));
            DrawObjects(commands, &_camera[0][0]);
            commands->EndRenderPass();
        }

        void Keep(rhi::CommandList* commands, uint32_t place)
        {
            if (place == 0 && _kept)
                commands->BufferBarrier(_pixels, rhi::BufferState::HostRead, rhi::BufferState::CopyDst);
            MoveTo(commands, _color, rhi::TextureState::CopySrc, false);
            commands->CopyTextureRegionToBuffer(_color.Handle, 0, 0, Width, Height, _pixels, _picture * place, _pitch);
        }

        void Box(float x, float y, float z, float halfX, float halfY, float halfZ)
        {
            _instances.push_back({ { x, y, z }, 0.0f, { halfX, halfY, halfZ }, 0.0f });
        }

        // The ground comes last.
        void BuildScene()
        {
            _indices = { 0, 1, 2, 2, 1, 3 };
            for (int i = 0; i < 4; ++i)
                _vertices.push_back({ { i % 2 ? 1.0f : -1.0f, 0.0f, i / 2 ? 1.0f : -1.0f }, { 0.0f, 1.0f, 0.0f } });
            for (int side = 0; side < 6; ++side)
            {
                const uint32_t base = static_cast<uint32_t>(_vertices.size());
                const int axis = side / 2;
                for (int i = 0; i < 4; ++i)
                {
                    Vertex vertex = {};
                    vertex.Normal[axis] = vertex.Position[axis] = side % 2 ? 1.0f : -1.0f;
                    vertex.Position[(axis + 1) % 3] = i % 2 ? 1.0f : -1.0f;
                    vertex.Position[(axis + 2) % 3] = i / 2 ? 1.0f : -1.0f;
                    _vertices.push_back(vertex);
                }
                for (const uint32_t index : { 0u, 1u, 2u, 1u, 3u, 2u })
                    _indices.push_back(base + index);
            }
            AddBallMesh();
            if (_scene == Scene::Yard)
                BuildYard();
            else
                BuildLadder();
            _instances.push_back({ { 0.0f, 0.0f, 0.0f }, 0.0f, { 150.0f, 1.0f, 150.0f }, 0.0f });
        }

        // A fence, a crate, a post, boards at three heights, wires, leaves and a tower whose shadow crosses the view, then boxes and
        // posts in the distance.
        void BuildYard()
        {
            for (int i = 0; i < 26; ++i)
                Box(-4.0f + 0.14f * static_cast<float>(i), 0.55f, 0.2f, 0.012f, 0.55f, 0.012f);
            Box(-2.25f, 1.1f, 0.2f, 1.8f, 0.02f, 0.02f);
            Box(-2.25f, 0.15f, 0.2f, 1.8f, 0.015f, 0.015f);
            Box(0.7f, 0.35f, -0.3f, 0.35f, 0.35f, 0.35f);
            Box(2.6f, 1.5f, 0.6f, 0.05f, 1.5f, 0.05f);
            Box(0.4f, 0.6f, 1.6f, 0.4f, 0.02f, 0.4f);
            Box(1.2f, 2.5f, 1.2f, 0.4f, 0.02f, 0.4f);
            Box(-1.0f, 6.0f, 0.2f, 0.4f, 0.02f, 0.4f);
            Box(0.0f, 4.0f, 2.0f, 12.0f, 0.012f, 0.012f);
            Box(0.0f, 4.0f, 2.5f, 12.0f, 0.012f, 0.012f);
            Box(-20.0f, 12.0f, -13.0f, 1.5f, 12.0f, 1.5f);
            std::mt19937 random(7);
            std::uniform_real_distribution<float> unit(0.0f, 1.0f);
            for (int i = 0; i < 220; ++i)
            {
                const float x = unit(random) * 2.0f - 1.0f;
                const float y = unit(random) * 2.0f - 1.0f;
                const float z = unit(random) * 2.0f - 1.0f;
                const float size = 0.03f + 0.05f * unit(random);
                Box(2.2f + x * 1.3f, 5.0f + y * 0.9f, 0.4f + z * 1.3f, size, 0.008f, size * 0.7f);
            }
            for (int i = 0; i < 160; ++i)
            {
                const float x = (unit(random) - 0.5f) * 60.0f;
                const float z = 7.0f + unit(random) * 40.0f;
                const float height = i % 3 == 0 ? 1.5f : 0.2f + 0.8f * unit(random);
                const float width = i % 3 == 0 ? 0.04f : 0.15f + 0.5f * unit(random);
                Box(x, height, z, width, height, width);
            }
        }

        void AddBallMesh()
        {
            constexpr uint32_t Rings = 48;
            constexpr uint32_t Sides = 96;
            _ballIndices = static_cast<uint32_t>(_indices.size());
            const uint32_t base = static_cast<uint32_t>(_vertices.size());
            for (uint32_t ring = 0; ring <= Rings; ++ring)
                for (uint32_t side = 0; side <= Sides; ++side)
                {
                    const float polar = 3.14159265f * static_cast<float>(ring) / Rings;
                    const float around = 6.28318531f * static_cast<float>(side) / Sides;
                    const float x = std::sin(polar) * std::cos(around);
                    const float y = std::cos(polar);
                    const float z = std::sin(polar) * std::sin(around);
                    _vertices.push_back({ { x, y, z }, { x, y, z } });
                }
            for (uint32_t ring = 0; ring < Rings; ++ring)
                for (uint32_t side = 0; side < Sides; ++side)
                {
                    const uint32_t a = base + ring * (Sides + 1) + side;
                    const uint32_t b = a + Sides + 1;
                    for (const uint32_t index : { a, a + 1, b, b, a + 1, b + 1 })
                        _indices.push_back(index);
                }
        }

        // The boxes come before the balls.
        void Ball(float x, float y, float z, float radius)
        {
            _instances.push_back({ { x, y, z }, 1.0f, { radius, radius, radius }, 0.0f });
            ++_balls;
        }

        // Clear shapes on an empty floor, for pictures that explain the ways.
        void BuildLadder()
        {
            Box(-0.36f, 1.1f, 0.0f, 0.05f, 1.1f, 0.04f);
            Box(0.36f, 1.1f, 0.0f, 0.05f, 1.1f, 0.04f);
            for (int i = 0; i < 5; ++i)
                Box(0.0f, 0.3f + 0.4f * static_cast<float>(i), 0.0f, 0.36f, 0.035f, 0.035f);
            Ball(1.35f, 0.6f, 0.4f, 0.6f);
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

        void Save(const std::string& name, const uint8_t* pixels) const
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
                    const uint8_t* p = pixels + static_cast<uint64_t>(y) * _pitch + x * 4ull;
                    row[x * 4] = p[2];
                    row[x * 4 + 1] = p[1];
                    row[x * 4 + 2] = p[0];
                    row[x * 4 + 3] = p[3];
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
        Scene _scene;
        rhi::PipelineHandle _caster;
        rhi::PipelineHandle _forward[WayCount + 1];
        rhi::PipelineHandle _blocksPipeline;
        Texture _atlas;
        Texture _depth;
        Texture _color;
        Vec3 _direction;
        Vec3 _right;
        Vec3 _up;
        Mat4x4 _camera;
        float _tangent = 0.0f;
        uint32_t _levelOffsets[Levels] = {};
        uint32_t _blockBytes = 0;
        uint32_t _pitch = 0;
        uint64_t _picture = 0;
        bool _blocksMade = false;
        bool _kept = false;
        std::vector<Vertex> _vertices;
        std::vector<uint32_t> _indices;
        std::vector<Instance> _instances;
        uint32_t _ballIndices = 0;
        uint32_t _balls = 0;
        std::vector<rhi::BufferHandle> _buffers;
        rhi::BufferHandle _vertexBuffer;
        rhi::BufferHandle _indexBuffer;
        rhi::BufferHandle _instanceBuffer;
        rhi::BufferHandle _listBuffer;
        rhi::BufferHandle _blocks;
        rhi::BufferHandle _pixels;
    };

}

bool RunSoftBench(rhi::Device& device, const char* name)
{
    std::printf("== %s\n", name);
    SoftBench bench(device, Scene::Yard);
    if (!bench.Initialize())
        return false;
    const Sun suns[] = {
        { "High sun, 0.53 degrees", "high053", Vec3(0.45f, -0.72f, 0.53f), 0.53f },
        { "High sun, 2 degrees", "high2", Vec3(0.45f, -0.72f, 0.53f), 2.0f },
        { "High sun, 5 degrees", "high5", Vec3(0.45f, -0.72f, 0.53f), 5.0f },
        { "Low sun, 2 degrees", "low2", Vec3(0.75f, -0.3f, 0.35f), 2.0f },
    };
    bool good = true;
    for (const Sun& sun : suns)
        good = bench.Run(sun, name) && good;
    bench.Close();
    SoftBench simple(device, Scene::Ladder);
    good = simple.Initialize() && simple.Run({ "Ladder, 3 degrees", "ladder", Vec3(0.55f, -0.62f, -0.5f), 3.0f }, name) && good;
    simple.Close();
    return good;
}
