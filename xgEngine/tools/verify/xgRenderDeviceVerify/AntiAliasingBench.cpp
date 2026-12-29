// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// Measures the engine's FXAA, SMAA and TAA (pass.fxaa.hlsl, pass.smaa.*.hlsl: ultra, pass.velocity.hlsl and pass.temporal.hlsl) and SMAA
// with less searching (high, device.smaa.hlsl) on a scene of thin and
// slanted things, with a still camera and in a slow pan. Every frame is compared with the mean of 64 pictures, each moved by a
// part of a pixel: how far the edges are from it, how far the patterned ground is (blur), and how differently the edges change
// from one frame to the next (flicker). The times are those of the filters alone.
#include "rhi/xgRHI.h"
#include "xgMat4x4.h"
#include <algorithm>
#include <cmath>
#include <cstdio>
#include <cstring>
#include <initializer_list>
#include <random>
#include <string>
#include <vector>

#include "../../../3rdparty/smaa/Textures/AreaTex.h"
#include "../../../3rdparty/smaa/Textures/SearchTex.h"
#include "dxil.pass.fxaa.h"
#include "dxil.pass.smaa.blend.h"
#include "dxil.pass.smaa.edges.h"
#include "dxil.pass.smaa.weights.h"
#include "dxil.pass.temporal.h"
#include "dxil.pass.velocity.h"
#include "spv.pass.fxaa.h"
#include "spv.pass.smaa.blend.h"
#include "spv.pass.smaa.edges.h"
#include "spv.pass.smaa.weights.h"
#include "spv.pass.temporal.h"
#include "spv.pass.velocity.h"
#include "dxil.VSAaScene.h"
#include "dxil.VSAaScreen.h"
#include "dxil.PSAaScene.h"
#include "dxil.PSAaAdd.h"
#include "dxil.PSAaMean.h"
#include "dxil.PSAaShow.h"
#include "dxil.VSSmaaEdgesHigh.h"
#include "dxil.PSSmaaEdgesHigh.h"
#include "dxil.VSSmaaWeightsHigh.h"
#include "dxil.PSSmaaWeightsHigh.h"
#include "spv.VSAaScene.h"
#include "spv.VSAaScreen.h"
#include "spv.PSAaScene.h"
#include "spv.PSAaAdd.h"
#include "spv.PSAaMean.h"
#include "spv.PSAaShow.h"
#include "spv.VSSmaaEdgesHigh.h"
#include "spv.PSSmaaEdgesHigh.h"
#include "spv.VSSmaaWeightsHigh.h"
#include "spv.PSSmaaWeightsHigh.h"
using namespace xg;

namespace {

    constexpr uint32_t Width = 1920;
    constexpr uint32_t Height = 1080;
    constexpr uint32_t Pixels = Width * Height;
    constexpr uint32_t WarmUp = 20;
    constexpr uint32_t TimedFrames = 140;
    constexpr uint32_t SettleFrames = 32;
    constexpr uint32_t ComparedFrames = 12;
    constexpr uint32_t GridSize = 8;
    const char* const WayNames[] = { "off", "FXAA", "SMAA high", "SMAA ultra", "TAA" };
    const char* const FileNames[] = { "off", "fxaa", "smaa", "smaaultra", "taa", "truth" };
    enum Way : uint32_t { Off, Fxaa, SmaaHigh, SmaaUltra, Taa, Truth, PictureCount };

    struct Constants
    {
        float ViewProjection[16];
        uint32_t Instances;
        uint32_t List;
        uint32_t ListOffset;
        uint32_t Opaque;
    };

    struct ScreenConstants
    {
        uint32_t Inputs[4];
        float Metrics[4];
        float Params[4];
    };

    struct Vertex
    {
        float Position[3];
        float Normal[3];
    };

    struct Instance
    {
        float Center[3];
        float Turn;
        float Extent[3];
        float Brightness;
    };

    struct Texture
    {
        rhi::TextureHandle Handle;
        rhi::TextureState State = rhi::TextureState::Undefined;
    };

    struct Camera
    {
        float Matrix[16];
    };

    float Halton(uint32_t index, uint32_t base)
    {
        float result = 0.0f;
        float part = 1.0f;
        for (; index > 0; index /= base)
        {
            part /= static_cast<float>(base);
            result += part * static_cast<float>(index % base);
        }
        return result;
    }

    // Row vectors: clip * inverse(now) * last.
    void ToLastFrame(const Camera& now, const Camera& last, float (&result)[16])
    {
        double rows[4][8] = {};
        for (int r = 0; r < 4; ++r)
            for (int c = 0; c < 4; ++c)
            {
                rows[r][c] = now.Matrix[r * 4 + c];
                rows[r][4 + c] = r == c ? 1.0 : 0.0;
            }
        for (int c = 0; c < 4; ++c)
        {
            int best = c;
            for (int r = c + 1; r < 4; ++r)
                if (std::abs(rows[r][c]) > std::abs(rows[best][c]))
                    best = r;
            std::swap(rows[c], rows[best]);
            const double scale = 1.0 / rows[c][c];
            for (double& value : rows[c])
                value *= scale;
            for (int r = 0; r < 4; ++r)
            {
                if (r == c)
                    continue;
                const double factor = rows[r][c];
                for (int k = 0; k < 8; ++k)
                    rows[r][k] -= factor * rows[c][k];
            }
        }
        for (int r = 0; r < 4; ++r)
            for (int c = 0; c < 4; ++c)
            {
                double sum = 0.0;
                for (int k = 0; k < 4; ++k)
                    sum += rows[r][4 + k] * last.Matrix[k * 4 + c];
                result[r * 4 + c] = static_cast<float>(sum);
            }
    }

    class AntiAliasingBench
    {
    public:
        explicit AntiAliasingBench(rhi::Device& device) : _device(device) {}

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
            desc.VS = code(_dxilVSAaScene, _spvVSAaScene);
            desc.PS = code(_dxilPSAaScene, _spvPSAaScene);
            desc.ColorFormat = rhi::Format::RGBA16Float;
            desc.DebugName = "AA Scene";
            _scene = _device.CreateGraphicsPipeline(desc);

            const rhi::ShaderBytecode screen = code(_dxilVSAaScreen, _spvVSAaScreen);
            auto pass = [&](rhi::ShaderBytecode vertex, rhi::ShaderBytecode pixel, rhi::Format format, const char* name, rhi::BlendMode blend = rhi::BlendMode::Opaque) {
                rhi::GraphicsPipelineDesc full;
                full.VS = vertex;
                full.PS = pixel;
                full.ColorFormat = format;
                full.Blend = blend;
                full.DebugName = name;
                return _device.CreateGraphicsPipeline(full);
            };
            _add = pass(screen, code(_dxilPSAaAdd, _spvPSAaAdd), rhi::Format::R32G32B32A32Float, "AA Add", rhi::BlendMode::Additive);
            _mean = pass(screen, code(_dxilPSAaMean, _spvPSAaMean), rhi::Format::RGBA8Srgb, "AA Mean");
            _show = pass(screen, code(_dxilPSAaShow, _spvPSAaShow), rhi::Format::RGBA8Srgb, "AA Show");
            _fxaa = pass(code(shaders::dxil::_passFxaaVS, shaders::spirv::_passFxaaVS), code(shaders::dxil::_passFxaaPS, shaders::spirv::_passFxaaPS), rhi::Format::RGBA8Srgb, "FXAA");
            _velocity = pass(code(shaders::dxil::_passVelocityVS, shaders::spirv::_passVelocityVS), code(shaders::dxil::_passVelocityPS, shaders::spirv::_passVelocityPS), rhi::Format::RG16Float, "AA Velocity");
            rhi::GraphicsPipelineDesc temporal;
            temporal.VS = code(shaders::dxil::_passTemporalVS, shaders::spirv::_passTemporalVS);
            temporal.PS = code(shaders::dxil::_passTemporalPS, shaders::spirv::_passTemporalPS);
            temporal.ColorFormat = temporal.ExtraColorFormats[0] = rhi::Format::RGBA16Float;
            temporal.DebugName = "TAA";
            _temporal = _device.CreateGraphicsPipeline(temporal);
            _edges[0] = pass(code(_dxilVSSmaaEdgesHigh, _spvVSSmaaEdgesHigh), code(_dxilPSSmaaEdgesHigh, _spvPSSmaaEdgesHigh), rhi::Format::RG8Unorm, "SMAA Edges");
            _edges[1] = pass(code(shaders::dxil::_passSmaaEdgesVS, shaders::spirv::_passSmaaEdgesVS), code(shaders::dxil::_passSmaaEdgesPS, shaders::spirv::_passSmaaEdgesPS), rhi::Format::RG8Unorm, "SMAA Edges Ultra");
            _weights[0] = pass(code(_dxilVSSmaaWeightsHigh, _spvVSSmaaWeightsHigh), code(_dxilPSSmaaWeightsHigh, _spvPSSmaaWeightsHigh), rhi::Format::RGBA8Unorm, "SMAA Weights");
            _weights[1] = pass(code(shaders::dxil::_passSmaaWeightsVS, shaders::spirv::_passSmaaWeightsVS), code(shaders::dxil::_passSmaaWeightsPS, shaders::spirv::_passSmaaWeightsPS), rhi::Format::RGBA8Unorm, "SMAA Weights Ultra");
            _blend = pass(code(shaders::dxil::_passSmaaBlendVS, shaders::spirv::_passSmaaBlendVS), code(shaders::dxil::_passSmaaBlendPS, shaders::spirv::_passSmaaBlendPS), rhi::Format::RGBA8Srgb, "SMAA Blend");
            for (const rhi::PipelineHandle pipeline : Pipelines())
                if (!pipeline)
                    return false;

            const rhi::TextureUsage target = rhi::TextureUsage::ColorTarget | rhi::TextureUsage::Sampled;
            _color = Target(rhi::Format::RGBA16Float, target, "AA Color");
            _depth = Target(rhi::Format::D32Float, rhi::TextureUsage::DepthTarget | rhi::TextureUsage::Sampled, "AA Depth");
            _sum = Target(rhi::Format::R32G32B32A32Float, target, "AA Sum");
            _motion = Target(rhi::Format::RG16Float, target, "AA Motion");
            _history[0] = Target(rhi::Format::RGBA16Float, target, "AA History 0");
            _history[1] = Target(rhi::Format::RGBA16Float, target, "AA History 1");
            _smoothed = Target(rhi::Format::RGBA16Float, target, "AA Smoothed");
            _shown = Target(rhi::Format::RGBA8Unorm, target | rhi::TextureUsage::CopySrc, "AA Shown", rhi::Format::RGBA8Srgb);
            _output = Target(rhi::Format::RGBA8Unorm, target | rhi::TextureUsage::CopySrc, "AA Output", rhi::Format::RGBA8Srgb);
            _edgeMap = Target(rhi::Format::RG8Unorm, target, "SMAA Edge Map");
            _weightMap = Target(rhi::Format::RGBA8Unorm, target, "SMAA Weight Map");
            for (const Texture* texture : Textures())
                if (!texture->Handle)
                    return false;
            std::vector<uint8_t> search(SEARCHTEX_SIZE * 2);
            for (uint32_t i = 0; i < SEARCHTEX_SIZE; ++i)
                search[i * 2] = searchTexBytes[i];
            _area = Table(areaTexBytes, AREATEX_WIDTH, AREATEX_HEIGHT, "SMAA Area");
            _search = Table(search.data(), SEARCHTEX_WIDTH, SEARCHTEX_HEIGHT, "SMAA Search");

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
            _picture = (static_cast<uint64_t>(_pitch) * Height + rhi::ReadbackPlacementAlignment - 1) / rhi::ReadbackPlacementAlignment * rhi::ReadbackPlacementAlignment;
            _pixels = Create({ _picture * PictureCount, rhi::BufferUsage::CopyDst, rhi::MemoryKind::Readback, "Pixels" });
            return _area.Handle && _search.Handle && _vertexBuffer && _indexBuffer && _instanceBuffer && _listBuffer && _pixels && _device.GetCapabilities().Timestamps && _device.Flush();
        }

        bool Time()
        {
            std::vector<double> times[Truth];
            std::vector<double> motionTimes;
            const uint64_t first = _device.FrameIndex();
            _frame = 0;
            for (uint32_t step = 0; step < TimedFrames; ++step)
            {
                rhi::CommandList* commands = _device.BeginCommands();
                if (!commands)
                    return false;
                Draw(commands, true, false);
                if (!_device.Submit(commands))
                    return false;
                _device.EndFrame();
                uint64_t measured = 0;
                const uint64_t* ticks = nullptr;
                double perMs = 1.0;
                if (_device.ReadTimestamps(measured, ticks, perMs) >= 9 && measured >= first + WarmUp)
                {
                    const auto between = [&](int from) { return static_cast<double>(ticks[from + 1] - ticks[from]) / perMs; };
                    times[Fxaa].push_back(between(0));
                    times[SmaaHigh].push_back(between(2));
                    times[SmaaUltra].push_back(between(4));
                    motionTimes.push_back(between(6));
                    times[Taa].push_back(static_cast<double>(ticks[8] - ticks[6]) / perMs);
                }
            }
            std::printf("  GPU time at %ux%u (median, 95%%):\n", Width, Height);
            for (uint32_t way = Fxaa; way < Truth; ++way)
            {
                if (times[way].empty())
                    return false;
                std::sort(times[way].begin(), times[way].end());
                std::printf("    %-12s %7.3f %7.3f ms\n", WayNames[way], times[way][times[way].size() / 2], times[way][times[way].size() * 95 / 100]);
            }
            std::sort(motionTimes.begin(), motionTimes.end());
            std::printf("    %-12s %7.3f ms of TAA is the camera's motion\n", "", motionTimes[motionTimes.size() / 2]);
            return _device.Flush();
        }

        bool Compare(bool moving, const char* name, const char* backend)
        {
            double edgeError[Truth] = {};
            double groundError[Truth] = {};
            double flicker[Truth] = {};
            uint64_t edgePixels = 0;
            uint64_t groundPixels = 0;
            uint64_t flickerPixels = 0;
            std::vector<uint8_t> before(_picture * PictureCount);
            _frame = 0;
            for (uint32_t step = 0; step < SettleFrames + ComparedFrames; ++step)
            {
                const bool compared = step >= SettleFrames;
                rhi::CommandList* commands = _device.BeginCommands();
                if (!commands)
                    return false;
                if (compared && _kept)
                    commands->BufferBarrier(_pixels, rhi::BufferState::HostRead, rhi::BufferState::CopyDst);
                Draw(commands, moving, compared);
                if (compared)
                    commands->BufferBarrier(_pixels, rhi::BufferState::CopyDst, rhi::BufferState::HostRead);
                if (!_device.Submit(commands) || !_device.Flush())
                    return false;
                _device.EndFrame();
                if (!compared)
                    continue;
                _kept = true;
                const auto* mapped = static_cast<const uint8_t*>(_device.MappedPointer(_pixels));
                const std::vector<uint8_t> now(mapped, mapped + _picture * PictureCount);
                for (uint32_t y = 1; y + 1 < Height; ++y)
                    for (uint32_t x = 1; x + 1 < Width; ++x)
                    {
                        const bool ground = Ground(now, x, y);
                        bool edge = false;
                        if (!ground)
                            for (uint32_t way = 0; way < Truth && !edge; ++way)
                                for (int c = 0; c < 3; ++c)
                                    edge = edge || std::abs(At(now, way, x, y, c) - At(now, Truth, x, y, c)) > 5;
                        if (!ground && !edge)
                            continue;
                        (ground ? groundPixels : edgePixels)++;
                        const bool changes = edge && step > SettleFrames;
                        flickerPixels += changes ? 1 : 0;
                        for (uint32_t way = 0; way < Truth; ++way)
                            for (int c = 0; c < 3; ++c)
                            {
                                const double off = At(now, way, x, y, c) - At(now, Truth, x, y, c);
                                (ground ? groundError : edgeError)[way] += off * off;
                                if (changes)
                                {
                                    const double change = off - (At(before, way, x, y, c) - At(before, Truth, x, y, c));
                                    flicker[way] += change * change;
                                }
                            }
                    }
                before = now;
            }
            std::printf("  %s: %.1f%% of the pixels are edges, %.1f%% patterned ground (0 is the reference, in 255ths)\n", name,
                100.0 * edgePixels / (static_cast<double>(Pixels) * ComparedFrames), 100.0 * groundPixels / (static_cast<double>(Pixels) * ComparedFrames));
            std::printf("    %-12s %8s %8s %8s\n", "", "edges", "ground", "flicker");
            for (uint32_t way = 0; way < Truth; ++way)
                std::printf("    %-12s %8.2f %8.2f %8.2f\n", WayNames[way], std::sqrt(edgeError[way] / (3.0 * (std::max)(edgePixels, uint64_t{ 1 }))),
                    std::sqrt(groundError[way] / (3.0 * (std::max)(groundPixels, uint64_t{ 1 }))), std::sqrt(flicker[way] / (3.0 * (std::max)(flickerPixels, uint64_t{ 1 }))));
            for (uint32_t way = 0; way < PictureCount; ++way)
                Save("aa." + std::string(backend) + (moving ? ".pan." : ".still.") + FileNames[way] + ".bmp", before.data() + _picture * way);
            return true;
        }

        void Close()
        {
            _device.Flush();
            for (const rhi::BufferHandle buffer : _buffers)
                _device.DestroyBuffer(buffer);
            for (const Texture* texture : Textures())
                _device.DestroyTexture(texture->Handle);
            _device.DestroyTexture(_area.Handle);
            _device.DestroyTexture(_search.Handle);
            for (const rhi::PipelineHandle pipeline : Pipelines())
                _device.DestroyPipeline(pipeline);
            for (uint32_t i = 0; i <= rhi::FramesInFlight; ++i)
                _device.EndFrame();
        }

    private:
        std::vector<rhi::PipelineHandle> Pipelines() const
        {
            return { _scene, _add, _mean, _show, _fxaa, _velocity, _temporal, _edges[0], _edges[1], _weights[0], _weights[1], _blend };
        }

        std::vector<const Texture*> Textures() const
        {
            return { &_color, &_depth, &_sum, &_motion, &_history[0], &_history[1], &_smoothed, &_shown, &_output, &_edgeMap, &_weightMap };
        }

        int At(const std::vector<uint8_t>& pixels, uint32_t picture, uint32_t x, uint32_t y, int channel) const
        {
            return pixels[_picture * picture + static_cast<uint64_t>(y) * _pitch + x * 4ull + channel];
        }

        bool Ground(const std::vector<uint8_t>& pixels, uint32_t x, uint32_t y) const
        {
            for (uint32_t v = y - 1; v <= y + 1; ++v)
                for (uint32_t u = x - 1; u <= x + 1; ++u)
                    if (At(pixels, Truth, u, v, 3) != 255)
                        return false;
            return true;
        }

        // The pan turns by about a third of a pixel per frame and walks sideways.
        static Camera CameraAt(uint32_t frame, bool moving)
        {
            const float t = moving ? static_cast<float>(frame) : 0.0f;
            const float yaw = 0.05f + 0.0002f * t;
            const Vec3 eye(-0.6f + 0.002f * t, 1.75f, -4.6f);
            const Vec3 forward = Normalize(Vec3(std::sin(yaw), -0.2f, std::cos(yaw)));
            const Mat4x4 matrix = Mat4x4::LookAtLH(eye, eye + forward, Vec3(0.0f, 1.0f, 0.0f)) * Mat4x4::PerspectiveFovLH(1.0471976f, static_cast<float>(Width) / Height, 0.1f, 200.0f);
            Camera camera;
            std::memcpy(camera.Matrix, &matrix[0][0], sizeof(camera.Matrix));
            return camera;
        }

        // Every way of one frame. compared: the reference too, and all of them copied out.
        void Draw(rhi::CommandList* commands, bool moving, bool compared)
        {
            const Camera now = CameraAt(_frame, moving);
            const Camera last = CameraAt(_frame > 0 ? _frame - 1 : 0, moving);
            const auto stamp = [&] {
                if (!compared)
                    commands->WriteTimestamp();
            };

            DrawScene(commands, now, 0.0f, 0.0f);
            ScreenConstants values = {};
            Screen(commands, _show, _shown, { &_color }, values);
            if (compared)
                Keep(commands, _shown, Off);
            Prepare(commands, _shown);
            stamp();
            Filter(commands, _fxaa, _output, { _device.BindlessIndex(_shown.Handle) }, rhi::LoadOp::DontCare);
            stamp();
            if (compared)
                Keep(commands, _output, Fxaa);
            for (uint32_t preset = 0; preset < 2; ++preset)
            {
                stamp();
                Smaa(commands, preset);
                stamp();
                if (compared)
                    Keep(commands, _output, SmaaHigh + preset);
            }

            constexpr uint32_t Places = 16;
            constexpr uint32_t Settling = 8;
            const bool holds = !moving && _frame >= Settling * 2;
            const bool keeps = !moving && _frame >= Settling;
            float jitter[2] = {};
            for (int axis = 0; axis < 2 && !holds; ++axis)
            {
                float mean = 0.0f;
                for (uint32_t i = 1; i <= Places; ++i)
                    mean += Halton(i, axis + 2) / Places;
                jitter[axis] = (Halton(_frame % Places + 1, axis + 2) - mean) * 2.0f / static_cast<float>(axis == 0 ? Width : Height);
            }
            DrawScene(commands, now, jitter[0], jitter[1], true);
            Prepare(commands, _color);
            Prepare(commands, _depth);
            Texture& result = _history[_frame % 2];
            Texture& previous = _history[(_frame + 1) % 2];
            stamp();
            struct
            {
                uint32_t Inputs[4];
                float ToLast[16];
                float Metrics[4];
            } motion = { { _device.BindlessIndex(_depth.Handle) }, {}, { 1.0f / Width, 1.0f / Height, jitter[0] * 0.5f, jitter[1] * -0.5f } };
            Camera shifted = now;
            for (int row = 0; row < 4; ++row)
                for (int axis = 0; axis < 2; ++axis)
                    shifted.Matrix[row * 4 + axis] += jitter[axis] * now.Matrix[row * 4 + 3];
            ToLastFrame(shifted, last, motion.ToLast);
            Begin(commands, _motion, rhi::LoadOp::DontCare);
            commands->BindPipeline(_velocity);
            commands->PushConstants(&motion, sizeof(motion));
            commands->Draw(3);
            commands->EndRenderPass();
            stamp();
            if (previous.State != rhi::TextureState::Undefined)
                Prepare(commands, previous);
            Prepare(commands, _motion);
            struct
            {
                uint32_t Inputs[4];
                float Metrics[4];
                float Values[4];
            } resolve = { { _device.BindlessIndex(_color.Handle), _device.BindlessIndex(previous.Handle), _device.BindlessIndex(_motion.Handle), _device.BindlessIndex(_depth.Handle) },
                { 1.0f / Width, 1.0f / Height, static_cast<float>(Width), static_cast<float>(Height) },
                { holds ? 0.0f : keeps ? 1.0f / static_cast<float>(_frame + 1) : (std::max)(0.1f, 1.0f / static_cast<float>(_frame + 1)), 1.0f, keeps ? 1.0f : 0.0f, _frame == 0 ? 0.0f : 1.0f } };
            Begin(commands, result, rhi::LoadOp::DontCare, &_smoothed);
            commands->BindPipeline(_temporal);
            commands->PushConstants(&resolve, sizeof(resolve));
            commands->Draw(3);
            commands->EndRenderPass();
            stamp();
            if (compared)
            {
                Screen(commands, _show, _output, { &_smoothed }, values);
                Keep(commands, _output, Taa);
                for (uint32_t i = 0; i < GridSize * GridSize; ++i)
                {
                    const float x = (static_cast<float>(i % GridSize) + 0.5f) / GridSize - 0.5f;
                    const float y = (static_cast<float>(i / GridSize) + 0.5f) / GridSize - 0.5f;
                    DrawScene(commands, now, x * 2.0f / Width, y * 2.0f / Height);
                    Screen(commands, _add, _sum, { &_color }, values, i == 0 ? rhi::LoadOp::Clear : rhi::LoadOp::Load);
                }
                values.Params[0] = 1.0f / (GridSize * GridSize);
                Screen(commands, _mean, _output, { &_sum }, values);
                Keep(commands, _output, Truth);
            }
            ++_frame;
        }

        // A pass with the constants of antialiasing.common.hlsli.
        void Filter(rhi::CommandList* commands, rhi::PipelineHandle pipeline, Texture& target, std::initializer_list<uint32_t> inputs, rhi::LoadOp load)
        {
            struct
            {
                uint32_t Inputs[4];
                float Metrics[4];
            } constants = { {}, { 1.0f / Width, 1.0f / Height, static_cast<float>(Width), static_cast<float>(Height) } };
            std::copy(inputs.begin(), inputs.end(), constants.Inputs);
            Begin(commands, target, load);
            commands->BindPipeline(pipeline);
            commands->PushConstants(&constants, sizeof(constants));
            commands->Draw(3);
            commands->EndRenderPass();
        }

        void Smaa(rhi::CommandList* commands, uint32_t preset)
        {
            Filter(commands, _edges[preset], _edgeMap, { _device.BindlessIndex(_shown.Handle) }, rhi::LoadOp::Clear);
            Prepare(commands, _edgeMap);
            Filter(commands, _weights[preset], _weightMap,
                { _device.BindlessIndex(_edgeMap.Handle), _device.BindlessIndex(_area.Handle), _device.BindlessIndex(_search.Handle) }, rhi::LoadOp::DontCare);
            Prepare(commands, _weightMap);
            Filter(commands, _blend, _output, { _device.BindlessIndex(_shown.Handle), _device.BindlessIndex(_weightMap.Handle) }, rhi::LoadOp::DontCare);
        }

        void Begin(rhi::CommandList* commands, Texture& target, rhi::LoadOp load, Texture* extra = nullptr)
        {
            MoveTo(commands, target, rhi::TextureState::ColorTarget, load != rhi::LoadOp::Load);
            rhi::RenderPassDesc pass;
            pass.Color.Texture = target.Handle;
            pass.Color.Load = load;
            if (extra)
            {
                MoveTo(commands, *extra, rhi::TextureState::ColorTarget, true);
                pass.Extra[0].Texture = extra->Handle;
                pass.Extra[0].Load = load;
                pass.ExtraCount = 1;
            }
            pass.Width = Width;
            pass.Height = Height;
            commands->BeginRenderPass(pass);
            commands->SetViewport(0.0f, 0.0f, static_cast<float>(Width), static_cast<float>(Height));
            commands->SetScissor(0, 0, Width, Height);
        }

        void Prepare(rhi::CommandList* commands, Texture& texture)
        {
            if (texture.State != rhi::TextureState::ShaderRead)
                MoveTo(commands, texture, rhi::TextureState::ShaderRead, false);
        }

        void Screen(rhi::CommandList* commands, rhi::PipelineHandle pipeline, Texture& target, std::initializer_list<Texture*> inputs, ScreenConstants values,
            rhi::LoadOp load = rhi::LoadOp::DontCare)
        {
            uint32_t count = 0;
            for (Texture* input : inputs)
            {
                Prepare(commands, *input);
                values.Inputs[count++] = _device.BindlessIndex(input->Handle);
            }
            values.Metrics[0] = 1.0f / Width;
            values.Metrics[1] = 1.0f / Height;
            values.Metrics[2] = static_cast<float>(Width);
            values.Metrics[3] = static_cast<float>(Height);
            Begin(commands, target, load);
            commands->BindPipeline(pipeline);
            commands->SetPassConstants(&values, sizeof(values));
            commands->Draw(3);
            commands->EndRenderPass();
        }

        void DrawScene(rhi::CommandList* commands, const Camera& camera, float jitterX, float jitterY, bool opaque = false)
        {
            MoveTo(commands, _color, rhi::TextureState::ColorTarget, true);
            MoveTo(commands, _depth, rhi::TextureState::DepthTarget, true);
            rhi::RenderPassDesc pass;
            pass.Color.Texture = _color.Handle;
            const float sky[4] = { 0.5f, 0.66f, 0.9f, opaque ? 1.0f : 0.0f };
            std::memcpy(pass.Color.Clear, sky, sizeof(sky));
            pass.Depth.Texture = _depth.Handle;
            pass.Depth.Store = rhi::StoreOp::Store;
            pass.Width = Width;
            pass.Height = Height;
            commands->BeginRenderPass(pass);
            commands->SetViewport(0.0f, 0.0f, static_cast<float>(Width), static_cast<float>(Height));
            commands->SetScissor(0, 0, Width, Height);
            commands->BindPipeline(_scene);
            commands->BindVertexBuffer(_vertexBuffer, 0);
            commands->BindIndexBuffer(_indexBuffer, 0, IndexFormat::UInt32);
            Constants constants = {};
            constants.Opaque = opaque ? 1 : 0;
            for (int row = 0; row < 4; ++row)
            {
                const float* from = camera.Matrix + row * 4;
                float* to = constants.ViewProjection + row * 4;
                to[0] = from[0] + jitterX * from[3];
                to[1] = from[1] + jitterY * from[3];
                to[2] = from[2];
                to[3] = from[3];
            }
            constants.Instances = _device.BufferIndex(_instanceBuffer);
            constants.List = _device.BufferIndex(_listBuffer);
            commands->PushConstants(&constants, sizeof(constants));
            commands->DrawIndexed(36, 0, 0, _boxes);
            constants.ListOffset = _boxes;
            commands->PushConstants(&constants, sizeof(constants));
            commands->DrawIndexed(static_cast<uint32_t>(_indices.size()) - 36, 36, 0, static_cast<uint32_t>(_instances.size()) - _boxes);
            commands->EndRenderPass();
        }

        void Keep(rhi::CommandList* commands, Texture& texture, uint32_t place)
        {
            MoveTo(commands, texture, rhi::TextureState::CopySrc, false);
            commands->CopyTextureRegionToBuffer(texture.Handle, 0, 0, Width, Height, _pixels, _picture * place, _pitch);
        }

        void Box(float x, float y, float z, float halfX, float halfY, float halfZ, float turn, float brightness)
        {
            _instances.push_back({ { x, y, z }, turn, { halfX, halfY, halfZ }, brightness });
        }

        // The ground first, a fence, posts, boards, wires and a tower, boxes and posts in the distance; then the balls.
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
            Box(0.0f, -1.0f, 0.0f, 150.0f, 1.0f, 150.0f, 0.0f, -0.8f);
            for (int i = 0; i < 26; ++i)
                Box(-4.0f + 0.14f * static_cast<float>(i), 0.55f, 0.2f, 0.012f, 0.55f, 0.012f, 0.0f, 0.95f);
            Box(-2.25f, 1.1f, 0.2f, 1.8f, 0.02f, 0.02f, 0.0f, 0.95f);
            Box(-2.25f, 0.15f, 0.2f, 1.8f, 0.015f, 0.015f, 0.0f, 0.95f);
            Box(0.7f, 0.35f, -0.3f, 0.35f, 0.35f, 0.35f, 0.4f, 0.8f);
            Box(2.6f, 1.5f, 0.6f, 0.05f, 1.5f, 0.05f, 0.2f, 0.2f);
            Box(0.4f, 1.2f, 1.6f, 0.4f, 0.02f, 0.4f, 0.7f, 0.9f);
            Box(1.4f, 2.4f, 1.2f, 0.5f, 0.02f, 0.4f, 0.3f, 0.3f);
            Box(0.0f, 2.9f, 2.0f, 12.0f, 0.006f, 0.006f, 0.06f, 0.05f);
            Box(0.0f, 3.1f, 2.5f, 12.0f, 0.004f, 0.004f, 0.02f, 0.05f);
            Box(-9.0f, 5.0f, 22.0f, 1.5f, 5.0f, 1.5f, 0.35f, 0.6f);
            std::mt19937 random(7);
            std::uniform_real_distribution<float> unit(0.0f, 1.0f);
            for (int i = 0; i < 240; ++i)
            {
                const float x = (unit(random) - 0.5f) * 70.0f;
                const float z = 7.0f + unit(random) * 50.0f;
                const bool post = i % 3 == 0;
                const float height = post ? 1.5f : 0.2f + 0.8f * unit(random);
                const float width = post ? 0.02f : 0.15f + 0.5f * unit(random);
                Box(x, height, z, width, height, width, unit(random) * 1.5f, 0.1f + 0.9f * unit(random));
            }
            _boxes = static_cast<uint32_t>(_instances.size());
            Box(-0.9f, 0.4f, 1.2f, 0.4f, 0.4f, 0.4f, 0.0f, 0.9f);
            Box(3.0f, 1.0f, 5.0f, 1.0f, 1.0f, 1.0f, 0.0f, 0.4f);
        }

        void AddBallMesh()
        {
            constexpr uint32_t Rings = 48;
            constexpr uint32_t Sides = 96;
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

        Texture Target(rhi::Format format, rhi::TextureUsage usage, const char* name, rhi::Format view = rhi::Format::Unknown)
        {
            rhi::TextureDesc desc;
            desc.Width = Width;
            desc.Height = Height;
            desc.Format = format;
            desc.TargetFormat = view;
            desc.Usage = usage;
            desc.DebugName = name;
            return { _device.CreateTexture(desc) };
        }

        // A lookup table of two channels.
        Texture Table(const uint8_t* bytes, uint32_t width, uint32_t height, const char* name)
        {
            rhi::TextureDesc desc;
            desc.Width = width;
            desc.Height = height;
            desc.Format = rhi::Format::RG8Unorm;
            desc.Usage = rhi::TextureUsage::Sampled | rhi::TextureUsage::CopyDst;
            desc.DebugName = name;
            Texture texture = { _device.CreateTexture(desc) };
            const uint64_t size = static_cast<uint64_t>(width) * height * 2;
            const rhi::BufferHandle staging = Create({ size, rhi::BufferUsage::CopySrc, rhi::MemoryKind::Upload, "Staging" });
            rhi::CommandList* commands = texture.Handle && staging ? _device.UploadCommands() : nullptr;
            if (!commands)
                return {};
            std::memcpy(_device.MappedPointer(staging), bytes, static_cast<size_t>(size));
            MoveTo(commands, texture, rhi::TextureState::CopyDst, true);
            commands->CopyBufferToTexture(staging, 0, texture.Handle, 0, 0, 0, width, height);
            MoveTo(commands, texture, rhi::TextureState::ShaderRead, false);
            return texture;
        }

        static void MoveTo(rhi::CommandList* commands, Texture& texture, rhi::TextureState state, bool discard)
        {
            if (texture.State != state)
                commands->TextureBarrier(texture.Handle, texture.State, state, discard);
            texture.State = state;
        }

        void Save(const std::string& name, const uint8_t* pixels) const
        {
            FILE* file = nullptr;
            if (fopen_s(&file, name.c_str(), "wb") != 0 || !file)
                return;
            uint8_t header[54] = { 'B', 'M' };
            const uint32_t fields[] = { 54 + Pixels * 4, 0, 54, 40, Width, static_cast<uint32_t>(-static_cast<int32_t>(Height)), 1 | 32 << 16 };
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
        rhi::PipelineHandle _scene;
        rhi::PipelineHandle _add;
        rhi::PipelineHandle _mean;
        rhi::PipelineHandle _show;
        rhi::PipelineHandle _fxaa;
        rhi::PipelineHandle _velocity;
        rhi::PipelineHandle _temporal;
        rhi::PipelineHandle _edges[2];
        rhi::PipelineHandle _weights[2];
        rhi::PipelineHandle _blend;
        Texture _color;
        Texture _depth;
        Texture _sum;
        Texture _motion;
        Texture _history[2];
        Texture _smoothed;
        // The frame as it would be shown without a filter, and the filtered one.
        Texture _shown;
        Texture _output;
        Texture _edgeMap;
        Texture _weightMap;
        Texture _area;
        Texture _search;
        uint32_t _frame = 0;
        uint32_t _pitch = 0;
        uint64_t _picture = 0;
        bool _kept = false;
        std::vector<Vertex> _vertices;
        std::vector<uint32_t> _indices;
        std::vector<Instance> _instances;
        uint32_t _boxes = 0;
        std::vector<rhi::BufferHandle> _buffers;
        rhi::BufferHandle _vertexBuffer;
        rhi::BufferHandle _indexBuffer;
        rhi::BufferHandle _instanceBuffer;
        rhi::BufferHandle _listBuffer;
        rhi::BufferHandle _pixels;
    };

}

bool RunAntiAliasingBench(rhi::Device& device, const char* name)
{
    std::printf("== %s\n", name);
    AntiAliasingBench bench(device);
    const bool good = bench.Initialize() && bench.Time() && bench.Compare(false, "Still", name) && bench.Compare(true, "Slow pan", name);
    bench.Close();
    return good;
}
