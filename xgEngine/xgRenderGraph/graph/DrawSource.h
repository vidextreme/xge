// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// Sorted draw lists: every visible draw gets a 64-bit key (layer 4 bits | pipeline 20 | material 20 | depth 20, most
// significant first) and the list is radix sorted, so draws with the same pipeline and material sit together and, within
// them, nearer draws go first (opaque front to back).
#pragma once
#include <cstdint>
#include <vector>

namespace xg::rg {

    struct DrawItem
    {
        uint64_t Key = 0;
        uint32_t Index = 0;
    };

    // depth: 0 (near) .. 1 (far), clamped. Pipeline and material are slot numbers (only their low 20 bits count).
    uint64_t MakeDrawKey(uint32_t layer, uint32_t pipeline, uint32_t material, float depth);

    // Stable LSD radix sort by Key (bytes that are equal in every key are skipped). scratch is reused between calls.
    void SortDrawItems(std::vector<DrawItem>& items, std::vector<DrawItem>& scratch);

}
