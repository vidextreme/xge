// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#pragma once
#include <atomic>
#include <cstdint>

namespace xg
{
    // Keeps main-thread code from changing data that worker steps of the Dispatch Graph are using: it waits for them.
    // Costs one load while nothing runs on workers.
    class DispatchGuard
    {
    public:
        static void Enter()
        {
            if (_inFlight.load(std::memory_order_relaxed) != 0)
                Wait(false);
        }

        // For transforms, which only data updates may read on workers.
        static void EnterTransforms()
        {
            if (_dataInFlight.load(std::memory_order_relaxed) != 0)
                Wait(true);
        }

        static std::atomic<int32_t> _inFlight;
        // Those of them that are data updates (DispatchThread::Worker).
        static std::atomic<int32_t> _dataInFlight;

    private:
        static void Wait(bool dataOnly);
    };
}
