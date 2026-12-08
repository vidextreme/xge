// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// Sorted draw lists: every visible draw gets a 64-bit key (layer 4 bits | pipeline 16 | material 16 | mesh 16 | depth 12,
// most significant first) and the list is radix sorted, so draws with the same pipeline, material and mesh sit together
// and, within them, nearer draws go first (opaque front to back). Runs that really share them become one instanced
// draw (BuildBatches).
#pragma once
#include <cstdint>
#include <vector>

namespace xg::rg {

    struct DrawItem
    {
        uint64_t Key = 0;
        uint32_t Index = 0;
    };

    // depth: 0 (near) .. 1 (far), clamped. Pipeline, material and mesh are slot numbers (only their low 16 bits count, so
    // different ones may share a key: BuildBatches compares the draws themselves).
    uint64_t MakeDrawKey(uint32_t layer, uint32_t pipeline, uint32_t material, uint32_t mesh, float depth);

    // A run of sorted draw items recorded as one draw: items [First, First + Count).
    struct DrawBatch
    {
        uint32_t First = 0;
        uint32_t Count = 0;
    };

    // Stable LSD radix sort by Key (bytes that are equal in every key are skipped). scratch is reused between calls.
    void SortDrawItems(std::vector<DrawItem>& items, std::vector<DrawItem>& scratch);

    // Splits sorted items into batches of neighbours for which same(first item of the batch, item) holds, at most
    // maxCount items each (1: every item alone).
    template <typename Same>
    void BuildBatches(const std::vector<DrawItem>& items, uint32_t maxCount, Same&& same, std::vector<DrawBatch>& batches)
    {
        batches.clear();
        for (uint32_t i = 0; i < static_cast<uint32_t>(items.size()); ++i)
        {
            if (!batches.empty() && batches.back().Count < maxCount && same(items[batches.back().First], items[i]))
                ++batches.back().Count;
            else
                batches.push_back({ i, 1 });
        }
    }

}
