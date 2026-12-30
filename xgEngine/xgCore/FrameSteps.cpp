// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "pch.h"
#include "FrameSteps.h"
#include <algorithm>

namespace xg
{
    void FrameSteps::Add(FrameStep step)
    {
        _steps.push_back(std::move(step));
    }

    void FrameSteps::Clear()
    {
        _steps.clear();
        _states.clear();
        _batches.clear();
    }

    void FrameSteps::Use(JobSystem* jobs, FrameTimings* timings)
    {
        _jobs = jobs && jobs->WorkerCount() > 0 ? jobs : nullptr;
        _timings = timings && timings->IsOn() ? timings : nullptr;
        _spans = _timings && _timings->AreSpansOn();
    }

    bool FrameSteps::DependsOn(uint32_t later, uint32_t earlier) const
    {
        const FrameStep& a = _steps[earlier];
        const FrameStep& b = _steps[later];
        return (a.Writes & (b.Reads | b.Writes)) != 0 || (a.Reads & b.Writes) != 0;
    }

    void FrameSteps::Run()
    {
        const uint32_t count = static_cast<uint32_t>(_steps.size());
        _states.assign(count, {});
        for (uint32_t i = 0; i < count; ++i)
        {
            _states[i].Owner = this;
            _states[i].Index = i;
            if (_timings)
                _states[i].TimingId = _timings->Register(FrameTimeKind::System, _steps[i].Name, 0);
        }
        for (uint32_t i = 0; i < count; ++i)
        {
            LaunchReady();
            for (uint32_t before = 0; before < i; ++before)
                if (_states[before].Job != 0 && DependsOn(i, before))
                    Join(before);
            State& state = _states[i];
            const FrameStep& step = _steps[i];
            _current = i;
            if (state.Job != 0)
            {
                Join(i);
            }
            else if (!state.Launched)
            {
                const int64_t start = FrameTimeNow();
                if (step.Prepare)
                    step.Prepare();
                step.Run();
                Record(state, start, FrameTimeNow());
            }
            if (step.Finish)
            {
                const int64_t start = FrameTimeNow();
                step.Finish();
                Record(state, start, FrameTimeNow());
            }
            state.Done = true;
        }
    }

    void FrameSteps::LaunchReady()
    {
        for (uint32_t i = 0; _jobs && i < _steps.size(); ++i)
        {
            State& state = _states[i];
            if (!_steps[i].Prepare || state.Launched || state.Done)
                continue;
            bool ready = true;
            for (uint32_t before = 0; before < i && ready; ++before)
                ready = _states[before].Done || !DependsOn(i, before);
            if (!ready || !_steps[i].Prepare())
                continue;
            state.Launched = true;
            const JobDesc job = { &RunOnWorker, &state, nullptr, 0, JobQueue::Frame, 0 };
            state.Job = _jobs->Schedule(&job);
            if (state.Job == 0)
                RunOnWorker(&state);
        }
    }

    void FrameSteps::RunOnWorker(void* user)
    {
        State& state = *static_cast<State*>(user);
        state.Start = FrameTimeNow();
        state.Owner->_steps[state.Index].Run();
        state.End = FrameTimeNow();
        if (state.Owner->_spans)
            state.Owner->_timings->AddSpan(state.TimingId, state.Start, state.End);
    }

    void FrameSteps::Join(uint32_t index)
    {
        State& state = _states[index];
        _jobs->Wait(state.Job);
        state.Job = 0;
        if (_timings)
            _timings->Add(state.TimingId, static_cast<double>(state.End - state.Start) * 1e-6, 0);
    }

    void FrameSteps::Record(State& state, int64_t start, int64_t end)
    {
        if (!_timings)
            return;
        _timings->Add(state.TimingId, static_cast<double>(end - start) * 1e-6, 0);
        if (_spans)
            _timings->AddSpan(state.TimingId, start, end);
    }

    void FrameSteps::RunBatches(uint32_t count, uint32_t size, BatchFn run, const void* user)
    {
        const uint32_t step = (std::max)(size, 1u);
        if (!_jobs || count <= step)
        {
            if (count > 0)
                run(user, 0, count);
            return;
        }
        _batches.clear();
        for (uint32_t begin = 0; begin < count; begin += step)
            _batches.push_back({ this, run, user, begin, (std::min)(begin + step, count) });
        _batchJobs.clear();
        for (Batch& batch : _batches)
        {
            const JobDesc job = { &RunBatch, &batch, nullptr, 0, JobQueue::Frame, 0 };
            _batchJobs.push_back(_jobs->Schedule(&job));
            if (_batchJobs.back() == 0)
                RunBatch(&batch);
        }
        for (const JobHandle job : _batchJobs)
            _jobs->Wait(job);
    }

    void FrameSteps::RunBatch(void* user)
    {
        const Batch& batch = *static_cast<Batch*>(user);
        const int64_t start = batch.Owner->_spans ? FrameTimeNow() : 0;
        batch.Run(batch.User, batch.Begin, batch.End);
        if (batch.Owner->_spans)
            batch.Owner->_timings->AddSpan(batch.Owner->_states[batch.Owner->_current].TimingId, start, FrameTimeNow());
    }
}
