// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// Stage preview cuts: a view can run its render features (in run order: gap, then order within the gap) only up to one
// of them, without it (Before) or with it (After), to show the frame at that stage, or only that one (Solo) or all but
// that one (Without). The base pipeline's own features always run, so the view still ends in a displayable frame.
#pragma once
#include <cstddef>
#include <cstdint>

namespace xg::rg {

    enum class StageCutMode : uint32_t
    {
        None = 0,
        Before = 1,
        After = 2,
        Solo = 3,
        Without = 4,
    };

    // The run-order index of the cut's feature among count features (idAt(i) = the i-th's id): count when there is no
    // cut, or when feature isn't among them (missing is then true).
    template <typename IdAt>
    size_t StageCutIndex(size_t count, IdAt&& idAt, uint64_t feature, StageCutMode mode, bool& missing)
    {
        missing = false;
        if (mode == StageCutMode::None || feature == 0)
            return count;
        for (size_t i = 0; i < count; ++i)
            if (idAt(i) == feature)
                return i;
        missing = true;
        return count;
    }

    // Whether the index-th feature runs under a cut whose feature is the cutIndex-th (StageCutIndex) of count.
    inline bool StageCutRuns(size_t index, size_t cutIndex, size_t count, StageCutMode mode)
    {
        if (cutIndex >= count)
            return true;
        switch (mode)
        {
        case StageCutMode::Before: return index < cutIndex;
        case StageCutMode::After: return index <= cutIndex;
        case StageCutMode::Solo: return index == cutIndex;
        case StageCutMode::Without: return index != cutIndex;
        default: return true;
        }
    }

    // How many of count features (idAt(i) = the id of the i-th in run order) run under a Before or After cut at
    // feature: count when there is no cut, or when feature isn't among them (missing is then true).
    template <typename IdAt>
    size_t StageCutEnd(size_t count, IdAt&& idAt, uint64_t feature, StageCutMode mode, bool& missing)
    {
        const size_t index = StageCutIndex(count, idAt, feature, mode, missing);
        if (index >= count)
            return count;
        return mode == StageCutMode::Before ? index : index + 1;
    }

}
