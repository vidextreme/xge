// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// Runs a compiled RenderGraph through the RHI: places transient textures from a pool keyed by description (reused
// within the frame once a texture's last pass is done, and across frames), records the planned barriers, and merges
// consecutive raster passes on the same attachments into one render pass. Outside resource uploads, this is the only
// code that records barriers.
#pragma once
#include "graph/RenderGraph.h"
#include <vector>

namespace xg::rg {

    struct ExecuteStats
    {
        uint32_t Passes = 0;
        uint32_t RenderPasses = 0;
        uint32_t Barriers = 0;
        uint32_t TransientsCreated = 0;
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
        // Ages the pool: transients unused for a while are destroyed.
        void EndFrame();
        void Clear();

        const ExecuteStats& LastStats() const { return _stats; }
        uint32_t PoolSize() const { return static_cast<uint32_t>(_pool.size()); }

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

        uint32_t Acquire(const TextureResource& texture);

        static constexpr uint64_t PoolKeepFrames = 120;

        rhi::Device& _device;
        std::vector<PoolEntry> _pool;
        uint64_t _frame = 0;
        ExecuteStats _stats;
    };

}
