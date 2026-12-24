// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// Runs the DX12 and Vulkan devices without the engine: compute shaders write a list and draw arguments, an indirect draw
// uses both, and the picture, the arguments and the list are read back. The same work is recorded into one command list,
// into one list per step submitted together, and through the render graph. GPU culling runs over random scenes and its
// lists and draw arguments are compared with the same work done on the CPU. Needs a GPU (or WARP for DX12).
//
//   xgRenderDeviceVerify.exe [dx12|vulkan] [software]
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
#include "spv.CSFill.h"
#include "spv.CSStep.h"
#include "spv.VSMain.h"
#include "spv.PSMain.h"
#include "dxil.cull.test.h"
#include "dxil.cull.count.h"
#include "dxil.cull.compact.h"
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

    // Culls count random draws of meshes x materials through the graph, twice with the same buffers, and compares the lists
    // and arguments with the CPU's.
    void TestCulling(rhi::Device& device, const rhi::PipelineHandle pipelines[3], uint32_t count, uint32_t meshes, uint32_t materials)
    {
        std::mt19937 random(count * 31 + meshes);
        std::uniform_real_distribution<float> unit(-1.0f, 1.0f);
        RenderResources resources;
        resources.Device = &device;
        resources.CullThreshold = 1;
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
            const uint32_t argumentBytes = constants.BinCount * ArgumentBytes;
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
        }
        std::printf("  culled %u draws in %zu bins: %u visible in two rounds\n", count, bins.size(), visible);
        XG_CHECK(wrongArguments == 0);
        XG_CHECK(wrongInstances == 0);
        XG_CHECK(missing == 0);
        scene.Release(resources);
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
        for (const rhi::PipelineHandle pipeline : culls)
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
    for (int i = 1; i < argc; ++i)
    {
        if (std::strcmp(argv[i], "dx12") == 0)
            vulkan = false;
        else if (std::strcmp(argv[i], "vulkan") == 0)
            dx12 = false;
        else if (std::strcmp(argv[i], "software") == 0)
            software = true;
    }
    CountingLogger logger;
    SetLogger(&logger);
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
    }
    if (vulkan)
    {
        const HiddenWindow window;
        rhi::VulkanDevice device(window);
        TestDevice(device, "Vulkan", software);
    }
    SetLogger(nullptr);
    std::printf("xgRenderDeviceVerify: %d checks, %d failures\n", _checks, _failures);
    return _failures == 0 ? 0 : 1;
}
