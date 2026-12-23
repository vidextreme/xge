// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// Runs the DX12 and Vulkan devices without the engine: compute shaders write a list and draw arguments, an indirect draw
// uses both, and the picture, the arguments and the list are read back. The same work is recorded into one command list,
// into one list per step submitted together, and through the render graph. Needs a GPU (or WARP for DX12).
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
#include "xgLog.h"
#include "xgWindow.h"
#include <cstdio>
#include <cstring>
#include <vector>

#include "dxil.CSFill.h"
#include "dxil.CSStep.h"
#include "dxil.VSMain.h"
#include "dxil.PSMain.h"
#include "spv.CSFill.h"
#include "spv.CSStep.h"
#include "spv.VSMain.h"
#include "spv.PSMain.h"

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
