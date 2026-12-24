// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// Runs the DX12 and Vulkan devices without the engine: compute shaders write a list and draw arguments, an indirect draw
// uses both, and the picture, the arguments and the list are read back. The same work is recorded into one command list,
// into one list per step submitted together, and through the render graph. GPU culling runs over random scenes and its
// lists and draw arguments are compared with the same work done on the CPU. The whole renderer then draws a scene with
// occlusion culling on and off, and every frame has to look the same. Needs a GPU (or WARP for DX12).
//
//   xgRenderDeviceVerify.exe [dx12|vulkan] [software|bench]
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
#include "RendererCore.h"
#include "scene/GpuCulling.h"
#include "scene/GpuScene.h"
#include "xgLog.h"
#include "xgMat4x4.h"
#include "xgWindow.h"
#include <cstdio>
#include <algorithm>
#include <cstring>
#include <random>
#include <vector>

#include "dxil.CSFill.h"
#include "dxil.CSStep.h"
#include "dxil.VSMain.h"
#include "dxil.PSMain.h"
#include "dxil.XGForwardVS.h"
#include "dxil.XGForwardPS.h"
#include "dxil.XGGBufferPS.h"
#include "spv.CSFill.h"
#include "spv.CSStep.h"
#include "spv.VSMain.h"
#include "spv.PSMain.h"
#include "spv.XGForwardVS.h"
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
        void SetCustomFrame(bool) override {}
        bool HasCustomFrame() const noexcept override { return false; }
        void SetDragRegions(const WindowRect*, int) override {}
        void SetCursorShape(CursorShape) override {}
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
            constants.SkipFlags = round == 0 ? static_cast<uint32_t>(SceneDrawFlags::EditorHidden) : 0u;
            const uint32_t argumentBytes = static_cast<uint32_t>(rg::CullArgumentBytes(constants.BinCount));
            rg::CullBufferStore::Buffers target;
            XG_CHECK(buffers.Acquire(1, rg::CullWorkBytes(count), argumentBytes, target) && target.Created == (round == 0));
            constants.Instances = scene.BufferIndex();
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
                if ((instances[i].Flags & constants.SkipFlags) == 0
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
            constants.SkipFlags = static_cast<uint32_t>(SceneDrawFlags::EditorHidden);
            constants.Instances = scene.BufferIndex();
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
                const bool inView = (instances[i].Flags & constants.SkipFlags) == 0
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
        uint64_t Occluded = 0;
        uint64_t Drawn = 0;
        uint32_t Lists = 0;
    };

    constexpr uint32_t PictureFrames = 72;

    // Draws a town of 6,000 boxes (tall ones hiding most others, a few hundred moving) while the camera turns 11 degrees a
    // frame, jumps to another street twice and stands still at the end.
    template <typename DeviceType, typename... Arguments>
    Pictures DrawPictures(const char* name, bool occlusion, const char* base, bool orthographic, Arguments&&... arguments)
    {
        Pictures pictures;
        _putenv_s("XG_RENDER_OCCLUSION", occlusion ? "1" : "0");
        HiddenWindow window;
        RendererCore renderer(xgMakeUnique<DeviceType>(std::forward<Arguments>(arguments)...), name);
        const bool ready = renderer.Initialize(window);
        XG_CHECK(ready);
        if (!ready)
            return pictures;
        const bool dxil = renderer.GetShaderFormat() == ShaderFormat::DXIL;
        const Shader vertex = dxil ? Shader(_dxilXGForwardVS) : Shader(_spvXGForwardVS);
        const Shader pixel = dxil ? Shader(_dxilXGForwardPS) : Shader(_spvXGForwardPS);
        const Shader gbuffer = dxil ? Shader(_dxilXGGBufferPS) : Shader(_spvXGGBufferPS);
        SurfaceShaderDesc surface = {};
        surface.Size = sizeof(surface);
        surface.Tags = ShaderPassTags::Default;
        surface.VS = vertex.Code().Code;
        surface.VSSize = vertex.Code().Size;
        surface.PS = pixel.Code().Code;
        surface.PSSize = pixel.Code().Size;
        surface.GBufferPS = gbuffer.Code().Code;
        surface.GBufferPSSize = gbuffer.Code().Size;
        const uint64_t shader = renderer.CreateSurfaceShader(&surface);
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
                    Color32(255, static_cast<uint8_t>(120 + corner * 40), 255, 255) });
            }
            const uint16_t first = static_cast<uint16_t>(face * 4);
            for (uint16_t index : { 0, 1, 3, 0, 3, 2 })
                indices.push_back(static_cast<uint16_t>(first + index));
        }
        const MeshDesc mesh = { static_cast<int32_t>(vertices.size()), static_cast<int32_t>(sizeof(shaders::SceneLitVertex)), vertices.data(),
            static_cast<int32_t>(indices.size()), IndexFormat::UInt16, indices.data() };
        const uint64_t box = renderer.CreateMesh(&mesh);
        const uint64_t view = renderer.CreateRenderView(480, 270);
        XG_CHECK(shader && materials[1] && materials[2] && materials[3] && box && view);
        XG_CHECK(renderer.SetRenderBasePipeline(rg::AllViewKinds, base));
        renderer.SetRenderViewFlags(view, static_cast<RenderViewFlags>(static_cast<uint32_t>(RenderViewFlags::PlayerView) | static_cast<uint32_t>(RenderViewFlags::HideEditorHidden)));
        if (orthographic)
            renderer.SetRenderViewProjection(view, 9.0f);

        std::mt19937 random(5);
        std::uniform_real_distribution<float> unit(-1.0f, 1.0f);
        std::vector<SceneDraw> draws(6000);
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
            RenderStats stats = {};
            stats.Size = sizeof(stats);
            if (renderer.GetRenderStats(&stats))
            {
                pictures.Occluded += stats.Occluded;
                pictures.Drawn += stats.Draws;
                pictures.Lists = stats.GpuCulledLists;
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
            const char* base = variant == 1 ? "xg.Deferred" : "xg.Forward";
            const Pictures off = DrawPictures<DeviceType>(name, false, base, variant == 2, arguments...);
            const Pictures on = DrawPictures<DeviceType>(name, true, base, variant == 2, arguments...);
            uint32_t different = 0;
            for (size_t i = 0; i < (std::min)(off.Hashes.size(), on.Hashes.size()); ++i)
                different += off.Hashes[i] == on.Hashes[i] ? 0 : 1;
            std::vector<uint64_t> unique = off.Hashes;
            std::sort(unique.begin(), unique.end());
            unique.erase(std::unique(unique.begin(), unique.end()), unique.end());
            std::printf("  %s%s: %u of %zu frames differ with occlusion culling; meshes drawn per frame %llu, without %llu\n", base,
                variant == 2 ? " orthographic" : "", different, on.Hashes.size(), static_cast<unsigned long long>(on.Drawn / PictureFrames),
                static_cast<unsigned long long>(off.Drawn / PictureFrames));
            XG_CHECK(on.Hashes.size() == PictureFrames && off.Hashes.size() == PictureFrames);
            XG_CHECK(different == 0);
            XG_CHECK(unique.size() > 50 && unique.size() <= 61);
            XG_CHECK(on.Lists == 1 && off.Lists == 1);
            XG_CHECK(off.Occluded == 0 && on.Occluded > 0 && on.Drawn < off.Drawn);
        }
        XG_CHECK(_problems == problems);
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
    }
    CountingLogger logger;
    SetLogger(&logger);
    if (bench)
    {
        if (dx12)
            Benchmark<rhi::DX12Device>("RendererDX12");
        if (vulkan)
        {
            const HiddenWindow window;
            Benchmark<rhi::VulkanDevice>("RendererVulkan", window);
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
        TestDevice(device, "DX12", software);
        if (!software)
            TestPictures<rhi::DX12Device>("RendererDX12");
    }
    if (vulkan)
    {
        const HiddenWindow window;
        rhi::VulkanDevice device(window);
        TestDevice(device, "Vulkan", software);
        if (!software)
            TestPictures<rhi::VulkanDevice>("RendererVulkan", window);
    }
    SetLogger(nullptr);
    std::printf("xgRenderDeviceVerify: %d checks, %d failures\n", _checks, _failures);
    return _failures == 0 ? 0 : 1;
}
