// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "graph/GraphExecutor.h"
#include <algorithm>
#include <atomic>
#include <chrono>
#include <functional>
#include <thread>

namespace xg::rg {

    namespace
    {
        class Context final : public PassContext
        {
        public:
            Context(rhi::Device& device, rhi::CommandList& commands, const RenderGraph& graph, const std::vector<rhi::TextureHandle>& textures)
                : _device(device), _commands(commands), _graph(graph), _textures(textures) {}

            rhi::CommandList& Commands() override { return _commands; }
            rhi::TextureHandle Texture(TextureRef texture) const override
            {
                return texture.Index < _textures.size() ? _textures[texture.Index] : rhi::TextureHandle{};
            }
            rhi::BufferHandle Buffer(BufferRef buffer) const override
            {
                return buffer.Index < _graph.BufferResources().size() ? _graph.BufferResources()[buffer.Index].Buffer : rhi::BufferHandle{};
            }
            uint32_t BindlessIndex(TextureRef texture) const override { return _device.BindlessIndex(Texture(texture)); }
            uint32_t StorageIndex(TextureRef texture) const override { return _device.StorageIndex(Texture(texture)); }
            uint32_t Width() const override { return _width; }
            uint32_t Height() const override { return _height; }

            uint32_t _width = 0;
            uint32_t _height = 0;

        private:
            rhi::Device& _device;
            rhi::CommandList& _commands;
            const RenderGraph& _graph;
            const std::vector<rhi::TextureHandle>& _textures;
        };

        bool SameAttachments(const Pass& a, const Pass& b)
        {
            auto attachments = [](const Pass& pass, uint32_t* colors, uint32_t& depth) {
                depth = UINT32_MAX;
                uint32_t count = 0;
                for (const TextureUse& use : pass.Textures)
                {
                    if (use.Access == TextureAccess::ColorWrite)
                    {
                        colors[use.Slot] = use.Resource;
                        ++count;
                    }
                    else if (use.Access == TextureAccess::DepthWrite || use.Access == TextureAccess::DepthRead)
                        depth = use.Resource;
                }
                return count;
            };
            uint32_t colorsA[8] = {};
            uint32_t colorsB[8] = {};
            uint32_t depthA = 0;
            uint32_t depthB = 0;
            const uint32_t countA = attachments(a, colorsA, depthA);
            const uint32_t countB = attachments(b, colorsB, depthB);
            if (countA != countB || depthA != depthB)
                return false;
            for (uint32_t i = 0; i < countA && i < 8; ++i)
                if (colorsA[i] != colorsB[i])
                    return false;
            return true;
        }

        bool LoadsEverything(const Pass& pass)
        {
            for (const TextureUse& use : pass.Textures)
                if ((use.Access == TextureAccess::ColorWrite || use.Access == TextureAccess::DepthWrite) && use.Load != rhi::LoadOp::Load)
                    return false;
            return true;
        }

        bool OnlyWriteAfterWrite(const std::vector<Barrier>& barriers)
        {
            for (const Barrier& barrier : barriers)
                if (barrier.IsBuffer || barrier.Before != barrier.After || barrier.Discard)
                    return false;
            return true;
        }

        template <typename Entry>
        bool SameDesc(const Entry& entry, const TextureResource& texture)
        {
            return entry.Width == texture.Width && entry.Height == texture.Height && entry.Format == texture.Info.Format
                && entry.TargetFormat == texture.Info.TargetFormat && entry.MipCount == texture.Info.MipCount && entry.Usage == texture.Usage;
        }

        template <typename Entry>
        void SetDesc(Entry& entry, const TextureResource& texture)
        {
            entry.Width = texture.Width;
            entry.Height = texture.Height;
            entry.Format = texture.Info.Format;
            entry.TargetFormat = texture.Info.TargetFormat;
            entry.MipCount = texture.Info.MipCount;
            entry.Usage = texture.Usage;
        }

        rhi::TextureDesc DescOf(const TextureResource& texture)
        {
            rhi::TextureDesc desc;
            desc.Width = texture.Width;
            desc.Height = texture.Height;
            desc.MipCount = texture.Info.MipCount;
            desc.Format = texture.Info.Format;
            desc.TargetFormat = texture.Info.TargetFormat;
            desc.Usage = texture.Usage;
            desc.DebugName = texture.Name.c_str();
            return desc;
        }
    }

    GraphExecutor::~GraphExecutor()
    {
        Clear();
    }

    void GraphExecutor::Clear()
    {
        for (PoolEntry& entry : _pool)
            _device.DestroyTexture(entry.Texture);
        _pool.clear();
        while (!_heaps.empty())
            DestroyHeap(_heaps.size() - 1);
        _placed.clear();
        _requirements.clear();
        _layouts.clear();
    }

    void GraphExecutor::SetAliasing(bool enabled)
    {
        if (enabled == _aliasing)
            return;
        Clear();
        _aliasing = enabled;
    }

    uint64_t GraphExecutor::HeapBytes() const
    {
        uint64_t bytes = 0;
        for (const Heap& heap : _heaps)
            bytes += heap.Size;
        return bytes;
    }

    const GraphExecutor::Requirement& GraphExecutor::RequirementOf(const TextureResource& texture)
    {
        for (const Requirement& requirement : _requirements)
            if (SameDesc(requirement.Key, texture))
                return requirement;
        Requirement requirement;
        SetDesc(requirement.Key, texture);
        requirement.Valid = _device.GetTextureMemory(DescOf(texture), requirement.Memory) && requirement.Memory.Size != 0 && requirement.Memory.TypeBits != 0;
        _requirements.push_back(requirement);
        return _requirements.back();
    }

    uint64_t GraphExecutor::TextureBytes(const TextureResource& texture)
    {
        if (texture.Imported)
            return 0;
        const Requirement& requirement = RequirementOf(texture);
        return requirement.Valid ? requirement.Memory.Size : 0;
    }

    GraphExecutor::Layout* GraphExecutor::LayoutOf(const RenderGraph& graph, const std::vector<size_t>& blockEnd)
    {
        const uint64_t hash = graph.Compiled().Hash;
        for (Layout& layout : _layouts)
        {
            if (layout.Hash == hash)
            {
                layout.LastFrame = _frame;
                ++_layoutHits;
                _stats.LayoutCached = true;
                return &layout;
            }
        }
        ++_layoutMisses;
        Layout layout;
        layout.Hash = hash;
        layout.LastFrame = _frame;
        std::vector<AliasRequest> requests;
        const auto& textures = graph.TextureResources();
        for (uint32_t i = 0; i < textures.size(); ++i)
        {
            const TextureResource& texture = textures[i];
            if (texture.Imported || texture.FirstPass == UINT32_MAX || texture.LastPass >= blockEnd.size())
                continue;
            const Requirement& requirement = RequirementOf(texture);
            if (!requirement.Valid)
                continue;
            AliasRequest request;
            request.Size = requirement.Memory.Size;
            request.Alignment = (std::max)(requirement.Memory.Alignment, uint64_t{ 1 });
            request.TypeBits = requirement.Memory.TypeBits;
            request.First = texture.FirstPass;
            request.Last = static_cast<uint32_t>(blockEnd[texture.LastPass]);
            requests.push_back(request);
            layout.Resources.push_back(i);
        }
        layout.Plan = PlanAliasing(requests);
        if (_layouts.size() >= MaxLayouts)
        {
            size_t oldest = 0;
            for (size_t i = 1; i < _layouts.size(); ++i)
                if (_layouts[i].LastFrame < _layouts[oldest].LastFrame)
                    oldest = i;
            _layouts.erase(_layouts.begin() + static_cast<std::ptrdiff_t>(oldest));
        }
        _layouts.push_back(std::move(layout));
        return &_layouts.back();
    }

    uint32_t GraphExecutor::EnsureHeap(uint32_t typeBits, uint64_t size)
    {
        uint64_t wanted = size;
        for (size_t i = 0; i < _heaps.size(); ++i)
        {
            Heap& heap = _heaps[i];
            if (heap.TypeBits != typeBits)
                continue;
            if (heap.Size >= size)
            {
                heap.Peak = (std::max)(heap.Peak, size);
                return static_cast<uint32_t>(i);
            }
            wanted = (std::max)(size, heap.Size + heap.Size / 2);
            DestroyHeap(i);
            break;
        }
        wanted = (wanted + HeapGranularity - 1) / HeapGranularity * HeapGranularity;
        Heap heap;
        heap.Handle = _device.CreateHeap(wanted, typeBits, "Transient Heap");
        if (!heap.Handle)
            return UINT32_MAX;
        heap.TypeBits = typeBits;
        heap.Size = wanted;
        heap.Peak = size;
        _heaps.push_back(heap);
        return static_cast<uint32_t>(_heaps.size() - 1);
    }

    void GraphExecutor::DestroyHeap(size_t index)
    {
        const rhi::HeapHandle handle = _heaps[index].Handle;
        for (size_t i = _placed.size(); i > 0; --i)
        {
            if (_placed[i - 1].Heap == handle)
            {
                _device.DestroyTexture(_placed[i - 1].Texture.Texture);
                _placed.erase(_placed.begin() + static_cast<std::ptrdiff_t>(i - 1));
            }
        }
        _device.DestroyHeap(handle);
        _heaps.erase(_heaps.begin() + static_cast<std::ptrdiff_t>(index));
    }

    uint32_t GraphExecutor::FindPlaced(const TextureResource& texture, rhi::HeapHandle heap, uint64_t offset)
    {
        for (uint32_t i = 0; i < _placed.size(); ++i)
        {
            Placed& placed = _placed[i];
            if (placed.Heap == heap && placed.Offset == offset && SameDesc(placed.Texture, texture))
            {
                placed.Texture.LastFrame = _frame;
                return i;
            }
        }
        Placed placed;
        SetDesc(placed.Texture, texture);
        placed.Heap = heap;
        placed.Offset = offset;
        placed.Texture.LastFrame = _frame;
        placed.Texture.Texture = _device.CreatePlacedTexture(DescOf(texture), heap, offset);
        if (!placed.Texture.Texture)
            return UINT32_MAX;
        ++_stats.TransientsCreated;
        _placed.push_back(placed);
        return static_cast<uint32_t>(_placed.size() - 1);
    }

    bool GraphExecutor::PlaceTransients(const RenderGraph& graph, const std::vector<size_t>& blockEnd, std::vector<uint32_t>& placedIndex)
    {
        Layout* layout = LayoutOf(graph, blockEnd);
        if (!layout)
            return false;
        const AliasPlan& plan = layout->Plan;
        std::vector<uint32_t> heaps(plan.Heaps.size(), UINT32_MAX);
        for (size_t h = 0; h < plan.Heaps.size(); ++h)
            heaps[h] = EnsureHeap(plan.Heaps[h].TypeBits, plan.Heaps[h].Size);
        std::vector<rhi::HeapHandle> handles(heaps.size());
        for (size_t h = 0; h < heaps.size(); ++h)
            if (heaps[h] != UINT32_MAX)
                handles[h] = _heaps[heaps[h]].Handle;

        const auto& textures = graph.TextureResources();
        for (size_t r = 0; r < layout->Resources.size(); ++r)
        {
            const AliasPlacement& placement = plan.Placements[r];
            if (placement.Heap >= handles.size() || !handles[placement.Heap])
                continue;
            const uint32_t resource = layout->Resources[r];
            placedIndex[resource] = FindPlaced(textures[resource], handles[placement.Heap], placement.Offset);
            if (placedIndex[resource] != UINT32_MAX)
                ++_stats.TransientsPlaced;
        }
        _stats.TransientBytes = plan.RequestedBytes;
        _stats.PlacedBytes = plan.PlacedBytes;
        return true;
    }

    uint32_t GraphExecutor::Acquire(const TextureResource& texture)
    {
        const rhi::Format target = texture.Info.TargetFormat;
        for (uint32_t i = 0; i < _pool.size(); ++i)
        {
            PoolEntry& entry = _pool[i];
            if (!entry.InUse && entry.Width == texture.Width && entry.Height == texture.Height && entry.Format == texture.Info.Format
                && entry.TargetFormat == target && entry.MipCount == texture.Info.MipCount && entry.Usage == texture.Usage)
            {
                entry.InUse = true;
                entry.LastFrame = _frame;
                return i;
            }
        }
        rhi::TextureDesc desc;
        desc.Width = texture.Width;
        desc.Height = texture.Height;
        desc.MipCount = texture.Info.MipCount;
        desc.Format = texture.Info.Format;
        desc.TargetFormat = target;
        desc.Usage = texture.Usage;
        desc.DebugName = texture.Name.c_str();
        PoolEntry entry;
        entry.Width = texture.Width;
        entry.Height = texture.Height;
        entry.Format = texture.Info.Format;
        entry.TargetFormat = target;
        entry.MipCount = texture.Info.MipCount;
        entry.Usage = texture.Usage;
        entry.Texture = _device.CreateTexture(desc);
        entry.InUse = true;
        entry.LastFrame = _frame;
        if (!entry.Texture)
            return UINT32_MAX;
        ++_stats.TransientsCreated;
        _pool.push_back(entry);
        return static_cast<uint32_t>(_pool.size() - 1);
    }

    struct GraphExecutor::RecordWork
    {
        GraphExecutor* Executor = nullptr;
        const RenderGraph* Graph = nullptr;
        rhi::CommandList* const* Lists = nullptr;
        uint32_t Count = 0;
        std::atomic<uint32_t> Next{ 0 };
        std::atomic<uint32_t> Done{ 0 };
        std::atomic<uint32_t> Refs{ 1 };

        void Drain()
        {
            for (;;)
            {
                const uint32_t chunk = Next.fetch_add(1, std::memory_order_acq_rel);
                if (chunk >= Count)
                    return;
                Executor->RecordChunk(*Graph, chunk, *Lists[chunk]);
                Done.fetch_add(1, std::memory_order_acq_rel);
            }
        }

        void Release()
        {
            if (Refs.fetch_sub(1, std::memory_order_acq_rel) == 1)
                delete this;
        }
    };

    void GraphExecutor::RunRecordJob(void* user)
    {
        RecordWork* work = static_cast<RecordWork*>(user);
        work->Drain();
        work->Release();
    }

    bool GraphExecutor::Execute(const RenderGraph& graph, rhi::CommandList& commands)
    {
        return Run(graph, commands, nullptr);
    }

    bool GraphExecutor::Execute(const RenderGraph& graph, rhi::CommandList& commands, std::vector<rhi::CommandList*>& lists)
    {
        return Run(graph, commands, &lists);
    }

    bool GraphExecutor::Run(const RenderGraph& graph, rhi::CommandList& commands, std::vector<rhi::CommandList*>* lists)
    {
        const auto start = std::chrono::steady_clock::now();
        if (lists)
            lists->clear();
        if (!Prepare(graph))
            return false;
        PlanChunks(lists != nullptr);
        const uint32_t count = static_cast<uint32_t>(_chunks.size());
        std::vector<rhi::CommandList*> chunkLists(count, nullptr);
        chunkLists[0] = &commands;
        for (uint32_t c = 1; c < count; ++c)
        {
            chunkLists[c] = _device.BeginCommands();
            if (!chunkLists[c])
                return false;
        }
        if (count > 1)
            Encode(graph);

        _chunkThreads.assign(count, 0);
        if (count == 1)
            RecordChunk(graph, 0, commands);
        else
        {
            RecordWork* work = new RecordWork();
            work->Executor = this;
            work->Graph = &graph;
            work->Lists = chunkLists.data();
            work->Count = count;
            JobSystem* jobs = _parallel.Jobs;
            const uint32_t helpers = jobs ? (std::min)(count - 1, jobs->WorkerCount()) : 0u;
            for (uint32_t h = 0; h < helpers; ++h)
            {
                work->Refs.fetch_add(1, std::memory_order_acq_rel);
                const JobDesc desc = { &GraphExecutor::RunRecordJob, work, nullptr, 0, JobQueue::Worker, 0 };
                if (jobs->Schedule(&desc) == 0)
                    work->Release();
            }
            work->Drain();
            while (work->Done.load(std::memory_order_acquire) < count)
                std::this_thread::yield();
            work->Release();
        }

        std::vector<uint32_t> threads = _chunkThreads;
        std::sort(threads.begin(), threads.end());
        _stats.Chunks = count;
        _stats.Threads = static_cast<uint32_t>(std::unique(threads.begin(), threads.end()) - threads.begin());
        if (lists)
            *lists = chunkLists;
        _stats.RecordMs = std::chrono::duration<double, std::milli>(std::chrono::steady_clock::now() - start).count();
        return true;
    }

    bool GraphExecutor::Prepare(const RenderGraph& graph)
    {
        const CompiledGraph& compiled = graph.Compiled();
        if (!compiled.Valid)
            return false;
        _stats = {};
        const auto& passes = graph.Passes();
        const auto& textures = graph.TextureResources();
        const auto& buffers = graph.BufferResources();

        _physical.assign(textures.size(), rhi::TextureHandle{});
        std::vector<uint32_t> poolIndex(textures.size(), UINT32_MAX);
        std::vector<uint32_t> placedIndex(textures.size(), UINT32_MAX);
        for (size_t i = 0; i < textures.size(); ++i)
            if (textures[i].Imported)
                _physical[i] = textures[i].Texture;

        const size_t count = compiled.Order.size();
        _plan.assign(count, PlannedPass{});
        _plannedBarriers.clear();
        for (size_t o = 0; o < count; ++o)
        {
            _plan[o].Pass = compiled.Order[o];
            if (o == 0)
                continue;
            const Pass& previous = passes[compiled.Order[o - 1]];
            const Pass& pass = passes[compiled.Order[o]];
            _plan[o].Merge = previous.Type == PassType::Raster && pass.Type == PassType::Raster && previous.Group == pass.Group
                && SameAttachments(previous, pass) && LoadsEverything(pass) && OnlyWriteAfterWrite(compiled.Before[o]);
        }
        if (_aliasing)
        {
            std::vector<size_t> blockEnd(count);
            for (size_t o = count; o > 0; --o)
                blockEnd[o - 1] = o < count && _plan[o].Merge ? blockEnd[o] : o - 1;
            PlaceTransients(graph, blockEnd, placedIndex);
            for (size_t i = 0; i < textures.size(); ++i)
                if (placedIndex[i] != UINT32_MAX)
                    _physical[i] = _placed[placedIndex[i]].Texture.Texture;
        }

        _timed = _device.GetCapabilities().Timestamps;
        _timestamps.assign(_timed ? count + 1 : 0, UINT32_MAX);
        _timestampFrame = _device.FrameIndex();
        _barriers.assign(count, 0);
        _placedTextures.assign(textures.size(), false);
        for (size_t i = 0; i < textures.size(); ++i)
            _placedTextures[i] = placedIndex[i] != UINT32_MAX;

        auto plan = [&](PlannedBarrier::Kind kind, uint32_t handle, uint32_t before, uint32_t after, bool discard) {
            PlannedBarrier barrier;
            barrier.Type = kind;
            barrier.Handle = handle;
            barrier.Before = before;
            barrier.After = after;
            barrier.Discard = discard;
            _plannedBarriers.push_back(barrier);
            ++_stats.Barriers;
        };

        for (size_t o = 0; o < count; ++o)
        {
            PlannedPass& planned = _plan[o];
            const Pass& pass = passes[planned.Pass];

            for (const TextureUse& use : pass.Textures)
            {
                const TextureResource& texture = textures[use.Resource];
                if (!texture.Imported && poolIndex[use.Resource] == UINT32_MAX && placedIndex[use.Resource] == UINT32_MAX)
                {
                    const uint32_t entry = Acquire(texture);
                    if (entry == UINT32_MAX)
                    {
                        for (uint32_t held : poolIndex)
                            if (held != UINT32_MAX)
                                _pool[held].InUse = false;
                        return false;
                    }
                    poolIndex[use.Resource] = entry;
                    _physical[use.Resource] = _pool[entry].Texture;
                }
            }

            planned.FirstBarrier = static_cast<uint32_t>(_plannedBarriers.size());
            if (!planned.Merge)
            {
                _barriers[o] = static_cast<uint32_t>(compiled.Before[o].size());
                for (const Barrier& barrier : compiled.Before[o])
                {
                    if (barrier.IsBuffer)
                    {
                        plan(PlannedBarrier::Kind::Buffer, buffers[barrier.Resource].Buffer.Id, barrier.Before, barrier.After, false);
                        continue;
                    }
                    rhi::TextureState before = static_cast<rhi::TextureState>(barrier.Before);
                    const rhi::TextureState after = static_cast<rhi::TextureState>(barrier.After);
                    const uint32_t handle = _physical[barrier.Resource].Id;
                    if (const uint32_t placed = placedIndex[barrier.Resource]; placed != UINT32_MAX)
                    {
                        PoolEntry& entry = _placed[placed].Texture;
                        if (before == rhi::TextureState::Undefined)
                            plan(PlannedBarrier::Kind::Alias, handle, static_cast<uint32_t>(entry.State), barrier.After, false);
                        else
                            plan(PlannedBarrier::Kind::Texture, handle, barrier.Before, barrier.After, barrier.Discard);
                        entry.State = after;
                        continue;
                    }
                    bool discard = barrier.Discard;
                    const uint32_t entry = poolIndex[barrier.Resource];
                    if (entry != UINT32_MAX && before == rhi::TextureState::Undefined)
                    {
                        before = _pool[entry].State;
                        discard = true;
                    }
                    plan(PlannedBarrier::Kind::Texture, handle, static_cast<uint32_t>(before), barrier.After, discard);
                    if (entry != UINT32_MAX)
                        _pool[entry].State = after;
                }
            }
            planned.BarrierCount = static_cast<uint32_t>(_plannedBarriers.size()) - planned.FirstBarrier;

            if (pass.Type == PassType::Raster)
            {
                rhi::RenderPassDesc& desc = planned.RenderPass;
                for (const TextureUse& use : pass.Textures)
                {
                    const TextureResource& texture = textures[use.Resource];
                    if (use.Access == TextureAccess::ColorWrite && use.Slot == 0)
                    {
                        desc.Color.Texture = _physical[use.Resource];
                        desc.Color.Surface = texture.Surface;
                        desc.Color.Load = use.Load;
                        for (int i = 0; i < 4; ++i)
                            desc.Color.Clear[i] = use.Clear[i];
                        desc.Width = texture.Width;
                        desc.Height = texture.Height;
                    }
                    else if (use.Access == TextureAccess::ColorWrite && use.Slot < rhi::MaxColorTargets)
                    {
                        rhi::ColorAttachment& extra = desc.Extra[use.Slot - 1];
                        extra.Texture = _physical[use.Resource];
                        extra.Load = use.Load;
                        for (int i = 0; i < 4; ++i)
                            extra.Clear[i] = use.Clear[i];
                        desc.ExtraCount = (std::max)(desc.ExtraCount, static_cast<uint32_t>(use.Slot));
                    }
                    else if (use.Access == TextureAccess::DepthWrite || use.Access == TextureAccess::DepthRead)
                    {
                        desc.Depth.Texture = _physical[use.Resource];
                        desc.Depth.Load = use.Access == TextureAccess::DepthRead ? rhi::LoadOp::Load : use.Load;
                        desc.Depth.Clear = use.Clear[0];
                        if (desc.Width == 0)
                        {
                            desc.Width = texture.Width;
                            desc.Height = texture.Height;
                        }
                    }
                }
                size_t last = o;
                while (last + 1 < count && _plan[last + 1].Merge)
                    ++last;
                for (const TextureUse& use : passes[compiled.Order[last]].Textures)
                {
                    if (use.Access == TextureAccess::ColorWrite && use.Slot == 0)
                        desc.Color.Store = use.Store;
                    else if (use.Access == TextureAccess::ColorWrite && use.Slot < rhi::MaxColorTargets)
                        desc.Extra[use.Slot - 1].Store = use.Store;
                    else if (use.Access == TextureAccess::DepthWrite)
                        desc.Depth.Store = use.Store;
                }
                planned.Width = desc.Width;
                planned.Height = desc.Height;
                if (!planned.Merge)
                    ++_stats.RenderPasses;
            }
            else if (pass.Type == PassType::Compute)
            {
                for (const TextureUse& use : pass.Textures)
                {
                    if (use.Access == TextureAccess::StorageWrite)
                    {
                        planned.Width = textures[use.Resource].Width;
                        planned.Height = textures[use.Resource].Height;
                        break;
                    }
                }
            }
            ++_stats.Passes;

            for (size_t i = 0; i < textures.size(); ++i)
            {
                if (poolIndex[i] != UINT32_MAX && textures[i].LastPass == o)
                {
                    _pool[poolIndex[i]].InUse = false;
                    poolIndex[i] = UINT32_MAX;
                }
            }
        }

        _afterFirst = static_cast<uint32_t>(_plannedBarriers.size());
        for (const Barrier& barrier : compiled.After)
        {
            if (barrier.IsBuffer)
                plan(PlannedBarrier::Kind::Buffer, buffers[barrier.Resource].Buffer.Id, barrier.Before, barrier.After, false);
            else
                plan(PlannedBarrier::Kind::Texture, _physical[barrier.Resource].Id, barrier.Before, barrier.After, barrier.Discard);
        }
        _afterCount = static_cast<uint32_t>(_plannedBarriers.size()) - _afterFirst;
        for (uint32_t entry : poolIndex)
            if (entry != UINT32_MAX)
                _pool[entry].InUse = false;
        return true;
    }

    void GraphExecutor::PlanChunks(bool parallel)
    {
        _chunks.clear();
        const uint32_t count = static_cast<uint32_t>(_plan.size());
        uint32_t wanted = 1;
        if (parallel && _parallel.Forced > 0)
            wanted = _parallel.Forced;
        else if (parallel && _parallel.Jobs && _parallel.Jobs->WorkerCount() > 0 && _parallel.MinPasses > 0)
            wanted = (std::min)((std::min)(_parallel.MaxChunks, count / _parallel.MinPasses), _parallel.Jobs->WorkerCount() + 1);
        wanted = (std::max)(wanted, 1u);
        uint32_t begin = 0;
        for (uint32_t k = 1; k < wanted && begin < count; ++k)
        {
            uint32_t at = (std::max)(static_cast<uint32_t>(static_cast<uint64_t>(count) * k / wanted), begin + 1);
            while (at < count && _plan[at].Merge)
                ++at;
            if (at >= count)
                break;
            _chunks.emplace_back(begin, at);
            begin = at;
        }
        _chunks.emplace_back(begin, count);
    }

    void GraphExecutor::Encode(const RenderGraph& graph)
    {
        const auto& passes = graph.Passes();
        uint32_t used = 0;
        for (PlannedPass& planned : _plan)
        {
            const Pass& pass = passes[planned.Pass];
            if (!pass.MainThread || !pass.Execute)
                continue;
            if (_streams.size() <= used)
                _streams.emplace_back();
            CommandStream& stream = _streams[used];
            stream.Clear();
            Context context(_device, stream, graph, _physical);
            context._width = planned.Width;
            context._height = planned.Height;
            pass.Execute(context);
            planned.Stream = used++;
        }
        _stats.EncodedPasses = used;
    }

    void GraphExecutor::RecordBarriers(rhi::CommandList& commands, uint32_t first, uint32_t count) const
    {
        for (uint32_t b = first; b < first + count; ++b)
        {
            const PlannedBarrier& barrier = _plannedBarriers[b];
            switch (barrier.Type)
            {
            case PlannedBarrier::Kind::Buffer:
                commands.BufferBarrier({ barrier.Handle }, static_cast<rhi::BufferState>(barrier.Before), static_cast<rhi::BufferState>(barrier.After));
                break;
            case PlannedBarrier::Kind::Alias:
                commands.AliasTexture({ barrier.Handle }, static_cast<rhi::TextureState>(barrier.Before), static_cast<rhi::TextureState>(barrier.After));
                break;
            default:
                commands.TextureBarrier({ barrier.Handle }, static_cast<rhi::TextureState>(barrier.Before), static_cast<rhi::TextureState>(barrier.After), barrier.Discard);
                break;
            }
        }
    }

    void GraphExecutor::RecordChunk(const RenderGraph& graph, uint32_t chunk, rhi::CommandList& commands)
    {
        _chunkThreads[chunk] = static_cast<uint32_t>(std::hash<std::thread::id>{}(std::this_thread::get_id()));
        const auto& passes = graph.Passes();
        const uint32_t first = _chunks[chunk].first;
        const uint32_t end = _chunks[chunk].second;
        Context context(_device, commands, graph, _physical);
        bool groupOpen = false;
        bool renderPassOpen = false;
        const std::string* group = nullptr;

        for (uint32_t o = first; o < end; ++o)
        {
            const PlannedPass& planned = _plan[o];
            const Pass& pass = passes[planned.Pass];
            if (_timed)
                _timestamps[o] = commands.WriteTimestamp();

            if (!planned.Merge && renderPassOpen)
            {
                commands.EndRenderPass();
                renderPassOpen = false;
            }
            if (!group || *group != pass.Group)
            {
                if (renderPassOpen)
                {
                    commands.EndRenderPass();
                    renderPassOpen = false;
                }
                if (groupOpen)
                    commands.EndEvent();
                groupOpen = !pass.Group.empty();
                if (groupOpen)
                    commands.BeginEvent(pass.Group.c_str());
                group = &pass.Group;
            }

            if (!planned.Merge)
                RecordBarriers(commands, planned.FirstBarrier, planned.BarrierCount);

            context._width = planned.Width;
            context._height = planned.Height;
            if (pass.Type == PassType::Raster)
            {
                if (!renderPassOpen)
                {
                    commands.BeginRenderPass(planned.RenderPass);
                    renderPassOpen = true;
                }
                commands.SetViewport(0.0f, 0.0f, static_cast<float>(planned.Width), static_cast<float>(planned.Height));
                commands.SetScissor(0, 0, planned.Width, planned.Height);
            }

            if (pass.Execute)
            {
                commands.BeginEvent(pass.Name.c_str());
                if (planned.Stream != UINT32_MAX)
                    _streams[planned.Stream].Replay(commands);
                else
                    pass.Execute(context);
                commands.EndEvent();
            }
        }

        if (renderPassOpen)
            commands.EndRenderPass();
        if (groupOpen)
            commands.EndEvent();
        if (end == _plan.size())
        {
            if (_timed)
                _timestamps[_plan.size()] = commands.WriteTimestamp();
            RecordBarriers(commands, _afterFirst, _afterCount);
        }
    }

    void GraphExecutor::EndFrame()
    {
        ++_frame;
        for (size_t i = _pool.size(); i > 0; --i)
        {
            PoolEntry& entry = _pool[i - 1];
            if (!entry.InUse && _frame - entry.LastFrame > PoolKeepFrames)
            {
                _device.DestroyTexture(entry.Texture);
                _pool.erase(_pool.begin() + static_cast<std::ptrdiff_t>(i - 1));
            }
        }
        for (size_t i = _placed.size(); i > 0; --i)
        {
            if (_frame - _placed[i - 1].Texture.LastFrame > PoolKeepFrames)
            {
                _device.DestroyTexture(_placed[i - 1].Texture.Texture);
                _placed.erase(_placed.begin() + static_cast<std::ptrdiff_t>(i - 1));
            }
        }
        for (size_t i = _layouts.size(); i > 0; --i)
            if (_frame - _layouts[i - 1].LastFrame > PoolKeepFrames)
                _layouts.erase(_layouts.begin() + static_cast<std::ptrdiff_t>(i - 1));
        if (_frame % PoolKeepFrames == 0)
        {
            for (size_t i = _heaps.size(); i > 0; --i)
            {
                Heap& heap = _heaps[i - 1];
                if (heap.Peak == 0 || heap.Size > 2 * heap.Peak + HeapGranularity)
                    DestroyHeap(i - 1);
                else
                    heap.Peak = 0;
            }
        }
    }

}
