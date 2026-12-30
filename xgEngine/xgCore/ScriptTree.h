// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#pragma once
#include <vector>
#include <string>
#include <cstdint>
#include "xgPointers.h"
#include "xgScriptModule.h"
#include "xgCallback.h"
#include <functional>
#include "xgBase.h"
namespace xg
{
    struct Subsystem;
    class ScriptNode
    {
    public:
        explicit ScriptNode(ScriptModule* module);
        ~ScriptNode();

        ScriptModule* GetModule() const;
        ScriptNode* GetParent() const;

        ScriptNode* AddChild(ScriptNode* child);
        void        Update(float dt);
        // The module's own Update, for a node that the Dispatch Graph runs in one of its groups.
        void        UpdateDispatched(float dt);
        const std::string& GetDispatchGroup() const { return _dispatchGroup; }
        void SetDispatchGroup(const char* group) { _dispatchGroup = group ? group : ""; }
        void SetDispatched(bool dispatched) { _dispatched = dispatched; }

        // A paused node skips its module's and its subtree's updates (and their actors'), except for one frame at
        // StepDeltaTime after RequestStep.
        static constexpr float StepDeltaTime = 1.0f / 60.0f;
        bool IsPaused() const { return _paused; }
        void SetPaused(bool paused) { _paused = paused; }
        void RequestStep() { _stepPending = true; }
        // The delta time this node runs with this frame, or a negative value while a pause (its own or an
        // ancestor's) holds it.
        float FrameDelta(float dt) const;

        
        void RegisterSubsystem(TypeID typeID, Subsystem* system);

        bool ShutdownSubsystem(TypeID typeID);
       
        void ForEachSubsystem(const std::function<void(Subsystem*)>& callback);

        Subsystem* GetSubsystem(TypeID typeID)
        {
            auto it = _subsystems.find(typeID);
            if (it != _subsystems.end())
                return static_cast<Subsystem*>(it->second);

            if (_parent)
                return _parent->GetSubsystem(typeID);
            return nullptr;
        }

        template<typename T>
        T* GetSubsystem()
        {
            auto typeID = T::SuperTypeID;
            auto system = GetSubsystem(typeID);
            if (typeID != nullptr)
                return static_cast<T*>(system);

            if (_parent)
                return _parent->GetSubsystem(typeID);

            return nullptr;
        }

        void ShutdownAllSubsystems();
        size_t GetSubsystemCount() const { return _subsystems.size(); }

        // Live info and lifecycle state, read by Engine::VisitScriptModules.
        const std::string& GetPath() const { return _path; }
        void SetSource(const char* path, uint8_t backend, bool external);
        bool IsExternal() const { return _external; }
        uint8_t GetBackend() const { return _backend; }
        bool IsStopped() const { return _stopped; }
        const std::string& GetError() const { return _error; }
        void SetError(const char* error) { _error = error ? error : ""; }
        void MarkLoaded(double loadMs, int64_t loadedAtUnixMs);
        uint64_t GetUpdateCount() const { return _updateCount; }
        double GetLastUpdateMs() const { return _lastUpdateMs; }
        double GetAverageUpdateMs() const { return _avgUpdateMs; }
        double GetLoadMs() const { return _loadMs; }
        int64_t GetLoadedAt() const { return _loadedAt; }
        const std::vector<xgUniquePtr<ScriptNode>>& GetChildren() const { return _children; }
    private:
        ScriptModule* _module;
        ScriptNode* _parent;
        std::vector<xgUniquePtr<ScriptNode>> _children;

        std::unordered_map<TypeID, Subsystem*> _subsystems;
        // Registration order: a subsystem may use the ones registered before it until it is destroyed.
        std::vector<TypeID> _subsystemOrder;
        bool _paused = false;
        bool _stepPending = false;

        void UpdateModule(float dt);

        std::string _dispatchGroup;
        bool _dispatched = false;
        std::string _path;
        std::string _error;
        uint8_t _backend = 0;
        bool _external = false;
        bool _stopped = false;
        bool _restartWithParent = false;
        uint64_t _updateCount = 0;
        double _lastUpdateMs = 0.0;
        double _avgUpdateMs = 0.0;
        double _loadMs = 0.0;
        int64_t _loadedAt = 0;

        friend class ScriptTree;
        friend class Engine;
    };

    class ScriptTree
    {
    public:
        ScriptTree();
        ~ScriptTree();

        ScriptNode* AddModule(ScriptModule* module, ScriptModule* parent);

        // Detaches the module's node (and its whole subtree) from the tree and destroys the nodes. Shutting down the
        // subtree's modules and subsystems is the caller's job (Engine::RemoveScriptModule), done before this.
        void RemoveModule(ScriptModule* module);

        // Every module in the subtree under module (module itself excluded), deepest first.
        void CollectDescendants(ScriptModule* module, std::vector<ScriptModule*>& out);

        ScriptNode* FindNode(ScriptModule* module) const;
        ScriptNode* FindNodeById(uint32_t moduleId) const;
        // Puts another module on the node (stopped placeholders, restarts) and keeps the id lookups in step.
        void SetNodeModule(ScriptNode* node, ScriptModule* module);
        ScriptNode* FindNodeForCallback(Callback* cb) const;
        ScriptModule* FindModuleById(const char* id);
        ScriptModule* FindModuleById(uint32_t moduleId);

        void ForEachNodeRecursive(ScriptNode* node, const std::function<void(ScriptNode*)>& callback);
        void ForEachModule(const std::function<void(ScriptModule*)>& callback);
        void ForEachModuleRecursive(ScriptNode* node,
            const std::function<void(ScriptModule*)>& callback);

        void ForEachSibling(ScriptNode* node,
            const std::function<void(ScriptModule*)>& fn);

        ScriptModule* FindModuleByIdRecursive(ScriptNode* node, const char* id);

        // One recursive pass over the tree, parents before children.
        void Update(float dt);
        // Ends the frame's single steps (after the actor update).
        void ClearSteps();

        void DebugPrint() const;
        void Shutdown();
    private:
        bool RemoveRecursive(ScriptNode* parent, ScriptModule* module);
        void CollectRecursive(ScriptNode* node, std::vector<ScriptModule*>& out);
        void DebugPrintNode(const ScriptNode* node, int depth) const;

        ScriptNode* _root;
		void* _moduleStorage = nullptr;
    };

}
