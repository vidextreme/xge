// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#pragma once
#include <cstdint>
#include "xgBase.h"
#include "xgSubsystem.h"
#include "xgComponentData.h"
#include "xgActorRegistry.h"
#include "xgResources.h"

namespace xg
{
    // The two places of the frame whose order a project defines. Input, the fixed steps with physics, and rendering
    // stay where they are.
    XG_ENUM(inherit = uint)
    enum class DispatchFlow : uint32_t
    {
        // Before the fixed steps.
        BeforePhysics = 0,
        // After the fixed steps and physics smoothing, before transforms and rendering.
        AfterPhysics = 1,
    };

    XG_ENUM(flags, inherit = uint)
    enum class DispatchGroupFlags : uint32_t
    {
        None = 0,
        // Its functions don't run.
        Off = 1u << 0,
        // Its functions may run on worker threads, split over their instances.
        Parallel = 1u << 1,
    };

    XG_ENUM(inherit = uint)
    enum class DispatchThread : uint32_t
    {
        Main = 0,
        // On workers, in ranges. Only Reads and Writes may be touched.
        Worker = 1,
    };

    XG_ENUM(flags, inherit = uint)
    enum class DispatchStepFlags : uint32_t
    {
        None = 0,
        // Runs once per fixed step, on the main thread, in its group's order.
        Fixed = 1u << 0,
        // A main-thread step that a Parallel group runs on workers (Prepare says in how many batches).
        Splits = 1u << 1,
    };

    XG_ENUM(inherit = uint)
    enum class DispatchStepKind : uint32_t
    {
        // A native step.
        Native = 0,
        // A module's own Update.
        Module = 1,
        // A component type's update function, or a static one.
        Update = 2,
        FixedUpdate = 3,
        DataUpdate = 4,
        // Engine work of a script module, such as Choreo Graphs.
        System = 5,
    };

    struct DispatchGroupDesc
    {
        const char* Name;
        // Groups of the same flow that finish before this one starts.
        const char* const* After;
        uint32_t AfterCount;
        DispatchFlow Flow;
        uint32_t Flags; // DispatchGroupFlags
        uint32_t Reserved;
    };

    // One pool as a step sees it, fetched on the main thread before the step runs.
    struct DispatchPool
    {
        void* Data;
        const ActorID* Owners;
        uint32_t Count;
        uint32_t Reserved;
    };

    struct DispatchContext
    {
        float Dt;
        // The elements of Writes[0] this call works on, or the batch (Begin) of a step with Prepare.
        uint32_t Begin;
        uint32_t End;
        // 1 while the step is split over workers, also for a batch the main thread runs.
        uint32_t Split;
        const DispatchPool* Reads;
        const DispatchPool* Writes;
    };

    struct DispatchStepDesc
    {
        const char* Name;
        // Null = Default.
        const char* Group;
        DispatchThread Thread;
        // Elements per call of a Worker step; 0 = one call for all of them.
        uint32_t BatchSize;
        const DataTypeID* Reads;
        uint32_t ReadCount;
        uint32_t WriteCount;
        const DataTypeID* Writes;
        void (*Function)(void* user, const DispatchContext* context);
        void* User;

        // Optional from here on.
        uint32_t Flags; // DispatchStepFlags
        DispatchStepKind Kind;
        // Order inside the module's part of the group; equal ones keep the order they were added in.
        uint32_t Phase;
        uint32_t Reserved;
        // Steps with the same owner never overlap (0 = none).
        uint64_t Owner;
        // For steps that split their own work: Prepare returns the number of batches, Finish runs after the last one.
        // Both run on the main thread. count is filled for the timings.
        uint32_t (*Prepare)(void* user, const DispatchContext* context, uint32_t* count);
        void (*Finish)(void* user, const DispatchContext* context);
    };

    // What a script module needs around its steps. Begin runs before the module's first step of the frame, End after its
    // last one of the Before Physics flow, GroupBegin at the start of every group (runs = 0 for one that is turned off). The same
    // group always comes with the same address.
    struct DispatchModuleDesc
    {
        void (*Begin)(void* user, float dt);
        void (*End)(void* user, float dt);
        void (*GroupBegin)(void* user, const char* group, uint32_t runs);
        void* User;
    };

    struct DispatchGroupInfo
    {
        const char* Name;
        DispatchFlow Flow;
        uint32_t Flags;
        uint32_t StepCount;
        uint32_t Reserved;
    };

    struct DispatchStepInfo
    {
        const char* Name;
        // The group it runs in, and the one it asked for (they differ when that one doesn't exist).
        const char* Group;
        const char* WantedGroup;
        uint32_t Id;
        uint32_t ModuleId;
        DispatchStepKind Kind;
        uint32_t Flags;
        // 1 when it may run on workers now.
        uint32_t OnWorkers;
        uint32_t Count;
        double LastMs;
        double AverageMs;
    };

    // The Dispatch Graph a loaded scene asks for (a .xgx asset). Scene is its id, which grows, so of equal scenes the one
    // requested last wins. Retain: the scene keeps the graph of the ones already in use (SceneBehavior::RetainCurrent).
    struct DispatchSceneGraph
    {
        ResourceGUID Graph;
        uint32_t Scene;
        int32_t Priority;
        uint32_t Retain;
        uint32_t Reserved;
    };
    static_assert(sizeof(DispatchSceneGraph) == 32, "DispatchSceneGraph is mirrored in managed code and in built scenes");

    // The graph whose groups run now. Graph is zero and Name empty without one and after SetGroups. Scene is the one that
    // asked for it, 0 = the project. Switches counts the changes from one graph to another.
    struct DispatchGraphUse
    {
        ResourceGUID Graph;
        const char* Name;
        uint32_t Scene;
        uint32_t Switches;
    };

    // The order of a frame's functions: named groups, linked by what runs after what (docs/xge-dispatch-graph.md).
    // Without groups of its own a project has one, Default, and everything runs in it in the order it was added.
    // Main thread only, except Sync and InWorkerStep.
    class DispatchGraph : public Subsystem
    {
        XG_DECLARE_BASE_SUBSYSTEM(DispatchGraph)

    public:
        static constexpr const char* DefaultGroup = "Default";

        virtual ~DispatchGraph() = default;

        // Replaces every group until another graph is chosen. On false nothing changed and error says why.
        virtual bool SetGroups(const DispatchGroupDesc* groups, uint32_t count, char* error, uint32_t errorSize) = 0;
        // The groups in the order they run.
        virtual uint32_t GetGroupCount() = 0;
        virtual bool GetGroup(uint32_t index, DispatchGroupInfo* info) = 0;

        // 0 when the description isn't valid. An unknown group logs a warning and uses Default until there is one.
        virtual uint32_t AddStep(uint32_t moduleId, const DispatchStepDesc* desc) = 0;
        virtual void RemoveStep(uint32_t id) = 0;
        // Also called by the engine when the module unloads. Removes the module's SetModule callbacks too.
        virtual void RemoveSteps(uint32_t moduleId) = 0;
        virtual void SetModule(uint32_t moduleId, const DispatchModuleDesc* desc) = 0;
        virtual uint32_t GetStepCount() = 0;
        virtual bool GetStep(uint32_t index, DispatchStepInfo* info) = 0;

        // One flow of the frame, and the Fixed steps once; the engine calls them. dt is for modules, actorDt for their
        // steps, and delta gives each module its own (below 0 = it is paused).
        virtual void RunFlow(DispatchFlow flow, float dt, float actorDt, ActorDeltaFn delta, void* user) = 0;
        virtual void RunFixed(float fixedDt, ActorDeltaFn delta, void* user) = 0;

        // Not 0 while steps run on workers. Valid as long as the graph.
        virtual const int32_t* GetInFlight() const = 0;
        // On the main thread: waits for the steps that run on workers. Engine calls that change shared data do this.
        virtual void Sync() = 0;
        // True on any thread that runs a step's batch.
        virtual bool InWorkerStep() const = 0;
        // Sync for one data type: only the steps that read or write it. 0 waits for every Worker step (data updates).
        virtual void SyncData(DataTypeID type) = 0;

        // Race Check, a debug option: modules run a parallel step's instances in other orders before the real run and report
        // what depends on it. Turning it on forgets what was found.
        virtual void SetRaceCheck(bool on) = 0;
        virtual bool IsRaceCheckOn() const = 0;
        // text: what was found, null when function was only checked. Told once each.
        virtual void AddRace(uint32_t moduleId, const char* function, const char* text) = 0;
        virtual uint32_t GetRaceCount() const = 0;
        // Valid until the next AddRace.
        virtual bool GetRace(uint32_t index, const char** function, const char** text) const = 0;
        // Functions checked at least once.
        virtual uint32_t GetRaceCheckedCount() const = 0;

        // Goes up when SetGroups replaces the groups. Valid as long as the graph.
        virtual const uint32_t* GetRevision() const = 0;

        // One graph runs at a time: of the scenes that ask for one, Override beats Retain Current, then the higher Priority,
        // then the one requested last (Retain Current: first). Without such a scene the project's runs (null or zero = none).
        // Another graph takes over before the next frame. Its groups are read from <guid>.xdx.
        virtual void SetProjectGraph(const ResourceGUID* graph) = 0;
        // The scenes a module loaded. RemoveSteps drops them too.
        virtual void SetSceneGraphs(uint32_t moduleId, const DispatchSceneGraph* scenes, uint32_t count) = 0;
        virtual void AddSceneGraph(uint32_t moduleId, const DispatchSceneGraph* scene) = 0;
        virtual void RemoveSceneGraph(uint32_t moduleId, uint32_t scene) = 0;
        // Groups to use in place of the graph's file (unsaved edits). On false they can't be used, error says why, and the
        // graph has only Default.
        virtual bool SetGraphDraft(const ResourceGUID* graph, const char* name, const DispatchGroupDesc* groups, uint32_t count, char* error, uint32_t errorSize) = 0;
        virtual void DropGraphDraft(const ResourceGUID* graph) = 0;
        virtual void GetGraphInUse(DispatchGraphUse* use) const = 0;
    };
}
