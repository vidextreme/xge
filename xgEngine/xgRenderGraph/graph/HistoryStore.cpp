// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "graph/HistoryStore.h"

namespace xg::rg {

    HistoryStore::~HistoryStore()
    {
        Clear();
    }

    void HistoryStore::Destroy(Entry& entry)
    {
        for (rhi::TextureHandle& texture : entry.Textures)
        {
            _device.DestroyTexture(texture);
            texture = {};
        }
    }

    void HistoryStore::Clear()
    {
        for (Entry& entry : _entries)
            Destroy(entry);
        _entries.clear();
    }

    uint64_t HistoryStore::Bytes() const
    {
        uint64_t bytes = 0;
        for (const Entry& entry : _entries)
        {
            const uint64_t texel = entry.Format == rhi::Format::RGBA16Float ? 8 : entry.Format == rhi::Format::R32G32B32A32Float ? 16 : 4;
            bytes += 2ull * entry.Width * entry.Height * texel;
        }
        return bytes;
    }

    bool HistoryStore::Acquire(uint64_t key, const rhi::TextureDesc& desc, Pair& pair)
    {
        Entry* entry = nullptr;
        for (Entry& candidate : _entries)
        {
            if (candidate.Key == key)
            {
                entry = &candidate;
                break;
            }
        }
        const bool same = entry && entry->Width == desc.Width && entry->Height == desc.Height && entry->Format == desc.Format
            && entry->TargetFormat == desc.TargetFormat && entry->Usage == desc.Usage;
        if (entry && !same)
        {
            Destroy(*entry);
            entry->HasPrevious = false;
        }
        if (!entry)
        {
            _entries.emplace_back();
            entry = &_entries.back();
            entry->Key = key;
        }
        if (!same)
        {
            entry->Width = desc.Width;
            entry->Height = desc.Height;
            entry->Format = desc.Format;
            entry->TargetFormat = desc.TargetFormat;
            entry->Usage = desc.Usage;
            entry->Current = 0;
            for (int i = 0; i < 2; ++i)
            {
                entry->Textures[i] = _device.CreateTexture(desc);
                entry->Created[i] = true;
            }
            if (!entry->Textures[0] || !entry->Textures[1])
            {
                Destroy(*entry);
                entry->Width = 0;
                return false;
            }
        }
        if (entry->LastUsed + 1 < _frame)
            entry->HasPrevious = false;
        entry->LastUsed = _frame;
        const uint32_t current = entry->Current;
        pair.Current = entry->Textures[current];
        pair.Previous = entry->Textures[current ^ 1u];
        pair.PreviousValid = entry->HasPrevious;
        pair.CurrentState = entry->Created[current] ? rhi::TextureState::Undefined : rhi::TextureState::ShaderRead;
        return true;
    }

    void HistoryStore::EndFrame()
    {
        for (size_t i = _entries.size(); i > 0; --i)
        {
            Entry& entry = _entries[i - 1];
            if (entry.LastUsed == _frame)
            {
                entry.Created[entry.Current] = false;
                entry.Current ^= 1u;
                entry.HasPrevious = true;
            }
            else if (_frame - entry.LastUsed > KeepFrames)
            {
                Destroy(entry);
                _entries.erase(_entries.begin() + static_cast<std::ptrdiff_t>(i - 1));
            }
        }
        ++_frame;
    }

}
