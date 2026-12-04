// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// Places transient textures in shared heaps: textures whose pass lifetimes don't overlap may take the same memory.
// Pure (no device), so the verify suite tests it. GraphExecutor turns the plan into heaps and placed textures.
#pragma once
#include <cstdint>
#include <vector>

namespace xg::rg {

    // One texture to place: its memory needs and its lifetime as positions in the compiled order (inclusive).
    struct AliasRequest
    {
        uint64_t Size = 0;
        uint64_t Alignment = 1;
        uint32_t TypeBits = 1;
        uint32_t First = 0;
        uint32_t Last = 0;
    };

    struct AliasPlacement
    {
        uint32_t Heap = UINT32_MAX;
        uint64_t Offset = 0;
    };

    // Requests with the same TypeBits share a heap.
    struct AliasHeap
    {
        uint32_t TypeBits = 0;
        uint64_t Size = 0;
    };

    struct AliasPlan
    {
        std::vector<AliasPlacement> Placements;
        std::vector<AliasHeap> Heaps;
        // Bytes the textures would take one by one, and the heap bytes they take placed.
        uint64_t RequestedBytes = 0;
        uint64_t PlacedBytes = 0;
    };

    // Largest first, each at the lowest aligned offset that no texture alive at the same time overlaps.
    AliasPlan PlanAliasing(const std::vector<AliasRequest>& requests);

}
