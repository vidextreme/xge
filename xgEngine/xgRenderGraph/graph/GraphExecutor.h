// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// Runs a compiled RenderGraph through the RHI: gives transient textures memory, records the planned barriers, and
// merges consecutive raster passes on the same attachments into one render pass. Outside resource uploads, this is the
// only code that records barriers.
//
// Transient memory comes one of two ways. With aliasing (SetAliasing, when the device has placed textures), each
// compiled graph gets a layout (TransientAliasing) cached by its structure hash: textures whose lifetimes don't overlap
// share memory in heaps the executor owns (one per memory type, grown when a layout needs more, shrunk when they stay
// far larger than needed), and the placed textures are kept across frames. Without it, a pool keyed by description
// reuses a texture within the frame once its last pass is done, and across frames.
//
// Execute prepares on the calling thread (transient textures, barriers in physical terms, render pass descriptions),
// then records. With parallel recording (SetParallel), consecutive passes are split into chunks at render pass
// boundaries, each recorded into its own command list; job workers and the calling thread take chunks until none are
// left. Main-thread passes (Pass::MainThread) are encoded into CommandStreams on the calling thread first, and their
// chunks replay them. Pass executes that run on workers may only read shared state and record commands.
#pragma once
#include "graph/CommandStream.h"
#include "graph/RenderGraph.h"
#include "graph/TransientAliasing.h"
#include "xgJobs.h"
#include <vector>

namespace xg::rg {

    struct ExecuteStats
    {
        uint32_t Passes = 0;
        uint32_t RenderPasses = 0;
        uint32_t Barriers = 0;
        uint32_t TransientsCreated = 0;
        // Aliasing: transients placed in heaps, the bytes they'd take one by one and the bytes their layout takes.
        uint32_t TransientsPlaced = 0;
        uint64_t TransientBytes = 0;
        uint64_t PlacedBytes = 0;
        // The graph's layout came from the cache (false: built this time).
        bool LayoutCached = false;
        // Recording: the command lists the passes went into, the threads that recorded them, main-thread passes
        // encoded for replay, and the time Execute took on the calling thread.
        uint32_t Chunks = 0;
        uint32_t Threads = 0;
        uint32_t EncodedPasses = 0;
        double RecordMs = 0.0;
    };

    // How the executor splits a graph into chunks: up to MaxChunks lists of at least MinPasses passes each. Forced
    // (testing) splits into that many chunks whenever the boundaries allow, even without workers.
    struct ParallelSettings
    {
        JobSystem* Jobs = nullptr;
        uint32_t MaxChunks = 8;
        uint32_t MinPasses = 6;
        uint32_t Forced = 0;
    };

    class GraphExecutor
    {
    public:
        explicit GraphExecutor(rhi::Device& device) : _device(device) {}
        ~GraphExecutor();
        GraphExecutor(const GraphExecutor&) = delete;
        GraphExecutor& operator=(const GraphExecutor&) = delete;

        // The graph must have compiled. Records every live pass into commands.
        bool Execute(const RenderGraph& graph, rhi::CommandList& commands);
        // The same with parallel recording: lists gets every list to submit, in order. commands records the first
        // chunk; the others come from Device::BeginCommands.
        bool Execute(const RenderGraph& graph, rhi::CommandList& commands, std::vector<rhi::CommandList*>& lists);
        // Ages the pool: transients unused for a while are destroyed.
        void EndFrame();
        void Clear();

        // Off by default. Changing it releases every transient.
        void SetAliasing(bool enabled);
        bool Aliasing() const { return _aliasing; }

        // Off by default (no Jobs and nothing Forced).
        void SetParallel(const ParallelSettings& settings) { _parallel = settings; }
        const ParallelSettings& Parallel() const { return _parallel; }
        // The pass ranges (compiled order indices, end exclusive) of the last Execute's chunks.
        const std::vector<std::pair<uint32_t, uint32_t>>& LastChunks() const { return _chunks; }

        const ExecuteStats& LastStats() const { return _stats; }
        uint32_t PoolSize() const { return static_cast<uint32_t>(_pool.size()); }
        uint32_t PlacedCount() const { return static_cast<uint32_t>(_placed.size()); }
        uint32_t HeapCount() const { return static_cast<uint32_t>(_heaps.size()); }
        uint64_t HeapBytes() const;
        uint32_t LayoutCount() const { return static_cast<uint32_t>(_layouts.size()); }
        uint64_t LayoutHits() const { return _layoutHits; }
        uint64_t LayoutMisses() const { return _layoutMisses; }

        // The last Execute, indexed like the compiled Order: the timestamp slot written before each pass plus one after
        // the last (empty without Capabilities::Timestamps), for Device::FrameIndex LastTimestampFrame, and the barriers
        // recorded before each pass.
        const std::vector<uint32_t>& LastTimestamps() const { return _timestamps; }
        uint64_t LastTimestampFrame() const { return _timestampFrame; }
        const std::vector<uint32_t>& LastBarriers() const { return _barriers; }
        // Indexed like the last graph's textures: placed in an aliasing heap.
        const std::vector<bool>& LastPlaced() const { return _placedTextures; }
        // The memory a transient texture takes on its own (0 when the device can't tell).
        uint64_t TextureBytes(const TextureResource& texture);

    private:
        struct PoolEntry
        {
            uint32_t Width = 0;
            uint32_t Height = 0;
            rhi::Format Format = rhi::Format::Unknown;
            rhi::Format TargetFormat = rhi::Format::Unknown;
            uint32_t MipCount = 1;
            rhi::TextureUsage Usage = rhi::TextureUsage::None;
            rhi::TextureHandle Texture;
            rhi::TextureState State = rhi::TextureState::Undefined;
            uint64_t LastFrame = 0;
            bool InUse = false;
        };

        struct Heap
        {
            rhi::HeapHandle Handle;
            uint32_t TypeBits = 0;
            uint64_t Size = 0;
            // The most a layout needed from it since the last shrink check.
            uint64_t Peak = 0;
        };

        struct Placed
        {
            PoolEntry Texture;
            rhi::HeapHandle Heap;
            uint64_t Offset = 0;
        };

        struct Requirement
        {
            PoolEntry Key;
            rhi::MemoryRequirements Memory;
            bool Valid = false;
        };

        // One compiled graph's placement: Resources[i] is the texture of request i.
        struct Layout
        {
            uint64_t Hash = 0;
            uint64_t LastFrame = 0;
            std::vector<uint32_t> Resources;
            AliasPlan Plan;
        };

        // A barrier in physical terms, recorded as planned.
        struct PlannedBarrier
        {
            enum class Kind : uint8_t { Texture = 0, Buffer, Alias };
            Kind Type = Kind::Texture;
            bool Discard = false;
            uint32_t Handle = 0;
            uint32_t Before = 0;
            uint32_t After = 0;
        };

        // A pass in compiled order: where its barriers are, whether it continues the previous pass's render pass,
        // its render pass and render area, and its encoded stream (UINT32_MAX for none).
        struct PlannedPass
        {
            uint32_t Pass = 0;
            uint32_t FirstBarrier = 0;
            uint32_t BarrierCount = 0;
            bool Merge = false;
            rhi::RenderPassDesc RenderPass;
            uint32_t Width = 0;
            uint32_t Height = 0;
            uint32_t Stream = UINT32_MAX;
        };

        struct RecordWork;

        bool Run(const RenderGraph& graph, rhi::CommandList& commands, std::vector<rhi::CommandList*>* lists);
        bool Prepare(const RenderGraph& graph);
        void PlanChunks(bool parallel);
        void Encode(const RenderGraph& graph);
        void RecordChunk(const RenderGraph& graph, uint32_t chunk, rhi::CommandList& commands);
        void RecordBarriers(rhi::CommandList& commands, uint32_t first, uint32_t count) const;
        static void RunRecordJob(void* user);
        uint32_t Acquire(const TextureResource& texture);
        const Requirement& RequirementOf(const TextureResource& texture);
        Layout* LayoutOf(const RenderGraph& graph, const std::vector<size_t>& blockEnd);
        bool PlaceTransients(const RenderGraph& graph, const std::vector<size_t>& blockEnd, std::vector<uint32_t>& placedIndex);
        uint32_t EnsureHeap(uint32_t typeBits, uint64_t size);
        void DestroyHeap(size_t index);
        uint32_t FindPlaced(const TextureResource& texture, rhi::HeapHandle heap, uint64_t offset);

        static constexpr uint64_t PoolKeepFrames = 120;
        static constexpr size_t MaxLayouts = 16;
        static constexpr uint64_t HeapGranularity = 1ull << 20;

        rhi::Device& _device;
        std::vector<PoolEntry> _pool;
        bool _aliasing = false;
        std::vector<Heap> _heaps;
        std::vector<Placed> _placed;
        std::vector<Requirement> _requirements;
        std::vector<Layout> _layouts;
        uint64_t _layoutHits = 0;
        uint64_t _layoutMisses = 0;
        uint64_t _frame = 0;
        ExecuteStats _stats;
        std::vector<uint32_t> _timestamps;
        uint64_t _timestampFrame = 0;
        std::vector<uint32_t> _barriers;
        std::vector<bool> _placedTextures;
        ParallelSettings _parallel;
        std::vector<rhi::TextureHandle> _physical;
        std::vector<PlannedPass> _plan;
        std::vector<PlannedBarrier> _plannedBarriers;
        uint32_t _afterFirst = 0;
        uint32_t _afterCount = 0;
        std::vector<CommandStream> _streams;
        std::vector<std::pair<uint32_t, uint32_t>> _chunks;
        std::vector<uint32_t> _chunkThreads;
        bool _timed = false;
    };

}
