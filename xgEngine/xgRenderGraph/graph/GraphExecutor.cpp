// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "graph/GraphExecutor.h"
#include <algorithm>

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

    bool GraphExecutor::Execute(const RenderGraph& graph, rhi::CommandList& commands)
    {
        const CompiledGraph& compiled = graph.Compiled();
        if (!compiled.Valid)
            return false;
        _stats = {};
        const auto& passes = graph.Passes();
        const auto& textures = graph.TextureResources();
        const auto& buffers = graph.BufferResources();

        std::vector<rhi::TextureHandle> physical(textures.size());
        std::vector<uint32_t> poolIndex(textures.size(), UINT32_MAX);
        for (size_t i = 0; i < textures.size(); ++i)
            if (textures[i].Imported)
                physical[i] = textures[i].Texture;

        const size_t count = compiled.Order.size();
        std::vector<bool> merge(count, false);
        for (size_t o = 1; o < count; ++o)
        {
            const Pass& previous = passes[compiled.Order[o - 1]];
            const Pass& pass = passes[compiled.Order[o]];
            merge[o] = previous.Type == PassType::Raster && pass.Type == PassType::Raster && previous.Group == pass.Group
                && SameAttachments(previous, pass) && LoadsEverything(pass) && OnlyWriteAfterWrite(compiled.Before[o]);
        }

        Context context(_device, commands, graph, physical);
        bool groupOpen = false;
        bool renderPassOpen = false;
        const std::string* group = nullptr;

        for (size_t o = 0; o < count; ++o)
        {
            const uint32_t passIndex = compiled.Order[o];
            const Pass& pass = passes[passIndex];

            if (!merge[o] && renderPassOpen)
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

            for (const TextureUse& use : pass.Textures)
            {
                const TextureResource& texture = textures[use.Resource];
                if (!texture.Imported && poolIndex[use.Resource] == UINT32_MAX)
                {
                    const uint32_t entry = Acquire(texture);
                    if (entry == UINT32_MAX)
                        return false;
                    poolIndex[use.Resource] = entry;
                    physical[use.Resource] = _pool[entry].Texture;
                }
            }

            if (!merge[o])
            {
                for (const Barrier& barrier : compiled.Before[o])
                {
                    ++_stats.Barriers;
                    if (barrier.IsBuffer)
                    {
                        commands.BufferBarrier(buffers[barrier.Resource].Buffer, static_cast<rhi::BufferState>(barrier.Before), static_cast<rhi::BufferState>(barrier.After));
                        continue;
                    }
                    rhi::TextureState before = static_cast<rhi::TextureState>(barrier.Before);
                    bool discard = barrier.Discard;
                    const uint32_t entry = poolIndex[barrier.Resource];
                    if (entry != UINT32_MAX && before == rhi::TextureState::Undefined)
                    {
                        before = _pool[entry].State;
                        discard = true;
                    }
                    commands.TextureBarrier(physical[barrier.Resource], before, static_cast<rhi::TextureState>(barrier.After), discard);
                    if (entry != UINT32_MAX)
                        _pool[entry].State = static_cast<rhi::TextureState>(barrier.After);
                }
            }

            context._width = 0;
            context._height = 0;
            if (pass.Type == PassType::Raster)
            {
                rhi::RenderPassDesc desc;
                for (const TextureUse& use : pass.Textures)
                {
                    const TextureResource& texture = textures[use.Resource];
                    if (use.Access == TextureAccess::ColorWrite && use.Slot == 0)
                    {
                        desc.Color.Texture = physical[use.Resource];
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
                        extra.Texture = physical[use.Resource];
                        extra.Load = use.Load;
                        for (int i = 0; i < 4; ++i)
                            extra.Clear[i] = use.Clear[i];
                        desc.ExtraCount = (std::max)(desc.ExtraCount, static_cast<uint32_t>(use.Slot));
                    }
                    else if (use.Access == TextureAccess::DepthWrite || use.Access == TextureAccess::DepthRead)
                    {
                        desc.Depth.Texture = physical[use.Resource];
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
                while (last + 1 < count && merge[last + 1])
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
                if (!renderPassOpen)
                {
                    commands.BeginRenderPass(desc);
                    renderPassOpen = true;
                    ++_stats.RenderPasses;
                }
                context._width = desc.Width;
                context._height = desc.Height;
                commands.SetViewport(0.0f, 0.0f, static_cast<float>(desc.Width), static_cast<float>(desc.Height));
                commands.SetScissor(0, 0, desc.Width, desc.Height);
            }
            else if (pass.Type == PassType::Compute)
            {
                for (const TextureUse& use : pass.Textures)
                {
                    if (use.Access == TextureAccess::StorageWrite)
                    {
                        context._width = textures[use.Resource].Width;
                        context._height = textures[use.Resource].Height;
                        break;
                    }
                }
            }

            if (pass.Execute)
            {
                commands.BeginEvent(pass.Name.c_str());
                pass.Execute(context);
                commands.EndEvent();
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

        if (renderPassOpen)
            commands.EndRenderPass();
        if (groupOpen)
            commands.EndEvent();

        for (const Barrier& barrier : compiled.After)
        {
            ++_stats.Barriers;
            if (barrier.IsBuffer)
                commands.BufferBarrier(buffers[barrier.Resource].Buffer, static_cast<rhi::BufferState>(barrier.Before), static_cast<rhi::BufferState>(barrier.After));
            else
                commands.TextureBarrier(physical[barrier.Resource], static_cast<rhi::TextureState>(barrier.Before), static_cast<rhi::TextureState>(barrier.After), barrier.Discard);
        }
        for (uint32_t entry : poolIndex)
            if (entry != UINT32_MAX)
                _pool[entry].InUse = false;
        return true;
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
    }

}
