// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "pch.h"
#include "JobSystemImpl.h"
#include "FrameTimingsImpl.h"
#include <algorithm>
#include <chrono>
#include "xgLog.h"

namespace xg
{
    namespace
    {
        JobHandle MakeHandle(uint32_t index, uint32_t generation)
        {
            return (static_cast<uint64_t>(generation) << 32) | static_cast<uint64_t>(index + 1);
        }

        // The job this thread runs, and the job system it belongs to.
        struct RunningJob
        {
            const JobSystem* System = nullptr;
            JobHandle Job = 0;
        };
        thread_local RunningJob _running;
    }

    JobSystemImpl::JobSystemImpl(uint32_t workerCount)
        : _mainThread(std::this_thread::get_id())
    {
        Start(workerCount);
    }

    void JobSystemImpl::SetWorkerCount(uint32_t workerCount)
    {
        Shutdown();
        _stopping = false;
        Start(workerCount);
    }

    void JobSystemImpl::Start(uint32_t workerCount)
    {
        if (workerCount == 0)
        {
            const uint32_t hardware = std::thread::hardware_concurrency();
            workerCount = hardware > 1 ? hardware - 1 : 1;
        }
        _workers.reserve(workerCount);
        for (uint32_t i = 0; i < workerCount; ++i)
            _workers.emplace_back([this, i] { WorkerLoop(i); });
    }

    JobSystemImpl::~JobSystemImpl()
    {
        Shutdown();
    }

    void JobSystemImpl::Shutdown()
    {
        if (_workers.empty())
            return;
        if (IsMainThread())
            WaitIdle();
        {
            std::lock_guard<std::mutex> lock(_mutex);
            _stopping = true;
        }
        _workAvailable.notify_all();
        for (std::thread& worker : _workers)
            worker.join();
        _workers.clear();
    }

    bool JobSystemImpl::IsMainThread() const
    {
        return std::this_thread::get_id() == _mainThread;
    }

    uint32_t JobSystemImpl::WorkerCount() const
    {
        return static_cast<uint32_t>(_workers.size());
    }

    JobHandle JobSystemImpl::Schedule(const JobDesc* desc)
    {
        if (!desc || !desc->Run || (desc->DependencyCount != 0 && !desc->Dependencies))
            return 0;
        std::unique_lock<std::mutex> lock(_mutex);
        if (_stopping)
        {
            xg::Log(xg::MessageType::Warning, "[Jobs] Schedule after shutdown ignored");
            return 0;
        }
        uint32_t index;
        if (!_free.empty())
        {
            index = _free.back();
            _free.pop_back();
        }
        else
        {
            index = static_cast<uint32_t>(_jobs.size());
            _jobs.emplace_back();
        }
        Job& job = _jobs[index];
        job.Run = desc->Run;
        job.User = desc->User;
        job.Queue = desc->Queue;
        job.Module = desc->Module;
        job.Remaining = 0;
        job.Status = State::Waiting;
        job.Dependents.clear();
        job.Dependencies.clear();
        job.WaitingOn = 0;
        for (uint32_t i = 0; i < desc->DependencyCount; ++i)
        {
            const JobHandle dependency = desc->Dependencies[i];
            if (IsDoneLocked(dependency))
                continue;
            _jobs[static_cast<uint32_t>(dependency) - 1].Dependents.push_back(index);
            _jobs[index].Dependencies.push_back(dependency);
            ++_jobs[index].Remaining;
        }
        ++_pending;
        ++_moduleJobs[desc->Module];
        const JobHandle handle = MakeHandle(index, _jobs[index].Generation);
        if (_jobs[index].Remaining == 0)
            MakeReady(index);
        lock.unlock();
        _workAvailable.notify_one();
        return handle;
    }

    void JobSystemImpl::MakeReady(uint32_t index)
    {
        Job& job = _jobs[index];
        job.Status = State::Ready;
        QueueOf(job.Queue).push_back(index);
        if (job.Queue != JobQueue::Worker)
            _jobDone.notify_all();
    }

    std::deque<uint32_t>& JobSystemImpl::QueueOf(JobQueue queue)
    {
        switch (queue)
        {
        case JobQueue::Main:  return _mainQueue;
        case JobQueue::Frame: return _frameQueue;
        default:              return _workerQueue;
        }
    }

    bool JobSystemImpl::IsDoneLocked(JobHandle handle) const
    {
        const uint32_t slot = static_cast<uint32_t>(handle);
        if (slot == 0 || slot > _jobs.size())
            return true;
        const Job& job = _jobs[slot - 1];
        return job.Status == State::Free || job.Generation != static_cast<uint32_t>(handle >> 32);
    }

    bool JobSystemImpl::IsDone(JobHandle handle) const
    {
        std::lock_guard<std::mutex> lock(_mutex);
        return IsDoneLocked(handle);
    }

    void JobSystemImpl::Execute(std::unique_lock<std::mutex>& lock, uint32_t index)
    {
        Job& job = _jobs[index];
        job.Status = State::Running;
        void (*run)(void*) = job.Run;
        void* user = job.User;
        const RunningJob outer = _running;
        _running = { this, MakeHandle(index, job.Generation) };
        lock.unlock();
        try
        {
            run(user);
        }
        catch (...)
        {
            xg::Log(xg::MessageType::Error, "[Jobs] a job threw an exception; jobs must not throw");
        }
        lock.lock();
        _running = outer;

        Job& done = _jobs[index];
        std::vector<uint32_t> dependents;
        dependents.swap(done.Dependents);
        done.Dependencies.clear();
        done.WaitingOn = 0;
        const uint32_t module = done.Module;
        done.Status = State::Free;
        done.Run = nullptr;
        done.User = nullptr;
        if (++done.Generation == 0)
            done.Generation = 1;
        _free.push_back(index);
        for (uint32_t dependent : dependents)
        {
            if (--_jobs[dependent].Remaining == 0)
                MakeReady(dependent);
        }
        --_pending;
        auto found = _moduleJobs.find(module);
        if (found != _moduleJobs.end() && --found->second == 0)
            _moduleJobs.erase(found);
        _jobDone.notify_all();
        if (!dependents.empty())
            _workAvailable.notify_all();
    }

    bool JobSystemImpl::TryRunOne(std::unique_lock<std::mutex>& lock, bool allowMain)
    {
        return (allowMain && TakeFront(lock, _mainQueue)) || TakeFront(lock, _frameQueue) || TakeFront(lock, _workerQueue);
    }

    bool JobSystemImpl::TakeFront(std::unique_lock<std::mutex>& lock, std::deque<uint32_t>& queue)
    {
        if (queue.empty())
            return false;
        const uint32_t index = queue.front();
        queue.pop_front();
        Execute(lock, index);
        return true;
    }

    // Walks from the job to everything that has to finish first: unfinished dependencies and, for a running job, the job
    // its thread waits for. Runs the first ready one this thread may run.
    bool JobSystemImpl::TryRunNeeded(std::unique_lock<std::mutex>& lock, JobHandle handle, bool allowMain)
    {
        bool frame = false;
        _needed.clear();
        _needed.push_back(handle);
        for (size_t next = 0; next < _needed.size(); ++next)
        {
            if (IsDoneLocked(_needed[next]))
                continue;
            const uint32_t index = static_cast<uint32_t>(_needed[next]) - 1;
            const Job& job = _jobs[index];
            frame |= job.Queue == JobQueue::Frame;
            if (job.Status == State::Ready)
            {
                if (job.Queue == JobQueue::Main && !allowMain)
                    continue;
                std::deque<uint32_t>& queue = QueueOf(job.Queue);
                queue.erase(std::find(queue.begin(), queue.end(), index));
                Execute(lock, index);
                return true;
            }
            const auto need = [this](JobHandle needed) {
                if (needed != 0 && std::find(_needed.begin(), _needed.end(), needed) == _needed.end())
                    _needed.push_back(needed);
            };
            need(job.WaitingOn);
            for (const JobHandle dependency : job.Dependencies)
                need(dependency);
        }
        return frame && TakeFront(lock, _frameQueue);
    }

    void JobSystemImpl::WorkerLoop(uint32_t index)
    {
        FrameTimingsImpl::SetThreadLane(index + 1);
        std::unique_lock<std::mutex> lock(_mutex);
        for (;;)
        {
            _workAvailable.wait(lock, [this] { return _stopping || !_frameQueue.empty() || !_workerQueue.empty(); });
            if (_frameQueue.empty() && _workerQueue.empty())
                return;
            TryRunOne(lock, false);
        }
    }

    template <typename Done>
    void JobSystemImpl::WaitUntil(Done done)
    {
        const bool main = IsMainThread();
        std::unique_lock<std::mutex> lock(_mutex);
        while (!done())
        {
            if (TryRunOne(lock, main))
                continue;
            _jobDone.wait_for(lock, std::chrono::milliseconds(2));
        }
    }

    void JobSystemImpl::Wait(JobHandle handle)
    {
        const bool main = IsMainThread();
        const uint32_t waiter = _running.System == this ? static_cast<uint32_t>(_running.Job) : 0;
        std::unique_lock<std::mutex> lock(_mutex);
        const JobHandle outer = waiter != 0 ? _jobs[waiter - 1].WaitingOn : 0;
        while (!IsDoneLocked(handle))
        {
            if (waiter != 0 && _jobs[waiter - 1].WaitingOn != handle)
            {
                _jobs[waiter - 1].WaitingOn = handle;
                _jobDone.notify_all();
            }
            if (!TryRunNeeded(lock, handle, main))
                _jobDone.wait_for(lock, std::chrono::milliseconds(2));
        }
        if (waiter != 0)
            _jobs[waiter - 1].WaitingOn = outer;
    }

    void JobSystemImpl::WaitModule(uint32_t moduleId)
    {
        WaitUntil([&] { return _moduleJobs.find(moduleId) == _moduleJobs.end(); });
    }

    void JobSystemImpl::WaitIdle()
    {
        WaitUntil([&] { return _pending == 0; });
    }

    int32_t JobSystemImpl::PumpMain(float budgetSeconds)
    {
        using Clock = std::chrono::steady_clock;
        const Clock::time_point start = Clock::now();
        int32_t ran = 0;
        std::unique_lock<std::mutex> lock(_mutex);
        while (!_mainQueue.empty())
        {
            if (ran > 0 && budgetSeconds > 0.0f && std::chrono::duration<float>(Clock::now() - start).count() >= budgetSeconds)
                break;
            const uint32_t index = _mainQueue.front();
            _mainQueue.pop_front();
            Execute(lock, index);
            ++ran;
        }
        return ran;
    }
}
