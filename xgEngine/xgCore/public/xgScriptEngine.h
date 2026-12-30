// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#pragma once

#include "xgLog.h"
#include "xgTime.h"
#include "xgScriptHost.h"
#include "xgScriptMessage.h"
#include "xgDynamicObject.h"
#include "xgBase.h"
#include "xgFrameEvents.h"
#include "xgFrameTimings.h"

namespace xg
{
    class EventDispatcher;
	class EventQueue;
	class Messenger;
	class ScriptModule;
	class TypeRegistry;
    class CodecRegistry;
	class DynamicObject;
	struct TypeSchema;
    struct Subsystem;
    struct EngineConfig;
	class SceneGraph;
    XG_ENUM(inherit = byte)
        enum class ScriptBackendType : uint8_t
    {
        Null,
        CoreCLR,
        Native,
        //Squirrel, //very very soon!
        //Lua,
        //Python,
        //JavaScript,
    };
    XG_ENUM(inherit = byte)
    enum class ScriptModuleStatus : uint8_t
    {
        Running,
        Paused,
        Stopped,
        Failed,
    };

    XG_ENUM(inherit = byte)
    enum class ScriptModuleKind : uint8_t
    {
        Path,       // loaded from a file by a script host
        External,   // built by its caller (AddExternalScriptModule), no path
        Null,       // no code: a grouping node
        Root,
    };

    // One script tree node as VisitScriptModules reports it. Strings are valid during the callback only.
    struct ScriptModuleInfo
    {
        uint32_t Size;
        const char* Id;
        const char* ParentId;   // "" for the root
        const char* Path;       // "" without one
        const char* Group;
        const char* Error;      // last load or init error, "" when none
        uint32_t ModuleId;      // 0 for a failed load
        uint32_t Depth;
        ScriptBackendType Backend;
        ScriptModuleStatus Status;
        ScriptModuleKind Kind;
        uint8_t Reserved;
        uint32_t SubsystemCount;
        uint64_t UpdateCount;
        double LastUpdateMs;
        double AverageUpdateMs;
        double LoadMs;
        int64_t LoadedAtUnixMs;
    };

    using ScriptModuleVisitor = void (*)(void* user, const ScriptModuleInfo* info);

    //
    // ScriptEngine
    //
    // Backend-agnostic interface implemented by the Engine.
    // ScriptHosts call into this to load/unload ScriptModules.
    //
    class ScriptEngine
    {
    public:

        virtual ~ScriptEngine() = default;

        virtual ScriptModule* AddScriptModule(const char* id,
            const char* path,
            ScriptModule* parent = nullptr, 
            const char* group = nullptr) = 0;

        virtual ScriptModule* GetScriptModule(const char* id) = 0;
        virtual void RemoveScriptModule(const char* id) = 0;

        virtual ScriptModule* GetScriptModule(uint32_t moduleID) = 0;

        virtual TypeRegistry* GetTypeRegistry() = 0;

        virtual void AddLogCallback(LogCallback cb) = 0;
        virtual void RemoveLogCallback(LogCallback cb) = 0;

        virtual CodecRegistry* GetCodecRegistry(ScriptBackendType backendType) const = 0;
        virtual PayloadMode GetPayloadMode() const = 0;
        virtual DynamicObjectUnique CreateDynamic(const TypeSchema* schema) = 0;

        template<typename T>
        T* GetSubsystem(ScriptModule* module = nullptr) {
            return static_cast<T*>(GetSubsystemImpl(T::SuperTypeID, module));
        }

        template<typename T>
        T* GetSubsystem(uint32_t moduleId) {
            return static_cast<T*>(GetSubsystemImpl(T::SuperTypeID, moduleId));
        }

        template<typename T>
        T* GetSubsystemWithAlias(ScriptModule* module, const char* subsystemAlias) {
            return static_cast<T*>(GetSubsystemImpl(fnv1a(subsystemAlias), module));
        }

        template<typename T>
        T* GetSubsystem(const char* moduleID) {
            return static_cast<T*>(GetSubsystemImpl(T::SuperTypeID, moduleID));
        }

        template<typename T>
        void RegisterSubsystem(ScriptModule* module, T* system)
        {
			return RegisterSubsystemImpl(module, T::SuperTypeID, system);
        }

        // Registers under an interface id known only at runtime (e.g. from SubsystemFactory::Create)
        void RegisterSubsystemByTypeID(ScriptModule* module, TypeID id, Subsystem* system)
        {
            RegisterSubsystemImpl(module, id, system);
        }

        template<typename T>
        void RegisterSubsystemWithAlias(ScriptModule* module, T* system, const char* subsystemAlias)
        {
            return RegisterSubsystemImpl(module, fnv1a(subsystemAlias), system);
        }

        // Shuts down and destroys the subsystem registered on the module's own node (root when module is null).
        template<typename T>
        bool UnregisterSubsystem(ScriptModule* module)
        {
            return UnregisterSubsystemImpl(module, T::SuperTypeID);
        }

        bool UnregisterSubsystemByTypeID(ScriptModule* module, TypeID id)
        {
            return UnregisterSubsystemImpl(module, id);
        }

        bool UnregisterSubsystemWithAlias(ScriptModule* module, const char* subsystemAlias)
        {
            return UnregisterSubsystemImpl(module, fnv1a(subsystemAlias));
        }

    protected:
        virtual Subsystem* GetSubsystemImpl(TypeID id, ScriptModule* module) = 0;
        virtual Subsystem* GetSubsystemImpl(TypeID id, const char* moduleID) = 0;
        virtual Subsystem* GetSubsystemImpl(TypeID id, uint32_t moduleId) = 0;
        virtual void RegisterSubsystemImpl(ScriptModule* module, TypeID id, Subsystem* system) = 0;

    public:
        virtual Logger* GetLogger() = 0;
        virtual const EngineConfig* GetEngineConfig() const = 0;

    protected:
        virtual bool UnregisterSubsystemImpl(ScriptModule* module, TypeID id) = 0;

    public:
        // Parent of module in the script tree; null for a root module or one that is not in the tree.
        virtual ScriptModule* GetParentScriptModule(ScriptModule* module) const = 0;

        // Startup splash: step text (null keeps it), detail line (null keeps it, "" clears it) and progress in [0, 1]
        // (negative = indeterminate, NaN = keep the current value). Both calls do nothing once the splash has closed.
        virtual void ReportStartup(const char* step, const char* detail, float progress) = 0;
        // Keeps the splash responsive during long blocking work (call every few tens of milliseconds).
        virtual void PumpStartup() = 0;

        // Runs fn(user) on the main thread after the current frame's module and actor updates, outside every module
        // update, so it may add or remove script modules. Callbacks queued while they run wait for the next frame.
        virtual void RunBetweenFrames(void (*fn)(void* user), void* user) = 0;

        // A fresh module id for a module created outside a script host (see AddExternalScriptModule).
        virtual uint32_t AllocateModuleId() = 0;

        // Adds a module built by the caller (constructed with an id from AllocateModuleId) under parent (null = root)
        // and initializes it. The engine owns it from then on, also when this fails (it is deleted). Its host may be
        // null. Outside module updates only.
        virtual bool AddExternalScriptModule(ScriptModule* module, ScriptModule* parent) = 0;

        // Pauses or resumes a module and its subtree: their updates and their actors' component updates stop while the
        // rest of the engine keeps running (the editor's play mode). Returns false for an unknown id.
        virtual bool SetModulePaused(const char* id, bool paused) = 0;
        virtual bool IsModulePaused(const char* id) = 0;
        // Runs a paused module's subtree (and its actors) for one frame at a fixed delta time, on the next frame.
        virtual bool StepModule(const char* id) = 0;

        // Pauses every module's actor (component) updates, on top of the module pauses above; off by default. The editor
        // keeps it on outside play mode.
        virtual void SetActorUpdatesPaused(bool paused) = 0;
        virtual bool AreActorUpdatesPaused() const = 0;
        // Runs the actor updates for one frame at a fixed delta time while they are paused, on the next frame.
        virtual void StepActorUpdates() = 0;

        // Every node of the script tree, parents before children, then the modules that failed to load (with the
        // parent they were meant for). Main thread only.
        virtual void VisitScriptModules(ScriptModuleVisitor visitor, void* user) = 0;

        // Shuts a module and its subtree down (deepest first) but keeps their nodes in the tree as Stopped, so they
        // can start again. The root can't be shut down. Outside module updates only.
        virtual bool ShutdownScriptModule(const char* id) = 0;
        // Loads a stopped or failed module again from its path, initializes it, then starts the children that were
        // running when it was shut down. Its parent must be running. External modules can't start this way.
        virtual bool StartScriptModule(const char* id) = 0;
        // ShutdownScriptModule followed by StartScriptModule.
        virtual bool RestartScriptModule(const char* id) = 0;

        // Log callbacks that also get the id of the module that wrote the line.
        virtual void AddModuleLogCallback(ModuleLogCallback cb) = 0;
        virtual void RemoveModuleLogCallback(ModuleLogCallback cb) = 0;

        // The fixed update clock (EngineConfig.FixedUpdateHz/MaxFixedSteps at start); values <= 0 keep the current one.
        virtual void SetFixedUpdate(int hz, int maxSteps) = 0;

        // Frame events for a module's own systems. Remove them in the module's Shutdown; the engine also drops them
        // when the module is destroyed.
        virtual void AddFrameCallback(uint32_t moduleId, FrameCallback fn, void* user) = 0;
        virtual void RemoveFrameCallbacks(uint32_t moduleId) = 0;
        virtual Renderer* GetRenderer() const = 0;

        // What the process returns when the main loop ends (0 by default).
        virtual void SetExitCode(int code) = 0;

        // The clock, for as long as the engine lives. xg::Time reads it by name.
        virtual const TimeState* GetTime() const = 0;
        // How fast game time runs from the next frame on: 1 is normal, 0 stands still.
        virtual void SetTimeScale(float scale) = 0;

        // How long each step of the frame takes, for as long as the engine lives.
        virtual FrameTimings* GetFrameTimings() = 0;

        // The Dispatch Graph group a module's Update runs in. While the project has no group of that name (or for null)
        // it runs with the other modules, before every group.
        virtual void SetModuleDispatchGroup(const char* id, const char* group) = 0;
    };
}
