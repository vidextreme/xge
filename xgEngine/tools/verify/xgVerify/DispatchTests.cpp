// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

// Tests the Dispatch Graph: the order of groups and steps, refused links, worker steps that overlap or don't, waits
// before shared data changes, messages between groups, and results that don't depend on the number of workers.

#include <algorithm>
#include <atomic>
#include <chrono>
#include <cstring>
#include <string>
#include <thread>
#include <vector>
#include "SceneRig.h"
#include "Verify.h"
#include "xgDispatch.h"
#include "xgFrameTimings.h"
#include "xgMessenger.h"
#include "xgRoute.h"
#include "xgScriptMessage.h"
#include "xgScriptModule.h"

using namespace xg;

namespace
{
    using Names = std::vector<std::string>;

    struct GroupDef
    {
        std::string Name;
        Names After;
        uint32_t Flags = 0;
        DispatchFlow Flow = DispatchFlow::BeforePhysics;
    };

    std::string SetGroups(DispatchGraph* graph, const std::vector<GroupDef>& defs)
    {
        std::vector<std::vector<const char*>> after(defs.size());
        std::vector<DispatchGroupDesc> groups;
        for (size_t i = 0; i < defs.size(); ++i)
        {
            for (const std::string& name : defs[i].After)
                after[i].push_back(name.c_str());
            groups.push_back({ defs[i].Name.c_str(), after[i].data(), static_cast<uint32_t>(after[i].size()), defs[i].Flow, defs[i].Flags, 0u });
        }
        char error[256] = {};
        const bool ok = graph->SetGroups(groups.data(), static_cast<uint32_t>(groups.size()), error, sizeof(error));
        return ok ? "" : error;
    }

    Names GroupNames(DispatchGraph* graph)
    {
        Names names;
        DispatchGroupInfo info = {};
        for (uint32_t i = 0; i < graph->GetGroupCount(); ++i)
            if (graph->GetGroup(i, &info))
                names.push_back(info.Name);
        return names;
    }

    constexpr uint32_t Off = static_cast<uint32_t>(DispatchGroupFlags::Off);
    constexpr uint32_t Parallel = static_cast<uint32_t>(DispatchGroupFlags::Parallel);
    constexpr uint32_t Fixed = static_cast<uint32_t>(DispatchStepFlags::Fixed);
    constexpr uint32_t Splits = static_cast<uint32_t>(DispatchStepFlags::Splits);

    struct Note
    {
        std::string Name;
        Names* Ran = nullptr;
    };

    void Write(void* user, const DispatchContext*)
    {
        const auto* note = static_cast<Note*>(user);
        note->Ran->push_back(note->Name);
    }

    uint32_t AddNote(DispatchGraph* graph, uint32_t module, Note& note, const char* group, uint32_t phase = 0, uint32_t flags = 0)
    {
        DispatchStepDesc desc = {};
        desc.Name = note.Name.c_str();
        desc.Group = group;
        desc.Function = &Write;
        desc.User = &note;
        desc.Phase = phase;
        desc.Flags = flags;
        return graph->AddStep(module, &desc);
    }

    void Frame(DispatchGraph* graph)
    {
        graph->RunFlow(DispatchFlow::BeforePhysics, 0.1f, 0.1f, nullptr, nullptr);
        graph->RunFixed(0.02f, nullptr, nullptr);
        graph->RunFlow(DispatchFlow::AfterPhysics, 0.1f, 0.1f, nullptr, nullptr);
    }

    void TestGroups(DispatchGraph* graph)
    {
        XG_VERIFY("a project without groups has Default", GroupNames(graph) == (Names{ "Default" }));
        XG_VERIFY("links set the order", SetGroups(graph, { { "Default" }, { "C", { "B" } }, { "B", { "A" } }, { "A", { "Default" } } }).empty()
            && GroupNames(graph) == (Names{ "Default", "A", "B", "C" }));
        XG_VERIFY("groups without a link keep the order they are listed in", SetGroups(graph, { { "Default" }, { "Y" }, { "X" } }).empty()
            && GroupNames(graph) == (Names{ "Default", "Y", "X" }));
        const std::string circle = SetGroups(graph, { { "Default" }, { "A", { "C" } }, { "B", { "A" } }, { "C", { "B" } } });
        XG_VERIFY("a circle is refused and named", circle.find("circle") != std::string::npos && circle.find("A") != std::string::npos
            && circle.find("B") != std::string::npos && circle.find("C") != std::string::npos);
        XG_VERIFY("a refused graph changes nothing", GroupNames(graph) == (Names{ "Default", "Y", "X" }));
        XG_CHECK(!SetGroups(graph, { { "A", { "A" } } }).empty());
        XG_CHECK(!SetGroups(graph, { { "A" }, { "A" } }).empty());
        XG_CHECK(!SetGroups(graph, { { "" } }).empty());
        XG_CHECK(!SetGroups(graph, { { "A", { "Nothing" } } }).empty());
        XG_VERIFY("a link between the flows is refused", !SetGroups(graph, { { "A" }, { "Late", { "A" }, 0, DispatchFlow::AfterPhysics } }).empty());
        XG_VERIFY("Default stays in the Before Physics flow", !SetGroups(graph, { { "Default", {}, 0, DispatchFlow::AfterPhysics } }).empty());
        DispatchGroupInfo info = {};
        XG_VERIFY("Default can't be off or parallel", SetGroups(graph, { { "Default", {}, Off | Parallel } }).empty() && graph->GetGroup(0, &info) && info.Flags == 0);
    }

    void TestOrder(DispatchGraph* graph, uint32_t module)
    {
        Names ran;
        Note a{ "a", &ran }, b{ "b", &ran }, c{ "c", &ran }, d{ "d", &ran }, fixedA{ "fixedA", &ran }, fixedB{ "fixedB", &ran }, late{ "late", &ran }, other{ "other", &ran };
        SetGroups(graph, {});
        AddNote(graph, module, b, nullptr, 1);
        AddNote(graph, module, a, nullptr);
        const uint32_t removed = AddNote(graph, module, c, "Later");
        AddNote(graph, module + 1000, other, nullptr);
        AddNote(graph, module, d, "First");
        AddNote(graph, module, fixedA, "Later", 0, Fixed);
        AddNote(graph, module, fixedB, "First", 0, Fixed);
        AddNote(graph, module, late, "Camera");
        Frame(graph);
        XG_VERIFY("without groups every step runs in Default, by phase, then as added, module by module",
            ran == (Names{ "a", "c", "d", "late", "b", "other", "fixedA", "fixedB" }));
        DispatchStepInfo info = {};
        bool found = false;
        for (uint32_t i = 0; i < graph->GetStepCount(); ++i)
            found |= graph->GetStep(i, &info) && std::string(info.Name) == "c" && std::string(info.Group) == "Default" && std::string(info.WantedGroup) == "Later";
        XG_VERIFY("a step of a missing group names the one it wants", found);

        SetGroups(graph, { { "Default", { "First" } }, { "Later", { "Default" } }, { "First" }, { "Camera", {}, 0, DispatchFlow::AfterPhysics } });
        ran.clear();
        Frame(graph);
        XG_VERIFY("steps run in the order of their groups, in each stage", ran == (Names{ "d", "a", "b", "other", "c", "fixedB", "fixedA", "late" }));
        SetGroups(graph, { { "Default" }, { "First", { "Later" } }, { "Later", { "Default" } }, { "Camera", {}, Off, DispatchFlow::AfterPhysics } });
        ran.clear();
        Frame(graph);
        XG_VERIFY("changed links change the order, and a group that is off doesn't run", ran == (Names{ "a", "b", "other", "c", "d", "fixedA", "fixedB" }));
        graph->RemoveStep(removed);
        ran.clear();
        Frame(graph);
        XG_CHECK(ran == (Names{ "a", "b", "other", "d", "fixedA", "fixedB" }));
        ran.clear();
        graph->RunFlow(DispatchFlow::BeforePhysics, 0.1f, 0.1f, [](void*, uint32_t id, float dt) { return id >= 1000 ? dt : -1.0f; }, nullptr);
        XG_VERIFY("a paused module's steps don't run", ran == (Names{ "other" }));
        graph->RemoveSteps(module);
        graph->RemoveSteps(module + 1000);
        XG_CHECK(graph->GetStepCount() == 0);
    }

    struct Hooks
    {
        std::string Name;
        Names* Ran = nullptr;
    };

    void TestModules(DispatchGraph* graph)
    {
        Names ran;
        Hooks one{ "1", &ran }, two{ "2", &ran };
        const auto add = [&](uint32_t module, Hooks& hooks) {
            DispatchModuleDesc desc = {};
            desc.User = &hooks;
            desc.Begin = [](void* user, float) { auto* h = static_cast<Hooks*>(user); h->Ran->push_back("begin" + h->Name); };
            desc.End = [](void* user, float) { auto* h = static_cast<Hooks*>(user); h->Ran->push_back("end" + h->Name); };
            graph->SetModule(module, &desc);
        };
        SetGroups(graph, {});
        add(9002, two);
        add(9001, one);
        Note a{ "a1", &ran }, b{ "a2", &ran }, late{ "late1", &ran };
        AddNote(graph, 9002, b, nullptr);
        AddNote(graph, 9001, a, nullptr);
        AddNote(graph, 9001, late, "Late");
        graph->RunFlow(DispatchFlow::BeforePhysics, 0.1f, 0.1f, nullptr, nullptr);
        XG_VERIFY("without groups one module finishes before the next begins", ran == (Names{ "begin1", "a1", "late1", "end1", "begin2", "a2", "end2" }));
        SetGroups(graph, { { "Default" }, { "Late", { "Default" } } });
        ran.clear();
        graph->RunFlow(DispatchFlow::BeforePhysics, 0.1f, 0.1f, nullptr, nullptr);
        XG_VERIFY("a module ends after its last group", ran == (Names{ "begin1", "a1", "begin2", "a2", "late1", "end1", "end2" }));
        graph->RemoveSteps(9001);
        graph->RemoveSteps(9002);
    }

    // A worker step made of batches that note when they run.
    struct Worker
    {
        std::atomic<int> Running = 0;
        std::atomic<int> Runs = 0;
        std::atomic<int> OnMain = 0;
        std::atomic<int>* Together = nullptr;
        std::atomic<int>* Most = nullptr;
        uint32_t Batches = 8;
        int SleepMs = 2;
        bool Finished = false;
        bool RanWhenFinished = false;
        const DispatchGraph* Graph = nullptr;
        bool Inside = true;
    };

    void RunWorker(void* user, const DispatchContext* context)
    {
        auto* worker = static_cast<Worker*>(user);
        if (!context->Split)
        {
            ++worker->OnMain;
            return;
        }
        if (worker->Running++ == 0 && worker->Together)
        {
            const int now = ++*worker->Together;
            int most = worker->Most->load();
            while (most < now && !worker->Most->compare_exchange_weak(most, now)) {}
        }
        if (!worker->Graph->InWorkerStep())
            worker->Inside = false;
        std::this_thread::sleep_for(std::chrono::milliseconds(worker->SleepMs));
        ++worker->Runs;
        if (--worker->Running == 0 && worker->Together)
            --*worker->Together;
    }

    uint32_t AddWorker(DispatchGraph* graph, uint32_t module, Worker& worker, const char* name, const char* group, bool splits, uint64_t owner,
        const std::vector<DataTypeID>& reads = {}, const std::vector<DataTypeID>& writes = {})
    {
        worker.Graph = graph;
        DispatchStepDesc desc = {};
        desc.Name = name;
        desc.Group = group;
        desc.Thread = splits ? DispatchThread::Main : DispatchThread::Worker;
        desc.Flags = splits ? Splits : 0u;
        desc.Kind = splits ? DispatchStepKind::Update : DispatchStepKind::DataUpdate;
        desc.Reads = reads.data();
        desc.ReadCount = static_cast<uint32_t>(reads.size());
        desc.Writes = writes.data();
        desc.WriteCount = static_cast<uint32_t>(writes.size());
        desc.Function = &RunWorker;
        desc.User = &worker;
        desc.Owner = owner;
        desc.Prepare = [](void* user, const DispatchContext*, uint32_t* count) { auto* w = static_cast<Worker*>(user); w->Finished = false; *count = w->Batches; return w->Batches; };
        desc.Finish = [](void* user, const DispatchContext*) { auto* w = static_cast<Worker*>(user); w->Finished = true; w->RanWhenFinished = w->Running == 0; };
        return graph->AddStep(module, &desc);
    }

    int MostTogether(DispatchGraph* graph, Worker& a, Worker& b)
    {
        std::atomic<int> together = 0, most = 0;
        a.Together = b.Together = &together;
        a.Most = b.Most = &most;
        for (int i = 0; i < 5; ++i)
            graph->RunFlow(DispatchFlow::BeforePhysics, 0.1f, 0.1f, nullptr, nullptr);
        a.Together = b.Together = nullptr;
        return most;
    }

    void TestWorkers(DispatchGraph* graph, uint32_t module)
    {
        const std::vector<GroupDef> branches = { { "Default" }, { "A", { "Default" }, Parallel }, { "B", { "Default" }, Parallel }, { "End", { "A", "B" } } };
        {
            SetGroups(graph, { { "Default" }, { "A" } });
            Worker a;
            AddWorker(graph, module, a, "a", "A", true, 0);
            graph->RunFlow(DispatchFlow::BeforePhysics, 0.1f, 0.1f, nullptr, nullptr);
            XG_VERIFY("a function stays on the main thread while its group isn't parallel", a.OnMain == 1 && a.Runs == 0);
            SetGroups(graph, { { "Default" }, { "A", {}, Parallel } });
            graph->RunFlow(DispatchFlow::BeforePhysics, 0.1f, 0.1f, nullptr, nullptr);
            XG_VERIFY("a parallel group splits it, and Finish runs after the last batch", a.OnMain == 1 && a.Runs == 8 && a.Finished && a.RanWhenFinished && a.Inside);
            XG_CHECK(!graph->InWorkerStep() && *graph->GetInFlight() == 0);
            graph->RemoveSteps(module);
        }
        const auto together = [&](const std::vector<GroupDef>& groups, const char* groupA, const char* groupB, bool splits, uint64_t ownerA, uint64_t ownerB,
            const std::vector<DataTypeID>& readsA, const std::vector<DataTypeID>& writesA, const std::vector<DataTypeID>& readsB, const std::vector<DataTypeID>& writesB) {
            SetGroups(graph, groups);
            Worker a, b;
            AddWorker(graph, module, a, "a", groupA, splits, ownerA, readsA, writesA);
            AddWorker(graph, module, b, "b", groupB, splits, ownerB, readsB, writesB);
            const int most = MostTogether(graph, a, b);
            XG_CHECK(a.Runs == 40 && b.Runs == 40);
            graph->RemoveSteps(module);
            return most;
        };
        XG_VERIFY("groups without a link overlap", together(branches, "A", "B", true, 1, 2, {}, {}, {}, {}) == 2);
        XG_VERIFY("linked groups don't", together({ { "Default" }, { "A", {}, Parallel }, { "B", { "A" }, Parallel } }, "A", "B", true, 1, 2, {}, {}, {}, {}) == 1);
        XG_VERIFY("two functions of one component type never overlap", together(branches, "A", "B", true, 5, 5, {}, {}, {}, {}) == 1);
        XG_VERIFY("functions of one group run one after another", together(branches, "A", "A", true, 1, 2, {}, {}, {}, {}) == 1);
        XG_VERIFY("data updates of one group overlap", together(branches, "A", "A", false, 0, 0, {}, { 101 }, {}, { 102 }) == 2);
        XG_VERIFY("but not when one writes what the other reads", together(branches, "A", "A", false, 0, 0, {}, { 101 }, { 101 }, { 102 }) == 1);
        XG_VERIFY("also between groups without a link", together(branches, "A", "B", false, 0, 0, { 102 }, { 101 }, {}, { 102 }) == 1);
        XG_VERIFY("reading the same data is fine", together(branches, "A", "B", false, 0, 0, { 103 }, { 101 }, { 103 }, { 102 }) == 2);
        XG_VERIFY("data updates in Default run one after another", together({}, nullptr, nullptr, false, 0, 0, {}, { 101 }, {}, { 102 }) == 1);
        XG_CHECK(*graph->GetInFlight() == 0);
    }

    struct Sway
    {
        float Speed;
        float Angle;
    };

    void TestData(verify::SceneRig& rig, DispatchGraph* graph)
    {
        auto* data = rig.Get<ComponentDataRegistry>();
        const DataTypeDesc type = { "verify.Sway", sizeof(Sway), alignof(Sway), 1, DataTypeFlags::None };
        DataTypeID sway = data->RegisterType(rig.ModuleId(), &type);
        constexpr uint32_t Count = 5000;
        ActorID last = 0;
        for (uint32_t i = 0; i < Count; ++i)
        {
            last = rig.CreateActor(0.0f, 0.0f, 0.0f)->Id;
            *static_cast<Sway*>(data->Add(sway, last)) = { static_cast<float>(i), 0.0f };
        }
        SetGroups(graph, { { "Default" }, { "Crowd", { "Default" } }, { "Main", { "Default" } } });
        DispatchStepDesc desc = {};
        desc.Name = "Sway";
        desc.Group = "Crowd";
        desc.Thread = DispatchThread::Worker;
        desc.BatchSize = 256;
        desc.Writes = &sway;
        desc.WriteCount = 1;
        desc.Function = [](void*, const DispatchContext* context) {
            auto* items = static_cast<Sway*>(context->Writes[0].Data);
            for (uint32_t i = context->Begin; i < context->End; ++i)
                items[i].Angle += items[i].Speed * context->Dt;
            std::this_thread::sleep_for(std::chrono::milliseconds(1));
        };
        XG_CHECK(graph->AddStep(rig.ModuleId(), &desc) != 0);

        struct Change
        {
            ComponentDataRegistry* Data;
            DataTypeID Type;
            ActorID Actor;
            const DispatchGraph* Graph;
            int WasFlying = 0;
            int StillFlying = 0;
            float Seen = 0.0f;
        } change = { data, sway, last, graph };
        DispatchStepDesc main = {};
        main.Name = "Change";
        main.Group = "Main";
        main.User = &change;
        main.Function = [](void* user, const DispatchContext*) {
            auto* c = static_cast<Change*>(user);
            c->WasFlying += *c->Graph->GetInFlight();
            c->Data->Add(c->Type, c->Actor);
            c->StillFlying += *c->Graph->GetInFlight();
            c->Seen = static_cast<Sway*>(c->Data->Get(c->Type, c->Actor))->Angle;
        };
        graph->AddStep(rig.ModuleId(), &main);
        const uint64_t before = data->GetCurrentVersion();
        graph->RunFlow(DispatchFlow::BeforePhysics, 0.5f, 0.5f, nullptr, nullptr);
        XG_VERIFY("a native step runs over its pool while the main thread runs another group", change.WasFlying == 1);
        XG_VERIFY("changing shared data waits for it first", change.StillFlying == 0 && change.Seen == (Count - 1) * 0.5f);
        uint32_t count = 0;
        const ActorID* owners = nullptr;
        const auto* items = static_cast<const Sway*>(data->PeekDense(sway, &owners, &count, nullptr));
        bool right = count == Count;
        for (uint32_t i = 0; i < count && right; ++i)
            right = items[i].Angle == items[i].Speed * 0.5f;
        XG_VERIFY("every element is updated once", right);
        XG_VERIFY("its pool counts as changed", data->CollectChanged(sway, before, nullptr, 0) >= static_cast<int32_t>(Count));
        graph->RemoveSteps(rig.ModuleId());
    }

    struct Talk
    {
        Engine* Host = nullptr;
        ScriptModule* From = nullptr;
        const char* To = nullptr;
        int Next = 0;
    };

    void Say(void* user, const DispatchContext* context)
    {
        auto* talk = static_cast<Talk*>(user);
        const std::string text = std::to_string(context->Split ? static_cast<int>(context->Begin) : talk->Next++);
        const ScriptMessage message = { "Say", text.c_str(), static_cast<int>(text.size()), talk->From->GetModuleId() };
        talk->Host->GetSubsystem<Messenger>()->Send(message, Route::Direct(talk->To));
    }

    class Listener final : public ScriptModule
    {
    public:
        Listener(const char* id, uint32_t moduleId, Names& heard) : ScriptModule(id, moduleId, nullptr, "core"), _heard(heard) {}
        bool Init(ScriptEngine*) override { return true; }
        void Update(float dt) override { _heard.push_back(std::string(GetId()) + " update"); (void)dt; }
        void Shutdown() override {}
        bool IsValid() const override { return true; }
        void OnMessage(const ScriptMessage& message) override
        {
            const char* text = static_cast<const char*>(message.Payload);
            _heard.push_back(std::string(text, static_cast<size_t>(message.PayloadSize)) + (text[message.PayloadSize] == '\0' ? "" : "?") + (std::this_thread::get_id() == _main ? "" : " off main"));
        }
        SceneGraph* GetSceneGraph() override { return nullptr; }

    private:
        Names& _heard;
        std::thread::id _main = std::this_thread::get_id();
    };

    void TestMessages(verify::SceneRig& rig, DispatchGraph* graph)
    {
        Engine& engine = rig.GetEngine();
        Names heard;
        ScriptModule* verifyModule = engine.GetScriptModule(rig.ModuleId());
        auto* sender = new Listener("sender", engine.AllocateModuleId(), heard);
        engine.AddExternalScriptModule(sender, verifyModule);
        auto* late = new Listener("late", engine.AllocateModuleId(), heard);
        engine.AddExternalScriptModule(late, verifyModule);
        auto* plain = new Listener("plain", engine.AllocateModuleId(), heard);
        engine.AddExternalScriptModule(plain, verifyModule);
        engine.SetModuleDispatchGroup("late", "Late");

        SetGroups(graph, { { "Default" }, { "AI", { "Default" }, Parallel }, { "Late", { "AI" } } });
        Talk talk{ &engine, sender, "plain" };
        DispatchStepDesc desc = {};
        desc.Name = "Say";
        desc.Function = &Say;
        desc.User = &talk;
        const auto frame = [&] {
            heard.clear();
            graph->RunFlow(DispatchFlow::BeforePhysics, 0.1f, 0.1f, nullptr, nullptr);
            return heard;
        };
        uint32_t step = graph->AddStep(rig.ModuleId(), &desc);
        XG_VERIFY("a module's Update runs in its group", frame() == (Names{ "0", "late update" }));
        graph->RemoveStep(step);

        desc.Group = "AI";
        step = graph->AddStep(rig.ModuleId(), &desc);
        XG_VERIFY("a message to a group that already ran waits", frame() == (Names{ "late update" }));
        XG_VERIFY("and arrives in the next frame", frame() == (Names{ "1", "late update" }));
        talk.To = "late";
        frame();
        XG_VERIFY("a message to a later group arrives in the same frame, before its functions", frame() == (Names{ "4", "late update" }));
        graph->RemoveStep(step);

        desc.Flags = Splits;
        desc.Prepare = [](void*, const DispatchContext*, uint32_t* count) { return *count = 6u; };
        step = graph->AddStep(rig.ModuleId(), &desc);
        XG_VERIFY("messages from workers arrive on the main thread, in the order of the instances", frame() == (Names{ "0", "1", "2", "3", "4", "5", "late update" }));
        graph->RemoveStep(step);
        SetGroups(graph, {});
        XG_VERIFY("without its group a module updates with the others", frame().empty());
        engine.RemoveScriptModule("plain");
        engine.RemoveScriptModule("late");
        engine.RemoveScriptModule("sender");
    }

    // Two linked groups and two branches over one array, against the same work done one batch after another.
    struct Sum
    {
        std::vector<uint64_t>* Values = nullptr;
        uint64_t Factor = 1;
    };

    void TestSame(DispatchGraph* graph, uint32_t module)
    {
        constexpr uint32_t Size = 64;
        constexpr uint32_t Batches = 100;
        const auto run = [](void* user, const DispatchContext* context) {
            auto* sum = static_cast<Sum*>(user);
            const uint32_t first = context->Split ? context->Begin * Size : 0u;
            const uint32_t last = context->Split ? first + Size : Size * Batches;
            for (uint32_t i = first; i < last; ++i)
                (*sum->Values)[i] = (*sum->Values)[i] * sum->Factor + i;
        };
        const auto result = [&](uint32_t flags) {
            std::vector<uint64_t> x(Size * Batches, 1), y(Size * Batches, 2);
            Sum steps[4] = { { &x, 3 }, { &y, 5 }, { &x, 7 }, { &y, 11 } };
            const char* groups[4] = { "A", "B", "End", "End" };
            SetGroups(graph, { { "Default" }, { "A", {}, flags }, { "B", {}, flags }, { "End", { "A", "B" }, flags } });
            for (int i = 0; i < 4; ++i)
            {
                DispatchStepDesc desc = {};
                desc.Name = "Sum";
                desc.Group = groups[i];
                desc.Flags = Splits;
                desc.Function = run;
                desc.User = &steps[i];
                desc.Owner = static_cast<uint64_t>(i % 2 + 1);
                desc.Prepare = [](void*, const DispatchContext*, uint32_t* count) { *count = Size * Batches; return Batches; };
                graph->AddStep(module, &desc);
            }
            for (int i = 0; i < 50; ++i)
                graph->RunFlow(DispatchFlow::BeforePhysics, 0.1f, 0.1f, nullptr, nullptr);
            graph->RemoveSteps(module);
            x.insert(x.end(), y.begin(), y.end());
            return x;
        };
        XG_VERIFY("results on workers are those of the main thread", result(Parallel) == result(0));
    }

    std::string SetDraft(DispatchGraph* graph, uint64_t id, const char* name, const std::vector<GroupDef>& defs)
    {
        std::vector<std::vector<const char*>> after(defs.size());
        std::vector<DispatchGroupDesc> groups;
        for (size_t i = 0; i < defs.size(); ++i)
        {
            for (const std::string& first : defs[i].After)
                after[i].push_back(first.c_str());
            groups.push_back({ defs[i].Name.c_str(), after[i].data(), static_cast<uint32_t>(after[i].size()), defs[i].Flow, defs[i].Flags, 0u });
        }
        char error[256] = {};
        const ResourceGUID guid = { 7, id };
        return graph->SetGraphDraft(&guid, name, groups.data(), static_cast<uint32_t>(groups.size()), error, sizeof(error)) ? "" : error;
    }

    DispatchGraphUse Use(DispatchGraph* graph)
    {
        DispatchGraphUse use = {};
        graph->GetGraphInUse(&use);
        return use;
    }

    void TestGraphChoice()
    {
        verify::SceneRig rig({ "system.component", "data.transform", "system.dispatch" });
        auto* graph = rig.Get<DispatchGraph>();
        if (!XG_CHECK(graph != nullptr))
            return;
        constexpr uint32_t Game = 900, Other = 901;
        const ResourceGUID town = { 7, 1 }, cave = { 7, 2 }, sea = { 7, 3 }, gone = { 7, 9 };
        XG_CHECK(SetDraft(graph, 1, "Town", { { "Default" }, { "AI", { "Default" } } }).empty());
        XG_CHECK(SetDraft(graph, 2, "Cave", { { "Default" }, { "Bats", { "Default" } }, { "AI", { "Bats" }, Parallel } }).empty());
        XG_CHECK(SetDraft(graph, 3, "Sea", { { "Default" }, { "Fish", { "Default" } } }).empty());
        Names ran;
        Note bat{ "Bat", &ran }, mind{ "Mind", &ran };
        AddNote(graph, Game, bat, "Bats");
        AddNote(graph, Game, mind, "AI");
        Frame(graph);
        XG_VERIFY("without a graph there is only Default", GroupNames(graph) == (Names{ "Default" }) && Use(graph).Switches == 0 && Use(graph).Graph.Lo == 0);

        graph->SetProjectGraph(&town);
        XG_VERIFY("a graph waits for the next frame", GroupNames(graph) == (Names{ "Default" }));
        const uint32_t before = *graph->GetRevision();
        ran.clear();
        Frame(graph);
        XG_VERIFY("the project's graph runs", GroupNames(graph) == (Names{ "Default", "AI" }) && std::string(Use(graph).Name) == "Town" && Use(graph).Scene == 0 && *graph->GetRevision() != before);
        XG_VERIFY("a step without its group runs in Default", ran == (Names{ "Bat", "Mind" }));

        const DispatchSceneGraph caveScene = { cave, 5, 0, 0, 0 }, seaScene = { sea, 6, 0, 0, 0 };
        graph->AddSceneGraph(Game, &caveScene);
        ran.clear();
        Frame(graph);
        XG_VERIFY("a scene's graph replaces the project's", GroupNames(graph) == (Names{ "Default", "Bats", "AI" }) && Use(graph).Scene == 5 && ran == (Names{ "Bat", "Mind" }));
        DispatchStepInfo info = {};
        bool inBats = false;
        for (uint32_t i = 0; i < graph->GetStepCount(); ++i)
            inBats |= graph->GetStep(i, &info) && std::string(info.Name) == "Bat" && std::string(info.Group) == "Bats";
        XG_VERIFY("its steps move to their group", inBats);

        graph->AddSceneGraph(Other, &seaScene);
        Frame(graph);
        XG_VERIFY("of equal scenes the last one loaded wins", Use(graph).Scene == 6);
        const DispatchSceneGraph high = { cave, 5, 4, 0, 0 };
        graph->SetSceneGraphs(Game, &high, 1);
        Frame(graph);
        XG_VERIFY("a higher priority wins", Use(graph).Scene == 5);
        const DispatchSceneGraph kept = { cave, 5, 9, 1, 0 };
        graph->SetSceneGraphs(Game, &kept, 1);
        Frame(graph);
        XG_VERIFY("Override beats Retain Current with a higher priority", Use(graph).Scene == 6);
        const DispatchSceneGraph stays[] = { { cave, 5, 0, 1, 0 }, { sea, 6, 0, 1, 0 } };
        graph->RemoveSceneGraph(Other, 6);
        graph->SetSceneGraphs(Game, stays, 2);
        Frame(graph);
        XG_VERIFY("between two that retain the first stays", Use(graph).Scene == 5);
        const uint32_t switches = Use(graph).Switches;
        const DispatchSceneGraph same = { cave, 8, 0, 0, 0 };
        graph->AddSceneGraph(Other, &same);
        Frame(graph);
        XG_VERIFY("another scene with the same graph is no switch", Use(graph).Scene == 8 && Use(graph).Switches == switches);

        XG_CHECK(SetDraft(graph, 2, "Cave", { { "Default" }, { "Rocks", { "Default" } } }).empty());
        Frame(graph);
        XG_VERIFY("an edit of the graph in use reaches the next frame", GroupNames(graph) == (Names{ "Default", "Rocks" }) && Use(graph).Switches == switches);
        XG_CHECK(!SetDraft(graph, 2, "Cave", { { "A", { "B" } }, { "B", { "A" } } }).empty());
        Frame(graph);
        XG_VERIFY("a broken graph has only Default", GroupNames(graph) == (Names{ "Default" }));
        graph->RemoveSteps(Other);
        graph->SetSceneGraphs(Game, nullptr, 0);
        Frame(graph);
        XG_VERIFY("without scenes the project's graph is back", std::string(Use(graph).Name) == "Town" && Use(graph).Scene == 0);
        XG_CHECK(SetGroups(graph, { { "Default" }, { "Fixed" } }).empty());
        Frame(graph);
        XG_VERIFY("groups set directly stay until another graph is chosen", GroupNames(graph) == (Names{ "Default", "Fixed" }) && Use(graph).Graph.Lo == 0);
        graph->SetProjectGraph(&gone);
        Frame(graph);
        XG_VERIFY("a graph without data has only Default", GroupNames(graph) == (Names{ "Default" }));
        graph->SetProjectGraph(nullptr);
        graph->RemoveSteps(Game);
        Frame(graph);
    }

    void RunDispatch()
    {
        verify::SceneRig rig({ "system.component", "data.transform", "system.dispatch" });
        DispatchGraph* graph = rig.Get<DispatchGraph>();
        if (!XG_VERIFY("the dispatch graph exists", graph != nullptr))
            return;
        TestGroups(graph);
        TestOrder(graph, rig.ModuleId());
        TestModules(graph);
        TestWorkers(graph, rig.ModuleId());
        TestData(rig, graph);
        TestMessages(rig, graph);
        TestSame(graph, rig.ModuleId());
        TestGraphChoice();
    }

    verify::VerifyGroup _dispatch("dispatch", RunDispatch);
}
