// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// The engine systems that prepare a frame for the renderer, as steps that say what they read and write. Main steps run in
// the order they were added. A worker step runs next to them as soon as no unfinished step before it touches the same data.
#pragma once
#include <functional>
#include <vector>
#include "xgBase.h"
#include "xgFrameTimings.h"
#include "xgJobs.h"

namespace xg
{
    enum FrameData : uint32_t
    {
        FrameData_Transforms = 1u << 0,
        FrameData_MeshRenderers = 1u << 1,
        FrameData_Archetypes = 1u << 2,
        FrameData_LightComponents = 1u << 3,
        FrameData_LightList = 1u << 4,
        FrameData_DrawList = 1u << 5,
        FrameData_Resources = 1u << 6,
        // The renderer's side of the scene; only main steps may write it.
        FrameData_RenderScene = 1u << 7,
        FrameData_Moods = 1u << 8,
        FrameData_Physics = 1u << 9,
        FrameData_Audio = 1u << 10,
        FrameData_UI = 1u << 11,
    };

    struct FrameStep
    {
        const char* Name = nullptr;
        uint32_t Reads = 0;
        uint32_t Writes = 0;
        std::function<void()> Run;
        // Worker steps only, both on the main thread: Prepare returns whether the work is worth a worker (false runs it at
        // the step's place), Finish runs at the step's place.
        std::function<bool()> Prepare;
        std::function<void()> Finish;
    };

    class FrameSteps
    {
    public:
        void Add(FrameStep step);
        // At the start of a frame; also where a step may use ForEachBatch.
        void Use(JobSystem* jobs, FrameTimings* timings);
        void Run();
        void Clear();

        // Calls work(begin, end) for all of count, on workers and this thread, and waits. For a running main step.
        template <typename Work>
        void ForEachBatch(uint32_t count, uint32_t size, const Work& work)
        {
            RunBatches(count, size, [](const void* user, uint32_t begin, uint32_t end) { (*static_cast<const Work*>(user))(begin, end); }, &work);
        }
        bool HasWorkers() const { return _jobs != nullptr; }

    private:
        using BatchFn = void (*)(const void* user, uint32_t begin, uint32_t end);

        struct State
        {
            FrameSteps* Owner = nullptr;
            uint32_t Index = 0;
            uint32_t TimingId = 0;
            JobHandle Job = 0;
            bool Launched = false;
            bool Done = false;
            int64_t Start = 0;
            int64_t End = 0;
        };

        struct Batch
        {
            FrameSteps* Owner = nullptr;
            BatchFn Run = nullptr;
            const void* User = nullptr;
            uint32_t Begin = 0;
            uint32_t End = 0;
        };

        void RunBatches(uint32_t count, uint32_t size, BatchFn run, const void* user);
        void LaunchReady();
        void Join(uint32_t index);
        bool DependsOn(uint32_t later, uint32_t earlier) const;
        void Record(State& state, int64_t start, int64_t end);
        static void RunOnWorker(void* user);
        static void RunBatch(void* user);

        std::vector<FrameStep> _steps;
        std::vector<State> _states;
        std::vector<Batch> _batches;
        std::vector<JobHandle> _batchJobs;
        JobSystem* _jobs = nullptr;
        FrameTimings* _timings = nullptr;
        uint32_t _current = 0;
        bool _spans = false;
    };
}
