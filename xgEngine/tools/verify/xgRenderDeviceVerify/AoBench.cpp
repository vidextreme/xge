// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// Measures ways to find ambient occlusion from the depth buffer (device.ao.hlsl): SDAO with stored and rebuilt normals and SSAO
// with a projection per point, with 8 and 16 points, in full and half size, each with the same blur. Every picture is compared
// with 256 rays per pixel. With tune, SDAO runs with many settings instead and the closest ones are listed.
#include "rhi/xgRHI.h"
#include "xgMat4x4.h"
#include <algorithm>
#include <cmath>
#include <cstdio>
#include <cstring>
#include <random>
#include <string>
#include <vector>

#include "dxil.PSAoSdao8.h"
#include "dxil.PSAoSdao16.h"
#include "dxil.PSAoRebuilt16.h"
#include "dxil.PSAoSsao8.h"
#include "dxil.PSAoSsao16.h"
#include "dxil.PSAoBlur.h"
#include "dxil.PSAoGrow.h"
#include "dxil.PSAoTruth.h"
#include "dxil.PSAoNormal.h"
#include "dxil.VSAoScene.h"
#include "dxil.VSAoScreen.h"
#include "spv.PSAoSdao8.h"
#include "spv.PSAoSdao16.h"
#include "spv.PSAoRebuilt16.h"
#include "spv.PSAoSsao8.h"
#include "spv.PSAoSsao16.h"
#include "spv.PSAoBlur.h"
#include "spv.PSAoGrow.h"
#include "spv.PSAoTruth.h"
#include "spv.PSAoNormal.h"
#include "spv.VSAoScene.h"
#include "spv.VSAoScreen.h"
using namespace xg;

namespace {

    constexpr uint32_t Width = 1920;
    constexpr uint32_t Height = 1080;
    constexpr float FieldOfView = 1.0471976f;
    constexpr float Near = 0.1f;
    constexpr float Far = 200.0f;
    constexpr uint32_t WarmUp = 20;
    constexpr uint32_t Frames = 120;
    constexpr uint32_t Strips = 30;
    const char* const WayNames[] = { "SDAO 8", "SDAO 16", "SDAO 16, rebuilt normals", "SSAO 8", "SSAO 16" };
    const char* const FileNames[] = { "sdao8", "sdao16", "rebuilt16", "ssao8", "ssao16" };
    constexpr uint32_t WayCount = static_cast<uint32_t>(std::size(WayNames));
    constexpr float WayPowers[WayCount] = { 1.5f, 1.5f, 1.5f, 1.25f, 1.25f };

    enum class Scene
    {
        Room,
        Yard,
        Crowd,
    };

    struct Case
    {
        const char* Name;
        const char* File;
        Vec3 Eye;
        float Pitch;
        float Radius;
        // Left out of the tuning, to see how it does on something else.
        bool New = false;
    };

    // How SDAO weighs what lies in front of a point, in shares of the radius.
    struct Look
    {
        float Bias = 0.01f;
        float FadeStart = 0.2f;
        float FadeWidth = 1.5f;
        float Sharpness = 20.0f;
        // 0: the way's own.
        float Power = 0.0f;
    };

    struct Constants
    {
        float ViewProjection[16];
        uint32_t Instances;
        uint32_t List;
        uint32_t ListOffset;
        uint32_t Pad;
    };

    struct FrameConstants
    {
        float Eye[4];
        float Right[4];
        float Up[4];
        float Forward[4];
        int32_t Size[2];
        int32_t Step;
        uint32_t Depth;
        uint32_t Normal;
        uint32_t Source;
        uint32_t Boxes;
        float Radius;
        float Tangent[2];
        float Near;
        float Far;
        float Bias;
        float FadeStart;
        float FadeWidth;
        float Sharpness;
        float Power;
        float Intensity;
        float Pad[2];
    };
    static_assert(sizeof(FrameConstants) == 144, "FrameConstants is read by device.ao.hlsl");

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
        float Pad;
    };

    struct Texture
    {
        rhi::TextureHandle Handle;
        rhi::TextureState State = rhi::TextureState::Undefined;
    };

    class AoBench
    {
    public:
        AoBench(rhi::Device& device, Scene scene) : _device(device), _scene(scene) {}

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
            desc.VS = code(_dxilVSAoScene, _spvVSAoScene);
            desc.DebugName = "Depth Only";
            _depthOnly = _device.CreateGraphicsPipeline(desc);
            desc.PS = code(_dxilPSAoNormal, _spvPSAoNormal);
            desc.ColorFormat = rhi::Format::RGBA16Float;
            desc.DebugName = "Normals";
            _normals = _device.CreateGraphicsPipeline(desc);
            const rhi::ShaderBytecode pixels[WayCount] = {
                code(_dxilPSAoSdao8, _spvPSAoSdao8),
                code(_dxilPSAoSdao16, _spvPSAoSdao16),
                code(_dxilPSAoRebuilt16, _spvPSAoRebuilt16),
                code(_dxilPSAoSsao8, _spvPSAoSsao8),
                code(_dxilPSAoSsao16, _spvPSAoSsao16)
            };
            auto screen = [&](const rhi::ShaderBytecode& pixel, const char* name) {
                rhi::GraphicsPipelineDesc pass;
                pass.VS = code(_dxilVSAoScreen, _spvVSAoScreen);
                pass.PS = pixel;
                pass.ColorFormat = rhi::Format::RGBA8Unorm;
                pass.DebugName = name;
                return _device.CreateGraphicsPipeline(pass);
            };
            bool good = _depthOnly && _normals;
            for (uint32_t w = 0; w < WayCount; ++w)
            {
                _ways[w] = screen(pixels[w], WayNames[w]);
                good = good && _ways[w];
            }
            _blur = screen(code(_dxilPSAoBlur, _spvPSAoBlur), "AO Blur");
            _grow = screen(code(_dxilPSAoGrow, _spvPSAoGrow), "AO Grow");
            _truth = screen(code(_dxilPSAoTruth, _spvPSAoTruth), "AO Truth");
            const rhi::TextureUsage color = rhi::TextureUsage::ColorTarget | rhi::TextureUsage::Sampled | rhi::TextureUsage::CopySrc;
            _depth = Target(Width, Height, rhi::Format::D32Float, rhi::TextureUsage::DepthTarget | rhi::TextureUsage::Sampled, "Bench Depth");
            _normal = Target(Width, Height, rhi::Format::RGBA16Float, color, "Bench Normals");
            _final = Target(Width, Height, rhi::Format::RGBA8Unorm, color, "Bench AO Grown");
            for (int size = 0; size < 2; ++size)
                for (Texture& texture : _light[size])
                    texture = Target(Width >> size, Height >> size, rhi::Format::RGBA8Unorm, color, "Bench AO");
            BuildScene();
            const rhi::BufferUsage read = rhi::BufferUsage::Storage | rhi::BufferUsage::CopyDst;
            std::vector<uint32_t> list(_instances.size());
            for (uint32_t i = 0; i < list.size(); ++i)
                list[i] = i;
            _vertexBuffer = Upload(_vertices.data(), _vertices.size() * sizeof(Vertex), rhi::BufferUsage::Vertex | rhi::BufferUsage::CopyDst, rhi::BufferState::Vertex);
            _indexBuffer = Upload(_indices.data(), _indices.size() * 4, rhi::BufferUsage::Index | rhi::BufferUsage::CopyDst, rhi::BufferState::Index);
            _instanceBuffer = Upload(_instances.data(), _instances.size() * sizeof(Instance), read, rhi::BufferState::ShaderRead);
            _listBuffer = Upload(list.data(), list.size() * 4, read, rhi::BufferState::ShaderRead);
            _pitch = rhi::ReadbackPitch(rhi::Format::RGBA8Unorm, Width);
            _pixels = Create({ static_cast<uint64_t>(_pitch) * Height, rhi::BufferUsage::CopyDst, rhi::MemoryKind::Readback, "Pixels" });
            return good && _blur && _grow && _truth && _depth.Handle && _normal.Handle && _final.Handle && _vertexBuffer && _indexBuffer && _instanceBuffer
                && _listBuffer && _pixels && _device.GetCapabilities().Timestamps && _device.Flush();
        }

        bool Measure(const Case& view, const Look& look, const char* backend)
        {
            Aim(view, look);
            std::vector<double> times[WayCount][2][3];
            const uint64_t first = _device.FrameIndex();
            for (uint32_t step = 0; step < Frames; ++step)
            {
                rhi::CommandList* commands = _device.BeginCommands();
                if (!commands)
                    return false;
                DrawScene(commands, false);
                for (uint32_t w = 0; w < WayCount; ++w)
                    for (int half = 0; half < 2; ++half)
                        Occlusion(commands, w, half, true);
                if (!_device.Submit(commands))
                    return false;
                _device.EndFrame();
                uint64_t measured = 0;
                const uint64_t* ticks = nullptr;
                double perMs = 1.0;
                if (_device.ReadTimestamps(measured, ticks, perMs) < WayCount * 8 || measured < first + WarmUp)
                    continue;
                for (uint32_t w = 0; w < WayCount; ++w)
                    for (int half = 0; half < 2; ++half)
                        for (int part = 0; part < 3; ++part)
                            times[w][half][part].push_back(static_cast<double>(ticks[(w * 2 + half) * 4 + part + 1] - ticks[(w * 2 + half) * 4 + part]) / perMs);
            }
            std::vector<uint8_t> right;
            if (!_device.Flush() || !TraceTruth(right))
                return false;
            Save(std::string("ao.") + backend + "." + view.File + ".truth.bmp", right);
            std::printf("%s, radius %.2f m\n  %-28s %8s %8s %8s %8s %9s %9s %9s %11s\n", view.Name, view.Radius, "", "ms", "find", "blur", "grow", "no blur", "error", "average", "false dark");
            for (int half = 0; half < 2; ++half)
                for (uint32_t w = 0; w < WayCount; ++w)
                {
                    std::vector<uint8_t> raw;
                    std::vector<uint8_t> shown;
                    if ((half == 0 && !Picture(w, 0, false, raw)) || !Picture(w, half, true, shown))
                        return false;
                    const std::string name = std::string("ao.") + backend + "." + view.File + "." + FileNames[w] + (half ? ".half" : "");
                    Save(name + ".bmp", shown);
                    if (half == 0)
                        Save(name + ".raw.bmp", raw);
                    double parts[3];
                    for (int part = 0; part < 3; ++part)
                        parts[part] = Median(times[w][half][part]);
                    const Result blurred = Compare(shown, right);
                    std::printf("  %-28s %8.3f %8.3f %8.3f %8.3f %9.4f %9.4f %9.4f %11.4f\n", (std::string(WayNames[w]) + (half ? ", half" : "")).c_str(), parts[0] + parts[1] + parts[2], parts[0],
                        parts[1], parts[2], half ? 0.0 : Compare(raw, right).Error, blurred.Error, blurred.Shift, blurred.FalseDark);
                }
            return true;
        }

        // The error of a way after the blur for every look, added to totals.
        bool Tune(const Case& view, uint32_t way, const std::vector<Look>& looks, std::vector<double>& totals)
        {
            Aim(view, looks.front());
            if (!RunScene())
                return false;
            std::vector<uint8_t> right;
            std::vector<uint8_t> shown;
            if (!TraceTruth(right))
                return false;
            double size = 0.0;
            for (const uint8_t light : right)
                size += (255 - light) * (255 - light) / 65025.0;
            size = std::sqrt(size / right.size());
            for (size_t i = 0; i < looks.size(); ++i)
            {
                Aim(view, looks[i]);
                if (!Picture(way, 0, true, shown))
                    return false;
                totals[i] += Compare(shown, right).Error / size;
            }
            return true;
        }

        // What drawing the scene's depth on its own costs, against drawing its normals over that depth.
        bool MeasureDepth(const Case& view, const char* name)
        {
            Aim(view, {});
            std::vector<double> times;
            const uint64_t first = _device.FrameIndex();
            for (uint32_t step = 0; step < Frames; ++step)
            {
                rhi::CommandList* commands = _device.BeginCommands();
                if (!commands)
                    return false;
                commands->WriteTimestamp();
                DrawScene(commands, true);
                commands->WriteTimestamp();
                if (!_device.Submit(commands))
                    return false;
                _device.EndFrame();
                uint64_t measured = 0;
                const uint64_t* ticks = nullptr;
                double perMs = 1.0;
                if (_device.ReadTimestamps(measured, ticks, perMs) >= 2 && measured >= first + WarmUp)
                    times.push_back(static_cast<double>(ticks[1] - ticks[0]) / perMs);
            }
            std::printf("Depth pass, %s: %.3f ms for %.2f million triangles\n", name, Median(times), _triangles / 1e6);
            return _device.Flush();
        }

        void Close()
        {
            _device.Flush();
            for (const rhi::BufferHandle buffer : _buffers)
                _device.DestroyBuffer(buffer);
            for (const Texture* texture : { &_depth, &_normal, &_final, &_light[0][0], &_light[0][1], &_light[1][0], &_light[1][1] })
                _device.DestroyTexture(texture->Handle);
            for (const rhi::PipelineHandle pipeline : _ways)
                _device.DestroyPipeline(pipeline);
            for (const rhi::PipelineHandle pipeline : { _depthOnly, _normals, _blur, _grow, _truth })
                _device.DestroyPipeline(pipeline);
            for (uint32_t i = 0; i <= rhi::FramesInFlight; ++i)
                _device.EndFrame();
        }

    private:
        struct Result
        {
            double Error = 0.0;
            double Shift = 0.0;
            double FalseDark = 0.0;
        };

        static double Median(std::vector<double> values)
        {
            if (values.empty())
                return 0.0;
            std::nth_element(values.begin(), values.begin() + values.size() / 2, values.end());
            return values[values.size() / 2];
        }

        // The root of the mean square, how much darker than the truth it is on average, and that where the truth is white.
        static Result Compare(const std::vector<uint8_t>& shown, const std::vector<uint8_t>& right)
        {
            Result result;
            uint32_t open = 0;
            for (size_t i = 0; i < right.size(); ++i)
            {
                const double darker = (static_cast<int>(right[i]) - shown[i]) / 255.0;
                result.Error += darker * darker;
                result.Shift += darker;
                if (right[i] < 253)
                    continue;
                result.FalseDark += (std::max)(darker, 0.0);
                ++open;
            }
            result.Error = std::sqrt(result.Error / right.size());
            result.Shift /= static_cast<double>(right.size());
            result.FalseDark /= (std::max)(open, 1u);
            return result;
        }

        void Aim(const Case& view, const Look& look)
        {
            const float pitch = view.Pitch * 0.01745329252f;
            const Vec3 forward(0.0f, -std::sin(pitch), std::cos(pitch));
            const Vec3 up(0.0f, std::cos(pitch), std::sin(pitch));
            _camera = Mat4x4::LookAtLH(view.Eye, view.Eye + forward, Vec3(0.0f, 1.0f, 0.0f)) * Mat4x4::PerspectiveFovLH(FieldOfView, static_cast<float>(Width) / Height, Near, Far);
            _frame = {};
            _frame.Right[0] = 1.0f;
            for (int k = 0; k < 3; ++k)
            {
                _frame.Eye[k] = (&view.Eye.x)[k];
                _frame.Up[k] = (&up.x)[k];
                _frame.Forward[k] = (&forward.x)[k];
            }
            _frame.Size[0] = Width;
            _frame.Size[1] = Height;
            _frame.Step = 1;
            _frame.Depth = _device.BindlessIndex(_depth.Handle);
            _frame.Normal = _device.BindlessIndex(_normal.Handle);
            _frame.Boxes = static_cast<uint32_t>(_instances.size());
            _frame.Radius = view.Radius;
            _frame.Tangent[1] = std::tan(FieldOfView * 0.5f);
            _frame.Tangent[0] = _frame.Tangent[1] * Width / Height;
            _frame.Near = Near;
            _frame.Far = Far;
            _frame.Bias = look.Bias;
            _frame.FadeStart = look.FadeStart;
            _frame.FadeWidth = look.FadeWidth;
            _frame.Sharpness = look.Sharpness;
            _frame.Power = look.Power;
            _frame.Intensity = 1.0f;
        }

        void DrawScene(rhi::CommandList* commands, bool depthOnly)
        {
            MoveTo(commands, _depth, rhi::TextureState::DepthTarget, true);
            rhi::RenderPassDesc pass;
            if (!depthOnly)
            {
                MoveTo(commands, _normal, rhi::TextureState::ColorTarget, true);
                pass.Color.Texture = _normal.Handle;
            }
            pass.Depth.Texture = _depth.Handle;
            pass.Depth.Store = rhi::StoreOp::Store;
            pass.Width = Width;
            pass.Height = Height;
            commands->BeginRenderPass(pass);
            commands->SetViewport(0.0f, 0.0f, static_cast<float>(Width), static_cast<float>(Height));
            commands->SetScissor(0, 0, Width, Height);
            commands->BindPipeline(depthOnly ? _depthOnly : _normals);
            commands->BindVertexBuffer(_vertexBuffer, 0);
            commands->BindIndexBuffer(_indexBuffer, 0, IndexFormat::UInt32);
            commands->SetPassConstants(&_frame, sizeof(_frame));
            Constants constants = {};
            std::memcpy(constants.ViewProjection, &_camera[0][0], sizeof(constants.ViewProjection));
            constants.Instances = _device.BufferIndex(_instanceBuffer);
            constants.List = _device.BufferIndex(_listBuffer);
            const uint32_t boxes = static_cast<uint32_t>(_instances.size()) - _balls;
            commands->PushConstants(&constants, sizeof(constants));
            commands->DrawIndexed(_ballIndices, 0, 0, boxes);
            if (_balls > 0)
            {
                constants.ListOffset = boxes;
                commands->PushConstants(&constants, sizeof(constants));
                commands->DrawIndexed(static_cast<uint32_t>(_indices.size()) - _ballIndices, _ballIndices, 0, _balls);
            }
            commands->EndRenderPass();
            MoveTo(commands, _depth, rhi::TextureState::ShaderRead, false);
            if (!depthOnly)
                MoveTo(commands, _normal, rhi::TextureState::ShaderRead, false);
        }

        void Screen(rhi::CommandList* commands, rhi::PipelineHandle pipeline, Texture* source, Texture& target, int half, bool shrunk, uint32_t top = 0, uint32_t bottom = Height, float power = 1.0f)
        {
            if (source)
                MoveTo(commands, *source, rhi::TextureState::ShaderRead, false);
            MoveTo(commands, target, rhi::TextureState::ColorTarget, top == 0);
            const uint32_t width = shrunk ? Width >> half : Width;
            const uint32_t height = shrunk ? Height >> half : Height;
            rhi::RenderPassDesc pass;
            pass.Color.Texture = target.Handle;
            pass.Color.Load = top == 0 ? rhi::LoadOp::DontCare : rhi::LoadOp::Load;
            pass.Width = width;
            pass.Height = height;
            commands->BeginRenderPass(pass);
            commands->SetViewport(0.0f, 0.0f, static_cast<float>(width), static_cast<float>(height));
            commands->SetScissor(0, static_cast<int32_t>(top), width, (std::min)(bottom, height) - top);
            commands->BindPipeline(pipeline);
            FrameConstants frame = _frame;
            frame.Step = 1 << half;
            frame.Power = _frame.Power > 0.0f ? _frame.Power : power;
            frame.Source = source ? _device.BindlessIndex(source->Handle) : 0;
            commands->SetPassConstants(&frame, sizeof(frame));
            Constants constants = {};
            constants.Instances = _device.BufferIndex(_instanceBuffer);
            commands->PushConstants(&constants, sizeof(constants));
            commands->Draw(3);
            commands->EndRenderPass();
        }

        // Returns the texture that holds the result.
        Texture& Occlusion(rhi::CommandList* commands, uint32_t way, int half, bool blur)
        {
            Texture* light = _light[half];
            commands->WriteTimestamp();
            Screen(commands, _ways[way], nullptr, light[0], half, true, 0, Height, WayPowers[way]);
            commands->WriteTimestamp();
            if (blur)
            {
                Screen(commands, _blur, &light[0], light[1], half, true);
                Screen(commands, _blur, &light[1], light[0], half, true);
            }
            commands->WriteTimestamp();
            if (half)
                Screen(commands, _grow, &light[0], _final, half, false);
            commands->WriteTimestamp();
            return half ? _final : light[0];
        }

        bool RunScene()
        {
            rhi::CommandList* commands = _device.BeginCommands();
            if (!commands)
                return false;
            DrawScene(commands, false);
            const bool good = _device.Submit(commands) && _device.Flush();
            _device.EndFrame();
            return good;
        }

        bool Picture(uint32_t way, int half, bool blur, std::vector<uint8_t>& light)
        {
            rhi::CommandList* commands = _device.BeginCommands();
            if (!commands)
                return false;
            return Read(commands, Occlusion(commands, way, half, blur), light);
        }

        bool TraceTruth(std::vector<uint8_t>& light)
        {
            for (uint32_t strip = 0; strip < Strips; ++strip)
            {
                rhi::CommandList* commands = _device.BeginCommands();
                if (!commands)
                    return false;
                Screen(commands, _truth, nullptr, _final, 0, false, strip * Height / Strips, (strip + 1) * Height / Strips);
                if (strip + 1 == Strips)
                    return Read(commands, _final, light);
                if (!_device.Submit(commands) || !_device.Flush())
                    return false;
                _device.EndFrame();
            }
            return false;
        }

        bool Read(rhi::CommandList* commands, Texture& texture, std::vector<uint8_t>& light)
        {
            if (_kept)
                commands->BufferBarrier(_pixels, rhi::BufferState::HostRead, rhi::BufferState::CopyDst);
            _kept = true;
            MoveTo(commands, texture, rhi::TextureState::CopySrc, false);
            commands->CopyTextureRegionToBuffer(texture.Handle, 0, 0, Width, Height, _pixels, 0, _pitch);
            commands->BufferBarrier(_pixels, rhi::BufferState::CopyDst, rhi::BufferState::HostRead);
            const bool good = _device.Submit(commands) && _device.Flush();
            _device.EndFrame();
            const auto* mapped = static_cast<const uint8_t*>(_device.MappedPointer(_pixels));
            light.resize(static_cast<size_t>(Width) * Height);
            for (uint32_t y = 0; y < Height; ++y)
                for (uint32_t x = 0; x < Width; ++x)
                    light[static_cast<size_t>(y) * Width + x] = mapped[static_cast<size_t>(y) * _pitch + x * 4ull];
            return good;
        }

        void Box(float x, float y, float z, float halfX, float halfY, float halfZ)
        {
            _instances.push_back({ { x, y, z }, 0.0f, { halfX, halfY, halfZ }, 0.0f });
        }

        // The boxes come before the balls.
        void Ball(float x, float y, float z, float radius)
        {
            _instances.push_back({ { x, y, z }, 1.0f, { radius, radius, radius }, 0.0f });
            ++_balls;
        }

        void BuildScene()
        {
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
            if (_scene == Scene::Room)
                BuildRoom();
            else if (_scene == Scene::Yard)
                BuildYard();
            else
                BuildCrowd();
            _triangles = ((_instances.size() - _balls) * _ballIndices + static_cast<uint64_t>(_balls) * (_indices.size() - _ballIndices)) / 3;
        }

        // A floor and a wall with a box on it, one floating, a step and two balls.
        void BuildRoom()
        {
            Box(0.0f, -0.5f, 4.5f, 9.0f, 0.5f, 4.5f);
            Box(0.0f, 3.0f, 6.5f, 9.0f, 3.0f, 0.5f);
            Box(-1.9f, 0.5f, 5.3f, 0.7f, 0.5f, 0.7f);
            Box(-0.1f, 0.675f, 4.1f, 0.6f, 0.325f, 0.5f);
            Box(-1.85f, 0.125f, 3.45f, 0.55f, 0.125f, 0.45f);
            Ball(1.7f, 0.55f, 4.4f, 0.55f);
            Ball(1.0f, 0.3f, 3.3f, 0.3f);
        }

        // Thin and small things: a fence, a crate, a post, boards and boxes in the distance.
        void BuildYard()
        {
            Box(0.0f, -0.5f, 0.0f, 150.0f, 0.5f, 150.0f);
            for (int i = 0; i < 26; ++i)
                Box(-4.0f + 0.14f * static_cast<float>(i), 0.55f, 0.2f, 0.012f, 0.55f, 0.012f);
            Box(-2.25f, 1.1f, 0.2f, 1.8f, 0.02f, 0.02f);
            Box(-2.25f, 0.15f, 0.2f, 1.8f, 0.015f, 0.015f);
            Box(0.7f, 0.35f, -0.3f, 0.35f, 0.35f, 0.35f);
            Box(2.6f, 1.5f, 0.6f, 0.05f, 1.5f, 0.05f);
            Box(0.4f, 0.6f, 1.6f, 0.4f, 0.02f, 0.4f);
            std::mt19937 random(7);
            std::uniform_real_distribution<float> unit(0.0f, 1.0f);
            for (int i = 0; i < 80; ++i)
            {
                const float x = (unit(random) - 0.5f) * 40.0f;
                const float z = 4.0f + unit(random) * 30.0f;
                const float height = i % 3 == 0 ? 1.5f : 0.2f + 0.8f * unit(random);
                const float width = i % 3 == 0 ? 0.04f : 0.15f + 0.5f * unit(random);
                Box(x, height, z, width, height, width);
            }
        }

        void BuildCrowd()
        {
            Box(0.0f, -0.5f, 20.0f, 40.0f, 0.5f, 40.0f);
            for (int i = 0; i < 200; ++i)
                Ball(static_cast<float>(i % 20) - 9.5f, 0.4f, 2.0f + static_cast<float>(i / 20), 0.4f);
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
            if (texture.State == state)
                return;
            commands->TextureBarrier(texture.Handle, texture.State, state, discard);
            texture.State = state;
        }

        static void Save(const std::string& name, const std::vector<uint8_t>& light)
        {
            FILE* file = nullptr;
            if (fopen_s(&file, name.c_str(), "wb") != 0 || !file)
                return;
            uint8_t header[54] = { 'B', 'M' };
            const uint32_t fields[] = { 54 + Width * Height * 3, 0, 54, 40, Width, static_cast<uint32_t>(-static_cast<int32_t>(Height)), 1 | 24 << 16 };
            std::memcpy(header + 2, fields, sizeof(fields));
            std::fwrite(header, 1, sizeof(header), file);
            std::vector<uint8_t> colors(light.size() * 3);
            for (size_t i = 0; i < colors.size(); ++i)
                colors[i] = light[i / 3];
            std::fwrite(colors.data(), 1, colors.size(), file);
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
        rhi::PipelineHandle _depthOnly;
        rhi::PipelineHandle _normals;
        rhi::PipelineHandle _ways[WayCount];
        rhi::PipelineHandle _blur;
        rhi::PipelineHandle _grow;
        rhi::PipelineHandle _truth;
        Texture _depth;
        Texture _normal;
        Texture _final;
        Texture _light[2][2];
        Mat4x4 _camera;
        FrameConstants _frame = {};
        uint32_t _pitch = 0;
        uint64_t _triangles = 0;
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
        rhi::BufferHandle _pixels;
    };

    const Case RoomCases[] = {
        { "Room", "room", Vec3(-0.2f, 2.3f, -0.6f), 22.0f, 0.6f },
        { "Room, close and low", "low", Vec3(-2.6f, 1.1f, 1.2f), 12.0f, 0.3f },
        { "Room, from above", "above", Vec3(1.6f, 3.6f, 1.0f), 42.0f, 1.0f },
        { "Room, small radius", "small", Vec3(-0.2f, 2.3f, -0.6f), 22.0f, 0.25f },
        { "Room, from the right (new)", "right", Vec3(2.6f, 1.6f, 1.6f), 18.0f, 0.45f, true },
    };
    const Case YardCases[] = {
        { "Yard", "yard", Vec3(-0.6f, 1.75f, -4.6f), 11.0f, 0.6f },
        { "Yard, far boxes (new)", "far", Vec3(3.0f, 2.6f, 3.0f), 14.0f, 1.0f, true },
    };
    constexpr size_t NewCases = 2;

    std::vector<Look> LooksToTry(uint32_t way)
    {
        std::vector<Look> looks;
        looks.push_back({});
        if (way > 2)
        {
            for (const float power : { 0.75f, 1.0f, 1.25f, 1.5f, 1.75f, 2.0f, 2.5f })
                looks.push_back({ 0.01f, 0.4f, 1.0f, 20.0f, power });
            return looks;
        }
        for (const float bias : { 0.01f, 0.02f })
            for (const float start : { 0.2f, 0.4f, 0.6f })
                for (const float width : { 0.667f, 1.0f, 1.5f })
                    for (const float sharpness : { 10.0f, 20.0f, 40.0f })
                        for (const float power : { 1.25f, 1.5f, 2.0f })
                            looks.push_back({ bias, start, width, sharpness, power });
        return looks;
    }

    bool TuneAll(rhi::Device& device)
    {
        bool good = true;
        const double views = static_cast<double>(std::size(RoomCases) + std::size(YardCases) - NewCases);
        for (const uint32_t way : { 1u, 4u })
        {
            const std::vector<Look> looks = LooksToTry(way);
            std::vector<double> totals(looks.size());
            AoBench room(device, Scene::Room);
            good = good && room.Initialize();
            for (const Case& view : RoomCases)
                good = good && (view.New || room.Tune(view, way, looks, totals));
            room.Close();
            AoBench yard(device, Scene::Yard);
            good = good && yard.Initialize();
            for (const Case& view : YardCases)
                good = good && (view.New || yard.Tune(view, way, looks, totals));
            yard.Close();
            std::vector<uint32_t> order(looks.size());
            for (uint32_t i = 0; i < order.size(); ++i)
                order[i] = i;
            std::sort(order.begin(), order.end(), [&totals](uint32_t a, uint32_t b) { return totals[a] < totals[b]; });
            std::printf("%s: %zu looks, error as a share of the occlusion's size (1: no better than none)\n  now %.3f\n", WayNames[way], looks.size(), totals[0] / views);
            for (uint32_t i = 0; i < 6; ++i)
            {
                const Look& look = looks[order[i]];
                std::printf("  %.3f  bias %.2f, fade from %.2f over %.3f, sharpness %.0f, power %.2f\n", totals[order[i]] / views, look.Bias, look.FadeStart, look.FadeWidth, look.Sharpness, look.Power);
            }
        }
        return good;
    }

}

bool RunAoBench(rhi::Device& device, const char* name, bool tune)
{
    std::printf("== %s\n", name);
    if (tune)
        return TuneAll(device);
    bool good = true;
    AoBench room(device, Scene::Room);
    good = room.Initialize();
    for (const Case& view : RoomCases)
        good = good && room.Measure(view, {}, name);
    good = good && room.MeasureDepth(RoomCases[0], "room");
    room.Close();
    AoBench yard(device, Scene::Yard);
    good = good && yard.Initialize();
    for (const Case& view : YardCases)
        good = good && yard.Measure(view, {}, name);
    yard.Close();
    AoBench crowd(device, Scene::Crowd);
    good = good && crowd.Initialize() && crowd.MeasureDepth({ "Crowd", "crowd", Vec3(0.0f, 2.5f, -3.0f), 15.0f, 0.6f }, "200 balls");
    crowd.Close();
    return good;
}
