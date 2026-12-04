// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "graph/TransientAliasing.h"
#include <algorithm>

namespace xg::rg {

    namespace
    {
        uint64_t AlignUp(uint64_t value, uint64_t alignment)
        {
            return alignment > 1 ? (value + alignment - 1) / alignment * alignment : value;
        }

        bool Overlaps(const AliasRequest& a, const AliasRequest& b)
        {
            return a.First <= b.Last && b.First <= a.Last;
        }
    }

    AliasPlan PlanAliasing(const std::vector<AliasRequest>& requests)
    {
        AliasPlan plan;
        plan.Placements.resize(requests.size());

        std::vector<uint32_t> order(requests.size());
        for (uint32_t i = 0; i < order.size(); ++i)
            order[i] = i;
        std::stable_sort(order.begin(), order.end(), [&](uint32_t a, uint32_t b) {
            if (requests[a].Size != requests[b].Size)
                return requests[a].Size > requests[b].Size;
            return requests[a].First < requests[b].First;
        });

        struct Range
        {
            uint64_t Begin = 0;
            uint64_t End = 0;
        };
        std::vector<uint32_t> placed;
        std::vector<Range> taken;
        for (uint32_t index : order)
        {
            const AliasRequest& request = requests[index];
            plan.RequestedBytes += request.Size;
            if (request.Size == 0)
                continue;

            uint32_t heap = 0;
            while (heap < plan.Heaps.size() && plan.Heaps[heap].TypeBits != request.TypeBits)
                ++heap;
            if (heap == plan.Heaps.size())
                plan.Heaps.push_back({ request.TypeBits, 0 });

            taken.clear();
            for (uint32_t other : placed)
            {
                if (plan.Placements[other].Heap == heap && Overlaps(request, requests[other]))
                    taken.push_back({ plan.Placements[other].Offset, plan.Placements[other].Offset + requests[other].Size });
            }
            std::sort(taken.begin(), taken.end(), [](const Range& a, const Range& b) { return a.Begin < b.Begin; });

            uint64_t offset = 0;
            for (const Range& range : taken)
            {
                const uint64_t aligned = AlignUp(offset, request.Alignment);
                if (aligned + request.Size <= range.Begin)
                    break;
                offset = (std::max)(offset, range.End);
            }
            offset = AlignUp(offset, request.Alignment);

            plan.Placements[index] = { heap, offset };
            plan.Heaps[heap].Size = (std::max)(plan.Heaps[heap].Size, offset + request.Size);
            placed.push_back(index);
        }
        for (const AliasHeap& heap : plan.Heaps)
            plan.PlacedBytes += heap.Size;
        return plan;
    }

}
