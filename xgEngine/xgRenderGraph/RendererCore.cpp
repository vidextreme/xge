// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "RendererCore.h"
#include "xgWindow.h"
#include "xgLog.h"
#include "xgEnv.h"
#include "xgMat4x4.h"
#include "xgShaderTypes.h"
#include "dxil.scene.lit.h"
#include "dxil.scene.textured.h"
#include "dxil.scene.unlit.h"
#include "dxil.ui.textured.h"
#include "spv.scene.lit.h"
#include "spv.scene.textured.h"
#include "spv.scene.unlit.h"
#include "spv.ui.textured.h"
#include <chrono>
#include <cmath>
#include <cstdarg>
#include <cstdio>
#include <cstdlib>
#include <cstring>

namespace xg {

    namespace
    {
        using shaders::SceneLitConstants;
        using shaders::SceneLitVertex;
        using shaders::SceneTexturedConstants;
        using shaders::SceneTexturedVertex;
        using shaders::SceneVertex;

        // The per-draw constants of a surface shader (XGMaterial): params, then the bindless indices of t0..t3.
        struct MaterialConstants
        {
            float Params[MaterialParamFloats];
            uint32_t Textures[MaterialTextureSlots];
        };
        static_assert(sizeof(MaterialConstants) == 80, "MaterialConstants must match XGMaterial in surface.common.hlsli");

        // ui.textured.hlsl UIConstants: the projection, then the bindless texture index.
        struct UIConstants
        {
            float Projection[16];
            uint32_t Texture;
            uint32_t Padding[3];
        };

        class Event
        {
        public:
            Event(rhi::CommandList& commands, const char* format, ...) : _commands(commands)
            {
                char text[128];
                va_list args;
                va_start(args, format);
                std::vsnprintf(text, sizeof(text), format, args);
                va_end(args);
                _commands.BeginEvent(text);
            }
            ~Event() { _commands.EndEvent(); }
            Event(const Event&) = delete;
            Event& operator=(const Event&) = delete;

        private:
            rhi::CommandList& _commands;
        };

        constexpr Color32 Rgba(uint8_t r, uint8_t g, uint8_t b, uint8_t a = 255)
        {
            return Color32(r, g, b, a);
        }

        bool EnvironmentFlag(const char* name)
        {
            char value[16];
            return xg::GetEnv(name, value, sizeof(value)) && value[0] && value[0] != '0';
        }

        double MillisecondsSince(std::chrono::steady_clock::time_point start)
        {
            return std::chrono::duration<double, std::milli>(std::chrono::steady_clock::now() - start).count();
        }

        void ViewProjectionLH(const RenderViewCamera& camera, float aspect, float orthographicSize, float out[16])
        {
            const float nearZ = camera.NearZ > 0.0f ? camera.NearZ : 0.1f;
            const float farZ = camera.FarZ > nearZ ? camera.FarZ : 100.0f;
            const float fovY = camera.FovY > 0.0f ? camera.FovY : 1.0471976f;
            const float ratio = aspect > 0.0f ? aspect : 1.0f;
            const Mat4x4 projection = orthographicSize > 0.0f
                ? Mat4x4::OrthographicLH(orthographicSize * 2.0f * ratio, orthographicSize * 2.0f, nearZ, farZ)
                : Mat4x4::PerspectiveFovLH(fovY, ratio, nearZ, farZ);
            const Mat4x4 viewProjection = Mat4x4::LookAtLH(camera.Eye, camera.Target, camera.Up) * projection;
            std::memcpy(out, &viewProjection, sizeof(float) * 16);
        }

        // The cube's faces: corners in order bottom-left, top-left, top-right, bottom-right as seen from outside, so every
        // face shows the texture upright. Each face keeps its own gray shade (multiplied with the texture).
        void BuildTestCube(std::vector<SceneTexturedVertex>& vertices)
        {
            static const float corners[8][3] =
            {
                { -0.5f, 0.0f, -0.5f }, { 0.5f, 0.0f, -0.5f }, { 0.5f, 1.0f, -0.5f }, { -0.5f, 1.0f, -0.5f },
                { -0.5f, 0.0f,  0.5f }, { 0.5f, 0.0f,  0.5f }, { 0.5f, 1.0f,  0.5f }, { -0.5f, 1.0f,  0.5f },
            };
            static const int faces[6][4] = { { 0, 3, 2, 1 }, { 5, 6, 7, 4 }, { 4, 7, 3, 0 }, { 1, 2, 6, 5 }, { 3, 7, 6, 2 }, { 4, 0, 1, 5 } };
            static const float uvs[4][2] = { { 0.0f, 1.0f }, { 0.0f, 0.0f }, { 1.0f, 0.0f }, { 1.0f, 1.0f } };
            static const Color32 shades[6] =
            {
                Rgba(150, 150, 156), Rgba(120, 120, 126), Rgba(135, 135, 141), Rgba(165, 165, 171), Rgba(200, 200, 206), Rgba(90, 90, 96),
            };

            vertices.clear();
            for (int f = 0; f < 6; ++f)
            {
                const int order[6] = { 0, 1, 2, 0, 2, 3 };
                for (int i : order)
                {
                    const float* c = corners[faces[f][i]];
                    vertices.push_back({ c[0], c[1], c[2], uvs[i][0], uvs[i][1], shades[f] });
                }
            }
        }

        void BuildTestLines(std::vector<SceneVertex>& vertices)
        {
            vertices.clear();
            const float extent = 10.0f;
            for (int i = -10; i <= 10; ++i)
            {
                const float t = static_cast<float>(i);
                const Color32 lineX = i == 0 ? Rgba(208, 72, 72) : Rgba(110, 110, 110, 160);
                const Color32 lineZ = i == 0 ? Rgba(79, 135, 214) : Rgba(110, 110, 110, 160);
                vertices.push_back({ -extent, 0.0f, t, lineX });
                vertices.push_back({ extent, 0.0f, t, lineX });
                vertices.push_back({ t, 0.0f, -extent, lineZ });
                vertices.push_back({ t, 0.0f, extent, lineZ });
            }
            vertices.push_back({ 0.0f, 0.0f, 0.0f, Rgba(111, 160, 74) });
            vertices.push_back({ 0.0f, 2.0f, 0.0f, Rgba(111, 160, 74) });
        }

        void Multiply4x4(const float* a, const float* b, float* out)
        {
            for (int row = 0; row < 4; ++row)
                for (int column = 0; column < 4; ++column)
                {
                    float sum = 0.0f;
                    for (int k = 0; k < 4; ++k)
                        sum += a[row * 4 + k] * b[k * 4 + column];
                    out[row * 4 + column] = sum;
                }
        }

        float ToLinear(float c)
        {
            return c <= 0.04045f ? c / 12.92f : std::pow((c + 0.055f) / 1.055f, 2.4f);
        }

        RenderViewCamera DefaultCamera()
        {
            RenderViewCamera camera = {};
            camera.Eye = Vec3(3.0f, 2.5f, -4.0f);
            camera.Target = Vec3(0.0f, 0.5f, 0.0f);
            camera.Up = Vec3(0.0f, 1.0f, 0.0f);
            camera.FovY = 1.0471976f;
            camera.NearZ = 0.1f;
            camera.FarZ = 100.0f;
            camera.ClearColor = Color(0.19f, 0.19f, 0.19f, 1.0f);
            return camera;
        }

        rhi::Format TextureFormatOf(TextureFormat format, bool srgb)
        {
            switch (format)
            {
            case TextureFormat::BC1: return srgb ? rhi::Format::BC1Srgb : rhi::Format::BC1Unorm;
            case TextureFormat::BC3: return srgb ? rhi::Format::BC3Srgb : rhi::Format::BC3Unorm;
            case TextureFormat::BC4: return rhi::Format::BC4Unorm;
            case TextureFormat::BC5: return rhi::Format::BC5Unorm;
            default: return srgb ? rhi::Format::RGBA8Srgb : rhi::Format::RGBA8Unorm;
            }
        }

        constexpr rhi::VertexAttribute LitAttributes[5] = {
            { 0, rhi::Format::R32G32B32Float,    static_cast<uint32_t>(offsetof(SceneLitVertex, X)) },
            { 1, rhi::Format::R32G32B32Float,    static_cast<uint32_t>(offsetof(SceneLitVertex, NX)) },
            { 2, rhi::Format::R32G32B32A32Float, static_cast<uint32_t>(offsetof(SceneLitVertex, TX)) },
            { 3, rhi::Format::R32G32Float,       static_cast<uint32_t>(offsetof(SceneLitVertex, U)) },
            { 4, rhi::Format::RGBA8Unorm,        static_cast<uint32_t>(offsetof(SceneLitVertex, Color)) },
        };
    }

    RendererCore::RendererCore(std::unique_ptr<rhi::Device> device, const char* name)
        : _device(std::move(device)), _name(name)
    {
    }

    RendererCore::~RendererCore()
    {
        if (!_device)
            return;
        _device->Flush();
        for (auto& surface : _surfaces)
            _device->DestroySurface(surface->Surface);
        _surfaces.clear();
        if (_main.Surface)
            _device->DestroySurface(_main.Surface);
        _device.reset();
    }

    bool RendererCore::Initialize(Window& window)
    {
        _statsEnabled = EnvironmentFlag("XG_RENDER_STATS");
        if (!_device || !_device->Initialize())
            return false;
        const rhi::Capabilities& caps = _device->GetCapabilities();
        if (!caps.Bindless)
        {
            xg::Log(xg::MessageType::Error, "%s: the device has no bindless textures", _name);
            return false;
        }

        _textures.resize(MaxTextures);
        _freeTextureSlots.reserve(MaxTextures);
        for (uint32_t i = MaxTextures; i > 0; --i)
            _freeTextureSlots.push_back(i - 1);

        _main.Surface = _device->CreateSurface(window.GetNativeHandle(), false);
        if (!_main.Surface)
            return false;
        if (!CreateBuiltinPipelines())
            xg::Log(xg::MessageType::Warning, "%s: scene pipelines unavailable, render views disabled", _name);

        xg::Log(xg::MessageType::Success, "%s: initialized (%s, bindless, %u frames in flight)", _name, caps.AdapterName, rhi::FramesInFlight);
        return true;
    }

    rhi::ShaderBytecode RendererCore::Bytecode(const void* dxil, uint64_t dxilSize, const uint32_t* spirv, uint64_t spirvSize) const
    {
        if (_device->GetCapabilities().Shaders == ShaderFormat::DXIL)
            return { dxil, dxilSize };
        return { spirv, spirvSize };
    }

    bool RendererCore::CreateStaticBuffer(const void* data, uint64_t size, rhi::BufferUsage usage, rhi::BufferState state, const char* name,
        rhi::BufferHandle& buffer)
    {
        buffer = _device->CreateBuffer({ size, usage | rhi::BufferUsage::CopyDst, rhi::MemoryKind::Device, name });
        rhi::TransientSlice staging;
        rhi::CommandList* commands = buffer ? _device->UploadCommands() : nullptr;
        if (!commands || !_device->AllocateTransient(size, 16, staging))
        {
            _device->DestroyBuffer(buffer);
            buffer = {};
            return false;
        }
        std::memcpy(staging.Cpu, data, static_cast<size_t>(size));
        commands->CopyBuffer(staging.Buffer, staging.Offset, buffer, 0, size);
        commands->BufferBarrier(buffer, rhi::BufferState::CopyDst, state);
        return true;
    }

    bool RendererCore::CreateBuiltinPipelines()
    {
        const rhi::VertexAttribute lineAttributes[2] = {
            { 0, rhi::Format::R32G32B32Float, static_cast<uint32_t>(offsetof(SceneVertex, X)) },
            { 1, rhi::Format::RGBA8Unorm,     static_cast<uint32_t>(offsetof(SceneVertex, Color)) },
        };
        rhi::GraphicsPipelineDesc lines;
        lines.VS = Bytecode(shaders::dxil::_sceneUnlitVS, sizeof(shaders::dxil::_sceneUnlitVS), shaders::spirv::_sceneUnlitVS, sizeof(shaders::spirv::_sceneUnlitVS));
        lines.PS = Bytecode(shaders::dxil::_sceneUnlitPS, sizeof(shaders::dxil::_sceneUnlitPS), shaders::spirv::_sceneUnlitPS, sizeof(shaders::spirv::_sceneUnlitPS));
        lines.VertexStride = sizeof(SceneVertex);
        lines.Attributes = lineAttributes;
        lines.AttributeCount = 2;
        lines.Topology = rhi::Topology::LineList;
        lines.ColorFormat = ViewTargetFormat;
        lines.DepthFormat = DepthFormat;
        lines.DepthTest = true;
        lines.DepthWrite = true;
        lines.Blend = rhi::BlendMode::AlphaReplaceAlpha;
        lines.DebugName = "Scene Lines";
        _linePipeline = _device->CreateGraphicsPipeline(lines);

        const rhi::VertexAttribute texturedAttributes[3] = {
            { 0, rhi::Format::R32G32B32Float, static_cast<uint32_t>(offsetof(SceneTexturedVertex, X)) },
            { 1, rhi::Format::R32G32Float,    static_cast<uint32_t>(offsetof(SceneTexturedVertex, U)) },
            { 2, rhi::Format::RGBA8Unorm,     static_cast<uint32_t>(offsetof(SceneTexturedVertex, Color)) },
        };
        rhi::GraphicsPipelineDesc textured = lines;
        textured.VS = Bytecode(shaders::dxil::_sceneTexturedVS, sizeof(shaders::dxil::_sceneTexturedVS), shaders::spirv::_sceneTexturedVS, sizeof(shaders::spirv::_sceneTexturedVS));
        textured.PS = Bytecode(shaders::dxil::_sceneTexturedPS, sizeof(shaders::dxil::_sceneTexturedPS), shaders::spirv::_sceneTexturedPS, sizeof(shaders::spirv::_sceneTexturedPS));
        textured.VertexStride = sizeof(SceneTexturedVertex);
        textured.Attributes = texturedAttributes;
        textured.AttributeCount = 3;
        textured.Topology = rhi::Topology::TriangleList;
        textured.Blend = rhi::BlendMode::Opaque;
        textured.DebugName = "Scene Textured";
        _texturedPipeline = _device->CreateGraphicsPipeline(textured);

        rhi::GraphicsPipelineDesc lit = textured;
        lit.VS = Bytecode(shaders::dxil::_sceneLitVS, sizeof(shaders::dxil::_sceneLitVS), shaders::spirv::_sceneLitVS, sizeof(shaders::spirv::_sceneLitVS));
        lit.PS = Bytecode(shaders::dxil::_sceneLitPS, sizeof(shaders::dxil::_sceneLitPS), shaders::spirv::_sceneLitPS, sizeof(shaders::spirv::_sceneLitPS));
        lit.VertexStride = sizeof(SceneLitVertex);
        lit.Attributes = LitAttributes;
        lit.AttributeCount = 5;
        lit.DebugName = "Scene Lit";
        _litPipeline = _device->CreateGraphicsPipeline(lit);
        if (!_linePipeline || !_texturedPipeline || !_litPipeline)
            return false;

        std::vector<SceneVertex> lineVertices;
        BuildTestLines(lineVertices);
        _lineVertexCount = static_cast<uint32_t>(lineVertices.size());
        std::vector<SceneTexturedVertex> cube;
        BuildTestCube(cube);
        _cubeVertexCount = static_cast<uint32_t>(cube.size());
        if (!CreateStaticBuffer(lineVertices.data(), lineVertices.size() * sizeof(SceneVertex), rhi::BufferUsage::Vertex, rhi::BufferState::Vertex,
                "Grid Vertices", _lineVertices)
            || !CreateStaticBuffer(cube.data(), cube.size() * sizeof(SceneTexturedVertex), rhi::BufferUsage::Vertex, rhi::BufferState::Vertex,
                "Test Cube Vertices", _cubeVertices))
            return false;

        const uint8_t white[4] = { 255, 255, 255, 255 };
        const TextureMip mip{ white, sizeof(white), 4 };
        const TextureDesc desc{ 1, 1, 1, TextureFormat::RGBA8, TextureFlags::None };
        _whiteTexture = CreateTexture(&desc, &mip);
        return _whiteTexture != 0;
    }

    rhi::PipelineHandle RendererCore::UIPipeline(rhi::Format format)
    {
        for (const auto& entry : _uiPipelines)
            if (entry.first == format)
                return entry.second;

        static_assert(sizeof(UIVertex) == 20, "UIVertex layout must match the UI input layout");
        const rhi::VertexAttribute attributes[3] = {
            { 0, rhi::Format::R32G32Float, static_cast<uint32_t>(offsetof(UIVertex, Position)) },
            { 1, rhi::Format::R32G32Float, static_cast<uint32_t>(offsetof(UIVertex, UV)) },
            { 2, rhi::Format::RGBA8Unorm,  static_cast<uint32_t>(offsetof(UIVertex, Color)) },
        };
        rhi::GraphicsPipelineDesc desc;
        desc.VS = Bytecode(shaders::dxil::_uiTexturedVS, sizeof(shaders::dxil::_uiTexturedVS), shaders::spirv::_uiTexturedVS, sizeof(shaders::spirv::_uiTexturedVS));
        desc.PS = Bytecode(shaders::dxil::_uiTexturedPS, sizeof(shaders::dxil::_uiTexturedPS), shaders::spirv::_uiTexturedPS, sizeof(shaders::spirv::_uiTexturedPS));
        desc.VertexStride = sizeof(UIVertex);
        desc.Attributes = attributes;
        desc.AttributeCount = 3;
        desc.ColorFormat = format;
        desc.Blend = rhi::BlendMode::Alpha;
        desc.DebugName = "UI";
        const rhi::PipelineHandle pipeline = _device->CreateGraphicsPipeline(desc);
        if (pipeline)
            _uiPipelines.emplace_back(format, pipeline);
        return pipeline;
    }

    void* RendererCore::GetNativeHandle() const
    {
        return _device ? _device->GetNativeHandle() : nullptr;
    }

    ShaderFormat RendererCore::GetShaderFormat() const
    {
        return _device ? _device->GetCapabilities().Shaders : ShaderFormat::None;
    }

    void RendererCore::Render()
    {
        if (_failed)
            return;
        const auto start = std::chrono::steady_clock::now();
        if (!DrawSurface(_main, true))
        {
            _failed = true;
            return;
        }
        const double cpuMs = MillisecondsSince(start);
        _device->EndFrame();
        LogFrameStats(cpuMs);
    }

    void RendererCore::LogFrameStats(double cpuMs)
    {
        if (!_statsEnabled)
            return;
        ++_statsFrames;
        _statsCpuMs += cpuMs;
        _statsWaitMs += _device->LastFrameWaitMs();
        if (_statsFrames % 120 != 0)
            return;
        xg::Log(xg::MessageType::Info, "[Render] %s frame %llu: CPU %.2f ms, frame wait %.2f ms (average of 120), %u frames in flight",
            _name, static_cast<unsigned long long>(_statsFrames), _statsCpuMs / 120.0, _statsWaitMs / 120.0, rhi::FramesInFlight);
        _statsCpuMs = 0.0;
        _statsWaitMs = 0.0;
    }

    bool RendererCore::DrawSurface(UISurface& surface, bool withRenderViews)
    {
        uint32_t width = 0;
        uint32_t height = 0;
        rhi::Format format = rhi::Format::Unknown;
        bool failed = false;
        if (!_device->AcquireSurface(surface.Surface, width, height, format, failed))
            return !failed;

        rhi::CommandList* commands = _device->BeginCommands();
        if (!commands)
            return false;
        if (withRenderViews)
            RecordRenderViews(*commands);

        {
            Event event(*commands, surface.Id == 0 ? "Main Window" : "Viewport Window %llu", static_cast<unsigned long long>(surface.Id));
            rhi::RenderPassDesc pass;
            pass.Color.Surface = surface.Surface;
            pass.Color.Load = rhi::LoadOp::Clear;
            std::memcpy(pass.Color.Clear, _clearColor, sizeof(_clearColor));
            pass.Width = width;
            pass.Height = height;
            commands->BeginRenderPass(pass);
            RecordUI(*commands, surface, format, width, height);
            commands->EndRenderPass();
        }
        return _device->Submit(commands, surface.Surface);
    }

    void RendererCore::RecordUI(rhi::CommandList& commands, UISurface& surface, rhi::Format format, uint32_t width, uint32_t height)
    {
        if (surface.Commands.empty() || surface.Vertices.empty() || surface.Indices.empty())
            return;
        if (surface.Display[2] <= 0.0f || surface.Display[3] <= 0.0f)
            return;
        const rhi::PipelineHandle pipeline = UIPipeline(format);
        if (!pipeline)
            return;
        const uint64_t vertexBytes = surface.Vertices.size() * sizeof(UIVertex);
        const uint64_t indexBytes = surface.Indices.size() * sizeof(uint16_t);
        rhi::TransientSlice vertices;
        rhi::TransientSlice indices;
        if (!_device->AllocateTransient(vertexBytes, 16, vertices) || !_device->AllocateTransient(indexBytes, 16, indices))
            return;
        std::memcpy(vertices.Cpu, surface.Vertices.data(), static_cast<size_t>(vertexBytes));
        std::memcpy(indices.Cpu, surface.Indices.data(), static_cast<size_t>(indexBytes));
        Event event(commands, "UI");

        const float left = surface.Display[0];
        const float right = surface.Display[0] + surface.Display[2];
        const float top = surface.Display[1];
        const float bottom = surface.Display[1] + surface.Display[3];
        UIConstants constants = {};
        const float projection[16] =
        {
            2.0f / (right - left),           0.0f,                            0.0f, 0.0f,
            0.0f,                            2.0f / (top - bottom),           0.0f, 0.0f,
            0.0f,                            0.0f,                            0.5f, 0.0f,
            (right + left) / (left - right), (top + bottom) / (bottom - top), 0.5f, 1.0f,
        };
        std::memcpy(constants.Projection, projection, sizeof(projection));

        const float viewportWidth = (std::min)(surface.Display[2] * surface.Scale[0], static_cast<float>(width));
        const float viewportHeight = (std::min)(surface.Display[3] * surface.Scale[1], static_cast<float>(height));
        commands.SetViewport(0.0f, 0.0f, surface.Display[2] * surface.Scale[0], surface.Display[3] * surface.Scale[1]);
        commands.BindPipeline(pipeline);
        commands.BindVertexBuffer(vertices.Buffer, vertices.Offset);
        commands.BindIndexBuffer(indices.Buffer, indices.Offset, IndexFormat::UInt16);
        commands.PushConstants(&constants, sizeof(constants));

        uint32_t boundTexture = rhi::InvalidBindless;
        for (const UIDrawCommand& command : surface.Commands)
        {
            if (command.IndexCount == 0 || !FindTexture(command.TextureId))
                continue;

            const float minX = (std::max)(0.0f, (command.Clip.min.x - surface.Display[0]) * surface.Scale[0]);
            const float minY = (std::max)(0.0f, (command.Clip.min.y - surface.Display[1]) * surface.Scale[1]);
            const float maxX = (std::min)(viewportWidth, (command.Clip.max.x - surface.Display[0]) * surface.Scale[0]);
            const float maxY = (std::min)(viewportHeight, (command.Clip.max.y - surface.Display[1]) * surface.Scale[1]);
            if (maxX <= minX || maxY <= minY)
                continue;
            const int32_t x0 = static_cast<int32_t>(minX);
            const int32_t y0 = static_cast<int32_t>(minY);
            const int32_t x1 = static_cast<int32_t>(maxX);
            const int32_t y1 = static_cast<int32_t>(maxY);
            if (x1 <= x0 || y1 <= y0)
                continue;
            commands.SetScissor(x0, y0, static_cast<uint32_t>(x1 - x0), static_cast<uint32_t>(y1 - y0));

            const uint32_t texture = TextureIndex(command.TextureId);
            if (texture != boundTexture)
            {
                commands.PushConstants(&texture, sizeof(texture), offsetof(UIConstants, Texture));
                boundTexture = texture;
            }
            commands.DrawIndexed(command.IndexCount, command.IndexOffset, static_cast<int32_t>(command.VertexOffset));
        }
    }

    void RendererCore::StoreDrawList(UISurface& surface, const UIDrawList* list)
    {
        surface.Vertices.clear();
        surface.Indices.clear();
        surface.Commands.clear();
        if (!list)
            return;
        if (list->Vertices && list->VertexCount)
            surface.Vertices.assign(list->Vertices, list->Vertices + list->VertexCount);
        if (list->Indices && list->IndexCount)
            surface.Indices.assign(list->Indices, list->Indices + list->IndexCount);
        if (list->Commands && list->CommandCount)
            surface.Commands.assign(list->Commands, list->Commands + list->CommandCount);
        surface.Display[0] = list->DisplayPos.x;
        surface.Display[1] = list->DisplayPos.y;
        surface.Display[2] = list->DisplaySize.x;
        surface.Display[3] = list->DisplaySize.y;
        surface.Scale[0] = list->FramebufferScale.x > 0.0f ? list->FramebufferScale.x : 1.0f;
        surface.Scale[1] = list->FramebufferScale.y > 0.0f ? list->FramebufferScale.y : 1.0f;
    }

    void RendererCore::SubmitUI(const UIDrawList* list)
    {
        StoreDrawList(_main, list);
    }

    void RendererCore::SetClearColor(const Color& color)
    {
        _clearColor[0] = color.r;
        _clearColor[1] = color.g;
        _clearColor[2] = color.b;
        _clearColor[3] = color.a;
    }

    RendererCore::UISurface* RendererCore::FindSurface(uint64_t id)
    {
        for (auto& surface : _surfaces)
            if (surface->Id == id)
                return surface.get();
        return nullptr;
    }

    uint64_t RendererCore::CreateUISurface(Window& window)
    {
        if (_failed)
            return 0;
        auto surface = std::make_unique<UISurface>();
        surface->Surface = _device->CreateSurface(window.GetNativeHandle(), true);
        if (!surface->Surface)
            return 0;
        surface->Id = _nextSurfaceId++;
        const uint64_t id = surface->Id;
        _surfaces.push_back(std::move(surface));
        return id;
    }

    void RendererCore::DestroyUISurface(uint64_t surface)
    {
        for (auto it = _surfaces.begin(); it != _surfaces.end(); ++it)
        {
            if ((*it)->Id != surface)
                continue;
            _device->DestroySurface((*it)->Surface);
            _surfaces.erase(it);
            return;
        }
    }

    void RendererCore::SubmitUISurface(uint64_t surface, const UIDrawList* list)
    {
        if (_failed)
            return;
        if (UISurface* target = FindSurface(surface))
        {
            StoreDrawList(*target, list);
            DrawSurface(*target, false);
        }
    }

    RendererCore::TextureSlot* RendererCore::FindTexture(uint64_t id)
    {
        if (id == 0 || id > _textures.size())
            return nullptr;
        TextureSlot& texture = _textures[static_cast<size_t>(id - 1)];
        return texture.Texture ? &texture : nullptr;
    }

    uint32_t RendererCore::TextureIndex(uint64_t id)
    {
        const TextureSlot* texture = FindTexture(id);
        if (!texture)
            texture = FindTexture(_whiteTexture);
        return texture ? _device->BindlessIndex(texture->Texture) : 0;
    }

    bool RendererCore::UploadTexture(rhi::TextureHandle texture, const TextureMip* mips, uint32_t mipCount, uint32_t width, uint32_t height, bool firstUpload)
    {
        uint64_t total = 0;
        for (uint32_t mip = 0; mip < mipCount; ++mip)
            total = (total + 15) / 16 * 16 + mips[mip].Size;
        rhi::TransientSlice staging;
        rhi::CommandList* commands = _device->UploadCommands();
        if (!commands || !_device->AllocateTransient(total, 16, staging))
            return false;
        commands->TextureBarrier(texture, firstUpload ? rhi::TextureState::Undefined : rhi::TextureState::ShaderRead, rhi::TextureState::CopyDst, true);
        uint64_t offset = 0;
        for (uint32_t mip = 0; mip < mipCount; ++mip)
        {
            offset = (offset + 15) / 16 * 16;
            std::memcpy(staging.Cpu + offset, mips[mip].Data, static_cast<size_t>(mips[mip].Size));
            commands->CopyBufferToTexture(staging.Buffer, staging.Offset + offset, texture, mip, 0, 0, width, height);
            offset += mips[mip].Size;
            width = (std::max)(1u, width / 2);
            height = (std::max)(1u, height / 2);
        }
        commands->TextureBarrier(texture, rhi::TextureState::CopyDst, rhi::TextureState::ShaderRead);
        return true;
    }

    uint64_t RendererCore::CreateUITexture(int32_t width, int32_t height, const void* rgba)
    {
        if (_failed || width <= 0 || height <= 0 || !rgba || _freeTextureSlots.empty())
            return 0;
        rhi::TextureDesc desc;
        desc.Width = static_cast<uint32_t>(width);
        desc.Height = static_cast<uint32_t>(height);
        desc.Format = rhi::Format::RGBA8Unorm;
        desc.Usage = rhi::TextureUsage::Sampled | rhi::TextureUsage::CopyDst;
        desc.DebugName = "UI Texture";
        const rhi::TextureHandle texture = _device->CreateTexture(desc);
        const TextureMip mip{ rgba, static_cast<uint64_t>(width) * height * 4, static_cast<uint32_t>(width) * 4 };
        if (!texture || !UploadTexture(texture, &mip, 1, desc.Width, desc.Height, true))
        {
            _device->DestroyTexture(texture);
            return 0;
        }
        const uint32_t slot = _freeTextureSlots.back();
        _freeTextureSlots.pop_back();
        _textures[slot] = { texture, width, height, false };
        return static_cast<uint64_t>(slot) + 1;
    }

    void RendererCore::UpdateUITexture(uint64_t id, int32_t x, int32_t y, int32_t width, int32_t height, const void* rgba, int32_t pitch)
    {
        TextureSlot* texture = FindTexture(id);
        if (!texture || texture->Sampled || !rgba || width <= 0 || height <= 0 || FindRenderView(id))
            return;
        if (x < 0 || y < 0 || x + width > texture->Width || y + height > texture->Height)
            return;
        const size_t rowBytes = static_cast<size_t>(width) * 4;
        rhi::TransientSlice staging;
        rhi::CommandList* commands = _device->UploadCommands();
        if (!commands || !_device->AllocateTransient(rowBytes * height, 16, staging))
            return;
        const uint8_t* source = static_cast<const uint8_t*>(rgba);
        for (int32_t row = 0; row < height; ++row)
            std::memcpy(staging.Cpu + static_cast<size_t>(row) * rowBytes, source + static_cast<size_t>(row) * pitch, rowBytes);
        commands->TextureBarrier(texture->Texture, rhi::TextureState::ShaderRead, rhi::TextureState::CopyDst);
        commands->CopyBufferToTexture(staging.Buffer, staging.Offset, texture->Texture, 0, x, y, static_cast<uint32_t>(width), static_cast<uint32_t>(height));
        commands->TextureBarrier(texture->Texture, rhi::TextureState::CopyDst, rhi::TextureState::ShaderRead);
    }

    void RendererCore::DestroyUITexture(uint64_t id)
    {
        TextureSlot* texture = FindTexture(id);
        if (!texture || FindRenderView(id))
            return;
        _device->DestroyTexture(texture->Texture);
        *texture = {};
        _freeTextureSlots.push_back(static_cast<uint32_t>(id - 1));
    }

    bool RendererCore::SupportsTextureFormat(TextureFormat format) const
    {
        switch (format)
        {
        case TextureFormat::RGBA8:
            return true;
        case TextureFormat::BC1:
        case TextureFormat::BC3:
        case TextureFormat::BC4:
        case TextureFormat::BC5:
            return _device && _device->GetCapabilities().TextureCompressionBC;
        default:
            return false;
        }
    }

    uint64_t RendererCore::CreateTexture(const TextureDesc* desc, const TextureMip* mips)
    {
        if (_failed || !desc || !mips || desc->Width <= 0 || desc->Height <= 0 || desc->MipCount <= 0 || desc->MipCount > 16
            || _freeTextureSlots.empty() || !SupportsTextureFormat(desc->Format))
            return 0;
        const uint32_t mipCount = static_cast<uint32_t>(desc->MipCount);
        for (uint32_t mip = 0; mip < mipCount; ++mip)
            if (!mips[mip].Data)
                return 0;

        const bool srgb = (static_cast<uint32_t>(desc->Flags) & static_cast<uint32_t>(TextureFlags::SRGB)) != 0;
        rhi::TextureDesc textureDesc;
        textureDesc.Width = static_cast<uint32_t>(desc->Width);
        textureDesc.Height = static_cast<uint32_t>(desc->Height);
        textureDesc.MipCount = mipCount;
        textureDesc.Format = TextureFormatOf(desc->Format, srgb);
        textureDesc.Usage = rhi::TextureUsage::Sampled | rhi::TextureUsage::CopyDst;
        textureDesc.DebugName = "Texture";
        const rhi::TextureHandle texture = _device->CreateTexture(textureDesc);
        if (!texture || !UploadTexture(texture, mips, mipCount, textureDesc.Width, textureDesc.Height, true))
        {
            _device->DestroyTexture(texture);
            return 0;
        }
        const uint32_t slot = _freeTextureSlots.back();
        _freeTextureSlots.pop_back();
        _textures[slot] = { texture, desc->Width, desc->Height, true };
        return static_cast<uint64_t>(slot) + 1;
    }

    void RendererCore::DestroyTexture(uint64_t id)
    {
        if (id == 0 || id == _whiteTexture)
            return;
        for (RenderView& view : _renderViews)
            if (view.Texture == id)
                view.Texture = 0;
        DestroyUITexture(id);
    }

    RendererCore::Mesh* RendererCore::FindMesh(uint64_t id)
    {
        if (id == 0 || id > _meshes.size())
            return nullptr;
        Mesh& mesh = _meshes[static_cast<size_t>(id - 1)];
        return mesh.Vertices ? &mesh : nullptr;
    }

    uint64_t RendererCore::CreateMesh(const MeshDesc* desc)
    {
        if (_failed || !desc || !desc->Vertices || !desc->Indices || desc->VertexCount <= 0 || desc->IndexCount <= 0
            || desc->Stride != static_cast<int32_t>(sizeof(SceneLitVertex)))
            return 0;
        const uint64_t vertexBytes = static_cast<uint64_t>(desc->VertexCount) * static_cast<uint64_t>(desc->Stride);
        const uint64_t indexBytes = static_cast<uint64_t>(desc->IndexCount) * (desc->Format == IndexFormat::UInt32 ? 4u : 2u);
        Mesh mesh;
        if (!CreateStaticBuffer(desc->Vertices, vertexBytes, rhi::BufferUsage::Vertex, rhi::BufferState::Vertex, "Mesh Vertices", mesh.Vertices)
            || !CreateStaticBuffer(desc->Indices, indexBytes, rhi::BufferUsage::Index, rhi::BufferState::Index, "Mesh Indices", mesh.Indices))
        {
            _device->DestroyBuffer(mesh.Vertices);
            _device->DestroyBuffer(mesh.Indices);
            return 0;
        }
        mesh.IndexCount = static_cast<uint32_t>(desc->IndexCount);
        mesh.Format = desc->Format;
        uint32_t slot;
        if (!_freeMeshes.empty())
        {
            slot = _freeMeshes.back();
            _freeMeshes.pop_back();
            _meshes[slot] = mesh;
        }
        else
        {
            slot = static_cast<uint32_t>(_meshes.size());
            _meshes.push_back(mesh);
        }
        return static_cast<uint64_t>(slot) + 1;
    }

    void RendererCore::DestroyMesh(uint64_t id)
    {
        Mesh* mesh = FindMesh(id);
        if (!mesh)
            return;
        _device->DestroyBuffer(mesh->Vertices);
        _device->DestroyBuffer(mesh->Indices);
        *mesh = Mesh();
        _freeMeshes.push_back(static_cast<uint32_t>(id - 1));
    }

    rhi::PipelineHandle* RendererCore::FindShader(uint64_t id)
    {
        if (id == 0 || id > _shaders.size())
            return nullptr;
        rhi::PipelineHandle& shader = _shaders[static_cast<size_t>(id - 1)];
        return shader ? &shader : nullptr;
    }

    uint64_t RendererCore::CreateShader(const ShaderDesc* desc)
    {
        if (_failed || !_litPipeline || !desc || !desc->VS || !desc->PS || desc->VSSize == 0 || desc->PSSize == 0)
            return 0;
        if (GetShaderFormat() == ShaderFormat::SPIRV && (desc->VSSize % 4 != 0 || desc->PSSize % 4 != 0))
            return 0;
        rhi::GraphicsPipelineDesc pipeline;
        pipeline.VS = { desc->VS, desc->VSSize };
        pipeline.PS = { desc->PS, desc->PSSize };
        pipeline.VertexStride = sizeof(SceneLitVertex);
        pipeline.Attributes = LitAttributes;
        pipeline.AttributeCount = 5;
        pipeline.ColorFormat = ViewTargetFormat;
        pipeline.DepthFormat = DepthFormat;
        pipeline.DepthTest = true;
        pipeline.DepthWrite = true;
        pipeline.DebugName = "Surface Shader";
        const rhi::PipelineHandle shader = _device->CreateGraphicsPipeline(pipeline);
        if (!shader)
        {
            xg::Log(xg::MessageType::Error, "%s: a surface shader failed to create its pipeline; check that it follows surface.common.hlsli", _name);
            return 0;
        }
        uint32_t slot;
        if (!_freeShaders.empty())
        {
            slot = _freeShaders.back();
            _freeShaders.pop_back();
            _shaders[slot] = shader;
        }
        else
        {
            slot = static_cast<uint32_t>(_shaders.size());
            _shaders.push_back(shader);
        }
        return static_cast<uint64_t>(slot) + 1;
    }

    void RendererCore::DestroyShader(uint64_t id)
    {
        rhi::PipelineHandle* shader = FindShader(id);
        if (!shader)
            return;
        _device->DestroyPipeline(*shader);
        *shader = {};
        _freeShaders.push_back(static_cast<uint32_t>(id - 1));
    }

    RendererCore::Material* RendererCore::FindMaterial(uint64_t id)
    {
        if (id == 0 || id > _materials.size())
            return nullptr;
        Material& material = _materials[static_cast<size_t>(id - 1)];
        return material.Alive ? &material : nullptr;
    }

    uint64_t RendererCore::CreateMaterial(const MaterialDesc* desc)
    {
        if (_failed || !desc)
            return 0;
        Material material;
        material.Alive = true;
        material.Shader = desc->Shader;
        std::memcpy(material.Textures, desc->Textures, sizeof(material.Textures));
        std::memcpy(material.Params, desc->Params, sizeof(material.Params));
        uint32_t slot;
        if (!_freeMaterials.empty())
        {
            slot = _freeMaterials.back();
            _freeMaterials.pop_back();
            _materials[slot] = material;
        }
        else
        {
            slot = static_cast<uint32_t>(_materials.size());
            _materials.push_back(material);
        }
        return static_cast<uint64_t>(slot) + 1;
    }

    bool RendererCore::UpdateMaterial(uint64_t id, const MaterialDesc* desc)
    {
        Material* material = FindMaterial(id);
        if (!material || !desc)
            return false;
        material->Shader = desc->Shader;
        std::memcpy(material->Textures, desc->Textures, sizeof(material->Textures));
        std::memcpy(material->Params, desc->Params, sizeof(material->Params));
        return true;
    }

    void RendererCore::DestroyMaterial(uint64_t id)
    {
        Material* material = FindMaterial(id);
        if (!material)
            return;
        *material = Material();
        _freeMaterials.push_back(static_cast<uint32_t>(id - 1));
    }

    void RendererCore::SetSceneDraws(const SceneDraw* draws, uint32_t count)
    {
        _sceneDraws.assign(draws, draws ? draws + count : draws);
    }

    void RendererCore::SetRenderViewMaterialDraws(uint64_t viewId, const SceneDraw* draws, uint32_t count)
    {
        if (RenderView* view = FindRenderView(viewId))
            view->MaterialDraws.assign(draws, draws ? draws + count : draws);
    }

    void RendererCore::SetRenderViewFlags(uint64_t viewId, RenderViewFlags flags)
    {
        if (RenderView* view = FindRenderView(viewId))
            view->Flags = flags;
    }

    void RendererCore::SetRenderViewProjection(uint64_t viewId, float orthographicSize)
    {
        if (RenderView* view = FindRenderView(viewId))
            view->OrthographicSize = orthographicSize > 0.0f ? orthographicSize : 0.0f;
    }

    void RendererCore::SetRenderViewDraws(uint64_t viewId, const RenderViewDraw* draws, uint32_t count)
    {
        if (RenderView* view = FindRenderView(viewId))
            view->Draws.assign(draws, draws ? draws + count : draws);
    }

    void RendererCore::SetRenderViewCamera(uint64_t id, const RenderViewCamera* camera)
    {
        if (RenderView* view = FindRenderView(id); view && camera)
            view->Camera = *camera;
    }

    void RendererCore::SetRenderViewTexture(uint64_t viewId, uint64_t textureId, RenderViewTextureMode mode)
    {
        RenderView* view = FindRenderView(viewId);
        if (!view)
            return;
        view->Texture = textureId != viewId && FindTexture(textureId) ? textureId : 0;
        view->Mode = mode;
    }

    RendererCore::RenderView* RendererCore::FindRenderView(uint64_t id)
    {
        for (RenderView& view : _renderViews)
            if (view.Id == id)
                return &view;
        return nullptr;
    }

    bool RendererCore::CreateRenderViewTargets(RenderView& view, uint32_t width, uint32_t height)
    {
        rhi::TextureDesc colorDesc;
        colorDesc.Width = width;
        colorDesc.Height = height;
        colorDesc.Format = ViewColorFormat;
        colorDesc.TargetFormat = ViewTargetFormat;
        colorDesc.Usage = rhi::TextureUsage::Sampled | rhi::TextureUsage::ColorTarget | rhi::TextureUsage::CopySrc;
        colorDesc.DebugName = "Render View Color";
        rhi::TextureDesc depthDesc;
        depthDesc.Width = width;
        depthDesc.Height = height;
        depthDesc.Format = DepthFormat;
        depthDesc.Usage = rhi::TextureUsage::DepthTarget;
        depthDesc.DebugName = "Render View Depth";
        const rhi::TextureHandle color = _device->CreateTexture(colorDesc);
        const rhi::TextureHandle depth = color ? _device->CreateTexture(depthDesc) : rhi::TextureHandle{};
        rhi::CommandList* commands = depth ? _device->UploadCommands() : nullptr;
        if (!commands)
        {
            _device->DestroyTexture(color);
            _device->DestroyTexture(depth);
            return false;
        }
        commands->TextureBarrier(color, rhi::TextureState::Undefined, rhi::TextureState::ShaderRead);

        TextureSlot& texture = _textures[static_cast<size_t>(view.Id - 1)];
        _device->DestroyTexture(texture.Texture);
        _device->DestroyTexture(view.Depth);
        texture = { color, static_cast<int32_t>(width), static_cast<int32_t>(height), false };
        view.Depth = depth;
        view.DepthUsed = false;
        view.Width = width;
        view.Height = height;
        return true;
    }

    uint64_t RendererCore::CreateRenderView(int32_t width, int32_t height)
    {
        if (_failed || !_texturedPipeline || _freeTextureSlots.empty() || _renderViews.size() >= MaxRenderViews)
            return 0;
        RenderView view;
        view.Id = static_cast<uint64_t>(_freeTextureSlots.back()) + 1;
        view.Camera = DefaultCamera();
        if (!CreateRenderViewTargets(view, static_cast<uint32_t>((std::max)(width, 1)), static_cast<uint32_t>((std::max)(height, 1))))
            return 0;
        _freeTextureSlots.pop_back();
        _renderViews.push_back(view);
        return view.Id;
    }

    bool RendererCore::ResizeRenderView(uint64_t id, int32_t width, int32_t height)
    {
        RenderView* view = FindRenderView(id);
        if (!view)
            return false;
        const uint32_t w = static_cast<uint32_t>((std::max)(width, 1));
        const uint32_t h = static_cast<uint32_t>((std::max)(height, 1));
        if (w == view->Width && h == view->Height)
            return true;
        return CreateRenderViewTargets(*view, w, h);
    }

    void RendererCore::DestroyRenderView(uint64_t id)
    {
        for (auto it = _renderViews.begin(); it != _renderViews.end(); ++it)
        {
            if (it->Id != id)
                continue;
            TextureSlot& texture = _textures[static_cast<size_t>(id - 1)];
            _device->DestroyTexture(texture.Texture);
            texture = {};
            _device->DestroyTexture(it->Depth);
            _freeTextureSlots.push_back(static_cast<uint32_t>(id - 1));
            _renderViews.erase(it);
            return;
        }
    }

    bool RendererCore::ReadRenderView(uint64_t viewId, void* rgba, uint64_t capacity)
    {
        RenderView* view = FindRenderView(viewId);
        if (_failed || !view || !rgba || capacity < static_cast<uint64_t>(view->Width) * view->Height * 4)
            return false;
        const rhi::TextureHandle color = _textures[static_cast<size_t>(view->Id - 1)].Texture;
        const uint64_t bytes = static_cast<uint64_t>(view->Width) * view->Height * 4;
        const rhi::BufferHandle readback = _device->CreateBuffer({ bytes, rhi::BufferUsage::CopyDst, rhi::MemoryKind::Readback, "Render View Readback" });
        rhi::CommandList* commands = readback ? _device->UploadCommands() : nullptr;
        if (!commands)
        {
            _device->DestroyBuffer(readback);
            return false;
        }
        commands->TextureBarrier(color, rhi::TextureState::ShaderRead, rhi::TextureState::CopySrc);
        commands->CopyTextureToBuffer(color, readback, 0, view->Width, view->Height);
        commands->TextureBarrier(color, rhi::TextureState::CopySrc, rhi::TextureState::ShaderRead);
        commands->BufferBarrier(readback, rhi::BufferState::CopyDst, rhi::BufferState::HostRead);
        const bool ok = _device->Flush();
        const void* mapped = _device->MappedPointer(readback);
        if (ok && mapped)
            std::memcpy(rgba, mapped, static_cast<size_t>(bytes));
        _device->DestroyBuffer(readback);
        return ok && mapped;
    }

    void RendererCore::RecordLitMesh(rhi::CommandList& commands, const Mesh& mesh, const float* world, const float* viewProjection, uint32_t texture)
    {
        SceneLitConstants lit = {};
        Multiply4x4(world, viewProjection, lit.WorldViewProjection);
        for (int row = 0; row < 3; ++row)
            for (int k = 0; k < 4; ++k)
                lit.WorldRows[row * 4 + k] = k < 3 ? world[row * 4 + k] : 0.0f;
        lit.Padding[0] = texture;
        commands.PushConstants(&lit, sizeof(lit));
        commands.BindVertexBuffer(mesh.Vertices, 0);
        commands.BindIndexBuffer(mesh.Indices, 0, mesh.Format);
        commands.DrawIndexed(mesh.IndexCount);
    }

    void RendererCore::RecordSceneDraws(rhi::CommandList& commands, const std::vector<SceneDraw>& draws, const float* viewProjection, bool skipEditorHidden)
    {
        if (draws.empty() || !_litPipeline)
            return;
        Event event(commands, "Scene Draws (%u)", static_cast<uint32_t>(draws.size()));
        rhi::PipelineHandle bound;
        for (const SceneDraw& draw : draws)
        {
            if (skipEditorHidden && (static_cast<uint32_t>(draw.Flags) & static_cast<uint32_t>(SceneDrawFlags::EditorHidden)) != 0)
                continue;
            Mesh* mesh = FindMesh(draw.Mesh);
            if (!mesh)
                continue;
            Material* material = FindMaterial(draw.Material);
            rhi::PipelineHandle* shader = material ? FindShader(material->Shader) : nullptr;
            if (shader)
            {
                if (bound != *shader)
                {
                    commands.BindPipeline(*shader);
                    bound = *shader;
                }
                MaterialConstants constants = {};
                std::memcpy(constants.Params, material->Params, sizeof(constants.Params));
                for (int i = 0; i < MaterialTextureSlots; ++i)
                    constants.Textures[i] = TextureIndex(material->Textures[i]);
                if (!commands.SetConstants(&constants, sizeof(constants)))
                    continue;
                RecordLitMesh(commands, *mesh, draw.World, viewProjection, 0);
                continue;
            }
            if (bound != _litPipeline)
            {
                commands.BindPipeline(_litPipeline);
                bound = _litPipeline;
            }
            RecordLitMesh(commands, *mesh, draw.World, viewProjection, TextureIndex(material ? material->Textures[0] : 0));
        }
    }

    void RendererCore::RecordRenderViews(rhi::CommandList& commands)
    {
        for (RenderView& view : _renderViews)
        {
            Event event(commands, "Render View %llu (%ux%u)", static_cast<unsigned long long>(view.Id), view.Width, view.Height);
            const rhi::TextureHandle color = _textures[static_cast<size_t>(view.Id - 1)].Texture;
            commands.TextureBarrier(color, rhi::TextureState::ShaderRead, rhi::TextureState::ColorTarget);
            commands.TextureBarrier(view.Depth, view.DepthUsed ? rhi::TextureState::DepthTarget : rhi::TextureState::Undefined,
                rhi::TextureState::DepthTarget, true);
            view.DepthUsed = true;

            rhi::RenderPassDesc pass;
            pass.Color.Texture = color;
            pass.Color.Load = HasFlag(view.Flags, RenderViewFlags::NoClear) ? rhi::LoadOp::Load : rhi::LoadOp::Clear;
            pass.Color.Clear[0] = ToLinear(view.Camera.ClearColor.r);
            pass.Color.Clear[1] = ToLinear(view.Camera.ClearColor.g);
            pass.Color.Clear[2] = ToLinear(view.Camera.ClearColor.b);
            pass.Color.Clear[3] = view.Camera.ClearColor.a;
            pass.Depth.Texture = view.Depth;
            pass.Width = view.Width;
            pass.Height = view.Height;
            commands.BeginRenderPass(pass);
            commands.SetViewport(0.0f, 0.0f, static_cast<float>(view.Width), static_cast<float>(view.Height));
            commands.SetScissor(0, 0, view.Width, view.Height);

            SceneTexturedConstants constants = {};
            ViewProjectionLH(view.Camera, static_cast<float>(view.Width) / static_cast<float>(view.Height), view.OrthographicSize, constants.ViewProjection);
            constants.Mode = static_cast<uint32_t>(view.Mode);
            constants.Padding[0] = TextureIndex(view.Texture);

            const bool testScene = !HasFlag(view.Flags, RenderViewFlags::HideTestScene);
            if (testScene)
            {
                commands.BindPipeline(_texturedPipeline);
                commands.PushConstants(&constants, sizeof(constants));
                commands.BindVertexBuffer(_cubeVertices, 0);
                commands.Draw(_cubeVertexCount);
            }

            if (!view.Draws.empty() && _litPipeline)
            {
                commands.BindPipeline(_litPipeline);
                for (const RenderViewDraw& draw : view.Draws)
                    if (Mesh* mesh = FindMesh(draw.Mesh))
                        RecordLitMesh(commands, *mesh, draw.World, constants.ViewProjection, TextureIndex(draw.Texture));
            }
            RecordSceneDraws(commands, view.MaterialDraws, constants.ViewProjection, false);
            if (!HasFlag(view.Flags, RenderViewFlags::HideSceneDraws))
                RecordSceneDraws(commands, _sceneDraws, constants.ViewProjection, HasFlag(view.Flags, RenderViewFlags::HideEditorHidden));

            if (testScene)
            {
                commands.BindPipeline(_linePipeline);
                commands.PushConstants(constants.ViewProjection, shaders::ConstantsSize);
                commands.BindVertexBuffer(_lineVertices, 0);
                commands.Draw(_lineVertexCount);
            }
            commands.EndRenderPass();
            commands.TextureBarrier(color, rhi::TextureState::ColorTarget, rhi::TextureState::ShaderRead);
        }
    }

}
