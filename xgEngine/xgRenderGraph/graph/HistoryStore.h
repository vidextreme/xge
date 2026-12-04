// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// History textures: a pair of textures per key that a feature keeps across frames. Each frame the feature writes
// Current and reads Previous (what it wrote the frame before); EndFrame swaps them. Previous isn't valid on a key's
// first frame, after its description changed, or after a frame it wasn't used in, so temporal effects restart instead
// of reading stale or undefined contents. Both textures stay in ShaderRead between frames.
#pragma once
#include "rhi/xgRHI.h"
#include <vector>

namespace xg::rg {

    class HistoryStore
    {
    public:
        struct Pair
        {
            rhi::TextureHandle Current;
            rhi::TextureHandle Previous;
            bool PreviousValid = false;
            // Current's state when the frame starts (Undefined when it was just created).
            rhi::TextureState CurrentState = rhi::TextureState::Undefined;
        };

        explicit HistoryStore(rhi::Device& device) : _device(device) {}
        ~HistoryStore();
        HistoryStore(const HistoryStore&) = delete;
        HistoryStore& operator=(const HistoryStore&) = delete;

        // The pair of key for this frame (the same pair when asked again within the frame). False when a texture
        // can't be created.
        bool Acquire(uint64_t key, const rhi::TextureDesc& desc, Pair& pair);
        // Swaps the pairs used this frame and frees those unused for KeepFrames frames.
        void EndFrame();
        void Clear();

        uint32_t Count() const { return static_cast<uint32_t>(_entries.size()); }
        // Bytes of the textures kept (both of every pair; 4 or 8 bytes per texel, mips ignored).
        uint64_t Bytes() const;

        static constexpr uint64_t KeepFrames = 120;

    private:
        struct Entry
        {
            uint64_t Key = 0;
            uint32_t Width = 0;
            uint32_t Height = 0;
            rhi::Format Format = rhi::Format::Unknown;
            rhi::Format TargetFormat = rhi::Format::Unknown;
            rhi::TextureUsage Usage = rhi::TextureUsage::None;
            rhi::TextureHandle Textures[2];
            bool Created[2] = {};
            uint32_t Current = 0;
            uint64_t LastUsed = 0;
            bool HasPrevious = false;
        };

        void Destroy(Entry& entry);

        rhi::Device& _device;
        std::vector<Entry> _entries;
        uint64_t _frame = 1;
    };

}
