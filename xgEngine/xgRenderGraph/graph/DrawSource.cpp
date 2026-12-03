// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "graph/DrawSource.h"
#include <algorithm>

namespace xg::rg {

    uint64_t MakeDrawKey(uint32_t layer, uint32_t pipeline, uint32_t material, float depth)
    {
        const float clamped = depth > 0.0f ? (depth < 1.0f ? depth : 1.0f) : 0.0f;
        const uint64_t depthBits = static_cast<uint64_t>(clamped * static_cast<float>((1u << 20) - 1));
        return (static_cast<uint64_t>(layer & 0xFu) << 60) | (static_cast<uint64_t>(pipeline & 0xFFFFFu) << 40)
            | (static_cast<uint64_t>(material & 0xFFFFFu) << 20) | (depthBits & 0xFFFFFu);
    }

    void SortDrawItems(std::vector<DrawItem>& items, std::vector<DrawItem>& scratch)
    {
        const size_t count = items.size();
        if (count < 2)
            return;
        uint64_t all = ~0ull;
        uint64_t any = 0;
        for (const DrawItem& item : items)
        {
            all &= item.Key;
            any |= item.Key;
        }
        const uint64_t varying = all ^ any;
        scratch.resize(count);
        for (int shift = 0; shift < 64; shift += 8)
        {
            if (((varying >> shift) & 0xFFu) == 0)
                continue;
            uint32_t offsets[256] = {};
            for (const DrawItem& item : items)
                ++offsets[(item.Key >> shift) & 0xFFu];
            uint32_t sum = 0;
            for (uint32_t& offset : offsets)
            {
                const uint32_t bucket = offset;
                offset = sum;
                sum += bucket;
            }
            for (const DrawItem& item : items)
                scratch[offsets[(item.Key >> shift) & 0xFFu]++] = item;
            items.swap(scratch);
        }
    }

}
