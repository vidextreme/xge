// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// Stage preview cuts: a view can run its render features (in run order: gap, then order within the gap) only up to one
// of them, without it (Before) or with it (After), to show the frame at that stage. The base pipeline's own features
// always run, so the view still ends in a displayable frame.
#pragma once
#include <cstddef>
#include <cstdint>

namespace xg::rg {

    enum class StageCutMode : uint32_t
    {
        None = 0,
        Before = 1,
        After = 2,
    };

    // How many of count features (idAt(i) = the id of the i-th in run order) run under a cut at feature: count when
    // there is no cut, or when feature isn't among them (missing is then true).
    template <typename IdAt>
    size_t StageCutEnd(size_t count, IdAt&& idAt, uint64_t feature, StageCutMode mode, bool& missing)
    {
        missing = false;
        if (mode == StageCutMode::None || feature == 0)
            return count;
        for (size_t i = 0; i < count; ++i)
        {
            if (idAt(i) == feature)
                return mode == StageCutMode::Before ? i : i + 1;
        }
        missing = true;
        return count;
    }

}
