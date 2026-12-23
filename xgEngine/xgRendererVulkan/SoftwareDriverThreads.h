// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#pragma once

namespace xg::rhi {

    // Mesa's CPU driver wakes all its threads for every render pass and waits for them. Where waking threads is slow, as
    // in many virtual machines, that takes longer than the drawing. This measures it and, if so, asks the driver for fewer
    // threads (LP_NUM_THREADS, unless it's set already). Call it before Vulkan starts; GPU drivers ignore it.
    void LimitSoftwareDriverThreads();

} // namespace xg::rhi
