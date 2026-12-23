// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "pch.h"
#include "SoftwareDriverThreads.h"
#include "xgLog.h"

#if !XG_PLATFORM_WINDOWS
#include <algorithm>
#include <chrono>
#include <cstdlib>
#include <semaphore>
#include <string>
#include <thread>
#include <vector>
#endif

namespace xg::rhi {
#if XG_PLATFORM_WINDOWS
    void LimitSoftwareDriverThreads() {}
#else
    namespace
    {
        constexpr const char* ThreadsVariable = "LP_NUM_THREADS";
        // The driver never starts more.
        constexpr uint32_t MaxThreads = 16;
        // The fastest in Play mode on a virtual machine with 16 cores where waking them took 1 to 2 ms.
        constexpr uint32_t FewThreads = 3;
        // A frame has 10 to 40 render passes, so this much per pass is noticeable.
        constexpr double SlowWakeMs = 0.3;

        // The median time to wake count sleeping threads and hear back from all of them. The pause between rounds is long
        // enough for the threads to fall asleep again.
        double WakeMs(uint32_t count)
        {
            constexpr int Rounds = 15;
            struct Worker
            {
                std::binary_semaphore Go{ 0 };
                std::thread Thread;
            };
            std::counting_semaphore<> done{ 0 };
            std::vector<Worker> workers(count);
            for (Worker& worker : workers)
                worker.Thread = std::thread([&worker, &done] {
                    for (int round = 0; round < Rounds; ++round)
                    {
                        worker.Go.acquire();
                        done.release();
                    }
                });
            double times[Rounds];
            for (double& time : times)
            {
                std::this_thread::sleep_for(std::chrono::microseconds(200));
                const auto start = std::chrono::steady_clock::now();
                for (Worker& worker : workers)
                    worker.Go.release();
                for (uint32_t i = 0; i < count; ++i)
                    done.acquire();
                time = std::chrono::duration<double, std::milli>(std::chrono::steady_clock::now() - start).count();
            }
            for (Worker& worker : workers)
                worker.Thread.join();
            std::nth_element(times, times + Rounds / 2, times + Rounds);
            return times[Rounds / 2];
        }
    }

    void LimitSoftwareDriverThreads()
    {
        const uint32_t threads = (std::min)(std::thread::hardware_concurrency(), MaxThreads);
        if (threads <= FewThreads || std::getenv(ThreadsVariable))
            return;
        const double wake = WakeMs(threads);
        if (wake < SlowWakeMs)
            return;
        setenv(ThreadsVariable, std::to_string(FewThreads).c_str(), 0);
        xg::Log(xg::MessageType::Info, "RendererVulkan: waking %u threads takes %.1f ms here; a CPU driver gets %u (set %s to choose)", threads, wake, FewThreads, ThreadsVariable);
    }
#endif

} // namespace xg::rhi
