// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

// Tests what a thread runs while it waits for a job, that frame jobs go before other work, that routed messages reach
// only their targets, and the frame timings' sums.

#include <algorithm>
#include <atomic>
#include <chrono>
#include <string>
#include <thread>
#include <vector>
#include "SceneRig.h"
#include "Verify.h"
#include "xgFrameTimings.h"
#include "xgJobs.h"
#include "xgMessenger.h"
#include "xgModules.h"
#include "xgRoute.h"
#include "xgScriptMessage.h"
#include "xgScriptModule.h"

using namespace xg;

namespace
{
    struct Work
    {
        std::atomic<bool>* Gate = nullptr;
        std::atomic<int> Ran = 0;
        std::atomic<int> RanOnMain = 0;
        std::thread::id Main = std::this_thread::get_id();
    };

    void RunWork(void* user)
    {
        auto* work = static_cast<Work*>(user);
        while (work->Gate && !work->Gate->load())
            std::this_thread::sleep_for(std::chrono::milliseconds(1));
        if (std::this_thread::get_id() == work->Main)
            ++work->RanOnMain;
        ++work->Ran;
    }

    JobHandle Schedule(JobSystem* jobs, JobQueue queue, Work& work, std::vector<JobHandle> dependencies = {}, void (*run)(void*) = &RunWork)
    {
        const JobDesc desc = { run, &work, dependencies.data(), static_cast<uint32_t>(dependencies.size()), queue, 0 };
        return jobs->Schedule(&desc);
    }

    // Every worker is held by a build, more builds and a main-thread job wait in line, and the frame waits for its own work.
    void TestFrameWaits(JobSystem* jobs)
    {
        std::atomic<bool> gate = false;
        Work busy, builds, continuation, frame;
        busy.Gate = &gate;
        std::vector<JobHandle> held;
        for (uint32_t i = 0; i < jobs->WorkerCount(); ++i)
            held.push_back(Schedule(jobs, JobQueue::Worker, busy));
        for (int i = 0; i < 8; ++i)
            held.push_back(Schedule(jobs, JobQueue::Worker, builds));
        held.push_back(Schedule(jobs, JobQueue::Main, continuation));

        std::vector<JobHandle> ranges;
        for (int i = 0; i < 16; ++i)
            ranges.push_back(Schedule(jobs, JobQueue::Frame, frame));
        for (const JobHandle range : ranges)
            jobs->Wait(range);
        XG_VERIFY("frame jobs finish while every worker is busy", frame.Ran == 16 && busy.Ran == 0);
        XG_VERIFY("waiting for them runs no queued build", builds.RanOnMain == 0);
        XG_VERIFY("waiting for them runs no main-thread job", continuation.Ran == 0);

        gate = true;
        for (const JobHandle handle : held)
            jobs->Wait(handle);
        XG_CHECK(builds.Ran == 8 && continuation.Ran == 1);
    }

    void TestDependencies(JobSystem* jobs)
    {
        std::atomic<bool> gate = false;
        Work busy, other, first, second, third;
        busy.Gate = &gate;
        std::vector<JobHandle> held;
        for (uint32_t i = 0; i < jobs->WorkerCount(); ++i)
            held.push_back(Schedule(jobs, JobQueue::Worker, busy));
        held.push_back(Schedule(jobs, JobQueue::Worker, other));
        const JobHandle a = Schedule(jobs, JobQueue::Worker, first);
        const JobHandle b = Schedule(jobs, JobQueue::Main, second, { a });
        const JobHandle c = Schedule(jobs, JobQueue::Worker, third, { b });
        jobs->Wait(c);
        XG_VERIFY("a wait runs what the job depends on", first.RanOnMain == 1 && second.RanOnMain == 1 && third.RanOnMain == 1);
        XG_VERIFY("and nothing else", other.Ran == 0);
        gate = true;
        for (const JobHandle handle : held)
            jobs->Wait(handle);
    }

    struct Build
    {
        JobSystem* Jobs = nullptr;
        std::atomic<bool> Started = false;
        Work OnMain;
        Work Finish;
    };

    // The asset build's shape: a worker waits for a main-thread job while the main thread waits for the build.
    void TestWorkerNeedsMain(JobSystem* jobs)
    {
        Build build;
        build.Jobs = jobs;
        const JobDesc desc = { [](void* user) {
            auto* self = static_cast<Build*>(user);
            self->Started = true;
            self->Jobs->Wait(Schedule(self->Jobs, JobQueue::Main, self->OnMain));
        }, &build, nullptr, 0, JobQueue::Worker, 0 };
        const JobHandle work = jobs->Schedule(&desc);
        while (!build.Started)
            std::this_thread::yield();
        const JobHandle done = Schedule(jobs, JobQueue::Main, build.Finish, { work });
        jobs->Wait(done);
        XG_VERIFY("the main thread runs the job a worker it waits for needs", build.OnMain.RanOnMain == 1 && build.Finish.RanOnMain == 1);
    }

    // Many small graphs from several threads at once.
    void TestStress(JobSystem* jobs)
    {
        Work work;
        constexpr int Rounds = 400;
        auto round = [&] {
            for (int i = 0; i < Rounds; ++i)
            {
                const JobHandle a = Schedule(jobs, i % 2 ? JobQueue::Frame : JobQueue::Worker, work);
                const JobHandle b = Schedule(jobs, JobQueue::Frame, work, { a });
                const JobHandle c = Schedule(jobs, JobQueue::Worker, work, { a, b });
                jobs->Wait(i % 3 ? c : b);
                jobs->Wait(c);
            }
        };
        std::vector<std::thread> threads;
        for (int i = 0; i < 3; ++i)
            threads.emplace_back(round);
        round();
        for (std::thread& thread : threads)
            thread.join();
        jobs->WaitIdle();
        XG_CHECK(work.Ran == Rounds * 3 * 4);
    }

    class Listener final : public ScriptModule
    {
    public:
        Listener(const char* id, uint32_t moduleId, std::vector<std::string>& heard)
            : ScriptModule(id, moduleId, nullptr, "core"), _heard(heard) {}
        bool Init(ScriptEngine*) override { return true; }
        void Update(float) override {}
        void Shutdown() override {}
        bool IsValid() const override { return true; }
        void OnMessage(const ScriptMessage&) override { _heard.push_back(GetId()); }
        SceneGraph* GetSceneGraph() override { return nullptr; }

    private:
        std::vector<std::string>& _heard;
    };

    // The export C# sends through.
    void TestRoutes(verify::SceneRig& rig)
    {
        const ModuleHandle module = LoadModule("xgScriptNative.dll");
        using SendRoute = void (*)(ScriptEngine*, const char*, const void*, uint32_t, int, Route);
        const auto send = module ? reinterpret_cast<SendRoute>(GetSymbol(module, "XG_SendMessageToEngine_Route")) : nullptr;
        if (!XG_VERIFY("xgScriptNative exports the routed send", send != nullptr))
            return;

        Engine& engine = rig.GetEngine();
        std::vector<std::string> heard;
        const auto add = [&](const char* id, ScriptModule* parent) {
            auto* listener = new Listener(id, engine.AllocateModuleId(), heard);
            XG_CHECK(engine.AddExternalScriptModule(listener, parent));
            return static_cast<ScriptModule*>(listener);
        };
        ScriptModule* parent = add("parent", nullptr);
        ScriptModule* sender = add("sender", parent);
        add("brother", parent);
        add("child", sender);
        add("stranger", nullptr);
        const auto reached = [&](const Route& route) {
            heard.clear();
            send(&engine, "Test", "{}", 2, static_cast<int>(sender->GetModuleId()), route);
            std::sort(heard.begin(), heard.end());
            return heard;
        };
        using Names = std::vector<std::string>;
        XG_VERIFY("Direct reaches one module", reached(Route::Direct("stranger")) == Names{ "stranger" });
        XG_VERIFY("Direct to an unknown module reaches none", reached(Route::Direct("nobody")).empty());
        XG_VERIFY("Children reaches the subtree", reached(Route::ChildrenOf("sender")) == Names{ "child" });
        XG_VERIFY("Siblings reaches the siblings", reached(Route::SiblingsOf("sender")) == Names{ "brother" });
        XG_VERIFY("Parents reaches the parents", reached(Route::ParentOf("sender")) == Names{ "parent" });
        XG_VERIFY("a route without an id reaches none", reached(Route::Direct(nullptr)).empty());
        engine.RemoveScriptModule("stranger");
        engine.RemoveScriptModule("parent");
        UnloadModule(module);
    }

    void TestTimings(Engine& engine)
    {
        FrameTimings* timings = engine.GetFrameTimings();
        const uint32_t stage = timings->Register(FrameTimeKind::Stage, "Stage", 0);
        const uint32_t step = timings->Register(FrameTimeKind::Update, "Step", 7);
        XG_CHECK(timings->Register(FrameTimeKind::Update, "Step", 7) == step && timings->Register(FrameTimeKind::Update, "Step", 8) != step);
        FrameTimeInfo info = {};
        XG_CHECK(timings->Get(step - 1, &info) && std::string(info.Name) == "Step" && info.Stage == stage && info.ModuleId == 7);
        timings->Add(step, 5.0, 1);
        XG_VERIFY("nothing is measured while the timings are off", !timings->IsOn() && timings->GetFrames() == 0 && info.LastMs == 0.0);
        XG_CHECK(!timings->Get(timings->GetCount(), &info));
    }

    void RunJobs()
    {
        verify::SceneRig rig({});
        JobSystem* jobs = rig.GetEngine().GetSubsystem<JobSystem>();
        TestFrameWaits(jobs);
        TestDependencies(jobs);
        for (int i = 0; i < 50; ++i)
            TestWorkerNeedsMain(jobs);
        TestStress(jobs);
        TestRoutes(rig);
        TestTimings(rig.GetEngine());
    }

    verify::VerifyGroup _jobs("jobs", RunJobs);
}
