// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "pch.h"
#include "ScriptTree.h"
#include "xgLog.h"
#include "xgMemberCallback.h"
#include <cstring>
#include <chrono>
#include "xgSubsystem.h"
namespace xg
{
    struct ScriptModuleStorage
    {
		static std::unordered_map<uint32_t, ScriptModule*>* GetModules(void* storage)
		{
			return static_cast<std::unordered_map<uint32_t, ScriptModule*>*>(storage);
		}
		std::unordered_map<uint32_t, ScriptModule*> Modules;
		std::unordered_map<uint32_t, ScriptNode*> Nodes;
    };

    ScriptNode::ScriptNode(ScriptModule* module)
        : _module(module), _parent(nullptr)
    {}

    ScriptNode::~ScriptNode() = default;

    ScriptModule* ScriptNode::GetModule() const { return _module; }
    ScriptNode* ScriptNode::GetParent() const { return _parent; }

    ScriptNode* ScriptNode::AddChild(ScriptNode* child)
    {
        child->_parent = this;
        _children.emplace_back(child);
        return child;
    }

    void ScriptNode::SetSource(const char* path, uint8_t backend, bool external)
    {
        _path = path ? path : "";
        _backend = backend;
        _external = external;
    }

    void ScriptNode::MarkLoaded(double loadMs, int64_t loadedAtUnixMs)
    {
        _loadMs = loadMs;
        _loadedAt = loadedAtUnixMs;
        _updateCount = 0;
        _lastUpdateMs = 0.0;
        _avgUpdateMs = 0.0;
        _error.clear();
    }

    void ScriptNode::Update(float dt)
    {
        if (_stopped)
            return;
        if (_paused)
        {
            if (!_stepPending)
                return;
            dt = StepDeltaTime;
        }
        if (!_dispatched)
            UpdateModule(dt);

        for (auto& c : _children)
            c->Update(dt);
    }

    void ScriptNode::UpdateDispatched(float dt)
    {
        const float own = FrameDelta(dt);
        for (const ScriptNode* node = this; node; node = node->_parent)
            if (node->_stopped)
                return;
        if (own >= 0.0f)
            UpdateModule(own);
    }

    void ScriptNode::UpdateModule(float dt)
    {
        if (!_module || !_module->IsValid())
            return;
        const auto start = std::chrono::steady_clock::now();
        _module->Update(dt);
        const double ms = std::chrono::duration<double, std::milli>(std::chrono::steady_clock::now() - start).count();
        _lastUpdateMs = ms;
        _avgUpdateMs = _updateCount == 0 ? ms : _avgUpdateMs + (ms - _avgUpdateMs) * 0.05;
        ++_updateCount;
    }

    float ScriptNode::FrameDelta(float dt) const
    {
        bool stepped = false;
        for (const ScriptNode* node = this; node; node = node->_parent)
        {
            if (!node->_paused)
                continue;
            if (!node->_stepPending)
                return -1.0f;
            stepped = true;
        }
        return stepped ? StepDeltaTime : dt;
    }

    void ScriptNode::RegisterSubsystem(TypeID typeID, Subsystem* system)
    {
        xg::Log(xg::MessageType::Info, "Registering subsystem %llu for module %s",
            typeID, _module ? _module->GetId() : "<null>");
        if (_subsystems.find(typeID) != _subsystems.end())
            xg::Log(xg::MessageType::Warning, "Subsystem %llu replaced on module %s; the previous instance is not shut down",
                typeID, _module ? _module->GetId() : "<null>");
        _subsystems[typeID] = system;
        std::erase(_subsystemOrder, typeID);
        _subsystemOrder.push_back(typeID);
    }

    bool ScriptNode::ShutdownSubsystem(TypeID typeID)
    {
        auto it = _subsystems.find(typeID);
        if (it == _subsystems.end())
            return false;

        Subsystem* system = it->second;
        _subsystems.erase(it);
        std::erase(_subsystemOrder, typeID);
        system->Shutdown();
        XG_DELETE(system);
        return true;
    }

    void ScriptNode::ForEachSubsystem(const std::function<void(Subsystem*)>& callback)
    {
        const std::vector<TypeID> order = _subsystemOrder;
        for (TypeID id : order)
        {
            auto it = _subsystems.find(id);
            if (it != _subsystems.end())
                callback(it->second);
        }
    }

    void ScriptNode::ShutdownAllSubsystems()
    {
        while (!_subsystemOrder.empty())
        {
            const TypeID typeID = _subsystemOrder.back();
            ShutdownSubsystem(typeID);
        }
    }

    ScriptTree::ScriptTree() : 
        _root(nullptr),
        _moduleStorage(new ScriptModuleStorage())
    {
    }

    ScriptTree::~ScriptTree() 
    { 
        XG_DELETE(_root);
        delete static_cast<ScriptModuleStorage*>(_moduleStorage);
        _moduleStorage = nullptr;
    }

    ScriptNode* ScriptTree::AddModule(ScriptModule* module, ScriptModule* parent)
    {
        if (!module)
            return nullptr;

		ScriptModuleStorage* storage = static_cast<ScriptModuleStorage*>(_moduleStorage);
		storage->Modules[module->GetModuleId()] = module;

        if (!parent)
        {
            if (!_root)
            {
                _root = new ScriptNode(module);
                storage->Nodes[module->GetModuleId()] = _root;
                return _root;
            }
            parent = _root->GetModule();
        }

        ScriptNode* parentNode = FindNode(parent);
        if (!parentNode)
        {
            xg::Log(xg::MessageType::Error,
                "ScriptTree::AddModule: parent module not found");
            return nullptr;
        }

        auto child = new ScriptNode(module);
        ScriptNode* node = parentNode->AddChild(child);
        if (node)
            storage->Nodes[module->GetModuleId()] = node;
        return node;
    }

    void ScriptTree::SetNodeModule(ScriptNode* node, ScriptModule* module)
    {
        if (!node)
            return;
        ScriptModuleStorage* storage = static_cast<ScriptModuleStorage*>(_moduleStorage);
        ScriptModule* old = node->_module;
        std::erase_if(storage->Nodes, [node](const auto& entry) { return entry.second == node; });
        if (old)
            std::erase_if(storage->Modules, [old](const auto& entry) { return entry.second == old; });
        node->_module = module;
        if (module)
        {
            storage->Modules[module->GetModuleId()] = module;
            storage->Nodes[module->GetModuleId()] = node;
        }
    }

    ScriptNode* ScriptTree::FindNodeById(uint32_t moduleId) const
    {
        const ScriptModuleStorage* storage = static_cast<const ScriptModuleStorage*>(_moduleStorage);
        auto it = storage->Nodes.find(moduleId);
        return it != storage->Nodes.end() ? it->second : nullptr;
    }

    void ScriptTree::RemoveModule(ScriptModule* module)
    {
        if (!_root || !module)
            return;
        ScriptModuleStorage* storage = static_cast<ScriptModuleStorage*>(_moduleStorage);
		storage->Modules.erase(module->GetModuleId());
        if (ScriptNode* node = FindNode(module))
        {
            ForEachNodeRecursive(node, [storage](ScriptNode* n)
                {
                    if (ScriptModule* m = n->GetModule())
                    {
                        auto it = storage->Nodes.find(m->GetModuleId());
                        if (it != storage->Nodes.end() && it->second == n)
                            storage->Nodes.erase(it);
                    }
                });
        }

        if (_root->GetModule() == module)
        {
            delete _root;
            _root = nullptr;
            return;
        }

        RemoveRecursive(_root, module);
    }

    bool ScriptTree::RemoveRecursive(ScriptNode* parent, ScriptModule* module)
    {
        auto& children = parent->_children;
        for (size_t i = 0; i < children.size(); ++i)
        {
            if (children[i]->GetModule() == module)
            {
                children.erase(children.begin() + i);
                return true;
            }
            if (RemoveRecursive(children[i].get(), module))
                return true;
        }
        return false;
    }

    void ScriptTree::CollectDescendants(ScriptModule* module, std::vector<ScriptModule*>& out)
    {
        if (ScriptNode* node = FindNode(module))
            for (auto& child : node->_children)
                CollectRecursive(child.get(), out);
    }

    void ScriptTree::CollectRecursive(ScriptNode* node, std::vector<ScriptModule*>& out)
    {
        for (auto& child : node->_children)
            CollectRecursive(child.get(), out);
        if (node->GetModule())
            out.push_back(node->GetModule());
    }

    ScriptNode* ScriptTree::FindNode(ScriptModule* module) const
    {
        if (!_root || !module)
            return nullptr;

        if (ScriptNode* indexed = FindNodeById(module->GetModuleId()); indexed && indexed->GetModule() == module)
            return indexed;

        std::vector<ScriptNode*> stack{ _root };

        while (!stack.empty())
        {
            ScriptNode* n = stack.back();
            stack.pop_back();

            if (n->GetModule() == module)
                return n;

            for (auto& c : n->_children)
                stack.push_back(c.get());
        }

        return nullptr;
    }

    ScriptNode* ScriptTree::FindNodeForCallback(Callback* cb) const
    {
        auto* mc = static_cast<MemberCallbackBase*>(cb);
        return FindNode(mc->GetOwnerModule());
    }


    void ScriptTree::Update(float dt)
    {
        if (_root)
            _root->Update(dt);
    }

    void ScriptTree::ClearSteps()
    {
        ForEachNodeRecursive(_root, [](ScriptNode* node) { node->_stepPending = false; });
    }

    void ScriptTree::DebugPrintNode(const ScriptNode* node, int depth) const
    {
        char indent[64];
        int count = depth * 2;
        memset(indent, ' ', count);
        indent[count] = '\0';

        const char* id = node->GetModule()
            ? node->GetModule()->GetId()
            : "<null>";

        xg::Log(xg::MessageType::Info, "%s- %s", indent, id);

        for (auto& c : node->_children)
            DebugPrintNode(c.get(), depth + 1);
    }

    void ScriptTree::DebugPrint() const
    {
        xg::Log(xg::MessageType::Info, "=== ScriptTree ===");

        if (_root)
            DebugPrintNode(_root, 0);
        else
            xg::Log(xg::MessageType::Info, "<empty>");

        xg::Log(xg::MessageType::Info, "==================");
    }

    void ScriptTree::Shutdown()
    {
        ForEachNodeRecursive(_root, [&](ScriptNode* node) 
            { 
                node->ShutdownAllSubsystems();
            });
    }

    ScriptModule* ScriptTree::FindModuleById(const char* id)
    {
        if (!_root)
            return nullptr;

        return FindModuleByIdRecursive(_root, id);
    }

    ScriptModule* ScriptTree::FindModuleById(uint32_t moduleId)
    {
        ScriptModuleStorage* storage = static_cast<ScriptModuleStorage*>(_moduleStorage);
        auto it = storage->Modules.find(moduleId);
        return (it != storage->Modules.end()) ? it->second : nullptr;
    }

    ScriptModule* ScriptTree::FindModuleByIdRecursive(ScriptNode* node, const char* id)
    {
        if (!node)
            return nullptr;

        ScriptModule* m = node->GetModule();
        if (m && strcmp(m->GetId(), id) == 0)
            return m;

        for (auto& c : node->_children)
        {
            ScriptModule* found = FindModuleByIdRecursive(c.get(), id);
            if (found)
                return found;
        }

        return nullptr;
    }

    void ScriptTree::ForEachNodeRecursive(ScriptNode* node, const std::function<void(ScriptNode*)>& callback)
    {
        if (!node)
            return;

        callback(node);

        for (auto& child : node->_children)
        {
            ForEachNodeRecursive(child.get(), callback);
        }
    }

    void ScriptTree::ForEachModule(const std::function<void(ScriptModule*)>& callback)
    {
        ForEachModuleRecursive(_root, callback);
    }

    void ScriptTree::ForEachModuleRecursive(ScriptNode* node,
        const std::function<void(ScriptModule*)>& callback)
    {
        if (!node)
            return;

        if (node->GetModule())
            callback(node->GetModule());

        for (auto& c : node->_children)
            ForEachModuleRecursive(c.get(), callback);
    }

    void ScriptTree::ForEachSibling(ScriptNode* node,
        const std::function<void(ScriptModule*)>& fn)
    {
        if (!node || !node->_parent)
            return;

        ScriptNode* parent = node->_parent;

        for (auto& child : parent->_children)
        {
            if (child.get() != node)
                fn(child->GetModule());
        }
    }

}
