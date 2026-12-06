// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "graph/ReadbackStore.h"
#include <algorithm>
#include <cstring>

namespace xg::rg {

    ReadbackStore::~ReadbackStore()
    {
        Clear();
    }

    ReadbackStore::Entry* ReadbackStore::Find(uint64_t key)
    {
        for (Entry& entry : _entries)
            if (entry.Key == key)
                return &entry;
        return nullptr;
    }

    const ReadbackStore::Entry* ReadbackStore::Find(uint64_t key) const
    {
        for (const Entry& entry : _entries)
            if (entry.Key == key)
                return &entry;
        return nullptr;
    }

    bool ReadbackStore::Request(RenderGraph& graph, uint64_t key, TextureRef texture, rhi::Format format, uint32_t textureWidth, uint32_t textureHeight,
        int32_t x, int32_t y, uint32_t width, uint32_t height, const char* name)
    {
        const uint32_t texel = rhi::TexelBytes(format);
        if (!texture || texel == 0)
            return false;
        const int64_t left = (std::max)(static_cast<int64_t>(x), int64_t{ 0 });
        const int64_t top = (std::max)(static_cast<int64_t>(y), int64_t{ 0 });
        const int64_t right = (std::min)(static_cast<int64_t>(x) + width, static_cast<int64_t>(textureWidth));
        const int64_t bottom = (std::min)(static_cast<int64_t>(y) + height, static_cast<int64_t>(textureHeight));
        if (right <= left || bottom <= top)
            return false;
        const int32_t regionX = static_cast<int32_t>(left);
        const int32_t regionY = static_cast<int32_t>(top);
        const uint32_t regionWidth = static_cast<uint32_t>(right - left);
        const uint32_t regionHeight = static_cast<uint32_t>(bottom - top);

        Entry* entry = Find(key);
        if (!entry)
        {
            _entries.push_back({});
            entry = &_entries.back();
            entry->Key = key;
        }
        const uint64_t frame = _device.FrameIndex();
        Slot& slot = entry->Slots[frame % rhi::FramesInFlight];
        if (slot.Pending)
            Unpack(*entry, slot);
        const uint32_t pitch = rhi::ReadbackPitch(format, regionWidth);
        const uint64_t bytes = static_cast<uint64_t>(pitch) * regionHeight;
        if (slot.Capacity < bytes)
        {
            if (slot.Buffer)
                _device.DestroyBuffer(slot.Buffer);
            slot.Buffer = _device.CreateBuffer({ bytes, rhi::BufferUsage::CopyDst, rhi::MemoryKind::Readback, "Readback" });
            slot.Capacity = slot.Buffer ? bytes : 0;
            if (!slot.Buffer)
                return false;
        }
        slot.Pending = true;
        slot.Frame = frame;
        slot.Width = regionWidth;
        slot.Height = regionHeight;
        slot.X = regionX;
        slot.Y = regionY;
        slot.Pitch = pitch;
        slot.Format = format;
        entry->LastUsed = frame;

        const BufferRef target = graph.ImportBuffer(name, slot.Buffer, bytes, rhi::BufferState::Undefined, rhi::BufferState::HostRead);
        PassBuilder pass = graph.AddPass(name, PassType::Copy);
        pass.Read(texture, TextureAccess::CopySrc);
        pass.Write(target, BufferAccess::CopyDst);
        pass.SetExecute([texture, target, regionX, regionY, regionWidth, regionHeight, pitch](PassContext& context) {
            context.Commands().CopyTextureRegionToBuffer(context.Texture(texture), regionX, regionY, regionWidth, regionHeight, context.Buffer(target), 0, pitch);
        });
        return true;
    }

    void ReadbackStore::Unpack(Entry& entry, Slot& slot)
    {
        slot.Pending = false;
        const uint8_t* mapped = static_cast<const uint8_t*>(_device.MappedPointer(slot.Buffer));
        if (!mapped)
            return;
        if (entry.HasResult && entry.Latest.Frame > slot.Frame)
            return;
        const uint32_t row = rhi::TexelBytes(slot.Format) * slot.Width;
        Result& result = entry.Latest;
        result.Frame = slot.Frame;
        result.Width = slot.Width;
        result.Height = slot.Height;
        result.X = slot.X;
        result.Y = slot.Y;
        result.Format = slot.Format;
        result.Data.resize(static_cast<size_t>(row) * slot.Height);
        for (uint32_t y = 0; y < slot.Height; ++y)
            std::memcpy(result.Data.data() + static_cast<size_t>(y) * row, mapped + static_cast<size_t>(y) * slot.Pitch, row);
        entry.HasResult = true;
    }

    void ReadbackStore::Harvest()
    {
        const uint64_t frame = _device.FrameIndex();
        for (Entry& entry : _entries)
        {
            Slot* order[rhi::FramesInFlight] = {};
            uint32_t count = 0;
            for (Slot& slot : entry.Slots)
                if (slot.Pending && slot.Frame + rhi::FramesInFlight <= frame)
                    order[count++] = &slot;
            std::sort(order, order + count, [](const Slot* a, const Slot* b) { return a->Frame < b->Frame; });
            for (uint32_t i = 0; i < count; ++i)
                Unpack(entry, *order[i]);
        }
        for (size_t i = 0; i < _entries.size();)
        {
            Entry& entry = _entries[i];
            bool pending = false;
            for (const Slot& slot : entry.Slots)
                pending = pending || slot.Pending;
            if (!pending && entry.LastUsed + KeepFrames < frame)
            {
                for (Slot& slot : entry.Slots)
                    if (slot.Buffer)
                        _device.DestroyBuffer(slot.Buffer);
                _entries.erase(_entries.begin() + static_cast<std::ptrdiff_t>(i));
                continue;
            }
            ++i;
        }
    }

    void ReadbackStore::Clear()
    {
        for (Entry& entry : _entries)
            for (Slot& slot : entry.Slots)
                if (slot.Buffer)
                    _device.DestroyBuffer(slot.Buffer);
        _entries.clear();
    }

    const ReadbackStore::Result* ReadbackStore::Latest(uint64_t key) const
    {
        const Entry* entry = Find(key);
        return entry && entry->HasResult ? &entry->Latest : nullptr;
    }

    bool ReadbackStore::Pending(uint64_t key) const
    {
        const Entry* entry = Find(key);
        if (!entry)
            return false;
        for (const Slot& slot : entry->Slots)
            if (slot.Pending)
                return true;
        return false;
    }

    uint64_t ReadbackStore::Bytes() const
    {
        uint64_t total = 0;
        for (const Entry& entry : _entries)
            for (const Slot& slot : entry.Slots)
                total += slot.Capacity;
        return total;
    }

}
