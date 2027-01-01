// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "RendererCore.h"
#include "xgWindow.h"
#include "xgLog.h"
#include "xgEnv.h"
#include "xgMat4x4.h"
#include "xgShaderTypes.h"
#include "features/TemporalAntiAliasing.h"
#include "features/ViewFingerprint.h"
#include "features/EyeAdaptation.h"
#include "dxil.pass.exposure.h"
#include "spv.pass.exposure.h"
#include "dxil.pass.velocity.h"
#include "dxil.scene.velocity.h"
#include "spv.pass.velocity.h"
#include "spv.scene.velocity.h"
#include "dxil.cull.compact.h"
#include "dxil.cull.count.h"
#include "dxil.cull.occlusion.h"
#include "dxil.meshlet.test.h"
#include "spv.meshlet.test.h"
#include "dxil.meshlet.count.h"
#include "spv.meshlet.count.h"
#include "dxil.meshlet.plan.h"
#include "spv.meshlet.plan.h"
#include "dxil.meshlet.emit.h"
#include "spv.meshlet.emit.h"
#include "dxil.surface.meshlet.h"
#include "spv.surface.meshlet.h"
#include "dxil.cull.pyramid.h"
#include "dxil.shadow.blocks.h"
#include "dxil.cull.test.h"
#include "dxil.pass.blur.h"
#include "dxil.pass.copy.h"
#include "dxil.pass.inspect.h"
#include "dxil.pass.luminance.h"
#include "dxil.pass.deferred.h"
#include "dxil.pass.downsample.h"
#include "dxil.pass.output.h"
#include "dxil.pass.upsample.h"
#include "dxil.scene.lit.h"
#include "dxil.scene.overdraw.h"
#include "dxil.scene.density.h"
#include "dxil.scene.density.measure.h"
#include "dxil.scene.wireframe.h"
#include "dxil.scene.wireframe.lit.h"
#include "dxil.scene.shadow.h"
#include "dxil.scene.textured.h"
#include "dxil.scene.lines.h"
#include "spv.cull.compact.h"
#include "spv.cull.count.h"
#include "spv.cull.occlusion.h"
#include "spv.cull.pyramid.h"
#include "spv.shadow.blocks.h"
#include "spv.cull.test.h"
#include "spv.pass.blur.h"
#include "spv.pass.copy.h"
#include "spv.pass.inspect.h"
#include "spv.pass.luminance.h"
#include "spv.pass.deferred.h"
#include "spv.pass.downsample.h"
#include "spv.pass.output.h"
#include "spv.pass.upsample.h"
#include "spv.scene.lit.h"
#include "spv.scene.overdraw.h"
#include "spv.scene.density.h"
#include "spv.scene.density.measure.h"
#include "spv.scene.wireframe.h"
#include "spv.scene.wireframe.lit.h"
#include "spv.scene.shadow.h"
#include "spv.scene.textured.h"
#include "spv.scene.lines.h"
#include "../3rdparty/smaa/Textures/AreaTex.h"
#include "../3rdparty/smaa/Textures/SearchTex.h"
#include <algorithm>
#include <bit>
#include <chrono>
#include <cmath>
#include <cstdio>
#include <cstring>
#include <filesystem>
#include <fstream>
#include <limits>
#include <string_view>
#include <thread>

namespace xg {

    namespace
    {
        using shaders::SceneLitVertex;
        using shaders::SceneTexturedVertex;

        constexpr Color32 Rgba(uint8_t r, uint8_t g, uint8_t b, uint8_t a = 255)
        {
            return Color32(r, g, b, a);
        }

        bool EnvironmentFlag(const char* name)
        {
            char value[16];
            return xg::GetEnv(name, value, sizeof(value)) && value[0] && value[0] != '0';
        }

        uint32_t EnvironmentNumber(const char* name, uint32_t fallback)
        {
            char value[16];
            return xg::GetEnv(name, value, sizeof(value)) && value[0] ? static_cast<uint32_t>(std::strtoul(value, nullptr, 10)) : fallback;
        }

        std::string _cacheFolder;
        JobSystem* _jobSystem = nullptr;
        bool _softwareAllowed = true;

        std::filesystem::path Utf8Path(const std::string& text)
        {
            return std::filesystem::path(std::u8string(text.begin(), text.end()));
        }

        double MillisecondsSince(std::chrono::steady_clock::time_point start)
        {
            return std::chrono::duration<double, std::milli>(std::chrono::steady_clock::now() - start).count();
        }

        template <size_t N>
        void CopyText(char (&target)[N], const std::string& text)
        {
            const size_t length = (std::min)(text.size(), N - 1);
            std::memcpy(target, text.data(), length);
            target[length] = '\0';
        }

        bool WritesTexture(rg::TextureAccess access)
        {
            return access == rg::TextureAccess::ColorWrite || access == rg::TextureAccess::DepthWrite || access == rg::TextureAccess::CopyDst
                || access == rg::TextureAccess::StorageWrite;
        }

        // One line per cell, not one across the grid: a long line that passes the camera is clipped to screen
        // coordinates so large that a software rasteriser can fill part of the view with it. Short ones beside the camera are culled.
        // 20 x 20 m of 1 m cells around the origin, with the axes in colour.
        std::vector<DebugLine> BuildGrid()
        {
            std::vector<DebugLine> lines;
            const auto add = [&lines](float x0, float y0, float z0, float x1, float y1, float z1, Color32 color) {
                DebugLine line = { { x0, y0, z0 }, 0, { x1, y1, z1 }, DebugLineFlags::None };
                static_assert(sizeof(color) == sizeof(line.Color));
                std::memcpy(&line.Color, &color, sizeof(color));
                lines.push_back(line);
            };
            constexpr int Extent = 10;
            constexpr float End = static_cast<float>(Extent);
            for (int i = -Extent; i <= Extent; ++i)
            {
                const float t = static_cast<float>(i);
                add(-End, 0.0f, t, End, 0.0f, t, i == 0 ? Rgba(208, 72, 72) : Rgba(110, 110, 110, 160));
                add(t, 0.0f, -End, t, 0.0f, End, i == 0 ? Rgba(79, 135, 214) : Rgba(110, 110, 110, 160));
            }
            add(0.0f, 0.0f, 0.0f, 0.0f, 2.0f, 0.0f, Rgba(111, 160, 74));
            return lines;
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

        // Views don't carry their kind through the renderer ABI yet: material previews and thumbnails hide the test
        // scene, the Game panel renders through the main camera, everything else is a scene view.
        rg::ViewKind KindOf(const RenderViewState& view)
        {
            if (view.Target)
                return rg::ViewKind::Game;
            if (view.World != 0 || HasFlag(view.Flags, RenderViewFlags::HideTestScene))
                return rg::ViewKind::Preview;
            if (HasFlag(view.Flags, RenderViewFlags::UseMainCamera))
                return rg::ViewKind::Game;
            return rg::ViewKind::Scene;
        }

        ViewEnvironmentInput InputOf(const RenderWorld& world, int32_t tonemap)
        {
            ViewEnvironmentInput input;
            input.Scene = world.HasLook() ? &world.Environment : nullptr;
            input.AmbientLights = std::any_of(world.Lights.begin(), world.Lights.end(), [](const SceneLight& light) { return light.Type == LightType::Ambient; });
            input.Tonemap = tonemap;
            return input;
        }

        constexpr rhi::VertexAttribute LitAttributes[5] = {
            { 0, rhi::Format::R32G32B32Float,    static_cast<uint32_t>(offsetof(SceneLitVertex, X)), "POSITION" },
            { 1, rhi::Format::R32G32B32Float,    static_cast<uint32_t>(offsetof(SceneLitVertex, NX)), "NORMAL" },
            { 2, rhi::Format::R32G32B32A32Float, static_cast<uint32_t>(offsetof(SceneLitVertex, TX)), "TANGENT" },
            { 3, rhi::Format::R32G32Float,       static_cast<uint32_t>(offsetof(SceneLitVertex, U)), "TEXCOORD0" },
            { 4, rhi::Format::RGBA8Unorm,        static_cast<uint32_t>(offsetof(SceneLitVertex, Color)), "COLOR0" },
        };

        rhi::GraphicsPipelineDesc FullscreenPipeline(rhi::ShaderBytecode vs, rhi::ShaderBytecode ps, const char* name, bool hdr = false)
        {
            rhi::GraphicsPipelineDesc desc;
            desc.VS = vs;
            desc.PS = ps;
            desc.ColorFormat = hdr ? RenderResources::SceneColorFormat : RenderResources::ViewTargetFormat;
            desc.Blend = rhi::BlendMode::Opaque;
            desc.DebugName = name;
            return desc;
        }

        template <typename T>
        uint32_t Store(std::vector<T>& table, std::vector<uint32_t>& freeSlots, const T& value)
        {
            if (!freeSlots.empty())
            {
                const uint32_t slot = freeSlots.back();
                freeSlots.pop_back();
                table[slot] = value;
                return slot;
            }
            table.push_back(value);
            return static_cast<uint32_t>(table.size() - 1);
        }
    }

    void SetRendererCacheFolder(const char* folder)
    {
        _cacheFolder = folder ? folder : "";
    }

    void SetRendererJobSystem(JobSystem* jobs)
    {
        _jobSystem = jobs;
    }

    void SetRendererSoftware(bool allowed)
    {
        _softwareAllowed = allowed;
    }

    RendererCore::RendererCore(xgUniquePtr<rhi::Device> device, const char* name)
        : _device(std::move(device)), _name(name)
    {
        _resources.Device = _device.get();
        _resources.Worlds.emplace_back().Alive = true;
    }

    RendererCore::~RendererCore()
    {
        if (!_device)
            return;
        WaitPipelines();
        SavePipelineCache();
        _device->Flush();
        for (RenderWorld& world : _resources.Worlds)
            world.Instances.Release(_resources);
        for (RenderViewState& view : _resources.Views)
            view.Instances.Release(_resources);
        _resources.History = nullptr;
        _history.reset();
        _resources.EyeAdaptation = nullptr;
        _eyeAdaptation.reset();
        _resources.CullBuffers = nullptr;
        _cullBuffers.reset();
        _resources.LightShadowAtlas = nullptr;
        _lightShadows.reset();
        _resources.SunShadows = nullptr;
        _sunShadows.reset();
        _resources.Readbacks = nullptr;
        _readbacks.reset();
        _executor.reset();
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
        _dumpGraphs = EnvironmentFlag("XG_RENDER_GRAPH_DUMP");
        rhi::AdapterChoice adapters;
        adapters.GraphicsCards = !EnvironmentFlag("XG_RENDER_NO_GPU");
        adapters.Software = _softwareAllowed;
        if (!_device || !_device->Initialize(adapters))
            return false;
        const rhi::Capabilities& caps = _device->GetCapabilities();
        if (!caps.Bindless)
        {
            xg::Log(xg::MessageType::Error, "%s: the device has no bindless textures", _name);
            return false;
        }
        constexpr std::string_view LogPrefix = "Renderer";
        _label = std::string_view(_name).starts_with(LogPrefix) ? _name + LogPrefix.size() : _name;
        if (caps.Software)
            _label += " \xC2\xB7 Software";
        _jobs = _jobSystem && _jobSystem->WorkerCount() > 0 ? _jobSystem : nullptr;
        _syncPipelines = !_jobs || EnvironmentFlag("XG_RENDER_SYNC_PIPELINES");
        char budget[16];
        _resources.Variants.SetBudget(xg::GetEnv("XG_RENDER_PIPELINE_BUDGET", budget, sizeof(budget)) && budget[0]
            ? static_cast<uint32_t>(std::strtoul(budget, nullptr, 10)) : DefaultPipelineBudget);
        LoadPipelineCache();
        _executor = xgMakeUnique<rg::GraphExecutor>(*_device);
        _executor->SetAliasing(caps.PlacedTextures && !EnvironmentFlag("XG_RENDER_NO_ALIAS"));
        rg::ParallelSettings parallel;
        parallel.Jobs = EnvironmentNumber("XG_RENDER_PARALLEL", 1) != 0 ? _jobs : nullptr;
        parallel.Forced = EnvironmentNumber("XG_RENDER_PARALLEL_CHUNKS", 0);
        _resources.MaxBatch = EnvironmentNumber("XG_RENDER_INSTANCING", 1) != 0 ? 0xFFFFFFFFu : 1u;
        _executor->SetParallel(parallel);
        _history = xgMakeUnique<rg::HistoryStore>(*_device);
        _resources.History = _history.get();
        _eyeAdaptation = xgMakeUnique<EyeAdaptationStore>(*_device);
        _resources.EyeAdaptation = _eyeAdaptation.get();
        _readbacks = xgMakeUnique<rg::ReadbackStore>(*_device);
        _resources.Readbacks = _readbacks.get();
        _cullBuffers = xgMakeUnique<rg::CullBufferStore>(*_device);
        _resources.CullBuffers = _cullBuffers.get();
        SetLightShadowAtlas(EnvironmentNumber("XG_RENDER_LIGHT_SHADOWS", LightShadowSize));
        _lightShadowsFixed = EnvironmentNumber("XG_RENDER_LIGHT_SHADOWS", UINT32_MAX) != UINT32_MAX;
        SetSoftShadows(EnvironmentNumber("XG_RENDER_SOFT_SHADOWS", static_cast<uint32_t>(SoftShadows::ByQualityTier)));
        _softShadowsFixed = EnvironmentNumber("XG_RENDER_SOFT_SHADOWS", UINT32_MAX) != UINT32_MAX;
        SetAntiAliasing(EnvironmentNumber("XG_RENDER_ANTI_ALIASING", static_cast<uint32_t>(AntiAliasing::ByQualityTier)));
        _antiAliasingFixed = EnvironmentNumber("XG_RENDER_ANTI_ALIASING", UINT32_MAX) != UINT32_MAX;
        _sunShadows = xgMakeUnique<rg::SunShadows>(*_device);
        _sunShadows->Keep = EnvironmentNumber("XG_RENDER_SUN_SHADOWS_KEEP", 1) != 0;
        _resources.SunShadows = _sunShadows.get();
        _resources.ListOrder = EnvironmentFlag("XG_RENDER_LIST_ORDER");

        _resources.Textures.resize(MaxTextures);
        _freeTextureSlots.reserve(MaxTextures);
        for (uint32_t i = MaxTextures; i > 0; --i)
            _freeTextureSlots.push_back(i - 1);

        _main.Surface = _device->CreateSurface(window, false);
        if (!_main.Surface)
            return false;
        if (!CreateBuiltinPipelines())
            xg::Log(xg::MessageType::Warning, "%s: scene pipelines unavailable, render views disabled", _name);
        const bool cullSwitch = EnvironmentNumber("XG_RENDER_GPU_CULLING", 1) != 0 && _resources.MaxBatch > 1;
        const bool cullReady = caps.IndirectDraw && _resources.CullPipelines[0] && _resources.CullPipelines[1] && _resources.CullPipelines[2];
        if (!cullSwitch || !cullReady)
            _resources.MeshletMinTriangles = UINT64_MAX;
        else
            _resources.CullThreshold = EnvironmentNumber("XG_RENDER_GPU_CULLING_MIN", GpuCullThreshold);
        AddForwardFeatures(_pipeline, _resources, _external);
        AddDeferredFeatures(_deferred, _resources, _external);
        AddScreenFeatures(_screens, _resources);

        char recording[64];
        if (parallel.Forced > 0)
            std::snprintf(recording, sizeof(recording), "%u chunks (XG_RENDER_PARALLEL_CHUNKS)", parallel.Forced);
        else if (parallel.Jobs)
            std::snprintf(recording, sizeof(recording), "on, %u workers", parallel.Jobs->WorkerCount());
        else
            std::snprintf(recording, sizeof(recording), "%s", _jobs ? "off (XG_RENDER_PARALLEL)" : "off (no workers)");
        xg::Log(xg::MessageType::Success, "%s: initialized (%s%s, bindless, %u frames in flight, transient aliasing %s, parallel recording %s, instancing %s, GPU culling %s, occlusion culling %s, meshlets %s)", _name,
            caps.AdapterName, caps.Software ? ", software rendering" : "", rhi::FramesInFlight, _executor->Aliasing() ? "on" : caps.PlacedTextures ? "off (XG_RENDER_NO_ALIAS)" : "off (no placed textures)", recording,
            _resources.MaxBatch > 1 ? "on" : "off (XG_RENDER_INSTANCING)", !cullSwitch ? "off (XG_RENDER_GPU_CULLING)" : cullReady ? "on" : "off (no support)",
            !cullSwitch || !cullReady ? "off" : _resources.OcclusionPipeline && _resources.PyramidPipeline ? "on" : "off (XG_RENDER_OCCLUSION)",
            _resources.MeshletMinTriangles != UINT64_MAX ? "on" : "off");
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
        rhi::GraphicsPipelineDesc lines;
        lines.VS = Bytecode(shaders::dxil::_sceneLinesVS, sizeof(shaders::dxil::_sceneLinesVS), shaders::spirv::_sceneLinesVS, sizeof(shaders::spirv::_sceneLinesVS));
        lines.PS = Bytecode(shaders::dxil::_sceneLinesPS, sizeof(shaders::dxil::_sceneLinesPS), shaders::spirv::_sceneLinesPS, sizeof(shaders::spirv::_sceneLinesPS));
        lines.ColorFormat = RenderResources::ViewTargetFormat;
        lines.DepthFormat = RenderResources::DepthFormat;
        lines.DepthTest = true;
        lines.Blend = rhi::BlendMode::Alpha;
        lines.DebugName = "Scene Lines";
        _resources.LinePipeline = CreatePipeline(rg::PipelineSource::BuiltIn, lines);
        rhi::GraphicsPipelineDesc overlay = lines;
        overlay.DepthTest = false;
        overlay.DebugName = "Overlay Lines";
        _resources.OverlayLinePipeline = CreatePipeline(rg::PipelineSource::BuiltIn, overlay);

        const rhi::VertexAttribute texturedAttributes[3] = {
            { 0, rhi::Format::R32G32B32Float, static_cast<uint32_t>(offsetof(SceneTexturedVertex, X)), "POSITION" },
            { 1, rhi::Format::R32G32Float,    static_cast<uint32_t>(offsetof(SceneTexturedVertex, U)), "TEXCOORD0" },
            { 2, rhi::Format::RGBA8Unorm,     static_cast<uint32_t>(offsetof(SceneTexturedVertex, Color)), "COLOR0" },
        };
        rhi::GraphicsPipelineDesc textured = lines;
        textured.VS = Bytecode(shaders::dxil::_sceneTexturedVS, sizeof(shaders::dxil::_sceneTexturedVS), shaders::spirv::_sceneTexturedVS, sizeof(shaders::spirv::_sceneTexturedVS));
        textured.PS = Bytecode(shaders::dxil::_sceneTexturedPS, sizeof(shaders::dxil::_sceneTexturedPS), shaders::spirv::_sceneTexturedPS, sizeof(shaders::spirv::_sceneTexturedPS));
        textured.VertexStride = sizeof(SceneTexturedVertex);
        textured.Attributes = texturedAttributes;
        textured.AttributeCount = 3;
        textured.DepthWrite = true;
        textured.Blend = rhi::BlendMode::Opaque;
        textured.ColorFormat = RenderResources::SceneColorFormat;
        textured.DebugName = "Scene Textured";
        _resources.TexturedPipeline = CreatePipeline(rg::PipelineSource::BuiltIn, textured);

        rhi::GraphicsPipelineDesc lit = textured;
        lit.VS = Bytecode(shaders::dxil::_sceneLitVS, sizeof(shaders::dxil::_sceneLitVS), shaders::spirv::_sceneLitVS, sizeof(shaders::spirv::_sceneLitVS));
        lit.PS = Bytecode(shaders::dxil::_sceneLitPS, sizeof(shaders::dxil::_sceneLitPS), shaders::spirv::_sceneLitPS, sizeof(shaders::spirv::_sceneLitPS));
        lit.VertexStride = sizeof(SceneLitVertex);
        lit.Attributes = LitAttributes;
        lit.AttributeCount = 5;
        lit.DebugName = "Scene Lit";
        _resources.LitPipeline = CreatePipeline(rg::PipelineSource::BuiltIn, lit);
        _resources.ShadowPipeline = CreateShadowPipeline(Bytecode(shaders::dxil::_sceneShadowVS, sizeof(shaders::dxil::_sceneShadowVS), shaders::spirv::_sceneShadowVS,
            sizeof(shaders::spirv::_sceneShadowVS)), "Shadow Caster");
        if (_resources.ShadowPipeline)
            _resources.Variants.Add(rg::PipelineSource::BuiltIn);
        if (!_resources.LinePipeline || !_resources.OverlayLinePipeline || !_resources.TexturedPipeline || !_resources.LitPipeline || !_resources.ShadowPipeline)
            return false;
        rhi::GraphicsPipelineDesc overdraw = lit;
        overdraw.VS = Bytecode(shaders::dxil::_sceneOverdrawVS, sizeof(shaders::dxil::_sceneOverdrawVS), shaders::spirv::_sceneOverdrawVS, sizeof(shaders::spirv::_sceneOverdrawVS));
        overdraw.PS = Bytecode(shaders::dxil::_sceneOverdrawPS, sizeof(shaders::dxil::_sceneOverdrawPS), shaders::spirv::_sceneOverdrawPS, sizeof(shaders::spirv::_sceneOverdrawPS));
        overdraw.DepthTest = false;
        overdraw.DepthWrite = false;
        overdraw.Blend = rhi::BlendMode::Additive;
        overdraw.DebugName = "Scene Overdraw";
        _resources.OverdrawPipeline = CreatePipeline(rg::PipelineSource::BuiltIn, overdraw);
        rhi::GraphicsPipelineDesc density = lit;
        density.VS = Bytecode(shaders::dxil::_sceneDensityVS, sizeof(shaders::dxil::_sceneDensityVS), shaders::spirv::_sceneDensityVS, sizeof(shaders::spirv::_sceneDensityVS));
        density.PS = Bytecode(shaders::dxil::_sceneDensityPS, sizeof(shaders::dxil::_sceneDensityPS), shaders::spirv::_sceneDensityPS, sizeof(shaders::spirv::_sceneDensityPS));
        density.DebugName = "Scene Texture Density";
        _resources.DensityPipeline = CreatePipeline(rg::PipelineSource::BuiltIn, density);
        if (!_resources.DensityPipeline)
            xg::Log(xg::MessageType::Warning, "%s: the texture density pipeline failed to create; that view shows the materials", _name);
        density.VS = Bytecode(shaders::dxil::_sceneDensityMeasureVS, sizeof(shaders::dxil::_sceneDensityMeasureVS), shaders::spirv::_sceneDensityMeasureVS, sizeof(shaders::spirv::_sceneDensityMeasureVS));
        density.PS = Bytecode(shaders::dxil::_sceneDensityMeasurePS, sizeof(shaders::dxil::_sceneDensityMeasurePS), shaders::spirv::_sceneDensityMeasurePS, sizeof(shaders::spirv::_sceneDensityMeasurePS));
        density.ColorFormat = RenderResources::DensityFormat;
        density.DebugName = "Scene Density Samples";
        _resources.DensityMeasurePipeline = CreatePipeline(rg::PipelineSource::BuiltIn, density);
        if (!_resources.DensityMeasurePipeline)
            xg::Log(xg::MessageType::Warning, "%s: the density samples pipeline failed to create; there is no density analysis", _name);
        rhi::GraphicsPipelineDesc edges = lit;
        edges.Wireframe = true;
        edges.DebugName = "Scene Lit Edges";
        _resources.LitEdgesPipeline = CreatePipeline(rg::PipelineSource::BuiltIn, edges);
        rhi::GraphicsPipelineDesc wireframe = lit;
        wireframe.VS = Bytecode(shaders::dxil::_sceneWireframeVS, sizeof(shaders::dxil::_sceneWireframeVS), shaders::spirv::_sceneWireframeVS, sizeof(shaders::spirv::_sceneWireframeVS));
        wireframe.PS = Bytecode(shaders::dxil::_sceneWireframePS, sizeof(shaders::dxil::_sceneWireframePS), shaders::spirv::_sceneWireframePS, sizeof(shaders::spirv::_sceneWireframePS));
        wireframe.Wireframe = true;
        wireframe.DebugName = "Scene Wireframe";
        _resources.WireframePipeline = CreatePipeline(rg::PipelineSource::BuiltIn, wireframe);
        wireframe.VS = Bytecode(shaders::dxil::_sceneWireframeLitVS, sizeof(shaders::dxil::_sceneWireframeLitVS), shaders::spirv::_sceneWireframeLitVS, sizeof(shaders::spirv::_sceneWireframeLitVS));
        wireframe.PS = Bytecode(shaders::dxil::_sceneWireframeLitPS, sizeof(shaders::dxil::_sceneWireframeLitPS), shaders::spirv::_sceneWireframeLitPS, sizeof(shaders::spirv::_sceneWireframeLitPS));
        wireframe.ColorFormat = RenderResources::ViewTargetFormat;
        wireframe.DepthWrite = false;
        wireframe.DepthBias = -64;
        wireframe.DepthBiasSlope = -1.0f;
        wireframe.Blend = rhi::BlendMode::AlphaReplaceAlpha;
        wireframe.DebugName = "Scene Lit Wireframe";
        _resources.LitWireframePipeline = CreatePipeline(rg::PipelineSource::BuiltIn, wireframe);
        if (!_resources.WireframePipeline || !_resources.LitWireframePipeline || !_resources.LitEdgesPipeline)
            xg::Log(xg::MessageType::Warning, "%s: a wireframe pipeline failed to create; the wireframe views draw surfaces without edges", _name);
        rhi::GraphicsPipelineDesc depth = lit;
        depth.VS = overdraw.VS;
        depth.PS = {};
        depth.ColorFormat = rhi::Format::Unknown;
        depth.DebugName = "Scene Depth";
        _resources.DepthPipeline = CreatePipeline(rg::PipelineSource::BuiltIn, depth);
        if (!_resources.DepthPipeline)
            xg::Log(xg::MessageType::Warning, "%s: the depth pipeline failed to create; there is no ambient occlusion in forward views", _name);

        const rhi::ShaderBytecode copyVS = Bytecode(shaders::dxil::_passCopyVS, sizeof(shaders::dxil::_passCopyVS), shaders::spirv::_passCopyVS, sizeof(shaders::spirv::_passCopyVS));
        const rhi::ShaderBytecode copyPS = Bytecode(shaders::dxil::_passCopyPS, sizeof(shaders::dxil::_passCopyPS), shaders::spirv::_passCopyPS, sizeof(shaders::spirv::_passCopyPS));
        _resources.CopyPipeline = CreatePipeline(rg::PipelineSource::BuiltIn, FullscreenPipeline(copyVS, copyPS, "Feature Copy"));
        _resources.CopyPipelineHdr = CreatePipeline(rg::PipelineSource::BuiltIn, FullscreenPipeline(copyVS, copyPS, "Feature Copy (HDR)", true));
        if (!_resources.CopyPipeline || !_resources.CopyPipelineHdr)
            xg::Log(xg::MessageType::Warning, "%s: the copy pipeline failed to create; render features can't copy", _name);
        rhi::GraphicsPipelineDesc velocity = FullscreenPipeline(
            Bytecode(shaders::dxil::_passVelocityVS, sizeof(shaders::dxil::_passVelocityVS), shaders::spirv::_passVelocityVS, sizeof(shaders::spirv::_passVelocityVS)),
            Bytecode(shaders::dxil::_passVelocityPS, sizeof(shaders::dxil::_passVelocityPS), shaders::spirv::_passVelocityPS, sizeof(shaders::spirv::_passVelocityPS)),
            "Camera Velocity");
        velocity.ColorFormat = RenderResources::VelocityFormat;
        _resources.CameraVelocityPipeline = CreatePipeline(rg::PipelineSource::BuiltIn, velocity);
        rhi::GraphicsPipelineDesc moved = lit;
        moved.VS = Bytecode(shaders::dxil::_sceneVelocityVS, sizeof(shaders::dxil::_sceneVelocityVS), shaders::spirv::_sceneVelocityVS, sizeof(shaders::spirv::_sceneVelocityVS));
        moved.PS = Bytecode(shaders::dxil::_sceneVelocityPS, sizeof(shaders::dxil::_sceneVelocityPS), shaders::spirv::_sceneVelocityPS, sizeof(shaders::spirv::_sceneVelocityPS));
        moved.ColorFormat = RenderResources::VelocityFormat;
        moved.DepthFormat = rhi::Format::Unknown;
        moved.DepthTest = false;
        moved.DepthWrite = false;
        moved.DebugName = "Scene Velocity";
        _resources.SceneVelocityPipeline = CreatePipeline(rg::PipelineSource::BuiltIn, moved);
        if (!_resources.CameraVelocityPipeline || !_resources.SceneVelocityPipeline)
            xg::Log(xg::MessageType::Warning, "%s: the motion pipelines failed to create; there is no temporal anti-aliasing and no xg.View.Velocity", _name);
        _resources.InspectPipeline = CreatePipeline(rg::PipelineSource::BuiltIn, FullscreenPipeline(copyVS,
            Bytecode(shaders::dxil::_passInspectPS, sizeof(shaders::dxil::_passInspectPS), shaders::spirv::_passInspectPS, sizeof(shaders::spirv::_passInspectPS)),
            "Frame Inspect"));
        _resources.LuminancePipeline = CreatePipeline(rg::PipelineSource::BuiltIn, FullscreenPipeline(copyVS,
            Bytecode(shaders::dxil::_passLuminancePS, sizeof(shaders::dxil::_passLuminancePS), shaders::spirv::_passLuminancePS, sizeof(shaders::spirv::_passLuminancePS)),
            "Histogram Samples", true));
        if (!_resources.OverdrawPipeline || !_resources.LuminancePipeline)
            xg::Log(xg::MessageType::Warning, "%s: a debug view pipeline failed to create; overdraw and histograms are off", _name);
        const rhi::ShaderBytecode downsamplePS = Bytecode(shaders::dxil::_passDownsamplePS, sizeof(shaders::dxil::_passDownsamplePS), shaders::spirv::_passDownsamplePS, sizeof(shaders::spirv::_passDownsamplePS));
        const rhi::ShaderBytecode blurPS = Bytecode(shaders::dxil::_passBlurPS, sizeof(shaders::dxil::_passBlurPS), shaders::spirv::_passBlurPS, sizeof(shaders::spirv::_passBlurPS));
        const rhi::ShaderBytecode upsamplePS = Bytecode(shaders::dxil::_passUpsamplePS, sizeof(shaders::dxil::_passUpsamplePS), shaders::spirv::_passUpsamplePS, sizeof(shaders::spirv::_passUpsamplePS));
        for (int hdr = 0; hdr < 2; ++hdr)
        {
            _resources.DownsamplePipeline[hdr] = CreatePipeline(rg::PipelineSource::BuiltIn, FullscreenPipeline(copyVS, downsamplePS, hdr ? "Feature Downsample (HDR)" : "Feature Downsample", hdr != 0));
            _resources.BlurPipeline[hdr] = CreatePipeline(rg::PipelineSource::BuiltIn, FullscreenPipeline(copyVS, blurPS, hdr ? "Feature Blur (HDR)" : "Feature Blur", hdr != 0));
            _resources.UpsamplePipeline[hdr] = CreatePipeline(rg::PipelineSource::BuiltIn, FullscreenPipeline(copyVS, upsamplePS, hdr ? "Feature Upsample (HDR)" : "Feature Upsample", hdr != 0));
            if (!_resources.DownsamplePipeline[hdr] || !_resources.BlurPipeline[hdr] || !_resources.UpsamplePipeline[hdr])
                xg::Log(xg::MessageType::Warning, "%s: a filter pipeline failed to create; render features can't downsample, blur or upsample", _name);
        }
        rhi::GraphicsPipelineDesc output = FullscreenPipeline(
            Bytecode(shaders::dxil::_passOutputVS, sizeof(shaders::dxil::_passOutputVS), shaders::spirv::_passOutputVS, sizeof(shaders::spirv::_passOutputVS)),
            Bytecode(shaders::dxil::_passOutputPS, sizeof(shaders::dxil::_passOutputPS), shaders::spirv::_passOutputPS, sizeof(shaders::spirv::_passOutputPS)), "Output Transform");
        _resources.OutputPipeline = CreatePipeline(rg::PipelineSource::BuiltIn, output);
        output.Blend = rhi::BlendMode::Alpha;
        output.DebugName = "Output Transform (Blend)";
        _resources.OutputBlendPipeline = CreatePipeline(rg::PipelineSource::BuiltIn, output);
        if (!_resources.OutputPipeline || !_resources.OutputBlendPipeline)
            return false;
        _resources.DeferredLightingPipeline = CreatePipeline(rg::PipelineSource::BuiltIn, FullscreenPipeline(copyVS,
            Bytecode(shaders::dxil::_passDeferredPS, sizeof(shaders::dxil::_passDeferredPS), shaders::spirv::_passDeferredPS, sizeof(shaders::spirv::_passDeferredPS)),
            "Deferred Lighting", true));
        if (!_resources.DeferredLightingPipeline)
            xg::Log(xg::MessageType::Warning, "%s: the deferred lighting pipeline failed to create; deferred views draw forward", _name);
        if (_device->GetCapabilities().IndirectDraw)
        {
            const rhi::ComputePipelineDesc steps[3] = {
                { Bytecode(shaders::dxil::_cullTestCS, sizeof(shaders::dxil::_cullTestCS), shaders::spirv::_cullTestCS, sizeof(shaders::spirv::_cullTestCS)), "Cull Test" },
                { Bytecode(shaders::dxil::_cullCountCS, sizeof(shaders::dxil::_cullCountCS), shaders::spirv::_cullCountCS, sizeof(shaders::spirv::_cullCountCS)), "Cull Count" },
                { Bytecode(shaders::dxil::_cullCompactCS, sizeof(shaders::dxil::_cullCompactCS), shaders::spirv::_cullCompactCS, sizeof(shaders::spirv::_cullCompactCS)), "Cull Compact" },
            };
            for (int step = 0; step < 3; ++step)
            {
                _resources.CullPipelines[step] = _device->CreateComputePipeline(steps[step]);
                if (_resources.CullPipelines[step])
                    _resources.Variants.Add(rg::PipelineSource::BuiltIn);
                else
                    xg::Log(xg::MessageType::Warning, "%s: a culling pipeline failed to create; draws are culled on the CPU", _name);
            }
            if (EnvironmentNumber("XG_RENDER_OCCLUSION", 1) != 0)
            {
                _resources.OcclusionPipeline = _device->CreateComputePipeline({ Bytecode(shaders::dxil::_cullOcclusionCS, sizeof(shaders::dxil::_cullOcclusionCS),
                    shaders::spirv::_cullOcclusionCS, sizeof(shaders::spirv::_cullOcclusionCS)), "Cull Occlusion" });
                _resources.PyramidPipeline = _device->CreateComputePipeline({ Bytecode(shaders::dxil::_cullPyramidCS, sizeof(shaders::dxil::_cullPyramidCS),
                    shaders::spirv::_cullPyramidCS, sizeof(shaders::spirv::_cullPyramidCS)), "Cull Depth Pyramid" });
                for (const rhi::PipelineHandle pipeline : { _resources.OcclusionPipeline, _resources.PyramidPipeline })
                    if (pipeline)
                        _resources.Variants.Add(rg::PipelineSource::BuiltIn);
                if (_resources.OcclusionPipeline && _resources.PyramidPipeline && EnvironmentNumber("XG_RENDER_MESHLETS", 1) != 0)
                    CreateMeshletPipelines(lit);
                if (!_resources.OcclusionPipeline || !_resources.PyramidPipeline)
                    xg::Log(xg::MessageType::Warning, "%s: an occlusion culling pipeline failed to create; hidden draws aren't culled", _name);
            }
        }

        _resources.ShadowBlocksPipeline = _device->CreateComputePipeline({ Bytecode(shaders::dxil::_shadowBlocksCS, sizeof(shaders::dxil::_shadowBlocksCS),
            shaders::spirv::_shadowBlocksCS, sizeof(shaders::spirv::_shadowBlocksCS)), "Shadow Blocks" });
        if (_resources.ShadowBlocksPipeline)
            _resources.Variants.Add(rg::PipelineSource::BuiltIn);

        _resources.ExposurePipeline = _device->CreateComputePipeline({ Bytecode(shaders::dxil::_passExposureCS, sizeof(shaders::dxil::_passExposureCS),
            shaders::spirv::_passExposureCS, sizeof(shaders::spirv::_passExposureCS)), "Eye Adaptation" });
        if (_resources.ExposurePipeline)
            _resources.Variants.Add(rg::PipelineSource::BuiltIn);
        else
            xg::Log(xg::MessageType::Warning, "%s: the eye adaptation pipeline failed to create; views keep their exposure", _name);

        const std::vector<DebugLine> grid = BuildGrid();
        _resources.GridLineCount = static_cast<uint32_t>(grid.size());
        if (!CreateStaticBuffer(grid.data(), grid.size() * sizeof(DebugLine), rhi::BufferUsage::Storage, rhi::BufferState::ShaderRead, "Grid Lines", _resources.GridLines))
            return false;
        if (!CreateSmaaTables())
            xg::Log(xg::MessageType::Warning, "%s: SMAA's lookup textures failed to create; views aren't smoothed with it", _name);

        const uint8_t white[4] = { 255, 255, 255, 255 };
        const TextureMip mip{ white, sizeof(white), 4 };
        const TextureDesc desc{ 1, 1, 1, TextureFormat::RGBA8, TextureFlags::None };
        _resources.WhiteTexture = CreateTexture(&desc, &mip);
        return _resources.WhiteTexture != 0;
    }

    void RendererCore::CreateMeshletPipelines(const rhi::GraphicsPipelineDesc& lit)
    {
        const rhi::ComputePipelineDesc steps[4] = {
            { Bytecode(shaders::dxil::_meshletTestCS, sizeof(shaders::dxil::_meshletTestCS), shaders::spirv::_meshletTestCS, sizeof(shaders::spirv::_meshletTestCS)), "Meshlet Test" },
            { Bytecode(shaders::dxil::_meshletCountCS, sizeof(shaders::dxil::_meshletCountCS), shaders::spirv::_meshletCountCS, sizeof(shaders::spirv::_meshletCountCS)), "Meshlet Count" },
            { Bytecode(shaders::dxil::_meshletPlanCS, sizeof(shaders::dxil::_meshletPlanCS), shaders::spirv::_meshletPlanCS, sizeof(shaders::spirv::_meshletPlanCS)), "Meshlet Plan" },
            { Bytecode(shaders::dxil::_meshletEmitCS, sizeof(shaders::dxil::_meshletEmitCS), shaders::spirv::_meshletEmitCS, sizeof(shaders::spirv::_meshletEmitCS)), "Meshlet Indices" },
        };
        bool ready = true;
        for (int step = 0; step < 4; ++step)
        {
            _resources.MeshletPipelines[step] = _device->CreateComputePipeline(steps[step]);
            if (_resources.MeshletPipelines[step])
                _resources.Variants.Add(rg::PipelineSource::BuiltIn);
            else
                ready = false;
        }
        rhi::GraphicsPipelineDesc draw = lit;
        draw.VS = Bytecode(shaders::dxil::_surfaceMeshletVS, sizeof(shaders::dxil::_surfaceMeshletVS), shaders::spirv::_surfaceMeshletVS, sizeof(shaders::spirv::_surfaceMeshletVS));
        draw.VertexStride = 0;
        draw.Attributes = nullptr;
        draw.AttributeCount = 0;
        draw.DebugName = "Scene Lit (Meshlets)";
        _resources.LitMeshletPipeline = CreatePipeline(rg::PipelineSource::BuiltIn, draw);
        draw.PS = Bytecode(shaders::dxil::_surfaceMeshletPS, sizeof(shaders::dxil::_surfaceMeshletPS), shaders::spirv::_surfaceMeshletPS, sizeof(shaders::spirv::_surfaceMeshletPS));
        draw.DebugName = "Meshlet View";
        _resources.MeshletViewPipeline = CreatePipeline(rg::PipelineSource::BuiltIn, draw);
        rhi::GraphicsPipelineDesc depth = draw;
        depth.PS = {};
        depth.ColorFormat = rhi::Format::Unknown;
        depth.DebugName = "Scene Depth (Meshlets)";
        _resources.DepthMeshletPipeline = CreatePipeline(rg::PipelineSource::BuiltIn, depth);
        if (!ready || !_resources.LitMeshletPipeline || !_resources.MeshletViewPipeline || !_resources.DepthMeshletPipeline)
        {
            xg::Log(xg::MessageType::Warning, "%s: a meshlet pipeline failed to create; detailed meshes are drawn whole", _name);
            return;
        }
        _resources.MeshletMinCount = (std::max)(EnvironmentNumber("XG_RENDER_MESHLETS_MIN", MeshletMinCount), 1u);
        _resources.MeshletMinTriangles = EnvironmentNumber("XG_RENDER_MESHLET_TRIANGLES", MeshletMinTriangles);
        _resources.MeshletMaxIndexBytes = static_cast<uint64_t>((std::max)(EnvironmentNumber("XG_RENDER_MESHLET_MB", MeshletMaxIndexMB), 1u)) << 20;
    }

    rhi::PipelineHandle RendererCore::CreateShadowPipeline(rhi::ShaderBytecode vs, const char* name)
    {
        rhi::GraphicsPipelineDesc shadow;
        shadow.VS = vs;
        shadow.VertexStride = sizeof(SceneLitVertex);
        shadow.Attributes = LitAttributes;
        shadow.AttributeCount = 5;
        shadow.ColorFormat = rhi::Format::Unknown;
        shadow.DepthFormat = RenderResources::DepthFormat;
        shadow.DepthTest = true;
        shadow.DepthWrite = true;
        shadow.Blend = rhi::BlendMode::Opaque;
        shadow.DepthBias = 1;
        shadow.DepthBiasSlope = 1.5f;
        shadow.DepthClamp = true;
        shadow.DebugName = name;
        return _device->CreateGraphicsPipeline(shadow);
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
        CollectPipelines();
        WaitPreviewPipelines();
        const auto start = std::chrono::steady_clock::now();
        _external.BeginFrame(_renderedFrames + 1);
        UpdateInstances();
        RequestMeshletPipelines();
        RequestEdgePipelines();
        if (!DrawSurface(_main, true))
        {
            _failed = true;
            return;
        }
        const double cpuMs = MillisecondsSince(start);
        LogTransientHeaps();
        _executor->EndFrame();
        _history->EndFrame();
        _eyeAdaptation->EndFrame();
        _cullBuffers->EndFrame();
        if (_lightShadows)
            _lightShadows->EndFrame();
        _sunShadows->EndFrame();
        _device->EndFrame();
        _readbacks->Harvest();
        if (_inspect.Texture && _renderedFrames >= _inspect.Asked + SnapshotKeepFrames)
            ReleaseInspect();
        ResolveTimestamps();
        LogFrameStats(cpuMs);
        UpdateLastStats(cpuMs);
        if (_resources.Variants.TakeCrossing())
            LogPipelineVariants(xg::MessageType::Warning);
        if (_lastStats.PipelineCacheMisses != _savedCacheMisses && _pipelineJobs.empty() && ++_quietFrames >= PipelineCacheSaveFrames)
            SavePipelineCache();
    }

    void RendererCore::UpdateInstances()
    {
        auto update = [this](rg::GpuScene& instances, const std::vector<SceneDraw>& draws, DrawChanges& changes, bool meshlets) {
            std::sort(changes.Emptied.begin(), changes.Emptied.end());
            instances.Update(_resources, draws, changes.All ? nullptr : &changes.Slots, meshlets, &changes.Emptied);
            changes.Slots.clear();
            changes.Emptied.clear();
            changes.All = false;
        };
        for (RenderWorld& world : _resources.Worlds)
            if (world.Alive)
            {
                const bool sun = world.HasEnvironment && world.Environment.ShadowLight >= 0;
                world.Instances.TrackCasters(sun || (_lightShadows && std::any_of(world.Lights.begin(), world.Lights.end(), rg::CastsLightShadow)));
                update(world.Instances, world.Draws, world.Changes, true);
            }
        for (RenderViewState& view : _resources.Views)
            update(view.Instances, view.MaterialDraws, view.MaterialChanges, false);
    }

    void RendererCore::UpdateLastStats(double cpuMs)
    {
        const rg::ExecuteStats& graph = _executor->LastStats();
        RenderStats stats = {};
        stats.Size = sizeof(RenderStats);
        for (const RenderViewState& view : _resources.Views)
        {
            if (!view.Target)
                ++stats.Views;
            else
                stats.RenderTargetBytes += static_cast<uint64_t>(view.Width) * view.Height * 4;
        }
        stats.RenderTargets = _targetsRendered;
        stats.RenderTargetsSkipped = _targetsSkipped;
        stats.Passes = graph.Passes;
        stats.RenderPasses = graph.RenderPasses;
        stats.Barriers = graph.Barriers;
        stats.PooledTextures = _executor->PoolSize();
        for (const RenderViewState& view : _resources.Views)
        {
            stats.Draws += view.Drawn;
            stats.Culled += view.Culled;
            stats.DrawCalls += view.DrawCalls;
            stats.DrawInstances += view.DrawInstances;
            stats.GpuCulledLists += view.GpuCulledLists;
            stats.GpuTested += view.GpuTested;
            stats.Occluded += view.Occluded;
            stats.MeshletTriangles += view.MeshletTriangles;
            stats.MeshletTrianglesDrawn += view.MeshletTrianglesDrawn;
        }
        stats.DrawCalls += _resources.LightShadowDraws.DrawCalls;
        stats.DrawInstances += _resources.LightShadowDraws.DrawInstances;
        stats.GpuCulledLists += _resources.LightShadowGpuLists;
        stats.LightShadowLights = _resources.LightShadowLights;
        stats.LightShadowTiles = _resources.LightShadowTiles;
        stats.LightShadowTilesDrawn = _resources.LightShadowTilesDrawn;
        stats.LightShadowTexels = _resources.LightShadowTexels;
        if (_lightShadows)
        {
            stats.LightShadowSize = _lightShadows->Size();
            stats.LightShadowBytes = _lightShadows->Bytes();
        }
        stats.SunShadowCascades = _resources.SunShadowCascades;
        stats.SunShadowCascadesDrawn = _resources.SunShadowCascadesDrawn;
        stats.SunShadowTexelsDrawn = _resources.SunShadowTexelsDrawn;
        stats.SunShadowBytes = _sunShadows ? _sunShadows->Bytes() : 0;
        stats.Lights = static_cast<uint32_t>(_resources.MainWorld().Lights.size());
        stats.Instances = _resources.MainWorld().Instances.Live();
        stats.InstanceUploads = _resources.MainWorld().Instances.LastUploads();
        stats.DebugLines = static_cast<uint32_t>(_resources.DebugLines.size());
        stats.CpuMs = static_cast<float>(cpuMs);
        stats.FrameWaitMs = static_cast<float>(_device->LastFrameWaitMs());
        stats.GpuMs = _lastGpuMs;
        const rg::CompiledGraph& compiled = _main.Graph.Compiled();
        for (bool culled : compiled.Culled)
            stats.CulledPasses += culled ? 1u : 0u;
        for (const rg::TextureResource& texture : _main.Graph.TextureResources())
            stats.TransientTextures += texture.Imported ? 0u : 1u;
        stats.TransientBytes = graph.TransientBytes;
        stats.PlacedBytes = graph.PlacedBytes;
        stats.HeapBytes = _executor->HeapBytes();
        stats.CacheHits = _main.Graph.CacheHits();
        stats.CacheMisses = _main.Graph.CacheMisses();
        stats.CachedGraphs = static_cast<uint32_t>(_main.Graph.CachedCount());
        const rg::PipelineVariants& variants = _resources.Variants;
        stats.SurfacePipelines = variants.Count(rg::PipelineSource::Surface) + variants.Count(rg::PipelineSource::SurfaceGBuffer)
            + variants.Count(rg::PipelineSource::SurfaceShadow);
        stats.PassPipelines = variants.Count(rg::PipelineSource::Pass) + variants.Count(rg::PipelineSource::Compute);
        stats.BuiltinPipelines = variants.Count(rg::PipelineSource::BuiltIn);
        stats.PipelineBudget = variants.Budget();
        stats.PipelinesCompiling = static_cast<uint32_t>(_pipelineJobs.size());
        _device->PipelineCacheCounts(stats.PipelineCacheHits, stats.PipelineCacheMisses);
        stats.PipelineCompileMs = static_cast<float>(_compileMs);
        stats.RecordChunks = _mainExecute.Chunks;
        stats.RecordThreads = _mainExecute.Threads;
        stats.EncodedPasses = _mainExecute.EncodedPasses;
        stats.RecordMs = static_cast<float>(_mainExecute.RecordMs);
        stats.Frame = ++_renderedFrames;
        _lastStats = stats;
    }

    void RendererCore::CaptureFrame(const rg::RenderGraph& graph)
    {
        const uint64_t deviceFrame = _executor->LastTimestampFrame();
        FrameCapture& capture = _captures[deviceFrame % CaptureRing];
        capture.DeviceFrame = deviceFrame;
        capture.Passes.clear();
        capture.Resources.clear();
        capture.Accesses.clear();
        capture.Slots = _executor->LastTimestamps();

        const rg::CompiledGraph& compiled = graph.Compiled();
        const auto& passes = graph.Passes();
        const auto& textures = graph.TextureResources();
        const auto& buffers = graph.BufferResources();
        const std::vector<uint32_t>& barriers = _executor->LastBarriers();
        const std::vector<bool>& placed = _executor->LastPlaced();
        std::vector<uint32_t> textureEntry(textures.size(), UINT32_MAX);
        std::vector<uint32_t> bufferEntry(buffers.size(), UINT32_MAX);
        std::vector<uint32_t> bufferVersion(buffers.size(), 0);

        auto use = [&](uint32_t entry, uint32_t passIndex, uint32_t access, bool write) {
            FrameResourceInfo& resource = capture.Resources[entry];
            if (resource.FirstPass == UINT32_MAX)
                resource.FirstPass = passIndex;
            resource.LastPass = passIndex;
            capture.Accesses.push_back({ entry, access, write ? 1u : 0u, 0u });
        };

        for (size_t o = 0; o < compiled.Order.size(); ++o)
        {
            const rg::Pass& pass = passes[compiled.Order[o]];
            const uint32_t passIndex = static_cast<uint32_t>(capture.Passes.size());
            FramePassInfo info = {};
            CopyText(info.Name, pass.Name);
            CopyText(info.Feature, pass.Feature);
            CopyText(info.Group, pass.Group);
            info.FeatureId = pass.FeatureId;
            info.Owner = pass.Owner;
            info.Flags = (pass.Type == rg::PassType::Compute ? static_cast<uint32_t>(FramePassFlags::Compute) : 0u)
                | (pass.Type == rg::PassType::Copy ? static_cast<uint32_t>(FramePassFlags::Copy) : 0u)
                | (pass.SideEffect ? static_cast<uint32_t>(FramePassFlags::SideEffect) : 0u);
            info.Barriers = o < barriers.size() ? barriers[o] : 0;
            info.FirstAccess = static_cast<uint32_t>(capture.Accesses.size());
            capture.Passes.push_back(info);

            for (const rg::TextureUse& textureUse : pass.Textures)
            {
                uint32_t& entry = textureEntry[textureUse.Resource];
                if (entry == UINT32_MAX)
                {
                    const rg::TextureResource& texture = textures[textureUse.Resource];
                    FrameResourceInfo resource = {};
                    CopyText(resource.Name, texture.Name);
                    resource.Width = texture.Width;
                    resource.Height = texture.Height;
                    resource.Format = static_cast<uint32_t>(texture.Info.Format);
                    resource.Flags = (texture.Imported ? static_cast<uint32_t>(FrameResourceFlags::Imported) : 0u)
                        | (textureUse.Resource < placed.size() && placed[textureUse.Resource] ? static_cast<uint32_t>(FrameResourceFlags::Placed) : 0u);
                    resource.Bytes = _executor->TextureBytes(texture);
                    resource.FirstPass = UINT32_MAX;
                    resource.LastPass = UINT32_MAX;
                    entry = static_cast<uint32_t>(capture.Resources.size());
                    capture.Resources.push_back(resource);
                }
                use(entry, passIndex, static_cast<uint32_t>(textureUse.Access), WritesTexture(textureUse.Access));
            }
            for (const rg::BufferUse& bufferUse : pass.Buffers)
            {
                uint32_t& entry = bufferEntry[bufferUse.Resource];
                if (entry == UINT32_MAX)
                {
                    const rg::BufferResource& buffer = buffers[bufferUse.Resource];
                    FrameResourceInfo resource = {};
                    CopyText(resource.Name, buffer.Name);
                    resource.Bytes = buffer.Size;
                    resource.Flags = static_cast<uint32_t>(FrameResourceFlags::Buffer) | static_cast<uint32_t>(FrameResourceFlags::Imported);
                    resource.FirstPass = UINT32_MAX;
                    resource.LastPass = UINT32_MAX;
                    entry = static_cast<uint32_t>(capture.Resources.size());
                    capture.Resources.push_back(resource);
                }
                const bool write = bufferUse.Version > bufferVersion[bufferUse.Resource];
                bufferVersion[bufferUse.Resource] = (std::max)(bufferVersion[bufferUse.Resource], bufferUse.Version);
                use(entry, passIndex, static_cast<uint32_t>(bufferUse.Access), write);
            }
            capture.Passes.back().AccessCount = static_cast<uint32_t>(capture.Accesses.size()) - capture.Passes.back().FirstAccess;
        }

        FrameSnapshotInfo& info = capture.Info;
        info = {};
        info.Size = sizeof(FrameSnapshotInfo);
        info.PassCount = static_cast<uint32_t>(capture.Passes.size());
        info.ResourceCount = static_cast<uint32_t>(capture.Resources.size());
        info.AccessCount = static_cast<uint32_t>(capture.Accesses.size());
        for (bool culled : compiled.Culled)
            info.CulledPasses += culled ? 1u : 0u;
        info.Width = graph.RenderWidth();
        info.Height = graph.RenderHeight();
        info.Frame = _renderedFrames + 1;
        info.TransientBytes = _executor->LastStats().TransientBytes;
        info.PlacedBytes = _executor->LastStats().PlacedBytes;
        info.HeapBytes = _executor->HeapBytes();
    }

    void RendererCore::ResolveTimestamps()
    {
        const bool timed = _device->GetCapabilities().Timestamps;
        uint64_t frame = 0;
        const uint64_t* ticks = nullptr;
        double ticksPerMs = 0.0;
        const uint32_t count = timed ? _device->ReadTimestamps(frame, ticks, ticksPerMs) : 0;
        auto span = [&](uint32_t first, uint32_t last, float& ms) {
            if (first >= count || last >= count || ticks[last] < ticks[first] || ticksPerMs <= 0.0)
                return false;
            ms = static_cast<float>(static_cast<double>(ticks[last] - ticks[first]) / ticksPerMs);
            return true;
        };
        if (count > 0)
        {
            const MainTimestamps& main = _mainTimestamps[frame % CaptureRing];
            if (main.DeviceFrame == frame)
                span(main.First, main.Last, _lastGpuMs);
        }

        if (timed ? count == 0 : _device->FrameIndex() == 0)
            return;
        const uint64_t ready = timed ? frame : _device->FrameIndex() - 1;
        FrameCapture& capture = _captures[ready % CaptureRing];
        if (capture.DeviceFrame != ready)
            return;
        if (timed && capture.Slots.size() == capture.Passes.size() + 1)
        {
            for (size_t i = 0; i < capture.Passes.size(); ++i)
                if (span(capture.Slots[i], capture.Slots[i + 1], capture.Passes[i].GpuMs))
                    capture.Passes[i].Flags |= static_cast<uint32_t>(FramePassFlags::Timed);
            span(capture.Slots.front(), capture.Slots.back(), capture.Info.GpuMs);
        }
        std::swap(_snapshot, capture);
        capture.DeviceFrame = UINT64_MAX;
        _snapshotReady = true;
    }

    namespace
    {
        float HalfToFloat(uint16_t half)
        {
            const uint32_t sign = static_cast<uint32_t>(half & 0x8000u) << 16;
            const uint32_t exponent = (half >> 10) & 0x1Fu;
            const uint32_t mantissa = half & 0x3FFu;
            uint32_t bits = 0;
            if (exponent == 0)
            {
                if (mantissa != 0)
                {
                    float value = static_cast<float>(mantissa) / 16777216.0f;
                    return sign ? -value : value;
                }
                bits = sign;
            }
            else if (exponent == 31)
                bits = sign | 0x7F800000u | (mantissa << 13);
            else
                bits = sign | ((exponent + 112) << 23) | (mantissa << 13);
            float value = 0.0f;
            std::memcpy(&value, &bits, sizeof(value));
            return value;
        }

        // A texel as stored: UNORM channels 0..1, floats as they are, depth in x.
        bool DecodeTexel(rhi::Format format, const uint8_t* texel, float out[4])
        {
            out[0] = out[1] = out[2] = 0.0f;
            out[3] = 1.0f;
            switch (format)
            {
            case rhi::Format::RGBA8Unorm: case rhi::Format::RGBA8Srgb:
                for (int i = 0; i < 4; ++i)
                    out[i] = texel[i] / 255.0f;
                return true;
            case rhi::Format::BGRA8Unorm: case rhi::Format::BGRA8Srgb:
                out[0] = texel[2] / 255.0f;
                out[1] = texel[1] / 255.0f;
                out[2] = texel[0] / 255.0f;
                out[3] = texel[3] / 255.0f;
                return true;
            case rhi::Format::RGBA16Float:
                for (int i = 0; i < 4; ++i)
                {
                    uint16_t half = 0;
                    std::memcpy(&half, texel + i * 2, sizeof(half));
                    out[i] = HalfToFloat(half);
                }
                return true;
            case rhi::Format::D32Float:
                std::memcpy(out, texel, sizeof(float));
                return true;
            case rhi::Format::R32G32Float:
                std::memcpy(out, texel, 2 * sizeof(float));
                return true;
            case rhi::Format::R32G32B32Float:
                std::memcpy(out, texel, 3 * sizeof(float));
                return true;
            case rhi::Format::R32G32B32A32Float:
                std::memcpy(out, texel, 4 * sizeof(float));
                return true;
            default:
                return false;
            }
        }

        struct InspectConstants
        {
            uint32_t Inputs[4];
            float Range[4];
            float Mask[4];
        };
    }

    void RendererCore::SetFrameInspect(const FrameInspectDesc* desc)
    {
        if (!desc || desc->Size < sizeof(FrameInspectDesc))
            return;
        if (desc->Resource == UINT32_MAX)
        {
            ReleaseInspect();
            return;
        }
        if (desc->Resource != _inspect.Desc.Resource || std::strncmp(desc->Name, _inspect.Desc.Name, sizeof(desc->Name)) != 0)
            _inspect.StatsFrame = 0;
        _inspect.Desc = *desc;
        _inspect.Desc.Name[sizeof(_inspect.Desc.Name) - 1] = '\0';
        _inspect.Asked = (std::max)(_renderedFrames, static_cast<uint64_t>(1));
        if ((desc->Flags & static_cast<uint32_t>(FrameInspectFlags::Stats)) != 0)
            _inspect.StatsWanted = true;
    }

    bool RendererCore::GetFrameInspect(FrameInspectInfo* info)
    {
        if (!info || info->Size < sizeof(FrameInspectInfo))
            return false;
        *info = {};
        info->Size = sizeof(FrameInspectInfo);
        info->State = static_cast<uint32_t>(_inspect.State);
        info->Texture = _inspect.State == FrameInspectState::Showing ? _inspect.TextureId : 0;
        info->Width = _inspect.Width;
        info->Height = _inspect.Height;
        info->Format = static_cast<uint32_t>(_inspect.SourceFormat);
        if (const rg::ReadbackStore::Result* probe = _readbacks->Latest(InspectProbeKey))
        {
            if (!probe->Data.empty() && DecodeTexel(probe->Format, probe->Data.data(), info->Probe))
            {
                info->ProbeValid = 1;
                info->ProbeX = probe->X;
                info->ProbeY = probe->Y;
            }
        }
        if (const rg::ReadbackStore::Result* stats = _readbacks->Latest(InspectStatsKey); stats && stats->Frame != _inspect.StatsFrame)
        {
            const uint32_t texel = rhi::TexelBytes(stats->Format);
            const size_t count = texel ? stats->Data.size() / texel : 0;
            for (int c = 0; c < 4; ++c)
            {
                _inspect.Min[c] = count ? (std::numeric_limits<float>::max)() : 0.0f;
                _inspect.Max[c] = count ? -(std::numeric_limits<float>::max)() : 0.0f;
            }
            float value[4];
            for (size_t i = 0; i < count; ++i)
                if (DecodeTexel(stats->Format, stats->Data.data() + i * texel, value))
                    for (int c = 0; c < 4; ++c)
                        if (std::isfinite(value[c]))
                        {
                            _inspect.Min[c] = (std::min)(_inspect.Min[c], value[c]);
                            _inspect.Max[c] = (std::max)(_inspect.Max[c], value[c]);
                        }
            _inspect.StatsFrame = stats->Frame;
        }
        if (_inspect.StatsFrame != 0)
        {
            std::memcpy(info->Min, _inspect.Min, sizeof(info->Min));
            std::memcpy(info->Max, _inspect.Max, sizeof(info->Max));
            info->StatsFrame = _inspect.StatsFrame;
        }
        return _inspect.State != FrameInspectState::None;
    }

    void RendererCore::ReleaseInspect()
    {
        if (_inspect.Texture)
            _device->DestroyTexture(_inspect.Texture);
        if (_inspect.TextureId != 0)
        {
            _resources.Textures[static_cast<size_t>(_inspect.TextureId - 1)] = {};
            _freeTextureSlots.push_back(static_cast<uint32_t>(_inspect.TextureId - 1));
        }
        _inspect = {};
        _inspect.Desc.Resource = UINT32_MAX;
    }

    bool RendererCore::AddInspectPasses(rg::RenderGraph& graph)
    {
        if (_inspect.Asked == 0 || _inspect.Desc.Resource == UINT32_MAX || _renderedFrames >= _inspect.Asked + SnapshotKeepFrames
            || !_resources.InspectPipeline)
            return false;
        const rg::CompiledGraph& compiled = graph.Compiled();
        const auto& passes = graph.Passes();
        const auto& textures = graph.TextureResources();
        const auto& buffers = graph.BufferResources();
        std::vector<bool> seenTexture(textures.size(), false);
        std::vector<bool> seenBuffer(buffers.size(), false);
        uint32_t entry = 0;
        uint32_t found = UINT32_MAX;
        bool isBuffer = false;
        for (size_t o = 0; o < compiled.Order.size() && found == UINT32_MAX; ++o)
        {
            const rg::Pass& pass = passes[compiled.Order[o]];
            for (const rg::TextureUse& use : pass.Textures)
                if (!seenTexture[use.Resource])
                {
                    seenTexture[use.Resource] = true;
                    if (entry++ == _inspect.Desc.Resource)
                        found = use.Resource;
                }
            for (const rg::BufferUse& use : pass.Buffers)
                if (found == UINT32_MAX && !seenBuffer[use.Resource])
                {
                    seenBuffer[use.Resource] = true;
                    if (entry++ == _inspect.Desc.Resource)
                    {
                        found = use.Resource;
                        isBuffer = true;
                    }
                }
        }
        if (found == UINT32_MAX || (isBuffer ? buffers[found].Name : textures[found].Name) != _inspect.Desc.Name)
        {
            _inspect.State = FrameInspectState::NotFound;
            return false;
        }
        const rg::TextureResource* source = isBuffer ? nullptr : &textures[found];
        if (!source || source->Surface || source->Width == 0 || source->Height == 0)
        {
            _inspect.State = FrameInspectState::Unsupported;
            return false;
        }

        const uint32_t width = (std::min)(source->Width, 8192u);
        const uint32_t height = (std::min)(source->Height, 8192u);
        if (!_inspect.Texture || _inspect.Width != width || _inspect.Height != height)
        {
            if (_inspect.Texture)
                _device->DestroyTexture(_inspect.Texture);
            rhi::TextureDesc desc;
            desc.Width = width;
            desc.Height = height;
            desc.Format = RenderResources::ViewColorFormat;
            desc.TargetFormat = RenderResources::ViewTargetFormat;
            desc.Usage = rhi::TextureUsage::Sampled | rhi::TextureUsage::ColorTarget;
            desc.DebugName = "Frame Inspect";
            _inspect.Texture = _device->CreateTexture(desc);
            _inspect.Width = _inspect.Texture ? width : 0;
            _inspect.Height = _inspect.Texture ? height : 0;
            if (_inspect.TextureId == 0 && _inspect.Texture && !_freeTextureSlots.empty())
            {
                _inspect.TextureId = static_cast<uint64_t>(_freeTextureSlots.back()) + 1;
                _freeTextureSlots.pop_back();
            }
            if (!_inspect.Texture || _inspect.TextureId == 0)
            {
                _inspect.State = FrameInspectState::Unsupported;
                return false;
            }
            RenderTextureSlot& slot = _resources.Textures[static_cast<size_t>(_inspect.TextureId - 1)];
            slot.Texture = _inspect.Texture;
            slot.Width = static_cast<int32_t>(width);
            slot.Height = static_cast<int32_t>(height);
            slot.Sampled = true;
            _inspect.State = FrameInspectState::None;
        }
        _inspect.SourceFormat = source->Info.Format;

        const rg::RenderGraph::Checkpoint checkpoint = graph.Save();
        const rg::TextureRef sourceRef{ found, source->LatestVersion };
        const rg::TextureRef target = graph.ImportTexture("Frame Inspect", _inspect.Texture, width, height, RenderResources::ViewColorFormat,
            _inspect.State == FrameInspectState::None ? rhi::TextureState::Undefined : rhi::TextureState::ShaderRead, rhi::TextureState::ShaderRead);
        rg::PassBuilder pass = graph.AddPass("Frame Inspect");
        pass.SetGroup("Frame Inspect");
        pass.Read(sourceRef);
        pass.WriteColor(target, rhi::LoadOp::DontCare);
        InspectConstants constants = {};
        constants.Range[0] = _inspect.Desc.RangeMin;
        constants.Range[1] = _inspect.Desc.RangeMax;
        const uint32_t channels = _inspect.Desc.Channels & 0xFu;
        for (int c = 0; c < 4; ++c)
            constants.Mask[c] = channels == 0 ? (c < 3 ? 1.0f : 0.0f) : ((channels >> c) & 1u ? 1.0f : 0.0f);
        const rhi::PipelineHandle pipeline = _resources.InspectPipeline;
        pass.SetExecute([pipeline, sourceRef, constants](rg::PassContext& context) mutable {
            constants.Inputs[0] = context.BindlessIndex(sourceRef) | RenderResources::LinearInputBit;
            rhi::CommandList& commands = context.Commands();
            commands.BindPipeline(pipeline);
            commands.PushConstants(&constants, sizeof(constants));
            commands.Draw(3);
        });
        if (rhi::TexelBytes(source->Info.Format) != 0)
        {
            if ((_inspect.Desc.Flags & static_cast<uint32_t>(FrameInspectFlags::Probe)) != 0)
                _readbacks->Request(graph, InspectProbeKey, sourceRef, source->Info.Format, source->Width, source->Height, _inspect.Desc.ProbeX,
                    _inspect.Desc.ProbeY, 1, 1, "Frame Inspect Probe");
            if (_inspect.StatsWanted && !_readbacks->Pending(InspectStatsKey))
            {
                _inspect.StatsWanted = false;
                _readbacks->Request(graph, InspectStatsKey, sourceRef, source->Info.Format, source->Width, source->Height, 0, 0, source->Width,
                    source->Height, "Frame Inspect Stats");
            }
        }
        if (graph.Compile())
            return true;
        if (!_reportedGraphError)
        {
            _reportedGraphError = true;
            xg::Log(xg::MessageType::Error, "[RenderGraph] the resource viewer's passes failed to compile:\n%s", graph.Dump().c_str());
        }
        graph.Restore(checkpoint);
        graph.Compile();
        _inspect.State = FrameInspectState::Unsupported;
        return false;
    }

    bool RendererCore::GetFrameSnapshot(FrameSnapshotInfo* info, FramePassInfo* passes, uint32_t passCapacity, FrameResourceInfo* resources,
        uint32_t resourceCapacity, FrameAccessInfo* accesses, uint32_t accessCapacity)
    {
        _snapshotAsked = (std::max)(_renderedFrames, static_cast<uint64_t>(1));
        if (!info || info->Size < sizeof(uint32_t) || !_snapshotReady || _renderedFrames > _snapshot.Info.Frame + SnapshotKeepFrames)
            return false;
        const uint32_t size = (std::min)(info->Size, static_cast<uint32_t>(sizeof(FrameSnapshotInfo)));
        std::memcpy(reinterpret_cast<uint8_t*>(info) + sizeof(uint32_t), reinterpret_cast<const uint8_t*>(&_snapshot.Info) + sizeof(uint32_t), size - sizeof(uint32_t));
        if (passes)
            std::memcpy(passes, _snapshot.Passes.data(), (std::min)(static_cast<size_t>(passCapacity), _snapshot.Passes.size()) * sizeof(FramePassInfo));
        if (resources)
            std::memcpy(resources, _snapshot.Resources.data(), (std::min)(static_cast<size_t>(resourceCapacity), _snapshot.Resources.size()) * sizeof(FrameResourceInfo));
        if (accesses)
            std::memcpy(accesses, _snapshot.Accesses.data(), (std::min)(static_cast<size_t>(accessCapacity), _snapshot.Accesses.size()) * sizeof(FrameAccessInfo));
        return true;
    }

    bool RendererCore::GetRenderStats(RenderStats* stats) const
    {
        if (!stats || stats->Size < sizeof(uint32_t) || _renderedFrames == 0)
            return false;
        const uint32_t size = (std::min)(stats->Size, static_cast<uint32_t>(sizeof(RenderStats)));
        std::memcpy(reinterpret_cast<uint8_t*>(stats) + sizeof(uint32_t), reinterpret_cast<const uint8_t*>(&_lastStats) + sizeof(uint32_t), size - sizeof(uint32_t));
        return true;
    }

    void RendererCore::SubmitDebugDraw(const DebugLine* lines, uint32_t count)
    {
        if (lines && count)
            _resources.DebugLines.assign(lines, lines + count);
        else
            _resources.DebugLines.clear();
    }

    void RendererCore::LogFrameStats(double cpuMs)
    {
        if (!_statsEnabled)
            return;
        ++_statsFrames;
        _statsCpuMs += cpuMs;
        _statsWaitMs += _device->LastFrameWaitMs();
        _statsGpuMs += _lastGpuMs;
        _statsRecordMs += _mainExecute.RecordMs;
        if (_statsFrames % 120 != 0)
            return;
        const rg::ExecuteStats& stats = _executor->LastStats();
        uint32_t drawn = 0;
        uint32_t culled = 0;
        for (const RenderViewState& view : _resources.Views)
        {
            drawn += view.Drawn;
            culled += view.Culled;
            xg::Log(xg::MessageType::Info, "[Render] view %llu (%s, %ux%u): %u draws, %u culled (%u hidden behind others), %u draw calls for %u meshes, %u lists culled on the GPU, by meshlet %u of %u triangles", static_cast<unsigned long long>(view.Id),
                view.Target ? (view.Active ? "render texture" : "render texture, skipped") : view.Active ? rg::NameOf(KindOf(view)) : "unchanged", view.Width, view.Height, view.Drawn, view.Culled, view.Occluded,
                view.DrawCalls, view.DrawInstances, view.GpuCulledLists, view.MeshletTrianglesDrawn, view.MeshletTriangles);
        }
        xg::Log(xg::MessageType::Info, "[Render] %s frame %llu: CPU %.2f ms, GPU %.2f ms, frame wait %.2f ms (average of 120), %u frames in flight; graph %u passes, %u render passes, %u barriers, %u pooled; %u draws, %u culled",
            _name, static_cast<unsigned long long>(_statsFrames), _statsCpuMs / 120.0, _statsGpuMs / 120.0, _statsWaitMs / 120.0, rhi::FramesInFlight,
            stats.Passes, stats.RenderPasses, stats.Barriers, _executor->PoolSize(), drawn, culled);
        if (_resources.LightShadowTiles != 0)
            xg::Log(xg::MessageType::Info, "[Render] light shadows: %u tile(s), %u drawn", _resources.LightShadowTiles, _resources.LightShadowTilesDrawn);
        if (_resources.SunShadowCascades != 0)
            xg::Log(xg::MessageType::Info, "[Render] sun shadows: %u cascade(s), %u drawn, %llu texels", _resources.SunShadowCascades, _resources.SunShadowCascadesDrawn,
                static_cast<unsigned long long>(_resources.SunShadowTexelsDrawn));
        constexpr double MB = 1024.0 * 1024.0;
        xg::Log(xg::MessageType::Info, "[RenderGraph] compile cache %llu hit(s), %llu miss(es), %zu cached; layouts %llu hit(s), %llu miss(es), %u cached; %u placed texture(s) in %.1f MB (%.1f MB one by one, %.1f MB placed)",
            static_cast<unsigned long long>(_main.Graph.CacheHits()), static_cast<unsigned long long>(_main.Graph.CacheMisses()), _main.Graph.CachedCount(),
            static_cast<unsigned long long>(_executor->LayoutHits()), static_cast<unsigned long long>(_executor->LayoutMisses()), _executor->LayoutCount(),
            _executor->PlacedCount(), _executor->HeapBytes() / MB, stats.TransientBytes / MB, stats.PlacedBytes / MB);
        xg::Log(xg::MessageType::Info, "[RenderGraph] main window recorded in %u chunk(s) on %u thread(s), %u main-thread pass(es) encoded, %.2f ms (average of 120)",
            _mainExecute.Chunks, _mainExecute.Threads, _mainExecute.EncodedPasses, _statsRecordMs / 120.0);
        _statsCpuMs = 0.0;
        _statsWaitMs = 0.0;
        _statsGpuMs = 0.0;
        _statsRecordMs = 0.0;
    }

    void RendererCore::LogTransientHeaps()
    {
        const uint64_t heapBytes = _executor->HeapBytes();
        if (heapBytes == _loggedHeapBytes)
            return;
        _loggedHeapBytes = heapBytes;
        const rg::ExecuteStats& stats = _executor->LastStats();
        constexpr double MB = 1024.0 * 1024.0;
        xg::Log(xg::MessageType::Info, "[RenderGraph] transient heaps %.1f MB in %u heap(s); main window: %u texture(s), %.1f MB one by one, %.1f MB placed (%.1f MB saved)",
            heapBytes / MB, _executor->HeapCount(), stats.TransientsPlaced, stats.TransientBytes / MB, stats.PlacedBytes / MB,
            (stats.TransientBytes > stats.PlacedBytes ? stats.TransientBytes - stats.PlacedBytes : 0) / MB);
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

    bool RendererCore::ResolveViewCamera(RenderViewState& view) const
    {
        view.Camera = view.OwnCamera;
        view.OrthographicSize = view.OwnOrthographicSize;
        view.CameraNoClear = false;
        view.CameraSky = false;
        view.UIOnly = false;
        if (!view.Target && !HasFlag(view.Flags, RenderViewFlags::UseMainCamera))
            return true;
        const SceneCamera* main = nullptr;
        for (const SceneCamera& camera : _resources.Cameras)
        {
            const bool match = view.Target ? view.CameraActor != 0 && camera.Actor == view.CameraActor
                : (static_cast<uint32_t>(camera.Flags) & static_cast<uint32_t>(SceneCameraFlags::Main)) != 0;
            if (match)
            {
                main = &camera;
                break;
            }
        }
        if (!main)
        {
            view.UIOnly = view.Target && view.UI.Version != 0;
            return !view.Target || view.UIOnly;
        }
        const float aspect = view.Height > 0 ? static_cast<float>(view.Width) / static_cast<float>(view.Height) : 1.0f;
        float fovY = main->FieldOfView;
        if (main->FovAxis == 1 && aspect > 0.0f)
            fovY = 2.0f * std::atan(std::tan(fovY * 0.5f) / aspect);
        view.Camera.Eye = Vec3(main->Eye[0], main->Eye[1], main->Eye[2]);
        view.Camera.Target = Vec3(main->Target[0], main->Target[1], main->Target[2]);
        view.Camera.Up = Vec3(main->Up[0], main->Up[1], main->Up[2]);
        view.Camera.FovY = fovY;
        view.Camera.NearZ = main->NearZ;
        view.Camera.FarZ = main->FarZ;
        view.Camera.ClearColor = Color(main->ClearColor[0], main->ClearColor[1], main->ClearColor[2], main->ClearColor[3]);
        view.Camera.IgnoredLayers = main->IgnoredLayers;
        view.OrthographicSize = main->OrthographicSize;
        view.CameraNoClear = (static_cast<uint32_t>(main->Flags) & static_cast<uint32_t>(SceneCameraFlags::NoClear)) != 0;
        view.CameraSky = (static_cast<uint32_t>(main->Flags) & static_cast<uint32_t>(SceneCameraFlags::Sky)) != 0;
        return true;
    }

    bool RendererCore::ResolveView(RenderViewState& view) const
    {
        const bool shown = ResolveViewCamera(view);
        const RenderWorld& world = view.World < _resources.Worlds.size() && _resources.Worlds[view.World].Alive ? _resources.Worlds[view.World] : _resources.Worlds[0];
        const rg::ViewKind kind = KindOf(view);
        const Color& clear = view.Camera.ClearColor;
        ViewEnvironmentInput input = InputOf(world, _tonemaps[static_cast<uint32_t>(kind)]);
        input.ClearColor[0] = clear.r;
        input.ClearColor[1] = clear.g;
        input.ClearColor[2] = clear.b;
        input.ClearColor[3] = clear.a;
        const float eye[3] = { view.Camera.Eye.x, view.Camera.Eye.y, view.Camera.Eye.z };
        const bool moods = view.World == 0 && (kind == rg::ViewKind::Scene || kind == rg::ViewKind::Game);
        view.Environment = _external.EnvironmentAt(input, !moods ? nullptr : HasFlag(view.Flags, RenderViewFlags::NoMoodZones) ? NoMoodZonesPosition : eye);
        return shown;
    }

    bool RendererCore::KeepsPicture(RenderViewState& view)
    {
        // Frames drawn after a change, for what arrives a frame later.
        constexpr uint32_t SettleFrames = 2;
        // Without a GPU only: there a picture is expensive. Effects that build on earlier frames, views that add to their
        // picture, and views being inspected need every frame.
        const bool inspected = _snapshotAsked != 0 && _renderedFrames < _snapshotAsked + SnapshotKeepFrames;
        if (!_device->GetCapabilities().Software || !HasFlag(view.Flags, RenderViewFlags::KeepUnchanged) || HasFlag(view.Flags, RenderViewFlags::NoClear)
            || inspected || _inspect.Texture || _history->Count() > 0 || _eyeAdaptation->Count() > 0 || view.DebugFlags != RenderViewDebugFlags::None || view.DebugMode != RenderViewDebugMode::None
            || !ResolveViewCamera(view) || view.CameraNoClear)
        {
            view.SettleFrames = SettleFrames;
            return false;
        }
        const uint64_t fingerprint = ViewFingerprint(view, _resources, _resourceVersion + _external.Version());
        if (!view.EverRendered || fingerprint != view.Fingerprint)
            view.SettleFrames = SettleFrames;
        else if (view.SettleFrames > 0)
            --view.SettleFrames;
        view.Fingerprint = fingerprint;
        return view.EverRendered && view.SettleFrames == 0;
    }

    void RendererCore::PlanRenderTargets()
    {
        _targetsRendered = 0;
        _targetsSkipped = 0;
        bool anyTarget = false;
        for (RenderViewState& view : _resources.Views)
        {
            view.ReadTargets.clear();
            view.Active = !view.Target && !KeepsPicture(view);
            anyTarget = anyTarget || view.Target;
        }
        if (!anyTarget)
            return;

        auto isTarget = [this](uint64_t id) {
            const RenderViewState* view = _resources.FindView(id);
            return view && view->Target;
        };
        auto addReads = [&](RenderViewState& view, uint64_t materialId) {
            const RenderMaterial* material = _resources.FindMaterial(materialId);
            if (!material)
                return;
            for (uint64_t texture : material->Textures)
                if (texture != 0 && texture != view.Id && isTarget(texture)
                    && std::find(view.ReadTargets.begin(), view.ReadTargets.end(), texture) == view.ReadTargets.end())
                    view.ReadTargets.push_back(texture);
        };
        for (RenderViewState& view : _resources.Views)
        {
            if (view.World != 0 || !HasFlag(view.Flags, RenderViewFlags::HideSceneDraws))
            {
                const bool hideHidden = HasFlag(view.Flags, RenderViewFlags::HideEditorHidden);
                const RenderWorld& world = _resources.WorldOf(view);
                const bool binned = world.Instances.Binned() && world.Changes.Slots.empty() && !world.Changes.All;
                for (size_t b = 0; binned && b < world.Instances.Bins().size(); ++b)
                    if (const rg::InstanceBin& bin = world.Instances.Bins()[b]; bin.Material != 0 && bin.Count > (hideHidden ? bin.Hidden : 0u))
                        addReads(view, bin.Material);
                for (size_t i = 0; !binned && i < world.Draws.size(); ++i)
                    if (const SceneDraw& draw = world.Draws[i]; draw.Material != 0 && !rg::DrawFilter{ hideHidden, view.Camera.IgnoredLayers }.Skips(rg::InstanceFlagsOf(draw)))
                        addReads(view, draw.Material);
            }
            for (const SceneDraw& draw : view.MaterialDraws)
                addReads(view, draw.Material);
            if (view.World == 0 && !HasFlag(view.Flags, RenderViewFlags::HideSceneDraws))
                for (const UISurfaceInScene& surface : _resources.UISurfaces)
                    for (uint64_t texture : surface.List.Textures)
                        if (texture != view.Id && isTarget(texture) && std::find(view.ReadTargets.begin(), view.ReadTargets.end(), texture) == view.ReadTargets.end())
                            view.ReadTargets.push_back(texture);
            for (uint64_t texture : view.UI.Textures)
                if (texture != view.Id && isTarget(texture) && std::find(view.ReadTargets.begin(), view.ReadTargets.end(), texture) == view.ReadTargets.end())
                    view.ReadTargets.push_back(texture);
        }

        auto draws = [&](const RenderViewState& view) {
            for (const SceneCamera& camera : _resources.Cameras)
                if (view.CameraActor != 0 && camera.Actor == view.CameraActor)
                    return true;
            return view.UI.Version != 0 && (view.UI.Version != view.RenderedUI || std::any_of(view.UI.Textures.begin(), view.UI.Textures.end(), isTarget));
        };
        auto shows = [](const UISurfaceState& surface, uint64_t id) {
            for (const UIDrawCommand& command : surface.Commands)
                if (command.TextureId == id)
                    return true;
            return false;
        };
        for (RenderViewState& view : _resources.Views)
        {
            if (!view.Target || !draws(view))
                continue;
            bool shown = shows(_main, view.Id);
            for (const auto& surface : _surfaces)
                shown = shown || shows(*surface, view.Id);
            view.Active = shown || view.Update == RenderTextureUpdate::EveryFrame || (view.Update == RenderTextureUpdate::Once && !view.EverRendered);
        }
        for (bool changed = true; changed;)
        {
            changed = false;
            for (const RenderViewState& reader : _resources.Views)
            {
                if (!reader.Active)
                    continue;
                for (uint64_t id : reader.ReadTargets)
                {
                    RenderViewState* target = _resources.FindView(id);
                    if (target && !target->Active && draws(*target))
                    {
                        target->Active = true;
                        changed = true;
                    }
                }
            }
        }
        for (const RenderViewState& view : _resources.Views)
            if (view.Target)
                ++(view.Active ? _targetsRendered : _targetsSkipped);
    }

    void RendererCore::SetupView(size_t index, rg::RenderGraph& graph, FrameData& frame)
    {
        RenderViewState& view = _resources.Views[index];
        view.Drawn = 0;
        view.Culled = 0;
        view.DrawCalls = 0;
        view.DrawInstances = 0;
        view.GpuCulledLists = 0;
        view.GpuTested = 0;
        view.Occluded = 0;
        view.MeshletTriangles = 0;
        view.MeshletTrianglesDrawn = 0;
        if (!view.Active || !ResolveView(view))
            return;
        UpdateHistory(view);
        view.EverRendered = true;
        rg::Blackboard& board = _viewBoards[index];
        board.Clear();
        ViewData& data = board.Add<ViewData>();
        data.View = &view;
        data.Kind = KindOf(view);
        ViewProjectionLH(view.Camera, static_cast<float>(view.Width) / static_cast<float>(view.Height), view.OrthographicSize, data.ViewProjection);
        std::memcpy(data.SteadyViewProjection, data.ViewProjection, sizeof(data.ViewProjection));
        ViewHistory& history = view.History;
        std::memcpy(data.LastViewProjection, history.Frames > 0 ? history.LastViewProjection : data.ViewProjection, sizeof(data.ViewProjection));
        std::memcpy(history.LastViewProjection, data.ViewProjection, sizeof(data.ViewProjection));
        std::snprintf(data.Group, sizeof(data.Group), view.Target ? "Render Texture %llu (%ux%u)" : "Render View %llu (%ux%u)",
            static_cast<unsigned long long>(view.Id), view.Width, view.Height);
        rg::ViewSetup viewSetup{ graph, _frameBoard, board, data.Kind };
        view.RenderedUI = view.UI.Version;
        const bool goesOn = view.Temporal && history.Frames > 0;
        view.Temporal = !view.UIOnly && WantsTemporalAntiAliasing(_resources, view, data.Kind);
        if (view.Temporal)
        {
            const uint64_t picture = ViewFingerprint(view, _resources, _resourceVersion + _external.Version(), true);
            history.TemporalFrames = goesOn ? history.TemporalFrames + 1 : 0;
            history.StillFrames = goesOn && picture == history.Picture ? history.StillFrames + 1 : 0;
            history.Picture = picture;
            PlanTemporalAntiAliasing(data, view.ReadTargets.empty() && !_external.RunsModules(XG_RenderGapBeforeLighting, viewSetup)
                && !_external.RunsModules(XG_RenderGapAfterOpaque, viewSetup));
        }
        (view.UIOnly ? _screens : _viewBases[static_cast<size_t>(data.Kind)] == 1 ? _deferred : _pipeline).SetupView(viewSetup);
        if (const ViewResources* targets = board.Find<ViewResources>())
            frame.ViewColors.emplace_back(view.Id, targets->Color);
    }

    void RendererCore::UpdateHistory(RenderViewState& view)
    {
        ViewHistory& history = view.History;
        const char* reason = nullptr;
        // Zooming changes these a little every frame; the last frame's matrix covers that.
        const auto jumped = [](float last, float now) { return (last > 0.0f) != (now > 0.0f) || (std::max)(last, now) > 1.25f * (std::min)(last, now); };
        if (!history.Valid)
            reason = "created";
        else if (history.LastFrame + 1 != _renderedFrames)
            reason = "frames left out";
        else if (history.LastWidth != view.Width || history.LastHeight != view.Height)
            reason = "resize";
        else if (jumped(history.LastOrthographicSize, view.OrthographicSize))
            reason = "projection change";
        else if (Distance(history.LastCamera.Eye, view.Camera.Eye) > 5.0f || Distance(history.LastCamera.Target, view.Camera.Target) > 5.0f
            || jumped(history.LastCamera.FovY, view.Camera.FovY))
            reason = "camera cut";
        if (reason)
        {
            history.Invalidate(reason);
            if (_dumpGraphs && history.Valid)
                xg::Log(xg::MessageType::Info, "[RenderGraph] view %llu history reset (%s)", static_cast<unsigned long long>(view.Id), reason);
        }
        history.Cut = reason && std::strcmp(reason, "camera cut") == 0;
        history.Frames = reason ? 0 : history.Frames + 1;
        history.Valid = true;
        history.LastFrame = _renderedFrames;
        history.LastCamera = view.Camera;
        history.LastWidth = view.Width;
        history.LastHeight = view.Height;
        history.LastOrthographicSize = view.OrthographicSize;
    }

    bool RendererCore::BuildAndExecute(UISurfaceState& surface, rhi::CommandList& commands, std::vector<rhi::CommandList*>& lists, rhi::Format format, uint32_t width,
        uint32_t height, bool withRenderViews)
    {
        rg::RenderGraph& graph = surface.Graph;
        graph.Reset(width, height);
        _frameBoard.Clear();
        FrameData& frame = _frameBoard.Add<FrameData>();
        frame.Surface = &surface;
        frame.SurfaceFormat = format;
        frame.Backbuffer = graph.ImportSurface(surface.Id == 0 ? "Main Window" : "Viewport Window", surface.Surface, width, height, format);

        frame.DrawsViews = withRenderViews && _resources.TexturedPipeline;
        if (frame.DrawsViews)
        {
            PlanRenderTargets();
            for (RenderViewState& view : _resources.Views)
                if (view.Active)
                    ResolveView(view);
        }

        rg::FrameSetup frameSetup{ graph, _frameBoard };
        _pipeline.SetupFrame(frameSetup, rg::FeatureScope::BeforeViews);
        if (frame.DrawsViews)
        {
            if (_viewBoards.size() < _resources.Views.size())
                _viewBoards.resize(_resources.Views.size());
            for (size_t i = 0; i < _resources.Views.size(); ++i)
                if (_resources.Views[i].Target)
                    SetupView(i, graph, frame);
            for (size_t i = 0; i < _resources.Views.size(); ++i)
                if (!_resources.Views[i].Target)
                    SetupView(i, graph, frame);
        }
        _pipeline.SetupFrame(frameSetup, rg::FeatureScope::AfterViews);

        if (!graph.Compile())
        {
            if (!_reportedGraphError)
            {
                _reportedGraphError = true;
                xg::Log(xg::MessageType::Error, "[RenderGraph] %s graph failed to compile:\n%s", surface.Id == 0 ? "main window" : "viewport window", graph.Dump().c_str());
            }
            return false;
        }
        if (_dumpGraphs && graph.FromCache())
            xg::Log(xg::MessageType::Info, "[RenderGraph] %s %llu reused a cached compile (hash 0x%016llx)", surface.Id == 0 ? "main window" : "viewport window",
                static_cast<unsigned long long>(surface.Id), static_cast<unsigned long long>(graph.Compiled().Hash));
        if (_dumpGraphs && graph.Recompiled())
            xg::Log(xg::MessageType::Info, "[RenderGraph] %s %llu recompiled (%s): %s", surface.Id == 0 ? "main window" : "viewport window",
                static_cast<unsigned long long>(surface.Id), graph.RecompileReason(), graph.Dump().c_str());
        const bool inspected = surface.Id == 0 && AddInspectPasses(graph);
        if (!_executor->Execute(graph, commands, lists))
            return false;
        if (inspected)
            _inspect.State = FrameInspectState::Showing;
        if (surface.Id == 0)
        {
            _mainExecute = _executor->LastStats();
            const std::vector<uint32_t>& slots = _executor->LastTimestamps();
            MainTimestamps& main = _mainTimestamps[_executor->LastTimestampFrame() % CaptureRing];
            main.DeviceFrame = _executor->LastTimestampFrame();
            main.First = slots.empty() ? UINT32_MAX : slots.front();
            main.Last = slots.empty() ? UINT32_MAX : slots.back();
            if (_snapshotAsked != 0 && _renderedFrames < _snapshotAsked + SnapshotKeepFrames)
                CaptureFrame(graph);
        }
        return true;
    }

    bool RendererCore::DrawSurface(UISurfaceState& surface, bool withRenderViews)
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
        std::vector<rhi::CommandList*> lists;
        if (!BuildAndExecute(surface, *commands, lists, format, width, height, withRenderViews))
            return false;
        return _device->Submit(lists.data(), static_cast<uint32_t>(lists.size()), surface.Surface);
    }

    void RendererCore::StoreDrawList(UISurfaceState& surface, const UIDrawList* list)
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
        _resources.ClearColor[0] = color.r;
        _resources.ClearColor[1] = color.g;
        _resources.ClearColor[2] = color.b;
        _resources.ClearColor[3] = color.a;
    }

    UISurfaceState* RendererCore::FindSurface(uint64_t id)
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
        auto surface = xgMakeUnique<UISurfaceState>();
        surface->Surface = _device->CreateSurface(window, true);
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
        if (UISurfaceState* target = FindSurface(surface))
        {
            StoreDrawList(*target, list);
            DrawSurface(*target, false);
        }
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
        _resources.Textures[slot] = { texture, width, height, false };
        return static_cast<uint64_t>(slot) + 1;
    }

    void RendererCore::UpdateUITexture(uint64_t id, int32_t x, int32_t y, int32_t width, int32_t height, const void* rgba, int32_t pitch)
    {
        RenderTextureSlot* texture = _resources.FindTexture(id);
        if (!texture || texture->Sampled || !rgba || width <= 0 || height <= 0 || _resources.FindView(id))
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
        RenderTextureSlot* texture = _resources.FindTexture(id);
        if (!texture || _resources.FindView(id))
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
        ++_resourceVersion;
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
        _resources.Textures[slot] = { texture, desc->Width, desc->Height, true };
        return static_cast<uint64_t>(slot) + 1;
    }

    void RendererCore::DestroyTexture(uint64_t id)
    {
        ++_resourceVersion;
        if (id == 0 || id == _resources.WhiteTexture)
            return;
        if (const RenderViewState* target = _resources.FindView(id); target && target->Target)
        {
            DestroyRenderView(id);
            return;
        }
        for (RenderViewState& view : _resources.Views)
            if (view.Texture == id)
                view.Texture = 0;
        DestroyUITexture(id);
    }

    uint64_t RendererCore::CreateMesh(const MeshDesc* desc)
    {
        return CreateMeshWithMeshlets(desc, nullptr);
    }

    bool RendererCore::CreateMeshlets(const MeshDesc& desc, const MeshletsDesc& meshlets, RenderMesh& mesh)
    {
        std::vector<uint8_t> data;
        uint32_t vertexOffset = 0;
        uint32_t triangleOffset = 0;
        if (!rg::PackMeshlets(desc, meshlets, data, vertexOffset, triangleOffset))
            return false;
        const uint64_t bytes = data.size();
        if (!CreateStaticBuffer(data.data(), bytes, rhi::BufferUsage::Storage, rhi::BufferState::ShaderRead, "Mesh Meshlets", mesh.Meshlets))
            return false;
        mesh.MeshletIndex = _device->BufferIndex(mesh.Meshlets);
        mesh.VertexIndex = _device->BufferIndex(mesh.Vertices);
        if (mesh.MeshletIndex == rhi::InvalidBindless || mesh.VertexIndex == rhi::InvalidBindless)
        {
            _device->DestroyBuffer(mesh.Meshlets);
            mesh.Meshlets = {};
            return false;
        }
        mesh.MeshletCount = meshlets.MeshletCount;
        mesh.MeshletVertexOffset = vertexOffset;
        mesh.MeshletTriangleOffset = triangleOffset;
        if (_statsEnabled)
            xg::Log(xg::MessageType::Info, "[Render] %s: a mesh of %d triangles has %u meshlets, %.1f KB on the GPU", _name, desc.IndexCount / 3,
                mesh.MeshletCount, static_cast<double>(bytes) / 1024.0);
        return true;
    }

    uint64_t RendererCore::CreateMeshWithMeshlets(const MeshDesc* desc, const MeshletsDesc* meshlets)
    {
        ++_resourceVersion;
        ++_resources.MeshVersion;
        if (_failed || !desc || !desc->Vertices || !desc->Indices || desc->VertexCount <= 0 || desc->IndexCount <= 0
            || desc->Stride != static_cast<int32_t>(sizeof(SceneLitVertex)))
            return 0;
        const uint64_t vertexBytes = static_cast<uint64_t>(desc->VertexCount) * static_cast<uint64_t>(desc->Stride);
        const uint64_t indexBytes = static_cast<uint64_t>(desc->IndexCount) * (desc->Format == IndexFormat::UInt32 ? 4u : 2u);
        const bool split = meshlets && _resources.MeshletMinTriangles != UINT64_MAX && meshlets->MeshletCount >= _resources.MeshletMinCount;
        RenderMesh mesh;
        if (!CreateStaticBuffer(desc->Vertices, vertexBytes, split ? rhi::BufferUsage::Vertex | rhi::BufferUsage::Storage : rhi::BufferUsage::Vertex,
                split ? rhi::BufferState::VertexShaderRead : rhi::BufferState::Vertex, "Mesh Vertices", mesh.Vertices)
            || !CreateStaticBuffer(desc->Indices, indexBytes, rhi::BufferUsage::Index, rhi::BufferState::Index, "Mesh Indices", mesh.Indices))
        {
            _device->DestroyBuffer(mesh.Vertices);
            _device->DestroyBuffer(mesh.Indices);
            return 0;
        }
        mesh.IndexCount = static_cast<uint32_t>(desc->IndexCount);
        mesh.Format = desc->Format;
        const SceneLitVertex* vertices = static_cast<const SceneLitVertex*>(desc->Vertices);
        for (int32_t i = 0; i < desc->VertexCount; ++i)
        {
            const float position[3] = { vertices[i].X, vertices[i].Y, vertices[i].Z };
            for (int axis = 0; axis < 3; ++axis)
            {
                mesh.BoundsMin[axis] = i == 0 ? position[axis] : (std::min)(mesh.BoundsMin[axis], position[axis]);
                mesh.BoundsMax[axis] = i == 0 ? position[axis] : (std::max)(mesh.BoundsMax[axis], position[axis]);
            }
        }
        mesh.HasBounds = true;
        if (split && !CreateMeshlets(*desc, *meshlets, mesh))
            xg::Log(xg::MessageType::Warning, "%s: a mesh's meshlets don't fit it or found no room; it is drawn whole", _name);
        return static_cast<uint64_t>(Store(_resources.Meshes, _freeMeshes, mesh)) + 1;
    }

    void RendererCore::DestroyMesh(uint64_t id)
    {
        ++_resourceVersion;
        ++_resources.MeshVersion;
        const RenderMesh* mesh = _resources.FindMesh(id);
        if (!mesh)
            return;
        _device->DestroyBuffer(mesh->Vertices);
        _device->DestroyBuffer(mesh->Indices);
        if (mesh->Meshlets)
            _device->DestroyBuffer(mesh->Meshlets);
        _resources.Meshes[static_cast<size_t>(id - 1)] = RenderMesh();
        _freeMeshes.push_back(static_cast<uint32_t>(id - 1));
    }

    uint64_t RendererCore::CreateShader(const ShaderDesc* desc)
    {
        if (!desc)
            return 0;
        SurfaceShaderDesc surface = {};
        surface.Size = sizeof(SurfaceShaderDesc);
        surface.Tags = ShaderPassTags::Default;
        surface.VS = desc->VS;
        surface.VSSize = desc->VSSize;
        surface.PS = desc->PS;
        surface.PSSize = desc->PSSize;
        return CreateSurfaceShader(&surface);
    }

    uint64_t RendererCore::CreateSurfaceShader(const SurfaceShaderDesc* desc)
    {
        ++_resourceVersion;
        ++_resources.CasterVersion;
        if (_failed || !_resources.LitPipeline || !desc || desc->Size < sizeof(uint32_t) * 2 + sizeof(void*) * 2 + sizeof(uint64_t) * 2)
            return 0;
        if (desc->Size >= offsetof(SurfaceShaderDesc, CSSize) + sizeof(uint64_t) && desc->Kind == static_cast<uint32_t>(SurfaceShaderKind::Compute))
        {
            if (!desc->CS || desc->CSSize == 0 || (GetShaderFormat() == ShaderFormat::SPIRV && desc->CSSize % 4 != 0))
                return 0;
            RenderShader pass;
            pass.Alive = true;
            pass.Tags = ShaderPassTags::None;
            rhi::ComputePipelineDesc compute;
            compute.CS = { desc->CS, desc->CSSize };
            compute.DebugName = "Compute Pass Shader";
            pass.Compute = _device->CreateComputePipeline(compute);
            if (!pass.Compute)
            {
                xg::Log(xg::MessageType::Error, "%s: a compute pass shader failed to create its pipeline; check that it follows compute.common.hlsli", _name);
                return 0;
            }
            _resources.Variants.Add(rg::PipelineSource::Compute);
            return static_cast<uint64_t>(Store(_resources.Shaders, _freeShaders, pass)) + 1;
        }
        if (!desc->VS || !desc->PS || desc->VSSize == 0 || desc->PSSize == 0)
            return 0;
        const bool spirv = GetShaderFormat() == ShaderFormat::SPIRV;
        if (spirv && (desc->VSSize % 4 != 0 || desc->PSSize % 4 != 0))
            return 0;
        if (desc->Size >= offsetof(SurfaceShaderDesc, Kind) + sizeof(uint32_t) && desc->Kind == static_cast<uint32_t>(SurfaceShaderKind::Fullscreen))
        {
            RenderShader pass;
            pass.Alive = true;
            pass.Tags = ShaderPassTags::None;
            pass.Fullscreen = true;
            pass.Forward = CreatePipeline(rg::PipelineSource::Pass, FullscreenPipeline({ desc->VS, desc->VSSize }, { desc->PS, desc->PSSize }, "Pass Shader"));
            pass.ForwardHdr = CreatePipeline(rg::PipelineSource::Pass, FullscreenPipeline({ desc->VS, desc->VSSize }, { desc->PS, desc->PSSize }, "Pass Shader (HDR)", true));
            if (!pass.Forward || !pass.ForwardHdr)
            {
                xg::Log(xg::MessageType::Error, "%s: a pass shader failed to create its pipeline; check that it follows pass.common.hlsli", _name);
                ReleaseShaderPipelines(pass);
                return 0;
            }
            return static_cast<uint64_t>(Store(_resources.Shaders, _freeShaders, pass)) + 1;
        }
        const bool hasShadowStage = desc->Size >= offsetof(SurfaceShaderDesc, Kind) && desc->ShadowVS && desc->ShadowVSSize > 0 && (!spirv || desc->ShadowVSSize % 4 == 0);
        const bool hasGBufferStage = desc->Size >= offsetof(SurfaceShaderDesc, GBufferPSSize) + sizeof(uint64_t) && desc->GBufferPS && desc->GBufferPSSize > 0
            && (!spirv || desc->GBufferPSSize % 4 == 0);
        RenderShader shader;
        shader.Alive = true;
        shader.Pending = true;
        shader.Ticket = _nextTicket++;
        shader.Tags = desc->Size >= sizeof(uint32_t) * 2 ? desc->Tags : ShaderPassTags::Default;
        const uint32_t slot = Store(_resources.Shaders, _freeShaders, shader);
        const uint64_t id = static_cast<uint64_t>(slot) + 1;

        auto copy = [](const void* code, uint64_t size) {
            const uint8_t* bytes = static_cast<const uint8_t*>(code);
            return std::vector<uint8_t>(bytes, bytes + size);
        };
        xgUniquePtr<PipelineJob> job = xgMakeUnique<PipelineJob>();
        job->Core = this;
        job->Slot = slot;
        job->Ticket = shader.Ticket;
        job->Tags = shader.Tags;
        job->VS = copy(desc->VS, desc->VSSize);
        job->PS = copy(desc->PS, desc->PSSize);
        if (hasShadowStage && HasFlag(shader.Tags, ShaderPassTags::ShadowCaster))
            job->ShadowVS = copy(desc->ShadowVS, desc->ShadowVSSize);
        if (hasGBufferStage)
            job->GBufferPS = copy(desc->GBufferPS, desc->GBufferPSSize);
        if (hasGBufferStage && _resources.MeshletMinTriangles != UINT64_MAX && HasFlag(shader.Tags, ShaderPassTags::Forward))
        {
            _resources.Shaders[slot].Code = xgMakeShared<SurfaceCode>();
            _resources.Shaders[slot].Code->PS = job->PS;
            _resources.Shaders[slot].Code->GBufferPS = job->GBufferPS;
        }
        _resources.Shaders[slot].EdgesCode = xgMakeShared<ForwardCode>();
        _resources.Shaders[slot].EdgesCode->VS = job->VS;
        _resources.Shaders[slot].EdgesCode->PS = job->PS;
        StartPipelineJob(std::move(job));
        if (!_resources.Shaders[slot].Pending && !_resources.Shaders[slot].Forward)
        {
            DestroyShader(id);
            return 0;
        }
        return id;
    }

    void RendererCore::DestroyShader(uint64_t id)
    {
        ++_resourceVersion;
        if (id == 0 || id > _resources.Shaders.size())
            return;
        RenderShader& shader = _resources.Shaders[static_cast<size_t>(id - 1)];
        if (!shader.Alive)
            return;
        ReleaseShaderPipelines(shader);
        shader = {};
        ++_resources.CasterVersion;
        _freeShaders.push_back(static_cast<uint32_t>(id - 1));
    }

    rhi::PipelineHandle RendererCore::CreatePipeline(rg::PipelineSource source, const rhi::GraphicsPipelineDesc& desc)
    {
        const rhi::PipelineHandle pipeline = _device->CreateGraphicsPipeline(desc);
        if (pipeline)
            _resources.Variants.Add(source);
        return pipeline;
    }

    void RendererCore::ReleaseShaderPipelines(RenderShader& shader)
    {
        auto release = [this](rhi::PipelineHandle& pipeline, rg::PipelineSource source) {
            if (!pipeline)
                return;
            _device->DestroyPipeline(pipeline);
            _resources.Variants.Remove(source);
            pipeline = {};
        };
        release(shader.Forward, shader.Fullscreen ? rg::PipelineSource::Pass : rg::PipelineSource::Surface);
        release(shader.ForwardHdr, rg::PipelineSource::Pass);
        release(shader.Compute, rg::PipelineSource::Compute);
        release(shader.Shadow, rg::PipelineSource::SurfaceShadow);
        release(shader.GBuffer, rg::PipelineSource::SurfaceGBuffer);
        release(shader.MeshletForward, rg::PipelineSource::Surface);
        release(shader.MeshletGBuffer, rg::PipelineSource::SurfaceGBuffer);
        release(shader.Edges, rg::PipelineSource::Surface);
    }

    void RendererCore::StartPipelineJob(xgUniquePtr<PipelineJob> job)
    {
        if (!_syncPipelines)
        {
            const JobDesc jobDesc = { &RendererCore::RunPipelineJob, job.get(), nullptr, 0, JobQueue::Worker, 0 };
            job->Handle = _jobs->Schedule(&jobDesc);
            if (job->Handle != 0)
            {
                _pipelineJobs.push_back(std::move(job));
                return;
            }
        }
        CompileSurface(*job);
        InstallPipelines(*job);
    }

    void RendererCore::RequestMeshletPipelines()
    {
        for (uint32_t slot = 0; slot < _resources.Shaders.size(); ++slot)
        {
            RenderShader& shader = _resources.Shaders[slot];
            if (!shader.MeshletWanted || shader.MeshletAsked || shader.Pending || !shader.Alive)
                continue;
            shader.MeshletAsked = true;
            const rhi::ShaderBytecode vertex = Bytecode(shaders::dxil::_surfaceMeshletVS, sizeof(shaders::dxil::_surfaceMeshletVS),
                shaders::spirv::_surfaceMeshletVS, sizeof(shaders::spirv::_surfaceMeshletVS));
            const uint8_t* code = static_cast<const uint8_t*>(vertex.Code);
            xgUniquePtr<PipelineJob> job = xgMakeUnique<PipelineJob>();
            job->Core = this;
            job->Slot = slot;
            job->Ticket = shader.Ticket;
            job->Tags = shader.Tags;
            job->VS.assign(code, code + vertex.Size);
            job->PS = shader.Code->PS;
            job->GBufferPS = shader.Code->GBufferPS;
            job->Meshlet = true;
            StartPipelineJob(std::move(job));
        }
    }

    void RendererCore::RequestEdgePipelines()
    {
        if (!_resources.LitEdgesPipeline || std::none_of(_resources.Views.begin(), _resources.Views.end(),
                [](const RenderViewState& view) { return view.DebugMode == RenderViewDebugMode::LitEdges; }))
            return;
        for (uint32_t slot = 0; slot < _resources.Shaders.size(); ++slot)
        {
            RenderShader& shader = _resources.Shaders[slot];
            if (shader.EdgesAsked || shader.Pending || !shader.Alive || !shader.Forward || !shader.EdgesCode)
                continue;
            shader.EdgesAsked = true;
            xgUniquePtr<PipelineJob> job = xgMakeUnique<PipelineJob>();
            job->Core = this;
            job->Slot = slot;
            job->Ticket = shader.Ticket;
            job->Tags = shader.Tags;
            job->VS = shader.EdgesCode->VS;
            job->PS = shader.EdgesCode->PS;
            job->Edges = true;
            StartPipelineJob(std::move(job));
        }
    }

    void RendererCore::InstallMeshletPipelines(PipelineJob& job, RenderShader& shader)
    {
        shader.MeshletForward = job.Forward;
        shader.MeshletGBuffer = job.GBuffer;
        if (job.Forward)
            _resources.Variants.Add(rg::PipelineSource::Surface);
        if (job.GBuffer)
            _resources.Variants.Add(rg::PipelineSource::SurfaceGBuffer);
        if (!job.Forward || !job.GBuffer)
            xg::Log(xg::MessageType::Warning, "%s: a surface shader's meshlet pipelines failed to create; its detailed meshes are drawn whole", _name);
    }

    void RendererCore::RunPipelineJob(void* user)
    {
        PipelineJob& job = *static_cast<PipelineJob*>(user);
        job.Core->CompileSurface(job);
        job.Done.store(true, std::memory_order_release);
    }

    void RendererCore::CompileSurface(PipelineJob& job)
    {
        const auto start = std::chrono::steady_clock::now();
        rhi::GraphicsPipelineDesc pipeline;
        pipeline.VS = { job.VS.data(), job.VS.size() };
        pipeline.PS = { job.PS.data(), job.PS.size() };
        if (!job.Meshlet)
        {
            pipeline.VertexStride = sizeof(SceneLitVertex);
            pipeline.Attributes = LitAttributes;
            pipeline.AttributeCount = 5;
        }
        pipeline.ColorFormat = RenderResources::SceneColorFormat;
        pipeline.DepthFormat = RenderResources::DepthFormat;
        pipeline.DepthTest = true;
        pipeline.DepthWrite = true;
        pipeline.Wireframe = job.Edges;
        pipeline.DebugName = job.Meshlet ? "Surface Shader (Meshlets)" : job.Edges ? "Surface Shader (Edges)" : "Surface Shader";
        job.Forward = _device->CreateGraphicsPipeline(pipeline);
        if (job.Forward && !job.ShadowVS.empty())
            job.Shadow = CreateShadowPipeline({ job.ShadowVS.data(), job.ShadowVS.size() }, "Surface Shadow Caster");
        if (job.Forward && !job.GBufferPS.empty())
        {
            rhi::GraphicsPipelineDesc gbuffer = pipeline;
            gbuffer.PS = { job.GBufferPS.data(), job.GBufferPS.size() };
            gbuffer.ExtraColorFormats[0] = RenderResources::GBufferAlbedoTarget;
            gbuffer.ExtraColorFormats[1] = RenderResources::GBufferNormalFormat;
            gbuffer.ExtraColorFormats[2] = RenderResources::GBufferMaterialFormat;
            gbuffer.DebugName = job.Meshlet ? "Surface G-Buffer (Meshlets)" : "Surface G-Buffer";
            job.GBuffer = _device->CreateGraphicsPipeline(gbuffer);
        }
        job.Ms = MillisecondsSince(start);
    }

    void RendererCore::InstallPipelines(PipelineJob& job)
    {
        _compileMs += job.Ms;
        ++_compiledPipelines;
        _quietFrames = 0;
        RenderShader* shader = job.Slot < _resources.Shaders.size() ? &_resources.Shaders[job.Slot] : nullptr;
        if (!shader || !shader->Alive || shader->Pending == (job.Meshlet || job.Edges) || shader->Ticket != job.Ticket)
        {
            for (rhi::PipelineHandle pipeline : { job.Forward, job.Shadow, job.GBuffer })
                if (pipeline)
                    _device->DestroyPipeline(pipeline);
            return;
        }
        ++_resourceVersion;
        if (job.Meshlet)
        {
            InstallMeshletPipelines(job, *shader);
            return;
        }
        if (job.Edges)
        {
            shader->Edges = job.Forward;
            if (job.Forward)
                _resources.Variants.Add(rg::PipelineSource::Surface);
            else
                xg::Log(xg::MessageType::Warning, "%s: a surface shader's edge pipeline failed to create; the lit edges view shows it with the built-in one", _name);
            return;
        }
        ++_resources.CasterVersion;
        shader->Pending = false;
        shader->Forward = job.Forward;
        shader->Shadow = job.Shadow;
        shader->GBuffer = job.GBuffer;
        if (!job.Forward)
        {
            xg::Log(xg::MessageType::Error, "%s: a surface shader failed to create its pipeline; check that it follows surface.common.hlsli", _name);
            return;
        }
        _resources.Variants.Add(rg::PipelineSource::Surface);
        if (job.Shadow)
            _resources.Variants.Add(rg::PipelineSource::SurfaceShadow);
        else if (!job.ShadowVS.empty())
            xg::Log(xg::MessageType::Warning, "%s: a surface shader's shadow caster failed to create; it casts with the built-in one", _name);
        if (job.GBuffer)
            _resources.Variants.Add(rg::PipelineSource::SurfaceGBuffer);
        else if (!job.GBufferPS.empty())
            xg::Log(xg::MessageType::Warning, "%s: a surface shader's G-buffer pipeline failed to create; it draws forward in deferred views", _name);
    }

    void RendererCore::CollectPipelines()
    {
        if (_pipelineJobs.empty())
            return;
        size_t kept = 0;
        uint32_t installed = 0;
        for (size_t i = 0; i < _pipelineJobs.size(); ++i)
        {
            PipelineJob& job = *_pipelineJobs[i];
            if (job.Done.load(std::memory_order_acquire))
            {
                InstallPipelines(job);
                ++installed;
                continue;
            }
            if (kept != i)
                _pipelineJobs[kept] = std::move(_pipelineJobs[i]);
            ++kept;
        }
        _pipelineJobs.resize(kept);
        if (installed > 0 && _pipelineJobs.empty() && _statsEnabled)
            xg::Log(xg::MessageType::Info, "[Render] %s: material pipelines compiled on workers: %u so far, %.1f ms of compile time", _name,
                _compiledPipelines, _compileMs);
    }

    void RendererCore::WaitPipelines()
    {
        for (const xgUniquePtr<PipelineJob>& job : _pipelineJobs)
            while (!job->Done.load(std::memory_order_acquire))
                std::this_thread::yield();
        CollectPipelines();
    }

    void RendererCore::WaitPreviewPipelines()
    {
        if (_pipelineJobs.empty())
            return;
        auto pending = [this](const std::vector<SceneDraw>& draws) {
            for (const SceneDraw& draw : draws)
            {
                const RenderMaterial* material = _resources.FindMaterial(draw.Material);
                if (material && _resources.ShaderPending(material->Shader))
                    return true;
            }
            return false;
        };
        for (const RenderViewState& view : _resources.Views)
        {
            if (KindOf(view) != rg::ViewKind::Preview)
                continue;
            const RenderWorld* world = view.World != 0 ? _resources.FindWorld(view.World) : nullptr;
            if (pending(view.MaterialDraws) || (world && pending(world->Draws)))
            {
                WaitPipelines();
                return;
            }
        }
    }

    void RendererCore::SetPipelineBudget(uint32_t budget)
    {
        if (budget == _resources.Variants.Budget())
            return;
        _resources.Variants.SetBudget(budget);
        if (_resources.Variants.TakeCrossing())
            LogPipelineVariants(xg::MessageType::Warning);
    }

    void RendererCore::LogPipelineVariants(xg::MessageType type)
    {
        const rg::PipelineVariants& variants = _resources.Variants;
        xg::Log(type, "[Render] %s: %u pipeline variants, over the budget of %u (surface %u, G-buffer %u, shadow %u, pass %u, compute %u, built-in %u)",
            _name, variants.Total(), variants.Budget(), variants.Count(rg::PipelineSource::Surface), variants.Count(rg::PipelineSource::SurfaceGBuffer),
            variants.Count(rg::PipelineSource::SurfaceShadow), variants.Count(rg::PipelineSource::Pass), variants.Count(rg::PipelineSource::Compute),
            variants.Count(rg::PipelineSource::BuiltIn));
    }

    void RendererCore::LoadPipelineCache()
    {
        const rhi::Capabilities& caps = _device->GetCapabilities();
        if (_cacheFolder.empty() || !caps.PipelineCache || !caps.PipelineCacheName[0])
            return;
        char value[16];
        if (xg::GetEnv("XG_RENDER_PIPELINE_CACHE", value, sizeof(value)) && value[0] == '0')
        {
            xg::Log(xg::MessageType::Info, "%s: pipeline cache off (XG_RENDER_PIPELINE_CACHE=0)", _name);
            return;
        }
        const std::u8string file8 = (Utf8Path(_cacheFolder) / (std::string(caps.PipelineCacheName) + ".xpc")).u8string();
        _pipelineCacheFile.assign(file8.begin(), file8.end());
        std::ifstream file(Utf8Path(_pipelineCacheFile), std::ios::binary);
        if (!file)
        {
            xg::Log(xg::MessageType::Info, "%s: no pipeline cache yet (%s)", _name, _pipelineCacheFile.c_str());
            return;
        }
        const std::vector<uint8_t> data((std::istreambuf_iterator<char>(file)), std::istreambuf_iterator<char>());
        const uint8_t* blob = nullptr;
        size_t blobSize = 0;
        if (!rg::UnpackPipelineCache(caps.PipelineCacheName, data.data(), data.size(), blob, blobSize))
        {
            xg::Log(xg::MessageType::Warning, "%s: the pipeline cache %s is damaged or from another version; starting an empty one", _name,
                _pipelineCacheFile.c_str());
            return;
        }
        _device->LoadPipelineCache(blob, blobSize);
        xg::Log(xg::MessageType::Info, "%s: pipeline cache loaded (%zu KB, %s)", _name, blobSize / 1024, _pipelineCacheFile.c_str());
    }

    void RendererCore::SavePipelineCache()
    {
        uint32_t hits = 0;
        uint32_t misses = 0;
        _device->PipelineCacheCounts(hits, misses);
        _quietFrames = 0;
        if (_pipelineCacheFile.empty() || misses == _savedCacheMisses)
            return;
        _savedCacheMisses = misses;
        std::vector<uint8_t> blob;
        if (!_device->SavePipelineCache(blob) || blob.empty())
            return;
        std::vector<uint8_t> data;
        rg::PackPipelineCache(_device->GetCapabilities().PipelineCacheName, blob, data);
        const std::filesystem::path path = Utf8Path(_pipelineCacheFile);
        std::filesystem::path temporary = path;
        temporary += ".tmp";
        std::error_code error;
        std::filesystem::create_directories(path.parent_path(), error);
        {
            std::ofstream file(temporary, std::ios::binary | std::ios::trunc);
            if (!file || !file.write(reinterpret_cast<const char*>(data.data()), static_cast<std::streamsize>(data.size())))
            {
                xg::Log(xg::MessageType::Warning, "%s: couldn't write the pipeline cache %s", _name, _pipelineCacheFile.c_str());
                return;
            }
        }
        std::filesystem::rename(temporary, path, error);
        if (error)
        {
            xg::Log(xg::MessageType::Warning, "%s: couldn't replace the pipeline cache %s (%s)", _name, _pipelineCacheFile.c_str(), error.message().c_str());
            std::filesystem::remove(temporary, error);
            return;
        }
        if (_statsEnabled)
            xg::Log(xg::MessageType::Info, "[Render] %s: pipeline cache saved (%zu KB, %u served from it, %u compiled)", _name, blob.size() / 1024, hits, misses);
    }

    uint64_t RendererCore::CreateMaterial(const MaterialDesc* desc)
    {
        ++_resourceVersion;
        ++_resources.CasterVersion;
        if (_failed || !desc)
            return 0;
        RenderMaterial material;
        material.Alive = true;
        material.Shader = desc->Shader;
        std::memcpy(material.Textures, desc->Textures, sizeof(material.Textures));
        std::memcpy(material.Params, desc->Params, sizeof(material.Params));
        return static_cast<uint64_t>(Store(_resources.Materials, _freeMaterials, material)) + 1;
    }

    bool RendererCore::UpdateMaterial(uint64_t id, const MaterialDesc* desc)
    {
        if (!_resources.FindMaterial(id) || !desc)
            return false;
        RenderMaterial& material = _resources.Materials[static_cast<size_t>(id - 1)];
        if (material.Shader == desc->Shader && std::memcmp(material.Textures, desc->Textures, sizeof(material.Textures)) == 0
            && std::memcmp(material.Params, desc->Params, sizeof(material.Params)) == 0)
            return true;
        ++_resourceVersion;
        _resources.CasterVersion += material.Shader != desc->Shader ? 1 : 0;
        material.Shader = desc->Shader;
        std::memcpy(material.Textures, desc->Textures, sizeof(material.Textures));
        std::memcpy(material.Params, desc->Params, sizeof(material.Params));
        return true;
    }

    void RendererCore::DestroyMaterial(uint64_t id)
    {
        ++_resourceVersion;
        ++_resources.CasterVersion;
        if (!_resources.FindMaterial(id))
            return;
        _resources.Materials[static_cast<size_t>(id - 1)] = RenderMaterial();
        _freeMaterials.push_back(static_cast<uint32_t>(id - 1));
    }

    void RendererCore::SetSceneDraws(const SceneDraw* draws, uint32_t count)
    {
        SetRenderWorldDraws(0, draws, count);
    }

    void RendererCore::UpdateSceneDraws(const uint32_t* slots, const SceneDraw* draws, uint32_t count, uint32_t total)
    {
        RenderWorld& world = _resources.MainWorld();
        bool changed = world.Draws.size() != total;
        world.Changes.All = world.Changes.All || total < world.Draws.size();
        if (changed)
            world.Draws.resize(total);
        for (uint32_t i = 0; slots && draws && i < count; ++i)
        {
            if (slots[i] >= total || std::memcmp(&world.Draws[slots[i]], &draws[i], sizeof(SceneDraw)) == 0)
                continue;
            world.Draws[slots[i]] = draws[i];
            world.Changes.Slots.push_back(slots[i]);
            if (draws[i].Mesh == 0)
                world.Changes.Emptied.push_back(slots[i]);
            changed = true;
        }
        if (changed)
            world.Changes.Version = _resources.NextDrawVersion();
    }

    void RendererCore::ReplaceDraws(std::vector<SceneDraw>& list, DrawChanges& changes, const SceneDraw* draws, uint32_t count)
    {
        if (!draws)
            count = 0;
        if (list.size() == count && (count == 0 || std::memcmp(list.data(), draws, count * sizeof(SceneDraw)) == 0))
            return;
        list.assign(draws, draws + count);
        changes.Version = _resources.NextDrawVersion();
        changes.All = true;
    }

    void RendererCore::SetRenderViewMaterialDraws(uint64_t viewId, const SceneDraw* draws, uint32_t count)
    {
        if (RenderViewState* view = _resources.FindView(viewId))
            ReplaceDraws(view->MaterialDraws, view->MaterialChanges, draws, count);
    }

    // The flags make it a Scene, Game or preview view, which decides the size it draws at.
    void RendererCore::SetRenderViewFlags(uint64_t viewId, RenderViewFlags flags)
    {
        if (RenderViewState* view = _resources.FindView(viewId))
        {
            view->Flags = flags;
            FitRenderView(*view);
        }
    }

    void RendererCore::SetSceneLights(const SceneLight* lights, uint32_t count)
    {
        SetRenderWorldLights(0, lights, count);
    }

    void RendererCore::SetSceneEnvironment(const SceneEnvironment* environment)
    {
        SetRenderWorldEnvironment(0, environment);
    }

    uint64_t RendererCore::CreateRenderWorld()
    {
        RenderWorld world;
        world.Alive = true;
        if (!_freeWorlds.empty())
        {
            const uint32_t slot = _freeWorlds.back();
            _freeWorlds.pop_back();
            _resources.Worlds[slot] = std::move(world);
            return slot;
        }
        _resources.Worlds.push_back(std::move(world));
        return _resources.Worlds.size() - 1;
    }

    void RendererCore::DestroyRenderWorld(uint64_t world)
    {
        if (world == 0 || !_resources.FindWorld(world))
            return;
        _resources.Worlds[static_cast<size_t>(world)].Instances.Release(_resources);
        _resources.Worlds[static_cast<size_t>(world)] = RenderWorld();
        _freeWorlds.push_back(static_cast<uint32_t>(world));
        for (RenderViewState& view : _resources.Views)
            if (view.World == world)
                view.World = 0;
    }

    void RendererCore::SetRenderWorldDraws(uint64_t world, const SceneDraw* draws, uint32_t count)
    {
        if (RenderWorld* target = _resources.FindWorld(world))
            ReplaceDraws(target->Draws, target->Changes, draws, count);
    }

    void RendererCore::SetRenderWorldLights(uint64_t world, const SceneLight* lights, uint32_t count)
    {
        if (RenderWorld* target = _resources.FindWorld(world))
        {
            if (lights && count)
                target->Lights.assign(lights, lights + count);
            else
                target->Lights.clear();
        }
    }

    void RendererCore::SetRenderWorldEnvironment(uint64_t world, const SceneEnvironment* environment)
    {
        RenderWorld* target = _resources.FindWorld(world);
        if (!target)
            return;
        target->Environment = {};
        target->HasEnvironment = environment && environment->Size >= sizeof(uint32_t);
        if (!target->HasEnvironment)
            return;
        const uint32_t size = (std::min)(environment->Size, static_cast<uint32_t>(sizeof(SceneEnvironment)));
        std::memcpy(&target->Environment, environment, size);
        target->Environment.Size = sizeof(SceneEnvironment);
    }

    void RendererCore::SetRenderViewWorld(uint64_t viewId, uint64_t world)
    {
        if (RenderViewState* view = _resources.FindView(viewId))
            view->World = _resources.FindWorld(world) ? world : 0;
    }

    void RendererCore::SetRenderViewProjection(uint64_t viewId, float orthographicSize)
    {
        if (RenderViewState* view = _resources.FindView(viewId))
            view->OwnOrthographicSize = orthographicSize > 0.0f ? orthographicSize : 0.0f;
    }

    void RendererCore::SetRenderViewStage(uint64_t viewId, uint64_t feature, uint32_t mode)
    {
        RenderViewState* view = _resources.FindView(viewId);
        if (!view)
            return;
        const rg::StageCutMode cut = feature != 0 && mode >= 1 && mode <= 4 ? static_cast<rg::StageCutMode>(mode) : rg::StageCutMode::None;
        const uint64_t id = cut == rg::StageCutMode::None ? 0 : feature;
        if (view->StageFeature == id && view->StageMode == cut)
            return;
        view->StageFeature = id;
        view->StageMode = cut;
        view->StageMissing = false;
    }

    void RendererCore::SetRenderViewDebug(uint64_t viewId, const RenderViewDebug* debug)
    {
        RenderViewState* view = _resources.FindView(viewId);
        if (!view || !debug || debug->Size < offsetof(RenderViewDebug, Texture))
            return;
        view->DebugMode = debug->Mode <= static_cast<uint32_t>(RenderViewDebugMode::LitEdges) ? static_cast<RenderViewDebugMode>(debug->Mode) : RenderViewDebugMode::None;
        view->DebugFlags = static_cast<RenderViewDebugFlags>(debug->Flags
            & (static_cast<uint32_t>(RenderViewDebugFlags::Histogram) | static_cast<uint32_t>(RenderViewDebugFlags::Density)));
        view->DebugTexture = debug->Size >= sizeof(RenderViewDebug) ? debug->Texture : 0;
    }

    bool RendererCore::GetRenderViewHistogram(uint64_t viewId, RenderViewHistogram* histogram)
    {
        const RenderViewState* view = _resources.FindView(viewId);
        if (!histogram || histogram->Size < sizeof(RenderViewHistogram))
            return false;
        const uint32_t size = histogram->Size;
        *histogram = {};
        histogram->Size = size;
        histogram->BinCount = RenderViewHistogramBins;
        histogram->MinEV = -8.0f;
        histogram->MaxEV = 8.0f;
        if (!view || !_readbacks || (static_cast<uint32_t>(view->DebugFlags) & static_cast<uint32_t>(RenderViewDebugFlags::Histogram)) == 0)
            return false;
        const rg::ReadbackStore::Result* result = _readbacks->Latest(HistogramReadbackKey(viewId));
        if (!result || result->Data.empty() || result->Format != RenderResources::SceneColorFormat)
            return false;
        const uint32_t texel = rhi::TexelBytes(result->Format);
        const size_t count = result->Data.size() / texel;
        const float range = histogram->MaxEV - histogram->MinEV;
        double total = 0.0;
        for (size_t i = 0; i < count; ++i)
        {
            float value[4];
            if (!DecodeTexel(result->Format, result->Data.data() + i * texel, value))
                continue;
            histogram->AdaptationEV = value[2];
            const float ev = (std::min)((std::max)(std::log2((std::max)(value[1], 1e-6f) / 0.18f), histogram->MinEV), histogram->MaxEV);
            const uint32_t bin = (std::min)(static_cast<uint32_t>((ev - histogram->MinEV) / range * RenderViewHistogramBins), RenderViewHistogramBins - 1);
            ++histogram->Bins[bin];
            total += ev;
            ++histogram->Samples;
        }
        histogram->AverageEV = histogram->Samples > 0 ? static_cast<float>(total / histogram->Samples) : 0.0f;
        histogram->Frame = result->Frame;
        histogram->Valid = histogram->Samples > 0 ? 1u : 0u;
        return histogram->Valid != 0;
    }

    uint32_t RendererCore::GetRenderViewDensity(uint64_t viewId, RenderViewDensity* info, RenderViewDensityItem* items, uint32_t capacity)
    {
        if (!info || info->Size < sizeof(RenderViewDensity))
            return 0;
        const uint32_t size = info->Size;
        *info = {};
        info->Size = size;
        const RenderViewState* view = _resources.FindView(viewId);
        if (!view || !_readbacks || (static_cast<uint32_t>(view->DebugFlags) & static_cast<uint32_t>(RenderViewDebugFlags::Density)) == 0)
            return 0;
        const rg::ReadbackStore::Result* result = _readbacks->Latest(DensityReadbackKey(viewId));
        if (!result || result->Data.empty() || result->Format != RenderResources::DensityFormat)
            return 0;
        const bool orthographic = view->OrthographicSize > 0.0f;
        const float fovY = view->Camera.FovY > 0.0f ? view->Camera.FovY : 1.0471976f;
        const float nearZ = view->Camera.NearZ > 0.0f ? view->Camera.NearZ : 0.1f;
        const float farZ = view->Camera.FarZ > nearZ ? view->Camera.FarZ : 100.0f;
        info->Orthographic = orthographic ? 1u : 0u;
        info->Frame = result->Frame;
        info->Width = static_cast<uint32_t>(view->Width);
        info->Height = static_cast<uint32_t>(view->Height);
        info->MetresPerPixel = 2.0f * (orthographic ? view->OrthographicSize : std::tan(fovY * 0.5f)) / static_cast<float>((std::max)(info->Height, 1u));

        struct Measured
        {
            uint32_t Samples = 0;
            double Density = 0.0;
            double Distance = 0.0;
            uint32_t MinX = UINT32_MAX;
            uint32_t MinY = UINT32_MAX;
            uint32_t MaxX = 0;
            uint32_t MaxY = 0;
        };
        const std::vector<SceneDraw>& draws = _resources.WorldOf(*view).Draws;
        std::vector<Measured> measured(draws.size());
        const float* texels = reinterpret_cast<const float*>(result->Data.data());
        for (uint32_t y = 0; y < result->Height; ++y)
            for (uint32_t x = 0; x < result->Width; ++x)
            {
                const float* texel = texels + (static_cast<size_t>(y) * result->Width + x) * 4;
                const uint32_t slot = static_cast<uint32_t>(texel[0]);
                if (slot == 0 || slot > measured.size() || !(texel[1] > 0.0f))
                    continue;
                Measured& entry = measured[slot - 1];
                ++entry.Samples;
                entry.Density += std::log(static_cast<double>(texel[1]));
                entry.Distance += orthographic ? nearZ + texel[2] * (farZ - nearZ) : texel[3];
                entry.MinX = (std::min)(entry.MinX, x);
                entry.MinY = (std::min)(entry.MinY, y);
                entry.MaxX = (std::max)(entry.MaxX, x);
                entry.MaxY = (std::max)(entry.MaxY, y);
            }
        uint32_t count = 0;
        for (uint32_t slot = 0; slot < measured.size(); ++slot)
        {
            const Measured& entry = measured[slot];
            if (entry.Samples == 0)
                continue;
            if (items && count < capacity)
            {
                RenderViewDensityItem& item = items[count];
                item = {};
                item.Slot = slot;
                item.Samples = entry.Samples;
                item.Material = draws[slot].Material;
                if (const RenderMaterial* material = _resources.FindMaterial(item.Material))
                    if (const RenderTextureSlot* texture = _resources.FindTexture(material->Textures[0]))
                    {
                        item.Texture = material->Textures[0];
                        item.Width = texture->Width;
                        item.Height = texture->Height;
                    }
                item.TexelsPerMetre = static_cast<float>(std::exp(entry.Density / entry.Samples));
                item.Distance = static_cast<float>(entry.Distance / entry.Samples);
                item.Rect[0] = static_cast<float>(entry.MinX) / static_cast<float>(result->Width);
                item.Rect[1] = static_cast<float>(entry.MinY) / static_cast<float>(result->Height);
                item.Rect[2] = static_cast<float>(entry.MaxX + 1) / static_cast<float>(result->Width);
                item.Rect[3] = static_cast<float>(entry.MaxY + 1) / static_cast<float>(result->Height);
            }
            ++count;
        }
        return count;
    }

    void RendererCore::SetSceneCameras(const SceneCamera* cameras, uint32_t count)
    {
        if (cameras && count > 0)
            _resources.Cameras.assign(cameras, cameras + count);
        else
            _resources.Cameras.clear();
    }

    void RendererCore::SetRenderViewDraws(uint64_t viewId, const RenderViewDraw* draws, uint32_t count)
    {
        if (RenderViewState* view = _resources.FindView(viewId))
            view->Draws.assign(draws, draws ? draws + count : draws);
    }

    void RendererCore::SetRenderViewCamera(uint64_t id, const RenderViewCamera* camera)
    {
        if (RenderViewState* view = _resources.FindView(id); view && camera)
            view->OwnCamera = *camera;
    }

    void RendererCore::SetRenderViewTexture(uint64_t viewId, uint64_t textureId, RenderViewTextureMode mode)
    {
        RenderViewState* view = _resources.FindView(viewId);
        if (!view)
            return;
        view->Texture = textureId != viewId && _resources.FindTexture(textureId) ? textureId : 0;
        view->Mode = mode;
    }

    bool RendererCore::CreateRenderViewTargets(RenderViewState& view, uint32_t width, uint32_t height)
    {
        rhi::TextureDesc colorDesc;
        colorDesc.Width = width;
        colorDesc.Height = height;
        colorDesc.Format = RenderResources::ViewColorFormat;
        colorDesc.TargetFormat = RenderResources::ViewTargetFormat;
        colorDesc.Usage = rhi::TextureUsage::Sampled | rhi::TextureUsage::ColorTarget | rhi::TextureUsage::CopySrc;
        colorDesc.DebugName = "Render View Color";
        const rhi::TextureHandle color = _device->CreateTexture(colorDesc);
        rhi::CommandList* commands = color ? _device->UploadCommands() : nullptr;
        if (!commands)
        {
            _device->DestroyTexture(color);
            return false;
        }
        commands->TextureBarrier(color, rhi::TextureState::Undefined, rhi::TextureState::ShaderRead);

        RenderTextureSlot& texture = _resources.Textures[static_cast<size_t>(view.Id - 1)];
        _device->DestroyTexture(texture.Texture);
        texture = { color, static_cast<int32_t>(width), static_cast<int32_t>(height), false };
        view.Width = width;
        view.Height = height;
        view.EverRendered = false;
        return true;
    }

    bool RendererCore::FitRenderView(RenderViewState& view)
    {
        const rg::ViewKind kind = KindOf(view);
        const float scale = kind == rg::ViewKind::Scene || kind == rg::ViewKind::Game ? GetRenderScale() : 1.0f;
        const auto scaled = [scale](uint32_t size) { return (std::max)(static_cast<uint32_t>(std::ceil(static_cast<float>(size) * scale)), 1u); };
        const uint32_t width = scaled(view.ShownWidth);
        const uint32_t height = scaled(view.ShownHeight);
        return (width == view.Width && height == view.Height) || CreateRenderViewTargets(view, width, height);
    }

    float RendererCore::GetRenderScale() const
    {
        constexpr float SoftwareScale = 0.5f;
        return _renderScale > 0.0f ? _renderScale : _device->GetCapabilities().Software ? SoftwareScale : 1.0f;
    }

    void RendererCore::SetRenderScale(float scale)
    {
        const float next = scale > 0.0f ? std::clamp(scale, 0.25f, 1.0f) : 0.0f;
        if (next == _renderScale)
            return;
        _renderScale = next;
        for (RenderViewState& view : _resources.Views)
            FitRenderView(view);
        xg::Log(xg::MessageType::Info, "[Render] 3D views draw at %.0f%% resolution%s", GetRenderScale() * 100.0f, next > 0.0f ? "" : " (automatic)");
    }

    namespace
    {
        // Out of range indices are taken out, so the shader can trust the records.
        void Copy(GameUIList& ui, const UIRenderList* list)
        {
            const bool valid = list && list->Size >= sizeof(UIRenderList) && list->PrimitiveCount != 0 && list->Primitives && list->TransformCount != 0 && list->Transforms;
            if (!valid && ui.Primitives.empty())
                return;
            ++ui.Version;
            ui.Primitives.clear();
            ui.Transforms.clear();
            ui.Clips.clear();
            ui.Textures.clear();
            if (!valid)
                return;
            ui.Primitives.assign(list->Primitives, list->Primitives + list->PrimitiveCount);
            ui.Transforms.assign(list->Transforms, list->Transforms + list->TransformCount);
            if (list->Clips)
                ui.Clips.assign(list->Clips, list->Clips + list->ClipCount);
            if (list->Textures)
                ui.Textures.assign(list->Textures, list->Textures + list->TextureCount);
            std::memcpy(ui.ToClip, list->ToClip, sizeof(ui.ToClip));
            for (UIPrimitive& primitive : ui.Primitives)
            {
                if (primitive.Texture >= ui.Textures.size())
                    primitive.Texture = UINoIndex;
                if (primitive.Clip >= ui.Clips.size())
                    primitive.Clip = UINoIndex;
                if (primitive.Transform >= ui.Transforms.size())
                    primitive.Transform = 0;
            }
            for (UIClip& clip : ui.Clips)
            {
                if (clip.Parent >= ui.Clips.size())
                    clip.Parent = UINoIndex;
                if (clip.Texture >= ui.Textures.size())
                    clip.Texture = UINoIndex;
            }
        }
    }

    void RendererCore::SetRenderViewUI(uint64_t viewId, const UIRenderList* list)
    {
        if (RenderViewState* view = _resources.FindView(viewId))
            Copy(view->UI, list);
    }

    void RendererCore::SetUISurface(uint64_t id, const UIRenderList* list, const UISurfacePlace* place)
    {
        std::vector<UISurfaceInScene>& surfaces = _resources.UISurfaces;
        const auto found = std::find_if(surfaces.begin(), surfaces.end(), [id](const UISurfaceInScene& surface) { return surface.Id == id; });
        if (!place || place->Size < sizeof(UISurfacePlace))
        {
            if (found == surfaces.end())
                return;
            surfaces.erase(found);
            ++_resources.UISurfaceVersion;
            return;
        }
        UISurfaceInScene& surface = found != surfaces.end() ? *found : surfaces.emplace_back();
        surface.Id = id;
        surface.Place = *place;
        if (list)
            Copy(surface.List, list);
        ++_resources.UISurfaceVersion;
    }

    uint32_t RendererCore::GetRenderViews(RenderViewSize* views, uint32_t capacity) const
    {
        uint32_t count = 0;
        for (const RenderViewState& view : _resources.Views)
        {
            if (view.Target)
                continue;
            if (views && count < capacity)
                views[count] = { view.Id, static_cast<uint32_t>(view.Flags), static_cast<int32_t>(view.ShownWidth), static_cast<int32_t>(view.ShownHeight), 0 };
            ++count;
        }
        return count;
    }

    void RendererCore::SetLightShadowAtlas(uint32_t size)
    {
        const uint32_t next = size == 0 ? 0 : std::bit_floor(std::clamp(size, 1024u, 8192u));
        if (_lightShadowsFixed || next == (_lightShadows ? _lightShadows->Size() : 0))
            return;
        if (_main.Surface && next != 0)
            xg::Log(xg::MessageType::Info, "[Render] point and spot light shadows use a %u x %u atlas", next, next);
        else if (_main.Surface)
            xg::Log(xg::MessageType::Info, "[Render] point and spot light shadows are off");
        _resources.LightShadowAtlas = nullptr;
        _lightShadows.reset();
        if (next == 0)
            return;
        _lightShadows = xgMakeUnique<rg::ShadowAtlas>(*_device, next);
        _lightShadows->Keep = EnvironmentNumber("XG_RENDER_LIGHT_SHADOWS_KEEP", 1) != 0;
        _resources.LightShadowAtlas = _lightShadows.get();
    }

    void RendererCore::SetSoftShadows(uint32_t way)
    {
        if (_softShadowsFixed)
            return;
        _softShadows = way <= static_cast<uint32_t>(SoftShadows::OPCF16) ? static_cast<SoftShadows>(way) : SoftShadows::ByQualityTier;
        ResolveSoftShadows();
    }

    void RendererCore::SetAntiAliasing(uint32_t way)
    {
        if (_antiAliasingFixed)
            return;
        _antiAliasing = way <= static_cast<uint32_t>(AntiAliasing::TAA) ? static_cast<AntiAliasing>(way) : AntiAliasing::ByQualityTier;
        ResolveAntiAliasing();
    }

    void RendererCore::SetFrameTime(float seconds)
    {
        _resources.FrameSeconds = (std::max)(seconds, 0.0f);
    }

    void RendererCore::SetRenderViewTonemap(uint32_t viewKinds, int32_t curve)
    {
        for (uint32_t kind = 0; kind < 4; ++kind)
        {
            if ((viewKinds & (1u << kind)) == 0 || _tonemaps[kind] == curve)
                continue;
            _tonemaps[kind] = curve;
            ++_resourceVersion;
        }
    }

    void RendererCore::ResolveAntiAliasing()
    {
        AntiAliasing way = _antiAliasing;
        if (way == AntiAliasing::ByQualityTier)
        {
            const rg::QualityTier tier = _pipeline.Tier();
            way = _device->GetCapabilities().Software ? AntiAliasing::Off : tier == rg::QualityTier::Low ? AntiAliasing::FXAA
                : tier == rg::QualityTier::Medium ? AntiAliasing::SMAA : AntiAliasing::TAA;
        }
        if (way == _resources.AntiAliasing)
            return;
        ++_resourceVersion;
        _resources.AntiAliasing = way;
    }

    bool RendererCore::CreateSmaaTables()
    {
        const auto create = [this](const uint8_t* pairs, uint32_t width, uint32_t height, const char* name) {
            rhi::TextureDesc desc;
            desc.Width = width;
            desc.Height = height;
            desc.Format = rhi::Format::RG8Unorm;
            desc.Usage = rhi::TextureUsage::Sampled | rhi::TextureUsage::CopyDst;
            desc.DebugName = name;
            const rhi::TextureHandle texture = _device->CreateTexture(desc);
            const TextureMip mip{ pairs, static_cast<uint64_t>(width) * height * 2, width * 2 };
            if (texture && UploadTexture(texture, &mip, 1, width, height, true))
                return texture;
            _device->DestroyTexture(texture);
            return rhi::TextureHandle{};
        };
        std::vector<uint8_t> search(SEARCHTEX_SIZE * 2);
        for (uint32_t i = 0; i < SEARCHTEX_SIZE; ++i)
            search[i * 2] = searchTexBytes[i];
        _resources.SmaaArea = create(areaTexBytes, AREATEX_WIDTH, AREATEX_HEIGHT, "SMAA Areas");
        _resources.SmaaSearch = create(search.data(), SEARCHTEX_WIDTH, SEARCHTEX_HEIGHT, "SMAA Searches");
        return _resources.SmaaArea && _resources.SmaaSearch;
    }

    void RendererCore::ResolveSoftShadows()
    {
        SoftShadows way = _softShadows;
        if (way == SoftShadows::ByQualityTier)
        {
            const rg::QualityTier tier = _pipeline.Tier();
            way = _device->GetCapabilities().Software || tier == rg::QualityTier::Low ? SoftShadows::Off : tier == rg::QualityTier::Medium ? SoftShadows::OPCF8 : SoftShadows::OPCF16;
        }
        const uint32_t next = static_cast<uint32_t>(way) - static_cast<uint32_t>(SoftShadows::Off);
        if (next == _resources.SoftShadows)
            return;
        ++_resourceVersion;
        _resources.SoftShadows = next;
    }

    uint64_t RendererCore::CreateRenderView(int32_t width, int32_t height)
    {
        const auto views = std::count_if(_resources.Views.begin(), _resources.Views.end(), [](const RenderViewState& view) { return !view.Target; });
        if (_failed || !_resources.TexturedPipeline || _freeTextureSlots.empty() || views >= MaxRenderViews)
            return 0;
        RenderViewState view;
        view.Id = static_cast<uint64_t>(_freeTextureSlots.back()) + 1;
        view.Camera = DefaultCamera();
        view.OwnCamera = view.Camera;
        view.ShownWidth = static_cast<uint32_t>((std::max)(width, 1));
        view.ShownHeight = static_cast<uint32_t>((std::max)(height, 1));
        if (!FitRenderView(view))
            return 0;
        _freeTextureSlots.pop_back();
        _resources.Views.push_back(view);
        return view.Id;
    }

    uint64_t RendererCore::CreateRenderTarget(const RenderTargetDesc* desc)
    {
        if (!desc || desc->Size < sizeof(RenderTargetDesc) || _failed || !_resources.TexturedPipeline || _freeTextureSlots.empty())
            return 0;
        const auto targets = std::count_if(_resources.Views.begin(), _resources.Views.end(), [](const RenderViewState& view) { return view.Target; });
        if (targets >= MaxRenderTargets)
        {
            xg::Log(xg::MessageType::Warning, "[Render] more than %u render textures", MaxRenderTargets);
            return 0;
        }
        RenderViewState view;
        view.Id = static_cast<uint64_t>(_freeTextureSlots.back()) + 1;
        view.Camera = DefaultCamera();
        view.OwnCamera = view.Camera;
        view.Target = true;
        view.Active = false;
        view.Update = static_cast<uint32_t>(desc->Update) <= static_cast<uint32_t>(RenderTextureUpdate::Once) ? desc->Update : RenderTextureUpdate::WhenRead;
        view.ShownWidth = static_cast<uint32_t>(std::clamp(desc->Width, 1, 8192));
        view.ShownHeight = static_cast<uint32_t>(std::clamp(desc->Height, 1, 8192));
        if (!FitRenderView(view))
            return 0;
        _freeTextureSlots.pop_back();
        _resources.Views.push_back(view);
        return view.Id;
    }

    void RendererCore::SetRenderTargetCamera(uint64_t id, uint64_t cameraActor)
    {
        RenderViewState* view = _resources.FindView(id);
        if (view && view->Target)
            view->CameraActor = cameraActor;
    }

    bool RendererCore::ResizeRenderView(uint64_t id, int32_t width, int32_t height)
    {
        RenderViewState* view = _resources.FindView(id);
        if (!view)
            return false;
        view->ShownWidth = static_cast<uint32_t>((std::max)(width, 1));
        view->ShownHeight = static_cast<uint32_t>((std::max)(height, 1));
        return FitRenderView(*view);
    }

    void RendererCore::DestroyRenderView(uint64_t id)
    {
        for (auto it = _resources.Views.begin(); it != _resources.Views.end(); ++it)
        {
            if (it->Id != id)
                continue;
            RenderTextureSlot& texture = _resources.Textures[static_cast<size_t>(id - 1)];
            _device->DestroyTexture(texture.Texture);
            texture = {};
            _freeTextureSlots.push_back(static_cast<uint32_t>(id - 1));
            it->Instances.Release(_resources);
            _resources.Views.erase(it);
            return;
        }
    }

    // Gives the size the view was asked for, whatever it drew at.
    bool RendererCore::ReadRenderView(uint64_t viewId, void* rgba, uint64_t capacity)
    {
        RenderViewState* view = _resources.FindView(viewId);
        if (_failed || !view || !rgba || capacity < static_cast<uint64_t>(view->ShownWidth) * view->ShownHeight * 4)
            return false;
        const rhi::TextureHandle color = _resources.Textures[static_cast<size_t>(view->Id - 1)].Texture;
        const uint64_t bytes = static_cast<uint64_t>(view->Width) * view->Height * 4;
        const rhi::BufferHandle readback = _device->CreateBuffer({ bytes, rhi::BufferUsage::CopyDst, rhi::MemoryKind::Readback, "Render View Readback" });
        rhi::CommandList* commands = readback ? _device->UploadCommands() : nullptr;
        if (!commands)
        {
            _device->DestroyBuffer(readback);
            return false;
        }

        rg::RenderGraph& graph = _readbackGraph;
        graph.Reset();
        const rg::TextureRef source = graph.ImportTexture("Render View Color", color, view->Width, view->Height, RenderResources::ViewColorFormat,
            rhi::TextureState::ShaderRead, rhi::TextureState::ShaderRead);
        const rg::BufferRef target = graph.ImportBuffer("Readback", readback, bytes, rhi::BufferState::Undefined, rhi::BufferState::HostRead);
        rg::PassBuilder pass = graph.AddPass("Readback", rg::PassType::Copy);
        pass.Read(source, rg::TextureAccess::CopySrc);
        pass.Write(target, rg::BufferAccess::CopyDst);
        const uint32_t width = view->Width;
        const uint32_t height = view->Height;
        pass.SetExecute([source, target, width, height](rg::PassContext& context) {
            context.Commands().CopyTextureToBuffer(context.Texture(source), context.Buffer(target), 0, width, height);
        });
        const bool recorded = graph.Compile() && _executor->Execute(graph, *commands);

        const bool ok = recorded && _device->Flush();
        const void* mapped = ok ? _device->MappedPointer(readback) : nullptr;
        if (mapped)
        {
            const uint32_t* source32 = static_cast<const uint32_t*>(mapped);
            uint32_t* target32 = static_cast<uint32_t*>(rgba);
            for (uint64_t y = 0; y < view->ShownHeight; ++y)
                for (uint64_t x = 0; x < view->ShownWidth; ++x)
                    *target32++ = source32[y * height / view->ShownHeight * width + x * width / view->ShownWidth];
        }
        _device->DestroyBuffer(readback);
        return mapped != nullptr;
    }

    uint64_t RendererCore::RegisterRenderFeatureType(uint32_t owner, const XG_RenderFeatureTypeDesc* desc)
    {
        return _external.RegisterType(owner, desc);
    }

    void RendererCore::UnregisterRenderFeatureType(uint64_t type)
    {
        _external.UnregisterType(type);
    }

    uint64_t RendererCore::FindRenderFeatureType(const char* id) const
    {
        return _external.FindType(id);
    }

    uint32_t RendererCore::GetRenderFeatureTypes(XG_RenderFeatureTypeInfo* infos, uint32_t capacity) const
    {
        return _external.GetTypes(infos, capacity);
    }

    bool RendererCore::GetRenderFeatureTypeSlot(uint64_t type, uint32_t slot, XG_RenderSlotDesc* desc) const
    {
        return _external.GetTypeSlot(type, slot, desc);
    }

    uint64_t RendererCore::AddRenderFeature(uint32_t owner, uint64_t type, const XG_RenderFeatureDesc* desc)
    {
        return _external.Add(owner, type, desc);
    }

    void RendererCore::RemoveRenderFeature(uint64_t feature)
    {
        _external.Remove(feature);
    }

    void RendererCore::SetRenderFeatureEnabled(uint64_t feature, bool enabled)
    {
        _external.SetEnabled(feature, enabled);
    }

    int32_t RendererCore::GetRenderFeatureState(uint64_t feature) const
    {
        return _external.State(feature);
    }

    uint32_t RendererCore::UnregisterRenderFeatures(uint32_t owner)
    {
        return _external.UnregisterOwner(owner);
    }

    bool RendererCore::GetRenderFeatureTypeSetting(uint64_t type, uint32_t setting, XG_RenderSettingDesc* desc) const
    {
        return _external.GetTypeSetting(type, setting, desc);
    }

    uint64_t RendererCore::GetRenderFeatureType(uint64_t feature) const
    {
        return _external.TypeOf(feature);
    }

    uint32_t RendererCore::GetRenderFeatureSettings(uint64_t feature, void* data, uint32_t size) const
    {
        return _external.GetSettings(feature, data, size);
    }

    bool RendererCore::SetRenderFeatureSettings(uint64_t feature, uint32_t offset, const void* data, uint32_t size)
    {
        return _external.SetSettings(feature, offset, data, size);
    }

    uint32_t RendererCore::GetRenderPipelineLayout(XG_RenderPipelineEntry* entries, uint32_t capacity) const
    {
        return GetRenderBasePipelineLayout(_pipeline.Name(), entries, capacity);
    }

    bool RendererCore::SetRenderBasePipeline(uint32_t viewKinds, const char* base)
    {
        if (!base)
            return false;
        uint8_t index = 0;
        if (std::strcmp(base, _deferred.Name()) == 0)
            index = 1;
        else if (std::strcmp(base, _pipeline.Name()) != 0)
            return false;
        for (uint32_t kind = 0; kind < 4; ++kind)
        {
            if ((viewKinds & (1u << kind)) == 0 || _viewBases[kind] == index)
                continue;
            _viewBases[kind] = index;
            ++_resourceVersion;
            xg::Log(xg::MessageType::Info, "[Render] %s views run %s", rg::NameOf(static_cast<rg::ViewKind>(kind)), base);
        }
        return true;
    }

    const char* RendererCore::GetRenderBasePipeline(uint32_t index) const
    {
        return index == 0 ? _pipeline.Name() : index == 1 ? _deferred.Name() : nullptr;
    }

    const char* RendererCore::GetRenderBasePipelineOf(uint32_t viewKind) const
    {
        for (uint32_t kind = 0; kind < 4; ++kind)
            if (viewKind == (1u << kind))
                return _viewBases[kind] == 1 ? _deferred.Name() : _pipeline.Name();
        return nullptr;
    }

    uint32_t RendererCore::GetRenderBasePipelineLayout(const char* base, XG_RenderPipelineEntry* entries, uint32_t capacity) const
    {
        const rg::RenderPipeline* pipeline = !base || std::strcmp(base, _pipeline.Name()) == 0 ? &_pipeline
            : std::strcmp(base, _deferred.Name()) == 0 ? &_deferred : nullptr;
        if (!pipeline)
            return 0;
        const auto& features = pipeline->Features();
        const uint32_t count = static_cast<uint32_t>(features.size());
        if (!entries)
            return count;
        for (uint32_t i = 0; i < count && i < capacity; ++i)
        {
            if (entries[i].Size < sizeof(XG_RenderPipelineEntry))
                return 0;
            const rg::RenderFeature& feature = *features[i];
            XG_RenderPipelineEntry& entry = entries[i];
            entry.Kind = XG_RenderPipelineCore;
            entry.Gap = XG_RenderGapDefault;
            for (uint32_t gap = 0; gap < XG_RenderGapCount; ++gap)
            {
                if (std::strcmp(feature.Name(), ExternalGapName(gap)) == 0)
                {
                    entry.Kind = XG_RenderPipelineGap;
                    entry.Gap = gap;
                }
            }
            entry.Scope = static_cast<uint32_t>(feature.Scope());
            entry.ViewKinds = feature.ViewKinds();
            entry.MinimumTier = static_cast<uint32_t>(feature.MinimumTier());
            entry.Enabled = feature.Enabled() ? 1u : 0u;
            entry.Reserved = 0;
            entry.Name = feature.Name();
        }
        return count;
    }

    uint32_t RendererCore::GetRenderFeatures(XG_RenderFeatureInfo* infos, uint32_t capacity) const
    {
        return _external.GetFeatures(infos, capacity);
    }

    uint32_t RendererCore::GetRenderQualityTier() const
    {
        return static_cast<uint32_t>(_pipeline.Tier());
    }

    void RendererCore::SetRenderQualityTier(uint32_t tier)
    {
        const rg::QualityTier next = static_cast<rg::QualityTier>((std::min)(tier, static_cast<uint32_t>(XG_RenderQualityHigh)));
        if (next == _pipeline.Tier())
            return;
        ++_resourceVersion;
        _pipeline.SetTier(next);
        _deferred.SetTier(next);
        ResolveSoftShadows();
        ResolveAntiAliasing();
        xg::Log(xg::MessageType::Info, "[Render] quality tier %u", static_cast<uint32_t>(next));
    }

    uint32_t RendererCore::GetRenderFeatureTypeDefaults(uint64_t type, void* data, uint32_t size) const
    {
        return _external.GetTypeDefaults(type, data, size);
    }

    uint64_t RendererCore::CreateRenderMood(const RenderMoodDesc* desc)
    {
        return _external.CreateMood(desc);
    }

    void RendererCore::DestroyRenderMood(uint64_t mood)
    {
        _external.DestroyMood(mood);
    }

    void RendererCore::SetSceneMoodZones(const SceneMoodZone* zones, uint32_t count)
    {
        _external.SetMoodZones(zones, count);
    }

    uint32_t RendererCore::GetRenderFeatureSettingsAt(uint64_t feature, const float* position, void* data, uint32_t size) const
    {
        const ExternalFeatureType* section = _external.FindTypeOf(feature);
        if (!section || (section->Flags & XG_RenderFeatureTypeSection) == 0 || !position)
            return _external.GetSettingsAt(feature, position, data, size);
        const RenderWorld& world = _resources.Worlds[0];
        ViewEnvironmentInput input = InputOf(world, _tonemaps[static_cast<uint32_t>(rg::ViewKind::Game)]);
        const EnvironmentSection defaults = DefaultEnvironmentSection();
        std::copy_n(world.HasLook() ? world.Environment.SkyColor : defaults.SkyColor, 4, input.ClearColor);
        return _external.GetSectionAt(*section, input, position, data, size);
    }

    uint64_t RendererCore::GetRenderMoodAt(const char* type, const char* setting, const float* position) const
    {
        return _external.MoodAt(type, setting, position, _resources.Worlds[0].HasLook());
    }

}
