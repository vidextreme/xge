// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// Runs the DX12 and Vulkan devices without the engine: compute shaders write a list and draw arguments, an indirect draw
// uses both, and the picture, the arguments and the list are read back. The same work is recorded into one command list,
// into one list per step submitted together, and through the render graph. GPU culling runs over random scenes and its
// lists and draw arguments are compared with the same work done on the CPU. The whole renderer then draws a scene with
// occlusion culling on and off, and every frame has to look the same. Shadows of lights and the sun are compared with
// rays cast on the CPU. Needs a GPU (or WARP for DX12).
//
//   xgRenderDeviceVerify.exe [dx12|vulkan] [software|bench|meshlets|shadows|sun|soft|ao|ao=tune|aa]
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <d3d12.h>
#include <wrl/client.h>
#include "volk.h"
#include "../../../xgRendererDX12/DX12Device.h"
#include "../../../xgRendererVulkan/VulkanDevice.h"
#include "graph/GraphExecutor.h"
#include "graph/ReadbackStore.h"
#include "graph/RenderGraph.h"
#include "features/RenderResources.h"
#include "features/EyeAdaptation.h"
#include "RendererCore.h"
#include "scene/GpuCulling.h"
#include "scene/GpuScene.h"
#include "xgEnv.h"
#include "xgLog.h"
#include "xgMat4x4.h"
#include "xgWindow.h"
#include <cstdio>
#include <algorithm>
#include <array>
#include <atomic>
#include <bit>
#include <cstring>
#include <random>
#include <thread>
#include <vector>

#include "dxil.CSFill.h"
#include "dxil.CSStep.h"
#include "dxil.VSMain.h"
#include "dxil.PSMain.h"
#include "dxil.PSMotion.h"
#include "dxil.VSGrading.h"
#include "dxil.PSGrading.h"
#include "dxil.VSExposure.h"
#include "dxil.PSExposure.h"
#include "dxil.VSMotion.h"
#include "spv.PSMotion.h"
#include "spv.VSGrading.h"
#include "spv.PSGrading.h"
#include "spv.VSExposure.h"
#include "spv.PSExposure.h"
#include "spv.VSMotion.h"
#include "dxil.XGForwardVS.h"
#include "dxil.XGShadowVS.h"
#include "dxil.XGForwardPS.h"
#include "dxil.XGGBufferPS.h"
#include "spv.CSFill.h"
#include "spv.CSStep.h"
#include "spv.VSMain.h"
#include "spv.PSMain.h"
#include "spv.XGForwardVS.h"
#include "spv.XGShadowVS.h"
#include "spv.XGForwardPS.h"
#include "spv.XGGBufferPS.h"
#include "dxil.cull.occlusion.h"
#include "dxil.cull.pyramid.h"
#include "dxil.cull.test.h"
#include "dxil.cull.count.h"
#include "dxil.cull.compact.h"
#include "spv.cull.occlusion.h"
#include "spv.cull.pyramid.h"
#include "spv.cull.test.h"
#include "spv.cull.count.h"
#include "spv.cull.compact.h"

using namespace xg;

// MeshletBench.cpp: the GPU time of drawing meshes by their visible meshlets. False when a picture differs.
bool RunMeshletBench(rhi::Device& device, const char* name);
bool RunShadowBench(rhi::Device& device, const char* name);
bool RunSunBench(rhi::Device& device, const char* name);
bool RunSoftBench(rhi::Device& device, const char* name);
bool RunAoBench(rhi::Device& device, const char* name, bool tune);
bool RunAntiAliasingBench(rhi::Device& device, const char* name);

namespace {

    int _checks = 0;
    int _failures = 0;
    int _problems = 0;

#define XG_CHECK(cond) \
    do { ++_checks; if (!(cond)) { ++_failures; std::printf("FAIL %s:%d: %s\n", __FILE__, __LINE__, #cond); } } while (0)

    // Prints what the devices log and counts warnings and errors (the D3D12 debug layer's included).
    class CountingLogger final : public Logger
    {
    public:
        void Write(int32_t type, const char* message) override
        {
            const MessageType kind = static_cast<MessageType>(type);
            if (kind == MessageType::Warning || kind == MessageType::Critical || kind == MessageType::Error)
                ++_problems;
            std::printf("  %s\n", message);
        }
        void AddCallback(LogCallback) override {}
        void RemoveCallback(LogCallback) override {}
        void SetMinimumLevel(int32_t) override {}
        void WriteFrom(int32_t type, const char*, const char* message) override { Write(type, message); }
        void AddModuleCallback(ModuleLogCallback) override {}
        void RemoveModuleCallback(ModuleLogCallback) override {}
    };

    // A window that is never shown: the Vulkan device picks its queue with one.
    class HiddenWindow final : public Window
    {
    public:
        HiddenWindow()
        {
            _handle = CreateWindowExW(0, L"STATIC", L"xgRenderDeviceVerify", WS_POPUP, 0, 0, 64, 64, nullptr, nullptr, GetModuleHandleW(nullptr), nullptr);
        }
        ~HiddenWindow() override { DestroyWindow(_handle); }
        void PollEvents() override {}
        void* GetNativeHandle() const noexcept override { return _handle; }
        void* GetPlatformWindow() const noexcept override { return nullptr; }
        int GetWidth() const noexcept override { return 64; }
        int GetHeight() const noexcept override { return 64; }
        bool IsMinimized() const noexcept override { return false; }
        bool IsFocused() const noexcept override { return false; }
        bool ShouldClose() const noexcept override { return false; }
        void SetEventQueue(EventQueue*) override {}
        void SetEventDispatcher(EventDispatcher*) override {}
        void SetTitle(const char*) override {}
        const char* GetTitle() const noexcept override { return ""; }
        void Minimize() override {}
        void Maximize() override {}
        void Restore() override {}
        bool IsMaximized() const noexcept override { return false; }
        void RequestClose() override {}
        void HoldCloseRequests(bool) override {}
        bool TakeCloseRequest() override { return false; }
        void Close() override {}
        void SetCustomFrame(bool) override {}
        bool HasCustomFrame() const noexcept override { return false; }
        void SetDragRegions(const WindowRect*, int) override {}
        void SetCursorShape(CursorShape) override {}
        void SetCursorMode(CursorMode) override {}
        void SetClipboardText(const char*) override {}
        const char* GetClipboardText() override { return ""; }
        void StartTextInput() override {}
        void StopTextInput() override {}
        void SetTextInputArea(const WindowRect&, int) override {}
        float GetDisplayScale() const noexcept override { return 1.0f; }
        void SetIconRGBA(const void*, int, int) override {}
        void SetPosition(int, int) override {}
        void GetPosition(int* x, int* y) const noexcept override { *x = 0; *y = 0; }
        void SetSize(int, int) override {}
        void Show() override {}
        void Focus() override {}
        void SetOpacity(float) override {}
        bool RequestedClose() const noexcept override { return false; }
        void ShowWithoutActivation() override {}
        void SetFullscreen(bool) override {}
        bool IsFullscreen() const noexcept override { return false; }
        void GetDrawableSize(int* width, int* height) const noexcept override { *width = 64; *height = 64; }
        const char* GetWindowSystem() const noexcept override { return "windows"; }
        void* GetWindowSystemConnection() const noexcept override { return nullptr; }

    private:
        HWND _handle = nullptr;
    };

    constexpr uint32_t Columns = 32;
    constexpr uint32_t Width = Columns * 2;
    constexpr uint32_t Height = 8;
    constexpr uint32_t Count = 1u << 20;
    constexpr uint32_t ListBytes = Count * 4;
    constexpr uint32_t ArgumentBytes = sizeof(rhi::DrawIndexedArguments);
    constexpr rhi::Format ColorFormat = rhi::Format::RGBA8Unorm;
    const float Black[4] = { 0.0f, 0.0f, 0.0f, 1.0f };

    struct Constants
    {
        uint32_t List;
        uint32_t Arguments;
        uint32_t Count;
        uint32_t Columns;
    };

    struct Shader
    {
        std::vector<uint32_t> Words;
        uint64_t Size = 0;

        template <size_t N>
        explicit Shader(const unsigned char (&bytes)[N]) : Words((N + 3) / 4), Size(N) { std::memcpy(Words.data(), bytes, N); }
        rhi::ShaderBytecode Code() const { return { Words.data(), Size }; }
    };

    struct Scene
    {
        rhi::PipelineHandle Fill;
        rhi::PipelineHandle Step;
        rhi::PipelineHandle Draw;
        rhi::BufferHandle Indices;
        rhi::BufferHandle List;
        rhi::BufferHandle Arguments;
        Constants Values = {};
    };

    void CheckResults(const uint8_t* pixels, uint32_t pitch, const uint32_t* list, const rhi::DrawIndexedArguments& arguments)
    {
        XG_CHECK(arguments.IndexCount == 6 && arguments.InstanceCount == Columns && arguments.FirstIndex == 0 && arguments.VertexOffset == 0
            && arguments.FirstInstance == 0);
        uint32_t wrongValues = 0;
        for (uint32_t i = 0; i < Count; ++i)
            wrongValues += list[i] == i * 2 + 1 ? 0 : 1;
        XG_CHECK(wrongValues == 0);
        uint32_t wrongPixels = 0;
        for (uint32_t y = 0; y < Height; ++y)
            for (uint32_t x = 0; x < Width; ++x)
                wrongPixels += pixels[y * pitch + x * 4] == ((x & 1) ? 255 : 0) ? 0 : 1;
        XG_CHECK(wrongPixels == 0);
    }

    void RecordFill(rhi::CommandList& commands, const Scene& scene)
    {
        commands.BindPipeline(scene.Fill);
        commands.PushConstants(&scene.Values, sizeof(scene.Values));
        commands.Dispatch(Count / 64, 1, 1);
    }

    void RecordStep(rhi::CommandList& commands, const Scene& scene)
    {
        commands.BindPipeline(scene.Step);
        commands.PushConstants(&scene.Values, sizeof(scene.Values));
        commands.Dispatch(Count / 64, 1, 1);
    }

    void RecordDraw(rhi::CommandList& commands, const Scene& scene, rhi::BufferHandle arguments)
    {
        commands.BindPipeline(scene.Draw);
        commands.PushConstants(&scene.Values, sizeof(scene.Values));
        commands.BindIndexBuffer(scene.Indices, 0, IndexFormat::UInt32);
        commands.DrawIndexedIndirect(arguments, 0);
    }

    // The three steps through the RHI, all in one command list or in one each.
    void TestLists(rhi::Device& device, const Scene& scene, bool split)
    {
        rhi::TextureDesc desc;
        desc.Width = Width;
        desc.Height = Height;
        desc.Format = ColorFormat;
        desc.Usage = rhi::TextureUsage::Sampled | rhi::TextureUsage::ColorTarget | rhi::TextureUsage::CopySrc;
        desc.DebugName = "Verify Target";
        const rhi::TextureHandle target = device.CreateTexture(desc);
        const uint32_t pitch = rhi::ReadbackPitch(ColorFormat, Width);
        const rhi::BufferHandle pixels = device.CreateBuffer({ static_cast<uint64_t>(pitch) * Height, rhi::BufferUsage::CopyDst, rhi::MemoryKind::Readback, "Verify Pixels" });
        const rhi::BufferHandle values = device.CreateBuffer({ ListBytes + ArgumentBytes, rhi::BufferUsage::CopyDst, rhi::MemoryKind::Readback, "Verify Values" });
        XG_CHECK(target && pixels && values);

        rhi::CommandList* lists[3] = {};
        for (uint32_t i = 0; i < 3; ++i)
            lists[i] = i == 0 || split ? device.BeginCommands() : lists[0];
        XG_CHECK(lists[0] && lists[1] && lists[2]);
        if (!lists[0] || !lists[1] || !lists[2])
            return;

        lists[0]->BufferBarrier(scene.List, rhi::BufferState::Undefined, rhi::BufferState::Storage);
        lists[0]->BufferBarrier(scene.Arguments, rhi::BufferState::Undefined, rhi::BufferState::Storage);
        RecordFill(*lists[0], scene);

        lists[1]->BufferBarrier(scene.List, rhi::BufferState::Storage, rhi::BufferState::Storage);
        lists[1]->BufferBarrier(scene.Arguments, rhi::BufferState::Storage, rhi::BufferState::Storage);
        RecordStep(*lists[1], scene);

        rhi::CommandList& last = *lists[2];
        last.BufferBarrier(scene.List, rhi::BufferState::Storage, rhi::BufferState::ShaderRead);
        last.BufferBarrier(scene.Arguments, rhi::BufferState::Storage, rhi::BufferState::Indirect);
        last.TextureBarrier(target, rhi::TextureState::Undefined, rhi::TextureState::ColorTarget, true);
        rhi::RenderPassDesc pass;
        pass.Color.Texture = target;
        std::memcpy(pass.Color.Clear, Black, sizeof(Black));
        pass.Width = Width;
        pass.Height = Height;
        last.BeginRenderPass(pass);
        last.SetViewport(0.0f, 0.0f, static_cast<float>(Width), static_cast<float>(Height));
        last.SetScissor(0, 0, Width, Height);
        RecordDraw(last, scene, scene.Arguments);
        last.EndRenderPass();
        last.TextureBarrier(target, rhi::TextureState::ColorTarget, rhi::TextureState::CopySrc);
        last.BufferBarrier(scene.List, rhi::BufferState::ShaderRead, rhi::BufferState::CopySrc);
        last.BufferBarrier(scene.Arguments, rhi::BufferState::Indirect, rhi::BufferState::CopySrc);
        last.CopyTextureRegionToBuffer(target, 0, 0, Width, Height, pixels, 0, pitch);
        last.CopyBuffer(scene.List, 0, values, 0, ListBytes);
        last.CopyBuffer(scene.Arguments, 0, values, ListBytes, ArgumentBytes);
        last.BufferBarrier(pixels, rhi::BufferState::CopyDst, rhi::BufferState::HostRead);
        last.BufferBarrier(values, rhi::BufferState::CopyDst, rhi::BufferState::HostRead);
        XG_CHECK(device.Submit(lists, split ? 3 : 1, {}) && device.Flush());

        const uint8_t* mappedPixels = static_cast<const uint8_t*>(device.MappedPointer(pixels));
        const uint8_t* mappedValues = static_cast<const uint8_t*>(device.MappedPointer(values));
        XG_CHECK(mappedPixels && mappedValues);
        if (mappedPixels && mappedValues)
        {
            rhi::DrawIndexedArguments arguments;
            std::memcpy(&arguments, mappedValues + ListBytes, sizeof(arguments));
            CheckResults(mappedPixels, pitch, reinterpret_cast<const uint32_t*>(mappedValues), arguments);
        }
        device.DestroyTexture(target);
        device.DestroyBuffer(pixels);
        device.DestroyBuffer(values);
        device.EndFrame();
    }

    void TestGraph(rhi::Device& device, const Scene& scene)
    {
        rg::GraphExecutor executor(device);
        rg::ReadbackStore store(device);
        rg::RenderGraph graph;
        graph.Reset(Width, Height);
        rg::BufferRef list = graph.ImportBuffer("List", scene.List, ListBytes, rhi::BufferState::CopySrc, rhi::BufferState::Undefined);
        rg::BufferRef arguments = graph.ImportBuffer("Arguments", scene.Arguments, ArgumentBytes, rhi::BufferState::CopySrc, rhi::BufferState::Undefined);
        for (const bool fill : { true, false })
        {
            rg::PassBuilder pass = graph.AddPass(fill ? "Fill" : "Step", rg::PassType::Compute);
            list = pass.Write(list, rg::BufferAccess::StorageWrite);
            arguments = pass.Write(arguments, rg::BufferAccess::StorageWrite);
            pass.SetExecute([&scene, fill](rg::PassContext& context) { fill ? RecordFill(context.Commands(), scene) : RecordStep(context.Commands(), scene); });
        }
        rg::TextureInfo info;
        info.Name = "Verify Target";
        info.Format = ColorFormat;
        rg::PassBuilder draw = graph.AddPass("Draw");
        draw.Read(list, rg::BufferAccess::ShaderRead);
        draw.Read(arguments, rg::BufferAccess::Indirect);
        const rg::TextureRef target = draw.WriteColor(draw.CreateTexture(info), rhi::LoadOp::Clear, Black);
        draw.SetExecute([&scene, arguments](rg::PassContext& context) { RecordDraw(context.Commands(), scene, context.Buffer(arguments)); });
        XG_CHECK(store.Request(graph, 1, target, ColorFormat, Width, Height, 0, 0, Width, Height, "Pixels Readback"));
        XG_CHECK(store.RequestBuffer(graph, 2, list, 0, ListBytes, "List Readback"));
        XG_CHECK(store.RequestBuffer(graph, 3, arguments, 0, ArgumentBytes, "Arguments Readback"));
        const bool compiled = graph.Compile();
        XG_CHECK(compiled);
        if (!compiled)
        {
            std::printf("%s\n", graph.Dump().c_str());
            return;
        }
        rhi::CommandList* commands = device.BeginCommands();
        XG_CHECK(commands && executor.Execute(graph, *commands) && device.Submit(commands));
        for (uint32_t i = 0; i < rhi::FramesInFlight; ++i)
        {
            device.EndFrame();
            executor.EndFrame();
            store.Harvest();
        }
        const rg::ReadbackStore::Result* pixels = store.Latest(1);
        const rg::ReadbackStore::Result* values = store.Latest(2);
        const rg::ReadbackStore::Result* drawn = store.Latest(3);
        XG_CHECK(pixels && values && drawn && values->Data.size() == ListBytes && drawn->Data.size() == ArgumentBytes);
        if (pixels && values && drawn)
        {
            rhi::DrawIndexedArguments result;
            std::memcpy(&result, drawn->Data.data(), sizeof(result));
            CheckResults(pixels->Data.data(), Width * 4, reinterpret_cast<const uint32_t*>(values->Data.data()), result);
        }
    }

    // count random draws of random meshes and materials in a 80 unit cube, some without bounds, some editor-hidden.
    std::vector<SceneDraw> RandomDraws(RenderResources& resources, std::mt19937& random, uint32_t count, uint32_t meshes, uint32_t materials)
    {
        std::uniform_real_distribution<float> unit(-1.0f, 1.0f);
        for (uint32_t m = 0; m < meshes; ++m)
        {
            RenderMesh mesh;
            mesh.Vertices = { 1 };
            mesh.IndexCount = 3 * (m + 1);
            mesh.HasBounds = m % 7 != 3;
            for (int axis = 0; axis < 3; ++axis)
            {
                mesh.BoundsMin[axis] = -1.0f;
                mesh.BoundsMax[axis] = 1.5f;
            }
            resources.Meshes.push_back(mesh);
        }
        std::vector<SceneDraw> draws(count);
        for (SceneDraw& draw : draws)
        {
            draw = {};
            draw.Mesh = 1 + random() % meshes;
            draw.Material = random() % materials;
            const float angle = unit(random) * 3.0f;
            const float scale = 0.2f + std::fabs(unit(random));
            draw.World[0] = draw.World[10] = std::cos(angle) * scale;
            draw.World[2] = -(draw.World[8] = std::sin(angle) * scale);
            draw.World[5] = scale;
            for (int axis = 0; axis < 3; ++axis)
                draw.World[12 + axis] = unit(random) * 40.0f;
            draw.World[15] = 1.0f;
            draw.Flags = random() % 10 == 0 ? SceneDrawFlags::EditorHidden : SceneDrawFlags::None;
            draw.Layer = static_cast<uint32_t>(&draw - draws.data()) % 32;
        }
        return draws;
    }

    // Culls count random draws of meshes x materials through the graph, twice with the same buffers, and compares the lists
    // and arguments with the CPU's.
    void TestCulling(rhi::Device& device, const rhi::PipelineHandle pipelines[3], uint32_t count, uint32_t meshes, uint32_t materials)
    {
        std::mt19937 random(count * 31 + meshes);
        RenderResources resources;
        resources.Device = &device;
        resources.CullThreshold = 1;
        const std::vector<SceneDraw> draws = RandomDraws(resources, random, count, meshes, materials);
        rg::GpuScene scene;
        scene.Update(resources, draws);
        XG_CHECK(scene.Binned());
        const std::vector<rg::InstanceBin>& bins = scene.Bins();
        const Mat4x4 matrix = Mat4x4::LookAtLH(Vec3(3.0f, 4.0f, -10.0f), Vec3(0.0f, 0.0f, 5.0f), Vec3(0.0f, 1.0f, 0.0f))
            * Mat4x4::PerspectiveFovLH(1.0f, 1.6f, 0.1f, 40.0f);
        float viewProjection[16];
        std::memcpy(viewProjection, &matrix, sizeof(viewProjection));

        rg::CullBufferStore buffers(device);
        rg::GraphExecutor executor(device);
        rg::ReadbackStore store(device);
        uint32_t wrongArguments = 0;
        uint32_t wrongInstances = 0;
        uint32_t missing = 0;
        uint32_t visible = 0;
        for (uint32_t round = 0; round < 2; ++round)
        {
            shaders::CullConstants constants = {};
            rg::BuildCullPlanes(viewProjection, constants.Planes);
            constants.SlotCount = count;
            constants.BinCount = static_cast<uint32_t>(bins.size());
            const rg::DrawFilter filtered = { round == 0, round == 0 ? 0u : 0x80000401u };
            constants.SkipLayers = filtered.Layers;
            const uint32_t argumentBytes = static_cast<uint32_t>(rg::CullArgumentBytes(constants.BinCount));
            rg::CullBufferStore::Buffers target;
            XG_CHECK(buffers.Acquire(1, rg::CullWorkBytes(count), argumentBytes, target) && target.Created == (round == 0));
            constants.Instances = scene.BufferIndex() | (filtered.Hidden ? shaders::CullSkipHidden : 0u);
            constants.Slots = scene.SlotBufferIndex();
            constants.Bins = scene.BinBufferIndex();
            constants.Work = device.BufferIndex(target.Work);
            constants.Arguments = device.BufferIndex(target.Arguments);
            const rg::CullGroups groups = rg::CullGroupsOf(constants);

            rg::RenderGraph graph;
            graph.Reset(Width, Height);
            rg::BufferRef work = graph.ImportBuffer("Work", target.Work, target.WorkBytes, round == 0 ? rhi::BufferState::Undefined : rhi::BufferState::ShaderRead,
                rhi::BufferState::ShaderRead);
            rg::BufferRef arguments = graph.ImportBuffer("Arguments", target.Arguments, target.ArgumentBytes,
                round == 0 ? rhi::BufferState::Undefined : rhi::BufferState::Indirect, rhi::BufferState::Indirect);
            for (uint32_t step = 0; step < 3; ++step)
            {
                rg::PassBuilder pass = graph.AddPass("Cull", rg::PassType::Compute);
                work = pass.Write(work, rg::BufferAccess::StorageWrite);
                if (step == 2)
                    arguments = pass.Write(arguments, rg::BufferAccess::StorageWrite);
                const rhi::PipelineHandle pipeline = pipelines[step];
                const uint32_t size = step == 0 ? groups.Test : step == 1 ? groups.Count : groups.Compact;
                pass.SetExecute([pipeline, constants, size](rg::PassContext& context) {
                    context.Commands().BindPipeline(pipeline);
                    context.Commands().PushConstants(&constants, sizeof(constants));
                    context.Commands().Dispatch(size, 1, 1);
                });
            }
            XG_CHECK(store.RequestBuffer(graph, 1, arguments, 0, argumentBytes, "Arguments Readback"));
            XG_CHECK(store.RequestBuffer(graph, 2, work, 0, count * 4, "List Readback"));
            XG_CHECK(graph.Compile());
            rhi::CommandList* commands = device.BeginCommands();
            XG_CHECK(commands && executor.Execute(graph, *commands) && device.Submit(commands));
            for (uint32_t i = 0; i < rhi::FramesInFlight; ++i)
            {
                device.EndFrame();
                executor.EndFrame();
                store.Harvest();
            }
            const rg::ReadbackStore::Result* drawn = store.Latest(1);
            const rg::ReadbackStore::Result* list = store.Latest(2);
            XG_CHECK(drawn && list && drawn->Data.size() == argumentBytes && list->Data.size() == static_cast<size_t>(count) * 4);
            if (!drawn || !list)
                return;
            const uint32_t* listed = reinterpret_cast<const uint32_t*>(list->Data.data());
            std::vector<std::vector<uint32_t>> expected(bins.size());
            std::vector<rg::GpuInstance> instances(count);
            for (uint32_t i = 0; i < count; ++i)
            {
                const RenderMesh* mesh = resources.FindMesh(draws[i].Mesh);
                rg::GpuScene::BuildInstance(draws[i], mesh, nullptr, instances[i]);
                if (!filtered.Skips(instances[i].Flags)
                    && (!mesh->HasBounds || !rg::OutsidePlanes(constants.Planes, instances[i].BoundsMin, instances[i].BoundsMax)))
                    for (size_t b = 0; b < bins.size(); ++b)
                        if (bins[b].Count != 0 && bins[b].Mesh == draws[i].Mesh && bins[b].Material == draws[i].Material)
                        {
                            expected[b].push_back(i);
                            break;
                        }
            }
            for (size_t b = 0; b < bins.size(); ++b)
            {
                rhi::DrawIndexedArguments result;
                std::memcpy(&result, drawn->Data.data() + b * sizeof(result), sizeof(result));
                const uint32_t indexCount = resources.FindMesh(bins[b].Mesh)->IndexCount;
                wrongArguments += result.IndexCount == indexCount && result.InstanceCount == expected[b].size() && result.FirstIndex == 0
                    && result.VertexOffset == 0 && result.FirstInstance == 0 ? 0 : 1;
                const uint32_t kept = (std::min)(result.InstanceCount, bins[b].Count);
                const std::vector<uint32_t> found(listed + bins[b].First, listed + bins[b].First + kept);
                if (found != expected[b])
                {
                    ++wrongInstances;
                    for (uint32_t instance : expected[b])
                        missing += std::find(found.begin(), found.end(), instance) == found.end() ? 1 : 0;
                }
                visible += kept;
            }
            uint32_t hidden = 1;
            std::memcpy(&hidden, drawn->Data.data() + argumentBytes - sizeof(hidden), sizeof(hidden));
            XG_CHECK(hidden == 0);
        }
        std::printf("  culled %u draws in %zu bins: %u visible in two rounds\n", count, bins.size(), visible);
        XG_CHECK(wrongArguments == 0);
        XG_CHECK(wrongInstances == 0);
        XG_CHECK(missing == 0);
        scene.Release(resources);
    }

    // Both halves of occlusion culling over three frames of random draws against a made-up depth image: the pyramid, the
    // early and late lists, the remembered visibility and the hidden count have to be what the CPU works out.
    void TestOcclusion(rhi::Device& device, const rhi::PipelineHandle culls[3], rhi::PipelineHandle occlusion, rhi::PipelineHandle reduce, uint32_t count,
        uint32_t width, uint32_t height)
    {
        std::mt19937 random(count + width);
        RenderResources resources;
        resources.Device = &device;
        resources.CullThreshold = 1;
        const std::vector<SceneDraw> draws = RandomDraws(resources, random, count, 9, 4);
        rg::GpuScene scene;
        scene.Update(resources, draws);
        XG_CHECK(scene.Binned());
        std::vector<rg::GpuInstance> instances(count);
        for (uint32_t i = 0; i < count; ++i)
            rg::GpuScene::BuildInstance(draws[i], resources.FindMesh(draws[i].Mesh), nullptr, instances[i]);

        const std::vector<rg::PyramidLevel> levels = rg::PyramidLevels(width, height);
        const uint32_t pyramidBytes = static_cast<uint32_t>(rg::PyramidBytes(levels));
        const uint32_t imageBytes = width * height * 16;
        const rhi::TextureHandle image = device.CreateTexture({ width, height, 1, rhi::Format::R32G32B32A32Float, rhi::Format::Unknown,
            rhi::TextureUsage::Sampled | rhi::TextureUsage::CopyDst, "Verify Depth" });
        const rhi::BufferHandle upload = device.CreateBuffer({ imageBytes, rhi::BufferUsage::CopySrc, rhi::MemoryKind::Upload, "Verify Depth Upload" });
        XG_CHECK(image && upload);

        rg::CullBufferStore buffers(device);
        rg::GraphExecutor executor(device);
        rg::ReadbackStore store(device);
        std::vector<uint32_t> remembered(count, 0);
        uint32_t wrongTexels = 0;
        uint32_t wrongLists = 0;
        uint32_t wrongMemory = 0;
        uint32_t wrongHidden = 0;
        uint32_t totals[3] = {};
        for (uint32_t round = 0; round < 3; ++round)
        {
            const Mat4x4 matrix = Mat4x4::LookAtLH(Vec3(3.0f + round * 4.0f, 4.0f, -30.0f), Vec3(0.0f, 0.0f, 5.0f), Vec3(0.0f, 1.0f, 0.0f))
                * Mat4x4::PerspectiveFovLH(1.0f, static_cast<float>(width) / static_cast<float>(height), 0.1f, 100.0f);
            float viewProjection[16];
            std::memcpy(viewProjection, &matrix, sizeof(viewProjection));
            std::vector<float> depth(static_cast<size_t>(width) * height);
            for (uint32_t y = 0; y < height; ++y)
                for (uint32_t x = 0; x < width; ++x)
                    depth[y * width + x] = (x / 60 + y / 50 + round) % 3 == 0 ? 1.0f : 1.0f - 0.1f / (12.0f + (x / 60) * 4.0f);
            float* texels = static_cast<float*>(device.MappedPointer(upload));
            for (size_t i = 0; i < depth.size(); ++i)
                texels[i * 4] = depth[i];

            shaders::CullConstants constants = {};
            rg::BuildCullPlanes(viewProjection, constants.Planes);
            constants.SlotCount = count;
            constants.BinCount = static_cast<uint32_t>(scene.Bins().size());
            const rg::DrawFilter filtered = { true, 0x00010002u };
            constants.SkipLayers = filtered.Layers;
            constants.Instances = scene.BufferIndex() | (filtered.Hidden ? shaders::CullSkipHidden : 0u);
            constants.Slots = scene.SlotBufferIndex();
            constants.Bins = scene.BinBufferIndex();
            const uint32_t argumentBytes = static_cast<uint32_t>(rg::CullArgumentBytes(constants.BinCount));
            rg::CullBufferStore::Buffers lists[2];
            rg::CullBufferStore::OcclusionBuffers memory;
            XG_CHECK(buffers.Acquire(1, rg::CullWorkBytes(count), argumentBytes, lists[0]) && buffers.Acquire(2, rg::CullWorkBytes(count), argumentBytes, lists[1]));
            XG_CHECK(buffers.AcquireOcclusion(1, pyramidBytes, count * 4, memory) && memory.HistoryCreated == (round == 0));
            shaders::OcclusionConstants test = {};
            rg::SetPyramid(test, viewProjection, width, height, levels);
            test.Pyramid = device.BufferIndex(memory.Pyramid);
            test.History = device.BufferIndex(memory.History);
            test.TakeAll = memory.HistoryCreated ? 1u : 0u;

            rg::RenderGraph graph;
            graph.Reset(width, height);
            const rhi::BufferState before = round == 0 ? rhi::BufferState::Undefined : rhi::BufferState::ShaderRead;
            const rhi::BufferState beforeArguments = round == 0 ? rhi::BufferState::Undefined : rhi::BufferState::Indirect;
            rg::BufferRef pyramid = graph.ImportBuffer("Pyramid", memory.Pyramid, memory.PyramidBytes, before, rhi::BufferState::ShaderRead);
            rg::BufferRef history = graph.ImportBuffer("History", memory.History, memory.HistoryBytes, before, rhi::BufferState::ShaderRead);
            const uint32_t depthIndex = device.BindlessIndex(image);
            for (uint32_t late = 0; late < 2; ++late)
            {
                if (late == 1)
                {
                    rg::PassBuilder pass = graph.AddPass("Pyramid", rg::PassType::Compute);
                    pyramid = pass.Write(pyramid, rg::BufferAccess::StorageWrite);
                    pass.SetExecute([&levels, reduce, depthIndex, width, height, index = test.Pyramid, buffer = memory.Pyramid](rg::PassContext& context) {
                        rhi::CommandList& commands = context.Commands();
                        commands.BindPipeline(reduce);
                        shaders::PyramidConstants level = { index, depthIndex, 1, 0, 0, width, height, 0 };
                        for (const rg::PyramidLevel& target : levels)
                        {
                            if (level.FromDepth == 0)
                                commands.BufferBarrier(buffer, rhi::BufferState::Storage, rhi::BufferState::Storage);
                            level.TargetOffset = target.Offset;
                            commands.PushConstants(&level, sizeof(level));
                            commands.Dispatch((target.Width + 7) / 8, (target.Height + 7) / 8, 1);
                            level = { index, depthIndex, 0, target.Offset, 0, target.Width, target.Height, 0 };
                        }
                    });
                }
                test.Late = late;
                constants.Work = device.BufferIndex(lists[late].Work);
                constants.Arguments = device.BufferIndex(lists[late].Arguments);
                const rg::CullGroups groups = rg::CullGroupsOf(constants);
                rg::BufferRef work = graph.ImportBuffer("Work", lists[late].Work, lists[late].WorkBytes, before, rhi::BufferState::ShaderRead);
                rg::BufferRef arguments = graph.ImportBuffer("Arguments", lists[late].Arguments, lists[late].ArgumentBytes, beforeArguments, rhi::BufferState::Indirect);
                for (uint32_t step = 0; step < 3; ++step)
                {
                    rg::PassBuilder pass = graph.AddPass("Cull", rg::PassType::Compute);
                    work = pass.Write(work, rg::BufferAccess::StorageWrite);
                    if (step == 2)
                        arguments = pass.Write(arguments, rg::BufferAccess::StorageWrite);
                    if (step == 0 && late == 0)
                        pass.Read(history, rg::BufferAccess::ShaderRead);
                    if (step == 0 && late == 1)
                    {
                        pass.Read(pyramid, rg::BufferAccess::ShaderRead);
                        history = pass.Write(history, rg::BufferAccess::StorageWrite);
                    }
                    const rhi::PipelineHandle pipeline = step == 0 ? occlusion : culls[step];
                    const uint32_t size = step == 0 ? groups.Test : step == 1 ? groups.Count : groups.Compact;
                    pass.SetExecute([pipeline, constants, test, size](rg::PassContext& context) {
                        context.Commands().BindPipeline(pipeline);
                        context.Commands().SetConstants(&test, sizeof(test));
                        context.Commands().PushConstants(&constants, sizeof(constants));
                        context.Commands().Dispatch(size, 1, 1);
                    });
                }
                XG_CHECK(store.RequestBuffer(graph, 1 + late, arguments, 0, argumentBytes, "Arguments Readback"));
                XG_CHECK(store.RequestBuffer(graph, 3 + late, work, 0, count * 4, "List Readback"));
            }
            XG_CHECK(store.RequestBuffer(graph, 5, pyramid, 0, pyramidBytes, "Pyramid Readback"));
            XG_CHECK(store.RequestBuffer(graph, 6, history, 0, count * 4, "History Readback"));
            XG_CHECK(graph.Compile());
            rhi::CommandList* commands = device.BeginCommands();
            commands->TextureBarrier(image, round == 0 ? rhi::TextureState::Undefined : rhi::TextureState::ShaderRead, rhi::TextureState::CopyDst);
            commands->CopyBufferToTexture(upload, 0, image, 0, 0, 0, width, height);
            commands->TextureBarrier(image, rhi::TextureState::CopyDst, rhi::TextureState::ShaderRead);
            XG_CHECK(executor.Execute(graph, *commands) && device.Submit(commands));
            for (uint32_t i = 0; i < rhi::FramesInFlight; ++i)
            {
                device.EndFrame();
                executor.EndFrame();
                store.Harvest();
            }

            std::vector<float> expected(pyramidBytes / sizeof(float), 0.0f);
            for (size_t l = 0; l < levels.size(); ++l)
                for (uint32_t y = 0; y < height; ++y)
                    for (uint32_t x = 0; x < width; ++x)
                    {
                        float& texel = expected[levels[l].Offset / sizeof(float) + (y >> (l + 1)) * levels[l].Width + (x >> (l + 1))];
                        texel = (std::max)(texel, depth[y * width + x]);
                    }
            const rg::ReadbackStore::Result* results[7] = {};
            for (uint32_t key = 1; key < 7; ++key)
                results[key] = store.Latest(key);
            XG_CHECK(results[1] && results[2] && results[3] && results[4] && results[5] && results[6]);
            if (!results[1] || !results[2] || !results[3] || !results[4] || !results[5] || !results[6])
                break;
            const float* built = reinterpret_cast<const float*>(results[5]->Data.data());
            for (size_t i = 0; i < expected.size(); ++i)
                wrongTexels += built[i] == expected[i] ? 0 : 1;

            uint32_t hidden = 0;
            std::vector<uint32_t> wanted[2];
            wanted[0].assign(count, 0);
            wanted[1].assign(count, 0);
            for (uint32_t i = 0; i < count; ++i)
            {
                const bool bounded = resources.FindMesh(draws[i].Mesh)->HasBounds;
                const bool inView = !filtered.Skips(instances[i].Flags)
                    && (!bounded || !rg::OutsidePlanes(constants.Planes, instances[i].BoundsMin, instances[i].BoundsMax));
                const bool behind = inView && bounded && rg::BehindPyramid(test, expected.data(), instances[i].BoundsMin, instances[i].BoundsMax);
                const bool early = inView && (round == 0 || remembered[i] == 1);
                wanted[0][i] = early ? 1 : 0;
                wanted[1][i] = inView && !behind && !early ? 1 : 0;
                hidden += behind && !early ? 1 : 0;
                remembered[i] = inView && !behind ? 1 : 0;
            }
            const uint32_t* memories = reinterpret_cast<const uint32_t*>(results[6]->Data.data());
            for (uint32_t i = 0; i < count; ++i)
                wrongMemory += memories[i] == remembered[i] ? 0 : 1;
            for (uint32_t late = 0; late < 2; ++late)
            {
                const uint32_t* listed = reinterpret_cast<const uint32_t*>(results[3 + late]->Data.data());
                std::vector<uint32_t> found(count, 0);
                for (size_t b = 0; b < scene.Bins().size(); ++b)
                {
                    rhi::DrawIndexedArguments drawn;
                    std::memcpy(&drawn, results[1 + late]->Data.data() + b * sizeof(drawn), sizeof(drawn));
                    for (uint32_t i = 0; i < (std::min)(drawn.InstanceCount, scene.Bins()[b].Count); ++i)
                        ++found[(std::min)(listed[scene.Bins()[b].First + i], count - 1)];
                    totals[late] += drawn.InstanceCount;
                }
                for (uint32_t i = 0; i < count; ++i)
                    wrongLists += found[i] == wanted[late][i] ? 0 : 1;
            }
            uint32_t counted = 0;
            std::memcpy(&counted, results[2]->Data.data() + argumentBytes - sizeof(counted), sizeof(counted));
            wrongHidden += counted == hidden ? 0 : 1;
            totals[2] += counted;
        }
        std::printf("  occlusion of %u draws at %ux%u: %u early, %u late, %u hidden in three frames\n", count, width, height, totals[0], totals[1], totals[2]);
        XG_CHECK(wrongTexels == 0);
        XG_CHECK(wrongLists == 0);
        XG_CHECK(wrongMemory == 0);
        XG_CHECK(wrongHidden == 0);
        XG_CHECK(count < 1000 || (totals[1] > 0 && totals[2] > 0));
        device.DestroyTexture(image);
        device.DestroyBuffer(upload);
        scene.Release(resources);
    }

    // What one run of the renderer drew: a hash per frame, and the last statistics.
    struct Pictures
    {
        std::vector<uint64_t> Hashes;
        std::vector<uint8_t> Last;
        // Every frame's pixels, one after the other (PictureOptions::Keep).
        std::vector<uint8_t> All;
        uint64_t Occluded = 0;
        uint64_t Drawn = 0;
        uint32_t Lists = 0;
        // By meshlet: the triangles in view, those drawn, and the frames that drew any.
        uint64_t MeshletTriangles = 0;
        uint64_t MeshletTrianglesDrawn = 0;
        uint32_t MeshletFrames = 0;
    };

    // The town's light: the fixed editor light, only sunlight, or mostly ambient light.
    enum class PictureLights : uint8_t { Editor = 0, Sun, Ambient };

    // Which pictures DrawPictures makes. Balls: detailed meshes with meshlets among the boxes; Boxes: the town itself.
    struct PictureOptions
    {
        // Every draw gets a layer. The camera leaves IgnoredLayers out; Omit: their draws are taken away instead.
        uint32_t IgnoredLayers = 0;
        bool Omit = false;
        const char* Base = "xg.Forward";
        bool Orthographic = false;
        bool Occlusion = true;
        bool Boxes = true;
        bool Balls = false;
        bool Meshlets = false;
        // XG_RENDER_MESHLET_MB.
        const char* IndexMB = "128";
        bool Keep = false;
        RenderViewDebugMode Debug = RenderViewDebugMode::None;
        PictureLights Lights = PictureLights::Editor;
        bool AmbientOcclusion = false;
        // Its Bounce Light.
        float BounceLight = 0.0f;
    };

    // A bumpy closed ball of around x down patches, each a meshlet of 7 x 7 quads.
    struct Ball
    {
        std::vector<shaders::SceneLitVertex> Vertices;
        std::vector<uint32_t> Indices;
        std::vector<MeshletDesc> Meshlets;
        std::vector<uint32_t> MeshletVertices;
        std::vector<uint8_t> MeshletTriangles;
    };

    Ball MakeBall(uint32_t around, uint32_t down)
    {
        Ball ball;
        const uint32_t columns = around * 7;
        const uint32_t rows = down * 7;
        for (uint32_t row = 0; row <= rows; ++row)
            for (uint32_t column = 0; column <= columns; ++column)
            {
                const float a = 6.2831853f * static_cast<float>(column % columns) / static_cast<float>(columns);
                const float b = 3.1415927f * static_cast<float>(row) / static_cast<float>(rows);
                const float n[3] = { std::sin(b) * std::cos(a), std::cos(b), std::sin(b) * std::sin(a) };
                const float size = 0.5f + 0.03f * std::sin(a * 6.0f) * std::sin(b * 9.0f);
                ball.Vertices.push_back({ n[0] * size, n[1] * size, n[2] * size, n[0], n[1], n[2], 1.0f, 0.0f, 0.0f, 1.0f, a, b,
                    Color32(static_cast<uint8_t>(100 + column * 37 % 150), static_cast<uint8_t>(100 + row * 53 % 150), 200, 255) });
            }
        for (uint32_t patch = 0; patch < around * down; ++patch)
        {
            const uint32_t left = patch % around * 7;
            const uint32_t top = patch / around * 7;
            MeshletDesc meshlet = {};
            meshlet.VertexOffset = static_cast<uint32_t>(ball.MeshletVertices.size());
            meshlet.VertexCount = 64;
            meshlet.TriangleOffset = static_cast<uint32_t>(ball.MeshletTriangles.size() / 3);
            meshlet.TriangleCount = 98;
            float low[3] = { 1e9f, 1e9f, 1e9f };
            float high[3] = { -1e9f, -1e9f, -1e9f };
            for (uint32_t v = 0; v < 64; ++v)
            {
                ball.MeshletVertices.push_back((top + v / 8) * (columns + 1) + left + v % 8);
                const shaders::SceneLitVertex& vertex = ball.Vertices[ball.MeshletVertices.back()];
                const float position[3] = { vertex.X, vertex.Y, vertex.Z };
                for (int axis = 0; axis < 3; ++axis)
                {
                    low[axis] = (std::min)(low[axis], position[axis]);
                    high[axis] = (std::max)(high[axis], position[axis]);
                }
            }
            for (int axis = 0; axis < 3; ++axis)
                meshlet.Center[axis] = (low[axis] + high[axis]) * 0.5f;
            for (uint32_t v = 0; v < 64; ++v)
            {
                const shaders::SceneLitVertex& vertex = ball.Vertices[ball.MeshletVertices[meshlet.VertexOffset + v]];
                const float x = vertex.X - meshlet.Center[0], y = vertex.Y - meshlet.Center[1], z = vertex.Z - meshlet.Center[2];
                meshlet.Radius = (std::max)(meshlet.Radius, std::sqrt(x * x + y * y + z * z));
            }
            for (uint32_t quad = 0; quad < 49; ++quad)
            {
                const uint8_t corner = static_cast<uint8_t>(quad / 7 * 8 + quad % 7);
                for (const int step : { 0, 1, 9, 0, 9, 8 })
                {
                    ball.MeshletTriangles.push_back(static_cast<uint8_t>(corner + step));
                    ball.Indices.push_back(ball.MeshletVertices[meshlet.VertexOffset + corner + step]);
                }
            }
            ball.Meshlets.push_back(meshlet);
        }
        return ball;
    }

    uint64_t CreateBall(RendererCore& renderer, const Ball& ball)
    {
        const MeshDesc mesh = { static_cast<int32_t>(ball.Vertices.size()), static_cast<int32_t>(sizeof(shaders::SceneLitVertex)), ball.Vertices.data(),
            static_cast<int32_t>(ball.Indices.size()), IndexFormat::UInt32, ball.Indices.data() };
        const MeshletsDesc meshlets = { sizeof(MeshletsDesc), static_cast<uint32_t>(ball.Meshlets.size()), ball.Meshlets.data(), ball.MeshletVertices.data(),
            ball.MeshletTriangles.data(), static_cast<uint32_t>(ball.MeshletVertices.size()), static_cast<uint32_t>(ball.MeshletTriangles.size()) };
        return renderer.CreateMeshWithMeshlets(&mesh, &meshlets);
    }

    // device.surface.hlsl: the first parameters times the vertex colour.
    uint64_t CreateSurface(RendererCore& renderer, ShaderPassTags tags = ShaderPassTags::Default, bool withGBuffer = true)
    {
        const bool dxil = renderer.GetShaderFormat() == ShaderFormat::DXIL;
        const Shader vertex = dxil ? Shader(_dxilXGForwardVS) : Shader(_spvXGForwardVS);
        const Shader pixel = dxil ? Shader(_dxilXGForwardPS) : Shader(_spvXGForwardPS);
        const Shader shadow = dxil ? Shader(_dxilXGShadowVS) : Shader(_spvXGShadowVS);
        const Shader gbuffer = dxil ? Shader(_dxilXGGBufferPS) : Shader(_spvXGGBufferPS);
        SurfaceShaderDesc surface = {};
        surface.Size = sizeof(surface);
        surface.Tags = tags;
        surface.VS = vertex.Code().Code;
        surface.VSSize = vertex.Code().Size;
        surface.PS = pixel.Code().Code;
        surface.PSSize = pixel.Code().Size;
        surface.ShadowVS = shadow.Code().Code;
        surface.ShadowVSSize = shadow.Code().Size;
        if (withGBuffer)
        {
            surface.GBufferPS = gbuffer.Code().Code;
            surface.GBufferPSSize = gbuffer.Code().Size;
        }
        return renderer.CreateSurfaceShader(&surface);
    }

    // A cube of edge 1 around the origin, each side split into split x split squares.
    uint64_t CreateSplitBox(RendererCore& renderer, uint32_t split)
    {
        std::vector<shaders::SceneLitVertex> vertices;
        std::vector<uint32_t> indices;
        for (int face = 0; face < 6; ++face)
        {
            const int axis = face / 2;
            const float side = face % 2 == 0 ? 1.0f : -1.0f;
            const uint32_t first = static_cast<uint32_t>(vertices.size());
            for (uint32_t i = 0; i < (split + 1) * (split + 1); ++i)
            {
                const float u = static_cast<float>(i % (split + 1)) / static_cast<float>(split);
                const float v = static_cast<float>(i / (split + 1)) / static_cast<float>(split);
                float p[3] = {};
                p[axis] = side * 0.5f;
                p[(axis + 1) % 3] = (u - 0.5f) * side;
                p[(axis + 2) % 3] = v - 0.5f;
                float n[3] = {};
                n[axis] = side;
                vertices.push_back({ p[0], p[1], p[2], n[0], n[1], n[2], 1.0f, 0.0f, 0.0f, 1.0f, u, v, Color32(255, 200, 255, 255) });
            }
            for (uint32_t i = 0; i < split * split; ++i)
            {
                const uint32_t corner = first + i / split * (split + 1) + i % split;
                for (const uint32_t index : { 0u, 1u, split + 2, 0u, split + 2, split + 1 })
                    indices.push_back(corner + index);
            }
        }
        const MeshDesc mesh = { static_cast<int32_t>(vertices.size()), static_cast<int32_t>(sizeof(shaders::SceneLitVertex)), vertices.data(),
            static_cast<int32_t>(indices.size()), IndexFormat::UInt32, indices.data() };
        return renderer.CreateMesh(&mesh);
    }

    // A cube of edge 1 around the origin, its corners in shades of green or all white.
    uint64_t CreateBox(RendererCore& renderer, bool white = false)
    {
        std::vector<shaders::SceneLitVertex> vertices;
        std::vector<uint16_t> indices;
        for (int face = 0; face < 6; ++face)
        {
            const int axis = face / 2;
            const float side = face % 2 == 0 ? 1.0f : -1.0f;
            for (int corner = 0; corner < 4; ++corner)
            {
                float p[3] = {};
                p[axis] = side * 0.5f;
                p[(axis + 1) % 3] = (corner & 1 ? 0.5f : -0.5f) * side;
                p[(axis + 2) % 3] = corner & 2 ? 0.5f : -0.5f;
                float n[3] = {};
                n[axis] = side;
                vertices.push_back({ p[0], p[1], p[2], n[0], n[1], n[2], 1.0f, 0.0f, 0.0f, 1.0f, corner & 1 ? 1.0f : 0.0f, corner & 2 ? 1.0f : 0.0f,
                    Color32(255, white ? uint8_t(255) : static_cast<uint8_t>(120 + corner * 40), 255, 255) });
            }
            const uint16_t first = static_cast<uint16_t>(face * 4);
            for (uint16_t index : { 0, 1, 3, 0, 3, 2 })
                indices.push_back(static_cast<uint16_t>(first + index));
        }
        const MeshDesc mesh = { static_cast<int32_t>(vertices.size()), static_cast<int32_t>(sizeof(shaders::SceneLitVertex)), vertices.data(),
            static_cast<int32_t>(indices.size()), IndexFormat::UInt16, indices.data() };
        return renderer.CreateMesh(&mesh);
    }

    constexpr uint32_t PictureFrames = 72;

    // Draws a town of 6,000 boxes (tall ones hiding most others, a few hundred moving) while the camera turns 11 degrees a
    // frame, jumps to another street twice and stands still at the end.
    template <typename DeviceType, typename... Arguments>
    Pictures DrawPictures(const char* name, const PictureOptions& options, Arguments&&... arguments)
    {
        Pictures pictures;
        _putenv_s("XG_RENDER_OCCLUSION", options.Occlusion ? "1" : "0");
        _putenv_s("XG_RENDER_MESHLETS", options.Meshlets ? "1" : "0");
        _putenv_s("XG_RENDER_MESHLETS_MIN", "2");
        _putenv_s("XG_RENDER_MESHLET_TRIANGLES", "1");
        _putenv_s("XG_RENDER_MESHLET_MB", options.IndexMB);
        HiddenWindow window;
        RendererCore renderer(xgMakeUnique<DeviceType>(std::forward<Arguments>(arguments)...), name);
        const bool ready = renderer.Initialize(window);
        XG_CHECK(ready);
        if (!ready)
            return pictures;
        const uint64_t shader = CreateSurface(renderer);
        uint64_t materials[4] = {};
        for (uint32_t i = 1; i < 4; ++i)
        {
            MaterialDesc desc = {};
            desc.Shader = shader;
            desc.Params[0] = i == 1 ? 1.0f : 0.2f;
            desc.Params[1] = i == 2 ? 1.0f : 0.3f;
            desc.Params[2] = i == 3 ? 1.0f : 0.4f;
            materials[i] = renderer.CreateMaterial(&desc);
        }
        const uint64_t box = CreateBox(renderer);
        const uint64_t view = renderer.CreateRenderView(480, 270);
        XG_CHECK(shader && materials[1] && materials[2] && materials[3] && box && view);
        XG_CHECK(renderer.SetRenderBasePipeline(rg::AllViewKinds, options.Base));
        renderer.SetRenderViewFlags(view, static_cast<RenderViewFlags>(static_cast<uint32_t>(RenderViewFlags::PlayerView) | static_cast<uint32_t>(RenderViewFlags::HideEditorHidden)));
        if (options.Debug != RenderViewDebugMode::None)
        {
            RenderViewDebug debug = {};
            debug.Size = sizeof(debug);
            debug.Mode = static_cast<uint32_t>(options.Debug);
            renderer.SetRenderViewDebug(view, &debug);
        }
        if (options.Orthographic)
            renderer.SetRenderViewProjection(view, 9.0f);
        if (options.Lights != PictureLights::Editor)
        {
            const bool sun = options.Lights == PictureLights::Sun;
            SceneLight lights[2] = {};
            lights[0].Type = LightType::Ambient;
            lights[0].Color[0] = lights[0].Color[1] = lights[0].Color[2] = sun ? 0.0f : 0.7f;
            lights[1].Type = LightType::Directional;
            lights[1].Direction[0] = 0.4f;
            lights[1].Direction[1] = -0.8f;
            lights[1].Direction[2] = 0.45f;
            lights[1].Color[0] = lights[1].Color[1] = lights[1].Color[2] = sun ? 0.9f : 0.2f;
            renderer.SetSceneLights(lights, 2);
        }
        if (options.AmbientOcclusion)
        {
            XG_RenderFeatureDesc feature = {};
            feature.Size = sizeof(feature);
            feature.Gap = XG_RenderGapDefault;
            const uint64_t added = renderer.AddRenderFeature(XG_RenderBuiltinOwner, renderer.FindRenderFeatureType("xg.AmbientOcclusion"), &feature);
            constexpr uint32_t bounceLight = 40;
            XG_CHECK(added != 0 && renderer.SetRenderFeatureSettings(added, bounceLight, &options.BounceLight, sizeof(float)));
        }

        std::mt19937 random(5);
        std::uniform_real_distribution<float> unit(-1.0f, 1.0f);
        std::vector<SceneDraw> draws(options.Boxes ? 6000 : 0);
        for (uint32_t i = 0; i < draws.size(); ++i)
        {
            SceneDraw& draw = draws[i];
            draw = {};
            draw.Mesh = box;
            draw.Material = materials[random() % 4];
            const bool tall = i % 12 == 0;
            draw.World[0] = tall ? 4.0f : 0.5f + 0.3f * unit(random);
            draw.World[5] = tall ? 9.0f + 3.0f * unit(random) : 0.5f + 0.3f * unit(random);
            draw.World[10] = tall ? 4.0f : 0.5f + 0.3f * unit(random);
            draw.World[12] = unit(random) * 60.0f;
            draw.World[13] = tall ? 3.0f : 1.0f + unit(random);
            draw.World[14] = unit(random) * 60.0f;
            draw.World[15] = 1.0f;
            draw.Flags = i % 40 == 7 ? SceneDrawFlags::EditorHidden : SceneDrawFlags::None;
        }
        const uint64_t balls[2] = { options.Balls ? CreateBall(renderer, MakeBall(12, 6)) : 0, options.Balls ? CreateBall(renderer, MakeBall(5, 3)) : 0 };
        XG_CHECK(!options.Balls || (balls[0] && balls[1]));
        for (uint32_t i = 0; options.Balls && i < 220; ++i)
        {
            SceneDraw draw = {};
            draw.Mesh = balls[i % 3 == 0 ? 1 : 0];
            draw.Material = materials[random() % 4];
            const float size = 1.0f + 2.0f * std::fabs(unit(random));
            for (int k = 0; k < 11; ++k)
                draw.World[k] = k % 5 == 0 ? size * (0.6f + 0.5f * std::fabs(unit(random))) : k % 4 == 3 ? 0.0f : 0.4f * size * unit(random);
            draw.World[12] = unit(random) * 40.0f;
            draw.World[13] = 1.0f + unit(random);
            draw.World[14] = unit(random) * 40.0f;
            draw.World[15] = 1.0f;
            draw.Flags = i % 20 == 7 ? SceneDrawFlags::EditorHidden : SceneDrawFlags::None;
            draws.push_back(draw);
        }
        for (uint32_t i = 0; i < draws.size(); ++i)
        {
            draws[i].Layer = i % 32;
            if (options.Omit && (options.IgnoredLayers >> draws[i].Layer & 1u) != 0)
                draws[i] = {};
        }
        std::vector<uint32_t> slots(draws.size());
        for (uint32_t i = 0; i < slots.size(); ++i)
            slots[i] = i;
        renderer.UpdateSceneDraws(slots.data(), draws.data(), static_cast<uint32_t>(draws.size()), static_cast<uint32_t>(draws.size()));

        pictures.Last.resize(480 * 270 * 4);
        for (uint32_t frame = 0; frame < PictureFrames; ++frame)
        {
            const float turn = static_cast<float>((std::min)(frame, 60u)) * 0.19f;
            const float place = frame < 24 ? 0.0f : frame < 48 ? 23.0f : -31.0f;
            RenderViewCamera camera = {};
            camera.Eye = Vec3(place, 1.7f, place * 0.4f);
            camera.Target = Vec3(place + std::sin(turn), 1.7f + 0.2f * std::sin(turn * 0.7f), place * 0.4f + std::cos(turn));
            camera.Up = Vec3(0.0f, 1.0f, 0.0f);
            camera.FovY = 1.1f;
            camera.NearZ = 0.1f;
            camera.FarZ = 200.0f;
            camera.ClearColor = Color(0.1f, 0.2f, 0.3f, 1.0f);
            camera.IgnoredLayers = options.Omit ? 0u : options.IgnoredLayers;
            renderer.SetRenderViewCamera(view, &camera);
            std::vector<uint32_t> moved;
            std::vector<SceneDraw> changed;
            for (uint32_t i = 0; frame < 60 && i < draws.size(); i += 17)
            {
                draws[i].World[12] += 0.4f * std::sin(static_cast<float>(i + frame));
                moved.push_back(i);
                changed.push_back(draws[i]);
            }
            renderer.UpdateSceneDraws(moved.data(), changed.data(), static_cast<uint32_t>(moved.size()), static_cast<uint32_t>(draws.size()));
            renderer.SubmitUI(nullptr);
            renderer.Render();
            XG_CHECK(renderer.ReadRenderView(view, pictures.Last.data(), pictures.Last.size()));
            uint64_t hash = 14695981039346656037ull;
            for (uint8_t value : pictures.Last)
                hash = (hash ^ value) * 1099511628211ull;
            pictures.Hashes.push_back(hash);
            if (options.Keep)
                pictures.All.insert(pictures.All.end(), pictures.Last.begin(), pictures.Last.end());
            RenderStats stats = {};
            stats.Size = sizeof(stats);
            if (renderer.GetRenderStats(&stats))
            {
                pictures.Occluded += stats.Occluded;
                pictures.Drawn += stats.Draws;
                pictures.Lists = stats.GpuCulledLists;
                pictures.MeshletTriangles += stats.MeshletTriangles;
                pictures.MeshletTrianglesDrawn += stats.MeshletTrianglesDrawn;
                pictures.MeshletFrames += stats.MeshletTrianglesDrawn != 0 ? 1 : 0;
            }
        }
        return pictures;
    }

    template <typename DeviceType, typename... Arguments>
    void TestPictures(const char* name, Arguments&&... arguments)
    {
        const int problems = _problems;
        for (int variant = 0; variant < 3; ++variant)
        {
            PictureOptions options;
            options.Base = variant == 1 ? "xg.Deferred" : "xg.Forward";
            options.Orthographic = variant == 2;
            options.Occlusion = false;
            const Pictures off = DrawPictures<DeviceType>(name, options, arguments...);
            options.Occlusion = true;
            const Pictures on = DrawPictures<DeviceType>(name, options, arguments...);
            uint32_t different = 0;
            for (size_t i = 0; i < (std::min)(off.Hashes.size(), on.Hashes.size()); ++i)
                different += off.Hashes[i] == on.Hashes[i] ? 0 : 1;
            uint64_t pictureHash = 14695981039346656037ull;
            for (uint64_t hash : off.Hashes)
                pictureHash = (pictureHash ^ hash) * 1099511628211ull;
            std::vector<uint64_t> unique = off.Hashes;
            std::sort(unique.begin(), unique.end());
            unique.erase(std::unique(unique.begin(), unique.end()), unique.end());
            std::printf("  %s%s: %u of %zu frames differ with occlusion culling; meshes drawn per frame %llu, without %llu; pictures %016llx\n", options.Base,
                variant == 2 ? " orthographic" : "", different, on.Hashes.size(), static_cast<unsigned long long>(on.Drawn / PictureFrames),
                static_cast<unsigned long long>(off.Drawn / PictureFrames), static_cast<unsigned long long>(pictureHash));
            XG_CHECK(on.Hashes.size() == PictureFrames && off.Hashes.size() == PictureFrames);
            XG_CHECK(different == 0);
            XG_CHECK(unique.size() > 50 && unique.size() <= 61);
            XG_CHECK(on.Lists == 1 && off.Lists == 1);
            XG_CHECK(off.Occluded == 0 && on.Occluded > 0 && on.Drawn < off.Drawn);
        }
        XG_CHECK(_problems == problems);
    }

    // A camera that leaves layers out draws what it would without their draws: culled on the GPU (with and without occlusion
    // culling) and on the CPU, forward and deferred.
    template <typename DeviceType, typename... Arguments>
    void TestCameraLayers(const char* name, int only, Arguments&&... arguments)
    {
        for (int variant = 0; variant < 4; ++variant)
        {
            if (only >= 0 && only != variant)
                continue;
            PictureOptions options;
            options.Base = variant == 1 ? "xg.Deferred" : "xg.Forward";
            options.Occlusion = variant < 2;
            options.Balls = options.Meshlets = variant == 0;
            if (variant == 3)
                _putenv_s("XG_RENDER_GPU_CULLING", "0");
            const Pictures all = DrawPictures<DeviceType>(name, options, arguments...);
            options.IgnoredLayers = 0x8000F00Fu;
            const Pictures left = DrawPictures<DeviceType>(name, options, arguments...);
            options.Omit = true;
            const Pictures without = DrawPictures<DeviceType>(name, options, arguments...);
            _putenv_s("XG_RENDER_GPU_CULLING", "");
            uint32_t different = 0;
            uint32_t changed = 0;
            for (size_t i = 0; i < (std::min)(left.Hashes.size(), without.Hashes.size()); ++i)
            {
                different += left.Hashes[i] == without.Hashes[i] ? 0 : 1;
                changed += left.Hashes[i] == all.Hashes[i] ? 0 : 1;
            }
            std::printf("  %s %s: %u of %zu frames differ from the scene without those layers, %u from the whole one\n", options.Base,
                variant == 3 ? "CPU culling" : options.Occlusion ? "occlusion culling" : "GPU culling", different, left.Hashes.size(), changed);
            XG_CHECK(left.Hashes.size() == PictureFrames && different == 0 && changed > PictureFrames * 3 / 4);
            XG_CHECK(variant == 3 ? left.Lists == 0 : left.Lists == 1);
        }
    }

    // The pixels that differ between two runs, and the most any channel does.
    struct Difference
    {
        uint32_t Pixels = 0;
        int Most = 0;
    };

    Difference Compare(const Pictures& a, const Pictures& b)
    {
        Difference difference;
        for (size_t i = 0; i + 3 < (std::min)(a.All.size(), b.All.size()); i += 4)
        {
            int most = 0;
            for (size_t c = 0; c < 4; ++c)
                most = (std::max)(most, std::abs(static_cast<int>(a.All[i + c]) - static_cast<int>(b.All[i + c])));
            difference.Pixels += most != 0 ? 1 : 0;
            difference.Most = (std::max)(difference.Most, most);
        }
        return difference;
    }

    // Every frame of the town with detailed meshes, drawn by meshlet, has to be the picture of drawing them whole.
    template <typename DeviceType, typename... Arguments>
    void TestMeshletPictures(const char* name, int only, Arguments&&... arguments)
    {
        struct Variant
        {
            const char* Label;
            PictureOptions Options;
        };
        std::vector<Variant> variants(10);
        variants[0].Label = "forward";
        variants[1].Label = "deferred";
        variants[1].Options.Base = "xg.Deferred";
        variants[2].Label = "orthographic";
        variants[2].Options.Orthographic = true;
        variants[3].Label = "index list too small";
        variants[3].Options.IndexMB = "1";
        variants[4].Label = "few meshes";
        variants[4].Options.Boxes = false;
        variants[5].Label = "overdraw view";
        variants[5].Options.Debug = RenderViewDebugMode::Overdraw;
        variants[6].Label = "wireframe view";
        variants[6].Options.Debug = RenderViewDebugMode::Wireframe;
        variants[7].Label = "lit wireframe view";
        variants[7].Options.Debug = RenderViewDebugMode::LitWireframe;
        variants[8].Label = "texture density view";
        variants[8].Options.Debug = RenderViewDebugMode::TextureDensity;
        variants[9].Label = "lit edges view";
        variants[9].Options.Debug = RenderViewDebugMode::LitEdges;
        const int problems = _problems;
        for (Variant& variant : variants)
        {
            if (only >= 0 && &variant != &variants[static_cast<size_t>(only) % variants.size()])
                continue;
            PictureOptions& options = variant.Options;
            options.Balls = true;
            options.Keep = true;
            const Pictures off = DrawPictures<DeviceType>(name, options, arguments...);
            options.Meshlets = true;
            const Pictures on = DrawPictures<DeviceType>(name, options, arguments...);
            options.Meshlets = false;
            options.Occlusion = false;
            const Pictures order = DrawPictures<DeviceType>(name, options, arguments...);
            const Difference byOrder = Compare(off, order);
            const Difference byMeshlet = Compare(off, on);
            std::printf("  %s: whole in another order %u pixels (most %d), by meshlet %u (most %d)\n", variant.Label, byOrder.Pixels, byOrder.Most, byMeshlet.Pixels, byMeshlet.Most);
            uint32_t different = 0;
            for (size_t i = 0; i < (std::min)(off.Hashes.size(), on.Hashes.size()); ++i)
                different += off.Hashes[i] == on.Hashes[i] ? 0 : 1;
            std::printf("  %s: %u of %zu frames differ by meshlet; %llu of %llu triangles in view drawn per frame\n", variant.Label, different, on.Hashes.size(),
                static_cast<unsigned long long>(on.MeshletTrianglesDrawn / PictureFrames), static_cast<unsigned long long>(on.MeshletTriangles / PictureFrames));
            XG_CHECK(on.Hashes.size() == PictureFrames && off.Hashes.size() == PictureFrames);
            XG_CHECK(different == 0);
            XG_CHECK(off.MeshletTriangles == 0);
            if (options.Debug != RenderViewDebugMode::None)
                XG_CHECK(on.MeshletTriangles == 0);
            else
                XG_CHECK(on.MeshletFrames > 60 && on.MeshletTrianglesDrawn < on.MeshletTriangles);
        }
        XG_CHECK(_problems == problems);
    }

    // Boxes with textures of known sizes on every side: what GetRenderViewDensity measures of them in every debug view mode, with a
    // perspective and an orthographic camera, and that measuring leaves the picture as it is.
    template <typename DeviceType, typename... Arguments>
    void TestDensity(const char* name, Arguments&&... arguments)
    {
        const int problems = _problems;
        HiddenWindow window;
        RendererCore renderer(xgMakeUnique<DeviceType>(std::forward<Arguments>(arguments)...), name);
        const bool ready = renderer.Initialize(window);
        XG_CHECK(ready);
        if (!ready)
            return;
        const uint64_t shader = CreateSurface(renderer);
        auto material = [&](int32_t width, int32_t height) {
            MaterialDesc desc = {};
            desc.Shader = shader;
            desc.Params[0] = desc.Params[1] = desc.Params[2] = 0.6f;
            if (width > 0)
            {
                const std::vector<uint8_t> texels(static_cast<size_t>(width) * height * 4, 200);
                const TextureMip mip = { texels.data(), texels.size(), static_cast<uint32_t>(width) * 4 };
                TextureDesc picture = {};
                picture.Width = width;
                picture.Height = height;
                picture.Format = TextureFormat::RGBA8;
                picture.MipCount = 1;
                desc.Textures[0] = renderer.CreateTexture(&picture, &mip);
                XG_CHECK(desc.Textures[0] != 0);
            }
            return renderer.CreateMaterial(&desc);
        };
        struct Expected
        {
            uint64_t Material;
            float Position[3];
            float Size;
            float Turn;
            bool Hidden;
            // 0: not in the results.
            float TexelsPerMetre;
            int32_t Width;
        };
        const uint64_t square = material(512, 512);
        const Expected boxes[] = {
            { square, { -3.0f, 0.0f, 0.0f }, 1.0f, 0.0f, false, 512.0f, 512 },
            { material(256, 256), { 0.0f, 0.0f, 10.0f }, 2.0f, 0.0f, false, 128.0f, 256 },
            { material(1024, 256), { 3.0f, 0.0f, 0.0f }, 1.0f, 0.0f, false, 512.0f, 1024 },
            { square, { 0.0f, 0.0f, -4.0f }, 1.0f, 0.0f, true, 0.0f, 0 },
            { 0, { 0.0f, 0.0f, 0.0f }, 0.0f, 0.0f, false, 0.0f, 0 },
            { square, { 0.0f, 2.5f, 2.0f }, 1.0f, 0.9f, false, 512.0f, 512 },
            { material(0, 0), { 0.0f, -2.5f, 2.0f }, 1.0f, 0.0f, false, 1.0f, 0 },
            { square, { 0.0f, 0.0f, 20.0f }, 1.0f, 0.0f, false, 0.0f, 0 },
        };
        constexpr uint32_t count = static_cast<uint32_t>(std::size(boxes));
        const uint64_t box = CreateBox(renderer, true);
        std::vector<SceneDraw> draws(count);
        std::vector<uint32_t> slots(count);
        for (uint32_t i = 0; i < count; ++i)
        {
            slots[i] = i;
            SceneDraw& draw = draws[i];
            if (boxes[i].Size == 0.0f)
                continue;
            draw.Mesh = box;
            draw.Material = boxes[i].Material;
            draw.World[0] = draw.World[10] = std::cos(boxes[i].Turn) * boxes[i].Size;
            draw.World[2] = -std::sin(boxes[i].Turn) * boxes[i].Size;
            draw.World[8] = -draw.World[2];
            draw.World[5] = boxes[i].Size;
            for (int k = 0; k < 3; ++k)
                draw.World[12 + k] = boxes[i].Position[k];
            draw.World[15] = 1.0f;
            draw.Flags = boxes[i].Hidden ? SceneDrawFlags::EditorHidden : SceneDrawFlags::None;
        }
        renderer.UpdateSceneDraws(slots.data(), draws.data(), count, count);
        const uint64_t view = renderer.CreateRenderView(480, 270);
        renderer.SetRenderViewFlags(view, static_cast<RenderViewFlags>(static_cast<uint32_t>(RenderViewFlags::PlayerView) | static_cast<uint32_t>(RenderViewFlags::HideEditorHidden)));
        RenderViewCamera camera = {};
        camera.Eye = Vec3(0.0f, 0.0f, -10.0f);
        camera.Up = Vec3(0.0f, 1.0f, 0.0f);
        camera.FovY = 0.9f;
        camera.NearZ = 0.1f;
        camera.FarZ = 200.0f;
        renderer.SetRenderViewCamera(view, &camera);
        std::vector<uint8_t> plain(480 * 270 * 4);
        std::vector<uint8_t> measuredPicture(plain.size());
        float worst = 0.0f;
        for (uint32_t run = 0; run <= static_cast<uint32_t>(RenderViewDebugMode::LitEdges) + 2; ++run)
        {
            const uint32_t mode = run <= static_cast<uint32_t>(RenderViewDebugMode::LitEdges) ? run : 0;
            const bool orthographic = run == static_cast<uint32_t>(RenderViewDebugMode::LitEdges) + 1;
            XG_CHECK(renderer.SetRenderBasePipeline(rg::AllViewKinds, run == static_cast<uint32_t>(RenderViewDebugMode::LitEdges) + 2 ? "xg.Deferred" : "xg.Forward"));
            renderer.SetRenderViewProjection(view, orthographic ? 5.0f : 0.0f);
            RenderViewDensity info = {};
            info.Size = sizeof(info);
            RenderViewDensityItem items[count] = {};
            uint32_t found = 0;
            for (const RenderViewDebugFlags flags : { RenderViewDebugFlags::None, RenderViewDebugFlags::Density })
            {
                const RenderViewDebug debug = { sizeof(RenderViewDebug), mode, static_cast<uint32_t>(flags), 0, 0 };
                renderer.SetRenderViewDebug(view, &debug);
                for (int frame = 0; frame < 4; ++frame)
                {
                    renderer.SubmitUI(nullptr);
                    renderer.Render();
                }
                XG_CHECK(renderer.ReadRenderView(view, flags == RenderViewDebugFlags::None ? plain.data() : measuredPicture.data(), plain.size()));
                found = renderer.GetRenderViewDensity(view, &info, items, count);
                XG_CHECK(flags != RenderViewDebugFlags::None || (found == 0 && info.Frame == 0));
            }
            XG_CHECK(plain == measuredPicture);
            uint32_t expected = 0;
            for (const Expected& e : boxes)
                expected += e.TexelsPerMetre > 0.0f ? 1 : 0;
            XG_CHECK(found == expected && info.Frame != 0 && info.Width == 480 && info.Height == 270 && info.Orthographic == (orthographic ? 1u : 0u));
            XG_CHECK(std::fabs(info.MetresPerPixel - (orthographic ? 10.0f : 2.0f * std::tan(0.45f)) / 270.0f) < 1e-5f);
            for (uint32_t i = 0; i < (std::min)(found, count); ++i)
            {
                const RenderViewDensityItem& item = items[i];
                XG_CHECK(item.Slot < count);
                const Expected& e = boxes[(std::min)(item.Slot, count - 1)];
                XG_CHECK(e.TexelsPerMetre > 0.0f && item.Material == e.Material && item.Width == e.Width && (item.Texture != 0) == (e.Width != 0));
                if (e.Width == 0)
                    continue;
                worst = (std::max)(worst, std::fabs(item.TexelsPerMetre / e.TexelsPerMetre - 1.0f));
                const float distance = e.Position[2] + 10.0f;
                XG_CHECK(item.Distance > distance - e.Size && item.Distance < distance + e.Size * 0.6f);
                const float scale = orthographic ? 5.0f : std::tan(0.45f) * distance;
                const float middle[2] = { 0.5f + e.Position[0] / (scale * 480.0f / 270.0f) * 0.5f, 0.5f - e.Position[1] / scale * 0.5f };
                XG_CHECK(std::fabs((item.Rect[0] + item.Rect[2]) * 0.5f - middle[0]) < 0.03f && std::fabs((item.Rect[1] + item.Rect[3]) * 0.5f - middle[1]) < 0.03f);
                const float height = e.Size * 0.5f / scale;
                XG_CHECK(item.Rect[3] - item.Rect[1] > height * 0.8f && item.Rect[3] - item.Rect[1] < height * 1.6f);
            }
        }
        std::printf("  %s: texels per metre at most %.2f%% off\n", name, worst * 100.0f);
        XG_CHECK(worst < 0.01f);
        XG_CHECK(_problems == problems);
    }

    // A box of the shadow scene: a unit cube turned and stretched by World, and the way back for rays.
    struct SolidBox
    {
        float World[16] = {};
        float Inverse[16] = {};
        float Radius = 0.0f;
        bool Hidden = false;
    };

    SolidBox MakeBox(const Vec3& center, const Vec3& size, const Vec3& turn)
    {
        SolidBox box;
        const float cx = std::cos(turn.x), sx = std::sin(turn.x), cy = std::cos(turn.y), sy = std::sin(turn.y);
        const float axes[3][3] = { { cy, 0.0f, -sy }, { sx * sy, cx, sx * cy }, { cx * sy, -sx, cx * cy } };
        const float edges[3] = { size.x, size.y, size.z };
        const float place[3] = { center.x, center.y, center.z };
        box.World[15] = box.Inverse[15] = 1.0f;
        box.Radius = 0.5001f * std::sqrt(size.x * size.x + size.y * size.y + size.z * size.z);
        for (int row = 0; row < 3; ++row)
            for (int k = 0; k < 3; ++k)
            {
                box.World[row * 4 + k] = axes[row][k] * edges[row];
                box.Inverse[k * 4 + row] = axes[row][k] / edges[row];
                box.World[12 + k] = place[k];
                box.Inverse[12 + row] -= place[k] * axes[row][k] / edges[row];
            }
        return box;
    }

    // Where a ray meets the boxes first: the distance along direction (not normalized), 1e30 without a hit.
    float CastRay(const std::vector<SolidBox>& boxes, bool skipHidden, const Vec3& from, const Vec3& direction, Vec3* normal = nullptr)
    {
        float nearest = 1e30f;
        const float squared = Dot(direction, direction);
        for (const SolidBox& box : boxes)
        {
            if (skipHidden && box.Hidden)
                continue;
            const Vec3 to(box.World[12] - from.x, box.World[13] - from.y, box.World[14] - from.z);
            const float along = Dot(to, direction);
            if (Dot(to, to) - along * along / squared > box.Radius * box.Radius)
                continue;
            float enter = -1e30f;
            float leave = 1e30f;
            int face = 0;
            for (int k = 0; k < 3; ++k)
            {
                const float start = from.x * box.Inverse[k] + from.y * box.Inverse[4 + k] + from.z * box.Inverse[8 + k] + box.Inverse[12 + k];
                const float step = direction.x * box.Inverse[k] + direction.y * box.Inverse[4 + k] + direction.z * box.Inverse[8 + k];
                const float inverse = 1.0f / (std::fabs(step) > 1e-12f ? step : 1e-12f);
                const float a = (-0.5f - start) * inverse;
                const float b = (0.5f - start) * inverse;
                if ((std::min)(a, b) > enter)
                {
                    enter = (std::min)(a, b);
                    face = step > 0.0f ? k * 2 : k * 2 + 1;
                }
                leave = (std::min)(leave, (std::max)(a, b));
            }
            const float hit = enter > 1e-5f ? enter : leave;
            if (enter > leave || hit <= 1e-5f || hit >= nearest)
                continue;
            nearest = hit;
            if (normal)
            {
                const float sign = face % 2 == 0 ? -1.0f : 1.0f;
                const float* axis = box.World + face / 2 * 4;
                const float length = std::sqrt(axis[0] * axis[0] + axis[1] * axis[1] + axis[2] * axis[2]);
                *normal = Vec3(sign * axis[0] / length, sign * axis[1] / length, sign * axis[2] / length);
            }
        }
        return nearest;
    }

    SceneLight MakeSpot(const Vec3& place, const Vec3& direction, float degrees, float range, float strength, bool casts)
    {
        SceneLight light = {};
        light.Type = LightType::Spot;
        light.Range = range;
        light.SpotCosOuter = std::cos(degrees * 0.5f * 0.0174532925f);
        light.SpotCosInner = std::cos(degrees * 0.4f * 0.0174532925f);
        light.Color[0] = light.Color[1] = light.Color[2] = strength;
        light.Color[3] = 1.0f;
        light.Position[0] = place.x;
        light.Position[1] = place.y;
        light.Position[2] = place.z;
        const float length = std::sqrt(direction.x * direction.x + direction.y * direction.y + direction.z * direction.z);
        light.Direction[0] = direction.x / length;
        light.Direction[1] = direction.y / length;
        light.Direction[2] = direction.z / length;
        light.Direction[3] = casts ? 1.0f : 0.0f;
        return light;
    }

    SceneLight MakePoint(const Vec3& place, float range, float strength)
    {
        SceneLight light = MakeSpot(place, Vec3(0.0f, 0.0f, 1.0f), 90.0f, range, strength, true);
        light.Type = LightType::Point;
        return light;
    }

    constexpr uint32_t ShadowWidth = 640;
    constexpr uint32_t ShadowHeight = 360;

    // The axis a direction mostly goes along: +X, -X, +Y, -Y, +Z, -Z, and how close it is to the next one (1: on the seam).
    uint32_t CubeFace(const Vec3& direction, float* seam = nullptr)
    {
        const float d[3] = { direction.x, direction.y, direction.z };
        const float lengths[3] = { std::fabs(d[0]), std::fabs(d[1]), std::fabs(d[2]) };
        const uint32_t axis = lengths[0] >= lengths[1] && lengths[0] >= lengths[2] ? 0 : lengths[1] >= lengths[2] ? 1 : 2;
        if (seam)
            *seam = (std::max)(lengths[(axis + 1) % 3], lengths[(axis + 2) % 3]) / lengths[axis];
        return axis * 2 + (d[axis] < 0.0f ? 1 : 0);
    }

    // How a point is lit by one casting light whose tile has texels a side, by rays from the light over what its shadow filter
    // reads and the bias moves: Mixed next
    // to a shadow edge, or where something is so close that the bias decides.
    enum class Reached : uint8_t { Lit = 0, Dark, Mixed };

    Reached CastToLight(const std::vector<SolidBox>& boxes, bool skipHidden, const SceneLight& light, const Vec3& point, const Vec3& normal, float texels, int rays = 5)
    {
        const Vec3 from(light.Position[0], light.Position[1], light.Position[2]);
        const Vec3 away(point.x - from.x, point.y - from.y, point.z - from.z);
        const float distance = std::sqrt(away.x * away.x + away.y * away.y + away.z * away.z);
        const bool cube = rg::ShadowFacesOf(light) != 0;
        const uint32_t face = CubeFace(away);
        const float sign = face % 2 == 0 ? 1.0f : -1.0f;
        const Vec3 axis = cube ? Vec3(face / 2 == 0 ? sign : 0.0f, face / 2 == 1 ? sign : 0.0f, face / 2 == 2 ? sign : 0.0f)
            : Vec3(light.Direction[0], light.Direction[1], light.Direction[2]);
        const Vec3 helper = std::fabs(axis.y) > 0.9f ? Vec3(1.0f, 0.0f, 0.0f) : Vec3(0.0f, 1.0f, 0.0f);
        Vec3 right = Cross(helper, axis);
        const float length = std::sqrt(Dot(right, right));
        right = right * (1.0f / length);
        const Vec3 up = Cross(axis, right);
        const float tangent = cube ? 1.0f : std::sqrt(1.0f - light.SpotCosOuter * light.SpotCosOuter) / light.SpotCosOuter;
        const float depth = Dot(away, axis);
        const float texel = 2.0f * tangent * depth / texels;
        const float bias = 0.03f + 2.0f * texel + 0.001f * light.Range;
        const float extent = 0.02f + 5.0f * texel;
        const float step = extent * 2.0f / static_cast<float>(rays - 1);
        thread_local std::vector<SolidBox> close;
        close.clear();
        for (const SolidBox& box : boxes)
        {
            const Vec3 to(box.World[12] - from.x, box.World[13] - from.y, box.World[14] - from.z);
            const float along = Dot(to, away) / distance;
            const float room = box.Radius + 2.0f * extent;
            if (Dot(to, to) - along * along <= room * room * 1.01f)
                close.push_back(box);
        }
        int dark = 0;
        for (int i = 0; i < rays * rays; ++i)
        {
            const Vec3 ray = away + right * (static_cast<float>(i % rays - rays / 2) * step) + up * (static_cast<float>(i / rays - rays / 2) * step);
            const float facing = Dot(ray, normal);
            if (facing > -1e-4f * distance)
                return Reached::Mixed;
            const float surface = Dot(away, normal) / facing;
            const float hit = CastRay(close, skipHidden, from, ray);
            const float gap = (surface - hit) * distance;
            const float slack = 3.0f * bias * distance / -facing;
            if (gap > 0.002f + 1e-4f * distance && gap < slack)
                return Reached::Mixed;
            dark += gap >= slack ? 1 : 0;
        }
        return dark == 0 ? Reached::Lit : dark == rays * rays ? Reached::Dark : Reached::Mixed;
    }

    struct ShadowRun
    {
        const char* Label;
        const char* Base = "xg.Forward";
        bool GpuCulling = true;
        bool Environment = false;
        float Strength = 1.0f;
        std::vector<SceneLight> Lights;
        // In a closed room, seen from below, instead of the open scene from above.
        bool Room = false;
        // The edge of the lights' tiles, and the cube tiles (one bit each) that must have pixels to compare.
        float Texels = static_cast<float>(rg::MaxShadowTile);
        uint32_t Faces = 0;
        // Dual Paraboloid point lights, and finely split boxes: only vertices are bent. Texels is then that of cube tiles with
        // the same angle per texel, and Faces means up (4) and down (8).
        bool Curved = false;
    };

    // Two views of the shadow scene, one without the hidden boxes: lit without shadows, with them and by nothing but ambient. stats
    // are the first frame's, since the later ones keep its shadow tiles.
    template <typename DeviceType, typename... Arguments>
    std::vector<uint8_t> DrawShadows(const char* name, const ShadowRun& run, const std::vector<SolidBox>& boxes, const RenderViewCamera& camera, bool casts, bool lit,
        RenderStats& stats, Arguments&&... arguments)
    {
        _putenv_s("XG_RENDER_OCCLUSION", "1");
        _putenv_s("XG_RENDER_MESHLETS", "0");
        _putenv_s("XG_RENDER_GPU_CULLING", run.GpuCulling ? "1" : "0");
        HiddenWindow window;
        RendererCore renderer(xgMakeUnique<DeviceType>(std::forward<Arguments>(arguments)...), name);
        const bool ready = renderer.Initialize(window);
        _putenv_s("XG_RENDER_GPU_CULLING", "1");
        XG_CHECK(ready);
        std::vector<uint8_t> pixels(static_cast<size_t>(ShadowWidth) * ShadowHeight * 4 * 2);
        if (!ready)
            return pixels;
        MaterialDesc desc = {};
        desc.Shader = CreateSurface(renderer);
        desc.Params[0] = desc.Params[1] = desc.Params[2] = 0.8f;
        const uint64_t material = renderer.CreateMaterial(&desc);
        const uint64_t box = run.Curved ? CreateSplitBox(renderer, 8) : CreateBox(renderer);
        const uint64_t large = run.Curved ? CreateSplitBox(renderer, 64) : box;
        XG_CHECK(renderer.SetRenderBasePipeline(rg::AllViewKinds, run.Base));
        uint64_t views[2] = {};
        for (int v = 0; v < 2; ++v)
        {
            views[v] = renderer.CreateRenderView(ShadowWidth, ShadowHeight);
            const uint32_t hide = v == 0 ? static_cast<uint32_t>(RenderViewFlags::HideEditorHidden) : 0u;
            renderer.SetRenderViewFlags(views[v], static_cast<RenderViewFlags>(static_cast<uint32_t>(RenderViewFlags::PlayerView) | hide));
            renderer.SetRenderViewCamera(views[v], &camera);
        }
        std::vector<SceneDraw> draws(boxes.size());
        for (size_t i = 0; i < boxes.size(); ++i)
        {
            draws[i] = {};
            draws[i].Mesh = boxes[i].Radius > 4.0f ? large : box;
            draws[i].Material = material;
            std::memcpy(draws[i].World, boxes[i].World, sizeof(draws[i].World));
            draws[i].Flags = boxes[i].Hidden ? SceneDrawFlags::EditorHidden : SceneDrawFlags::None;
        }
        renderer.SetSceneDraws(draws.data(), static_cast<uint32_t>(draws.size()));
        std::vector<SceneLight> lights = run.Lights;
        for (SceneLight& light : lights)
        {
            light.Direction[3] = casts ? run.Curved ? 2.0f : 1.0f : 0.0f;
            for (int c = 0; c < 3 && !lit; ++c)
                light.Color[c] = 0.0f;
        }
        renderer.SetSceneLights(lights.data(), static_cast<uint32_t>(lights.size()));
        if (run.Environment)
        {
            SceneEnvironment environment = {};
            environment.Size = sizeof(environment);
            environment.ShadowLight = -1;
            for (float& value : environment.Ambient)
                value = 0.1f;
            environment.Exposure = 1.0f;
            environment.ShadowBias = 0.0005f;
            environment.ShadowNormalBias = 0.02f;
            environment.ShadowStrength = run.Strength;
            environment.Tonemap = TonemapCurve::None;
            renderer.SetSceneEnvironment(&environment);
        }
        stats = {};
        stats.Size = sizeof(stats);
        for (int frame = 0; frame < 4; ++frame)
        {
            renderer.SubmitUI(nullptr);
            renderer.Render();
            if (frame == 0)
                renderer.GetRenderStats(&stats);
        }
        const size_t half = pixels.size() / 2;
        XG_CHECK(renderer.ReadRenderView(views[0], pixels.data(), half));
        XG_CHECK(renderer.ReadRenderView(views[1], pixels.data() + half, half));
        return pixels;
    }

    // XG_SHADOW_PICTURES: a folder for the pictures of every run, as .ppm.
    void SavePicture(const char* name, const char* label, const char* kind, const uint8_t* pixels)
    {
        char folder[260];
        if (!xg::GetEnv("XG_SHADOW_PICTURES", folder, sizeof(folder)) || !folder[0])
            return;
        const std::string path = std::string(folder) + "/" + name + " " + label + " " + kind + ".ppm";
        FILE* file = nullptr;
        if (fopen_s(&file, path.c_str(), "wb") != 0 || !file)
            return;
        std::fprintf(file, "P6\n%u %u\n255\n", ShadowWidth, ShadowHeight);
        for (uint32_t i = 0; i < ShadowWidth * ShadowHeight; ++i)
            std::fwrite(pixels + i * 4, 1, 3, file);
        std::fclose(file);
    }

    // Point and spot light shadows against rays: every second pixel the light reaches has to be lit as without shadows where nothing is between
    // it and the light, and as without the light where something is. Pixels next to a shadow edge or on an object's outline
    // don't count. Where the picture disagrees, 41 x 41 rays instead of 5 x 5 decide whether an edge was missed.
    template <typename DeviceType, typename... Arguments>
    void TestLightShadows(const char* name, int only, Arguments&&... arguments)
    {
        const int problems = _problems;
        std::mt19937 random(11);
        std::uniform_real_distribution<float> unit(-1.0f, 1.0f);
        std::vector<SolidBox> open;
        open.push_back(MakeBox(Vec3(0.0f, -0.5f, 0.0f), Vec3(40.0f, 1.0f, 40.0f), Vec3(0.0f, 0.0f, 0.0f)));
        open.push_back(MakeBox(Vec3(0.0f, 2.0f, 9.0f), Vec3(20.0f, 6.0f, 0.5f), Vec3(0.0f, 0.1f, 0.0f)));
        for (int i = 0; i < 400; ++i)
        {
            open.push_back(MakeBox(Vec3(unit(random) * 9.0f, 0.3f + 1.2f * std::fabs(unit(random)), unit(random) * 7.5f),
                Vec3(0.25f + 0.2f * unit(random), 0.4f + 0.3f * unit(random), 0.25f + 0.2f * unit(random)), Vec3(unit(random), unit(random) * 3.0f, 0.0f)));
            open.back().Hidden = i % 5 == 0;
        }
        for (int i = 0; i < 12; ++i)
        {
            open.push_back(MakeBox(Vec3(unit(random) * 7.0f, 2.6f + 0.6f * unit(random), unit(random) * 5.0f), Vec3(1.6f, 0.15f, 1.1f),
                Vec3(0.3f * unit(random), unit(random) * 3.0f, 0.0f)));
            open.back().Hidden = i % 4 == 0;
        }
        RenderViewCamera above = {};
        above.Eye = Vec3(-3.0f, 7.0f, -11.0f);
        above.Target = Vec3(0.0f, 0.5f, 1.0f);
        above.Up = Vec3(0.0f, 1.0f, 0.0f);
        above.FovY = 1.0f;
        above.NearZ = 0.1f;
        above.FarZ = 100.0f;
        above.ClearColor = Color(0.0f, 0.0f, 0.0f, 1.0f);

        const SceneLight down = MakeSpot(Vec3(1.0f, 7.0f, 0.0f), Vec3(-0.1f, -1.0f, 0.2f), 60.0f, 14.0f, 30.0f, true);
        const SceneLight wide = MakeSpot(Vec3(-2.0f, 5.0f, -3.0f), Vec3(0.3f, -1.0f, 0.4f), 118.0f, 16.0f, 25.0f, true);
        const SceneLight narrow = MakeSpot(Vec3(-14.0f, 9.0f, -12.0f), Vec3(1.0f, -0.55f, 0.9f), 25.0f, 60.0f, 300.0f, true);
        std::vector<ShadowRun> runs(19);
        runs[0] = { "60 degrees" };
        runs[0].Lights = { down };
        runs[1] = { "118 degrees", "xg.Deferred" };
        runs[1].Lights = { wide };
        runs[2] = { "25 degrees, far" };
        runs[2].Lights = { narrow };
        runs[3] = { "culled on the CPU", "xg.Forward", false };
        runs[3].Lights = { down };
        runs[4] = { "half strength", "xg.Deferred", true, true, 0.5f };
        runs[4].Lights = { down };
        runs[5] = { "three lights", "xg.Deferred", true, true };
        runs[5].Lights = { down, wide, narrow };
        runs[6] = { "eight lights", "xg.Forward", true, true };
        for (int i = 0; i < 8; ++i)
            runs[6].Lights.push_back(MakeSpot(Vec3(-7.0f + 2.0f * static_cast<float>(i), 6.0f, i % 2 ? 4.0f : -4.0f), Vec3(0.0f, -1.0f, i % 2 ? -0.4f : 0.4f), 70.0f, 12.0f, 4.0f, true));

        const SceneLight middle = MakePoint(Vec3(0.5f, 2.2f, -0.5f), 16.0f, 12.0f);
        runs[7] = { "point" };
        runs[7].Lights = { middle };
        runs[7].Faces = 0x1B;
        runs[8] = { "point in a room", "xg.Deferred" };
        runs[8].Lights = { middle };
        runs[8].Room = true;
        runs[8].Faces = 0x26;
        runs[9] = { "point, culled on the CPU", "xg.Forward", false };
        runs[9].Lights = { middle };
        runs[9].Faces = 0x1B;
        runs[10] = { "eight points", "xg.Deferred", true, true };
        runs[10].Texels = 256.0f;
        for (int i = 0; i < 8; ++i)
            runs[10].Lights.push_back(MakePoint(Vec3(-7.0f + 2.0f * static_cast<float>(i), 3.8f, i % 2 ? 3.0f : -3.0f), 7.0f, 4.0f));
        runs[11] = { "150 degrees" };
        runs[11].Lights = { MakeSpot(Vec3(-1.0f, 4.5f, -2.0f), Vec3(0.4f, -1.0f, 0.5f), 150.0f, 16.0f, 25.0f, true) };
        runs[11].Faces = 0x19;
        runs[12] = { "179 degrees", "xg.Deferred" };
        runs[12].Lights = { MakeSpot(Vec3(0.5f, 2.2f, -3.0f), Vec3(0.2f, -0.3f, 1.0f), 179.0f, 16.0f, 12.0f, true) };
        runs[12].Faces = 0x1B;
        runs[13] = { "point and spots, half strength", "xg.Forward", true, true, 0.5f };
        runs[13].Lights = { down, middle, narrow };
        for (SceneLight& light : runs[13].Lights)
            for (int c = 0; c < 3; ++c)
                light.Color[c] *= 0.3f;

        runs[14] = { "two views", "xg.Forward" };
        runs[14].Lights = { middle };
        runs[14].Faces = 0xC;
        runs[15] = { "two views in a room", "xg.Deferred" };
        runs[15].Lights = { middle };
        runs[15].Room = true;
        runs[15].Faces = 0xC;
        runs[16] = { "two views, culled on the CPU", "xg.Deferred", false };
        runs[16].Lights = { middle };
        runs[16].Faces = 0xC;
        runs[17] = { "eight points with two views", "xg.Forward", true, true };
        runs[17].Texels = 256.0f;
        runs[17].Lights = runs[10].Lights;
        runs[18] = { "two views, spots, half strength", "xg.Deferred", true, true, 0.5f };
        runs[18].Lights = { middle, down, runs[11].Lights[0] };
        for (SceneLight& light : runs[18].Lights)
            for (int c = 0; c < 3; ++c)
                light.Color[c] *= 0.3f;
        for (size_t i = 14; i < runs.size(); ++i)
            runs[i].Curved = true;

        for (const ShadowRun& run : runs)
        {
            if (only >= 0 && &run != &runs[static_cast<size_t>(only) % runs.size()])
                continue;
            std::vector<SolidBox> boxes = open;
            RenderViewCamera camera = above;
            if (run.Room)
            {
                boxes.push_back(MakeBox(Vec3(0.0f, 5.5f, 0.0f), Vec3(22.0f, 0.5f, 22.0f), Vec3(0.0f, 0.0f, 0.0f)));
                boxes.push_back(MakeBox(Vec3(0.0f, 2.0f, -9.0f), Vec3(22.0f, 8.0f, 0.5f), Vec3(0.0f, 0.0f, 0.0f)));
                boxes.push_back(MakeBox(Vec3(-10.0f, 2.0f, 0.0f), Vec3(0.5f, 8.0f, 20.0f), Vec3(0.0f, 0.0f, 0.0f)));
                camera.Eye = Vec3(6.5f, 1.9f, 8.0f);
                camera.Target = Vec3(-2.0f, 3.4f, -3.0f);
                camera.FovY = 1.3f;
            }
            const Vec3 look(camera.Target.x - camera.Eye.x, camera.Target.y - camera.Eye.y, camera.Target.z - camera.Eye.z);
            const Vec3 forward = look * (1.0f / std::sqrt(Dot(look, look)));
            Vec3 right = Cross(camera.Up, forward);
            right = right * (1.0f / std::sqrt(Dot(right, right)));
            const Vec3 up = Cross(forward, right);
            const float tangent = std::tan(camera.FovY * 0.5f);
            RenderStats stats[3] = {};
            const std::vector<uint8_t> plain = DrawShadows<DeviceType>(name, run, boxes, camera, false, true, stats[0], arguments...);
            const std::vector<uint8_t> shadowed = DrawShadows<DeviceType>(name, run, boxes, camera, true, true, stats[1], arguments...);
            const std::vector<uint8_t> unlit = DrawShadows<DeviceType>(name, run, boxes, camera, false, false, stats[2], arguments...);
            uint64_t hash = 14695981039346656037ull;
            for (uint8_t value : plain)
                hash = (hash ^ value) * 1099511628211ull;
            std::atomic<uint32_t> counts[3] = {};
            std::atomic<uint32_t> wrong[2] = {};
            std::atomic<uint32_t> faces[6] = {};
            std::atomic<uint32_t> seams = 0;
            for (uint32_t v = 0; v < 2; ++v)
            {
                const size_t first = v * plain.size() / 2;
                SavePicture(name, run.Label, v == 0 ? "a" : "b", shadowed.data() + first);
                std::vector<uint8_t> marked(plain.size() / 2, 40);
                std::vector<std::thread> threads;
                for (uint32_t t = 0; t < 6; ++t)
                    threads.emplace_back([&, t] {
                        for (uint32_t row = t; row < ShadowHeight / 2; row += 6)
                            for (uint32_t i = row * 2 * ShadowWidth + (row & 1); i < (row * 2 + 1) * ShadowWidth; i += 2)
                            {
                            const size_t at = first + i * 4;
                            if (plain[at] < unlit[at] + 8)
                                continue;
                            const float x = ((static_cast<float>(i % ShadowWidth) + 0.5f) / ShadowWidth * 2.0f - 1.0f) * tangent * ShadowWidth / ShadowHeight;
                            const float y = (1.0f - (static_cast<float>(i / ShadowWidth) + 0.5f) / ShadowHeight * 2.0f) * tangent;
                            const Vec3 ray = forward + right * x + up * y;
                            Vec3 normal;
                            const float hit = CastRay(boxes, v == 0, camera.Eye, ray, &normal);
                            if (hit > 1e29f)
                                continue;
                            const Vec3 point = camera.Eye + ray * hit;
                            bool outline = false;
                            for (int side = 0; side < 4 && !outline; ++side)
                            {
                                const float shift = (side % 2 == 0 ? 0.1f : -0.1f) * tangent / ShadowHeight;
                                const Vec3 beside = ray + (side < 2 ? right : up) * shift;
                                Vec3 other;
                                const float reach = CastRay(boxes, v == 0, camera.Eye, beside, &other);
                                const Vec3 from = camera.Eye + beside * reach - point;
                                outline = reach > 1e29f || Dot(other, normal) < 0.999f || std::fabs(Dot(from, normal)) > 1e-3f;
                            }
                            if (outline)
                            {
                                ++counts[2];
                                continue;
                            }
                            int lit = 0;
                            int dark = 0;
                            int mixed = 0;
                            const int value = shadowed[at];
                            bool same = false;
                            for (const int rays : { 5, 41 })
                            {
                            lit = dark = mixed = 0;
                            for (const SceneLight& light : run.Lights)
                            {
                                const Vec3 away(point.x - light.Position[0], point.y - light.Position[1], point.z - light.Position[2]);
                                const float distance = std::sqrt(Dot(away, away));
                                const float cosine = (away.x * light.Direction[0] + away.y * light.Direction[1] + away.z * light.Direction[2]) / distance;
                                if (Dot(away, normal) >= 0.0f || (light.Type == LightType::Spot && cosine <= light.SpotCosOuter) || distance >= light.Range)
                                    continue;
                                const Reached reached = CastToLight(boxes, v == 0, light, point, normal, run.Texels, rays);
                                lit += reached == Reached::Lit ? 1 : 0;
                                dark += reached == Reached::Dark ? 1 : 0;
                                mixed += reached == Reached::Mixed ? 1 : 0;
                            }
                            same = lit != 0 ? std::abs(value - plain[at]) <= 1 : run.Strength < 1.0f ? value < plain[at] && value > unlit[at]
                                : std::abs(value - unlit[at]) <= 1;
                            if (same || mixed != 0 || (lit != 0) == (dark != 0))
                                break;
                            }
                            if (mixed != 0 || (lit != 0) == (dark != 0))
                            {
                                ++counts[2];
                                continue;
                            }
                            ++counts[lit != 0 ? 0 : 1];
                            if (rg::ShadowFacesOf(run.Lights[0]) != 0)
                            {
                                float seam = 0.0f;
                                const Vec3 away(point.x - run.Lights[0].Position[0], point.y - run.Lights[0].Position[1], point.z - run.Lights[0].Position[2]);
                                const uint32_t face = CubeFace(away, &seam);
                                if (run.Curved)
                                    seam = 1.0f - std::fabs(away.y) / std::sqrt(Dot(away, away));
                                ++faces[run.Curved ? away.y < 0.0f ? 3 : 2 : face];
                                seams += seam > 0.98f ? 1 : 0;
                            }
                            wrong[lit != 0 ? 0 : 1] += same ? 0 : 1;
                            marked[i * 4] = same ? static_cast<uint8_t>(value) : 255;
                            marked[i * 4 + 1] = same ? static_cast<uint8_t>(value) : 0;
                            marked[i * 4 + 2] = same ? static_cast<uint8_t>(value) : 0;
                            }
                    });
                for (std::thread& thread : threads)
                    thread.join();
                SavePicture(name, run.Label, v == 0 ? "a checked" : "b checked", marked.data());
            }
            std::printf("  shadows, %s: %u lit pixels (%u wrong), %u dark (%u wrong), %u next to edges; without shadows 0x%016llx\n", run.Label, counts[0].load(), wrong[0].load(),
                counts[1].load(), wrong[1].load(), counts[2].load(), static_cast<unsigned long long>(hash));
            if (run.Faces != 0)
                std::printf("    compared per cube tile: %u %u %u %u %u %u, next to a seam: %u\n", faces[0].load(), faces[1].load(), faces[2].load(), faces[3].load(), faces[4].load(),
                    faces[5].load(), seams.load());
            for (uint32_t face = 0; face < 6; ++face)
                XG_CHECK((run.Faces >> face & 1u) == 0 || faces[face] > 30);
            XG_CHECK(run.Faces == 0 || seams > 100);
            XG_CHECK(counts[0] > 1000 && counts[1] > 500);
            XG_CHECK(wrong[0] == 0);
            XG_CHECK(wrong[1] == 0);
            XG_CHECK(stats[1].DrawCalls > stats[0].DrawCalls);
        }
        XG_CHECK(_problems == problems);
    }

    // The sizes of the lights of DrawHeldShadows and DrawSunShadows (TestKeptSoftShadows).
    float _lightRadius = 0.0f;
    float _sunSize = 0.0f;

    // AlwaysSmall has an atlas of 2048 instead of 4096; Resized keeps tiles and changes the atlas while it runs (HeldAtlas).
    enum class ShadowMode { Kept, Always, Off, AlwaysSmall, Resized };

    constexpr uint32_t HeldFrames = 220;

    // Changed at frames where a light gets the same tile size with and without the size it had before (ShadowTileSize).
    uint32_t HeldAtlas(uint32_t frame)
    {
        return frame >= 30 && frame < 50 ? 0u : frame >= 95 && frame < 195 ? 2048u : 4096u;
    }

    struct HeldPictures
    {
        std::vector<uint64_t> Hashes;
        std::vector<uint32_t> Calls;
    };

    // Two views, one without the hidden boxes, of a scene where lights, boxes, meshes, materials and cameras change for a while each,
    // with still frames in between.
    template <typename DeviceType, typename... Arguments>
    HeldPictures DrawHeldShadows(const char* name, const char* base, bool gpuCulling, ShadowMode mode, const std::vector<SolidBox>& boxes, Arguments&&... arguments)
    {
        HeldPictures pictures;
        _putenv_s("XG_RENDER_OCCLUSION", "0");
        _putenv_s("XG_RENDER_MESHLETS", "0");
        _putenv_s("XG_RENDER_GPU_CULLING", gpuCulling ? "1" : "0");
        const bool resized = mode == ShadowMode::Resized;
        _putenv_s("XG_RENDER_LIGHT_SHADOWS", mode == ShadowMode::Off ? "0" : mode == ShadowMode::AlwaysSmall ? "2048" : resized ? "" : "4096");
        _putenv_s("XG_RENDER_LIGHT_SHADOWS_KEEP", mode == ShadowMode::Kept || resized ? "1" : "0");
        HiddenWindow window;
        RendererCore renderer(xgMakeUnique<DeviceType>(std::forward<Arguments>(arguments)...), name);
        const bool ready = renderer.Initialize(window);
        _putenv_s("XG_RENDER_GPU_CULLING", "1");
        _putenv_s("XG_RENDER_LIGHT_SHADOWS", "4096");
        _putenv_s("XG_RENDER_LIGHT_SHADOWS_KEEP", "1");
        XG_CHECK(ready);
        if (!ready)
            return pictures;
        MaterialDesc desc = {};
        desc.Shader = CreateSurface(renderer);
        desc.Params[0] = desc.Params[1] = desc.Params[2] = 0.8f;
        const uint64_t material = renderer.CreateMaterial(&desc);
        const uint64_t special = renderer.CreateMaterial(&desc);
        const uint64_t box = CreateBox(renderer);
        uint64_t swapped = CreateBox(renderer);
        const Ball ball = MakeBall(10, 5);
        XG_CHECK(renderer.SetRenderBasePipeline(rg::AllViewKinds, base));
        constexpr uint32_t Width = 320;
        constexpr uint32_t Height = 180;
        uint64_t views[2] = {};
        for (int v = 0; v < 2; ++v)
        {
            views[v] = renderer.CreateRenderView(Width, Height);
            const uint32_t hide = v == 0 ? static_cast<uint32_t>(RenderViewFlags::HideEditorHidden) : 0u;
            renderer.SetRenderViewFlags(views[v], static_cast<RenderViewFlags>(static_cast<uint32_t>(RenderViewFlags::PlayerView) | hide));
        }
        std::vector<SceneDraw> draws(boxes.size());
        for (size_t i = 0; i < boxes.size(); ++i)
        {
            draws[i] = {};
            draws[i].Mesh = i % 23 == 5 ? swapped : box;
            draws[i].Material = i % 19 == 4 ? special : material;
            std::memcpy(draws[i].World, boxes[i].World, sizeof(draws[i].World));
        }
        std::vector<SceneLight> lights = { MakePoint(Vec3(0.5f, 2.6f, -0.5f), 9.0f, 5.0f), MakeSpot(Vec3(-4.0f, 7.0f, 0.0f), Vec3(0.1f, -1.0f, 0.2f), 60.0f, 14.0f, 15.0f, true),
            MakeSpot(Vec3(4.0f, 5.0f, -3.0f), Vec3(0.3f, -1.0f, 0.4f), 150.0f, 8.0f, 8.0f, true), MakePoint(Vec3(-6.0f, 3.0f, 4.0f), 6.0f, 5.0f) };
        for (SceneLight& light : lights)
        {
            light.Direction[3] = 1.0f;
            light.Position[3] = _lightRadius;
        }
        lights[3].Direction[3] = 2.0f;
        std::vector<uint8_t> pixels(static_cast<size_t>(Width) * Height * 4);
        std::mt19937 random(9);
        std::uniform_real_distribution<float> unit(-1.0f, 1.0f);
        for (uint32_t frame = 0; frame < HeldFrames; ++frame)
        {
            const uint32_t phase = frame / 20;
            const uint32_t step = frame % 20;
            const bool moves = step < 12;
            std::vector<uint32_t> slots;
            auto touch = [&](uint32_t slot) { slots.push_back(slot); };
            for (uint32_t i = 0; moves && phase == 1 && i < 6; ++i)
            {
                const uint32_t slot = 2 + (i * 61) % 400;
                draws[slot].World[12] += 0.3f * unit(random);
                draws[slot].World[14] += 0.3f * unit(random);
                touch(slot);
            }
            for (uint32_t slot = 40 + step; moves && phase == 1 && slot < 400; slot += 60)
            {
                draws[slot].World[13] += 40.0f;
                touch(slot);
            }
            if (moves && phase == 2)
                lights[step % 4].Position[step % 3] += 0.2f;
            if (moves && phase == 3)
                for (uint32_t slot = 10 + step * 5; slot < 400; slot += 80)
                {
                    draws[slot].Flags = draws[slot].Flags == SceneDrawFlags::None ? SceneDrawFlags::EditorHidden : SceneDrawFlags::None;
                    touch(slot);
                }
            if (phase == 4 && step % 4 == 0 && moves)
            {
                renderer.DestroyMesh(swapped);
                swapped = step % 8 == 0 ? CreateBall(renderer, ball) : CreateBox(renderer);
                XG_CHECK(swapped == draws[5].Mesh);
            }
            if (phase == 5 && (step == 0 || step == 6))
            {
                desc.Params[0] = step == 0 ? 0.3f : 0.8f;
                renderer.UpdateMaterial(special, &desc);
            }
            if (phase == 6 && step % 5 == 0 && moves)
            {
                const uint64_t shader = step == 5 ? 0 : desc.Shader;
                MaterialDesc other = desc;
                other.Shader = shader;
                renderer.UpdateMaterial(special, &other);
            }
            if (phase == 7 && step == 2)
                lights.erase(lights.begin() + 1);
            if (phase == 7 && step == 6)
                lights.push_back(MakePoint(Vec3(5.0f, 3.0f, 4.0f), 7.0f, 5.0f));
            if (phase == 7 && step == 6)
                lights.back().Direction[3] = 1.0f;
            if (phase == 8 && step == 3)
                draws.resize(300);
            if (phase == 8 && step == 7)
                draws.insert(draws.end(), draws.begin() + 100, draws.begin() + 200);
            if (phase == 8 && step == 7)
                for (uint32_t slot = 300; slot < draws.size(); ++slot)
                {
                    draws[slot].World[13] += 1.5f;
                    touch(slot);
                }
            if (phase == 10 && moves)
                lights[0].Direction[3] = static_cast<float>(step / 2 % 3);
            std::vector<SceneDraw> changed;
            for (const uint32_t slot : slots)
                changed.push_back(draws[slot]);
            if (frame == 0)
                renderer.SetSceneDraws(draws.data(), static_cast<uint32_t>(draws.size()));
            else
                renderer.UpdateSceneDraws(slots.data(), changed.data(), static_cast<uint32_t>(slots.size()), static_cast<uint32_t>(draws.size()));
            renderer.SetSceneLights(lights.data(), static_cast<uint32_t>(lights.size()));
            const float away = phase == 9 && step < 6 ? 5.0f : phase == 9 && step < 12 ? 0.6f : 1.0f;
            for (int v = 0; v < 2; ++v)
            {
                RenderViewCamera camera = {};
                camera.Eye = Vec3((v == 0 ? -3.0f : 4.0f) * away, 7.0f * away, -11.0f * away);
                camera.Target = phase == 9 && step == 13 ? Vec3(0.0f, 60.0f, -80.0f) : Vec3(0.0f, 0.5f, 1.0f);
                camera.Up = Vec3(0.0f, 1.0f, 0.0f);
                camera.FovY = 1.0f;
                camera.NearZ = 0.1f;
                camera.FarZ = 200.0f;
                camera.ClearColor = Color(0.0f, 0.0f, 0.0f, 1.0f);
                renderer.SetRenderViewCamera(views[v], &camera);
            }
            renderer.SetLightShadowAtlas(HeldAtlas(frame));
            renderer.SubmitUI(nullptr);
            renderer.Render();
            uint64_t hash = 14695981039346656037ull;
            for (const uint64_t view : views)
            {
                XG_CHECK(renderer.ReadRenderView(view, pixels.data(), pixels.size()));
                for (uint8_t value : pixels)
                    hash = (hash ^ value) * 1099511628211ull;
            }
            pictures.Hashes.push_back(hash);
            RenderStats stats = {};
            stats.Size = sizeof(stats);
            renderer.GetRenderStats(&stats);
            pictures.Calls.push_back(stats.DrawCalls);
            const uint64_t atlas = resized ? HeldAtlas(frame) : mode == ShadowMode::Off ? 0u : mode == ShadowMode::AlwaysSmall ? 2048u : 4096u;
            XG_CHECK(stats.LightShadowSize == atlas);
            XG_CHECK(stats.LightShadowTilesDrawn <= stats.LightShadowTiles && stats.LightShadowLights <= stats.LightShadowTiles);
            XG_CHECK(stats.LightShadowTexels <= atlas * atlas && (stats.LightShadowTiles == 0) == (stats.LightShadowTexels == 0));
            XG_CHECK(stats.LightShadowTiles == 0 || stats.LightShadowBytes == atlas * atlas * 4 + (_lightRadius > 0.0f ? rg::ShadowBlockOffset(static_cast<uint32_t>(atlas), static_cast<uint32_t>(atlas), rg::ShadowBlockLevels) : 0));
            if (atlas == 0)
                XG_CHECK(stats.LightShadowTiles == 0 && stats.LightShadowBytes == 0);
            if (frame == 0 && atlas != 0)
                XG_CHECK(stats.LightShadowLights == 4 && stats.LightShadowTiles > 9 && stats.LightShadowTilesDrawn == stats.LightShadowTiles);
        }
        return pictures;
    }

    // Keeping the shadow tiles that didn't change has to give the picture of drawing them all, frame by frame, and draw no caster
    // while nothing changes.
    template <typename DeviceType, typename... Arguments>
    void TestHeldShadows(const char* name, int only, Arguments&&... arguments)
    {
        std::mt19937 random(11);
        std::uniform_real_distribution<float> unit(-1.0f, 1.0f);
        std::vector<SolidBox> boxes;
        boxes.push_back(MakeBox(Vec3(0.0f, -0.5f, 0.0f), Vec3(40.0f, 1.0f, 40.0f), Vec3(0.0f, 0.0f, 0.0f)));
        boxes.push_back(MakeBox(Vec3(0.0f, 2.0f, 9.0f), Vec3(20.0f, 6.0f, 0.5f), Vec3(0.0f, 0.1f, 0.0f)));
        for (int i = 0; i < 400; ++i)
            boxes.push_back(MakeBox(Vec3(unit(random) * 9.0f, 0.3f + 1.2f * std::fabs(unit(random)), unit(random) * 7.5f),
                Vec3(0.25f + 0.2f * unit(random), 0.4f + 0.3f * unit(random), 0.25f + 0.2f * unit(random)), Vec3(unit(random), unit(random) * 3.0f, 0.0f)));
        for (int run = 0; run < 3; ++run)
        {
            if (only >= 0 && run != only % 3)
                continue;
            const char* base = run == 1 ? "xg.Deferred" : "xg.Forward";
            const HeldPictures always = DrawHeldShadows<DeviceType>(name, base, run != 2, ShadowMode::Always, boxes, arguments...);
            const HeldPictures kept = DrawHeldShadows<DeviceType>(name, base, run != 2, ShadowMode::Kept, boxes, arguments...);
            const HeldPictures off = DrawHeldShadows<DeviceType>(name, base, run != 2, ShadowMode::Off, boxes, arguments...);
            XG_CHECK(always.Hashes.size() == HeldFrames && kept.Hashes.size() == HeldFrames && off.Hashes.size() == HeldFrames);
            const HeldPictures smaller = DrawHeldShadows<DeviceType>(name, base, run != 2, ShadowMode::AlwaysSmall, boxes, arguments...);
            const HeldPictures resized = DrawHeldShadows<DeviceType>(name, base, run != 2, ShadowMode::Resized, boxes, arguments...);
            XG_CHECK(smaller.Hashes.size() == HeldFrames && resized.Hashes.size() == HeldFrames);
            if (smaller.Hashes.size() != HeldFrames || resized.Hashes.size() != HeldFrames)
                return;
            if (off.Hashes.size() != HeldFrames || kept.Hashes.size() != HeldFrames || always.Hashes.size() != HeldFrames)
                return;
            uint32_t different = 0;
            uint32_t afterResize = 0;
            uint32_t shadowless = 0;
            uint32_t restless = 0;
            uint32_t still = 0;
            uint64_t calls[2] = {};
            for (uint32_t frame = 0; frame < HeldFrames; ++frame)
            {
                if (kept.Hashes[frame] != always.Hashes[frame])
                {
                    if (different++ < 6)
                        std::printf("    frame %u differs\n", frame);
                }
                const HeldPictures& same = HeldAtlas(frame) == 0 ? off : HeldAtlas(frame) == 2048 ? smaller : always;
                afterResize += resized.Hashes[frame] != same.Hashes[frame] ? 1 : 0;
                shadowless += always.Hashes[frame] == off.Hashes[frame] ? 1 : 0;
                calls[0] += always.Calls[frame] - off.Calls[frame];
                calls[1] += kept.Calls[frame] - off.Calls[frame];
                if (frame % 20 < 15)
                    continue;
                ++still;
                restless += kept.Calls[frame] != off.Calls[frame] ? 1 : 0;
            }
            std::printf("  kept shadows, %s, culled on the %s: %u of %u frames differ, %u of %u still frames draw casters; caster draw calls %llu, always %llu\n", base,
                run != 2 ? "GPU" : "CPU", different, HeldFrames, restless, still, static_cast<unsigned long long>(calls[1]), static_cast<unsigned long long>(calls[0]));
            std::printf("    atlas changed while running (4096, off, 4096, 2048, 4096): %u frames differ\n", afterResize);
            XG_CHECK(different == 0);
            XG_CHECK(afterResize == 0);
            XG_CHECK(restless == 0);
            XG_CHECK(shadowless <= 1);
            XG_CHECK(calls[1] * 2 < calls[0] && calls[1] > 0);
        }
    }

    struct SunRun
    {
        const char* Label;
        const char* Base;
        bool GpuCulling;
        uint32_t Cascades;
        float Splits[3];
        uint32_t Resolution;
    };

    enum class SunMode { Kept, Always, Off, Dark };

    constexpr uint32_t SunFrames = 150;
    constexpr float SunReach = 40.0f;
    // Pictures compared with rays: at the start, after walking, in the first and second frame of another sun, and orthographic.
    constexpr uint32_t SunChecks[] = { 0, 29, 85, 86, 112 };

    struct SunFrame
    {
        RenderViewCamera Camera = {};
        float Orthographic = 0.0f;
        Vec3 Sun;
        std::vector<SolidBox> Boxes;
        std::vector<uint8_t> Pixels;
    };

    struct SunPictures
    {
        // The red values of both views, per frame.
        std::vector<std::vector<uint8_t>> Frames;
        std::vector<RenderStats> Stats;
        std::vector<SunFrame> Checks;
    };

    // Two views, one without the hidden boxes: standing, walking, turning, jumping, things moving and hiding, the sun turning, an
    // orthographic camera and other settings, with still frames in between.
    template <typename DeviceType, typename... Arguments>
    SunPictures DrawSunShadows(const char* name, const SunRun& run, SunMode mode, std::vector<SolidBox> boxes, Arguments&&... arguments)
    {
        SunPictures pictures;
        _putenv_s("XG_RENDER_OCCLUSION", "0");
        _putenv_s("XG_RENDER_MESHLETS", "0");
        _putenv_s("XG_RENDER_GPU_CULLING", run.GpuCulling ? "1" : "0");
        _putenv_s("XG_RENDER_SUN_SHADOWS_KEEP", mode == SunMode::Always ? "0" : "1");
        HiddenWindow window;
        RendererCore renderer(xgMakeUnique<DeviceType>(std::forward<Arguments>(arguments)...), name);
        const bool ready = renderer.Initialize(window);
        _putenv_s("XG_RENDER_GPU_CULLING", "1");
        _putenv_s("XG_RENDER_SUN_SHADOWS_KEEP", "1");
        XG_CHECK(ready);
        if (!ready)
            return pictures;
        MaterialDesc desc = {};
        desc.Shader = CreateSurface(renderer);
        desc.Params[0] = desc.Params[1] = desc.Params[2] = 0.8f;
        const uint64_t material = renderer.CreateMaterial(&desc);
        const uint64_t box = CreateBox(renderer);
        XG_CHECK(renderer.SetRenderBasePipeline(rg::AllViewKinds, run.Base));
        uint64_t views[2] = {};
        for (int v = 0; v < 2; ++v)
        {
            views[v] = renderer.CreateRenderView(ShadowWidth, ShadowHeight);
            const uint32_t hide = v == 0 ? static_cast<uint32_t>(RenderViewFlags::HideEditorHidden) : 0u;
            renderer.SetRenderViewFlags(views[v], static_cast<RenderViewFlags>(static_cast<uint32_t>(RenderViewFlags::PlayerView) | hide));
        }
        std::vector<SceneDraw> draws(boxes.size());
        auto fill = [&](size_t i) {
            draws[i].Mesh = box;
            draws[i].Material = material;
            std::memcpy(draws[i].World, boxes[i].World, sizeof(draws[i].World));
            draws[i].Flags = boxes[i].Hidden ? SceneDrawFlags::EditorHidden : SceneDrawFlags::None;
        };
        for (size_t i = 0; i < boxes.size(); ++i)
            fill(i);
        std::vector<uint8_t> pixels(static_cast<size_t>(ShadowWidth) * ShadowHeight * 4 * 2);
        Vec3 eye(-3.0f, 4.0f, -13.0f);
        float yaw = 0.2f;
        Vec3 sun(0.45f, -0.72f, 0.53f);
        for (uint32_t frame = 0; frame < SunFrames; ++frame)
        {
            std::vector<uint32_t> slots;
            if (frame >= 10 && frame < 30)
                eye = eye + Vec3(std::sin(yaw), 0.0f, std::cos(yaw)) * 0.3f;
            if (frame >= 35 && frame < 45)
                yaw += 0.15f;
            if (frame >= 45 && frame < 52)
                yaw -= 0.2f;
            if (frame == 52)
                eye = eye + Vec3(-5.0f, 2.0f, 3.0f);
            if (frame == 54)
                eye = eye + Vec3(5.0f, 7.0f, -9.0f);
            for (uint32_t i = 0; frame >= 60 && frame < 70 && i < 6; ++i)
            {
                const uint32_t slot = 4 + i * 61;
                boxes[slot].World[12] += 0.35f * static_cast<float>(i % 3) - 0.2f;
                boxes[slot].World[13] += frame == 64 ? 30.0f : 0.0f;
                slots.push_back(slot);
            }
            for (uint32_t slot = 7 + frame % 10; frame >= 72 && frame < 80 && slot < 400; slot += 37)
            {
                boxes[slot].Hidden = !boxes[slot].Hidden;
                slots.push_back(slot);
            }
            if (frame == 85 || (frame >= 90 && frame < 95))
                sun = Normalize(sun + Vec3(-0.12f, 0.0f, 0.05f));
            if (frame == 100)
                sun = Vec3(0.0f, -1.0f, 0.0f);
            if (frame == 104)
                sun = Normalize(Vec3(-0.5f, -0.7f, 0.4f));
            for (const uint32_t slot : slots)
            {
                for (int k = 0; k < 3; ++k)
                {
                    const float* world = boxes[slot].World;
                    boxes[slot].Inverse[12 + k] = -(world[12] * boxes[slot].Inverse[k] + world[13] * boxes[slot].Inverse[4 + k] + world[14] * boxes[slot].Inverse[8 + k]);
                }
                fill(slot);
            }
            const bool orthographic = frame >= 108 && frame < 124;
            if (frame >= 114 && frame < 120)
                eye = eye + Vec3(0.2f, 0.0f, 0.1f);
            std::vector<SceneDraw> changed;
            for (const uint32_t slot : slots)
                changed.push_back(draws[slot]);
            if (frame == 0)
                renderer.SetSceneDraws(draws.data(), static_cast<uint32_t>(draws.size()));
            else
                renderer.UpdateSceneDraws(slots.data(), changed.data(), static_cast<uint32_t>(slots.size()), static_cast<uint32_t>(draws.size()));
            SceneLight light = {};
            light.Type = LightType::Directional;
            sun = Normalize(sun);
            light.Direction[0] = sun.x;
            light.Direction[1] = sun.y;
            light.Direction[2] = sun.z;
            light.Position[3] = _sunSize;
            light.Color[0] = light.Color[1] = light.Color[2] = mode == SunMode::Dark ? 0.0f : 0.8f;
            renderer.SetSceneLights(&light, 1);
            SceneEnvironment environment = {};
            environment.Size = sizeof(environment);
            environment.ShadowLight = mode == SunMode::Off || mode == SunMode::Dark ? -1 : 0;
            environment.ShadowResolution = frame >= 130 && frame < 135 ? 1024u : run.Resolution;
            environment.ShadowCascades = frame >= 125 && frame < 130 ? run.Cascades % 4 + 1 : run.Cascades;
            constexpr float Near[3] = { 0.03f, 0.1f, 0.3f };
            std::copy_n(frame >= 136 && frame < 140 ? Near : run.Splits, 3, environment.ShadowCascadeSplits);
            environment.ShadowDistance = SunReach;
            for (float& value : environment.Ambient)
                value = 0.1f;
            environment.Exposure = 1.0f;
            environment.ShadowBias = 0.0005f;
            environment.ShadowNormalBias = 0.02f;
            environment.ShadowStrength = 1.0f;
            environment.Tonemap = TonemapCurve::None;
            renderer.SetSceneEnvironment(&environment);
            RenderViewCamera camera = {};
            camera.Eye = eye;
            camera.Target = eye + Vec3(std::sin(yaw), -0.3f, std::cos(yaw));
            camera.Up = Vec3(0.0f, 1.0f, 0.0f);
            camera.FovY = 1.0f;
            camera.NearZ = 0.1f;
            camera.FarZ = 200.0f;
            camera.ClearColor = Color(0.0f, 0.0f, 0.0f, 1.0f);
            for (const uint64_t view : views)
            {
                renderer.SetRenderViewCamera(view, &camera);
                renderer.SetRenderViewProjection(view, orthographic ? 9.0f : 0.0f);
            }
            renderer.SubmitUI(nullptr);
            renderer.Render();
            for (int v = 0; v < 2; ++v)
                XG_CHECK(renderer.ReadRenderView(views[v], pixels.data() + v * pixels.size() / 2, pixels.size() / 2));
            std::vector<uint8_t>& red = pictures.Frames.emplace_back(pixels.size() / 4);
            for (size_t i = 0; i < red.size(); ++i)
                red[i] = pixels[i * 4];
            RenderStats& stats = pictures.Stats.emplace_back();
            stats.Size = sizeof(stats);
            renderer.GetRenderStats(&stats);
            if (std::find(std::begin(SunChecks), std::end(SunChecks), frame) != std::end(SunChecks))
                pictures.Checks.push_back({ camera, orthographic ? 9.0f : 0.0f, sun, boxes, pixels });
        }
        return pictures;
    }

    // How a point is lit by the sun, by rays towards it over what the shadow filter reads and the bias moves.
    Reached CastToSun(const std::vector<SolidBox>& boxes, bool skipHidden, const Vec3& sun, const Vec3& point, const Vec3& normal, float texel, int rays)
    {
        const Vec3 helper = std::fabs(sun.y) > 0.9f ? Vec3(1.0f, 0.0f, 0.0f) : Vec3(0.0f, 1.0f, 0.0f);
        const Vec3 right = Normalize(Cross(helper, sun));
        const Vec3 up = Cross(sun, right);
        const float facing = -Dot(sun, normal);
        if (facing < 0.05f)
            return Reached::Mixed;
        const float bias = 0.05f + 2.0f * texel;
        const float extent = 0.03f + 4.5f * texel;
        const float slack = 3.0f * bias / facing;
        const float step = extent * 2.0f / static_cast<float>(rays - 1);
        thread_local std::vector<SolidBox> close;
        close.clear();
        for (const SolidBox& box : boxes)
        {
            const Vec3 to(box.World[12] - point.x, box.World[13] - point.y, box.World[14] - point.z);
            const float along = Dot(to, sun);
            const float room = box.Radius + 2.0f * extent;
            if (Dot(to, to) - along * along <= room * room * 1.01f)
                close.push_back(box);
        }
        int dark = 0;
        for (int i = 0; i < rays * rays; ++i)
        {
            const Vec3 across = right * (static_cast<float>(i % rays - rays / 2) * step) + up * (static_cast<float>(i / rays - rays / 2) * step);
            const Vec3 from = point + across + sun * (Dot(across, normal) / facing);
            const Vec3 start = from + sun * -0.002f;
            const float hit = CastRay(close, skipHidden, start, sun * -1.0f);
            if (hit < slack)
                return Reached::Mixed;
            dark += hit < 1e29f ? 1 : 0;
        }
        return dark == 0 ? Reached::Lit : dark == rays * rays ? Reached::Dark : Reached::Mixed;
    }

    // The sun's cascades against rays, and keeping and scrolling them against drawing them whole each frame. An edge that falls on a texel's
    // middle can round differently after scrolling, which changes a pixel by a ninth of the light.
    template <typename DeviceType, typename... Arguments>
    void TestSunShadows(const char* name, int only, Arguments&&... arguments)
    {
        const int problems = _problems;
        std::mt19937 random(5);
        std::uniform_real_distribution<float> unit(-1.0f, 1.0f);
        std::vector<SolidBox> boxes;
        boxes.push_back(MakeBox(Vec3(0.0f, -0.5f, 0.0f), Vec3(160.0f, 1.0f, 160.0f), Vec3(0.0f, 0.0f, 0.0f)));
        boxes.push_back(MakeBox(Vec3(-22.0f, 36.0f, -24.0f), Vec3(5.0f, 1.0f, 5.0f), Vec3(0.0f, 0.4f, 0.0f)));
        boxes.push_back(MakeBox(Vec3(-10.0f, 26.0f, -10.0f), Vec3(2.0f, 2.0f, 60.0f), Vec3(0.9f, 0.7f, 0.0f)));
        boxes.push_back(MakeBox(Vec3(6.0f, 12.0f, 14.0f), Vec3(3.0f, 24.0f, 3.0f), Vec3(0.0f, 0.3f, 0.0f)));
        for (int i = 0; i < 400; ++i)
        {
            boxes.push_back(MakeBox(Vec3(unit(random) * 16.0f, 0.3f + 1.0f * std::fabs(unit(random)), unit(random) * 16.0f),
                Vec3(0.35f + 0.25f * unit(random), 0.9f + 0.7f * unit(random), 0.35f + 0.25f * unit(random)), Vec3(0.3f * unit(random), unit(random) * 3.0f, 0.0f)));
            boxes.back().Hidden = i % 5 == 0;
        }
        const SunRun runs[] = {
            { "4 cascades", "xg.Forward", true, 4, {}, 2048 },
            { "3 cascades", "xg.Deferred", true, 3, { 0.1f, 0.4f }, 2048 },
            { "2 cascades, culled on the CPU", "xg.Forward", false, 2, {}, 2048 },
            { "1 cascade, culled on the CPU", "xg.Deferred", false, 1, {}, 2048 },
            { "4 cascades evenly spread, 4096", "xg.Deferred", true, 4, { 0.25f, 0.5f, 0.75f }, 4096 },
            { "default cascades, 1000 wide", "xg.Forward", true, 0, {}, 1000 },
        };
        for (const SunRun& run : runs)
        {
            if (only >= 0 && &run != &runs[static_cast<size_t>(only) % std::size(runs)])
                continue;
            const SunPictures kept = DrawSunShadows<DeviceType>(name, run, SunMode::Kept, boxes, arguments...);
            const SunPictures always = DrawSunShadows<DeviceType>(name, run, SunMode::Always, boxes, arguments...);
            const SunPictures off = DrawSunShadows<DeviceType>(name, run, SunMode::Off, boxes, arguments...);
            const SunPictures dark = DrawSunShadows<DeviceType>(name, run, SunMode::Dark, boxes, arguments...);
            for (const SunPictures* pictures : { &kept, &always, &off, &dark })
                if (pictures->Frames.size() != SunFrames || pictures->Checks.size() != std::size(SunChecks))
                {
                    XG_CHECK(false);
                    return;
                }
            uint32_t different = 0;
            uint32_t restless = 0;
            uint64_t texels[2] = {};
            uint64_t walked = 0;
            uint32_t rounded = 0;
            const uint32_t edge = std::bit_floor(run.Resolution);
            const uint32_t count = run.Cascades == 0 ? rg::DefaultSunCascades : run.Cascades;
            const uint64_t tiles = count == 1 ? edge * edge : static_cast<uint64_t>(edge / 2) * (edge / 2) * count;
            for (uint32_t frame = 0; frame < SunFrames; ++frame)
            {
                uint32_t pixels = 0;
                int most = 0;
                for (size_t i = 0; i < kept.Frames[frame].size(); ++i)
                {
                    const int off = std::abs(kept.Frames[frame][i] - always.Frames[frame][i]);
                    pixels += off != 0 ? 1 : 0;
                    most = (std::max)(most, off);
                }
                rounded += pixels;
                if ((pixels > 4 || most > 40) && different++ < 6)
                    std::printf("    frame %u: %u pixels differ, most by %d\n", frame, pixels, most);
                const RenderStats& stats = kept.Stats[frame];
                texels[0] += stats.SunShadowTexelsDrawn;
                texels[1] += always.Stats[frame].SunShadowTexelsDrawn;
                walked += frame >= 10 && frame < 30 ? stats.SunShadowTexelsDrawn : 0;
                const bool still = (frame > 0 && frame < 10) || (frame > 30 && frame < 35) || (frame > 55 && frame < 60) || (frame > 81 && frame < 85) || (frame > 86 && frame < 90) || frame > 141;
                restless += still && (stats.SunShadowTexelsDrawn != 0 || stats.SunShadowCascadesDrawn != 0 || stats.DrawCalls != off.Stats[frame].DrawCalls) ? 1 : 0;
                XG_CHECK(off.Stats[frame].SunShadowCascades == 0 && off.Stats[frame].SunShadowTexelsDrawn == 0);
            }
            XG_CHECK(kept.Stats[0].SunShadowCascades == count * 2 && kept.Stats[0].SunShadowCascadesDrawn == count * 2 && kept.Stats[0].SunShadowTexelsDrawn == tiles * 2);
            XG_CHECK(kept.Stats[0].SunShadowBytes == static_cast<uint64_t>(edge) * (count == 2 ? edge / 2 : edge) * 4 * 2);
            XG_CHECK(kept.Stats[112].SunShadowCascades == 2);
            XG_CHECK(different == 0);
            XG_CHECK(rounded <= 20);
            XG_CHECK(restless == 0);
            XG_CHECK(walked > 0 && walked < tiles * 2 * 20 / 8);

            std::atomic<uint32_t> counts[3] = {};
            std::atomic<uint32_t> wrong[2] = {};
            for (size_t c = 0; c < std::size(SunChecks); ++c)
            {
                const SunFrame& frame = kept.Checks[c];
                const Vec3 look(frame.Camera.Target.x - frame.Camera.Eye.x, frame.Camera.Target.y - frame.Camera.Eye.y, frame.Camera.Target.z - frame.Camera.Eye.z);
                const Vec3 forward = Normalize(look);
                const Vec3 right = Normalize(Cross(frame.Camera.Up, forward));
                const Vec3 up = Cross(forward, right);
                const bool flat = frame.Orthographic > 0.0f;
                const float tangent = flat ? frame.Orthographic : std::tan(frame.Camera.FovY * 0.5f);
                const uint32_t used = flat ? 1 : count;
                float ends[rg::MaxSunCascades];
                rg::SunCascadeEnds(used, SunReach, run.Splits, ends);
                if (flat)
                    std::fill(std::begin(ends), std::end(ends), 34.0f);
                const float half = static_cast<float>(used == 1 ? edge / 2 : edge / 4) - static_cast<float>(rg::SunBorder);
                uint32_t mistakes = 0;
                for (uint32_t v = 0; v < 2; ++v)
                {
                    const size_t first = v * frame.Pixels.size() / 2;
                    const std::string label = std::string("sun ") + run.Label + " " + std::to_string(SunChecks[c]);
                    SavePicture(name, label.c_str(), v == 0 ? "a" : "b", frame.Pixels.data() + first);
                    std::atomic<uint32_t> bad = 0;
                    std::vector<uint8_t> marked(frame.Pixels.size() / 2, 40);
                    std::vector<std::thread> threads;
                    for (uint32_t t = 0; t < 6; ++t)
                        threads.emplace_back([&, t] {
                            for (uint32_t row = t; row < ShadowHeight / 3; row += 6)
                                for (uint32_t i = row * 3 * ShadowWidth + row % 3; i < (row * 3 + 1) * ShadowWidth; i += 3)
                                {
                                    const size_t at = first + i * 4;
                                    const int lit = off.Checks[c].Pixels[at];
                                    const int unlit = dark.Checks[c].Pixels[at];
                                    if (lit < unlit + 8)
                                        continue;
                                    const float x = ((static_cast<float>(i % ShadowWidth) + 0.5f) / ShadowWidth * 2.0f - 1.0f) * tangent * ShadowWidth / ShadowHeight;
                                    const float y = (1.0f - (static_cast<float>(i / ShadowWidth) + 0.5f) / ShadowHeight * 2.0f) * tangent;
                                    const Vec3 from = flat ? frame.Camera.Eye + right * x + up * y : frame.Camera.Eye;
                                    const Vec3 ray = flat ? forward : forward + right * x + up * y;
                                    Vec3 normal;
                                    const float hit = CastRay(frame.Boxes, v == 0, from, ray, &normal);
                                    const Vec3 point = from + ray * hit;
                                    const Vec3 away = point - frame.Camera.Eye;
                                    const float distance = std::sqrt(Dot(away, away));
                                    if (hit > 1e29f || (flat ? hit > SunReach : distance > SunReach * 0.89f))
                                        continue;
                                    float texel = 0.0f;
                                    for (uint32_t k = 0; k < used; ++k)
                                        if (k == 0 || distance > ends[k - 1] * 0.89f)
                                            texel = ends[k] / half;
                                    Reached reached = CastToSun(frame.Boxes, v == 0, frame.Sun, point, normal, texel, 5);
                                    const int value = frame.Pixels[at];
                                    auto agrees = [&] { return std::abs(value - (reached == Reached::Lit ? lit : unlit)) <= 1; };
                                    if (reached != Reached::Mixed && !agrees())
                                        reached = CastToSun(frame.Boxes, v == 0, frame.Sun, point, normal, texel, 41);
                                    if (reached == Reached::Mixed)
                                    {
                                        ++counts[2];
                                        continue;
                                    }
                                    const int kind = reached == Reached::Lit ? 0 : 1;
                                    const bool same = agrees();
                                    ++counts[kind];
                                    wrong[kind] += same ? 0 : 1;
                                    bad += same ? 0 : 1;
                                    marked[i * 4] = same ? static_cast<uint8_t>(value) : 255;
                                    marked[i * 4 + 1] = marked[i * 4 + 2] = same ? static_cast<uint8_t>(value) : 0;
                                }
                        });
                    for (std::thread& thread : threads)
                        thread.join();
                    SavePicture(name, label.c_str(), v == 0 ? "a checked" : "b checked", marked.data());
                    mistakes += bad;
                }
                if (mistakes != 0)
                    std::printf("    frame %u: %u wrong\n", SunChecks[c], mistakes);
            }
            std::printf("  sun, %s: %u lit pixels (%u wrong), %u dark (%u wrong), %u next to edges; %u of %u frames differ from drawn whole (%u pixels rounded), %u still ones draw; %.1f%% of the texels drawn, walking %.1f%%\n",
                run.Label, counts[0].load(), wrong[0].load(), counts[1].load(), wrong[1].load(), counts[2].load(), different, SunFrames, rounded, restless,
                100.0 * static_cast<double>(texels[0]) / static_cast<double>(texels[1]), 100.0 * static_cast<double>(walked) / static_cast<double>(tiles * 2 * 20));
            XG_CHECK(counts[0] > 5000 && counts[1] > 1500);
            XG_CHECK(wrong[0] == 0);
            XG_CHECK(wrong[1] == 0);
        }
        XG_CHECK(_problems == problems);
    }

#include "SoftShadowTest.inl"
#include "OcclusionTest.inl"
#include "AntiAliasingTest.inl"
#include "TemporalTest.inl"
#include "GradingTest.inl"
#include "ExposureTest.inl"

    // What moods change in the picture of an open plain: exposure, sky, fog and tonemap, for the project's, a scene's, a
    // zone's and a script's mood, and for two cameras of which only one is in a zone.
    template <typename DeviceType, typename... Arguments>
    void TestMoodPictures(const char* name, Arguments&&... arguments)
    {
        const auto linear = [](uint8_t value) {
            const float c = static_cast<float>(value) / 255.0f;
            return c <= 0.04045f ? c / 12.92f : std::pow((c + 0.055f) / 1.055f, 2.4f);
        };
        HiddenWindow window;
        RendererCore renderer(xgMakeUnique<DeviceType>(std::forward<Arguments>(arguments)...), name);
        const bool ready = renderer.Initialize(window);
        XG_CHECK(ready);
        if (!ready)
            return;
        MaterialDesc desc = {};
        desc.Shader = CreateSurface(renderer);
        desc.Params[0] = 0.5f;
        desc.Params[1] = 0.4f;
        desc.Params[2] = 0.2f;
        const SolidBox plain = MakeBox(Vec3(0.0f, -0.5f, 0.0f), Vec3(2000.0f, 1.0f, 2000.0f), Vec3(0.0f, 0.0f, 0.0f));
        SceneDraw draw = {};
        draw.Mesh = CreateBox(renderer);
        draw.Material = renderer.CreateMaterial(&desc);
        std::memcpy(draw.World, plain.World, sizeof(draw.World));
        renderer.SetSceneDraws(&draw, 1);
        SceneLight light = {};
        light.Type = LightType::Directional;
        light.Direction[1] = -1.0f;
        light.Color[0] = light.Color[1] = light.Color[2] = 0.4f;
        renderer.SetSceneLights(&light, 1);
        uint64_t views[2];
        for (int i = 0; i < 2; ++i)
        {
            views[i] = renderer.CreateRenderView(ShadowWidth, ShadowHeight);
            renderer.SetRenderViewFlags(views[i], RenderViewFlags::PlayerView);
            RenderViewCamera camera = {};
            camera.Eye = Vec3(200.0f * static_cast<float>(i), 3.0f, 0.0f);
            camera.Target = camera.Eye + Vec3(0.0f, -0.4f, 1.0f);
            camera.Up = Vec3(0.0f, 1.0f, 0.0f);
            camera.FovY = 1.2f;
            camera.NearZ = 0.1f;
            camera.FarZ = 3000.0f;
            camera.ClearColor = Color(0.05f, 0.05f, 0.05f, 1.0f);
            renderer.SetRenderViewCamera(views[i], &camera);
        }
        SceneCamera main = {};
        main.Flags = static_cast<SceneCameraFlags>(static_cast<uint32_t>(SceneCameraFlags::Main) | static_cast<uint32_t>(SceneCameraFlags::Sky));
        main.Eye[1] = 3.0f;
        main.Target[1] = 2.6f;
        main.Target[2] = 1.0f;
        main.Up[1] = 1.0f;
        main.FieldOfView = 1.2f;
        main.NearZ = 0.1f;
        main.FarZ = 3000.0f;
        renderer.SetSceneCameras(&main, 1);
        const auto mood = [&](std::vector<RenderMoodOverride> overrides) {
            RenderMoodDesc made = {};
            made.Size = sizeof(made);
            made.OverrideCount = static_cast<uint32_t>(overrides.size());
            made.Overrides = overrides.data();
            return renderer.CreateRenderMood(&made);
        };
        const uint64_t flat = mood({ { "xg.OutputTransform", "Tonemap", { 3.0f } } });
        const uint64_t bright = mood({ { "xg.Environment", "Exposure", { 2.0f } } });
        const uint64_t sky = mood({ { "xg.Environment", "SkyColor", { 0.2f, 0.4f, 0.8f, 1.0f } } });
        const uint64_t fog = mood({ { "xg.Environment", "Fog", { 1.0f } }, { "xg.Environment", "FogColor", { 0.3f, 0.1f, 0.05f, 1.0f } },
            { "xg.Environment", "FogStart", { 40.0f } }, { "xg.Environment", "FogDensity", { 1.0f } } });
        const uint64_t aces = mood({ { "xg.OutputTransform", "Tonemap", { 1.0f } } });
        XG_CHECK(flat != 0 && bright != 0 && sky != 0 && fog != 0 && aces != 0);
        const auto layer = [](uint64_t id, MoodLayer at, float weight) {
            SceneMoodZone zone = {};
            zone.Mood = id;
            zone.Shape = MoodZoneShape::Global;
            zone.Weight = weight;
            zone.Layer = at;
            zone.Axes[0] = zone.Axes[4] = zone.Axes[8] = 1.0f;
            return zone;
        };
        using Picture = std::vector<uint8_t>;
        const auto take = [&](const char* what, std::vector<SceneMoodZone> zones) {
            zones.insert(zones.begin(), layer(flat, MoodLayer::Project, 1.0f));
            renderer.SetSceneMoodZones(zones.data(), static_cast<uint32_t>(zones.size()));
            for (int frame = 0; frame < 2; ++frame)
            {
                renderer.SubmitUI(nullptr);
                renderer.Render();
            }
            std::array<Picture, 2> pictures;
            for (int i = 0; i < 2; ++i)
            {
                pictures[i].resize(static_cast<size_t>(ShadowWidth) * ShadowHeight * 4);
                XG_CHECK(renderer.ReadRenderView(views[i], pictures[i].data(), pictures[i].size()));
            }
            SavePicture(name, "mood", what, pictures[0].data());
            return pictures;
        };
        const auto at = [&](const Picture& picture, uint32_t row, uint32_t c) { return linear(picture[(static_cast<size_t>(row) * ShadowWidth + ShadowWidth / 2) * 4 + c]); };
        const auto scaled = [&](const char* what, const Picture& from, const Picture& to, float scale) {
            uint32_t wrong = 0;
            for (size_t i = 0; i < from.size(); ++i)
                if (i % 4 != 3 && std::fabs(linear(to[i]) - (std::min)(linear(from[i]) * scale, 1.0f)) > 0.02f)
                    ++wrong;
            std::printf("  mood pictures, %s: %u wrong\n", what, wrong);
            XG_CHECK(wrong == 0);
        };
        constexpr uint32_t Near = ShadowHeight - 2;
        for (const char* base : { "xg.Forward", "xg.Deferred" })
        {
            XG_CHECK(renderer.SetRenderBasePipeline(rg::AllViewKinds, base));
            const auto plainPictures = take("none", {});
            const Picture& none = plainPictures[0];
            XG_CHECK(at(none, Near, 0) > 0.1f && at(none, Near, 0) < 0.45f && std::fabs(at(none, 0, 0) - linear(13)) < 0.01f);
            scaled("exposure of a scene", none, take("scene", { layer(bright, MoodLayer::Scene, 1.0f) })[0], 2.0f);
            scaled("halfway to that scene", none, take("fade", { layer(0, MoodLayer::Scene, 1.0f), layer(bright, MoodLayer::Scene, 0.5f) })[0], 1.5f);
            scaled("a quarter of a script's", none, take("script", { layer(bright, MoodLayer::Script, 0.25f) })[0], 1.25f);

            renderer.SetRenderViewFlags(views[0], static_cast<RenderViewFlags>(static_cast<uint32_t>(RenderViewFlags::PlayerView) | static_cast<uint32_t>(RenderViewFlags::UseMainCamera)));
            const Picture blue = take("sky", { layer(sky, MoodLayer::Scene, 1.0f) })[0];
            renderer.SetRenderViewFlags(views[0], RenderViewFlags::PlayerView);
            XG_CHECK(std::fabs(at(blue, 0, 0) - linear(51)) < 0.02f && std::fabs(at(blue, 0, 1) - linear(102)) < 0.02f && std::fabs(at(blue, 0, 2) - linear(204)) < 0.02f);
            XG_CHECK(std::fabs(at(blue, Near, 0) - at(none, Near, 0)) < 0.02f);
            XG_CHECK(std::fabs(at(take("sky without a sky camera", { layer(sky, MoodLayer::Scene, 1.0f) })[0], 0, 2) - linear(13)) < 0.01f);

            const Picture foggy = take("fog", { layer(fog, MoodLayer::Scene, 1.0f) })[0];
            uint32_t horizon = 0;
            while (horizon + 1 < ShadowHeight && std::fabs(at(none, horizon, 0) - at(none, 0, 0)) < 0.02f)
                ++horizon;
            XG_CHECK(horizon > 2 && horizon + 3 < Near);
            XG_CHECK(std::fabs(at(foggy, horizon + 1, 0) - 0.3f) < 0.02f && std::fabs(at(foggy, horizon + 1, 1) - 0.1f) < 0.02f);
            XG_CHECK(std::fabs(at(foggy, Near, 0) - at(none, Near, 0)) < 0.02f);
            scaled("fog under half weight", none, take("fog 0.4", { layer(fog, MoodLayer::Zone, 0.4f) })[0], 1.0f);

            const Picture curved = take("tonemap", { layer(aces, MoodLayer::Scene, 1.0f) })[0];
            XG_CHECK(curved != none);
            XG_CHECK(take("tonemap 0.49", { layer(0, MoodLayer::Scene, 1.0f), layer(aces, MoodLayer::Scene, 0.49f) })[0] == none);
            XG_CHECK(take("tonemap 0.5", { layer(0, MoodLayer::Scene, 1.0f), layer(aces, MoodLayer::Scene, 0.5f) })[0] == curved);

            SceneMoodZone box = layer(bright, MoodLayer::Zone, 1.0f);
            box.Shape = MoodZoneShape::Box;
            box.Center[0] = 200.0f;
            box.Extents[0] = box.Extents[1] = box.Extents[2] = 20.0f;
            const auto two = take("two cameras", { box });
            scaled("the camera outside a zone", none, two[0], 1.0f);
            scaled("the camera inside it", plainPictures[1], two[1], 2.0f);
        }
    }

    // The shadow cascades debug view mode on an open plain: every pixel is the frame's own brightness times the tint of its cascade.
    template <typename DeviceType, typename... Arguments>
    void TestCascadeView(const char* name, Arguments&&... arguments)
    {
        constexpr float Tints[5][3] = {
            { 0.471f, 1.000f, 0.432f },
            { 0.336f, 0.550f, 1.000f },
            { 1.000f, 0.796f, 0.208f },
            { 1.000f, 0.358f, 0.270f },
            { 1.0f, 1.0f, 1.0f },
        };
        const auto linear = [](uint8_t value) {
            const float c = static_cast<float>(value) / 255.0f;
            return c <= 0.04045f ? c / 12.92f : std::pow((c + 0.055f) / 1.055f, 2.4f);
        };
        HiddenWindow window;
        RendererCore renderer(xgMakeUnique<DeviceType>(std::forward<Arguments>(arguments)...), name);
        const bool ready = renderer.Initialize(window);
        XG_CHECK(ready);
        if (!ready)
            return;
        MaterialDesc desc = {};
        desc.Shader = CreateSurface(renderer);
        desc.Params[0] = 0.9f;
        desc.Params[1] = 0.6f;
        desc.Params[2] = 0.3f;
        const SolidBox plain = MakeBox(Vec3(0.0f, -0.5f, 0.0f), Vec3(400.0f, 1.0f, 400.0f), Vec3(0.0f, 0.0f, 0.0f));
        SceneDraw draw = {};
        draw.Mesh = CreateBox(renderer);
        draw.Material = renderer.CreateMaterial(&desc);
        std::memcpy(draw.World, plain.World, sizeof(draw.World));
        renderer.SetSceneDraws(&draw, 1);
        SceneLight light = {};
        light.Type = LightType::Directional;
        light.Direction[1] = -1.0f;
        light.Color[0] = light.Color[1] = light.Color[2] = 0.7f;
        renderer.SetSceneLights(&light, 1);
        const uint64_t view = renderer.CreateRenderView(ShadowWidth, ShadowHeight);
        renderer.SetRenderViewFlags(view, RenderViewFlags::PlayerView);
        RenderViewCamera camera = {};
        camera.Eye = Vec3(0.0f, 3.0f, 0.0f);
        camera.Target = Vec3(0.0f, 2.6f, 1.0f);
        camera.Up = Vec3(0.0f, 1.0f, 0.0f);
        camera.FovY = 1.2f;
        camera.NearZ = 0.1f;
        camera.FarZ = 500.0f;
        camera.ClearColor = Color(0.0f, 0.0f, 0.0f, 1.0f);
        renderer.SetRenderViewCamera(view, &camera);
        const Vec3 forward = Normalize(camera.Target - camera.Eye);
        const Vec3 right = Normalize(Cross(camera.Up, forward));
        const Vec3 up = Cross(forward, right);
        const float tangent = std::tan(camera.FovY * 0.5f);
        for (const char* base : { "xg.Forward", "xg.Deferred" })
            for (uint32_t count = 0; count <= rg::MaxSunCascades; ++count)
            {
                XG_CHECK(renderer.SetRenderBasePipeline(rg::AllViewKinds, base));
                SceneEnvironment environment = {};
                environment.Size = sizeof(environment);
                environment.ShadowLight = count == 0 ? -1 : 0;
                environment.ShadowResolution = 1024;
                environment.ShadowCascades = count;
                float splits[rg::MaxSunCascades - 1];
                rg::BalancedSunSplits((std::max)(count, 1u), splits);
                std::copy(std::begin(splits), std::end(splits), environment.ShadowCascadeSplits);
                environment.ShadowDistance = SunReach;
                for (float& value : environment.Ambient)
                    value = 0.1f;
                environment.Exposure = 1.0f;
                environment.ShadowBias = 0.0005f;
                environment.ShadowNormalBias = 0.02f;
                environment.ShadowStrength = 1.0f;
                environment.Tonemap = TonemapCurve::None;
                renderer.SetSceneEnvironment(&environment);
                float ends[rg::MaxSunCascades];
                rg::SunCascadeEnds((std::max)(count, 1u), SunReach, splits, ends);
                std::vector<uint8_t> pictures[2];
                for (int tinted = 0; tinted < 2; ++tinted)
                {
                    RenderViewDebug debug = { sizeof(RenderViewDebug), static_cast<uint32_t>(tinted ? RenderViewDebugMode::ShadowCascades : RenderViewDebugMode::None), 0, 0, 0 };
                    renderer.SetRenderViewDebug(view, &debug);
                    for (int frame = 0; frame < 2; ++frame)
                    {
                        renderer.SubmitUI(nullptr);
                        renderer.Render();
                    }
                    pictures[tinted].resize(static_cast<size_t>(ShadowWidth) * ShadowHeight * 4);
                    XG_CHECK(renderer.ReadRenderView(view, pictures[tinted].data(), pictures[tinted].size()));
                }
                uint32_t pixels[5] = {};
                uint32_t wrong = 0;
                for (uint32_t i = 0; i < ShadowWidth * ShadowHeight; ++i)
                {
                    const float x = ((static_cast<float>(i % ShadowWidth) + 0.5f) / ShadowWidth * 2.0f - 1.0f) * tangent * ShadowWidth / ShadowHeight;
                    const float y = (1.0f - (static_cast<float>(i / ShadowWidth) + 0.5f) / ShadowHeight * 2.0f) * tangent;
                    const Vec3 ray = forward + right * x + up * y;
                    if (ray.y > -0.03f)
                        continue;
                    const float distance = camera.Eye.y / -ray.y * std::sqrt(Dot(ray, ray));
                    uint32_t index = 0;
                    while (index < count && distance >= ends[index])
                        ++index;
                    const float fade = index < count ? std::clamp((distance / ends[index] - 0.9f) * 10.0f, 0.0f, 1.0f) : 0.0f;
                    const uint32_t from = index < count ? index : 4;
                    const uint32_t to = index + 1 < count ? index + 1 : 4;
                    ++pixels[from];
                    bool same = true;
                    const float grey = linear(pictures[0][i * 4]) * 0.2126f + linear(pictures[0][i * 4 + 1]) * 0.7152f + linear(pictures[0][i * 4 + 2]) * 0.0722f;
                    for (uint32_t c = 0; c < 3; ++c)
                    {
                        const float tint = Tints[from][c] + (Tints[to][c] - Tints[from][c]) * fade;
                        same &= std::fabs(linear(pictures[1][i * 4 + c]) - grey * tint) < 0.02f;
                    }
                    wrong += same ? 0 : 1;
                }
                SavePicture(name, (std::string("cascade view ") + base + " " + std::to_string(count)).c_str(), "tinted", pictures[1].data());
                std::printf("  cascade view, %s, %u: %u %u %u %u pixels in cascades, %u past them, %u wrong\n", base, count, pixels[0], pixels[1], pixels[2], pixels[3], pixels[4], wrong);
                XG_CHECK(wrong == 0);
                for (uint32_t c = 0; c < count; ++c)
                    XG_CHECK(pixels[c] > 500);
                XG_CHECK(pixels[4] > 500);
            }
    }

    // The game's UI as the GPU draws it: gradients, shadows, masks, soft edges and what is blurred behind a box.
    template <typename DeviceType, typename... Arguments>
    void TestGameUI(const char* name, Arguments&&... arguments)
    {
        constexpr int Size = 256;
        const int problems = _problems;
        HiddenWindow window;
        RendererCore renderer(xgMakeUnique<DeviceType>(std::forward<Arguments>(arguments)...), name);
        const bool ready = renderer.Initialize(window);
        XG_CHECK(ready);
        if (!ready)
            return;
        std::vector<uint8_t> texels(64 * 64 * 4, 255);
        for (int i = 0; i < 64 * 64; ++i)
            texels[static_cast<size_t>(i) * 4 + 3] = i % 64 < 32 ? 0 : 255;
        const TextureMip mip = { texels.data(), texels.size(), 64 * 4 };
        TextureDesc picture = {};
        picture.Width = picture.Height = 64;
        picture.Format = TextureFormat::RGBA8;
        picture.MipCount = 1;
        const uint64_t mask = renderer.CreateTexture(&picture, &mip);
        XG_CHECK(mask != 0);

        const uint64_t view = renderer.CreateRenderView(Size, Size);
        std::vector<uint8_t> pixels(Size * Size * 4);
        const auto at = [&](int x, int y, int channel = 0) { return static_cast<int>(pixels[static_cast<size_t>((y * Size + x) * 4 + channel)]); };
        const auto about = [](int value, int wanted, int range) { return std::abs(value - wanted) <= range; };
        const auto box = [](float x, float y, float w, float h, uint32_t fill) {
            UIPrimitive primitive = {};
            primitive.Rect[0] = x;
            primitive.Rect[1] = y;
            primitive.Rect[2] = w;
            primitive.Rect[3] = h;
            primitive.UV[2] = primitive.UV[3] = 1.0f;
            primitive.Fill = fill;
            primitive.Texture = primitive.Clip = UINoIndex;
            return primitive;
        };
        const auto draw = [&](const std::vector<UIPrimitive>& primitives, const std::vector<UIClip>& clips = {}) {
            const UITransform transform = { { 1.0f, 0.0f, 0.0f, 1.0f, 0.0f, 0.0f }, 1.0f, 0.0f };
            UIRenderList list = {};
            list.Size = sizeof(list);
            list.PrimitiveCount = static_cast<uint32_t>(primitives.size());
            list.Primitives = primitives.data();
            list.TransformCount = 1;
            list.Transforms = &transform;
            list.ClipCount = static_cast<uint32_t>(clips.size());
            list.Clips = clips.data();
            list.TextureCount = 1;
            list.Textures = &mask;
            list.ToClip[0] = 2.0f / Size;
            list.ToClip[5] = -2.0f / Size;
            list.ToClip[10] = list.ToClip[15] = 1.0f;
            list.ToClip[12] = -1.0f;
            list.ToClip[13] = 1.0f;
            renderer.SetRenderViewUI(view, &list);
            for (int frame = 0; frame < 3; ++frame)
            {
                renderer.SubmitUI(nullptr);
                renderer.Render();
            }
            XG_CHECK(renderer.ReadRenderView(view, pixels.data(), pixels.size()));
        };
        constexpr uint32_t Black = 0xFF000000u;
        constexpr uint32_t White = 0xFFFFFFFFu;
        const UIPrimitive ground = box(0, 0, Size, Size, Black);

        UIPrimitive linear = box(0, 0, Size, 128, Black);
        linear.FillEnd = White;
        linear.Gradient = 1;
        linear.GradientX = 1.0f / Size;
        UIPrimitive radial = box(0, 128, Size, 128, White);
        radial.FillEnd = Black;
        radial.Gradient = 2;
        draw({ linear, radial });
        bool even = true;
        for (int x = 0; x < Size; ++x)
            even &= about(at(x, 64), x, 2);
        XG_CHECK(even);
        XG_CHECK(at(128, 192) > 250 && at(2, 192) < 8 && about(at(64, 192), 128, 4) && about(at(128, 160), 128, 4));

        UIPrimitive shadow = box(64, 64, 128, 128, White);
        const float inside[4] = { 64.0f, 64.0f, 128.0f, 128.0f };
        std::memcpy(shadow.UV, inside, sizeof(inside));
        shadow.Kind = UIPrimitiveKind::Shadow;
        shadow.Softness = 10.0f;
        draw({ ground, shadow });
        XG_CHECK(at(128, 128) == 0 && at(70, 128) == 0);
        XG_CHECK(about(at(62, 128), 184, 8) && about(at(128, 62), 184, 8) && about(at(193, 128), 184, 8));
        XG_CHECK(at(30, 128) < 12 && at(4, 4) == 0 && at(52, 128) > at(42, 128) && at(62, 62) < at(62, 128));

        std::vector<UIClip> clips(2);
        for (UIClip& clip : clips)
        {
            clip = {};
            clip.Inverse[0] = clip.Inverse[3] = 1.0f;
            clip.Parent = clip.Texture = UINoIndex;
            clip.Rect[2] = clip.Rect[3] = clip.UV[2] = clip.UV[3] = 1.0f;
            clip.Rect[2] = Size;
        }
        clips[0].Rect[3] = 128.0f;
        clips[0].Texture = 0;
        clips[1].Rect[1] = clips[1].Rect[3] = 128.0f;
        clips[1].Softness = 40.0f;
        UIPrimitive masked = box(0, 0, Size, Size, White);
        masked.Clip = 0;
        UIPrimitive soft = masked;
        soft.Clip = 1;
        draw({ ground, masked, soft }, clips);
        XG_CHECK(at(60, 64) == 0 && at(200, 64) == 255 && at(100, 64) == 0);
        XG_CHECK(at(128, 192) > 250 && at(2, 192) < 60 && at(20, 192) > at(5, 192) && at(253, 192) < 60 && at(128, 130) < 60);

        UIPrimitive glass = box(0, 0, Size, 128, White);
        glass.Kind = UIPrimitiveKind::Backdrop;
        glass.Softness = 24.0f;
        const UIPrimitive half = box(128, 0, 128, Size, White);
        draw({ ground, half, glass });
        XG_CHECK(at(126, 200) == 0 && at(129, 200) == 255);
        XG_CHECK(about(at(128, 60), 188, 12) && at(40, 60) < 8 && at(216, 60) > 247);
        bool rising = true;
        for (int x = 1; x < Size; ++x)
            rising &= at(x, 60) >= at(x - 1, 60) - 1;
        XG_CHECK(rising);

        // The second glass shows the first one's box blurred, not only what was there before both.
        UIPrimitive second = box(64, 32, 128, 64, White);
        second.Kind = UIPrimitiveKind::Backdrop;
        second.Softness = 24.0f;
        draw({ ground, glass, box(96, 0, 64, 128, White), second });
        XG_CHECK(at(128, 64) > 200 && at(80, 64) > 40 && at(40, 64) == 0);

        // A render texture without a camera holds the UI alone: nothing where there is none.
        const auto send = [&](const std::vector<UIPrimitive>& primitives, auto&& to) {
            const UITransform transform = { { 1.0f, 0.0f, 0.0f, 1.0f, 0.0f, 0.0f }, 1.0f, 0.0f };
            UIRenderList list = {};
            list.Size = sizeof(list);
            list.PrimitiveCount = static_cast<uint32_t>(primitives.size());
            list.Primitives = primitives.data();
            list.TransformCount = 1;
            list.Transforms = &transform;
            list.TextureCount = 1;
            list.Textures = &mask;
            list.ToClip[0] = 2.0f / Size;
            list.ToClip[5] = -2.0f / Size;
            list.ToClip[10] = list.ToClip[15] = 1.0f;
            list.ToClip[12] = -1.0f;
            list.ToClip[13] = 1.0f;
            to(list);
        };
        const auto render = [&](uint64_t of) {
            for (int frame = 0; frame < 3; ++frame)
            {
                renderer.SubmitUI(nullptr);
                renderer.Render();
            }
            XG_CHECK(renderer.ReadRenderView(of, pixels.data(), pixels.size()));
        };
        RenderTargetDesc screen = {};
        screen.Size = sizeof(screen);
        screen.Width = screen.Height = Size;
        screen.Update = RenderTextureUpdate::EveryFrame;
        const uint64_t target = renderer.CreateRenderTarget(&screen);
        XG_CHECK(target != 0);
        const auto count = [&] {
            RenderStats stats = {};
            stats.Size = sizeof(stats);
            renderer.GetRenderStats(&stats);
            return stats.RenderTargets;
        };
        send({ box(64, 64, 128, 128, 0xFF0000FFu) }, [&](const UIRenderList& list) { renderer.SetRenderViewUI(target, &list); });
        renderer.SubmitUI(nullptr);
        renderer.Render();
        XG_CHECK(count() == 1);
        render(target);
        XG_CHECK(at(128, 128) == 255 && at(128, 128, 1) == 0 && at(128, 128, 3) == 255 && at(10, 10) == 0 && at(10, 10, 3) == 0);
        XG_CHECK(count() == 0);
        renderer.SetRenderViewUI(target, nullptr);
        render(target);
        XG_CHECK(at(128, 128, 3) == 0);

        // A surface 2 units before the eye covers the middle quarter of a view of 90 degrees.
        renderer.SetRenderViewUI(view, nullptr);
        RenderViewCamera camera = {};
        camera.Target = Vec3(0.0f, 0.0f, 1.0f);
        camera.Up = Vec3(0.0f, 1.0f, 0.0f);
        camera.FovY = 1.5707963f;
        camera.NearZ = 0.1f;
        camera.FarZ = 100.0f;
        renderer.SetRenderViewCamera(view, &camera);
        renderer.SetRenderViewFlags(view, RenderViewFlags::PlayerView);
        UISurfacePlace place = {};
        place.Size = sizeof(place);
        place.Width = place.Height = Size;
        place.ToWorld[0] = 2.0f / Size;
        place.ToWorld[5] = -2.0f / Size;
        place.ToWorld[10] = place.ToWorld[15] = 1.0f;
        place.ToWorld[12] = -1.0f;
        place.ToWorld[13] = 1.0f;
        place.ToWorld[14] = 2.0f;
        const auto surface = [&](UISurfaceFlags flags) {
            place.Flags = flags;
            send({ box(0, 0, 128, Size, 0xFF0000FFu), box(128, 0, 128, Size, 0xFF00FF00u) }, [&](const UIRenderList& list) { renderer.SetUISurface(5, &list, &place); });
            render(view);
        };
        for (const UISurfaceFlags flags : { UISurfaceFlags::None, UISurfaceFlags::AffectedByPost })
        {
            surface(flags);
            XG_CHECK(at(100, 128) > 200 && at(100, 128, 1) < 40 && at(156, 128, 1) > 200 && at(156, 128) < 40);
            XG_CHECK(at(60, 128) < 40 && at(100, 60) < 40 && at(196, 128, 1) < 40);
        }
        std::vector<shaders::SceneLitVertex> corners;
        for (int i = 0; i < 4; ++i)
            corners.push_back({ i % 2 != 0 ? 4.0f : 0.0f, i / 2 != 0 ? 4.0f : -4.0f, 1.0f, 0.0f, 0.0f, -1.0f, 1.0f, 0.0f, 0.0f, 1.0f, 0.0f, 0.0f, Color32(0, 0, 0, 255) });
        const uint16_t indices[6] = { 0, 2, 1, 1, 2, 3 };
        const MeshDesc wall = { 4, static_cast<int32_t>(sizeof(shaders::SceneLitVertex)), corners.data(), 6, IndexFormat::UInt16, indices };
        SceneDraw before = {};
        before.Mesh = renderer.CreateMesh(&wall);
        before.World[0] = before.World[5] = before.World[10] = before.World[15] = 1.0f;
        renderer.SetSceneDraws(&before, 1);
        surface(UISurfaceFlags::None);
        XG_CHECK(at(100, 128) > 200 && at(156, 128, 1) < 60);
        surface(UISurfaceFlags::AlwaysOnTop);
        XG_CHECK(at(100, 128) > 200 && at(156, 128, 1) > 200);
        renderer.SetSceneDraws(nullptr, 0);
        const auto turned = [&](UISurfaceFlags flags) {
            place.ToWorld[0] = -2.0f / Size;
            place.ToWorld[12] = 1.0f;
            surface(flags);
        };
        turned(UISurfaceFlags::None);
        XG_CHECK(at(100, 128) < 40 && at(156, 128, 1) < 40);
        turned(UISurfaceFlags::DoubleSided);
        XG_CHECK(at(156, 128) > 200 && at(100, 128, 1) > 200);
        turned(UISurfaceFlags::FaceCamera);
        XG_CHECK(at(100, 128) > 200 && at(156, 128, 1) > 200);
        renderer.SetUISurface(5, nullptr, nullptr);
        render(view);
        XG_CHECK(at(100, 128) < 40 && at(156, 128, 1) < 40);

        XG_CHECK(_problems == problems);
        renderer.DestroyTexture(mask);
        std::printf("  game UI drawn on %s\n", name);
    }

    // GPU time of 20,000 detailed boxes at 1920x1080 with and without occlusion culling: behind a wall, and seen from above
    // where nearly nothing hides anything (what the culling costs). Alternates the two so that both see the same clocks.
    template <typename DeviceType, typename... Arguments>
    void Benchmark(const char* name, Arguments&&... arguments)
    {
        for (const bool wall : { true, false })
        {
            HiddenWindow windows[2];
            xgUniquePtr<RendererCore> renderers[2];
            uint64_t views[2] = {};
            for (int on = 0; on < 2; ++on)
            {
                _putenv_s("XG_RENDER_OCCLUSION", on ? "1" : "0");
                renderers[on] = xgMakeUnique<RendererCore>(xgMakeUnique<DeviceType>(arguments...), name);
                if (!renderers[on]->Initialize(windows[on]))
                    return;
                constexpr int Detail = 12;
                std::vector<shaders::SceneLitVertex> vertices;
                std::vector<uint16_t> indices;
                for (int face = 0; face < 6; ++face)
                {
                    const int axis = face / 2;
                    const float side = face % 2 == 0 ? 1.0f : -1.0f;
                    const int first = static_cast<int>(vertices.size());
                    for (int i = 0; i < (Detail + 1) * (Detail + 1); ++i)
                    {
                        float p[3] = {};
                        p[axis] = side * 0.5f;
                        p[(axis + 1) % 3] = (static_cast<float>(i % (Detail + 1)) / Detail - 0.5f) * side;
                        p[(axis + 2) % 3] = static_cast<float>(i / (Detail + 1)) / Detail - 0.5f;
                        float n[3] = {};
                        n[axis] = side;
                        vertices.push_back({ p[0], p[1], p[2], n[0], n[1], n[2], 1.0f, 0.0f, 0.0f, 1.0f, 0.0f, 0.0f, Color32(255, 255, 255, 255) });
                    }
                    for (int i = 0; i < Detail * Detail; ++i)
                    {
                        const int corner = first + i / Detail * (Detail + 1) + i % Detail;
                        for (int offset : { 0, 1, Detail + 2, 0, Detail + 2, Detail + 1 })
                            indices.push_back(static_cast<uint16_t>(corner + offset));
                    }
                }
                const MeshDesc mesh = { static_cast<int32_t>(vertices.size()), static_cast<int32_t>(sizeof(shaders::SceneLitVertex)), vertices.data(),
                    static_cast<int32_t>(indices.size()), IndexFormat::UInt16, indices.data() };
                const uint64_t box = renderers[on]->CreateMesh(&mesh);
                views[on] = renderers[on]->CreateRenderView(1920, 1080);
                renderers[on]->SetRenderViewFlags(views[on], RenderViewFlags::PlayerView);
                std::vector<SceneDraw> draws(20000);
                for (int i = 0; i < static_cast<int>(draws.size()); ++i)
                {
                    SceneDraw& draw = draws[static_cast<size_t>(i)];
                    draw = {};
                    draw.Mesh = box;
                    draw.World[0] = draw.World[5] = draw.World[10] = 0.3f;
                    draw.World[12] = static_cast<float>(i % 200 - 100) * 0.5f;
                    draw.World[14] = 10.0f + static_cast<float>(i / 200) * 0.5f;
                    draw.World[15] = 1.0f;
                }
                if (wall)
                {
                    draws[0].World[0] = 200.0f;
                    draws[0].World[5] = 40.0f;
                    draws[0].World[12] = 0.0f;
                    draws[0].World[14] = 5.0f;
                }
                renderers[on]->SetSceneDraws(draws.data(), static_cast<uint32_t>(draws.size()));
                RenderViewCamera camera = {};
                camera.Eye = wall ? Vec3(0.0f, 1.0f, 0.0f) : Vec3(0.0f, 35.0f, 0.0f);
                camera.Target = wall ? Vec3(0.0f, 1.0f, 10.0f) : Vec3(0.0f, 0.0f, 32.0f);
                camera.Up = Vec3(0.0f, 1.0f, 0.0f);
                camera.FovY = 1.2f;
                camera.NearZ = 0.1f;
                camera.FarZ = 200.0f;
                renderers[on]->SetRenderViewCamera(views[on], &camera);
            }
            std::vector<float> times[2];
            RenderStats stats[2] = {};
            for (int round = 0; round < 10; ++round)
                for (int on = 0; on < 2; ++on)
                    for (int frame = 0; frame < 100; ++frame)
                    {
                        renderers[on]->Render();
                        stats[on].Size = sizeof(RenderStats);
                        if (renderers[on]->GetRenderStats(&stats[on]) && round > 0 && frame > 20)
                            times[on].push_back(stats[on].GpuMs);
                    }
            for (std::vector<float>& values : times)
                std::sort(values.begin(), values.end());
            std::printf("  %s %s: GPU %.3f ms without occlusion culling (%u drawn), %.3f ms with (%u drawn, %u hidden)\n", name,
                wall ? "behind a wall" : "from above", times[0][times[0].size() / 2], stats[0].Draws, times[1][times[1].size() / 2], stats[1].Draws, stats[1].Occluded);
        }
    }

    // GPU times of the renderer with and without drawing by meshlet (both with occlusion culling), the camera swaying.
    template <typename DeviceType, typename... Arguments>
    void BenchmarkMeshlets(const char* name, Arguments&&... arguments)
    {
        struct Setup
        {
            const char* Label;
            uint32_t Around, Down;
            int Across, Deep;
            bool Above;
        };
        const Setup setups[] = {
            { "One large mesh", 144, 72, 1, 1, false },
            { "Two large meshes, one behind the other", 144, 72, 1, 2, false },
            { "Four large meshes", 144, 72, 2, 2, false },
            { "Twelve large meshes", 144, 72, 3, 4, false },
            { "Field, inside, 200 meshlets", 20, 10, 25, 25, false },
            { "Field, inside, 98 meshlets", 14, 7, 35, 35, false },
            { "Field, inside, 72 meshlets", 12, 6, 41, 41, false },
            { "Field, inside, 32 meshlets", 8, 4, 62, 62, false },
            { "Field, from above, 200 meshlets", 20, 10, 25, 25, true },
        };
        Ball ball;
        uint32_t around = 0;
        for (const Setup& setup : setups)
        {
            if (around != setup.Around)
                ball = MakeBall(setup.Around, setup.Down);
            around = setup.Around;
            HiddenWindow windows[2];
            xgUniquePtr<RendererCore> renderers[2];
            uint64_t views[2] = {};
            for (int on = 0; on < 2; ++on)
            {
                _putenv_s("XG_RENDER_OCCLUSION", "1");
                _putenv_s("XG_RENDER_MESHLETS", on ? "1" : "0");
                _putenv_s("XG_RENDER_MESHLETS_MIN", "2");
                _putenv_s("XG_RENDER_MESHLET_TRIANGLES", "1");
                renderers[on] = xgMakeUnique<RendererCore>(xgMakeUnique<DeviceType>(arguments...), name);
                if (!renderers[on]->Initialize(windows[on]))
                    return;
                const uint64_t mesh = CreateBall(*renderers[on], ball);
                views[on] = renderers[on]->CreateRenderView(1920, 1080);
                renderers[on]->SetRenderViewFlags(views[on], RenderViewFlags::PlayerView);
                std::vector<SceneDraw> draws;
                for (int z = 0; z < setup.Deep; ++z)
                    for (int x = 0; x < setup.Across; ++x)
                    {
                        SceneDraw draw = {};
                        draw.Mesh = mesh;
                        draw.World[0] = draw.World[5] = draw.World[10] = 2.0f;
                        draw.World[12] = (static_cast<float>(x) - static_cast<float>(setup.Across - 1) * 0.5f) * 2.2f + static_cast<float>(z % 2) * 0.4f;
                        draw.World[14] = 3.0f + static_cast<float>(z) * 2.2f;
                        draw.World[15] = 1.0f;
                        draws.push_back(draw);
                    }
                renderers[on]->SetSceneDraws(draws.data(), static_cast<uint32_t>(draws.size()));
            }
            std::vector<float> times[2];
            RenderStats stats[2] = {};
            for (int round = 0; round < 5; ++round)
                for (int on = 0; on < 2; ++on)
                    for (int frame = 0; frame < 90; ++frame)
                    {
                        const float sway = 0.4f * std::sin(static_cast<float>(frame) * 0.07f);
                        RenderViewCamera camera = {};
                        camera.Eye = setup.Above ? Vec3(sway, 40.0f, 0.0f) : Vec3(sway, 0.6f, 0.0f);
                        camera.Target = setup.Above ? Vec3(0.0f, 0.0f, 30.0f) : Vec3(sway * 3.0f, 0.4f, 10.0f);
                        camera.Up = Vec3(0.0f, 1.0f, 0.0f);
                        camera.FovY = 1.0f;
                        camera.NearZ = 0.1f;
                        camera.FarZ = 300.0f;
                        renderers[on]->SetRenderViewCamera(views[on], &camera);
                        renderers[on]->Render();
                        stats[on].Size = sizeof(RenderStats);
                        if (renderers[on]->GetRenderStats(&stats[on]) && round > 0 && frame > 20)
                            times[on].push_back(stats[on].GpuMs);
                    }
            for (std::vector<float>& values : times)
                std::sort(values.begin(), values.end());
            std::printf("  %s %s: whole %.3f ms, by meshlet %.3f ms; %.2f M triangles in view, %.0f%% drawn; %u meshes drawn, %u hidden\n", name, setup.Label,
                times[0][times[0].size() / 2], times[1][times[1].size() / 2], static_cast<double>(stats[1].MeshletTriangles) / 1e6,
                100.0 * static_cast<double>(stats[1].MeshletTrianglesDrawn) / static_cast<double>((std::max)(stats[1].MeshletTriangles, uint64_t{ 1 })),
                stats[1].Draws, stats[1].Occluded);
        }
    }

    void TestDevice(rhi::Device& device, const char* name, bool software)
    {
        std::printf("%s\n", name);
        const int problems = _problems;
        rhi::AdapterChoice choice;
        choice.GraphicsCards = !software;
        const bool ready = device.Initialize(choice);
        XG_CHECK(ready);
        if (!ready)
            return;
        std::printf("  %s\n", device.GetCapabilities().AdapterName);
        XG_CHECK(device.GetCapabilities().IndirectDraw);

        const bool dxil = device.GetCapabilities().Shaders == ShaderFormat::DXIL;
        const Shader fill = dxil ? Shader(_dxilCSFill) : Shader(_spvCSFill);
        const Shader step = dxil ? Shader(_dxilCSStep) : Shader(_spvCSStep);
        const Shader vertex = dxil ? Shader(_dxilVSMain) : Shader(_spvVSMain);
        const Shader pixel = dxil ? Shader(_dxilPSMain) : Shader(_spvPSMain);

        Scene scene;
        scene.Fill = device.CreateComputePipeline({ fill.Code(), "Verify Fill" });
        scene.Step = device.CreateComputePipeline({ step.Code(), "Verify Step" });
        rhi::GraphicsPipelineDesc desc;
        desc.VS = vertex.Code();
        desc.PS = pixel.Code();
        desc.ColorFormat = ColorFormat;
        desc.DebugName = "Verify Draw";
        scene.Draw = device.CreateGraphicsPipeline(desc);
        scene.Indices = device.CreateBuffer({ 6 * sizeof(uint32_t), rhi::BufferUsage::Index, rhi::MemoryKind::Upload, "Verify Indices" });
        scene.List = device.CreateBuffer({ ListBytes, rhi::BufferUsage::StorageWrite | rhi::BufferUsage::CopySrc, rhi::MemoryKind::Device, "Verify List" });
        scene.Arguments = device.CreateBuffer({ ArgumentBytes, rhi::BufferUsage::StorageWrite | rhi::BufferUsage::Indirect | rhi::BufferUsage::CopySrc,
            rhi::MemoryKind::Device, "Verify Arguments" });
        const bool created = scene.Fill && scene.Step && scene.Draw && scene.Indices && scene.List && scene.Arguments;
        XG_CHECK(created);
        if (!created)
            return;
        const uint32_t indices[6] = { 0, 1, 2, 2, 1, 3 };
        std::memcpy(device.MappedPointer(scene.Indices), indices, sizeof(indices));
        scene.Values = { device.BufferIndex(scene.List), device.BufferIndex(scene.Arguments), Count, Columns };
        XG_CHECK(scene.Values.List != rhi::InvalidBindless && scene.Values.Arguments != rhi::InvalidBindless);
        XG_CHECK(device.BufferIndex(scene.Indices) == rhi::InvalidBindless);

        TestLists(device, scene, false);
        TestLists(device, scene, true);
        TestGraph(device, scene);

        const rhi::PipelineHandle culls[3] = {
            device.CreateComputePipeline({ dxil ? rhi::ShaderBytecode{ shaders::dxil::_cullTestCS, sizeof(shaders::dxil::_cullTestCS) }
                                                : rhi::ShaderBytecode{ shaders::spirv::_cullTestCS, sizeof(shaders::spirv::_cullTestCS) }, "Cull Test" }),
            device.CreateComputePipeline({ dxil ? rhi::ShaderBytecode{ shaders::dxil::_cullCountCS, sizeof(shaders::dxil::_cullCountCS) }
                                                : rhi::ShaderBytecode{ shaders::spirv::_cullCountCS, sizeof(shaders::spirv::_cullCountCS) }, "Cull Count" }),
            device.CreateComputePipeline({ dxil ? rhi::ShaderBytecode{ shaders::dxil::_cullCompactCS, sizeof(shaders::dxil::_cullCompactCS) }
                                                : rhi::ShaderBytecode{ shaders::spirv::_cullCompactCS, sizeof(shaders::spirv::_cullCompactCS) }, "Cull Compact" }),
        };
        XG_CHECK(culls[0] && culls[1] && culls[2]);
        if (culls[0] && culls[1] && culls[2])
        {
            TestCulling(device, culls, 1, 1, 1);
            TestCulling(device, culls, 64, 3, 2);
            TestCulling(device, culls, 4096, 1, 1);
            TestCulling(device, culls, 4097, 30, 9);
            TestCulling(device, culls, 100000, 12, 5);
        }
        const rhi::PipelineHandle occlusion = device.CreateComputePipeline({ dxil ? rhi::ShaderBytecode{ shaders::dxil::_cullOcclusionCS, sizeof(shaders::dxil::_cullOcclusionCS) }
            : rhi::ShaderBytecode{ shaders::spirv::_cullOcclusionCS, sizeof(shaders::spirv::_cullOcclusionCS) }, "Cull Occlusion" });
        const rhi::PipelineHandle reduce = device.CreateComputePipeline({ dxil ? rhi::ShaderBytecode{ shaders::dxil::_cullPyramidCS, sizeof(shaders::dxil::_cullPyramidCS) }
            : rhi::ShaderBytecode{ shaders::spirv::_cullPyramidCS, sizeof(shaders::spirv::_cullPyramidCS) }, "Cull Depth Pyramid" });
        XG_CHECK(occlusion && reduce);
        if (culls[1] && culls[2] && occlusion && reduce)
        {
            TestOcclusion(device, culls, occlusion, reduce, 50, 17, 1);
            TestOcclusion(device, culls, occlusion, reduce, 5000, 333, 187);
            TestOcclusion(device, culls, occlusion, reduce, 60000, 1280, 720);
        }
        for (const rhi::PipelineHandle pipeline : { culls[0], culls[1], culls[2], occlusion, reduce })
            device.DestroyPipeline(pipeline);
        XG_CHECK(_problems == problems);

        XG_CHECK(!device.CreateBuffer({ 64, rhi::BufferUsage::StorageWrite, rhi::MemoryKind::Upload, "Refused" }));
        XG_CHECK(_problems == problems + 1);

        for (const rhi::BufferHandle buffer : { scene.Indices, scene.List, scene.Arguments })
            device.DestroyBuffer(buffer);
        for (const rhi::PipelineHandle pipeline : { scene.Fill, scene.Step, scene.Draw })
            device.DestroyPipeline(pipeline);
        device.Flush();
    }
}

int main(int argc, char** argv)
{
    bool dx12 = true;
    bool vulkan = true;
    bool software = false;
    bool bench = false;
    bool meshlets = false;
    bool shadows = false;
    bool sun = false;
    bool soft = false;
    bool ao = false;
    bool tune = false;
    bool aa = false;
    std::string only;
    for (int i = 1; i < argc; ++i)
    {
        if (std::strcmp(argv[i], "dx12") == 0)
            vulkan = false;
        else if (std::strcmp(argv[i], "vulkan") == 0)
            dx12 = false;
        else if (std::strcmp(argv[i], "software") == 0)
            software = true;
        else if (std::strcmp(argv[i], "bench") == 0)
            bench = true;
        else if (std::strcmp(argv[i], "meshlets") == 0)
            meshlets = true;
        else if (std::strcmp(argv[i], "shadows") == 0)
            shadows = true;
        else if (std::strcmp(argv[i], "sun") == 0)
            sun = true;
        else if (std::strcmp(argv[i], "soft") == 0)
            soft = true;
        else if (std::strcmp(argv[i], "ao") == 0 || std::strcmp(argv[i], "ao=tune") == 0)
        {
            ao = true;
            tune = argv[i][2] == '=';
        }
        else if (std::strcmp(argv[i], "aa") == 0)
            aa = true;
        else if (std::strncmp(argv[i], "only=", 5) == 0)
            only = argv[i] + 5;
    }
    _putenv_s("XG_RENDER_ANTI_ALIASING", "1");
    auto runs = [&only](const char* part) { return only.empty() || only == part; };
    CountingLogger logger;
    SetLogger(&logger);
    if (meshlets || shadows || sun || soft || ao || aa)
    {
        const auto run = [&](rhi::Device& device, const char* name) {
            return aa ? RunAntiAliasingBench(device, name) : ao ? RunAoBench(device, name, tune) : soft ? RunSoftBench(device, name) : sun ? RunSunBench(device, name) : shadows ? RunShadowBench(device, name) : RunMeshletBench(device, name);
        };
        bool same = true;
        if (dx12)
        {
            rhi::DX12Device device;
            same = device.Initialize({}) && run(device, "DX12");
        }
        if (vulkan)
        {
            const HiddenWindow window;
            rhi::VulkanDevice device(window);
            same = device.Initialize({}) && run(device, "Vulkan") && same;
        }
        SetLogger(nullptr);
        return same && _problems == 0 ? 0 : 1;
    }
    if (bench)
    {
        if (dx12)
        {
            if (only.empty())
                Benchmark<rhi::DX12Device>("RendererDX12");
            BenchmarkMeshlets<rhi::DX12Device>("RendererDX12");
        }
        if (vulkan)
        {
            const HiddenWindow window;
            if (only.empty())
                Benchmark<rhi::VulkanDevice>("RendererVulkan", window);
            BenchmarkMeshlets<rhi::VulkanDevice>("RendererVulkan", window);
        }
        SetLogger(nullptr);
        return 0;
    }
    if (dx12)
    {
#ifdef _DEBUG
        Microsoft::WRL::ComPtr<ID3D12Debug1> debug;
        if (SUCCEEDED(D3D12GetDebugInterface(IID_PPV_ARGS(&debug))))
            debug->SetEnableGPUBasedValidation(TRUE);
        else
            std::printf("The D3D12 debug layer isn't installed: its checks are skipped\n");
#endif
        rhi::DX12Device device;
        if (runs("device"))
            TestDevice(device, "DX12", software);
        if (!software && runs("pictures"))
            TestPictures<rhi::DX12Device>("RendererDX12");
        if (!software && (only.empty() || only.rfind("meshlets", 0) == 0))
            TestMeshletPictures<rhi::DX12Device>("RendererDX12", only.size() > 8 ? only[8] - '0' : -1);
        if (!software && (only.empty() || only.rfind("lights", 0) == 0))
            TestLightShadows<rhi::DX12Device>("RendererDX12", only.size() > 6 ? std::atoi(only.c_str() + 6) : -1);
        if (!software && (only.empty() || only.rfind("held", 0) == 0))
            TestHeldShadows<rhi::DX12Device>("RendererDX12", only.size() > 4 ? std::atoi(only.c_str() + 4) : -1);
        if (!software && (only.empty() || only.rfind("sun", 0) == 0))
            TestSunShadows<rhi::DX12Device>("RendererDX12", only.size() > 3 ? std::atoi(only.c_str() + 3) : -1);
        if (!software && (only.empty() || only.rfind("layers", 0) == 0))
            TestCameraLayers<rhi::DX12Device>("RendererDX12", only.size() > 6 ? std::atoi(only.c_str() + 6) : -1);
        if (!software && runs("moods"))
            TestMoodPictures<rhi::DX12Device>("RendererDX12");
        if (!software && runs("cascadeview"))
            TestCascadeView<rhi::DX12Device>("RendererDX12");
        if (!software && runs("density"))
            TestDensity<rhi::DX12Device>("RendererDX12");
        if (!software && (only.empty() || only.rfind("soft", 0) == 0))
            TestSoftShadows<rhi::DX12Device>("RendererDX12", only.size() > 4 ? std::atoi(only.c_str() + 4) : -1);
        if (!software && (only.empty() || only.rfind("keptsoft", 0) == 0))
            TestKeptSoftShadows<rhi::DX12Device>("RendererDX12", only.size() > 8 ? std::atoi(only.c_str() + 8) : -1);
        if (!software && (only.empty() || (only.rfind("ao", 0) == 0 && only.size() < 5)))
            TestAmbientOcclusion<rhi::DX12Device>("RendererDX12", only.size() > 2 ? std::atoi(only.c_str() + 2) : -1);
        if (!software && runs("ui"))
            TestGameUI<rhi::DX12Device>("RendererDX12");
        if (!software && runs("edges"))
            TestAntiAliasing<rhi::DX12Device>("RendererDX12");
        if (!software && runs("lines"))
            TestLines<rhi::DX12Device>("RendererDX12");
        if (!software && runs("grading"))
            TestColorGrading<rhi::DX12Device>("RendererDX12");
        for (const bool deferred : { false, true })
            if (!software && runs(deferred ? "exposure1" : "exposure0"))
                TestEyeAdaptation<rhi::DX12Device>("RendererDX12", deferred);
        if (!software && (only.empty() || only.rfind("motion", 0) == 0))
            TestMotion<rhi::DX12Device>("RendererDX12", only.size() > 6 ? std::atoi(only.c_str() + 6) : -1);
        if (!software && (only.empty() || only.rfind("taa", 0) == 0))
            TestTemporal<rhi::DX12Device>("RendererDX12", only.size() > 3 ? std::atoi(only.c_str() + 3) : -1);
    }
    if (vulkan)
    {
        const HiddenWindow window;
        rhi::VulkanDevice device(window);
        if (runs("device"))
            TestDevice(device, "Vulkan", software);
        if (!software && runs("pictures"))
            TestPictures<rhi::VulkanDevice>("RendererVulkan", window);
        if (!software && (only.empty() || only.rfind("meshlets", 0) == 0))
            TestMeshletPictures<rhi::VulkanDevice>("RendererVulkan", only.size() > 8 ? only[8] - '0' : -1, window);
        if (!software && (only.empty() || only.rfind("lights", 0) == 0))
            TestLightShadows<rhi::VulkanDevice>("RendererVulkan", only.size() > 6 ? std::atoi(only.c_str() + 6) : -1, window);
        if (!software && (only.empty() || only.rfind("held", 0) == 0))
            TestHeldShadows<rhi::VulkanDevice>("RendererVulkan", only.size() > 4 ? std::atoi(only.c_str() + 4) : -1, window);
        if (!software && (only.empty() || only.rfind("sun", 0) == 0))
            TestSunShadows<rhi::VulkanDevice>("RendererVulkan", only.size() > 3 ? std::atoi(only.c_str() + 3) : -1, window);
        if (!software && (only.empty() || only.rfind("layers", 0) == 0))
            TestCameraLayers<rhi::VulkanDevice>("RendererVulkan", only.size() > 6 ? std::atoi(only.c_str() + 6) : -1, window);
        if (!software && runs("moods"))
            TestMoodPictures<rhi::VulkanDevice>("RendererVulkan", window);
        if (!software && runs("cascadeview"))
            TestCascadeView<rhi::VulkanDevice>("RendererVulkan", window);
        if (!software && runs("density"))
            TestDensity<rhi::VulkanDevice>("RendererVulkan", window);
        if (!software && (only.empty() || only.rfind("soft", 0) == 0))
            TestSoftShadows<rhi::VulkanDevice>("RendererVulkan", only.size() > 4 ? std::atoi(only.c_str() + 4) : -1, window);
        if (!software && (only.empty() || only.rfind("keptsoft", 0) == 0))
            TestKeptSoftShadows<rhi::VulkanDevice>("RendererVulkan", only.size() > 8 ? std::atoi(only.c_str() + 8) : -1, window);
        if (!software && (only.empty() || (only.rfind("ao", 0) == 0 && only.size() < 5)))
            TestAmbientOcclusion<rhi::VulkanDevice>("RendererVulkan", only.size() > 2 ? std::atoi(only.c_str() + 2) : -1, window);
        if (!software && runs("ui"))
            TestGameUI<rhi::VulkanDevice>("RendererVulkan", window);
        if (!software && runs("edges"))
            TestAntiAliasing<rhi::VulkanDevice>("RendererVulkan", window);
        if (!software && runs("lines"))
            TestLines<rhi::VulkanDevice>("RendererVulkan", window);
        if (!software && runs("grading"))
            TestColorGrading<rhi::VulkanDevice>("RendererVulkan", window);
        for (const bool deferred : { false, true })
            if (!software && runs(deferred ? "exposure1" : "exposure0"))
                TestEyeAdaptation<rhi::VulkanDevice>("RendererVulkan", deferred, window);
        if (!software && (only.empty() || only.rfind("motion", 0) == 0))
            TestMotion<rhi::VulkanDevice>("RendererVulkan", only.size() > 6 ? std::atoi(only.c_str() + 6) : -1, window);
        if (!software && (only.empty() || only.rfind("taa", 0) == 0))
            TestTemporal<rhi::VulkanDevice>("RendererVulkan", only.size() > 3 ? std::atoi(only.c_str() + 3) : -1, window);
    }
    SetLogger(nullptr);
    std::printf("xgRenderDeviceVerify: %d checks, %d failures\n", _checks, _failures);
    return _failures == 0 ? 0 : 1;
}
