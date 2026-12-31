// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#pragma once
#include <atomic>
#include <chrono>
#include <functional>
#include <memory>
#include <string>
#include <thread>
#include <unordered_map>
#include <vector>
#include "xgActorRegistry.h"
#include "xgDispatch.h"
#include "xgDispatchGroups.h"
#include "xgJobs.h"
#include "xgScriptMessage.h"

namespace xg
{
    class FrameTimings;
    class ScriptEngine;
    class ScriptNode;
    class ScriptTree;

    class DispatchGraphImpl : public DispatchGraph
    {
        XG_DECLARE_SUBSYSTEM(DispatchGraphImpl, DispatchGraph)
    public:
        DispatchGraphImpl(ScriptEngine* engine, ComponentDataRegistry* data, JobSystem* jobs, ScriptTree* tree);
        ~DispatchGraphImpl() override;

        void Shutdown() override;

        bool SetGroups(const DispatchGroupDesc* groups, uint32_t count, char* error, uint32_t errorSize) override;
        uint32_t GetGroupCount() override;
        bool GetGroup(uint32_t index, DispatchGroupInfo* info) override;
        uint32_t AddStep(uint32_t moduleId, const DispatchStepDesc* desc) override;
        void RemoveStep(uint32_t id) override;
        void RemoveSteps(uint32_t moduleId) override;
        void SetModule(uint32_t moduleId, const DispatchModuleDesc* desc) override;
        uint32_t GetStepCount() override;
        bool GetStep(uint32_t index, DispatchStepInfo* info) override;
        const int32_t* GetInFlight() const override;
        void Sync() override;
        void SyncData(DataTypeID type) override;
        bool InWorkerStep() const override;
        void SetRaceCheck(bool on) override;
        bool IsRaceCheckOn() const override { return _raceCheck; }
        void AddRace(uint32_t moduleId, const char* function, const char* text) override;
        uint32_t GetRaceCount() const override { return static_cast<uint32_t>(_races.size()); }
        bool GetRace(uint32_t index, const char** function, const char** text) const override;
        uint32_t GetRaceCheckedCount() const override { return static_cast<uint32_t>(_raceChecked.size()); }

        const uint32_t* GetRevision() const override { return &_revision; }
        void SetProjectGraph(const ResourceGUID* graph) override;
        void SetSceneGraphs(uint32_t moduleId, const DispatchSceneGraph* scenes, uint32_t count) override;
        void AddSceneGraph(uint32_t moduleId, const DispatchSceneGraph* scene) override;
        void RemoveSceneGraph(uint32_t moduleId, uint32_t scene) override;
        bool SetGraphDraft(const ResourceGUID* graph, const char* name, const DispatchGroupDesc* groups, uint32_t count, char* error, uint32_t errorSize) override;
        void DropGraphDraft(const ResourceGUID* graph) override;
        void GetGraphInUse(DispatchGraphUse* use) const override;

        void RunFlow(DispatchFlow flow, float dt, float actorDt, ActorDeltaFn delta, void* user) override;
        void RunFixed(float fixedDt, ActorDeltaFn delta, void* user) override;
        void SetOnShutdown(std::function<void()> callback) { _onShutdown = std::move(callback); }
        // A module was added, removed or got another group.
        void ModulesChanged() { _dirty = true; }
        // Takes a message that isn't delivered right away: its receiver is in another group than the running step.
        bool Defer(const ScriptMessage& message, ScriptModule* receiver);

    private:
        struct Group
        {
            std::string Name;
            const char* Label = nullptr;
            std::vector<std::string> AfterNames;
            DispatchFlow Flow = DispatchFlow::BeforePhysics;
            uint32_t Flags = 0;
            std::vector<uint8_t> Before; // by group index: 1 = that group finishes before this one
        };

        struct Message
        {
            std::string TypeName;
            std::vector<char> Payload;
            int PayloadSize = 0;
            uint32_t SourceID = 0;
            uint32_t Receiver = 0;
            uint32_t SenderGroup = 0;
        };

        struct Step
        {
            uint32_t Id = 0;
            uint32_t ModuleId = 0;
            std::string Name;
            std::string Wanted;
            DispatchStepDesc Desc = {};
            std::vector<DataTypeID> Reads;
            std::vector<DataTypeID> Writes;
            uint32_t Group = 0;
            uint64_t Order = 0;
            bool Alive = true;
            bool OnWorkers = false;
            bool GroupMissing = false;

            std::vector<DispatchPool> ReadPools;
            std::vector<DispatchPool> WritePools;
            DispatchContext Context = {};
            std::vector<JobHandle> Jobs;
            struct Batch
            {
                DispatchGraphImpl* Graph = nullptr;
                Step* Owner = nullptr;
                uint32_t Index = 0;
                std::vector<Message> Outbox;
            };
            std::vector<Batch> Batches;
            std::atomic<int64_t> LastEnd = 0;
            std::chrono::steady_clock::time_point Start;
            uint32_t TimingId = 0;
            uint32_t Count = 0;
            double FrameMs = 0.0;
            double LastMs = 0.0;
            double AverageMs = 0.0;
        };

        enum class ItemKind : uint8_t
        {
            GroupBegin,
            ModuleBegin,
            Step,
            ModuleUpdate,
            ModuleEnd,
        };

        struct Item
        {
            ItemKind Kind = ItemKind::Step;
            uint32_t Group = 0;
            uint32_t ModuleId = 0;
            Step* Target = nullptr;
            ScriptNode* Node = nullptr;
        };

        enum class OpKind : uint8_t
        {
            Run,
            Launch,
            Join,
        };

        struct Op
        {
            OpKind Kind = OpKind::Run;
            uint32_t Item = 0;
        };

        struct Plan
        {
            std::vector<Item> Items;
            std::vector<Op> Ops;
        };

        struct ModuleEntry
        {
            uint32_t ModuleId = 0;
            DispatchModuleDesc Desc = {};
        };

        struct SceneGraph
        {
            uint32_t ModuleId = 0;
            DispatchSceneGraph Asks = {};
        };

        struct GraphDraft
        {
            ResourceGUID Graph = {};
            std::string Name;
            DispatchGroupList Groups;
        };

        static bool Sort(const DispatchGroupDesc* groups, uint32_t count, std::vector<Group>& sorted, std::string& error);
        void UseGroups(std::vector<Group> sorted);
        void ChooseGraph();
        bool ReadGraph(const ResourceGUID& graph, std::string& name, DispatchGroupList& groups) const;
        std::string GraphLabel() const;
        void Rebuild();
        void BuildPlan(DispatchFlow flow);
        bool DependsOn(const Item& later, const Item& earlier) const;
        bool Conflicts(const Step& a, const Step& b) const;
        bool UsesAnyData(const Step& step) const;
        uint32_t GroupOf(const std::string& name) const;
        uint32_t GroupOfModule(const ScriptModule* module) const;
        uint32_t ModuleOrder(uint32_t moduleId) const;
        float DeltaOf(uint32_t moduleId) const;
        void ReadDeltas(float actorDt, ActorDeltaFn delta, void* user);
        void RunItem(const Item& item, float dt);
        void RunMain(Step& step, float dt);
        void Launch(Step& step, float dt);
        void WaitFor(Step& step);
        void Join(Step& step);
        void FetchPools(Step& step);
        void Deliver(uint32_t group);
        void Record(Step& step, double ms);
        void UseTimingId(Step& step);
        void DropDead();
        static void RunBatch(void* user);

        std::function<void()> _onShutdown;
        ScriptEngine* _engine;
        ComponentDataRegistry* _data;
        JobSystem* _jobs;
        ScriptTree* _tree;
        std::vector<Group> _groups;
        std::vector<std::unique_ptr<Step>> _steps;
        std::vector<ModuleEntry> _modules;
        std::vector<Step*> _fixed;
        Plan _plans[2];
        std::vector<std::pair<uint32_t, float>> _deltas;
        std::vector<Step*> _flying;
        std::vector<std::vector<Message>> _inbox;
        std::unordered_map<std::string, bool> _reported;
        std::thread::id _mainThread;
        uint32_t _nextId = 0;
        uint32_t _revision = 1;
        ResourceGUID _projectGraph = {};
        std::vector<SceneGraph> _sceneGraphs;
        std::vector<GraphDraft> _drafts;
        // The graph the scenes and the project ask for, and the one whose groups are set.
        ResourceGUID _chosen = {};
        DispatchGraphUse _use = {};
        std::string _useName;
        bool _choose = false;
        bool _readAgain = false;
        uint32_t _currentGroup = 0;
        bool _dirty = true;
        bool _running = false;
        bool _timing = false;
        // Where runs are kept for the timeline, or null.
        FrameTimings* _spans = nullptr;

        struct Race
        {
            uint32_t ModuleId;
            std::string Function;
            std::string Text;
        };
        bool _raceCheck = false;
        std::vector<Race> _races;
        std::vector<Race> _raceChecked;
    };
}
