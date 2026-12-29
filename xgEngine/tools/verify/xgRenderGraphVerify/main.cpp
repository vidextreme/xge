// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

// xgRenderGraphVerify - headless tests for the render graph compiler and executor (no GPU): schedules, culling,
// validation errors, lifetimes, barrier plans, structure hashing, compile reuse, render pass merging, the transient
// pool, draw sort keys and GPU scene uploads. The executor runs against a recording device.

#include <algorithm>
#include <bit>
#include <cctype>
#include <cstdio>
#include <cstring>
#include <string>
#include <vector>
#include "graph/Blackboard.h"
#include "graph/CommandStream.h"
#include "graph/DrawSource.h"
#include "graph/GraphExecutor.h"
#include "graph/HistoryStore.h"
#include "graph/ReadbackStore.h"
#include "graph/PipelineVariants.h"
#include "graph/RenderGraph.h"
#include "graph/RenderPipeline.h"
#include "graph/TransientAliasing.h"
#include "scene/GpuCulling.h"
#include "scene/ShadowAtlas.h"
#include "scene/SunShadows.h"
#include "scene/GpuScene.h"
#include <random>
#include "features/RenderResources.h"
#include "features/MoodZones.h"
#include "../../../xgCore/MoodReverb.h"
#include "../../../xgCore/MoodStack.h"
#include "features/StageCut.h"
#include "features/ViewFingerprint.h"
#include "xgRenderPass.h"
#include "xgHandles.h"
#include "xgMat4x4.h"
#include "xgPointers.h"
#include <cmath>

using namespace xg;
using namespace xg::rg;

namespace
{
    int _checks = 0;
    int _failures = 0;

#define XG_CHECK(cond) \
    do { ++_checks; if (!(cond)) { ++_failures; std::printf("FAIL %s:%d: %s\n", __FILE__, __LINE__, #cond); } } while (0)

    class RecordingCommands final : public rhi::CommandList
    {
    public:
        std::vector<std::string> Log;

        void BeginEvent(const char* name) override { Log.push_back(std::string("event ") + name); }
        void EndEvent() override { Log.push_back("end-event"); }
        void TextureBarrier(rhi::TextureHandle texture, rhi::TextureState before, rhi::TextureState after, bool discard) override
        {
            char line[128];
            std::snprintf(line, sizeof(line), "barrier t%u %s->%s%s", texture.Id, NameOf(before), NameOf(after), discard ? " discard" : "");
            Log.push_back(line);
        }
        void BufferBarrier(rhi::BufferHandle buffer, rhi::BufferState before, rhi::BufferState after) override
        {
            char line[128];
            std::snprintf(line, sizeof(line), "barrier b%u %s->%s", buffer.Id, NameOf(before), NameOf(after));
            Log.push_back(line);
        }
        void BeginRenderPass(const rhi::RenderPassDesc& desc) override
        {
            char line[128];
            std::snprintf(line, sizeof(line), "begin-pass t%u/s%u depth t%u %ux%u", desc.Color.Texture.Id, desc.Color.Surface.Id, desc.Depth.Texture.Id, desc.Width, desc.Height);
            Log.push_back(line);
        }
        void EndRenderPass() override { Log.push_back("end-pass"); }
        void SetViewport(float, float, float, float) override {}
        void SetScissor(int32_t, int32_t, uint32_t, uint32_t) override {}
        void ClearDepth(int32_t x, int32_t y, uint32_t width, uint32_t height, float depth) override
        {
            char line[128];
            std::snprintf(line, sizeof(line), "clear-depth %d,%d %ux%u %.2f", x, y, width, height, depth);
            Log.push_back(line);
        }
        void BindPipeline(rhi::PipelineHandle) override {}
        void PushConstants(const void*, uint32_t, uint32_t) override {}
        bool SetConstants(const void*, uint32_t) override { return true; }
        bool SetPassConstants(const void*, uint32_t) override { return true; }
        void BindVertexBuffer(rhi::BufferHandle, uint64_t) override {}
        void BindIndexBuffer(rhi::BufferHandle, uint64_t, IndexFormat) override {}
        void Draw(uint32_t, uint32_t) override { Log.push_back("draw"); }
        void DrawIndexed(uint32_t, uint32_t, int32_t, uint32_t instanceCount) override { Log.push_back(instanceCount > 1 ? "draw x" + std::to_string(instanceCount) : "draw"); }
        void CopyBuffer(rhi::BufferHandle, uint64_t, rhi::BufferHandle destination, uint64_t offset, uint64_t size) override
        {
            char line[128];
            std::snprintf(line, sizeof(line), "copy-buffer b%u +%llu %llu", destination.Id, static_cast<unsigned long long>(offset), static_cast<unsigned long long>(size));
            Log.push_back(line);
        }
        void CopyBufferToTexture(rhi::BufferHandle, uint64_t, rhi::TextureHandle, uint32_t, int32_t, int32_t, uint32_t, uint32_t) override {}
        void CopyTextureToBuffer(rhi::TextureHandle, rhi::BufferHandle, uint64_t, uint32_t, uint32_t) override { Log.push_back("copy-to-buffer"); }
        void CopyTextureRegionToBuffer(rhi::TextureHandle source, int32_t x, int32_t y, uint32_t width, uint32_t height, rhi::BufferHandle destination,
            uint64_t offset, uint32_t rowPitch) override
        {
            Log.push_back("readback t" + std::to_string(source.Id) + " " + std::to_string(x) + "," + std::to_string(y) + " " + std::to_string(width) + "x"
                + std::to_string(height) + " b" + std::to_string(destination.Id) + "@" + std::to_string(offset) + " pitch " + std::to_string(rowPitch));
        }
        void Dispatch(uint32_t x, uint32_t y, uint32_t z) override
        {
            char line[64];
            std::snprintf(line, sizeof(line), "dispatch %ux%ux%u", x, y, z);
            Log.push_back(line);
        }
        void DrawIndexedIndirect(rhi::BufferHandle arguments, uint64_t offset) override
        {
            Log.push_back("draw-indirect b" + std::to_string(arguments.Id) + "@" + std::to_string(offset));
        }
        void AliasTexture(rhi::TextureHandle texture, rhi::TextureState before, rhi::TextureState after) override
        {
            char line[128];
            std::snprintf(line, sizeof(line), "alias t%u %s->%s", texture.Id, NameOf(before), NameOf(after));
            Log.push_back(line);
        }
        uint32_t WriteTimestamp() override
        {
            if (!Timestamps)
                return UINT32_MAX;
            Log.push_back("timestamp");
            return NextTimestamp++;
        }

        bool Timestamps = false;
        uint32_t NextTimestamp = 0;

        size_t Exact(const char* text) const
        {
            size_t count = 0;
            for (const std::string& line : Log)
                count += line == text ? 1 : 0;
            return count;
        }

        size_t Count(const char* prefix) const
        {
            size_t count = 0;
            for (const std::string& line : Log)
                if (line.rfind(prefix, 0) == 0)
                    ++count;
            return count;
        }
    };

    class RecordingDevice final : public rhi::Device
    {
    public:
        uint32_t Created = 0;
        uint32_t Destroyed = 0;
        uint32_t NextId = 100;

        bool Initialize(const xg::rhi::AdapterChoice&) override { return true; }
        const rhi::Capabilities& GetCapabilities() const override { return _caps; }
        void* GetNativeHandle() const override { return nullptr; }
        rhi::BufferHandle CreateBuffer(const rhi::BufferDesc& desc) override
        {
            const rhi::BufferHandle buffer = { NextId++ };
            if (desc.Memory == rhi::MemoryKind::Readback)
                Mapped.push_back({ buffer.Id, std::vector<uint8_t>(static_cast<size_t>(desc.Size)) });
            return buffer;
        }
        void DestroyBuffer(rhi::BufferHandle buffer) override
        {
            for (size_t i = 0; i < Mapped.size(); ++i)
                if (Mapped[i].first == buffer.Id)
                {
                    Mapped.erase(Mapped.begin() + static_cast<std::ptrdiff_t>(i));
                    ++BuffersDestroyed;
                    return;
                }
        }
        void* MappedPointer(rhi::BufferHandle buffer) override
        {
            for (auto& [id, data] : Mapped)
                if (id == buffer.Id)
                    return data.data();
            return nullptr;
        }
        std::vector<std::pair<uint32_t, std::vector<uint8_t>>> Mapped;
        uint32_t BuffersDestroyed = 0;
        rhi::TextureHandle CreateTexture(const rhi::TextureDesc&) override
        {
            ++Created;
            return { NextId++ };
        }
        void DestroyTexture(rhi::TextureHandle texture) override
        {
            if (texture)
                ++Destroyed;
        }
        uint32_t BindlessIndex(rhi::TextureHandle texture) const override { return texture.Id; }
        uint32_t StorageIndex(rhi::TextureHandle texture) const override { return texture.Id + 1000; }
        uint32_t BufferIndex(rhi::BufferHandle buffer) const override { return buffer.Id + 2000; }
        rhi::PipelineHandle CreateComputePipeline(const rhi::ComputePipelineDesc&) override { return { NextId++ }; }
        rhi::PipelineHandle CreateGraphicsPipeline(const rhi::GraphicsPipelineDesc&) override { return { NextId++ }; }
        void DestroyPipeline(rhi::PipelineHandle) override {}
        rhi::SurfaceHandle CreateSurface(const Window&, bool) override { return { NextId++ }; }
        void DestroySurface(rhi::SurfaceHandle) override {}
        bool AcquireSurface(rhi::SurfaceHandle, uint32_t&, uint32_t&, rhi::Format&, bool& failed) override
        {
            failed = false;
            return false;
        }
        rhi::CommandList* BeginCommands() override
        {
            Lists.push_back(xgMakeUnique<RecordingCommands>());
            return Lists.back().get();
        }
        bool Submit(rhi::CommandList* const*, uint32_t, rhi::SurfaceHandle) override { return true; }
        std::vector<xgUniquePtr<RecordingCommands>> Lists;
        rhi::CommandList* UploadCommands() override { return UploadsEnabled ? &Uploads : nullptr; }
        bool Flush() override { return true; }
        bool AllocateTransient(uint64_t size, uint64_t, rhi::TransientSlice& slice) override
        {
            if (!UploadsEnabled)
                return false;
            Arena.emplace_back(static_cast<size_t>(size));
            slice.Cpu = Arena.back().data();
            slice.Buffer = { 1 };
            slice.Offset = 0;
            return true;
        }

        bool GetTextureMemory(const rhi::TextureDesc& desc, rhi::MemoryRequirements& requirements) override
        {
            if (!Placed)
                return false;
            requirements.Size = static_cast<uint64_t>(desc.Width) * desc.Height * (desc.Format == rhi::Format::RGBA16Float ? 8u : 4u);
            requirements.Alignment = 256;
            requirements.TypeBits = desc.Format == rhi::Format::D32Float ? 2u : 1u;
            return true;
        }
        rhi::HeapHandle CreateHeap(uint64_t size, uint32_t, const char*) override
        {
            ++HeapsCreated;
            HeapSizes.push_back(size);
            return { NextId++ };
        }
        void DestroyHeap(rhi::HeapHandle heap) override
        {
            if (heap)
                ++HeapsDestroyed;
        }
        rhi::TextureHandle CreatePlacedTexture(const rhi::TextureDesc&, rhi::HeapHandle, uint64_t offset) override
        {
            ++Created;
            Offsets.push_back(offset);
            return { NextId++ };
        }

        bool Placed = false;
        uint32_t HeapsCreated = 0;
        uint32_t HeapsDestroyed = 0;
        std::vector<uint64_t> HeapSizes;
        std::vector<uint64_t> Offsets;
        bool UploadsEnabled = false;
        RecordingCommands Uploads;
        std::vector<std::vector<uint8_t>> Arena;
        void EndFrame() override {}
        double LastFrameWaitMs() const override { return 0.0; }
        uint64_t FrameIndex() const override { return Frame; }
        uint64_t Frame = 7;
        uint32_t ReadTimestamps(uint64_t& frame, const uint64_t*& ticks, double& ticksPerMs) override
        {
            frame = 0;
            ticks = nullptr;
            ticksPerMs = 0.0;
            return 0;
        }
        void SetTimestamps(bool enabled) { _caps.Timestamps = enabled; }
        void LoadPipelineCache(const void*, size_t) override {}
        bool SavePipelineCache(std::vector<uint8_t>&) override { return false; }
        void PipelineCacheCounts(uint32_t& hits, uint32_t& misses) const override
        {
            hits = 0;
            misses = 0;
        }

    private:
        rhi::Capabilities _caps;
    };

    bool HasError(const RenderGraph& graph, const char* text)
    {
        for (const std::string& error : graph.Errors())
            if (error.find(text) != std::string::npos)
                return true;
        return false;
    }

    std::vector<std::string> OrderNames(const RenderGraph& graph)
    {
        std::vector<std::string> names;
        for (uint32_t index : graph.Compiled().Order)
            names.push_back(graph.Passes()[index].Name);
        return names;
    }

    TextureInfo Transient(const char* name, rhi::Format format = rhi::Format::RGBA8Unorm)
    {
        TextureInfo info;
        info.Name = name;
        info.Format = format;
        return info;
    }

    constexpr rhi::TextureHandle ViewColor{ 1 };
    constexpr rhi::SurfaceHandle Surface{ 2 };
    const float Black[4] = { 0.0f, 0.0f, 0.0f, 1.0f };

    // The editor frame shape: a view (clear, scene, grid over a transient depth) sampled by the UI pass on a surface.
    void BuildEditorFrame(RenderGraph& graph, uint32_t width, uint32_t height, const float* clear = Black)
    {
        graph.Reset(width, height);
        TextureRef color = graph.ImportTexture("View Color", ViewColor, width, height, rhi::Format::RGBA8Unorm, rhi::TextureState::ShaderRead, rhi::TextureState::ShaderRead);
        TextureRef depth;
        {
            PassBuilder pass = graph.AddPass("View.Clear");
            pass.SetGroup("View");
            depth = pass.CreateTexture(Transient("View Depth", rhi::Format::D32Float));
            color = pass.WriteColor(color, rhi::LoadOp::Clear, clear);
            depth = pass.WriteDepth(depth, rhi::LoadOp::Clear);
        }
        for (const char* name : { "View.Scene", "View.Grid" })
        {
            PassBuilder pass = graph.AddPass(name);
            pass.SetGroup("View");
            color = pass.WriteColor(color, rhi::LoadOp::Load);
            depth = pass.WriteDepth(depth, rhi::LoadOp::Load);
            pass.SetExecute([](PassContext& context) { context.Commands().Draw(3); });
        }
        TextureRef backbuffer = graph.ImportSurface("Backbuffer", Surface, 1280, 720, rhi::Format::BGRA8Unorm);
        PassBuilder ui = graph.AddPass("UI");
        ui.SetGroup("Main Window");
        ui.Read(color);
        ui.WriteColor(backbuffer, rhi::LoadOp::Clear, Black);
        ui.SetExecute([](PassContext& context) { context.Commands().Draw(6); });
    }

    void TestEditorSchedule()
    {
        RenderGraph graph;
        BuildEditorFrame(graph, 800, 600);
        XG_CHECK(graph.Compile());
        XG_CHECK(graph.Recompiled());
        XG_CHECK(std::strcmp(graph.RecompileReason(), "first build") == 0);
        const std::vector<std::string> expected = { "View.Clear", "View.Scene", "View.Grid", "UI" };
        XG_CHECK(OrderNames(graph) == expected);

        const CompiledGraph& compiled = graph.Compiled();
        XG_CHECK(compiled.Before.size() == 4);
        XG_CHECK(compiled.Before[0].size() == 2);
        if (compiled.Before[0].size() == 2)
        {
            const Barrier& color = compiled.Before[0][0];
            XG_CHECK(color.Resource == 0 && color.Before == static_cast<uint32_t>(rhi::TextureState::ShaderRead)
                && color.After == static_cast<uint32_t>(rhi::TextureState::ColorTarget) && color.Discard);
            const Barrier& depth = compiled.Before[0][1];
            XG_CHECK(depth.Resource == 1 && depth.Before == static_cast<uint32_t>(rhi::TextureState::Undefined)
                && depth.After == static_cast<uint32_t>(rhi::TextureState::DepthTarget) && depth.Discard);
        }
        for (size_t o = 1; o <= 2; ++o)
        {
            XG_CHECK(compiled.Before[o].size() == 2);
            for (const Barrier& barrier : compiled.Before[o])
                XG_CHECK(barrier.Before == barrier.After && !barrier.Discard);
        }
        XG_CHECK(compiled.Before[3].size() == 1);
        if (compiled.Before[3].size() == 1)
            XG_CHECK(compiled.Before[3][0].Resource == 0 && compiled.Before[3][0].After == static_cast<uint32_t>(rhi::TextureState::ShaderRead));
        XG_CHECK(compiled.After.empty());

        const auto& textures = graph.TextureResources();
        XG_CHECK(textures[1].Width == 800 && textures[1].Height == 600);
        XG_CHECK(textures[0].FirstPass == 0 && textures[0].LastPass == 3);
        XG_CHECK(textures[1].FirstPass == 0 && textures[1].LastPass == 2);
        XG_CHECK(textures[2].FirstPass == 3 && textures[2].LastPass == 3);
        XG_CHECK(graph.Dump().find("-> View.Grid (raster) in \"View\"") != std::string::npos);
    }

    void TestCulling()
    {
        RenderGraph graph;
        graph.Reset(256, 256);
        TextureRef target = graph.ImportTexture("Target", ViewColor, 256, 256, rhi::Format::RGBA8Unorm, rhi::TextureState::ShaderRead, rhi::TextureState::ShaderRead);
        TextureRef unused;
        {
            PassBuilder pass = graph.AddPass("Unused Producer");
            unused = pass.CreateTexture(Transient("Unused"));
            unused = pass.WriteColor(unused, rhi::LoadOp::Clear, Black);
        }
        TextureRef chained;
        {
            PassBuilder pass = graph.AddPass("Chain A");
            chained = pass.CreateTexture(Transient("Chained"));
            chained = pass.WriteColor(chained, rhi::LoadOp::Clear, Black);
        }
        {
            PassBuilder pass = graph.AddPass("Chain B");
            chained = pass.WriteColor(chained, rhi::LoadOp::Load);
        }
        {
            PassBuilder pass = graph.AddPass("Dead Consumer");
            TextureRef scratch = pass.CreateTexture(Transient("Scratch"));
            pass.Read(unused);
            pass.WriteColor(scratch, rhi::LoadOp::Clear, Black);
        }
        {
            PassBuilder pass = graph.AddPass("Overwritten");
            TextureRef lost = pass.CreateTexture(Transient("Lost"));
            lost = pass.WriteColor(lost, rhi::LoadOp::Clear, Black);
            PassBuilder next = graph.AddPass("Overwriter");
            lost = next.WriteColor(lost, rhi::LoadOp::Clear, Black);
            PassBuilder reader = graph.AddPass("Lost Reader");
            reader.Read(lost);
            reader.Read(chained);
            target = reader.WriteColor(target, rhi::LoadOp::Clear, Black);
        }
        {
            PassBuilder pass = graph.AddPass("Side Effect", PassType::Copy);
            pass.SideEffect();
        }
        XG_CHECK(graph.Compile());
        const std::vector<std::string> expected = { "Chain A", "Chain B", "Overwriter", "Lost Reader", "Side Effect" };
        XG_CHECK(OrderNames(graph) == expected);
        const CompiledGraph& compiled = graph.Compiled();
        XG_CHECK(compiled.Culled[0] && !compiled.Culled[1] && !compiled.Culled[2] && compiled.Culled[3] && compiled.Culled[4]);
    }

    void TestErrors()
    {
        {
            RenderGraph graph;
            graph.Reset(64, 64);
            TextureRef texture;
            TextureRef first;
            {
                PassBuilder pass = graph.AddPass("Writer");
                texture = pass.CreateTexture(Transient("T"));
                first = pass.WriteColor(texture, rhi::LoadOp::Clear, Black);
            }
            PassBuilder pass = graph.AddPass("Stale Writer");
            pass.WriteColor(texture, rhi::LoadOp::Clear, Black);
            XG_CHECK(!graph.Compile());
            XG_CHECK(HasError(graph, "but version 1 is current"));
            XG_CHECK(!graph.Compiled().Valid);
            XG_CHECK(std::strcmp(graph.RecompileReason(), "invalid graph") == 0);
        }
        {
            RenderGraph graph;
            graph.Reset(64, 64);
            TextureRef target = graph.ImportTexture("Target", ViewColor, 64, 64, rhi::Format::RGBA8Unorm, rhi::TextureState::ShaderRead, rhi::TextureState::ShaderRead);
            TextureRef forward;
            PassBuilder reader = graph.AddPass("Reader");
            {
                PassBuilder writer = graph.AddPass("Writer");
                forward = writer.CreateTexture(Transient("Forward"));
                forward = writer.WriteColor(forward, rhi::LoadOp::Clear, Black);
            }
            reader.Read(forward);
            reader.WriteColor(target, rhi::LoadOp::Load);
            XG_CHECK(!graph.Compile());
            XG_CHECK(HasError(graph, "cycle or forward reference"));
        }
        {
            RenderGraph graph;
            graph.Reset(64, 64);
            PassBuilder pass = graph.AddPass("Loader");
            TextureRef texture = pass.CreateTexture(Transient("Never Written"));
            pass.WriteColor(texture, rhi::LoadOp::Load);
            XG_CHECK(!graph.Compile());
            XG_CHECK(HasError(graph, "loads \"Never Written\" before any pass writes it"));
        }
        {
            RenderGraph graph;
            graph.Reset(64, 64);
            TextureRef texture;
            TextureRef v1;
            {
                PassBuilder pass = graph.AddPass("A");
                texture = pass.CreateTexture(Transient("T"));
                v1 = pass.WriteColor(texture, rhi::LoadOp::Clear, Black);
            }
            {
                PassBuilder pass = graph.AddPass("B");
                pass.WriteColor(v1, rhi::LoadOp::Load);
            }
            TextureRef target = graph.ImportTexture("Target", ViewColor, 64, 64, rhi::Format::RGBA8Unorm, rhi::TextureState::ShaderRead, rhi::TextureState::ShaderRead);
            PassBuilder pass = graph.AddPass("Stale Reader");
            pass.Read(v1);
            pass.WriteColor(target, rhi::LoadOp::Load);
            XG_CHECK(!graph.Compile());
            XG_CHECK(HasError(graph, "reads stale version 1"));
        }
        {
            RenderGraph graph;
            graph.Reset(64, 64);
            TextureRef target = graph.ImportTexture("Target", ViewColor, 64, 64, rhi::Format::RGBA8Unorm, rhi::TextureState::ShaderRead, rhi::TextureState::ShaderRead);
            PassBuilder pass = graph.AddPass("Twice");
            pass.Read(target);
            pass.WriteColor(target, rhi::LoadOp::Load);
            XG_CHECK(!graph.Compile());
            XG_CHECK(HasError(graph, "uses \"Target\" twice"));
        }
        {
            RenderGraph graph;
            graph.Reset(64, 64);
            TextureRef backbuffer = graph.ImportSurface("Backbuffer", Surface, 64, 64, rhi::Format::BGRA8Unorm);
            TextureRef target = graph.ImportTexture("Target", ViewColor, 64, 64, rhi::Format::RGBA8Unorm, rhi::TextureState::ShaderRead, rhi::TextureState::ShaderRead);
            PassBuilder pass = graph.AddPass("Samples Surface");
            pass.Read(backbuffer);
            pass.WriteColor(target, rhi::LoadOp::Load);
            XG_CHECK(!graph.Compile());
            XG_CHECK(HasError(graph, "other than a colour attachment"));
        }
        {
            RenderGraph graph;
            graph.Reset(64, 64);
            TextureRef target = graph.ImportTexture("Target", ViewColor, 64, 64, rhi::Format::RGBA8Unorm, rhi::TextureState::ShaderRead, rhi::TextureState::ShaderRead);
            PassBuilder copy = graph.AddPass("Copy Attaches", PassType::Copy);
            copy.WriteColor(target, rhi::LoadOp::Load);
            graph.AddPass("Empty Raster").SideEffect();
            XG_CHECK(!graph.Compile());
            XG_CHECK(HasError(graph, "copy pass \"Copy Attaches\" attaches"));
            XG_CHECK(HasError(graph, "raster pass \"Empty Raster\" has no attachments"));
        }
        {
            RenderGraph graph;
            graph.Reset(64, 64);
            PassBuilder pass = graph.AddPass("Too Many");
            for (int i = 0; i < 9; ++i)
                pass.WriteColor(pass.CreateTexture(Transient("C")), rhi::LoadOp::Clear, Black);
            TextureInfo depth = Transient("D", rhi::Format::D32Float);
            pass.WriteDepth(pass.CreateTexture(depth), rhi::LoadOp::Clear);
            pass.WriteDepth(pass.CreateTexture(depth), rhi::LoadOp::Clear);
            XG_CHECK(!graph.Compile());
            XG_CHECK(HasError(graph, "9 colour attachments"));
            XG_CHECK(HasError(graph, "2 depth attachments"));
        }
        {
            RenderGraph graph;
            graph.Reset(64, 64);
            PassBuilder pass = graph.AddPass("Mismatch");
            TextureInfo half = Transient("Half");
            half.Scale = 0.5f;
            pass.WriteColor(pass.CreateTexture(Transient("Full")), rhi::LoadOp::Clear, Black);
            pass.WriteColor(pass.CreateTexture(half), rhi::LoadOp::Clear, Black);
            XG_CHECK(!graph.Compile());
            XG_CHECK(HasError(graph, "attaches \"Half\" at 32x32"));
        }
        {
            RenderGraph graph;
            graph.Reset(0, 0);
            PassBuilder pass = graph.AddPass("No Size");
            pass.WriteColor(pass.CreateTexture(Transient("Sizeless")), rhi::LoadOp::Clear, Black);
            pass.SideEffect();
            XG_CHECK(!graph.Compile());
            XG_CHECK(HasError(graph, "\"Sizeless\" has no size"));
        }
        {
            RenderGraph graph;
            graph.Reset(64, 64);
            PassBuilder pass = graph.AddPass("Invalid");
            pass.Read(TextureRef{});
            XG_CHECK(!graph.Compile());
            XG_CHECK(HasError(graph, "reads an invalid texture"));
        }
    }

    void TestBuffersAndCopies()
    {
        RenderGraph graph;
        graph.Reset(64, 64);
        TextureRef view = graph.ImportTexture("View", ViewColor, 64, 64, rhi::Format::RGBA8Unorm, rhi::TextureState::ShaderRead, rhi::TextureState::ShaderRead);
        BufferRef readback = graph.ImportBuffer("Readback", { 7 }, 64 * 64 * 4, rhi::BufferState::Undefined, rhi::BufferState::HostRead);
        PassBuilder pass = graph.AddPass("Readback", PassType::Copy);
        pass.Read(view, TextureAccess::CopySrc);
        pass.Write(readback, BufferAccess::CopyDst);
        XG_CHECK(graph.Compile());
        const CompiledGraph& compiled = graph.Compiled();
        XG_CHECK(compiled.Order.size() == 1);
        XG_CHECK(compiled.Before[0].size() == 2);
        XG_CHECK(compiled.After.size() == 2);
        if (compiled.After.size() == 2)
        {
            XG_CHECK(!compiled.After[0].IsBuffer && compiled.After[0].Before == static_cast<uint32_t>(rhi::TextureState::CopySrc)
                && compiled.After[0].After == static_cast<uint32_t>(rhi::TextureState::ShaderRead));
            XG_CHECK(compiled.After[1].IsBuffer && compiled.After[1].After == static_cast<uint32_t>(rhi::BufferState::HostRead));
        }
    }

    // A cull's shape: two compute passes write the arguments and the list, a raster pass draws with them, a copy reads
    // the arguments back.
    void TestStorageBuffers()
    {
        RecordingDevice device;
        GraphExecutor executor(device);
        ReadbackStore store(device);
        RenderGraph graph;
        graph.Reset(64, 64);
        TextureRef target = graph.ImportTexture("Target", ViewColor, 64, 64, rhi::Format::RGBA8Unorm, rhi::TextureState::ShaderRead, rhi::TextureState::ShaderRead);
        BufferRef arguments = graph.ImportBuffer("Arguments", { 7 }, 40, rhi::BufferState::Undefined, rhi::BufferState::Undefined);
        BufferRef list = graph.ImportBuffer("List", { 8 }, 256, rhi::BufferState::ShaderRead, rhi::BufferState::ShaderRead);
        for (const char* name : { "Test", "Compact" })
        {
            PassBuilder pass = graph.AddPass(name, PassType::Compute);
            arguments = pass.Write(arguments, BufferAccess::StorageWrite);
            list = pass.Write(list, BufferAccess::StorageWrite);
            pass.SetExecute([](PassContext& context) { context.Commands().Dispatch(4, 1, 1); });
        }
        {
            PassBuilder pass = graph.AddPass("Draw");
            pass.Read(arguments, BufferAccess::Indirect);
            pass.Read(list, BufferAccess::ShaderRead);
            target = pass.WriteColor(target, rhi::LoadOp::Clear, Black);
            pass.SetExecute([arguments](PassContext& context) { context.Commands().DrawIndexedIndirect(context.Buffer(arguments), 20); });
        }
        XG_CHECK(!store.RequestBuffer(graph, 3, arguments, 0, 0, "Empty"));
        XG_CHECK(!store.RequestBuffer(graph, 3, BufferRef{}, 0, 4, "Invalid"));
        XG_CHECK(store.RequestBuffer(graph, 3, arguments, 20, 20, "Arguments Readback"));
        XG_CHECK(graph.Compile());
        const std::vector<std::string> expected = { "Test", "Compact", "Draw", "Arguments Readback" };
        XG_CHECK(OrderNames(graph) == expected);
        RecordingCommands commands;
        XG_CHECK(executor.Execute(graph, commands));
        XG_CHECK(commands.Exact("barrier b7 Undefined->Storage") == 1 && commands.Exact("barrier b8 ShaderRead->Storage") == 1);
        XG_CHECK(commands.Exact("barrier b7 Storage->Storage") == 1 && commands.Exact("barrier b8 Storage->Storage") == 1);
        XG_CHECK(commands.Exact("barrier b7 Storage->Indirect") == 1 && commands.Exact("barrier b8 Storage->ShaderRead") == 1);
        XG_CHECK(commands.Exact("barrier b7 Indirect->CopySrc") == 1);
        XG_CHECK(commands.Exact("draw-indirect b7@20") == 1 && commands.Count("copy-buffer") == 1);
        XG_CHECK(graph.Dump().find("storage Arguments v2") != std::string::npos);

        XG_CHECK(device.Mapped.size() == 1 && device.Mapped[0].second.size() == 20);
        for (size_t i = 0; i < device.Mapped[0].second.size(); ++i)
            device.Mapped[0].second[i] = static_cast<uint8_t>(i + 1);
        store.Harvest();
        XG_CHECK(store.Pending(3) && !store.Latest(3));
        device.Frame += rhi::FramesInFlight;
        store.Harvest();
        const ReadbackStore::Result* result = store.Latest(3);
        XG_CHECK(result && result->Frame == 7 && result->Width == 20 && result->Height == 1 && result->Format == rhi::Format::Unknown);
        XG_CHECK(result && result->Data == device.Mapped[0].second);

        RenderGraph bad;
        bad.Reset(64, 64);
        BufferRef buffer = bad.ImportBuffer("Shared", { 9 }, 64, rhi::BufferState::Undefined, rhi::BufferState::Undefined);
        {
            PassBuilder pass = bad.AddPass("Copy Storage", PassType::Copy);
            buffer = pass.Write(buffer, BufferAccess::StorageWrite);
        }
        {
            PassBuilder pass = bad.AddPass("Two States", PassType::Compute);
            pass.Read(buffer, BufferAccess::ShaderRead);
            pass.Read(buffer, BufferAccess::Indirect);
            pass.SideEffect();
        }
        XG_CHECK(!bad.Compile());
        XG_CHECK(HasError(bad, "copy pass \"Copy Storage\" writes \"Shared\" as storage (compute passes only)"));
        XG_CHECK(HasError(bad, "pass \"Two States\" uses \"Shared\" twice (read and indirect)"));

        RenderGraph same;
        same.Reset(64, 64);
        const BufferRef repeated = same.ImportBuffer("Repeated", { 9 }, 64, rhi::BufferState::ShaderRead, rhi::BufferState::Undefined);
        PassBuilder twice = same.AddPass("Same State", PassType::Compute);
        twice.Read(repeated, BufferAccess::ShaderRead);
        twice.Read(repeated, BufferAccess::ShaderRead);
        twice.SideEffect();
        XG_CHECK(same.Compile() && same.Compiled().Before[0].empty());
    }

    void TestHashAndReuse()
    {
        RenderGraph graph;
        BuildEditorFrame(graph, 800, 600);
        XG_CHECK(graph.Compile());
        const uint64_t first = graph.Compiled().Hash;

        BuildEditorFrame(graph, 800, 600);
        XG_CHECK(graph.StructureHash() == first);
        XG_CHECK(graph.Compile());
        XG_CHECK(!graph.Recompiled());

        const float red[4] = { 1.0f, 0.0f, 0.0f, 1.0f };
        BuildEditorFrame(graph, 800, 600, red);
        XG_CHECK(graph.Compile());
        XG_CHECK(!graph.Recompiled());
        XG_CHECK(graph.Compiled().Hash == first);
        XG_CHECK(graph.Passes()[0].Textures[0].Clear[0] == 1.0f);

        BuildEditorFrame(graph, 1024, 600);
        XG_CHECK(graph.Compile());
        XG_CHECK(graph.Recompiled());
        XG_CHECK(std::strcmp(graph.RecompileReason(), "structure changed") == 0);
        XG_CHECK(graph.Compiled().Hash != first);
        XG_CHECK(graph.TextureResources()[1].Width == 1024);

        RenderGraph other;
        BuildEditorFrame(other, 800, 600);
        XG_CHECK(other.StructureHash() == first);
    }

    void TestExecutor()
    {
        RecordingDevice device;
        GraphExecutor executor(device);
        RenderGraph graph;
        BuildEditorFrame(graph, 800, 600);
        XG_CHECK(graph.Compile());

        RecordingCommands commands;
        XG_CHECK(executor.Execute(graph, commands));
        const ExecuteStats& stats = executor.LastStats();
        XG_CHECK(stats.Passes == 4);
        XG_CHECK(stats.RenderPasses == 2);
        XG_CHECK(stats.TransientsCreated == 1);
        XG_CHECK(executor.PoolSize() == 1);
        XG_CHECK(commands.Count("begin-pass") == 2);
        XG_CHECK(commands.Count("end-pass") == 2);
        XG_CHECK(commands.Count("draw") == 3);
        XG_CHECK(commands.Exact("event View") == 1);
        XG_CHECK(commands.Exact("event Main Window") == 1);
        XG_CHECK(commands.Count("barrier t1 ShaderRead->ColorTarget discard") == 1);
        XG_CHECK(commands.Count("barrier t100 Undefined->DepthTarget discard") == 1);
        XG_CHECK(commands.Count("barrier t1 ColorTarget->ShaderRead") == 1);
        XG_CHECK(commands.Count("barrier t1 ColorTarget->ColorTarget") == 0);
        XG_CHECK(commands.Count("begin-pass t0/s2 depth t0 1280x720") == 1);
        XG_CHECK(commands.Count("begin-pass t1/s0 depth t100 800x600") == 1);

        size_t events = 0;
        for (const std::string& line : commands.Log)
            events += line.rfind("event ", 0) == 0 ? 1 : 0;
        XG_CHECK(events == commands.Count("end-event"));

        executor.EndFrame();
        BuildEditorFrame(graph, 800, 600);
        XG_CHECK(graph.Compile());
        RecordingCommands second;
        XG_CHECK(executor.Execute(graph, second));
        XG_CHECK(executor.LastStats().TransientsCreated == 0);
        XG_CHECK(second.Count("barrier t100 DepthTarget->DepthTarget discard") == 1);

        for (int i = 0; i < 130; ++i)
            executor.EndFrame();
        XG_CHECK(executor.PoolSize() == 0);
        XG_CHECK(device.Destroyed == 1);
    }

    // Compute passes write transients through storage views: a discarding first write, a write-after-write barrier for a
    // read-modify-write, then a read by a raster pass; storage writes outside compute passes, of imported textures or
    // in formats that can't be storage images fail.
    void TestComputePasses()
    {
        RecordingDevice device;
        GraphExecutor executor(device);
        RenderGraph graph;
        graph.Reset(64, 32);
        TextureRef target = graph.ImportTexture("Target", ViewColor, 64, 32, rhi::Format::RGBA8Unorm, rhi::TextureState::ShaderRead, rhi::TextureState::ShaderRead);
        TextureRef lit;
        uint32_t storageIndex = 0;
        uint32_t width = 0;
        uint32_t height = 0;
        {
            PassBuilder pass = graph.AddPass("Compute A", PassType::Compute);
            lit = pass.CreateTexture(Transient("Lit", rhi::Format::RGBA16Float));
            lit = pass.WriteStorage(lit, rhi::LoadOp::DontCare);
            const TextureRef written = lit;
            pass.SetExecute([&storageIndex, &width, &height, written](PassContext& context) {
                storageIndex = context.StorageIndex(written);
                width = context.Width();
                height = context.Height();
                context.Commands().Dispatch(8, 4, 1);
            });
        }
        {
            PassBuilder pass = graph.AddPass("Compute B", PassType::Compute);
            lit = pass.WriteStorage(lit, rhi::LoadOp::Load);
            pass.SetExecute([](PassContext& context) { context.Commands().Dispatch(8, 4, 1); });
        }
        {
            PassBuilder pass = graph.AddPass("Unread", PassType::Compute);
            TextureRef scratch = pass.CreateTexture(Transient("Scratch", rhi::Format::RGBA16Float));
            pass.WriteStorage(scratch, rhi::LoadOp::DontCare);
            pass.SetExecute([](PassContext& context) { context.Commands().Dispatch(1, 1, 1); });
        }
        {
            PassBuilder pass = graph.AddPass("Resolve");
            pass.Read(lit);
            target = pass.WriteColor(target, rhi::LoadOp::Clear, Black);
            pass.SetExecute([](PassContext& context) { context.Commands().Draw(3); });
        }
        XG_CHECK(graph.Compile());
        const std::vector<std::string> expected = { "Compute A", "Compute B", "Resolve" };
        XG_CHECK(OrderNames(graph) == expected);
        RecordingCommands commands;
        XG_CHECK(executor.Execute(graph, commands));
        XG_CHECK(commands.Count("dispatch 8x4x1") == 2);
        XG_CHECK(commands.Count("dispatch 1x1x1") == 0);
        XG_CHECK(commands.Count("barrier t100 Undefined->Storage discard") == 1);
        XG_CHECK(commands.Count("barrier t100 Storage->Storage") == 1);
        XG_CHECK(commands.Count("barrier t100 Storage->ShaderRead") == 1);
        XG_CHECK(storageIndex == 1100);
        XG_CHECK(width == 64 && height == 32);
        XG_CHECK(executor.LastStats().RenderPasses == 1);
        XG_CHECK(graph.Dump().find("storage Lit v2 load") != std::string::npos);

        RenderGraph bad;
        bad.Reset(64, 64);
        TextureRef imported = bad.ImportTexture("Imported", ViewColor, 64, 64, rhi::Format::RGBA16Float, rhi::TextureState::ShaderRead, rhi::TextureState::ShaderRead);
        {
            PassBuilder pass = bad.AddPass("Raster Storage");
            TextureRef texture = pass.CreateTexture(Transient("Raster Target", rhi::Format::RGBA16Float));
            pass.WriteStorage(texture, rhi::LoadOp::DontCare);
            pass.SideEffect();
        }
        {
            PassBuilder pass = bad.AddPass("Imported Storage", PassType::Compute);
            pass.WriteStorage(imported, rhi::LoadOp::Load);
        }
        {
            PassBuilder pass = bad.AddPass("Srgb Storage", PassType::Compute);
            TextureRef texture = pass.CreateTexture(Transient("Srgb Target", rhi::Format::RGBA8Srgb));
            pass.WriteStorage(texture, rhi::LoadOp::DontCare);
            pass.SideEffect();
        }
        XG_CHECK(!bad.Compile());
        XG_CHECK(HasError(bad, "writes \"Raster Target\" as storage (compute passes only)"));
        XG_CHECK(HasError(bad, "writes imported \"Imported\" as storage"));
        XG_CHECK(HasError(bad, "writes \"Srgb Target\" as storage, but its format can't be a storage image"));
    }

    void TestTransientReuse()
    {
        RecordingDevice device;
        GraphExecutor executor(device);
        RenderGraph graph;
        graph.Reset(128, 128);
        TextureRef target = graph.ImportTexture("Target", ViewColor, 128, 128, rhi::Format::RGBA8Unorm, rhi::TextureState::ShaderRead, rhi::TextureState::ShaderRead);
        TextureRef a;
        {
            PassBuilder pass = graph.AddPass("Make A");
            a = pass.WriteColor(pass.CreateTexture(Transient("A")), rhi::LoadOp::Clear, Black);
        }
        {
            PassBuilder pass = graph.AddPass("Use A");
            pass.Read(a);
            target = pass.WriteColor(target, rhi::LoadOp::Clear, Black);
        }
        TextureRef b;
        {
            PassBuilder pass = graph.AddPass("Make B");
            b = pass.WriteColor(pass.CreateTexture(Transient("B")), rhi::LoadOp::Clear, Black);
        }
        {
            PassBuilder pass = graph.AddPass("Use B");
            pass.Read(b);
            pass.WriteColor(target, rhi::LoadOp::Load);
        }
        XG_CHECK(graph.Compile());
        const auto& textures = graph.TextureResources();
        XG_CHECK(textures[1].LastPass < textures[2].FirstPass);
        RecordingCommands commands;
        XG_CHECK(executor.Execute(graph, commands));
        XG_CHECK(executor.LastStats().TransientsCreated == 1);
        XG_CHECK(executor.PoolSize() == 1);
        XG_CHECK(commands.Count("barrier t100 ShaderRead->ColorTarget discard") == 1);
    }

    // Largest first at the lowest free offset among the textures alive at the same time; memory types get their own heaps.
    void TestAliasingPlan()
    {
        std::vector<AliasRequest> requests(4);
        requests[0] = { 1000, 256, 1, 0, 1 };
        requests[1] = { 1000, 256, 1, 2, 3 };
        requests[2] = { 300, 512, 1, 1, 2 };
        requests[3] = { 700, 256, 2, 0, 3 };
        const AliasPlan plan = PlanAliasing(requests);
        XG_CHECK(plan.Heaps.size() == 2);
        XG_CHECK(plan.Placements[0].Heap == plan.Placements[1].Heap);
        XG_CHECK(plan.Placements[0].Offset == 0 && plan.Placements[1].Offset == 0);
        XG_CHECK(plan.Placements[2].Heap == plan.Placements[0].Heap && plan.Placements[2].Offset == 1024);
        XG_CHECK(plan.Placements[3].Heap != plan.Placements[0].Heap && plan.Placements[3].Offset == 0);
        XG_CHECK(plan.Heaps[plan.Placements[0].Heap].Size == 1324);
        XG_CHECK(plan.RequestedBytes == 3000);
        XG_CHECK(plan.PlacedBytes == 1324 + 700);

        std::vector<AliasRequest> fits(3);
        fits[0] = { 1000, 1, 1, 0, 5 };
        fits[1] = { 400, 1, 1, 0, 1 };
        fits[2] = { 500, 1, 1, 2, 3 };
        const AliasPlan packed = PlanAliasing(fits);
        XG_CHECK(packed.Placements[1].Offset == 1000 && packed.Placements[2].Offset == 1000);
        XG_CHECK(packed.PlacedBytes == 1500);
        XG_CHECK(PlanAliasing({}).PlacedBytes == 0);
    }

    // With aliasing, transients come from heaps: two textures that live apart share an offset, their first uses alias,
    // the layout is cached by structure hash, and unused textures and heaps are released.
    void TestAliasedExecutor()
    {
        RecordingDevice device;
        device.Placed = true;
        GraphExecutor executor(device);
        executor.SetAliasing(true);
        auto build = [](RenderGraph& graph) {
            graph.Reset(128, 128);
            TextureRef target = graph.ImportTexture("Target", ViewColor, 128, 128, rhi::Format::RGBA8Unorm, rhi::TextureState::ShaderRead, rhi::TextureState::ShaderRead);
            TextureRef a;
            {
                PassBuilder pass = graph.AddPass("Make A");
                a = pass.WriteColor(pass.CreateTexture(Transient("A")), rhi::LoadOp::Clear, Black);
            }
            {
                PassBuilder pass = graph.AddPass("Use A");
                pass.Read(a);
                target = pass.WriteColor(target, rhi::LoadOp::Clear, Black);
            }
            TextureRef b;
            {
                PassBuilder pass = graph.AddPass("Make B");
                b = pass.WriteColor(pass.CreateTexture(Transient("B", rhi::Format::RGBA16Float)), rhi::LoadOp::Clear, Black);
            }
            {
                PassBuilder pass = graph.AddPass("Use B");
                pass.Read(b);
                pass.WriteColor(target, rhi::LoadOp::Load);
            }
        };
        RenderGraph graph;
        build(graph);
        XG_CHECK(graph.Compile());
        RecordingCommands commands;
        XG_CHECK(executor.Execute(graph, commands));
        const ExecuteStats& stats = executor.LastStats();
        XG_CHECK(stats.TransientsPlaced == 2);
        XG_CHECK(stats.TransientsCreated == 2);
        XG_CHECK(!stats.LayoutCached);
        XG_CHECK(stats.TransientBytes == 128 * 128 * 4 + 128 * 128 * 8);
        XG_CHECK(stats.PlacedBytes == 128 * 128 * 8);
        XG_CHECK(executor.PoolSize() == 0);
        XG_CHECK(device.HeapsCreated == 1 && device.HeapSizes[0] == (1u << 20));
        XG_CHECK(device.Offsets.size() == 2 && device.Offsets[0] == 0 && device.Offsets[1] == 0);
        XG_CHECK(commands.Count("alias t") == 2);
        XG_CHECK(commands.Count("alias t101 Undefined->ColorTarget") == 1);
        XG_CHECK(commands.Count("alias t102 Undefined->ColorTarget") == 1);
        XG_CHECK(commands.Count("barrier t101 ColorTarget->ShaderRead") == 1);

        executor.EndFrame();
        build(graph);
        XG_CHECK(graph.Compile());
        RecordingCommands second;
        XG_CHECK(executor.Execute(graph, second));
        XG_CHECK(executor.LastStats().LayoutCached);
        XG_CHECK(executor.LastStats().TransientsCreated == 0);
        XG_CHECK(executor.LayoutHits() == 1 && executor.LayoutMisses() == 1);
        XG_CHECK(second.Count("alias t101 ShaderRead->ColorTarget") == 1);

        for (int i = 0; i < 250; ++i)
            executor.EndFrame();
        XG_CHECK(executor.PlacedCount() == 0);
        XG_CHECK(executor.LayoutCount() == 0);
        XG_CHECK(executor.HeapCount() == 0);
        XG_CHECK(device.Destroyed == 2 && device.HeapsDestroyed == 1);

        RecordingDevice plain;
        GraphExecutor fallback(plain);
        fallback.SetAliasing(true);
        build(graph);
        XG_CHECK(graph.Compile());
        RecordingCommands pooled;
        XG_CHECK(fallback.Execute(graph, pooled));
        XG_CHECK(fallback.LastStats().TransientsPlaced == 0);
        XG_CHECK(fallback.PoolSize() == 2);
        XG_CHECK(pooled.Count("alias t") == 0);
    }

    // GPU timestamps: one before each executed pass and one after the last, slots in recording order; the barriers
    // recorded before each pass; the feature that declared each pass.
    void TestFrameTiming()
    {
        RecordingDevice device;
        device.SetTimestamps(true);
        GraphExecutor executor(device);
        RenderGraph graph;
        BuildEditorFrame(graph, 800, 600);
        graph.EditPass(1).SetFeature("Bloom", 9);
        XG_CHECK(graph.Compile());

        RecordingCommands commands;
        commands.Timestamps = true;
        XG_CHECK(executor.Execute(graph, commands));
        XG_CHECK(commands.Exact("timestamp") == 5);
        XG_CHECK((executor.LastTimestamps() == std::vector<uint32_t>{ 0, 1, 2, 3, 4 }));
        XG_CHECK(executor.LastTimestampFrame() == 7);
        XG_CHECK(executor.LastBarriers().size() == 4);
        XG_CHECK(executor.LastBarriers()[0] == 2);
        XG_CHECK(executor.LastBarriers()[2] == 0);
        XG_CHECK(executor.LastPlaced().size() == graph.TextureResources().size());
        XG_CHECK(commands.Log.back().rfind("barrier", 0) == 0 || commands.Log.back() == "timestamp");
        XG_CHECK(graph.Passes()[1].Feature == "Bloom" && graph.Passes()[1].FeatureId == 9);
        XG_CHECK(graph.Passes()[0].Feature.empty() && graph.Passes()[0].FeatureId == 0);

        graph.SetFeature("Core");
        graph.AddPass("Extra");
        XG_CHECK(graph.Passes().back().Feature == "Core" && graph.Passes().back().FeatureId == 0);
        graph.SetFeature(nullptr);
        graph.AddPass("After");
        XG_CHECK(graph.Passes().back().Feature.empty());
        graph.SetFeature("Stale", 3);
        graph.Reset(800, 600);
        XG_CHECK(graph.AddPass("Fresh").Index() == 0 && graph.Passes()[0].Feature.empty());

        device.SetTimestamps(false);
        BuildEditorFrame(graph, 800, 600);
        XG_CHECK(graph.Compile());
        RecordingCommands untimed;
        untimed.Timestamps = true;
        XG_CHECK(executor.Execute(graph, untimed));
        XG_CHECK(untimed.Exact("timestamp") == 0);
        XG_CHECK(executor.LastTimestamps().empty());
        XG_CHECK(executor.LastBarriers().size() == 4);
    }

    void TestCommandStream()
    {
        CommandStream stream;
        XG_CHECK(stream.Empty());
        const float constants[4] = { 1.0f, 2.0f, 3.0f, 4.0f };
        auto record = [&](rhi::CommandList& commands) {
            commands.BeginEvent("Stream");
            commands.TextureBarrier({ 5 }, rhi::TextureState::ColorTarget, rhi::TextureState::ShaderRead, true);
            rhi::RenderPassDesc desc;
            desc.Color.Texture = { 6 };
            desc.Width = 64;
            desc.Height = 32;
            commands.BeginRenderPass(desc);
            commands.PushConstants(constants, sizeof(constants), 0);
            XG_CHECK(commands.SetPassConstants(nullptr, 0));
            commands.Draw(3, 0);
            commands.DrawIndexed(6, 0, 0);
            commands.EndRenderPass();
            commands.Dispatch(4, 2, 1);
            commands.AliasTexture({ 7 }, rhi::TextureState::Undefined, rhi::TextureState::Storage);
            commands.CopyBuffer({ 1 }, 0, { 2 }, 16, 64);
            commands.DrawIndexedIndirect({ 8 }, 40);
            commands.EndEvent();
        };
        RecordingCommands direct;
        record(direct);
        record(stream);
        XG_CHECK(stream.CommandCount() == 13);
        XG_CHECK(stream.WriteTimestamp() == UINT32_MAX);
        XG_CHECK(!stream.SetConstants(constants, rhi::MaxConstantsBytes + 4));
        RecordingCommands replayed;
        stream.Replay(replayed);
        XG_CHECK(replayed.Log == direct.Log);
        XG_CHECK(replayed.Count("draw-indirect b8@40") == 1);
        RecordingCommands twice;
        stream.Replay(twice);
        XG_CHECK(twice.Log == direct.Log);
        stream.Clear();
        XG_CHECK(stream.Empty() && stream.ByteCount() == 0);
    }

    // Raster passes in three groups with merged render passes, two main-thread passes and a compute pass.
    void BuildChunkedFrame(RenderGraph& graph, uint32_t& mainThreadRuns)
    {
        graph.Reset(256, 256);
        TextureInfo info;
        info.Format = rhi::Format::RGBA8Unorm;
        TextureRef target = graph.ImportTexture("Target", { 50 }, 256, 256, rhi::Format::RGBA8Unorm, rhi::TextureState::ShaderRead, rhi::TextureState::ShaderRead);
        const float clear[4] = {};
        auto draw = [](PassContext& context) { context.Commands().Draw(3, 0); };
        TextureRef a = graph.CreateTexture(info);
        for (int i = 0; i < 3; ++i)
        {
            PassBuilder pass = graph.AddPass(i == 0 ? "A.Clear" : "A.Draw");
            pass.SetGroup("View A");
            a = pass.WriteColor(a, i == 0 ? rhi::LoadOp::Clear : rhi::LoadOp::Load, clear);
            pass.SetExecute(draw);
        }
        TextureRef b = graph.CreateTexture(info);
        for (int i = 0; i < 2; ++i)
        {
            PassBuilder pass = graph.AddPass(i == 0 ? "B.Clear" : "B.External");
            pass.SetGroup("View B");
            pass.Read(a);
            b = pass.WriteColor(b, i == 0 ? rhi::LoadOp::Clear : rhi::LoadOp::Load, clear);
            if (i == 1)
            {
                pass.SetMainThread();
                pass.SetExecute([&mainThreadRuns](PassContext& context) {
                    ++mainThreadRuns;
                    context.Commands().Dispatch(context.Width(), context.Height(), 1);
                });
            }
            else
                pass.SetExecute(draw);
        }
        PassBuilder compute = graph.AddPass("C.Compute", PassType::Compute);
        compute.SetGroup("View C");
        compute.Read(b);
        TextureRef c = compute.WriteStorage(compute.CreateTexture(info), rhi::LoadOp::DontCare);
        compute.SetExecute([](PassContext& context) { context.Commands().Dispatch(8, 8, 1); });
        PassBuilder external = graph.AddPass("C.External");
        external.SetGroup("View C");
        external.Read(c);
        TextureRef d = external.WriteColor(external.CreateTexture(info), rhi::LoadOp::Clear, clear);
        external.SetMainThread();
        external.SetExecute([&mainThreadRuns](PassContext& context) {
            ++mainThreadRuns;
            context.Commands().Draw(context.BindlessIndex(TextureRef{}) == 0 ? 6u : 9u, 0);
        });
        for (int i = 0; i < 2; ++i)
        {
            PassBuilder pass = graph.AddPass("Final");
            pass.SetGroup("Final");
            pass.Read(d);
            target = pass.WriteColor(target, rhi::LoadOp::Load);
            pass.SetExecute(draw);
        }
    }

    std::vector<std::string> WithoutEvents(const std::vector<std::string>& log)
    {
        std::vector<std::string> kept;
        std::vector<std::string> handles;
        for (const std::string& line : log)
        {
            if (line.rfind("event ", 0) == 0 || line == "end-event" || line == "timestamp")
                continue;
            std::string normalized;
            for (size_t i = 0; i < line.size();)
            {
                const bool start = line[i] == 't' && (i == 0 || line[i - 1] == ' ') && i + 1 < line.size() && std::isdigit(static_cast<unsigned char>(line[i + 1]));
                if (!start)
                {
                    normalized += line[i++];
                    continue;
                }
                size_t end = i + 1;
                while (end < line.size() && std::isdigit(static_cast<unsigned char>(line[end])))
                    ++end;
                const std::string handle = line.substr(i, end - i);
                const auto found = std::find(handles.begin(), handles.end(), handle);
                normalized += "h" + std::to_string(found - handles.begin());
                if (found == handles.end())
                    handles.push_back(handle);
                i = end;
            }
            kept.push_back(normalized);
        }
        return kept;
    }

    void TestParallelRecording()
    {
        RecordingDevice device;
        device.SetTimestamps(true);
        uint32_t runs = 0;
        RenderGraph graph;
        BuildChunkedFrame(graph, runs);
        XG_CHECK(graph.Compile());

        GraphExecutor serial(device);
        RecordingCommands one;
        one.Timestamps = true;
        XG_CHECK(serial.Execute(graph, one));
        XG_CHECK(runs == 2);
        XG_CHECK(serial.LastStats().Chunks == 1 && serial.LastStats().EncodedPasses == 0);

        std::vector<rhi::CommandList*> lists;
        GraphExecutor lone(device);
        RecordingCommands single;
        XG_CHECK(lone.Execute(graph, single, lists));
        XG_CHECK(lists.size() == 1 && lists[0] == &single);

        for (uint32_t forced : { 2u, 3u, 4u, 20u })
        {
            device.Lists.clear();
            GraphExecutor parallel(device);
            ParallelSettings settings;
            settings.Forced = forced;
            parallel.SetParallel(settings);
            RecordingCommands first;
            first.Timestamps = true;
            runs = 0;
            XG_CHECK(parallel.Execute(graph, first, lists));
            if (lists.empty())
                continue;
            XG_CHECK(runs == 2);
            const ExecuteStats& stats = parallel.LastStats();
            XG_CHECK(stats.Chunks == lists.size() && stats.Chunks >= 2 && stats.Chunks <= (std::min)(forced, 6u));
            XG_CHECK(stats.EncodedPasses == 2 && stats.Threads == 1);
            XG_CHECK(lists[0] == &first && device.Lists.size() == lists.size() - 1);
            std::vector<std::string> joined;
            for (size_t i = 0; i < lists.size(); ++i)
            {
                RecordingCommands& list = i == 0 ? first : *device.Lists[i - 1];
                XG_CHECK(list.Count("begin-pass") == list.Exact("end-pass"));
                XG_CHECK(list.Count("event ") == list.Exact("end-event"));
                joined.insert(joined.end(), list.Log.begin(), list.Log.end());
            }
            XG_CHECK(WithoutEvents(joined) == WithoutEvents(one.Log));
            XG_CHECK(parallel.LastTimestamps().size() == graph.Compiled().Order.size() + 1);
            const auto& chunks = parallel.LastChunks();
            XG_CHECK(chunks.front().first == 0 && chunks.back().second == graph.Compiled().Order.size());
            for (size_t i = 1; i < chunks.size(); ++i)
                XG_CHECK(chunks[i].first == chunks[i - 1].second);
            XG_CHECK(parallel.LastStats().Passes == serial.LastStats().Passes && parallel.LastStats().Barriers == serial.LastStats().Barriers
                && parallel.LastStats().RenderPasses == serial.LastStats().RenderPasses);
        }
    }

    void TestStageCut()
    {
        const std::vector<uint64_t> order = { 11, 12, 21, 31, 32, 41 };
        auto idAt = [&](size_t i) { return order[i]; };
        bool missing = true;
        XG_CHECK(StageCutEnd(order.size(), idAt, 0, StageCutMode::Before, missing) == order.size() && !missing);
        XG_CHECK(StageCutEnd(order.size(), idAt, 21, StageCutMode::None, missing) == order.size() && !missing);
        XG_CHECK(StageCutEnd(order.size(), idAt, 11, StageCutMode::Before, missing) == 0 && !missing);
        XG_CHECK(StageCutEnd(order.size(), idAt, 11, StageCutMode::After, missing) == 1);
        XG_CHECK(StageCutEnd(order.size(), idAt, 31, StageCutMode::Before, missing) == 3);
        XG_CHECK(StageCutEnd(order.size(), idAt, 31, StageCutMode::After, missing) == 4);
        XG_CHECK(StageCutEnd(order.size(), idAt, 41, StageCutMode::After, missing) == order.size() && !missing);
        XG_CHECK(StageCutEnd(order.size(), idAt, 99, StageCutMode::Before, missing) == order.size() && missing);
        XG_CHECK(StageCutEnd(0, idAt, 11, StageCutMode::After, missing) == 0 && missing);

        auto runs = [&](uint64_t feature, StageCutMode mode) {
            const size_t cut = StageCutIndex(order.size(), idAt, feature, mode, missing);
            std::vector<uint64_t> ran;
            for (size_t i = 0; i < order.size(); ++i)
                if (StageCutRuns(i, cut, order.size(), mode))
                    ran.push_back(order[i]);
            return ran;
        };
        XG_CHECK(runs(21, StageCutMode::Solo) == std::vector<uint64_t>{ 21 } && !missing);
        XG_CHECK((runs(21, StageCutMode::Without) == std::vector<uint64_t>{ 11, 12, 31, 32, 41 }));
        XG_CHECK((runs(31, StageCutMode::Before) == std::vector<uint64_t>{ 11, 12, 21 }));
        XG_CHECK((runs(31, StageCutMode::After) == std::vector<uint64_t>{ 11, 12, 21, 31 }));
        XG_CHECK(runs(41, StageCutMode::Without).size() == 5 && runs(11, StageCutMode::Solo).front() == 11);
        XG_CHECK(runs(99, StageCutMode::Solo).size() == order.size() && missing);
        XG_CHECK(runs(99, StageCutMode::Without).size() == order.size() && missing);
        XG_CHECK(runs(21, StageCutMode::None).size() == order.size() && !missing);
        XG_CHECK(StageCutIndex(order.size(), idAt, 32, StageCutMode::Solo, missing) == 4 && !missing);
    }

    // Pipeline variants by source against a budget (one warning per crossing), and the pipeline cache file.
    void TestPipelineVariants()
    {
        PipelineVariants variants;
        XG_CHECK(variants.Total() == 0 && !variants.TakeCrossing());
        variants.SetBudget(3);
        variants.Add(PipelineSource::BuiltIn);
        variants.Add(PipelineSource::Surface);
        variants.Add(PipelineSource::SurfaceShadow);
        XG_CHECK(variants.Total() == 3 && !variants.OverBudget() && !variants.TakeCrossing());
        variants.Add(PipelineSource::Pass);
        XG_CHECK(variants.OverBudget() && variants.TakeCrossing() && !variants.TakeCrossing());
        variants.Add(PipelineSource::Compute);
        XG_CHECK(!variants.TakeCrossing());
        variants.Remove(PipelineSource::Compute);
        variants.Remove(PipelineSource::Pass);
        XG_CHECK(!variants.OverBudget());
        variants.Add(PipelineSource::SurfaceGBuffer);
        XG_CHECK(variants.TakeCrossing());
        variants.SetBudget(0);
        XG_CHECK(!variants.OverBudget() && !variants.TakeCrossing());
        variants.SetBudget(2);
        XG_CHECK(variants.TakeCrossing());
        variants.Remove(PipelineSource::Pass);
        XG_CHECK(variants.Count(PipelineSource::Pass) == 0 && variants.Total() == 4);
        XG_CHECK(variants.Count(PipelineSource::Surface) == 1 && variants.Count(PipelineSource::SurfaceGBuffer) == 1);
        XG_CHECK(std::strcmp(PipelineSourceName(PipelineSource::SurfaceShadow), "shadow") == 0);

        const std::vector<uint8_t> blob = { 1, 2, 3, 4, 5, 6, 7 };
        std::vector<uint8_t> file;
        PackPipelineCache("vk-10de-2684", blob, file);
        XG_CHECK(file.size() == sizeof(PipelineCacheHeader) + blob.size());
        const uint8_t* unpacked = nullptr;
        size_t size = 0;
        XG_CHECK(UnpackPipelineCache("vk-10de-2684", file.data(), file.size(), unpacked, size) && size == blob.size()
            && std::memcmp(unpacked, blob.data(), size) == 0);
        XG_CHECK(!UnpackPipelineCache("dx12-10de-2684", file.data(), file.size(), unpacked, size) && unpacked == nullptr);
        XG_CHECK(!UnpackPipelineCache("vk-10de-2684", file.data(), file.size() - 1, unpacked, size));
        std::vector<uint8_t> damaged = file;
        damaged.back() ^= 0xFF;
        XG_CHECK(!UnpackPipelineCache("vk-10de-2684", damaged.data(), damaged.size(), unpacked, size));
        std::vector<uint8_t> empty;
        PackPipelineCache("vk-10de-2684", {}, empty);
        XG_CHECK(!UnpackPipelineCache("vk-10de-2684", empty.data(), empty.size(), unpacked, size));
        XG_CHECK(!UnpackPipelineCache("vk-10de-2684", nullptr, 0, unpacked, size));
    }

    // History pairs swap at frame end; last frame's texture is valid only after a frame that used the pair with the same
    // description. Unused pairs are freed.
    void TestReadbackStore()
    {
        RecordingDevice device;
        ReadbackStore store(device);
        RenderGraph graph;
        graph.Reset(64, 32);
        const TextureRef source = graph.ImportTexture("Source", { 50 }, 64, 32, rhi::Format::RGBA16Float, rhi::TextureState::ShaderRead, rhi::TextureState::ShaderRead);
        XG_CHECK(!store.Request(graph, 1, source, rhi::Format::BC1Unorm, 64, 32, 0, 0, 4, 4, "Bad"));
        XG_CHECK(!store.Request(graph, 1, source, rhi::Format::RGBA16Float, 64, 32, 70, 0, 4, 4, "Outside"));
        XG_CHECK(store.Request(graph, 1, source, rhi::Format::RGBA16Float, 64, 32, 60, -2, 8, 4, "Probe"));
        XG_CHECK(graph.Compile());
        GraphExecutor executor(device);
        RecordingCommands commands;
        XG_CHECK(executor.Execute(graph, commands));
        XG_CHECK(commands.Count("readback t50 60,0 4x2 b") == 1 && commands.Count("readback") == 1);
        XG_CHECK(std::any_of(commands.Log.begin(), commands.Log.end(), [](const std::string& line) { return line.rfind("readback", 0) == 0 && line.find("@0 pitch 256") != std::string::npos; }));
        XG_CHECK(commands.Count("buffer-barrier") >= 1 || commands.Count("barrier") >= 1);
        XG_CHECK(device.Mapped.size() == 1 && device.Mapped[0].second.size() == 512);
        XG_CHECK(store.Pending(1) && !store.Latest(1));

        std::vector<uint8_t>& mapped = device.Mapped[0].second;
        for (size_t i = 0; i < mapped.size(); ++i)
            mapped[i] = static_cast<uint8_t>(i % 251);
        store.Harvest();
        XG_CHECK(store.Pending(1) && !store.Latest(1));
        device.Frame = 9;
        store.Harvest();
        const ReadbackStore::Result* result = store.Latest(1);
        XG_CHECK(result && !store.Pending(1));
        if (result)
        {
            XG_CHECK(result->Frame == 7 && result->Width == 4 && result->Height == 2 && result->X == 60 && result->Y == 0);
            XG_CHECK(result->Format == rhi::Format::RGBA16Float && result->Data.size() == 64);
            XG_CHECK(result->Data[0] == 0 && result->Data[31] == 31 && result->Data[32] == 256 % 251 && result->Data[63] == (256 + 31) % 251);
        }

        graph.Reset(64, 32);
        const TextureRef again = graph.ImportTexture("Source", { 50 }, 64, 32, rhi::Format::RGBA16Float, rhi::TextureState::ShaderRead, rhi::TextureState::ShaderRead);
        XG_CHECK(store.Request(graph, 1, again, rhi::Format::RGBA16Float, 64, 32, 0, 0, 2, 2, "Probe"));
        XG_CHECK(device.Mapped.size() == 1);
        device.Frame = 10;
        XG_CHECK(store.Request(graph, 1, again, rhi::Format::RGBA16Float, 64, 32, 0, 0, 64, 32, "Probe"));
        XG_CHECK(device.Mapped.size() == 2 && store.Bytes() == 512 + 512 * 32);
        device.Frame = 12;
        store.Harvest();
        result = store.Latest(1);
        XG_CHECK(result && result->Frame == 10 && result->Width == 64 && result->Height == 32 && result->Data.size() == 64 * 32 * 8);
        XG_CHECK(store.Count() == 1);
        device.Frame = 12 + ReadbackStore::KeepFrames + 1;
        store.Harvest();
        XG_CHECK(store.Count() == 0 && !store.Latest(1) && device.BuffersDestroyed == 2);
    }

    void TestHistoryStore()
    {
        RecordingDevice device;
        HistoryStore store(device);
        rhi::TextureDesc desc;
        desc.Width = 64;
        desc.Height = 32;
        desc.Format = rhi::Format::RGBA16Float;
        desc.Usage = rhi::TextureUsage::Sampled | rhi::TextureUsage::ColorTarget;
        HistoryStore::Pair pair;
        XG_CHECK(store.Acquire(7, desc, pair));
        XG_CHECK(!pair.PreviousValid && pair.CurrentState == rhi::TextureState::Undefined);
        XG_CHECK(pair.Current.Id == 100 && pair.Previous.Id == 101);
        HistoryStore::Pair again;
        XG_CHECK(store.Acquire(7, desc, again) && again.Current == pair.Current && !again.PreviousValid);
        XG_CHECK(store.Count() == 1 && store.Bytes() == 2ull * 64 * 32 * 8);
        store.EndFrame();

        XG_CHECK(store.Acquire(7, desc, pair));
        XG_CHECK(pair.PreviousValid && pair.Current.Id == 101 && pair.Previous.Id == 100);
        XG_CHECK(pair.CurrentState == rhi::TextureState::Undefined);
        store.EndFrame();
        XG_CHECK(store.Acquire(7, desc, pair));
        XG_CHECK(pair.PreviousValid && pair.Current.Id == 100 && pair.CurrentState == rhi::TextureState::ShaderRead);
        store.EndFrame();

        store.EndFrame();
        XG_CHECK(store.Acquire(7, desc, pair));
        XG_CHECK(!pair.PreviousValid);
        store.EndFrame();

        desc.Width = 128;
        XG_CHECK(store.Acquire(7, desc, pair));
        XG_CHECK(!pair.PreviousValid && device.Destroyed == 2 && device.Created == 4);
        XG_CHECK(pair.CurrentState == rhi::TextureState::Undefined);
        XG_CHECK(store.Acquire(8, desc, pair) && store.Count() == 2);
        store.EndFrame();

        for (int i = 0; i < 130; ++i)
            store.EndFrame();
        XG_CHECK(store.Count() == 0 && device.Destroyed == 6);

        RenderGraph graph;
        graph.Reset(64, 64);
        const TextureRef imported = graph.ImportTexture("History", ViewColor, 64, 64, rhi::Format::RGBA8Unorm, rhi::TextureState::Undefined,
            rhi::TextureState::ShaderRead, rhi::Format::RGBA8Srgb);
        XG_CHECK(graph.TextureResources()[imported.Index].Info.TargetFormat == rhi::Format::RGBA8Srgb);
        {
            PassBuilder pass = graph.AddPass("Write History");
            pass.WriteColor(imported, rhi::LoadOp::DontCare);
        }
        XG_CHECK(graph.Compile());
        XG_CHECK(OrderNames(graph).size() == 1);
        RecordingCommands commands;
        GraphExecutor executor(device);
        XG_CHECK(executor.Execute(graph, commands));
        XG_CHECK(commands.Count("barrier t1 Undefined->ColorTarget") == 1);
        XG_CHECK(commands.Count("barrier t1 ColorTarget->ShaderRead") == 1);
    }

    // A frame shape seen a few compiles ago comes back from the cache instead of being rebuilt.
    void TestCompileCache()
    {
        RenderGraph graph;
        BuildEditorFrame(graph, 800, 600);
        XG_CHECK(graph.Compile());
        const uint64_t first = graph.Compiled().Hash;
        BuildEditorFrame(graph, 1024, 600);
        XG_CHECK(graph.Compile());
        XG_CHECK(graph.Recompiled() && !graph.FromCache());
        BuildEditorFrame(graph, 800, 600);
        XG_CHECK(graph.Compile());
        XG_CHECK(!graph.Recompiled() && graph.FromCache());
        XG_CHECK(graph.Compiled().Hash == first);
        XG_CHECK(graph.CacheMisses() == 2 && graph.CacheHits() == 1);
        BuildEditorFrame(graph, 800, 600);
        XG_CHECK(graph.Compile());
        XG_CHECK(!graph.FromCache() && graph.CacheHits() == 2);
        RecordingDevice device;
        GraphExecutor executor(device);
        RecordingCommands commands;
        XG_CHECK(executor.Execute(graph, commands));
        XG_CHECK(commands.Count("begin-pass t1/s0 depth t100 800x600") == 1);

        for (uint32_t width = 100; width < 100 + RenderGraph::CacheCapacity + 2; ++width)
        {
            BuildEditorFrame(graph, width, 600);
            XG_CHECK(graph.Compile());
        }
        XG_CHECK(graph.CachedCount() == RenderGraph::CacheCapacity);
        BuildEditorFrame(graph, 800, 600);
        XG_CHECK(graph.Compile());
        XG_CHECK(graph.Recompiled());
    }

    void TestPipeline()
    {
        struct CountingFeature final : RenderFeature
        {
            CountingFeature(const char* name, FeatureScope scope, uint32_t kinds, QualityTier tier, int& counter)
                : RenderFeature(name, scope, kinds, tier), _counter(counter) {}
            void SetupFrame(FrameSetup&) override { ++_counter; }
            void SetupView(ViewSetup&) override { ++_counter; }
            int& _counter;
        };

        int before = 0;
        int sceneOnly = 0;
        int all = 0;
        int high = 0;
        RenderPipeline pipeline("Test");
        pipeline.Add(xgMakeUnique<CountingFeature>("Before", FeatureScope::BeforeViews, AllViewKinds, QualityTier::Low, before));
        pipeline.Add(xgMakeUnique<CountingFeature>("SceneOnly", FeatureScope::View, ViewKindBit(ViewKind::Scene), QualityTier::Low, sceneOnly));
        pipeline.Add(xgMakeUnique<CountingFeature>("All", FeatureScope::View, AllViewKinds, QualityTier::Low, all));
        pipeline.Add(xgMakeUnique<CountingFeature>("High", FeatureScope::View, AllViewKinds, QualityTier::High, high));
        pipeline.SetTier(QualityTier::Medium);
        XG_CHECK(pipeline.IndexOf("All") == 2);
        XG_CHECK(pipeline.Find("Missing") == nullptr);

        RenderGraph graph;
        Blackboard board;
        FrameSetup frame{ graph, board };
        pipeline.SetupFrame(frame, FeatureScope::BeforeViews);
        pipeline.SetupFrame(frame, FeatureScope::AfterViews);
        XG_CHECK(before == 1);

        ViewSetup scene{ graph, board, board, ViewKind::Scene, 0 };
        pipeline.SetupView(scene);
        ViewSetup game{ graph, board, board, ViewKind::Game, 0 };
        pipeline.SetupView(game);
        ViewSetup disabled{ graph, board, board, ViewKind::Scene, 1ull << 2 };
        pipeline.SetupView(disabled);
        XG_CHECK(sceneOnly == 2);
        XG_CHECK(all == 2);
        XG_CHECK(high == 0);

        pipeline.Find("All")->SetEnabled(false);
        pipeline.SetupView(scene);
        XG_CHECK(all == 2);
        XG_CHECK(sceneOnly == 3);
    }

    void TestDrawSort()
    {
        XG_CHECK(MakeDrawKey(1, 0, 0, 0, 0.0f) > MakeDrawKey(0, 0xFFFF, 0xFFFF, 0xFFFF, 1.0f));
        XG_CHECK(MakeDrawKey(0, 2, 0, 0, 0.0f) > MakeDrawKey(0, 1, 0xFFFF, 0xFFFF, 1.0f));
        XG_CHECK(MakeDrawKey(0, 1, 2, 0, 0.0f) > MakeDrawKey(0, 1, 1, 0xFFFF, 1.0f));
        XG_CHECK(MakeDrawKey(0, 1, 1, 2, 0.0f) > MakeDrawKey(0, 1, 1, 1, 1.0f));
        XG_CHECK(MakeDrawKey(0, 1, 1, 1, 0.75f) > MakeDrawKey(0, 1, 1, 1, 0.25f));
        XG_CHECK(MakeDrawKey(0, 1, 1, 1, -3.0f) == MakeDrawKey(0, 1, 1, 1, 0.0f));
        XG_CHECK(MakeDrawKey(0, 1, 1, 1, 7.0f) == MakeDrawKey(0, 1, 1, 1, 1.0f));
        XG_CHECK(MakeDrawKey(0, 0x10001, 1, 1, 0.5f) == MakeDrawKey(0, 1, 1, 1, 0.5f));

        std::vector<DrawItem> items;
        std::vector<DrawItem> scratch;
        uint32_t seed = 12345;
        for (uint32_t i = 0; i < 1000; ++i)
        {
            seed = seed * 1664525u + 1013904223u;
            items.push_back({ MakeDrawKey(0, (seed >> 8) % 5, (seed >> 16) % 7, (seed >> 20) % 3, static_cast<float>((seed >> 4) % 3) / 2.0f), i });
        }
        SortDrawItems(items, scratch);
        bool sorted = true;
        bool stable = true;
        for (size_t i = 1; i < items.size(); ++i)
        {
            sorted = sorted && items[i - 1].Key <= items[i].Key;
            stable = stable && (items[i - 1].Key != items[i].Key || items[i - 1].Index < items[i].Index);
        }
        XG_CHECK(sorted);
        XG_CHECK(stable);
        XG_CHECK(items.size() == 1000);

        std::vector<DrawItem> same = { { 5, 2 }, { 5, 0 }, { 5, 1 } };
        SortDrawItems(same, scratch);
        XG_CHECK(same[0].Index == 2 && same[1].Index == 0 && same[2].Index == 1);
    }

    // Sorted draws become batches of neighbours that really share pipeline, material and mesh (keys can collide).
    void TestInstanceBatches()
    {
        struct Draw { uint32_t Pipeline; uint32_t Material; uint32_t Mesh; float Depth; };
        const std::vector<Draw> draws = {
            { 1, 1, 1, 0.5f }, { 1, 1, 1, 0.1f }, { 1, 2, 1, 0.2f }, { 1, 1, 2, 0.3f }, { 1, 1, 1, 0.9f },
            { 2, 1, 1, 0.4f }, { 1, 0x10001, 1, 0.3f }, { 1, 2, 1, 0.6f },
        };
        std::vector<DrawItem> items;
        std::vector<DrawItem> scratch;
        for (uint32_t i = 0; i < draws.size(); ++i)
            items.push_back({ MakeDrawKey(0, draws[i].Pipeline, draws[i].Material, draws[i].Mesh, draws[i].Depth), i });
        SortDrawItems(items, scratch);
        auto same = [&](const DrawItem& a, const DrawItem& b) {
            const Draw& x = draws[a.Index];
            const Draw& y = draws[b.Index];
            return x.Pipeline == y.Pipeline && x.Material == y.Material && x.Mesh == y.Mesh;
        };
        std::vector<DrawBatch> batches;
        BuildBatches(items, 0xFFFFFFFFu, same, batches);
        uint32_t covered = 0;
        bool homogeneous = true;
        for (size_t b = 0; b < batches.size(); ++b)
        {
            XG_CHECK(batches[b].First == covered);
            covered += batches[b].Count;
            for (uint32_t i = batches[b].First + 1; i < batches[b].First + batches[b].Count; ++i)
                homogeneous = homogeneous && same(items[batches[b].First], items[i]);
        }
        XG_CHECK(covered == draws.size());
        XG_CHECK(homogeneous);
        XG_CHECK(batches.size() == 6);
        size_t largest = 0;
        for (const DrawBatch& batch : batches)
            largest = (std::max)(largest, static_cast<size_t>(batch.Count));
        XG_CHECK(largest == 2);
        XG_CHECK(draws[items[0].Index].Material == 1 && draws[items[0].Index].Depth == 0.1f);

        BuildBatches(items, 1, same, batches);
        XG_CHECK(batches.size() == draws.size());
        BuildBatches(items, 2, same, batches);
        bool capped = true;
        for (const DrawBatch& batch : batches)
            capped = capped && batch.Count <= 2;
        XG_CHECK(capped);
        std::vector<DrawItem> none;
        BuildBatches(none, 0xFFFFFFFFu, same, batches);
        XG_CHECK(batches.empty());
    }

    void TestGpuScene()
    {
        RecordingDevice device;
        device.UploadsEnabled = true;
        RenderResources resources;
        resources.Device = &device;
        RenderMesh mesh;
        mesh.Vertices = { 7 };
        mesh.HasBounds = true;
        mesh.BoundsMin[0] = mesh.BoundsMin[1] = mesh.BoundsMin[2] = -1.0f;
        mesh.BoundsMax[0] = mesh.BoundsMax[1] = mesh.BoundsMax[2] = 1.0f;
        resources.Meshes.push_back(mesh);

        std::vector<SceneDraw> draws(3);
        for (uint32_t i = 0; i < 3; ++i)
        {
            SceneDraw& draw = draws[i];
            std::memset(&draw, 0, sizeof(draw));
            draw.World[0] = draw.World[5] = draw.World[10] = draw.World[15] = 2.0f;
            draw.World[15] = 1.0f;
            draw.World[12] = static_cast<float>(i) * 10.0f;
            draw.Mesh = 1;
            draw.Material = i;
        }
        GpuScene scene;
        scene.Update(resources, draws);
        XG_CHECK(scene.Instances() == 3);
        XG_CHECK(scene.LastUploads() == 3);
        XG_CHECK(device.Uploads.Count("copy-buffer") == 1);
        XG_CHECK(scene.BufferIndex() == scene.Buffer().Id + 2000);
        XG_CHECK(device.Uploads.Exact("barrier b100 Undefined->CopyDst") == 1);
        XG_CHECK(device.Uploads.Exact("barrier b100 CopyDst->ShaderRead") == 1);

        GpuInstance instance;
        GpuScene::BuildInstance(draws[2], &mesh, nullptr, instance);
        XG_CHECK(instance.BoundsMin[0] == 18.0f && instance.BoundsMax[0] == 22.0f);
        XG_CHECK(instance.BoundsMin[1] == -2.0f && instance.BoundsMax[2] == 2.0f);
        XG_CHECK(instance.World[3] == 20.0f && instance.PrevWorld[3] == 20.0f);
        XG_CHECK(instance.Material == 2 && instance.Mesh == 1);

        scene.Update(resources, draws);
        XG_CHECK(scene.LastUploads() == 0);
        XG_CHECK(device.Uploads.Count("copy-buffer") == 1);
        XG_CHECK(device.Uploads.Count("barrier") == 2);

        draws[1].World[13] = 5.0f;
        scene.Update(resources, draws);
        XG_CHECK(scene.LastUploads() == 1);
        XG_CHECK(device.Uploads.Exact("barrier b100 ShaderRead->CopyDst") == 1);
        XG_CHECK(device.Uploads.Exact("copy-buffer b100 +144 144") == 1);
        scene.Update(resources, draws);
        XG_CHECK(scene.LastUploads() == 1);
        scene.Update(resources, draws);
        XG_CHECK(scene.LastUploads() == 0);

        draws[0].World[13] = 1.0f;
        draws[2].World[13] = 1.0f;
        scene.Update(resources, draws);
        XG_CHECK(scene.LastUploads() == 2);
        XG_CHECK(device.Uploads.Exact("copy-buffer b100 +0 144") == 1);
        XG_CHECK(device.Uploads.Exact("copy-buffer b100 +288 144") == 1);

        draws.resize(300, draws[0]);
        scene.Update(resources, draws);
        XG_CHECK(scene.Instances() == 300);
        XG_CHECK(scene.LastUploads() == 300);
        XG_CHECK(scene.Buffer().Id != 100);
        XG_CHECK(scene.BufferIndex() == scene.Buffer().Id + 2000);
        draws.resize(10);
        scene.Update(resources, draws);
        XG_CHECK(scene.Instances() == 10);
        scene.Update(resources, draws);
        XG_CHECK(scene.LastUploads() == 0);
        scene.Release(resources);
        XG_CHECK(!scene.Buffer() && scene.BufferIndex() == rhi::InvalidBindless && scene.Instances() == 0);
    }

    // Every instance is in its bin's slots, in list order.
    bool BinsMatch(const InstanceBins& bins, const std::vector<GpuInstance>& instances)
    {
        std::vector<uint32_t> expected;
        for (uint32_t b = 0; b < bins.Bins().size(); ++b)
        {
            const InstanceBin& bin = bins.Bins()[b];
            if (bin.First != expected.size())
                return false;
            for (uint32_t i = 0; i < instances.size(); ++i)
                if (instances[i].Mesh != 0 && instances[i].Bin == b)
                {
                    if (instances[i].Mesh != bin.Mesh || instances[i].Material != bin.Material)
                        return false;
                    expected.push_back(i);
                }
            if (bin.First + bin.Count != expected.size())
                return false;
        }
        return expected == bins.Slots();
    }

    // A scene told which draws changed ends up as one that compares every draw: same instances uploaded, same bins.
    void TestChangedInstances()
    {
        RecordingDevice device;
        device.UploadsEnabled = true;
        RenderResources resources;
        resources.Device = &device;
        resources.CullThreshold = 40;
        for (uint32_t m = 0; m < 4; ++m)
        {
            RenderMesh mesh;
            mesh.Vertices = { m + 1 };
            mesh.HasBounds = true;
            mesh.BoundsMax[0] = mesh.BoundsMax[1] = mesh.BoundsMax[2] = 1.0f;
            resources.Meshes.push_back(mesh);
        }
        std::mt19937 random(11);
        auto make = [&random](SceneDraw& draw) {
            draw = {};
            if (random() % 6 == 0)
                return;
            draw.Mesh = 1 + random() % 4;
            draw.Material = random() % 3;
            draw.World[0] = draw.World[5] = draw.World[10] = draw.World[15] = 1.0f;
            draw.World[12] = static_cast<float>(random() % 100);
            draw.Flags = random() % 4 == 0 ? SceneDrawFlags::EditorHidden : SceneDrawFlags::None;
        };
        GpuScene changed;
        GpuScene compared;
        std::vector<SceneDraw> draws;
        uint32_t wrong = 0;
        uint32_t binned = 0;
        for (uint32_t step = 0; step < 500; ++step)
        {
            std::vector<uint32_t> slots;
            if (step % 50 == 0)
                draws.resize(step % 100 == 0 ? 60 : 30);
            else if (step % 7 == 0)
                draws.resize(20 + random() % 60);
            for (uint32_t change = random() % 8; change > 0 && !draws.empty(); --change)
            {
                slots.push_back(random() % static_cast<uint32_t>(draws.size()));
                make(draws[slots.back()]);
            }
            if (step % 90 == 0)
            {
                resources.Meshes[random() % 4].BoundsMax[0] += 1.0f;
                ++resources.MeshVersion;
            }
            changed.Update(resources, draws, &slots);
            compared.Update(resources, draws);
            uint32_t live = 0;
            for (const SceneDraw& draw : draws)
                live += draw.Mesh != 0 ? 1u : 0u;
            bool same = changed.Live() == live && compared.Live() == live && changed.Instances() == draws.size() && changed.Binned() == compared.Binned()
                && changed.Binned() == (live >= 40) && changed.LastUploads() == compared.LastUploads() && changed.LastVisited() <= compared.LastVisited();
            same = same && changed.Mirror().size() == compared.Mirror().size() && (changed.Mirror().empty()
                || std::memcmp(changed.Mirror().data(), compared.Mirror().data(), changed.Mirror().size() * sizeof(GpuInstance)) == 0);
            for (size_t i = 0; same && i < draws.size(); ++i)
            {
                GpuInstance expected;
                GpuScene::BuildInstance(draws[i], resources.FindMesh(draws[i].Mesh), nullptr, expected);
                same = std::memcmp(expected.World, changed.Mirror()[i].World, sizeof(expected.World)) == 0
                    && std::memcmp(expected.BoundsMax, changed.Mirror()[i].BoundsMax, sizeof(expected.BoundsMax)) == 0;
            }
            if (changed.Binned())
            {
                ++binned;
                same = same && BinsMatch(changed.InstanceGroups(), changed.Mirror());
            }
            wrong += same ? 0u : 1u;
        }
        XG_CHECK(wrong == 0);
        XG_CHECK(binned > 50 && binned < 450);

        draws.assign(1000, SceneDraw{});
        for (SceneDraw& draw : draws)
        {
            draw.Mesh = 1;
            draw.World[0] = draw.World[5] = draw.World[10] = draw.World[15] = 1.0f;
        }
        changed.Update(resources, draws);
        const std::vector<uint32_t> none;
        changed.Update(resources, draws, &none);
        changed.Update(resources, draws, &none);
        XG_CHECK(changed.LastVisited() == 0 && changed.LastUploads() == 0 && changed.Binned());
        const std::vector<uint32_t> two = { 700, 3, 700 };
        draws[3].World[12] = draws[700].World[12] = 9.0f;
        changed.Update(resources, draws, &two);
        XG_CHECK(changed.LastVisited() == 2 && changed.LastUploads() == 2);
        changed.Update(resources, draws, &none);
        XG_CHECK(changed.LastVisited() == 2 && changed.LastUploads() == 2);
        changed.Update(resources, draws, &none);
        XG_CHECK(changed.LastVisited() == 0 && changed.Binned());
    }

    void TestInstanceBins()
    {
        auto make = [](std::initializer_list<std::pair<uint32_t, uint32_t>> pairs) {
            std::vector<GpuInstance> instances;
            for (const auto& [mesh, material] : pairs)
            {
                GpuInstance instance = {};
                instance.Mesh = mesh;
                instance.Material = material;
                instances.push_back(instance);
            }
            return instances;
        };
        InstanceBins bins;
        auto assign = [&bins](std::vector<GpuInstance>& next, std::vector<GpuInstance> last) {
            for (size_t i = 0; i < (std::max)(next.size(), last.size()); ++i)
            {
                if (i < next.size() && i < last.size() && next[i].Mesh == last[i].Mesh && next[i].Material == last[i].Material)
                {
                    next[i].Bin = last[i].Bin;
                    bins.ChangeFlags(last[i].Bin, last[i].Flags, next[i].Flags);
                    continue;
                }
                if (i < last.size())
                    bins.Remove(last[i]);
                if (i < next.size())
                    bins.Add(next[i]);
            }
            return bins.Regroup(next);
        };
        std::vector<GpuInstance> previous;
        std::vector<GpuInstance> first = make({ { 1, 1 }, { 2, 1 }, { 1, 1 }, { 1, 2 }, { 2, 1 }, { 1, 1 } });
        first[2].Flags = static_cast<uint32_t>(SceneDrawFlags::EditorHidden);
        XG_CHECK(assign(first, previous));
        XG_CHECK(bins.Bins().size() == 3 && BinsMatch(bins, first));
        XG_CHECK(bins.Bins()[first[0].Bin].Count == 3 && bins.Bins()[first[0].Bin].Hidden == 1);

        std::vector<GpuInstance> second = make({ { 1, 1 }, { 2, 1 }, { 1, 1 }, { 1, 2 }, { 2, 1 }, { 1, 1 } });
        XG_CHECK(!assign(second, first));
        XG_CHECK(BinsMatch(bins, second) && bins.Bins()[second[0].Bin].Hidden == 0);

        std::vector<GpuInstance> third = make({ { 3, 1 }, { 1, 1 }, { 2, 1 }, { 1, 1 }, { 1, 2 }, { 2, 1 }, { 1, 1 } });
        XG_CHECK(assign(third, second));
        XG_CHECK(bins.Bins().size() == 4 && BinsMatch(bins, third));
        XG_CHECK(third[1].Bin == second[0].Bin && third[2].Bin == second[1].Bin && third[4].Bin == second[3].Bin);

        std::vector<GpuInstance> fourth = make({ { 3, 1 }, { 1, 1 }, { 1, 1 } });
        XG_CHECK(assign(fourth, third) && BinsMatch(bins, fourth));
        XG_CHECK(fourth[1].Bin == second[0].Bin && bins.Bins()[third[2].Bin].Count == 0);
        std::vector<GpuInstance> fifth = make({ { 3, 1 }, { 1, 1 }, { 1, 1 }, { 7, 7 }, { 2, 1 } });
        XG_CHECK(assign(fifth, fourth) && BinsMatch(bins, fifth));
        XG_CHECK(bins.Bins().size() == 4);
        std::vector<GpuInstance> none;
        XG_CHECK(assign(none, fifth) && bins.Slots().empty());
        XG_CHECK(assign(first, none) && BinsMatch(bins, first) && bins.Bins().size() == 4);

        RecordingDevice device;
        device.UploadsEnabled = true;
        RenderResources resources;
        resources.Device = &device;
        RenderMesh mesh;
        mesh.Vertices = { 7 };
        mesh.IndexCount = 36;
        resources.Meshes.assign(2, mesh);
        std::vector<SceneDraw> draws(8);
        for (uint32_t i = 0; i < draws.size(); ++i)
        {
            draws[i] = {};
            draws[i].Mesh = 1 + i % 2;
        }
        GpuScene scene;
        resources.CullThreshold = 9;
        scene.Update(resources, draws);
        XG_CHECK(!scene.Binned() && device.Uploads.Count("copy-buffer") == 1);
        resources.CullThreshold = 8;
        scene.Update(resources, draws);
        XG_CHECK(scene.Binned() && scene.Bins().size() == 2);
        XG_CHECK(scene.SlotBufferIndex() != rhi::InvalidBindless && scene.BinBufferIndex() != rhi::InvalidBindless);
        const size_t copies = device.Uploads.Count("copy-buffer");
        scene.Update(resources, draws);
        XG_CHECK(scene.Binned() && scene.LastUploads() == 0 && device.Uploads.Count("copy-buffer") == copies);
        resources.Meshes[1].IndexCount = 6;
        scene.Update(resources, draws);
        XG_CHECK(scene.Binned() && scene.LastUploads() == 0 && device.Uploads.Count("copy-buffer") == copies + 1);
        draws[0].Mesh = 2;
        scene.Update(resources, draws);
        XG_CHECK(scene.LastUploads() == 1 && device.Uploads.Count("copy-buffer") == copies + 4);
        device.UploadsEnabled = false;
        draws[0].Mesh = 1;
        scene.Update(resources, draws);
        XG_CHECK(!scene.Binned());
        device.UploadsEnabled = true;
        scene.Update(resources, draws);
        XG_CHECK(scene.Binned() && scene.LastUploads() == 8);
        GpuInstance unbounded;
        GpuScene::BuildInstance(draws[0], &mesh, nullptr, unbounded);
        XG_CHECK((unbounded.Flags & InstanceNoBounds) != 0);
        scene.Release(resources);
        XG_CHECK(!scene.Binned() && scene.SlotBufferIndex() == rhi::InvalidBindless);
    }

    void TestCullPlanes()
    {
        std::mt19937 random(7);
        std::uniform_real_distribution<float> unit(-1.0f, 1.0f);
        uint32_t culled = 0;
        uint32_t wrong = 0;
        for (uint32_t i = 0; i < 20000; ++i)
        {
            const bool perspective = (i & 1) != 0;
            const float angle = unit(random) * 3.0f;
            const Mat4x4 view = Mat4x4::LookAtLH(Vec3(0.0f, 2.0f, 0.0f), Vec3(std::sin(angle), 2.0f + unit(random), std::cos(angle)), Vec3(0.0f, 1.0f, 0.0f));
            const Mat4x4 projection = perspective ? Mat4x4::PerspectiveFovLH(1.0f, 1.6f, 0.1f, 40.0f) : Mat4x4::OrthographicLH(20.0f, 12.0f, 0.0f, 40.0f);
            const Mat4x4 matrix = view * projection;
            float viewProjection[16];
            std::memcpy(viewProjection, &matrix, sizeof(viewProjection));
            float planes[6][4];
            BuildCullPlanes(viewProjection, planes);
            float low[3];
            float high[3];
            for (int axis = 0; axis < 3; ++axis)
            {
                const float center = unit(random) * 40.0f;
                const float extent = std::fabs(unit(random)) * 3.0f;
                low[axis] = center - extent;
                high[axis] = center + extent;
            }
            uint32_t outside = 0x3Fu;
            for (int corner = 0; corner < 8; ++corner)
            {
                const float p[3] = { corner & 1 ? high[0] : low[0], corner & 2 ? high[1] : low[1], corner & 4 ? high[2] : low[2] };
                float clip[4];
                for (int c = 0; c < 4; ++c)
                    clip[c] = p[0] * viewProjection[c] + p[1] * viewProjection[4 + c] + p[2] * viewProjection[8 + c] + viewProjection[12 + c];
                outside &= (clip[0] < -clip[3] ? 1u : 0u) | (clip[0] > clip[3] ? 2u : 0u) | (clip[1] < -clip[3] ? 4u : 0u) | (clip[1] > clip[3] ? 8u : 0u)
                    | (clip[2] < 0.0f ? 16u : 0u) | (clip[2] > clip[3] ? 32u : 0u);
            }
            const bool planesSay = OutsidePlanes(planes, low, high);
            culled += planesSay ? 1u : 0u;
            wrong += planesSay && outside == 0 ? 1u : 0u;
        }
        XG_CHECK(wrong == 0);
        XG_CHECK(culled > 5000 && culled < 19000);
    }

    void TestPackMeshlets()
    {
        const uint32_t indices[] = { 0, 1, 2, 2, 1, 3, 4, 3, 2 };
        MeshDesc mesh = {};
        mesh.VertexCount = 5;
        mesh.IndexCount = 9;
        mesh.Indices = indices;
        MeshletDesc records[2] = {};
        records[0].VertexCount = 4;
        records[0].TriangleCount = 2;
        records[0].Radius = 2.5f;
        records[1].VertexOffset = 4;
        records[1].VertexCount = 3;
        records[1].TriangleOffset = 2;
        records[1].TriangleCount = 1;
        uint32_t vertices[] = { 0, 1, 2, 3, 4, 3, 2 };
        uint8_t triangles[] = { 0, 1, 2, 2, 1, 3, 0, 1, 2 };
        const MeshletsDesc meshlets = { sizeof(MeshletsDesc), 2, records, vertices, triangles, 7, 9 };
        std::vector<uint8_t> data;
        uint32_t vertexOffset = 0;
        uint32_t triangleOffset = 0;
        auto pack = [&] { return PackMeshlets(mesh, meshlets, data, vertexOffset, triangleOffset); };
        XG_CHECK(pack() && vertexOffset == 96 && triangleOffset == 124 && data.size() == 136);
        XG_CHECK(std::memcmp(data.data(), records, 96) == 0 && std::memcmp(data.data() + 96, vertices, 28) == 0);
        std::vector<uint32_t> unpacked;
        for (const MeshletDesc& record : records)
            for (uint32_t t = 0; t < record.TriangleCount; ++t)
            {
                uint32_t packed = 0;
                std::memcpy(&packed, data.data() + triangleOffset + (record.TriangleOffset + t) * 4, 4);
                for (uint32_t corner = 0; corner < 3; ++corner)
                    unpacked.push_back(vertices[record.VertexOffset + (packed >> corner * 8 & 0xFF)]);
            }
        XG_CHECK(std::equal(unpacked.begin(), unpacked.end(), std::begin(indices), std::end(indices)));
        vertices[4] = 5;
        XG_CHECK(!pack());
        vertices[4] = 4;
        triangles[8] = 3;
        XG_CHECK(!pack());
        triangles[8] = 2;
        records[1].TriangleOffset = 3;
        XG_CHECK(!pack());
        records[1].TriangleOffset = 2;
        records[1].VertexCount = 65;
        XG_CHECK(!pack());
        records[1].VertexCount = 3;
        mesh.IndexCount = 6;
        XG_CHECK(!pack());
        mesh.IndexCount = 9;
        XG_CHECK(pack());
        XG_CHECK(MeshletWorkBytes(65, 3) == 65 * 264 + 2 * 8 + 3 * 32 && MeshletCountsOffset(3) == 120 && MeshletArgumentBytes(3) == 132);
        RecordingDevice device;
        CullBufferStore store(device);
        CullBufferStore::MeshletBuffers first;
        XG_CHECK(store.AcquireMeshlets(1, 10, 2, 1000, first) && first.History.Created && first.Indices.Created && first.Arguments[1].Created);
        CullBufferStore::MeshletBuffers again;
        XG_CHECK(store.AcquireMeshlets(1, 8, 2, 500, again) && !again.History.Created && again.Indices.Buffer.Id == first.Indices.Buffer.Id);
        XG_CHECK(store.AcquireMeshlets(1, 8, 2, 5000, again) && !again.History.Created && again.Indices.Created && again.Indices.Bytes >= 5000);
        for (uint64_t i = 0; i <= CullBufferStore::KeepFrames; ++i)
            store.EndFrame();
        XG_CHECK(store.Count() == 0);
    }

    void TestCullBuffers()
    {
        RecordingDevice device;
        CullBufferStore store(device);
        CullBufferStore::Buffers first;
        XG_CHECK(store.Acquire(1, CullWorkBytes(300), 40, first) && first.Created && first.Work && first.Arguments);
        CullBufferStore::Buffers again;
        XG_CHECK(store.Acquire(1, CullWorkBytes(200), 20, again) && !again.Created && again.Work.Id == first.Work.Id);
        XG_CHECK(store.Acquire(2, CullWorkBytes(300), 40, again) && again.Created && again.Work.Id != first.Work.Id);
        XG_CHECK(store.Acquire(1, CullWorkBytes(3000), 40, again) && again.Created && again.Work.Id != first.Work.Id);
        XG_CHECK(again.WorkBytes >= CullWorkBytes(3000) && store.Count() == 2);
        for (uint64_t i = 0; i < CullBufferStore::KeepFrames; ++i)
        {
            store.Acquire(1, 64, 20, again);
            store.EndFrame();
        }
        store.EndFrame();
        XG_CHECK(store.Count() == 1);
        XG_CHECK(CullWorkBytes(1) == 4 + 12 + 4 && CullWorkBytes(64 * 64) == 4096 * 4 + 64 * 12 + 4 && CullWorkBytes(64 * 64 + 1) == 4097 * 4 + 65 * 12 + 8);
        shaders::CullConstants constants = {};
        constants.SlotCount = 4097;
        constants.BinCount = 5000;
        const CullGroups groups = CullGroupsOf(constants);
        XG_CHECK(groups.Test == 65 && groups.Count == 2 && groups.Compact == 79);
        XG_CHECK(CullArgumentBytes(3) == 64);

        CullBufferStore::OcclusionBuffers memory;
        XG_CHECK(store.AcquireOcclusion(1, 1000, 400, memory) && memory.PyramidCreated && memory.HistoryCreated);
        const rhi::BufferHandle history = memory.History;
        XG_CHECK(store.AcquireOcclusion(1, 5000, 400, memory) && memory.PyramidCreated && !memory.HistoryCreated && memory.History.Id == history.Id);
        XG_CHECK(store.AcquireOcclusion(1, 800, 4000, memory) && !memory.PyramidCreated && memory.HistoryCreated && memory.HistoryBytes >= 4000);
        for (uint64_t i = 0; i <= CullBufferStore::KeepFrames; ++i)
            store.EndFrame();
        XG_CHECK(store.Count() == 0);
    }

    // Tiles of light shadows: sizes that don't flicker, places that never overlap, and views that hold the light's whole cone
    // with room for filtering around it.
    void TestShadowTiles()
    {
        XG_CHECK(ShadowTileSize(1.0f, 0) == 128 && ShadowTileSize(128.0f, 0) == 128 && ShadowTileSize(129.0f, 0) == 256 && ShadowTileSize(1e6f, 0) == 1024);
        XG_CHECK(ShadowTileSize(560.0f, 512) == 512 && ShadowTileSize(600.0f, 512) == 1024 && ShadowTileSize(230.0f, 512) == 512 && ShadowTileSize(210.0f, 512) == 256);
        uint32_t changes = 0;
        for (uint32_t i = 0, size = 512; i < 100; ++i)
        {
            const uint32_t next = ShadowTileSize(i % 2 ? 500.0f : 530.0f, size);
            changes += next != size ? 1 : 0;
            size = next;
        }
        XG_CHECK(changes == 0);

        std::mt19937 random(3);
        std::uniform_real_distribution<float> unit(-1.0f, 1.0f);
        uint32_t wrong = 0;
        for (uint32_t scene = 0; scene < 400; ++scene)
        {
            const uint32_t atlas = scene % 2 ? 4096 : 1024;
            std::vector<ShadowTile> tiles(random() % 80);
            uint64_t asked = 0;
            for (ShadowTile& tile : tiles)
            {
                tile.Size = 128u << (random() % 4);
                asked += static_cast<uint64_t>(tile.Size) * tile.Size;
            }
            const std::vector<ShadowTile> before = tiles;
            PlaceShadowTiles(atlas, tiles);
            std::vector<uint8_t> taken(static_cast<size_t>(atlas / 128) * (atlas / 128));
            for (size_t i = 0; i < tiles.size(); ++i)
            {
                const ShadowTile& tile = tiles[i];
                wrong += tile.Size > before[i].Size || (asked <= static_cast<uint64_t>(atlas) * atlas && tile.Size != before[i].Size) ? 1 : 0;
                wrong += tile.X % (std::max)(tile.Size, 1u) != 0 || tile.X + tile.Size > atlas || tile.Y + tile.Size > atlas ? 1 : 0;
                for (uint32_t cell = 0; cell < tile.Size / 128 * (tile.Size / 128); ++cell)
                    wrong += taken[(tile.Y / 128 + cell / (tile.Size / 128)) * (atlas / 128) + tile.X / 128 + cell % (tile.Size / 128)]++ != 0 ? 1 : 0;
            }
            wrong += atlas == 4096 && std::any_of(tiles.begin(), tiles.end(), [](const ShadowTile& tile) { return tile.Size == 0; }) ? 1 : 0;
        }
        XG_CHECK(wrong == 0);
        std::vector<ShadowTile> many(48, ShadowTile{ 512 });
        PlaceShadowTiles(4096, many);
        XG_CHECK(std::all_of(many.begin(), many.end(), [](const ShadowTile& tile) { return tile.Size == 512; }));
        many.assign(65, ShadowTile{ 128 });
        PlaceShadowTiles(1024, many);
        XG_CHECK(many[63].Size == 128 && many[64].Size == 0);

        uint32_t stayed = 0;
        std::vector<ShadowTile> held;
        for (uint32_t step = 0; step < 3000; ++step)
        {
            const uint32_t atlas = 2048;
            for (ShadowTile& tile : held)
                tile.HeldSize = tile.Size;
            const uint32_t action = random() % 4;
            if (action == 0 && held.size() < 40)
                held.push_back({ 128u << (random() % 4) });
            else if (action == 1 && !held.empty())
                held.erase(held.begin() + random() % held.size());
            else if (action == 2 && !held.empty())
                held[random() % held.size()].Size = 128u << (random() % 4);
            uint64_t asked = 0;
            for (const ShadowTile& tile : held)
                asked += static_cast<uint64_t>(tile.Size) * tile.Size;
            const bool fits = asked <= static_cast<uint64_t>(atlas) * atlas;
            const std::vector<ShadowTile> wanted = held;
            PlaceShadowTiles(atlas, held);
            std::vector<uint8_t> taken(static_cast<size_t>(atlas / 128) * (atlas / 128));
            uint32_t moved = 0;
            for (size_t i = 0; i < held.size(); ++i)
            {
                const ShadowTile& tile = held[i];
                wrong += (fits && tile.Size != wanted[i].Size) || tile.X + tile.Size > atlas || tile.Y + tile.Size > atlas ? 1 : 0;
                moved += tile.HeldSize != 0 && tile.HeldSize == tile.Size && (tile.X != wanted[i].X || tile.Y != wanted[i].Y) ? 1 : 0;
                for (uint32_t cell = 0; cell < tile.Size / 128 * (tile.Size / 128); ++cell)
                    wrong += taken[(tile.Y / 128 + cell / (tile.Size / 128)) * (atlas / 128) + tile.X / 128 + cell % (tile.Size / 128)]++ != 0 ? 1 : 0;
            }
            wrong += (action == 1 || action == 3) && fits && moved != 0 ? 1 : 0;
            stayed += moved == 0 ? 1 : 0;
        }
        XG_CHECK(wrong == 0);
        XG_CHECK(stayed > 2700);

        uint32_t outside = 0;
        uint32_t unbounded = 0;
        uint32_t hidden = 0;
        for (uint32_t i = 0; i < 3000; ++i)
        {
            SceneLight light = {};
            light.Type = LightType::Spot;
            light.Range = 0.5f + 40.0f * std::fabs(unit(random));
            const float half = 0.01f + 1.036f * std::fabs(unit(random));
            light.SpotCosOuter = std::cos(half);
            Vec3 direction(unit(random), i % 50 == 0 ? 1000.0f : unit(random), unit(random));
            direction = direction * (1.0f / std::sqrt(Dot(direction, direction)));
            light.Position[0] = unit(random) * 100.0f;
            light.Position[1] = unit(random) * 10.0f;
            light.Position[2] = unit(random) * 100.0f;
            light.Direction[0] = direction.x;
            light.Direction[1] = direction.y;
            light.Direction[2] = direction.z;
            wrong += CastsLightShadow(light) ? 1 : 0;
            light.Direction[3] = 1.0f;
            wrong += CastsLightShadow(light) && ShadowFacesOf(light) == 0 ? 0 : 1;
            const uint32_t size = 128u << (i % 4);
            float matrix[16];
            float offset = 0.0f;
            wrong += BuildSpotShadow(light, size, matrix, offset) && offset > 0.0f ? 0 : 1;
            float center[3];
            float radius = 0.0f;
            LightBounds(light, center, radius);
            const Vec3 side = Normalize(Cross(std::fabs(direction.y) > 0.9f ? Vec3(1.0f, 0.0f, 0.0f) : Vec3(0.0f, 1.0f, 0.0f), direction));
            const Vec3 up = Cross(direction, side);
            RenderViewCamera camera = {};
            camera.Eye = Vec3(0.0f, 2.0f, 0.0f);
            camera.Target = Vec3(0.0f, 2.0f, 1.0f);
            camera.Up = Vec3(0.0f, 1.0f, 0.0f);
            camera.FovY = 1.0f;
            const Mat4x4 seen = Mat4x4::LookAtLH(camera.Eye, camera.Target, camera.Up) * Mat4x4::PerspectiveFovLH(1.0f, 1.0f, 0.1f, 100.0f);
            float view[16];
            std::memcpy(view, &seen, sizeof(view));
            const float pixels = PixelsOnScreen(camera, 0.0f, view, 1000, center, radius);
            hidden += pixels == 0.0f ? 1 : 0;
            for (uint32_t k = 0; k < 16; ++k)
            {
                const float around = 0.3926991f * static_cast<float>(k);
                const Vec3 ray = direction * std::cos(half) + (side * std::cos(around) + up * std::sin(around)) * std::sin(half);
                const Vec3 point = Vec3(light.Position[0], light.Position[1], light.Position[2]) + ray * (light.Range * (k % 2 ? 0.98f : 0.5f));
                const Vec3 from(point.x - center[0], point.y - center[1], point.z - center[2]);
                unbounded += Dot(from, from) > radius * radius * 1.001f ? 1 : 0;
                float clip[4];
                float onScreen[4];
                for (int c = 0; c < 4; ++c)
                {
                    clip[c] = point.x * matrix[c] + point.y * matrix[4 + c] + point.z * matrix[8 + c] + matrix[12 + c];
                    onScreen[c] = point.x * view[c] + point.y * view[4 + c] + point.z * view[8 + c] + view[12 + c];
                }
                const float edge = 1.0f - 2.0f * (ShadowTileBorder - 0.5f) / static_cast<float>(size);
                outside += std::fabs(clip[0]) > clip[3] * edge || std::fabs(clip[1]) > clip[3] * edge || clip[2] < 0.0f || clip[2] > clip[3] ? 1 : 0;
                wrong += pixels == 0.0f && std::fabs(onScreen[0]) < onScreen[3] && std::fabs(onScreen[1]) < onScreen[3] && onScreen[2] > 0.0f && onScreen[2] < onScreen[3] ? 1 : 0;
            }
        }
        XG_CHECK(wrong == 0 && outside == 0 && unbounded == 0);
        XG_CHECK(hidden > 300 && hidden < 2900);
        SceneLight wide = {};
        wide.Type = LightType::Spot;
        wide.Range = 5.0f;
        wide.Direction[3] = 1.0f;
        wide.SpotCosOuter = 0.45f;
        XG_CHECK(CastsLightShadow(wide) && ShadowFacesOf(wide) != 0);

        for (uint32_t scene = 0; scene < 200; ++scene)
        {
            std::vector<ShadowTile> groups;
            const uint32_t lights = 1 + random() % 8;
            for (uint32_t i = 0; i < lights; ++i)
                groups.insert(groups.end(), 1 + random() % 6, ShadowTile{ 128u << (random() % 4), 0, 0, i + 1 });
            PlaceShadowTiles(scene % 2 ? 4096 : 1024, groups);
            uint64_t area = 0;
            for (size_t i = 0; i < groups.size(); ++i)
            {
                wrong += i > 0 && groups[i].Group == groups[i - 1].Group && groups[i].Size != groups[i - 1].Size ? 1 : 0;
                area += static_cast<uint64_t>(groups[i].Size) * groups[i].Size;
            }
            wrong += area > (scene % 2 ? 4096ull * 4096ull : 1024ull * 1024ull) ? 1 : 0;
        }
        std::vector<ShadowTile> points;
        for (uint32_t i = 0; i < 8; ++i)
            points.insert(points.end(), 6, ShadowTile{ 1024, 0, 0, i + 1 });
        PlaceShadowTiles(4096, points);
        XG_CHECK(wrong == 0 && std::all_of(points.begin(), points.end(), [](const ShadowTile& tile) { return tile.Size == 512; }));

        uint32_t skipped = 0;
        for (uint32_t i = 0; i < 600; ++i)
        {
            SceneLight light = {};
            light.Type = i % 3 == 0 ? LightType::Point : LightType::Spot;
            light.Range = 10.0f;
            light.Direction[3] = 1.0f;
            const float half = 1.0473f + 0.51f * std::fabs(unit(random));
            light.SpotCosOuter = std::cos(half);
            const Vec3 direction = Normalize(Vec3(unit(random), unit(random), unit(random)));
            light.Direction[0] = direction.x;
            light.Direction[1] = direction.y;
            light.Direction[2] = direction.z;
            light.Position[0] = unit(random) * 50.0f;
            const uint32_t faces = ShadowFacesOf(light);
            skipped += 6 - static_cast<uint32_t>(std::popcount(faces));
            wrong += light.Type == LightType::Point && faces != 63 ? 1 : 0;
            float matrices[6][16];
            float offset = 0.0f;
            for (uint32_t face = 0; face < ShadowCubeFaces; ++face)
                wrong += BuildCubeShadow(light, face, 256, matrices[face], offset) && offset > 0.0f ? 0 : 1;
            for (uint32_t k = 0; k < 200; ++k)
            {
                const Vec3 ray = Normalize(Vec3(unit(random), unit(random), unit(random)));
                if (light.Type == LightType::Spot && Dot(ray, direction) < light.SpotCosOuter)
                    continue;
                const float d[3] = { ray.x, ray.y, ray.z };
                const uint32_t axis = std::fabs(d[0]) >= std::fabs(d[1]) && std::fabs(d[0]) >= std::fabs(d[2]) ? 0 : std::fabs(d[1]) >= std::fabs(d[2]) ? 1 : 2;
                const uint32_t face = axis * 2 + (d[axis] < 0.0f ? 1 : 0);
                wrong += (faces >> face & 1u) == 0 ? 1 : 0;
                const float* m = matrices[face];
                float clip[4];
                for (int c = 0; c < 4; ++c)
                    clip[c] = (light.Position[0] + ray.x * 5.0f) * m[c] + ray.y * 5.0f * m[4 + c] + ray.z * 5.0f * m[8 + c] + m[12 + c];
                const float edge = clip[3] * (1.0f - 2.0f * (ShadowTileBorder - 0.5f) / 256.0f);
                wrong += clip[3] <= 0.0f || std::fabs(clip[0]) > edge || std::fabs(clip[1]) > edge || clip[2] < 0.0f || clip[2] > clip[3] ? 1 : 0;
            }
        }
        XG_CHECK(wrong == 0);
        XG_CHECK(skipped > 100);

        uint32_t kept = 0;
        for (uint32_t i = 0; i < 400; ++i)
        {
            SceneLight light = {};
            light.Type = LightType::Point;
            light.Range = 0.02f + 30.0f * std::fabs(unit(random));
            light.Direction[3] = 2.0f;
            for (int axis = 0; axis < 3; ++axis)
                light.Position[axis] = unit(random) * 60.0f;
            wrong += CastsLightShadow(light) && ShadowProjectionOf(light) == ShadowProjectionKind::Curved ? 0 : 1;
            const uint32_t size = 256u << (i % 4);
            float halves[2][16];
            float planes[2][6][4];
            float offset = 0.0f;
            for (uint32_t half = 0; half < ShadowCurvedHalves; ++half)
            {
                wrong += BuildCurvedShadow(light, half, size, halves[half], offset) && offset > 0.0f && IsCurvedShadow(halves[half]) ? 0 : 1;
                BuildCullPlanes(halves[half], planes[half]);
            }
            for (uint32_t face = 0; face < ShadowCubeFaces; ++face)
            {
                float flat[16];
                wrong += BuildCubeShadow(light, face, size, flat, offset) && !IsCurvedShadow(flat) ? 0 : 1;
            }
            for (uint32_t k = 0; k < 200; ++k)
            {
                const Vec3 ray = Normalize(Vec3(unit(random), k % 5 == 0 ? 0.0f : unit(random), unit(random)));
                const float reach = light.Range * (k % 2 ? 0.999f : 0.55f);
                const float point[3] = { light.Position[0] + ray.x * reach, light.Position[1] + ray.y * reach, light.Position[2] + ray.z * reach };
                const uint32_t half = ray.y < 0.0f ? 1 : 0;
                const float* m = halves[half];
                float local[3];
                for (int c = 0; c < 3; ++c)
                    local[c] = point[0] * m[c] + point[1] * m[4 + c] + point[2] * m[8 + c] + m[12 + c];
                const float length = std::sqrt(local[0] * local[0] + local[1] * local[1] + local[2] * local[2]);
                const float edge = 1.0f - 2.0f * (ShadowTileBorder - 0.5f) / static_cast<float>(size);
                const float x = local[0] / (length + local[2]) * -m[15];
                const float y = local[1] / (length + local[2]) * -m[15];
                const float depth = (length - m[3]) / (1.0f - m[3]);
                wrong += std::fabs(length - reach / light.Range) > 0.01f || x * x + y * y > edge * edge || depth <= 0.0f || depth > 1.0f ? 1 : 0;
                wrong += OutsidePlanes(planes[half], point, point) ? 1 : 0;
                kept += OutsidePlanes(planes[1 - half], point, point) ? 0 : 1;
                const float beyond[3] = { light.Position[0], light.Position[1] + (half == 0 ? 1.1f : -1.1f) * light.Range, light.Position[2] };
                wrong += OutsidePlanes(planes[half], beyond, beyond) ? 0 : 1;
            }
        }
        XG_CHECK(wrong == 0);
        XG_CHECK(kept < 400 * 200 / 3);

        RecordingDevice device;
        ShadowAtlas atlas(device, 2048);
        bool created = false;
        const rhi::TextureHandle first = atlas.Acquire(created);
        XG_CHECK(first && created);
        XG_CHECK(atlas.Acquire(created).Id == first.Id && !created);
        for (uint64_t i = 0; i < ShadowAtlas::KeepFrames; ++i)
            atlas.EndFrame();
        XG_CHECK(atlas.Acquire(created).Id == first.Id && !created);
        for (uint64_t i = 0; i <= ShadowAtlas::KeepFrames; ++i)
            atlas.EndFrame();
        XG_CHECK(atlas.Acquire(created).Id != first.Id && created);
    }

    // Random walks of a cascade: every texel in range has to hold what was there when it was drawn after its last change, whatever
    // was drawn in between. Contents are stamps, so nothing is rasterized.
    void TestSunCascades()
    {
        float ends[MaxSunCascades];
        SunCascadeEnds(4, 50.0f, nullptr, ends);
        XG_CHECK(std::fabs(ends[0] - 6.4864f) < 1e-3f && std::fabs(ends[1] - 13.6180f) < 1e-3f && std::fabs(ends[2] - 24.0369f) < 1e-3f && ends[3] == 50.0f);
        const float zero[MaxSunCascades - 1] = {};
        float same[MaxSunCascades];
        SunCascadeEnds(4, 50.0f, zero, same);
        XG_CHECK(std::equal(ends, ends + MaxSunCascades, same));
        const float set[MaxSunCascades - 1] = { 0.1f, 0.25f, 0.5f };
        SunCascadeEnds(4, 50.0f, set, ends);
        XG_CHECK(ends[0] == 5.0f && ends[1] == 12.5f && ends[2] == 25.0f && ends[3] == 50.0f);
        SunCascadeEnds(2, 50.0f, set, ends);
        XG_CHECK(ends[0] == 5.0f && ends[1] == 50.0f && ends[3] == 50.0f);
        SunCascadeEnds(1, 50.0f, set, ends);
        XG_CHECK(ends[0] == 50.0f);
        uint32_t wrong = 0;
        const float odd[] = { -1.0f, 0.0f, 0.001f, 0.3f, 0.99f, 1.0f, 5.0f, std::numeric_limits<float>::quiet_NaN(), std::numeric_limits<float>::infinity() };
        for (uint32_t count = 1; count <= MaxSunCascades; ++count)
            for (const float x : odd)
                for (const float y : odd)
                    for (const float z : odd)
                    {
                        const float splits[MaxSunCascades - 1] = { x, y, z };
                        SunCascadeEnds(count, 80.0f, splits, ends);
                        for (uint32_t i = 0; i < count; ++i)
                            wrong += ends[i] - (i == 0 ? 0.0f : ends[i - 1]) >= 80.0f * MinSunStep - 1e-3f ? 0 : 1;
                        wrong += ends[count - 1] == 80.0f ? 0 : 1;
                    }
        XG_CHECK(wrong == 0);

        std::mt19937 random(3);
        std::uniform_real_distribution<float> unit(-1.0f, 1.0f);
        SunAxes axes;
        const float none[3] = {};
        XG_CHECK(!BuildSunAxes(none, axes));
        for (int i = 0; i < 200; ++i)
        {
            const float direction[3] = { i == 0 ? 0.0f : unit(random), i == 0 ? -1.0f : unit(random), i == 0 ? 0.0f : unit(random) };
            XG_CHECK(BuildSunAxes(direction, axes));
            auto dot = [](const float* a, const float* b) { return a[0] * b[0] + a[1] * b[1] + a[2] * b[2]; };
            for (const float* axis : { axes.Right, axes.Up, axes.Direction })
                wrong += std::fabs(dot(axis, axis) - 1.0f) < 1e-4f ? 0 : 1;
            wrong += std::fabs(dot(axes.Right, axes.Up)) + std::fabs(dot(axes.Right, axes.Direction)) + std::fabs(dot(axes.Up, axes.Direction)) < 1e-4f ? 0 : 1;

            const float eye[3] = { unit(random) * 50.0f, unit(random) * 50.0f, unit(random) * 50.0f };
            const float tangentY = 0.1f + 0.9f * std::fabs(unit(random));
            const float tangentX = tangentY * (0.5f + 2.0f * std::fabs(unit(random)));
            const float reach = 1.0f + 60.0f * std::fabs(unit(random));
            float center[3];
            float radius;
            SunSphere(eye, axes.Direction, tangentX, tangentY, reach, true, center, radius);
            wrong += radius <= reach * 1.0001f ? 0 : 1;
            for (int k = 0; k < 40; ++k)
            {
                const float x = k < 4 ? (k & 1 ? 1.0f : -1.0f) : unit(random);
                const float y = k < 4 ? (k & 2 ? 1.0f : -1.0f) : unit(random);
                float ray[3];
                for (int c = 0; c < 3; ++c)
                    ray[c] = axes.Direction[c] + axes.Right[c] * x * tangentX + axes.Up[c] * y * tangentY;
                const float along = reach * (k % 3 == 0 ? 1.0f : std::fabs(unit(random))) / std::sqrt(dot(ray, ray));
                float away[3];
                for (int c = 0; c < 3; ++c)
                    away[c] = eye[c] + ray[c] * along - center[c];
                wrong += std::sqrt(dot(away, away)) <= radius * 1.0001f ? 0 : 1;
            }
        }
        XG_CHECK(wrong == 0);

        std::vector<SunRect> rects;
        std::vector<SunRect> added;
        for (int i = 0; i < 400; ++i)
        {
            const int32_t x = static_cast<int32_t>(random() % 400);
            const int32_t y = static_cast<int32_t>(random() % 400);
            added.push_back({ x, y, x + 1 + static_cast<int32_t>(random() % 60), y + 1 + static_cast<int32_t>(random() % 60) });
            AddSunRect(rects, added.back(), 5);
            wrong += rects.size() <= 5 ? 0 : 1;
            for (const SunRect& rect : added)
                wrong += std::any_of(rects.begin(), rects.end(), [&](const SunRect& in) { return in.X0 <= rect.X0 && in.Y0 <= rect.Y0 && in.X1 >= rect.X1 && in.Y1 >= rect.Y1; }) ? 0 : 1;
            if (i % 40 == 39)
            {
                rects.clear();
                added.clear();
            }
        }
        XG_CHECK(wrong == 0);

        constexpr uint32_t Size = 64;
        const float down[3] = { 0.4f, -0.8f, 0.3f };
        BuildSunAxes(down, axes);
        uint64_t drawn = 0;
        uint64_t whole = 0;
        for (int walk = 0; walk < 6; ++walk)
        {
            SunCascade cascade;
            std::vector<std::pair<int64_t, int>> held(Size * Size, { -1, -1 });
            std::map<std::pair<int32_t, int32_t>, int> changed;
            float eye[3] = { unit(random) * 30.0f, 0.0f, unit(random) * 30.0f };
            int allChanged = 0;
            for (int step = 1; step < 400; ++step)
            {
                const float speed = step % 50 == 0 ? 12.0f : step % 10 < 4 ? 0.0f : 0.25f;
                for (float& value : eye)
                    value += unit(random) * speed;
                if (cascade.Valid && step % 7 == 0)
                {
                    CasterChange change = {};
                    for (int c = 0; c < 3; ++c)
                    {
                        change.Min[c] = eye[c] + unit(random) * 6.0f;
                        change.Max[c] = change.Min[c] + std::fabs(unit(random));
                    }
                    change.Unbounded = step % 91 == 0;
                    if (!NoteSunChange(cascade, axes, Size, change))
                    {
                        cascade.Valid = false;
                        allChanged = step;
                    }
                    for (int corner = 0; corner < 8; ++corner)
                    {
                        float place[2] = {};
                        float depth = 0.0f;
                        for (int c = 0; c < 3; ++c)
                        {
                            const float value = corner >> c & 1 ? change.Max[c] : change.Min[c];
                            place[0] += value * axes.Right[c] / cascade.Texel;
                            place[1] -= value * axes.Up[c] / cascade.Texel;
                            depth += value * axes.Direction[c];
                        }
                        if (depth < cascade.DepthStart + cascade.DepthRange)
                            changed[{ static_cast<int32_t>(std::floor(place[0])), static_cast<int32_t>(std::floor(place[1])) }] = step;
                    }
                }
                std::vector<SunRect> parts;
                const float before = cascade.DepthStart;
                MoveSunCascade(cascade, axes, eye, 5.0f, Size, false, parts);
                if (cascade.DepthStart != before)
                    allChanged = step;
                std::vector<SunPiece> pieces;
                for (const SunRect& part : parts)
                    CutSunPart(cascade, Size, part, 0, 0, pieces);
                float matrix[16];
                SunMatrix(cascade, axes, Size, matrix);
                for (const SunPiece& piece : pieces)
                {
                    drawn += static_cast<uint64_t>(piece.Part.Area());
                    wrong += piece.X >= 0 && piece.Y >= 0 && piece.X + piece.Part.X1 - piece.Part.X0 <= static_cast<int32_t>(Size)
                        && piece.Y + piece.Part.Y1 - piece.Part.Y0 <= static_cast<int32_t>(Size) ? 0 : 1;
                    float cull[16];
                    SunCullMatrix(cascade, axes, piece.Part, cull);
                    float planes[6][4];
                    BuildCullPlanes(cull, planes);
                    for (int32_t y = piece.Part.Y0; y < piece.Part.Y1; ++y)
                        for (int32_t x = piece.Part.X0; x < piece.Part.X1; ++x)
                        {
                            const int32_t atX = piece.X + x - piece.Part.X0;
                            const int32_t atY = piece.Y + y - piece.Part.Y0;
                            wrong += atX == (x & static_cast<int32_t>(Size - 1)) && atY == (y & static_cast<int32_t>(Size - 1)) ? 0 : 1;
                            held[static_cast<size_t>(atY) * Size + atX] = { static_cast<int64_t>(x) << 32 | static_cast<uint32_t>(y), step };
                            if ((x + y) % 7 != 0)
                                continue;
                            const float right = (static_cast<float>(x) + 0.5f) * cascade.Texel;
                            const float up = -(static_cast<float>(y) + 0.5f) * cascade.Texel;
                            const float depth = cascade.DepthStart + cascade.DepthRange * (x % 2 == 0 ? 0.9f : -40.0f);
                            float point[3];
                            float clip[4];
                            for (int c = 0; c < 3; ++c)
                                point[c] = axes.Right[c] * right + axes.Up[c] * up + axes.Direction[c] * depth;
                            for (int c = 0; c < 4; ++c)
                                clip[c] = point[0] * matrix[c] + point[1] * matrix[4 + c] + point[2] * matrix[8 + c] + matrix[12 + c];
                            const float pixelX = static_cast<float>(piece.ViewportX) + (clip[0] * 0.5f + 0.5f) * Size;
                            const float pixelY = static_cast<float>(piece.ViewportY) + (0.5f - clip[1] * 0.5f) * Size;
                            wrong += std::fabs(pixelX - static_cast<float>(atX) - 0.5f) < 0.02f && std::fabs(pixelY - static_cast<float>(atY) - 0.5f) < 0.02f ? 0 : 1;
                            wrong += std::fabs(clip[2] - (x % 2 == 0 ? 0.9f : -40.0f)) < 0.001f * (x % 2 == 0 ? 1.0f : 40.0f) ? 0 : 1;
                            wrong += OutsidePlanes(planes, point, point) ? 1 : 0;
                        }
                }
                whole += Size * Size;
                const SunRect covered = cascade.Covered(Size);
                for (int32_t y = covered.Y0; y < covered.Y1; ++y)
                    for (int32_t x = covered.X0; x < covered.X1; ++x)
                    {
                        const auto& texel = held[static_cast<size_t>(y & static_cast<int32_t>(Size - 1)) * Size + static_cast<size_t>(x & static_cast<int32_t>(Size - 1))];
                        wrong += texel.first == (static_cast<int64_t>(x) << 32 | static_cast<uint32_t>(y)) && texel.second >= allChanged ? 0 : 1;
                        const auto change = changed.find({ x, y });
                        wrong += change != changed.end() && change->second > texel.second ? 1 : 0;
                    }
            }
        }
        XG_CHECK(wrong == 0);
        XG_CHECK(drawn > 0 && drawn * 4 < whole);

        RecordingDevice device;
        SunShadows shadows(device);
        bool created = false;
        SunView* view = shadows.Acquire(5, 2048, 1024, created);
        XG_CHECK(view && created && shadows.Bytes() == 2048ull * 1024 * 4);
        const rhi::TextureHandle first = view->Texture;
        XG_CHECK(shadows.Acquire(5, 2048, 1024, created) == view && !created && view->Texture.Id == first.Id);
        view->World = 3;
        view->Size = 1024;
        view->Axes = axes;
        std::vector<SunRect> parts;
        const float origin[3] = {};
        MoveSunCascade(view->Cascades[0], axes, origin, 5.0f, 1024, false, parts);
        CasterChange change = {};
        for (int c = 0; c < 3; ++c)
            change.Max[c] = 1.0f;
        auto noted = [&] {
            const bool any = !view->Cascades[0].Changes.empty();
            view->Cascades[0].Changes.clear();
            return any;
        };
        shadows.NoteChanges(2, false, { change });
        XG_CHECK(!noted());
        shadows.NoteChanges(3, false, { change });
        XG_CHECK(noted());
        change.OnlyHides = true;
        shadows.NoteChanges(3, false, { change });
        XG_CHECK(!noted());
        view->SkipHidden = true;
        shadows.NoteChanges(3, false, { change });
        XG_CHECK(noted());
        change.OnlyHides = false;
        change.Hidden = true;
        shadows.NoteChanges(3, false, { change });
        XG_CHECK(!noted() && view->Cascades[0].Valid);
        shadows.NoteChanges(3, true, {});
        XG_CHECK(!view->Cascades[0].Valid);
        XG_CHECK(shadows.Acquire(5, 2048, 2048, created) == view && created && view->Texture.Id != first.Id);
        for (uint64_t i = 0; i <= SunShadows::KeepFrames; ++i)
            shadows.EndFrame();
        XG_CHECK(shadows.Bytes() == 0);
    }

    // Random edits of a draw list, its meshes and materials: whatever a tile's view shows has to be what it showed before, unless a
    // noted change touches it.
    void TestCasterChanges()
    {
        RecordingDevice device;
        device.UploadsEnabled = true;
        RenderResources resources;
        resources.Device = &device;
        resources.CullThreshold = 40;
        resources.ShadowPipeline = { 7 };
        auto makeMesh = [](uint32_t id) {
            RenderMesh mesh;
            mesh.Vertices = { id };
            mesh.IndexCount = 3;
            mesh.HasBounds = true;
            for (int axis = 0; axis < 3; ++axis)
            {
                mesh.BoundsMin[axis] = -1.0f;
                mesh.BoundsMax[axis] = 1.0f;
            }
            return mesh;
        };
        for (uint32_t m = 0; m < 4; ++m)
            resources.Meshes.push_back(makeMesh(m + 1));
        for (uint32_t s = 0; s < 3; ++s)
        {
            RenderShader shader;
            shader.Alive = true;
            shader.Forward = { 20 + s };
            shader.Shadow = { s == 1 ? 30u : 0u };
            shader.Tags = s == 2 ? ShaderPassTags::Forward : ShaderPassTags::Default;
            resources.Shaders.push_back(shader);
            RenderMaterial material;
            material.Alive = true;
            material.Shader = s + 1;
            resources.Materials.push_back(material);
        }
        XG_CHECK(resources.CasterPipeline(0).Id == 7 && resources.CasterPipeline(1).Id == 7 && resources.CasterPipeline(2).Id == 30 && !resources.CasterPipeline(3));

        std::mt19937 random(21);
        std::uniform_real_distribution<float> unit(-1.0f, 1.0f);
        struct View
        {
            float Matrix[16];
            float Planes[6][4];
        };
        std::vector<View> views;
        for (uint32_t v = 0; v < 8; ++v)
        {
            SceneLight light = {};
            light.Type = LightType::Point;
            light.Range = 8.0f + 6.0f * unit(random);
            for (float& place : light.Position)
                place = 15.0f * unit(random);
            View view;
            float offset = 0.0f;
            XG_CHECK(BuildCubeShadow(light, v % 6, 256, view.Matrix, offset));
            BuildCullPlanes(view.Matrix, view.Planes);
            views.push_back(view);
        }
        GpuScene scene;
        std::vector<SceneDraw> draws;
        using Seen = std::vector<std::vector<float>>;
        auto look = [&](const View& view, bool skipHidden) {
            Seen seen;
            for (const SceneDraw& draw : draws)
            {
                const RenderMesh* mesh = resources.FindMesh(draw.Mesh);
                const rhi::PipelineHandle pipeline = resources.CasterPipeline(draw.Material);
                if (!mesh || !pipeline || (skipHidden && draw.Flags == SceneDrawFlags::EditorHidden))
                    continue;
                GpuInstance instance;
                GpuScene::BuildInstance(draw, mesh, nullptr, instance);
                bool inside = true;
                for (int p = 0; p < 6 && inside; ++p)
                {
                    float reach = view.Planes[p][3];
                    for (int axis = 0; axis < 3; ++axis)
                        reach += view.Planes[p][axis] * (view.Planes[p][axis] >= 0.0f ? instance.BoundsMax[axis] : instance.BoundsMin[axis]);
                    inside = reach >= 0.0f;
                }
                if (!inside)
                    continue;
                std::vector<float> caster(instance.World, instance.World + 12);
                caster.push_back(static_cast<float>(mesh->Vertices.Id));
                caster.push_back(static_cast<float>(pipeline.Id));
                seen.push_back(caster);
            }
            std::sort(seen.begin(), seen.end());
            return seen;
        };
        std::vector<Seen> last(views.size() * 2);
        uint32_t missed = 0;
        uint32_t changed = 0;
        uint32_t touched = 0;
        uint32_t kept = 0;
        uint32_t nextMesh = 100;
        for (uint32_t step = 0; step < 1500; ++step)
        {
            std::vector<uint32_t> slots;
            if (step % 60 == 0)
                draws.resize(20 + random() % 60);
            for (uint32_t change = random() % 3; change > 0; --change)
            {
                const uint32_t slot = random() % static_cast<uint32_t>(draws.size());
                SceneDraw& draw = draws[slot];
                slots.push_back(slot);
                switch (random() % 6)
                {
                case 0:
                    draw = {};
                    break;
                case 1:
                    draw.Flags = draw.Flags == SceneDrawFlags::None ? SceneDrawFlags::EditorHidden : SceneDrawFlags::None;
                    break;
                case 2:
                    draw.Material = random() % 4;
                    break;
                default:
                    draw.Mesh = 1 + random() % 4;
                    draw.World[0] = draw.World[5] = draw.World[10] = random() % 2 ? 1.0f : -1.0f;
                    draw.World[15] = 1.0f;
                    for (int axis = 0; axis < 3; ++axis)
                        draw.World[12 + axis] = 20.0f * unit(random);
                    break;
                }
            }
            if (step % 37 == 5)
            {
                resources.Meshes[random() % 4] = makeMesh(nextMesh++);
                ++resources.MeshVersion;
            }
            if (step % 41 == 7)
            {
                resources.Materials[random() % 3].Shader = 1 + random() % 3;
                ++resources.CasterVersion;
            }
            const bool begins = step == 0 || step == 700;
            if (begins)
                scene.TrackCasters(false);
            scene.TrackCasters(true);
            scene.Update(resources, draws, &slots);
            XG_CHECK(scene.AllCastersChanged() == begins);
            for (size_t v = 0; v < last.size(); ++v)
            {
                const bool skip = v % 2 != 0;
                Seen seen = look(views[v / 2], skip);
                bool touches = scene.AllCastersChanged();
                for (const CasterChange& change : scene.CasterChanges())
                    touches = touches || TouchesShadow(views[v / 2].Planes, skip, change);
                changed += seen != last[v] ? 1 : 0;
                touched += touches ? 1 : 0;
                kept += touches ? 0 : 1;
                missed += seen != last[v] && !touches ? 1 : 0;
                last[v] = std::move(seen);
            }
            scene.ForgetCasterChanges();
        }
        XG_CHECK(missed == 0);
        std::printf("shadow casters: %u views changed, %u touched, %u kept\n", changed, touched, kept);
        XG_CHECK(changed > 300 && touched < changed + 100 && kept > 10000);
        scene.Update(resources, draws);
        XG_CHECK(scene.CasterChanges().empty() && !scene.AllCastersChanged());
        scene.TrackCasters(false);
        draws[0].World[12] += 1.0f;
        scene.Update(resources, draws);
        XG_CHECK(scene.CasterChanges().empty() && !scene.AllCastersChanged());

        ShadowAtlas atlas(device, 2048);
        std::map<uint64_t, HeldTile> tiles;
        tiles[1].Fresh = true;
        tiles[2].Fresh = false;
        atlas.Hold(tiles);
        XG_CHECK(atlas.TakeHeld().size() == 1 && atlas.TakeHeld().empty());
        atlas.Hold(tiles);
        atlas.Recorded = true;
        XG_CHECK(atlas.TakeHeld().size() == 2 && !atlas.Recorded);
    }

    // A box called hidden must have every pixel it can touch covered by something nearer, at view sizes that don't halve
    // evenly; boxes in front, or reaching the near plane, are never hidden.
    void TestDepthPyramid()
    {
        const std::vector<PyramidLevel> sizes = PyramidLevels(333, 187);
        XG_CHECK(sizes.size() == 9 && sizes[0].Width == 167 && sizes[0].Height == 94 && sizes[1].Offset == 167 * 94 * 4 && sizes.back().Width == 1 && sizes.back().Height == 1);
        XG_CHECK(PyramidLevels(1, 1).size() == 1 && PyramidLevels(2, 2).size() == 1 && PyramidLevels(3, 1).size() == 2 && PyramidLevels(0, 5).empty());
        XG_CHECK(PyramidBytes(PyramidLevels(4, 4)) == (4 + 1) * 4);

        std::mt19937 random(11);
        std::uniform_real_distribution<float> unit(-1.0f, 1.0f);
        uint32_t hidden = 0;
        uint32_t wrong = 0;
        uint32_t missed = 0;
        for (uint32_t scene = 0; scene < 60; ++scene)
        {
            const uint32_t width = 40 + random() % 300;
            const uint32_t height = 40 + random() % 200;
            const bool perspective = scene % 3 != 0;
            const Mat4x4 view = Mat4x4::LookAtLH(Vec3(unit(random) * 5.0f, 2.0f, -10.0f), Vec3(0.0f, 0.0f, 10.0f), Vec3(0.0f, 1.0f, 0.0f));
            const Mat4x4 projection = perspective ? Mat4x4::PerspectiveFovLH(1.0f, static_cast<float>(width) / static_cast<float>(height), 0.1f, 100.0f)
                : Mat4x4::OrthographicLH(30.0f, 20.0f, 0.1f, 100.0f);
            const Mat4x4 matrix = view * projection;
            float m[16];
            std::memcpy(m, &matrix, sizeof(m));
            auto depthAt = [perspective](float distance) { return perspective ? 100.0f / 99.9f * (1.0f - 0.1f / distance) : (distance - 0.1f) / 99.9f; };
            std::vector<float> depth(static_cast<size_t>(width) * height, 1.0f);
            for (uint32_t wall = 0; wall < 6; ++wall)
            {
                const uint32_t x0 = random() % width, y0 = random() % height;
                const uint32_t x1 = (std::min)(width, x0 + width / 2), y1 = (std::min)(height, y0 + height / 2);
                const float value = depthAt(8.0f + 6.0f * (unit(random) + 1.0f));
                for (uint32_t y = y0; y < y1; ++y)
                    for (uint32_t x = x0; x < x1; ++x)
                        depth[y * width + x] = (std::min)(depth[y * width + x], value);
            }
            const std::vector<PyramidLevel> levels = PyramidLevels(width, height);
            std::vector<float> pyramid(static_cast<size_t>(PyramidBytes(levels) / sizeof(float)), 0.0f);
            for (size_t l = 0; l < levels.size(); ++l)
                for (uint32_t y = 0; y < height; ++y)
                    for (uint32_t x = 0; x < width; ++x)
                    {
                        float& texel = pyramid[levels[l].Offset / sizeof(float) + (y >> (l + 1)) * levels[l].Width + (x >> (l + 1))];
                        texel = (std::max)(texel, depth[y * width + x]);
                    }
            shaders::OcclusionConstants constants = {};
            SetPyramid(constants, m, width, height, levels);
            for (uint32_t i = 0; i < 1000; ++i)
            {
                float low[3];
                float high[3];
                const float spread[3] = { 12.0f, 8.0f, 20.0f };
                for (int axis = 0; axis < 3; ++axis)
                {
                    const float center = unit(random) * spread[axis] + (axis == 2 ? 10.0f : 0.0f);
                    const float extent = std::fabs(unit(random)) * 1.5f;
                    low[axis] = center - extent;
                    high[axis] = center + extent;
                }
                float from[2] = { 1e9f, 1e9f };
                float to[2] = { -1e9f, -1e9f };
                float nearest = 1e9f;
                bool reachesCamera = false;
                for (int corner = 0; corner < 8; ++corner)
                {
                    const float p[3] = { corner & 1 ? high[0] : low[0], corner & 2 ? high[1] : low[1], corner & 4 ? high[2] : low[2] };
                    double clip[4];
                    for (int c = 0; c < 4; ++c)
                        clip[c] = static_cast<double>(p[0]) * m[c] + static_cast<double>(p[1]) * m[4 + c] + static_cast<double>(p[2]) * m[8 + c] + m[12 + c];
                    reachesCamera |= clip[3] <= 0.0 || clip[2] <= 0.0;
                    const float x = static_cast<float>((clip[0] / clip[3] * 0.5 + 0.5) * width);
                    const float y = static_cast<float>((0.5 - clip[1] / clip[3] * 0.5) * height);
                    from[0] = (std::min)(from[0], x);
                    from[1] = (std::min)(from[1], y);
                    to[0] = (std::max)(to[0], x);
                    to[1] = (std::max)(to[1], y);
                    nearest = (std::min)(nearest, static_cast<float>(clip[2] / clip[3]));
                }
                const bool says = BehindPyramid(constants, pyramid.data(), low, high);
                if (reachesCamera)
                {
                    wrong += says ? 1 : 0;
                    continue;
                }
                bool visible = false;
                bool touches = false;
                for (int y = (std::max)(0, static_cast<int>(std::floor(from[1]))); y <= (std::min)(static_cast<int>(height) - 1, static_cast<int>(std::floor(to[1]))); ++y)
                    for (int x = (std::max)(0, static_cast<int>(std::floor(from[0]))); x <= (std::min)(static_cast<int>(width) - 1, static_cast<int>(std::floor(to[0]))); ++x)
                    {
                        touches = true;
                        visible |= nearest <= depth[static_cast<size_t>(y) * width + x];
                    }
                hidden += says ? 1 : 0;
                wrong += says && visible ? 1 : 0;
                missed += !says && !visible && touches ? 1 : 0;
            }
        }
        std::printf("depth pyramid: %u hidden, %u more could be\n", hidden, missed);
        XG_CHECK(wrong == 0);
        XG_CHECK(hidden > 3000 && missed < hidden);
    }

    // Render features of modules: a failed setup is rolled back with Save/Restore, and passes keep their owner module.
    void TestCheckpoint()
    {
        RenderGraph graph;
        graph.Reset(256, 256);
        TextureRef target = graph.ImportTexture("Target", ViewColor, 256, 256, rhi::Format::RGBA8Unorm, rhi::TextureState::ShaderRead, rhi::TextureState::ShaderRead);
        {
            PassBuilder pass = graph.AddPass("Base");
            target = pass.WriteColor(target, rhi::LoadOp::Clear, Black);
        }
        const RenderGraph::Checkpoint checkpoint = graph.Save();
        {
            PassBuilder pass = graph.AddPass("Half Declared");
            pass.SetOwner(7);
            TextureRef scratch = graph.CreateTexture(Transient("Scratch"));
            pass.Read(target);
            pass.WriteColor(scratch, rhi::LoadOp::DontCare);
            PassBuilder broken = graph.EditPass(pass.Index());
            broken.WriteColor(target, rhi::LoadOp::Load);
        }
        XG_CHECK(graph.Passes().size() == 2 && graph.TextureResources().size() == 2 && graph.TextureResources()[0].LatestVersion == 2);
        graph.Restore(checkpoint);
        XG_CHECK(graph.Passes().size() == 1 && graph.TextureResources().size() == 1 && graph.TextureResources()[0].LatestVersion == 1 && graph.Errors().empty());
        {
            PassBuilder pass = graph.AddPass("Feature");
            pass.SetOwner(7);
            TextureRef scratch = graph.CreateTexture(Transient("Scratch"));
            pass.Read(target);
            scratch = pass.WriteColor(scratch, rhi::LoadOp::DontCare);
            PassBuilder copy = graph.AddPass("Copy Back");
            copy.SetOwner(7);
            copy.Read(scratch);
            target = copy.WriteColor(target, rhi::LoadOp::DontCare);
        }
        XG_CHECK(graph.Compile());
        XG_CHECK(graph.Passes()[1].Owner == 7 && graph.Passes()[0].Owner == 0);
        XG_CHECK(graph.Dump().find("declared by module 7") != std::string::npos);
    }

    void TestBlackboard()
    {
        struct A { int Value = 0; };
        struct B { float Value = 0.0f; };
        Blackboard board;
        XG_CHECK(board.Find<A>() == nullptr);
        board.Add<A>().Value = 3;
        board.Add<B>().Value = 2.5f;
        XG_CHECK(board.Get<A>().Value == 3);
        XG_CHECK(board.Find<B>() && board.Find<B>()->Value == 2.5f);
        board.Clear();
        XG_CHECK(board.Find<A>() == nullptr);
    }

    SceneMoodZone MakeMoodZone(uint64_t mood, MoodZoneShape shape, int32_t priority, float weight, float blend, float x, float extent)
    {
        SceneMoodZone zone = {};
        zone.Mood = mood;
        zone.Shape = shape;
        zone.Priority = priority;
        zone.Weight = weight;
        zone.BlendDistance = blend;
        zone.Center[0] = x;
        zone.Extents[0] = zone.Extents[1] = zone.Extents[2] = extent;
        zone.Axes[0] = zone.Axes[4] = zone.Axes[8] = 1.0f;
        return zone;
    }

    bool Near(float a, float b) { return std::fabs(a - b) < 1e-4f; }

    void TestMoodZones()
    {
        const float origin[3] = { 0.0f, 0.0f, 0.0f };
        const float edge[3] = { 3.0f, 0.0f, 0.0f };
        const float outside[3] = { 10.0f, 0.0f, 0.0f };
        const float corner[3] = { 2.0f + 0.6f, 2.0f + 0.8f, 0.0f };
        SceneMoodZone box = MakeMoodZone(1, MoodZoneShape::Box, 0, 1.0f, 2.0f, 0.0f, 2.0f);
        XG_CHECK(MoodZoneInfluence(box, origin) == 1.0f);
        XG_CHECK(Near(MoodZoneInfluence(box, edge), 0.5f));
        XG_CHECK(MoodZoneInfluence(box, outside) == 0.0f);
        XG_CHECK(Near(MoodZoneInfluence(box, corner), 0.5f));
        SceneMoodZone sphere = MakeMoodZone(1, MoodZoneShape::Sphere, 0, 1.0f, 0.0f, 0.0f, 2.0f);
        XG_CHECK(MoodZoneInfluence(sphere, origin) == 1.0f && MoodZoneInfluence(sphere, edge) == 0.0f);
        XG_CHECK(MoodZoneInfluence(MakeMoodZone(1, MoodZoneShape::Global, 0, 1.0f, 0.0f, 0.0f, 0.0f), outside) == 1.0f);

        struct Block { float Intensity; float Tint[4]; int32_t Steps; int32_t Enabled; } base = { 0.2f, { 1.0f, 1.0f, 1.0f, 1.0f }, 2, 0 };
        const MoodSettingInfo settings[] = {
            { "Intensity", XG_RenderSettingFloat, 0 },
            { "Tint", XG_RenderSettingColor, 4 },
            { "Steps", XG_RenderSettingInt, 20 },
            { "Enabled", XG_RenderSettingBool, 24 },
        };
        std::vector<MoodOverrides> moods(2);
        moods[0].Id = 1;
        moods[0].Overrides = { { "game.Look", "Intensity", { 1.0f } }, { "game.Look", "Tint", { 0.0f, 0.5f, 1.0f, 1.0f } },
            { "game.Look", "Steps", { 6.0f } }, { "game.Look", "Enabled", { 1.0f } }, { "game.Other", "Intensity", { 9.0f } } };
        moods[1].Id = 2;
        moods[1].Overrides = { { "game.Look", "Intensity", { 0.0f } } };

        std::vector<SceneMoodZone> zones = { box };
        Block block = base;
        XG_CHECK(BlendMoodSettings("game.Look", settings, 4, reinterpret_cast<uint8_t*>(&block), sizeof(block), edge, zones, moods));
        XG_CHECK(Near(block.Intensity, 0.6f) && Near(block.Tint[0], 0.5f) && Near(block.Tint[1], 0.75f) && block.Steps == 4 && block.Enabled == 1);
        block = base;
        XG_CHECK(!BlendMoodSettings("game.Look", settings, 4, reinterpret_cast<uint8_t*>(&block), sizeof(block), outside, zones, moods));
        XG_CHECK(block.Intensity == 0.2f);
        XG_CHECK(!BlendMoodSettings("game.Unknown", settings, 4, reinterpret_cast<uint8_t*>(&block), sizeof(block), origin, zones, moods));

        zones = { MakeMoodZone(2, MoodZoneShape::Global, 5, 0.5f, 0.0f, 0.0f, 0.0f), MakeMoodZone(1, MoodZoneShape::Global, 0, 1.0f, 0.0f, 0.0f, 0.0f) };
        SortMoodZones(zones);
        XG_CHECK(zones[0].Mood == 1 && zones[1].Mood == 2);
        block = base;
        BlendMoodSettings("game.Look", settings, 4, reinterpret_cast<uint8_t*>(&block), sizeof(block), origin, zones, moods);
        XG_CHECK(Near(block.Intensity, 0.5f));
        zones[1].Weight = 0.0f;
        block = base;
        BlendMoodSettings("game.Look", settings, 4, reinterpret_cast<uint8_t*>(&block), sizeof(block), origin, zones, moods);
        XG_CHECK(Near(block.Intensity, 1.0f));
        zones[0].Mood = 99;
        block = base;
        XG_CHECK(!BlendMoodSettings("game.Look", settings, 4, reinterpret_cast<uint8_t*>(&block), sizeof(block), origin, zones, moods));
    }

    // Zones of one priority mix by their weights, in any order; a higher priority covers them.
    void TestMoodZoneMixing()
    {
        const float origin[3] = {};
        struct Block { float Intensity; int32_t Curve; int32_t On; int32_t Steps; } base = { 1.0f, 0, 0, 0 };
        const MoodSettingInfo settings[] = {
            { "Intensity", XG_RenderSettingFloat, 0 },
            { "Curve", XG_RenderSettingInt, 4, 0.0f, 3.0f, true },
            { "On", XG_RenderSettingBool, 8 },
            { "Steps", XG_RenderSettingInt, 12 },
        };
        std::vector<MoodOverrides> moods(3);
        for (size_t i = 0; i < moods.size(); ++i)
            moods[i].Id = i + 1;
        moods[0].Overrides = { { "game.Look", "Intensity", { 5.0f } }, { "game.Look", "Curve", { 1.0f } }, { "game.Look", "On", { 1.0f } }, { "game.Look", "Steps", { 10.0f } } };
        moods[1].Overrides = { { "game.Look", "Intensity", { 9.0f } }, { "game.Look", "Curve", { 2.0f } }, { "game.Look", "Steps", { 20.0f } } };
        moods[2].Overrides = { { "game.Look", "Intensity", { -1.0f } } };
        const auto global = [](uint64_t mood, float weight, int32_t priority = 0) { return MakeMoodZone(mood, MoodZoneShape::Global, priority, weight, 0.0f, 0.0f, 0.0f); };
        const auto blend = [&](std::vector<SceneMoodZone> zones) {
            SortMoodZones(zones);
            Block block = base;
            BlendMoodSettings("game.Look", settings, 4, reinterpret_cast<uint8_t*>(&block), sizeof(block), origin, zones, moods);
            return block;
        };
        Block mixed = blend({ global(1, 0.5f), global(2, 0.25f) });
        const float average = (5.0f * 0.5f + 9.0f * 0.25f) / 0.75f;
        XG_CHECK(Near(mixed.Intensity, 1.0f + (average - 1.0f) * 0.625f));
        XG_CHECK(mixed.Curve == 1 && mixed.On == 1 && mixed.Steps == 8);
        const Block swapped = blend({ global(2, 0.25f), global(1, 0.5f) });
        XG_CHECK(Near(mixed.Intensity, swapped.Intensity) && swapped.Curve == 1 && swapped.Steps == 8);
        XG_CHECK(Near(blend({ global(1, 1.0f), global(2, 1.0f) }).Intensity, 7.0f) && blend({ global(1, 1.0f), global(2, 1.0f) }).Steps == 15);
        XG_CHECK(blend({ global(1, 0.3f), global(2, 0.3f) }).Curve == 1 && blend({ global(1, 0.2f), global(2, 0.3f) }).Curve == 0);
        XG_CHECK(blend({ global(1, 0.3f), global(2, 0.4f) }).Curve == 2 && blend({ global(1, 0.4f), global(2, 1.0f) }).On == 0);
        XG_CHECK(blend({ global(1, 1.0f), global(2, 1.0f), global(3, 1.0f, 1) }).Intensity == -1.0f);
        XG_CHECK(blend({ global(1, 1.0f), global(2, 1.0f), global(3, 1.0f, 1) }).Steps == 15);
        std::vector<SceneMoodZone> zones = { global(1, 0.4f), global(2, 0.6f) };
        XG_CHECK(FindMoodAt("game.Look", "Intensity", origin, zones, moods) == 2 && FindMoodAt("game.Look", "On", origin, zones, moods) == 1);
        zones.push_back(global(3, 0.1f, 1));
        XG_CHECK(FindMoodAt("game.Look", "Intensity", origin, zones, moods) == 3 && FindMoodAt("game.Look", "Curve", origin, zones, moods) == 2);
    }

    // Wet and Decay go together through the same layers and weights as the visuals.
    void TestMoodReverb()
    {
        const float origin[3] = {};
        const auto entry = [](MoodLayer layer, float weight, int32_t priority, bool set, float wet = 0.0f, float decay = 1.0f) {
            MoodEntry made;
            made.Zone.Shape = MoodZoneShape::Global;
            made.Zone.Layer = layer;
            made.Zone.Weight = weight;
            made.Zone.Priority = priority;
            made.Reverb.Set = set;
            made.Reverb.Wet = wet;
            made.Reverb.Decay = decay;
            return made;
        };
        const auto at = [&](std::vector<MoodEntry> entries) {
            std::stable_sort(entries.begin(), entries.end(), [](const MoodEntry& a, const MoodEntry& b) { return MoodZoneBefore(a.Zone, b.Zone); });
            ResolvedReverb result = ResolveReverb(entries, origin);
            result.Top = result.Top ? &entries.front() : nullptr;
            return result;
        };
        ResolvedReverb heard = at({});
        XG_CHECK(heard.Wet == 0.0f && !heard.Top);
        heard = at({ entry(MoodLayer::Zone, 1.0f, 0, false, 0.9f, 9.0f) });
        XG_CHECK(heard.Wet == 0.0f && !heard.Top);
        heard = at({ entry(MoodLayer::Zone, 1.0f, 0, false, 0.9f, 9.0f), entry(MoodLayer::Project, 1.0f, 0, true, 0.5f, 3.0f) });
        XG_CHECK(heard.Wet == 0.5f && heard.Decay == 3.0f && heard.Top);
        heard = at({ entry(MoodLayer::Zone, 0.25f, 0, true, 0.8f, 2.0f) });
        XG_CHECK(Near(heard.Wet, 0.2f) && Near(heard.Decay, 2.0f));
        heard = at({ entry(MoodLayer::Project, 1.0f, 0, true, 0.8f, 2.0f), entry(MoodLayer::Zone, 0.5f, 0, true, 0.0f, 9.0f) });
        XG_CHECK(Near(heard.Wet, 0.4f) && Near(heard.Decay, 2.0f));
        heard = at({ entry(MoodLayer::Project, 1.0f, 0, true, 0.8f, 2.0f), entry(MoodLayer::Zone, 0.5f, 0, true, 0.4f, 4.0f) });
        XG_CHECK(Near(heard.Wet, 0.6f) && Near(heard.Decay, 3.0f));

        const std::vector<MoodEntry> mixed = { entry(MoodLayer::Zone, 0.5f, 0, true, 0.2f, 1.0f), entry(MoodLayer::Zone, 0.5f, 0, true, 0.6f, 3.0f) };
        heard = at(mixed);
        const ResolvedReverb swapped = at({ mixed[1], mixed[0] });
        XG_CHECK(Near(heard.Wet, 0.3f) && Near(heard.Decay, 2.0f) && Near(heard.Wet, swapped.Wet) && Near(heard.Decay, swapped.Decay));
        heard = at({ entry(MoodLayer::Zone, 1.0f, 0, true, 0.0f, 9.0f), entry(MoodLayer::Zone, 1.0f, 0, true, 0.6f, 3.0f) });
        XG_CHECK(Near(heard.Wet, 0.3f) && Near(heard.Decay, 3.0f));
        heard = at({ entry(MoodLayer::Zone, 1.0f, 5, true, 0.1f, 0.3f), entry(MoodLayer::Zone, 1.0f, 0, true, 0.6f, 3.0f) });
        XG_CHECK(Near(heard.Wet, 0.1f) && Near(heard.Decay, 0.3f));
        heard = at({ entry(MoodLayer::Script, 0.5f, 0, true, 1.0f, 5.0f), entry(MoodLayer::Zone, 1.0f, 99, true, 0.5f, 3.0f) });
        XG_CHECK(Near(heard.Wet, 0.75f) && Near(heard.Decay, 4.0f));

        heard = at({ entry(MoodLayer::Project, 1.0f, 0, true, 0.2f, 1.0f), entry(MoodLayer::Scene, 1.0f, 0, true, 0.8f, 3.0f), entry(MoodLayer::Scene, 0.5f, 0, false) });
        XG_CHECK(Near(heard.Wet, 0.5f) && Near(heard.Decay, 2.0f));
        heard = at({ entry(MoodLayer::Scene, 1.0f, 0, true, 0.8f, 3.0f), entry(MoodLayer::Scene, 1.0f, 0, false) });
        XG_CHECK(heard.Wet == 0.0f && !heard.Top);

        MoodReverb read;
        XG_CHECK(!read.Read("xg.Environment", "Wet", 1.0f) && !read.Set);
        XG_CHECK(read.Read(ReverbSectionId, "Other", 1.0f) && !read.Set);
        XG_CHECK(read.Read(ReverbSectionId, "Decay", 50.0f) && read.Set && read.Decay == 20.0f && read.Wet == 0.4f);
    }

    // Which loaded scene is in use, and the fades between scenes and of pushed moods.
    void TestMoodStack()
    {
        const auto guid = [](uint64_t lo) { return ResourceGUID{ 0, lo }; };
        const auto scene = [&](uint32_t id, uint64_t mood, SceneBehavior behavior = SceneBehavior::Override, int32_t priority = 0, float duration = 2.0f) {
            SceneRenderSettings settings = {};
            settings.Id = id;
            settings.Mood = guid(mood);
            settings.Behavior = behavior;
            settings.Priority = priority;
            settings.BlendDuration = duration;
            return settings;
        };
        const auto used = [](const MoodStack& stack) { return stack.InUse() ? stack.InUse()->Id : 0u; };
        const auto always = [](const ResourceGUID&) { return true; };
        constexpr SceneBehavior Retain = SceneBehavior::RetainCurrent;

        MoodStack stack;
        XG_CHECK(stack.ReserveSceneId() == 1 && stack.ReserveSceneId() == 2);
        XG_CHECK(used(stack) == 0 && stack.Looks().size() == 1);
        stack.AddScene(1, scene(10, 1));
        XG_CHECK(used(stack) == 10 && stack.Looks().size() == 1 && stack.Looks()[0].Mood.Lo == 1 && stack.Looks()[0].Weight == 1.0f);
        stack.AddScene(1, scene(12, 2));
        XG_CHECK(used(stack) == 12 && stack.Looks().size() == 2 && stack.Looks()[1].Weight == 0.0f);
        stack.Update(0.5f, always);
        XG_CHECK(Near(stack.Looks()[1].Weight, 0.25f));
        stack.AddScene(1, scene(11, 3));
        XG_CHECK(used(stack) == 12 && stack.Looks().size() == 2);
        stack.Update(5.0f, always);
        XG_CHECK(stack.Looks().size() == 1 && stack.Looks()[0].Mood.Lo == 2 && stack.Looks()[0].Weight == 1.0f);
        XG_CHECK(!stack.RemoveScene(2, 12) && stack.RemoveScene(1, 12) && used(stack) == 11);
        stack.Update(1.0f, always);
        XG_CHECK(stack.Looks().size() == 2 && Near(stack.Looks()[1].Weight, 0.5f));
        stack.AddScene(2, scene(13, 4, SceneBehavior::Override, 0, 4.0f));
        XG_CHECK(stack.Looks().size() == 3);
        stack.Update(1.0f, always);
        XG_CHECK(stack.Looks().size() == 2 && Near(stack.Looks()[1].Weight, 0.25f) && stack.Looks()[0].Mood.Lo == 3);
        stack.Clear(2);
        XG_CHECK(used(stack) == 11 && stack.Looks().size() == 1 && stack.Looks()[0].Weight == 1.0f && stack.Looks()[0].Mood.Lo == 3);

        MoodStack rules;
        rules.AddScene(1, scene(1, 1, Retain, 5));
        XG_CHECK(used(rules) == 1);
        rules.AddScene(1, scene(2, 2, Retain, 5));
        XG_CHECK(used(rules) == 1);
        rules.AddScene(1, scene(3, 3, SceneBehavior::Override, -9));
        XG_CHECK(used(rules) == 3);
        rules.AddScene(1, scene(4, 4, SceneBehavior::Override, -10));
        XG_CHECK(used(rules) == 3);
        rules.AddScene(1, scene(5, 0));
        XG_CHECK(used(rules) == 3);
        XG_CHECK(rules.RemoveScene(1, 3) && used(rules) == 4 && rules.RemoveScene(1, 4) && used(rules) == 1 && rules.RemoveScene(1, 1) && used(rules) == 2);
        rules.Update(100.0f, always);
        const SceneRenderSettings edited = scene(2, 7, Retain, 5);
        rules.SetScenes(1, &edited, 1);
        XG_CHECK(rules.Looks().size() == 1 && rules.Looks()[0].Mood.Lo == 7);
        const SceneRenderSettings replaced = scene(20, 8);
        rules.SetScenes(1, &replaced, 1);
        XG_CHECK(used(rules) == 20 && rules.Looks().size() == 1 && rules.Looks()[0].Mood.Lo == 8);
        SceneRenderSettings pair[] = { scene(20, 8), scene(21, 9) };
        rules.SetScenes(1, pair, 2);
        XG_CHECK(used(rules) == 21 && rules.Looks().size() == 2);
        rules.Update(100.0f, always);
        pair[0].Priority = 1;
        rules.SetScenes(1, pair, 2);
        XG_CHECK(used(rules) == 20 && rules.Looks().size() == 1);
        rules.SetScenes(1, nullptr, 0);
        rules.Update(1.0f, always);
        XG_CHECK(used(rules) == 0 && rules.Looks().size() == 2 && Near(rules.Looks()[1].Weight, 0.5f) && rules.Looks()[1].Mood.Lo == 0);

        MoodStack plain;
        plain.AddScene(1, scene(1, 0));
        plain.AddScene(1, scene(2, 5));
        plain.Update(0.5f, [](const ResourceGUID&) { return false; });
        XG_CHECK(plain.Looks().size() == 2 && plain.Looks()[1].Weight == 0.0f);
        plain.Update(0.5f, always);
        XG_CHECK(Near(plain.Looks()[1].Weight, 0.25f));

        const uint64_t storm = plain.Push(1, guid(30), 0, 2.0f);
        const uint64_t flash = plain.Push(1, {}, 77, 0.0f);
        XG_CHECK(storm != 0 && plain.WeightOf(storm) == 0.0f && plain.WeightOf(flash) == 1.0f && plain.IsPushed(77));
        plain.Update(1.0f, always);
        XG_CHECK(Near(plain.WeightOf(storm), 0.5f) && plain.PushedMoods()[0].Id == storm);
        XG_CHECK(plain.Pop(storm, 1.0f) && plain.Pop(flash, 0.0f) && !plain.IsPushed(77) && !plain.Pop(flash, 0.0f));
        plain.Update(0.5f, always);
        XG_CHECK(Near(plain.WeightOf(storm), 0.25f));
        plain.Update(0.5f, always);
        XG_CHECK(plain.WeightOf(storm) < 0.0f && plain.PushedMoods().empty());
        plain.Push(1, guid(30), 0, 0.0f);
        plain.Push(2, guid(31), 0, 0.0f);
        plain.Clear(1);
        XG_CHECK(plain.PushedMoods().size() == 1 && plain.PushedMoods()[0].Asset.Lo == 31);
    }

    // Scene looks are whole: a value the next scene doesn't set fades back to the project's.
    void TestSceneFade()
    {
        const float origin[3] = {};
        std::vector<MoodOverrides> moods(4);
        for (size_t i = 0; i < moods.size(); ++i)
            moods[i].Id = i + 1;
        moods[0].Overrides = { { EnvironmentSectionId, "Exposure", { 2.0f } } };
        moods[1].Overrides = { { EnvironmentSectionId, "Exposure", { 4.0f } }, { EnvironmentSectionId, "Fog", { 1.0f } } };
        moods[2].Overrides = { { EnvironmentSectionId, "FogStart", { 50.0f } } };
        moods[3].Overrides = { { EnvironmentSectionId, "Exposure", { 8.0f } } };
        const auto layered = [](uint64_t mood, MoodLayer layer, float weight) {
            SceneMoodZone zone = MakeMoodZone(mood, MoodZoneShape::Global, 0, weight, 0.0f, 0.0f, 0.0f);
            zone.Layer = layer;
            return zone;
        };
        const auto look = [&](float to, float script = 0.0f) {
            return ResolveViewEnvironment({}, origin, { layered(1, MoodLayer::Project, 1.0f), layered(2, MoodLayer::Scene, 1.0f), layered(3, MoodLayer::Scene, to),
                layered(4, MoodLayer::Script, script) }, moods).Values;
        };
        XG_CHECK(look(0.0f).Exposure == 4.0f && look(0.0f).FogStart == 10.0f && look(0.0f).Flags == SceneEnvironmentFlags::Fog);
        XG_CHECK(Near(look(0.25f).Exposure, 3.5f) && Near(look(0.25f).FogStart, 20.0f) && look(0.25f).Flags == SceneEnvironmentFlags::Fog);
        XG_CHECK(Near(look(0.5f).Exposure, 3.0f) && look(0.5f).Flags == SceneEnvironmentFlags::None);
        XG_CHECK(Near(look(1.0f).Exposure, 2.0f) && Near(look(1.0f).FogStart, 50.0f));
        XG_CHECK(Near(look(1.0f, 0.5f).Exposure, 5.0f));
        const std::vector<SceneMoodZone> leaving = { layered(1, MoodLayer::Project, 1.0f), layered(2, MoodLayer::Scene, 1.0f), layered(0, MoodLayer::Scene, 0.5f) };
        XG_CHECK(Near(ResolveViewEnvironment({}, origin, leaving, moods).Values.Exposure, 3.0f));
        XG_CHECK(FindMoodAt(EnvironmentSectionId, "Exposure", origin, leaving, moods) == 2);
        XG_CHECK(FindMoodAt(EnvironmentSectionId, "Exposure", origin, { layered(1, MoodLayer::Project, 1.0f), layered(2, MoodLayer::Scene, 1.0f), layered(0, MoodLayer::Scene, 1.0f) }, moods) == 1);
    }

    // What a view's environment comes from: the scene's own or the engine's defaults, the pipeline's Tonemap, and the moods.
    void TestViewEnvironment()
    {
        const float origin[3] = {};
        const auto override = [](const char* section, const char* setting, float x, float y = 0.0f, float z = 0.0f, float w = 0.0f) {
            return MoodOverride{ section, setting, { x, y, z, w } };
        };
        const auto layered = [](uint64_t mood, MoodLayer layer, float weight, int32_t priority = 0) {
            SceneMoodZone zone = MakeMoodZone(mood, MoodZoneShape::Global, priority, weight, 0.0f, 0.0f, 0.0f);
            zone.Layer = layer;
            return zone;
        };
        std::vector<MoodOverrides> moods(4);
        for (size_t i = 0; i < moods.size(); ++i)
            moods[i].Id = i + 1;
        moods[0].Overrides = { override(EnvironmentSectionId, "Exposure", 2.0f), override(OutputSectionId, "Tonemap", 1.0f) };
        moods[1].Overrides = { override(EnvironmentSectionId, "Exposure", 4.0f), override(EnvironmentSectionId, "Fog", 1.0f), override(EnvironmentSectionId, "FogStart", 30.0f) };
        moods[2].Overrides = { override(EnvironmentSectionId, "AmbientIntensity", 0.5f), override(EnvironmentSectionId, "SkyColor", 1.0f, 0.0f, 0.0f, 1.0f) };
        moods[3].Overrides = { override(EnvironmentSectionId, "Ambient", 1.0f, 0.5f, 0.0f, 1.0f) };

        ViewEnvironmentInput input;
        input.ClearColor[2] = 0.4f;
        ViewEnvironment plain = ResolveViewEnvironment(input, origin, {}, moods);
        XG_CHECK(!plain.Lit && !plain.HasAmbient && plain.Values.Exposure == 1.0f && plain.Values.Tonemap == TonemapCurve::Neutral);
        XG_CHECK(plain.Values.SkyColor[2] == 0.4f && plain.Values.Flags == SceneEnvironmentFlags::None);
        input.Tonemap = 2;
        XG_CHECK(ResolveViewEnvironment(input, origin, {}, moods).Values.Tonemap == TonemapCurve::Reinhard);

        std::vector<SceneMoodZone> zones = { layered(2, MoodLayer::Zone, 0.25f, -5), layered(1, MoodLayer::Project, 1.0f, 9) };
        SortMoodZones(zones);
        XG_CHECK(zones[0].Mood == 1 && zones[1].Mood == 2);
        ViewEnvironment view = ResolveViewEnvironment(input, origin, zones, moods);
        XG_CHECK(Near(view.Values.Exposure, 2.5f) && view.Values.Tonemap == TonemapCurve::ACES);
        XG_CHECK(!view.Lit && view.Values.Flags == SceneEnvironmentFlags::None && Near(view.Values.FogStart, 15.0f));
        XG_CHECK(ResolveViewEnvironment(input, nullptr, zones, moods).Values.Exposure == 1.0f);
        zones[1].Weight = 0.5f;
        view = ResolveViewEnvironment(input, origin, zones, moods);
        XG_CHECK(view.Lit && !view.HasAmbient && view.Values.Flags == SceneEnvironmentFlags::Fog);

        XG_CHECK(FindMoodAt(EnvironmentSectionId, "Exposure", origin, zones, moods) == 2);
        XG_CHECK(FindMoodAt(OutputSectionId, "Tonemap", origin, zones, moods) == 1);
        XG_CHECK(FindMoodAt(OutputSectionId, "Tonemap", origin, zones, moods, MoodLayer::Scene) == 0);
        XG_CHECK(FindMoodAt(EnvironmentSectionId, "SkyColor", origin, zones, moods) == 0);

        SceneEnvironment scene = {};
        scene.Size = sizeof(scene);
        scene.Exposure = 3.0f;
        scene.Tonemap = TonemapCurve::None;
        scene.AmbientColor[0] = 0.8f;
        scene.AmbientIntensity = 0.25f;
        scene.Ambient[0] = 0.2f;
        input.Scene = &scene;
        input.Tonemap = -1;
        zones = { layered(1, MoodLayer::Project, 1.0f) };
        view = ResolveViewEnvironment(input, origin, zones, moods);
        XG_CHECK(view.Lit && view.HasAmbient && Near(view.Values.Exposure, 3.0f) && view.Values.Tonemap == TonemapCurve::None && Near(view.Values.Ambient[0], 0.2f));
        input.Tonemap = 2;
        XG_CHECK(ResolveViewEnvironment(input, origin, zones, moods).Values.Tonemap == TonemapCurve::Reinhard);
        zones.push_back(layered(1, MoodLayer::Scene, 1.0f));
        zones.push_back(layered(3, MoodLayer::Zone, 1.0f));
        view = ResolveViewEnvironment(input, origin, zones, moods);
        XG_CHECK(Near(view.Values.Exposure, 2.0f) && view.Values.Tonemap == TonemapCurve::ACES && Near(view.Values.Ambient[0], 0.4f) && view.Values.SkyColor[0] == 1.0f);

        input = {};
        zones = { layered(4, MoodLayer::Scene, 0.5f) };
        view = ResolveViewEnvironment(input, origin, zones, moods);
        XG_CHECK(view.HasAmbient && Near(view.Values.Ambient[0], 0.55f) && Near(view.Values.Ambient[2], 0.05f));
        input.AmbientLights = true;
        view = ResolveViewEnvironment(input, origin, zones, moods);
        XG_CHECK(Near(view.Values.Ambient[0], 0.5f) && Near(view.Values.Ambient[2], 0.0f));
    }

    struct CountedBase
    {
        static inline int _alive = 0;
        int RefCount = 1;
        CountedBase() { ++_alive; }
        virtual ~CountedBase() { --_alive; }
        void AddRef() { ++RefCount; }
        void Release() { if (--RefCount == 0) delete this; }
    };

    struct CountedDerived final : CountedBase
    {
        int Value;
        explicit CountedDerived(int value) : Value(value) {}
    };

    // A view that keeps its picture has to notice every change of what it shows. Another world's changes don't matter until
    // the view shows it.
    void TestViewFingerprint()
    {
        RenderResources resources;
        resources.Worlds.resize(2);
        for (RenderWorld& world : resources.Worlds)
        {
            world.Alive = true;
            world.Draws.push_back(SceneDraw{});
            world.Lights.push_back(SceneLight{});
            world.HasEnvironment = true;
        }
        resources.Cameras.push_back(SceneCamera{});
        RenderViewState view;
        view.Width = 640;
        view.Height = 360;
        uint64_t last = ViewFingerprint(view, resources, 1);
        XG_CHECK(ViewFingerprint(view, resources, 1) == last);
        RenderViewState copy = view;
        XG_CHECK(ViewFingerprint(copy, resources, 1) == last);

        auto changed = [&](uint64_t version = 1) {
            const uint64_t next = ViewFingerprint(view, resources, version);
            const bool differs = next != last;
            last = next;
            return differs;
        };
        view.Camera.Eye.y += 0.001f;
        XG_CHECK(changed());
        view.Camera.FovY += 0.1f;
        XG_CHECK(changed());
        view.OrthographicSize = 4.0f;
        XG_CHECK(changed());
        view.Width = 641;
        XG_CHECK(changed());
        view.Flags = RenderViewFlags::HideEditorHidden;
        XG_CHECK(changed());
        view.MaterialChanges.Version = resources.NextDrawVersion();
        XG_CHECK(changed());
        view.Draws.push_back(RenderViewDraw{});
        XG_CHECK(changed());
        RenderWorld& world = resources.Worlds[0];
        world.Changes.Version = resources.NextDrawVersion();
        XG_CHECK(changed());
        world.Lights[0].Color[0] = 2.0f;
        XG_CHECK(changed());
        world.Lights.clear();
        XG_CHECK(changed());
        world.Environment.ShadowResolution = 1024;
        XG_CHECK(changed());
        world.HasEnvironment = false;
        XG_CHECK(changed());
        resources.Cameras[0].Eye[1] = 3.0f;
        XG_CHECK(changed());
        resources.DebugLines.push_back(DebugLine{});
        XG_CHECK(changed());
        resources.ClearColor[2] = 0.9f;
        XG_CHECK(changed());
        XG_CHECK(changed(2));
        resources.Worlds[1].Changes.Version = resources.NextDrawVersion();
        XG_CHECK(!changed(2));
        view.World = 1;
        XG_CHECK(changed(2));
        resources.Worlds[1].Changes.Version = resources.NextDrawVersion();
        XG_CHECK(changed(2));
    }

    void TestPointers()
    {
        CountedBase::_alive = 0;
        {
            xgUniquePtr<CountedDerived> derived = xgMakeUnique<CountedDerived>(7);
            XG_CHECK(derived && derived->Value == 7 && CountedBase::_alive == 1);
            xgUniquePtr<CountedBase> base = std::move(derived);
            XG_CHECK(!derived && derived == nullptr && base != nullptr && CountedBase::_alive == 1);
            static_assert(sizeof(xgUniquePtr<CountedBase>) == sizeof(void*));
            CountedBase* raw = base.release();
            XG_CHECK(!base && CountedBase::_alive == 1);
            base.reset(raw);
            base.reset(new CountedDerived(2));
            XG_CHECK(CountedBase::_alive == 1);
            base = nullptr;
            XG_CHECK(CountedBase::_alive == 0);

            std::vector<xgUniquePtr<CountedBase>> list;
            for (int i = 0; i < 4; ++i)
                list.push_back(xgMakeUnique<CountedDerived>(i));
            XG_CHECK(CountedBase::_alive == 4);
            list.clear();
            XG_CHECK(CountedBase::_alive == 0);

            xgUniquePtr<int[]> array = xgMakeUnique<int[]>(3);
            XG_CHECK(array[0] == 0 && array[2] == 0);
        }
        {
            xgSharedPtr<CountedDerived> a = xgMakeShared<CountedDerived>(5);
            XG_CHECK(a.use_count() == 1 && CountedBase::_alive == 1);
            xgSharedPtr<CountedBase> b = a;
            XG_CHECK(a.use_count() == 2 && b->RefCount == 1);
            xgWeakPtr<CountedBase> weak = b;
            XG_CHECK(!weak.expired() && weak.lock() == a);
            a.reset();
            XG_CHECK(CountedBase::_alive == 1 && !weak.expired());
            b = nullptr;
            XG_CHECK(CountedBase::_alive == 0 && weak.expired() && !weak.lock());

            xgSharedPtr<CountedBase> fromUnique = xgUniquePtr<CountedBase>(new CountedDerived(1));
            XG_CHECK(fromUnique.use_count() == 1 && CountedBase::_alive == 1);
            xgSharedPtr<CountedDerived> cast = xgDynamicPointerCast<CountedDerived>(fromUnique);
            XG_CHECK(cast && cast->Value == 1 && fromUnique.use_count() == 2);
            xgSharedPtr<CountedBase> none = cast ? xgSharedPtr<CountedBase>(cast) : nullptr;
            XG_CHECK(none.use_count() == 3);
            cast.reset();
            none.reset();
            fromUnique.reset();
            XG_CHECK(CountedBase::_alive == 0);

            int deleted = 0;
            {
                xgSharedPtr<int> custom(new int(3), [&deleted](int* p) { ++deleted; delete p; });
                xgSharedPtr<int> copy = custom;
            }
            XG_CHECK(deleted == 1);
        }
        {
            CountedDerived* object = new CountedDerived(9);
            xgRefPtr<CountedBase> adopted = xgRefPtr<CountedBase>::Adopt(object);
            XG_CHECK(object->RefCount == 1);
            xgRefPtr<CountedBase> retained = xgRefPtr<CountedBase>::Retain(object);
            XG_CHECK(object->RefCount == 2);
            xgRefPtr<CountedBase> copy = retained;
            XG_CHECK(object->RefCount == 3);
            copy = adopted;
            XG_CHECK(object->RefCount == 3);
            adopted.reset();
            retained.reset();
            copy.reset();
            XG_CHECK(CountedBase::_alive == 0);
        }
    }

    int _handleDestroyed = 0;
    void DestroyCounted(void* p) { ++_handleDestroyed; delete static_cast<CountedBase*>(p); }
    void AddRefCounted(void* p) { static_cast<CountedBase*>(p)->AddRef(); }
    void ReleaseCounted(void* p) { static_cast<CountedBase*>(p)->Release(); }

    CountedBase* _weakTarget = nullptr;
    xgRefHandle LockCounted(void*)
    {
        if (!_weakTarget)
            return XG_EMPTY_REF_HANDLE();
        _weakTarget->AddRef();
        return xgRefHandle{ _weakTarget, &AddRefCounted, &ReleaseCounted };
    }

    void TestHandles()
    {
        CountedBase::_alive = 0;
        _handleDestroyed = 0;
        {
            xgUnique<CountedBase> unique(xgUniqueHandle{ new CountedDerived(1), &DestroyCounted });
            xgUnique<CountedBase> moved = std::move(unique);
            XG_CHECK(!unique && moved && CountedBase::_alive == 1);
            xgUniqueHandle released = moved.release();
            XG_CHECK(!moved && _handleDestroyed == 0);
            moved.reset(released);
            moved.reset();
            moved.reset();
            XG_CHECK(_handleDestroyed == 1 && CountedBase::_alive == 0);
        }
        {
            CountedDerived* object = new CountedDerived(2);
            xgRefHandle handle{ object, &AddRefCounted, &ReleaseCounted };
            xgRef<CountedBase> adopted = xgRef<CountedBase>::Adopt(handle);
            XG_CHECK(object->RefCount == 1);
            xgRef<CountedBase> retained = xgRef<CountedBase>::Retain(handle);
            XG_CHECK(object->RefCount == 2);
            xgRef<CountedBase> copy;
            copy = retained;
            copy = copy;
            XG_CHECK(object->RefCount == 3);

            _weakTarget = object;
            xgWeak<CountedBase> weak(xgWeakHandle{ object, &LockCounted });
            XG_CHECK(!weak.expired() && object->RefCount == 3);
            {
                xgRef<CountedBase> locked = weak.lock();
                XG_CHECK(locked && object->RefCount == 4);
            }
            XG_CHECK(object->RefCount == 3);
            adopted.reset();
            retained.reset();
            copy.reset();
            _weakTarget = nullptr;
            XG_CHECK(CountedBase::_alive == 0 && weak.expired());
        }
    }
}

int main()
{
    TestPointers();
    TestHandles();
    TestEditorSchedule();
    TestCulling();
    TestErrors();
    TestBuffersAndCopies();
    TestStorageBuffers();
    TestHashAndReuse();
    TestExecutor();
    TestTransientReuse();
    TestAliasingPlan();
    TestAliasedExecutor();
    TestCompileCache();
    TestHistoryStore();
    TestReadbackStore();
    TestStageCut();
    TestCommandStream();
    TestParallelRecording();
    TestPipelineVariants();
    TestFrameTiming();
    TestComputePasses();
    TestPipeline();
    TestBlackboard();
    TestCheckpoint();
    TestDrawSort();
    TestInstanceBatches();
    TestGpuScene();
    TestInstanceBins();
    TestChangedInstances();
    TestCullPlanes();
    TestCullBuffers();
    TestShadowTiles();
    TestSunCascades();
    TestCasterChanges();
    TestPackMeshlets();
    TestDepthPyramid();
    TestMoodZones();
    TestMoodZoneMixing();
    TestMoodReverb();
    TestMoodStack();
    TestSceneFade();
    TestViewEnvironment();
    TestViewFingerprint();
    std::printf("xgRenderGraphVerify: %d checks, %d failures\n", _checks, _failures);
    return _failures == 0 ? 0 : 1;
}
